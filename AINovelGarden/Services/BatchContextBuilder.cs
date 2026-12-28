using System.Security.Cryptography;
using System.Text;
using AINovelGarden.Models;

namespace AINovelGarden.Services;

public sealed record BatchDraftContextBuildResult(
    string BibleContext,
    string AdditionalGuidance,
    int EstimatedPromptTokens,
    bool OlderHistoryCompacted);

/// <summary>
/// Builds temporally isolated, token-budget-aware prompt contexts and change-detection
/// fingerprints for overnight batch writing:
/// - Strictly separates actual past events (from written episodes) from upcoming planned outlines.
/// - Never treats unwritten episodes' OutlineMemo as established facts.
/// - Prioritizes immediate previous episode tail + recent summaries, compacting older history when needed.
/// - Never silently truncates active Story Bible or the current episode's OutlineMemo.
/// </summary>
public static class BatchContextBuilder
{
    internal const int DefaultRecentSummaryWindow = 5;
    internal const int DefaultImmediateTailChars = 1200;
    internal const int DefaultOlderSummaryChars = 240;
    internal const int CompactRecentSummaryWindow = 2;
    internal const int CompactImmediateTailChars = 500;
    internal const int CompactOldSummaryChars = 120;
    internal const int DraftPromptFrameTokens = 800;
    private const int MinOutputHeadroomTokens = 512;

    public static BatchDraftContextBuildResult BuildDraftContext(
        NovelProject novel,
        IReadOnlyList<NovelEpisode> allOrderedEpisodes,
        NovelEpisode targetEpisode,
        int? effectiveContextLengthTokens = null,
        string? modelName = null)
    {
        var loc = LocalizationService.Instance;
        var targetIndex = -1;
        for (var i = 0; i < allOrderedEpisodes.Count; i++)
        {
            if (string.Equals(allOrderedEpisodes[i].Id, targetEpisode.Id, StringComparison.Ordinal))
            {
                targetIndex = i;
                break;
            }
        }

        // Only strictly preceding episodes that ALREADY have written prose count as past events!
        var pastWritten = (targetIndex > 0 ? allOrderedEpisodes.Take(targetIndex) : [])
            .Where(e => !string.IsNullOrWhiteSpace(e.BodyText))
            .ToList();

        // Future episodes strictly AFTER targetIndex (used ONLY as anti-spoiler boundaries, NEVER as past facts)
        var upcomingPlanned = (targetIndex >= 0 && targetIndex + 1 < allOrderedEpisodes.Count
            ? allOrderedEpisodes.Skip(targetIndex + 1)
            : [])
            .Where(e => !string.IsNullOrWhiteSpace(e.Title) || !string.IsNullOrWhiteSpace(e.OutlineMemo))
            .Take(2)
            .ToList();

        var coreBible = StoryBibleService.BuildPromptContext(novel, previousEpisodes: null, includeResolvedForeshadowing: false);

        // Pass 1: Full fidelity (recent summaries + immediate previous tail + anti-spoiler boundaries)
        var fullContext = AssembleContext(
            coreBible,
            pastWritten,
            recentWindow: DefaultRecentSummaryWindow,
            immediateTailChars: DefaultImmediateTailChars,
            compactOldChars: DefaultOlderSummaryChars,
            includeOlderDigest: true);

        var fullGuidance = BuildBatchGuidance(upcomingPlanned, loc);
        var estimatedFull = EstimateDraftTokens(fullContext, fullGuidance, targetEpisode.OutlineMemo, novel.Bible.StyleGuide, modelName);

        if (!effectiveContextLengthTokens.HasValue || effectiveContextLengthTokens.Value <= 0)
        {
            return new BatchDraftContextBuildResult(fullContext, fullGuidance, estimatedFull, OlderHistoryCompacted: false);
        }

        var maxAllowedPromptTokens = effectiveContextLengthTokens.Value - MinOutputHeadroomTokens;
        if (estimatedFull <= maxAllowedPromptTokens)
        {
            return new BatchDraftContextBuildResult(fullContext, fullGuidance, estimatedFull, OlderHistoryCompacted: false);
        }

        // Pass 2: Compact older episode history & shorten immediate tail, keeping 100% of Story Bible & current OutlineMemo
        var compactContext = AssembleContext(
            coreBible,
            pastWritten,
            recentWindow: CompactRecentSummaryWindow,
            immediateTailChars: CompactImmediateTailChars,
            compactOldChars: CompactOldSummaryChars,
            includeOlderDigest: true);

        var estimatedCompact = EstimateDraftTokens(compactContext, fullGuidance, targetEpisode.OutlineMemo, novel.Bible.StyleGuide, modelName);
        if (estimatedCompact <= maxAllowedPromptTokens)
        {
            return new BatchDraftContextBuildResult(compactContext, fullGuidance, estimatedCompact, OlderHistoryCompacted: true);
        }

        // Pass 3: Keep only immediate previous episode summary (drop distant older digest), still NEVER truncating Story Bible or OutlineMemo
        var minimalHistoryContext = AssembleContext(
            coreBible,
            pastWritten,
            recentWindow: 1,
            immediateTailChars: 0,
            compactOldChars: 0,
            includeOlderDigest: false);

        var estimatedMinimal = EstimateDraftTokens(minimalHistoryContext, fullGuidance, targetEpisode.OutlineMemo, novel.Bible.StyleGuide, modelName);
        if (estimatedMinimal <= maxAllowedPromptTokens)
        {
            return new BatchDraftContextBuildResult(minimalHistoryContext, fullGuidance, estimatedMinimal, OlderHistoryCompacted: true);
        }

        // Mandatory Story Bible + current OutlineMemo cannot fit -> NEVER silently truncate!
        throw new OllamaContextOverflowException(
            loc.Format(
                "Batch.Error.ContextOverflow",
                targetEpisode.DisplayTitle,
                estimatedMinimal,
                effectiveContextLengthTokens.Value),
            estimatedMinimal,
            effectiveContextLengthTokens.Value,
            effectiveContextLengthTokens);
    }

