using System.Text;
using AINovelGarden.Models;

namespace AINovelGarden.Services;

public sealed record PlotGrowthContextBuildResult(
    string AssembledContext,
    int EstimatedPromptTokens,
    bool ShouldCompactHistory,
    int IncludedRecentTurnCount);

/// <summary>
/// Builds 3-tier token-budget-aware prompt context for Plot Growth:
/// - Tier 1 (Mandatory, NEVER silently truncated): Scale target, volume/arc-balance diagnosis,
///   CoreSeedPlot, all adopted PlotBeats (marking locked/core beats), adopted new characters,
///   and confirmed Consultation Mode constraints.
/// - Tier 2 (Variable): active Story Bible, rejected proposal notes (preventing repeat ideas), rolling digest.
/// - Tier 3 (Variable): recent dialogue turns.
/// </summary>
public static class PlotGrowthContextBuilder
{
    private const int DefaultRecentTurnWindow = 8;
    private const int PromptOverheadTokens = 700;
    private const int MinOutputHeadroomTokens = 900;

    public static PlotGrowthContextBuildResult BuildContext(
        NovelProject novel,
        PlotGrowthSession session,
        ConsultationSession? consultationSession,
        IReadOnlyList<NovelEpisode>? existingEpisodes,
        string? latestUserMessage,
        int? effectiveContextLengthTokens = null)
    {
        session.EnsureNonNullMembers();
        var loc = LocalizationService.Instance;

        var tier1 = BuildTier1Block(session, consultationSession, loc);
        var rejectedBlock = BuildRejectedBlock(session, loc);
        var digestBlock = BuildDigestBlock(session.Digest, loc);
        var bibleFull = session.IncludeExistingBibleAndConcept
            ? BuildExistingBibleBlock(novel, existingEpisodes, compact: false, loc)
            : string.Empty;
        var bibleCompact = session.IncludeExistingBibleAndConcept
            ? BuildExistingBibleBlock(novel, existingEpisodes, compact: true, loc)
            : string.Empty;

        var uncompactedTurns = session.Messages.Where(m => !m.IsCompactedIntoDigest).ToList();
        var latestTokens = OllamaClient.EstimateTokenCount(latestUserMessage ?? string.Empty);

        if (!effectiveContextLengthTokens.HasValue || effectiveContextLengthTokens.Value <= 0)
        {
            var recent = uncompactedTurns.TakeLast(DefaultRecentTurnWindow).ToList();
            var assembled = Assemble(tier1, bibleFull, rejectedBlock, digestBlock, recent, loc);
            var est = PromptOverheadTokens + OllamaClient.EstimateTokenCount(assembled) + latestTokens;
            return new PlotGrowthContextBuildResult(assembled, est, uncompactedTurns.Count >= 12, recent.Count);
        }

        var maxAllowed = effectiveContextLengthTokens.Value - MinOutputHeadroomTokens;
        var compactTrigger = (int)(maxAllowed * 0.70);

        foreach (var win in new[] { DefaultRecentTurnWindow, 4, 2, 0 })
        {
            var recent = win > 0 ? uncompactedTurns.TakeLast(win).ToList() : [];
            var assembled = Assemble(tier1, bibleFull, rejectedBlock, digestBlock, recent, loc);
            var est = PromptOverheadTokens + OllamaClient.EstimateTokenCount(assembled) + latestTokens;
            if (est <= maxAllowed)
            {
                var shouldCompact = uncompactedTurns.Count >= 12 || (est >= compactTrigger && uncompactedTurns.Count > 6);
                return new PlotGrowthContextBuildResult(assembled, est, shouldCompact, recent.Count);
            }
        }

        foreach (var win in new[] { 4, 2, 0 })
        {
            var recent = win > 0 ? uncompactedTurns.TakeLast(win).ToList() : [];
            var assembled = Assemble(tier1, bibleCompact, rejectedBlock, digestBlock, recent, loc);
            var est = PromptOverheadTokens + OllamaClient.EstimateTokenCount(assembled) + latestTokens;
            if (est <= maxAllowed)
            {
                return new PlotGrowthContextBuildResult(assembled, est, uncompactedTurns.Count > 6, recent.Count);
            }
        }

        {
            var assembled = Assemble(tier1, string.Empty, rejectedBlock, digestBlock, [], loc);
            var est = PromptOverheadTokens + OllamaClient.EstimateTokenCount(assembled) + latestTokens;
            if (est <= maxAllowed)
            {
                return new PlotGrowthContextBuildResult(assembled, est, uncompactedTurns.Count > 6, 0);
            }
        }

        var tier1Tokens = PromptOverheadTokens + OllamaClient.EstimateTokenCount(tier1) + latestTokens;
        throw new OllamaContextOverflowException(
            loc.Format("Consult.Error.ContextOverflow", tier1Tokens, effectiveContextLengthTokens.Value),
            tier1Tokens,
            effectiveContextLengthTokens.Value,
            effectiveContextLengthTokens);
    }

