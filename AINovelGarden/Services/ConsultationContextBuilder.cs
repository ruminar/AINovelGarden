using System.Text;
using AINovelGarden.Models;

namespace AINovelGarden.Services;

public sealed record ConsultationContextBuildResult(
    string AssembledContext,
    int EstimatedPromptTokens,
    bool ShouldCompactHistory,
    int UncompactedTurnCount,
    int IncludedRecentTurnCount,
    bool ExistingNovelContextCompacted);

/// <summary>
/// Builds 3-tier token-budget-aware prompt contexts for Consultation Mode:
/// - Tier 1 (Mandatory, NEVER silently truncated): SeedPlot + current NovelConceptDocument
///   (explicitly split into CONFIRMED/LOCKED vs DRAFT/EDITABLE) + latest user message.
/// - Tier 2 (Variable): optional existing novel Story Bible / written episode summaries + rolling ConsultationContextDigest.
/// - Tier 3 (Variable): recent verbatim turns (progressively reduced to fit context length).
/// </summary>
public static class ConsultationContextBuilder
{
    public const int DefaultRecentTurnWindow = 10;
    public const int AutoCompactTurnThreshold = 12;
    public const int KeepRecentTurnsOnCompaction = 6;
    private const int PromptOverheadTokens = 650;
    private const int MinOutputHeadroomTokens = 768;

    public static ConsultationContextBuildResult BuildContext(
        NovelProject novel,
        ConsultationSession session,
        IReadOnlyList<NovelEpisode>? existingEpisodes,
        string? latestUserMessage,
        int? effectiveContextLengthTokens = null)
    {
        session.EnsureNonNullMembers();
        var loc = LocalizationService.Instance;

        var tier1Text = BuildTier1MandatoryConceptBlock(session, loc);
        var digestBlock = BuildDigestBlock(session.Digest, loc);
        var existingFullBlock = session.IncludeExistingNovelContext
            ? BuildExistingNovelContextBlock(novel, existingEpisodes, compact: false, loc)
            : string.Empty;
        var existingCompactBlock = session.IncludeExistingNovelContext
            ? BuildExistingNovelContextBlock(novel, existingEpisodes, compact: true, loc)
            : string.Empty;

        var uncompactedTurns = session.Messages
            .Where(m => !m.IsCompactedIntoDigest)
            .ToList();

        var latestMessageTokens = OllamaClient.EstimateTokenCount(latestUserMessage ?? string.Empty);

        // No explicit context limit (e.g. Antigravity CLI) -> full fidelity with recent window
        if (!effectiveContextLengthTokens.HasValue || effectiveContextLengthTokens.Value <= 0)
        {
            var recent = uncompactedTurns.TakeLast(DefaultRecentTurnWindow).ToList();
            var assembled = AssembleBlocks(tier1Text, existingFullBlock, digestBlock, recent, loc);
            var est = PromptOverheadTokens + OllamaClient.EstimateTokenCount(assembled) + latestMessageTokens;
            var shouldCompact = uncompactedTurns.Count >= AutoCompactTurnThreshold;
            return new ConsultationContextBuildResult(
                assembled,
                est,
                shouldCompact,
                uncompactedTurns.Count,
                recent.Count,
                ExistingNovelContextCompacted: false);
        }

        var maxAllowedPromptTokens = effectiveContextLengthTokens.Value - MinOutputHeadroomTokens;
        var compactTokenTrigger = (int)(maxAllowedPromptTokens * 0.70);

        // Pass 1: Full fidelity (existingFull + digest + up to 10 recent turns)
        int[] windowSteps = [DefaultRecentTurnWindow, 6, 4, 2, 0];
        foreach (var win in windowSteps)
        {
            var recent = win > 0 ? uncompactedTurns.TakeLast(win).ToList() : [];
            var assembled = AssembleBlocks(tier1Text, existingFullBlock, digestBlock, recent, loc);
            var est = PromptOverheadTokens + OllamaClient.EstimateTokenCount(assembled) + latestMessageTokens;
            if (est <= maxAllowedPromptTokens)
            {
                var shouldCompact = uncompactedTurns.Count >= AutoCompactTurnThreshold ||
                                    (est >= compactTokenTrigger && uncompactedTurns.Count > KeepRecentTurnsOnCompaction);
                return new ConsultationContextBuildResult(
                    assembled,
                    est,
                    shouldCompact,
                    uncompactedTurns.Count,
                    recent.Count,
                    ExistingNovelContextCompacted: false);
            }
        }

        // Pass 2: Compact existing novel context + digest + progressively shorter recent window
        foreach (var win in new[] { 6, 4, 2, 0 })
        {
            var recent = win > 0 ? uncompactedTurns.TakeLast(win).ToList() : [];
            var assembled = AssembleBlocks(tier1Text, existingCompactBlock, digestBlock, recent, loc);
            var est = PromptOverheadTokens + OllamaClient.EstimateTokenCount(assembled) + latestMessageTokens;
            if (est <= maxAllowedPromptTokens)
            {
                var shouldCompact = uncompactedTurns.Count > KeepRecentTurnsOnCompaction;
                return new ConsultationContextBuildResult(
                    assembled,
                    est,
                    shouldCompact,
                    uncompactedTurns.Count,
                    recent.Count,
                    ExistingNovelContextCompacted: !string.IsNullOrWhiteSpace(existingCompactBlock));
            }
        }

        // Pass 3: Tier 1 + Digest only (drop optional existing novel context if it was pushing over limit)
        {
            var assembled = AssembleBlocks(tier1Text, string.Empty, digestBlock, [], loc);
            var est = PromptOverheadTokens + OllamaClient.EstimateTokenCount(assembled) + latestMessageTokens;
            if (est <= maxAllowedPromptTokens)
            {
                return new ConsultationContextBuildResult(
                    assembled,
                    est,
                    ShouldCompactHistory: uncompactedTurns.Count > KeepRecentTurnsOnCompaction,
                    uncompactedTurns.Count,
                    IncludedRecentTurnCount: 0,
                    ExistingNovelContextCompacted: !string.IsNullOrWhiteSpace(existingFullBlock));
            }
        }

        // Tier 1 alone exceeds context limit -> NEVER silently truncate confirmed/mandatory concept!
        var tier1OnlyTokens = PromptOverheadTokens + OllamaClient.EstimateTokenCount(tier1Text) + latestMessageTokens;
        throw new OllamaContextOverflowException(
            loc.Format(
                "Consult.Error.ContextOverflow",
                tier1OnlyTokens,
                effectiveContextLengthTokens.Value),
            tier1OnlyTokens,
            effectiveContextLengthTokens.Value,
            effectiveContextLengthTokens);
    }