    /// <summary>
    /// Returns strictly preceding written episodes (up to maxCount) for temporal isolation in post-checks.
    /// </summary>
    public static List<NovelEpisode> GetPrecedingWrittenEpisodes(
        IReadOnlyList<NovelEpisode> allOrderedEpisodes,
        string targetEpisodeId,
        int? maxCount = null)
    {
        var idx = -1;
        for (var i = 0; i < allOrderedEpisodes.Count; i++)
        {
            if (string.Equals(allOrderedEpisodes[i].Id, targetEpisodeId, StringComparison.Ordinal))
            {
                idx = i;
                break;
            }
        }

        if (idx <= 0)
        {
            return [];
        }

        var preceding = allOrderedEpisodes
            .Take(idx)
            .Where(e => !string.IsNullOrWhiteSpace(e.BodyText))
            .ToList();

        if (maxCount.HasValue && preceding.Count > maxCount.Value)
        {
            return preceding.Skip(preceding.Count - maxCount.Value).ToList();
        }

        return preceding;
    }

    public static string ComputeStoryBibleFingerprint(NovelProject novel)
    {
        var sb = new StringBuilder();
        sb.Append(novel.Title).Append('\n')
          .Append(novel.Synopsis).Append('\n')
          .Append(novel.Bible.WorldSetting).Append('\n')
          .Append(novel.Bible.StyleGuide).Append('\n')
          .Append(novel.Bible.ArtStyleHint).Append('\n');

        foreach (var c in novel.Bible.Characters.Where(c => c.IsEnabled))
        {
            sb.Append("C|").Append(c.Name).Append('|').Append(c.Role).Append('|')
              .Append(c.AgeOrGeneration).Append('|').Append(c.Gender).Append('|').Append(c.Species).Append('|')
              .Append(c.Appearance).Append('|').Append(c.Personality).Append('|')
              .Append(c.SpeechStyle).Append('|').Append(c.Abilities).Append('|')
              .Append(c.CurrentStatusAndChanges).Append('\n');
        }
        foreach (var r in novel.Bible.Relationships.Where(r => r.IsEnabled))
        {
            sb.Append("R|").Append(r.FromCharacterName).Append('|').Append(r.ToCharacterName)
              .Append('|').Append(r.RelationType).Append('|').Append(r.Description).Append('\n');
        }
        foreach (var l in novel.Bible.LoreEntries.Where(l => l.IsEnabled))
        {
            sb.Append("L|").Append(l.Name).Append('|').Append(l.Category).Append('|')
              .Append(l.Summary).Append('|').Append(l.Details).Append('\n');
        }
        foreach (var t in novel.Bible.TimelineEvents.Where(t => t.IsEnabled))
        {
            sb.Append("T|").Append(t.EpisodeLabel).Append('|').Append(t.Title).Append('|')
              .Append(t.Description).Append('|').Append(t.CharacterChanges).Append('\n');
        }
        foreach (var f in novel.Bible.Foreshadowings)
        {
            sb.Append("F|").Append(f.Title).Append('|').Append(f.Status).Append('|')
              .Append(f.Description).Append('|').Append(f.ResolutionNotes).Append('\n');
        }

        return ComputeTextSha256(sb.ToString());
    }

    public static string ComputeEpisodeOutlineFingerprint(NovelEpisode episode)
    {
        var normalized = $"{episode.Title?.Trim()}\n{episode.TargetWordCount}\n{episode.OutlineMemo?.Trim()}";
        return ComputeTextSha256(normalized);
    }