    private static string BuildTier1Block(
        PlotGrowthSession session,
        ConsultationSession? consultationSession,
        LocalizationService loc)
    {
        var sb = new StringBuilder();
        var progress = PlotGrowthService.ComputeProgress(session);

        sb.AppendLine(loc.GetPrompt("Prompt.PlotGrowth.ScaleHeading"));
        sb.AppendLine($"- Target per episode: {session.ScaleTarget.TargetWordsPerEpisode} chars");
        sb.AppendLine($"- Target episode count: {session.ScaleTarget.TargetEpisodeCount} episodes (Total ~{session.ScaleTarget.TargetWordsPerEpisode * session.ScaleTarget.TargetEpisodeCount} chars)");
        sb.AppendLine($"- Current grown volume: {progress.CurrentEpisodes:0.0} / {progress.TargetEpisodes} episodes (Missing: {progress.MissingEpisodes:0.0} episodes)");
        sb.AppendLine("- Arc stage balance: " + string.Join(", ",
            progress.StageBalances.Select(s => $"{s.Stage}={s.CurrentEpisodes:0.0}/{s.IdealEpisodes:0.0}" + (s.IsUnderweight ? "(LOW)" : ""))));
        sb.AppendLine();

        if (!string.IsNullOrWhiteSpace(session.CoreSeedPlot))
        {
            sb.AppendLine(loc.GetPrompt("Prompt.PlotGrowth.SeedHeading"));
            sb.AppendLine(session.CoreSeedPlot.Trim());
            sb.AppendLine();
        }

        sb.AppendLine(loc.GetPrompt("Prompt.PlotGrowth.BeatsHeading"));
        if (session.Beats.Count == 0)
        {
            sb.AppendLine("(No beats added yet)");
        }
        else
        {
            foreach (var b in session.Beats.OrderBy(x => x.Order))
            {
                var flags = (b.IsCoreSeed ? " [CORE]" : "") + (b.IsConfirmed ? " [LOCKED]" : "");
                var chars = b.InvolvedCharacters.Count > 0 ? $" | Characters: {string.Join(", ", b.InvolvedCharacters)}" : "";
                sb.AppendLine($"- [id={b.Id} stage={b.ArcStage} angle={b.Angle} ep={b.EstimatedEpisodes:0.0}]{flags} {b.Title}: {b.Summary}{chars}");
            }
        }

        if (session.AdoptedCharacters.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine(loc.GetPrompt("Prompt.PlotGrowth.AdoptedCharactersHeading"));
            foreach (var c in session.AdoptedCharacters)
            {
                sb.AppendLine($"- {c.Name} [{c.Role}]: {c.Personality} | {c.SpeechStyle} | Impact: {c.StoryImpact}");
            }
        }

        // Include confirmed constraints from Consultation Mode if enabled
        if (session.IncludeExistingBibleAndConcept && consultationSession is not null)
        {
            var confirmedLines = ExtractConfirmedConceptLines(consultationSession.Concept);
            if (confirmedLines.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine(loc.GetPrompt("Prompt.ConsultMode.ConfirmedHeading"));
                foreach (var line in confirmedLines) sb.AppendLine(line);
            }
        }

        return sb.ToString().Trim();
    }