    public static List<ConsultationTurn> GetTurnsEligibleForCompaction(
        ConsultationSession session,
        int keepRecentTurns = KeepRecentTurnsOnCompaction)
    {
        session.EnsureNonNullMembers();
        var uncompacted = session.Messages.Where(m => !m.IsCompactedIntoDigest).ToList();
        var keep = Math.Max(0, keepRecentTurns);
        if (uncompacted.Count <= keep)
        {
            return [];
        }

        return uncompacted.Take(uncompacted.Count - keep).ToList();
    }

    public static void ApplyDigestCompaction(
        ConsultationSession session,
        IReadOnlyList<ConsultationTurn> compactedTurns,
        ConsultationDigestResult digestResult)
    {
        session.EnsureNonNullMembers();
        if (compactedTurns.Count == 0)
        {
            return;
        }

        var compactedIds = new HashSet<string>(compactedTurns.Select(t => t.Id), StringComparer.Ordinal);
        foreach (var msg in session.Messages)
        {
            if (compactedIds.Contains(msg.Id))
            {
                msg.IsCompactedIntoDigest = true;
            }
        }

        session.Digest.SummaryText = digestResult.SummaryText.Trim();
        session.Digest.KeyDecisions = digestResult.KeyDecisions
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim())
            .ToList();
        session.Digest.OpenQuestions = digestResult.OpenQuestions
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim())
            .ToList();
        session.Digest.CompactedUpToTurnId = compactedTurns[^1].Id;
        session.Digest.CompactedTurnCount = session.Messages.Count(m => m.IsCompactedIntoDigest);
        session.Digest.UpdatedAt = DateTimeOffset.Now;
    }

    private static string BuildTier1MandatoryConceptBlock(ConsultationSession session, LocalizationService loc)
    {
        var sb = new StringBuilder();
        var concept = session.Concept;

        if (!string.IsNullOrWhiteSpace(session.SeedPlot))
        {
            sb.AppendLine(loc.GetPrompt("Prompt.ConsultMode.SeedPlotHeading"));
            sb.AppendLine(session.SeedPlot.Trim());
            sb.AppendLine();
        }

        var confirmedSb = new StringBuilder();
        var draftSb = new StringBuilder();

        AppendScalarToBucket(confirmedSb, draftSb, "Title", concept.Title);
        AppendScalarToBucket(confirmedSb, draftSb, "Genre", concept.Genre);
        AppendScalarToBucket(confirmedSb, draftSb, "ThemeAndHook", concept.ThemeAndHook);
        AppendScalarToBucket(confirmedSb, draftSb, "Synopsis", concept.Synopsis);
        AppendScalarToBucket(confirmedSb, draftSb, "EndingPlan", concept.EndingPlan);
        AppendScalarToBucket(confirmedSb, draftSb, "WorldSetting", concept.WorldSetting);
        AppendScalarToBucket(confirmedSb, draftSb, "StyleGuide", concept.StyleGuide);
        AppendScalarToBucket(confirmedSb, draftSb, "ArtStyleHint", concept.ArtStyleHint);

        foreach (var c in concept.Characters)
        {
            var line = $"- [Character id={c.Id}] {c.DisplayName} ({c.Reading}) | Role: {c.Role} | Appearance: {c.Appearance} | Personality: {c.Personality} | Speech: {c.SpeechStyle} | Abilities: {c.Abilities} | Notes: {c.Notes}";
            (c.IsConfirmed ? confirmedSb : draftSb).AppendLine(line);
        }

        foreach (var r in concept.Relationships)
        {
            var line = $"- [Relationship id={r.Id}] {r.FromCharacterName} <-> {r.ToCharacterName} ({r.RelationType}): {r.Description}";
            (r.IsConfirmed ? confirmedSb : draftSb).AppendLine(line);
        }

        foreach (var l in concept.LoreEntries)
        {
            var line = $"- [Lore id={l.Id}] [{l.Category}] {l.Name}: {l.Summary} {l.Details}".TrimEnd();
            (l.IsConfirmed ? confirmedSb : draftSb).AppendLine(line);
        }

        foreach (var f in concept.Foreshadowings)
        {
            var line = $"- [Foreshadowing id={f.Id}] {f.Title}: {f.Description} (Plant: {f.PlannedPlantPoint} / Payoff: {f.PlannedPayoffPoint})";
            (f.IsConfirmed ? confirmedSb : draftSb).AppendLine(line);
        }

        foreach (var ch in concept.ChapterPlans.OrderBy(x => x.Order))
        {
            var target = ch.IsConfirmed ? confirmedSb : draftSb;
            target.AppendLine($"- [ChapterPlan id={ch.Id}] {ch.Title}: {ch.Summary}");
            foreach (var ep in ch.Episodes.OrderBy(x => x.Order))
            {
                var epTarget = (ch.IsConfirmed || ep.IsConfirmed) ? confirmedSb : draftSb;
                var lockMark = ep.IsConfirmed ? " [LOCKED]" : string.Empty;
                epTarget.AppendLine($"  - [Episode id={ep.Id}]{lockMark} {ep.Title} (~{ep.TargetWordCount} chars): {ep.OutlineMemo}");
            }
        }

        if (confirmedSb.Length > 0)
        {
            sb.AppendLine(loc.GetPrompt("Prompt.ConsultMode.ConfirmedHeading"));
            sb.Append(confirmedSb);
            sb.AppendLine();
        }

        sb.AppendLine(loc.GetPrompt("Prompt.ConsultMode.DraftHeading"));
        if (draftSb.Length > 0)
        {
            sb.Append(draftSb);
        }
        else
        {
            sb.AppendLine("(None yet)");
        }

        return sb.ToString().Trim();
    }

    private static void AppendScalarToBucket(StringBuilder confirmed, StringBuilder draft, string key, LockableTextField field)
    {
        if (string.IsNullOrWhiteSpace(field.Value) && !field.IsConfirmed)
        {
            return;
        }

        var target = field.IsConfirmed ? confirmed : draft;
        target.AppendLine($"- [{key}]: {field.Value.Trim()}");
    }

    private static string BuildExistingNovelContextBlock(
        NovelProject novel,
        IReadOnlyList<NovelEpisode>? existingEpisodes,
        bool compact,
        LocalizationService loc)
    {
        var writtenEpisodes = existingEpisodes is null
            ? []
            : NovelStructureOrder.OrderEpisodes(novel, existingEpisodes)
                .Where(e => !string.IsNullOrWhiteSpace(e.Summary) || (e.IsBodyLoaded && !string.IsNullOrWhiteSpace(e.BodyText)))
                .ToList();

        var hasBible = !string.IsNullOrWhiteSpace(novel.Synopsis)
                       || !string.IsNullOrWhiteSpace(novel.Bible.WorldSetting)
                       || !string.IsNullOrWhiteSpace(novel.Bible.StyleGuide)
                       || novel.Bible.Characters.Any(c => c.IsEnabled)
                       || novel.Bible.Relationships.Any(r => r.IsEnabled)
                       || novel.Bible.LoreEntries.Any(l => l.IsEnabled)
                       || novel.Bible.Foreshadowings.Any(f => f.Status != ForeshadowingStatus.Resolved)
                       || writtenEpisodes.Count > 0;
        if (!hasBible)
        {
            return string.Empty;
        }

        var sb = new StringBuilder();
        sb.AppendLine(loc.GetPrompt("Prompt.ConsultMode.ExistingNovelHeading"));
        var bibleText = StoryBibleService.BuildPromptContext(
            novel,
            previousEpisodes: compact ? writtenEpisodes.TakeLast(3).ToList() : writtenEpisodes,
            includeResolvedForeshadowing: false);
        sb.AppendLine(compact && bibleText.Length > 2000 ? bibleText[..2000] + "…" : bibleText);
        return sb.ToString().Trim();
    }

    private static string BuildDigestBlock(ConsultationContextDigest digest, LocalizationService loc)
    {
        if (!digest.HasContent)
        {
            return string.Empty;
        }

        var sb = new StringBuilder();
        sb.AppendLine(loc.GetPrompt("Prompt.ConsultMode.DigestHeading"));
        if (!string.IsNullOrWhiteSpace(digest.SummaryText))
        {
            sb.AppendLine(digest.SummaryText.Trim());
        }
        if (digest.KeyDecisions.Count > 0)
        {
            sb.AppendLine("Key Decisions:");
            foreach (var d in digest.KeyDecisions)
            {
                sb.AppendLine($"- {d}");
            }
        }
        if (digest.OpenQuestions.Count > 0)
        {
            sb.AppendLine("Open Questions:");
            foreach (var q in digest.OpenQuestions)
            {
                sb.AppendLine($"- {q}");
            }
        }
        return sb.ToString().Trim();
    }

    private static string AssembleBlocks(
        string tier1,
        string existingNovelBlock,
        string digestBlock,
        IReadOnlyList<ConsultationTurn> recentTurns,
        LocalizationService loc)
    {
        var sb = new StringBuilder();
        sb.AppendLine(tier1);

        if (!string.IsNullOrWhiteSpace(existingNovelBlock))
        {
            sb.AppendLine();
            sb.AppendLine(existingNovelBlock);
        }

        if (!string.IsNullOrWhiteSpace(digestBlock))
        {
            sb.AppendLine();
            sb.AppendLine(digestBlock);
        }

        if (recentTurns.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine(loc.GetPrompt("Prompt.ConsultMode.RecentTurnsHeading"));
            foreach (var turn in recentTurns)
            {
                var role = turn.IsAssistant ? "AI" : "User";
                sb.AppendLine($"[{role}] {turn.Content.Trim()}");
            }
        }

        return sb.ToString().Trim();
    }
}