    public static string ComputeTextSha256(string? text)
    {
        var bytes = Encoding.UTF8.GetBytes(text ?? string.Empty);
        var hash = SHA256.HashData(bytes);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static string AssembleContext(
        string coreBible,
        List<NovelEpisode> pastWritten,
        int recentWindow,
        int immediateTailChars,
        int compactOldChars,
        bool includeOlderDigest)
    {
        var loc = LocalizationService.Instance;
        var sb = new StringBuilder();
        sb.AppendLine(coreBible);

        if (pastWritten.Count == 0)
        {
            return sb.ToString().Trim();
        }

        var recentStart = Math.Max(0, pastWritten.Count - recentWindow);
        var older = pastWritten.Take(recentStart).ToList();
        var recent = pastWritten.Skip(recentStart).ToList();

        if (includeOlderDigest && older.Count > 0 && compactOldChars > 0)
        {
            sb.AppendLine();
            sb.AppendLine(loc.GetPrompt("Batch.Context.OlderDigestHeading"));
            foreach (var ep in older)
            {
                var brief = !string.IsNullOrWhiteSpace(ep.Summary)
                    ? TruncateSingleLine(ep.Summary, compactOldChars)
                    : TruncateSingleLine(ep.BodyText, compactOldChars);
                sb.AppendLine($"- {ep.EpisodeLabel} \"{ep.DisplayTitle}\": {brief}");
            }
        }

        if (recent.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine(loc.GetPrompt("Batch.Context.RecentActualHeading"));
            foreach (var ep in recent)
            {
                var summary = !string.IsNullOrWhiteSpace(ep.Summary)
                    ? ep.Summary.Trim()
                    : TruncateSingleLine(ep.BodyText, 240);
                sb.AppendLine($"- **{ep.EpisodeLabel} \"{ep.DisplayTitle}\"**: {summary}");
                if (!string.IsNullOrWhiteSpace(ep.KeyEventsAndChanges))
                {
                    sb.AppendLine(loc.FormatPrompt("Bible.Context.EpisodeKeyEvents", ep.KeyEventsAndChanges.Trim()));
                }
            }
        }

        if (immediateTailChars > 0)
        {
            var prev = pastWritten[^1];
            var tail = ExtractTail(prev.BodyText, immediateTailChars);
            if (!string.IsNullOrWhiteSpace(tail))
            {
                sb.AppendLine();
                sb.AppendLine(loc.FormatPrompt("Batch.Context.ImmediatePrevTailHeading", prev.EpisodeLabel, prev.DisplayTitle));
                sb.AppendLine(tail);
            }
        }

        return sb.ToString().Trim();
    }

    private static string BuildBatchGuidance(List<NovelEpisode> upcomingPlanned, LocalizationService loc)
    {
        var sb = new StringBuilder();
        sb.AppendLine(loc.GetPrompt("Batch.Draft.ContinuityBoundaryRule"));

        if (upcomingPlanned.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine(loc.GetPrompt("Batch.Draft.FutureSpoilerGuardHeading"));
            foreach (var future in upcomingPlanned)
            {
                var brief = TruncateSingleLine(future.OutlineMemo, 140);
                sb.AppendLine($"- {future.EpisodeLabel} \"{future.DisplayTitle}\": {brief}");
            }
        }

        return sb.ToString().Trim();
    }

    private static int EstimateDraftTokens(string context, string guidance, string outlineMemo, string? styleGuide, string? modelName)
    {
        // Single chat framing overhead (+64) + Draft.Prompt framing (~800) + 2nd StyleGuide insertion in Draft.Prompt rules
        return OllamaClient.ChatFramingOverheadTokens
               + DraftPromptFrameTokens
               + OllamaClient.EstimateRawTextTokenCount(context, modelName)
               + OllamaClient.EstimateRawTextTokenCount(guidance, modelName)
               + OllamaClient.EstimateRawTextTokenCount(outlineMemo, modelName)
               + OllamaClient.EstimateRawTextTokenCount(styleGuide, modelName);
    }

    private static string ExtractTail(string? body, int maxChars)
    {
        if (string.IsNullOrWhiteSpace(body) || maxChars <= 0)
        {
            return string.Empty;
        }

        var trimmed = body.Trim();
        if (trimmed.Length <= maxChars)
        {
            return trimmed;
        }

        var slice = trimmed[^maxChars..];
        var newlineIdx = slice.IndexOf('\n');
        return newlineIdx > 0 && newlineIdx < slice.Length - 80
            ? slice[(newlineIdx + 1)..].TrimStart()
            : slice;
    }

    private static string TruncateSingleLine(string? text, int maxChars)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var compact = text.Replace("\r", " ").Replace("\n", " ").Trim();
        return compact.Length <= maxChars ? compact : compact[..maxChars] + "...";
    }
}