    private static List<string> ExtractConfirmedConceptLines(NovelConceptDocument concept)
    {
        var list = new List<string>();
        if (concept.Title.IsConfirmed && !string.IsNullOrWhiteSpace(concept.Title.Value)) list.Add($"- [Title]: {concept.Title.Value}");
        if (concept.Genre.IsConfirmed && !string.IsNullOrWhiteSpace(concept.Genre.Value)) list.Add($"- [Genre]: {concept.Genre.Value}");
        if (concept.ThemeAndHook.IsConfirmed && !string.IsNullOrWhiteSpace(concept.ThemeAndHook.Value)) list.Add($"- [ThemeAndHook]: {concept.ThemeAndHook.Value}");
        if (concept.Synopsis.IsConfirmed && !string.IsNullOrWhiteSpace(concept.Synopsis.Value)) list.Add($"- [Synopsis]: {concept.Synopsis.Value}");
        if (concept.EndingPlan.IsConfirmed && !string.IsNullOrWhiteSpace(concept.EndingPlan.Value)) list.Add($"- [EndingPlan]: {concept.EndingPlan.Value}");
        if (concept.WorldSetting.IsConfirmed && !string.IsNullOrWhiteSpace(concept.WorldSetting.Value)) list.Add($"- [WorldSetting]: {concept.WorldSetting.Value}");
        if (concept.StyleGuide.IsConfirmed && !string.IsNullOrWhiteSpace(concept.StyleGuide.Value)) list.Add($"- [StyleGuide]: {concept.StyleGuide.Value}");
        foreach (var c in concept.Characters.Where(x => x.IsConfirmed))
        {
            list.Add($"- [Character] {c.DisplayName} [{c.Role}]: {c.Personality} {c.Notes}".TrimEnd());
        }
        foreach (var f in concept.Foreshadowings.Where(x => x.IsConfirmed))
        {
            list.Add($"- [Foreshadowing] {f.Title}: {f.Description}");
        }
        return list;
    }

    private static string BuildExistingBibleBlock(
        NovelProject novel,
        IReadOnlyList<NovelEpisode>? existingEpisodes,
        bool compact,
        LocalizationService loc)
    {
        var written = existingEpisodes is null
            ? []
            : NovelStructureOrder.OrderEpisodes(novel, existingEpisodes)
                .Where(e => !string.IsNullOrWhiteSpace(e.Summary) || (e.IsBodyLoaded && !string.IsNullOrWhiteSpace(e.BodyText)))
                .ToList();

        var hasContent = !string.IsNullOrWhiteSpace(novel.Synopsis)
                         || !string.IsNullOrWhiteSpace(novel.Bible.WorldSetting)
                         || !string.IsNullOrWhiteSpace(novel.Bible.StyleGuide)
                         || novel.Bible.Characters.Any(c => c.IsEnabled)
                         || novel.Bible.Relationships.Any(r => r.IsEnabled)
                         || novel.Bible.LoreEntries.Any(l => l.IsEnabled)
                         || written.Count > 0;
        if (!hasContent) return string.Empty;

        var text = StoryBibleService.BuildPromptContext(novel, compact ? written.TakeLast(3).ToList() : written, includeResolvedForeshadowing: false);
        if (compact && text.Length > 1800) text = text[..1800] + "…";
        return $"{loc.GetPrompt("Prompt.ConsultMode.ExistingNovelHeading")}\n{text}";
    }

    private static string BuildRejectedBlock(PlotGrowthSession session, LocalizationService loc)
    {
        if (session.RejectedProposalNotes.Count == 0) return string.Empty;
        var sb = new StringBuilder();
        sb.AppendLine(loc.GetPrompt("Prompt.PlotGrowth.RejectedHeading"));
        foreach (var note in session.RejectedProposalNotes.TakeLast(15))
        {
            sb.AppendLine($"- {note}");
        }
        return sb.ToString().Trim();
    }

    private static string BuildDigestBlock(ConsultationContextDigest digest, LocalizationService loc)
    {
        if (!digest.HasContent) return string.Empty;
        var sb = new StringBuilder();
        sb.AppendLine(loc.GetPrompt("Prompt.ConsultMode.DigestHeading"));
        if (!string.IsNullOrWhiteSpace(digest.SummaryText)) sb.AppendLine(digest.SummaryText.Trim());
        return sb.ToString().Trim();
    }

    private static string Assemble(
        string tier1,
        string bible,
        string rejected,
        string digest,
        IReadOnlyList<ConsultationTurn> recentTurns,
        LocalizationService loc)
    {
        var sb = new StringBuilder();
        sb.AppendLine(tier1);
        if (!string.IsNullOrWhiteSpace(bible)) { sb.AppendLine(); sb.AppendLine(bible); }
        if (!string.IsNullOrWhiteSpace(rejected)) { sb.AppendLine(); sb.AppendLine(rejected); }
        if (!string.IsNullOrWhiteSpace(digest)) { sb.AppendLine(); sb.AppendLine(digest); }
        if (recentTurns.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine(loc.GetPrompt("Prompt.ConsultMode.RecentTurnsHeading"));
            foreach (var t in recentTurns)
            {
                sb.AppendLine($"[{(t.IsAssistant ? "AI" : "User")}] {t.Content.Trim()}");
            }
        }
        return sb.ToString().Trim();
    }
}
