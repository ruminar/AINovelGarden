using System.Text;
using AINovelGarden.Models;

namespace AINovelGarden.Services;

public sealed record PlotArcStageBalance(
    PlotArcStage Stage,
    double CurrentEpisodes,
    double IdealEpisodes,
    int BeatCount,
    bool IsUnderweight);

public sealed record PlotGrowthProgressSummary(
    double CurrentEpisodes,
    int TargetEpisodes,
    int TargetWordsPerEpisode,
    double MissingEpisodes,
    double CoveragePercent,
    bool IsUnderfed,
    bool IsOverloaded,
    PlotArcStage RecommendedFocusStage,
    IReadOnlyList<PlotArcStageBalance> StageBalances);

public sealed class PlotGrowthHandoffOptions
{
    public bool SendToConsultationMode { get; set; } = true;
    public bool SendToBatchDraft { get; set; } = true;
    public bool SendToNovelTree { get; set; } = false;
    public bool SyncAdoptedCharactersToConsultation { get; set; } = true;
    public bool SyncAdoptedCharactersToStoryBible { get; set; } = true;
}

public sealed class PlotGrowthHandoffResult
{
    public int AddedConsultationChapters { get; set; }
    public int SkippedConfirmedConsultationChapters { get; set; }
    public int SyncedConsultationCharacters { get; set; }
    public int AddedStoryBibleCharacters { get; set; }
    public bool BatchDraftUpdated { get; set; }
    public int AddedBatchPlanItems { get; set; }
    public int AddedTreeChapters { get; set; }
    public int AddedTreeEpisodes { get; set; }
    public int SkippedWrittenEpisodes { get; set; }
}

/// <summary>
/// Manages Plot Growth beats, AI episode & character proposals, rejection memory,
/// 5-stage arc progress diagnostics, mechanical structuring, and safe 3-route handoff
/// to Consultation Mode, Batch Writing, and Novel Tree.
/// </summary>
public static class PlotGrowthService
{
    private const int MaxRejectedNotes = 20;

    private static readonly (PlotArcStage Stage, double Weight)[] IdealArcWeights =
    [
        (PlotArcStage.Opening, 0.15),
        (PlotArcStage.Development, 0.30),
        (PlotArcStage.TurningPoint, 0.20),
        (PlotArcStage.Climax, 0.25),
        (PlotArcStage.Ending, 0.10)
    ];

    public static void EnsureCoreSeedBeat(PlotGrowthSession session)
    {
        session.EnsureNonNullMembers();
        var seed = session.CoreSeedPlot.Trim();
        if (string.IsNullOrWhiteSpace(seed))
        {
            return;
        }

        var existingCore = session.Beats.FirstOrDefault(b => b.IsCoreSeed);
        if (existingCore is not null)
        {
            if (string.IsNullOrWhiteSpace(existingCore.Summary))
            {
                existingCore.Summary = seed;
            }
            return;
        }

        var firstLine = seed.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? seed;
        var title = firstLine.Length > 32 ? firstLine[..32] + "…" : firstLine;
        session.Beats.Insert(0, new PlotBeat
        {
            Order = 0,
            IsCoreSeed = true,
            IsConfirmed = true,
            Angle = PlotExpansionAngle.FreeIdea,
            ArcStage = PlotArcStage.Opening,
            EstimatedEpisodes = 1.0,
            Title = title,
            Summary = seed,
            StoryValue = LocalizationService.Instance.Get("PlotGrowth.Beat.CoreSeedValue"),
            Source = PlotBeatSource.Seed
        });
        ReindexBeatOrders(session);
    }

    /// <summary>
    /// Applies AI-expanded seed beats to the session without ever deleting or overwriting
    /// existing confirmed (locked) beats or non-seed user/AI beats.
    /// Replaces only unlocked previously seed-derived beats so re-expansion stays clean.
    /// </summary>
    public static int ApplyExpandedSeedBeats(
        PlotGrowthSession session,
        IReadOnlyList<PlotBeat> expandedBeats)
    {
        session.EnsureNonNullMembers();
        if (expandedBeats is null || expandedBeats.Count == 0)
        {
            return 0;
        }

        // Remove only UNLOCKED previously seed-derived beats; preserve ALL confirmed beats and non-seed beats
        session.Beats.RemoveAll(b => !b.IsConfirmed && (b.IsCoreSeed || b.Source == PlotBeatSource.Seed));

        var confirmedKeys = new HashSet<string>(
            session.Beats
                .Where(b => b.IsConfirmed)
                .Select(b => $"{b.Title.Trim()}|{b.Summary.Trim()}"),
            StringComparer.OrdinalIgnoreCase);

        var added = 0;
        var insertIndex = 0;
        // Place newly expanded seed beats after any leading confirmed core-seed beats, before other beats
        while (insertIndex < session.Beats.Count && session.Beats[insertIndex].IsConfirmed && session.Beats[insertIndex].IsCoreSeed)
        {
            insertIndex++;
        }

        foreach (var rawBeat in expandedBeats)
        {
            var title = (rawBeat.Title ?? string.Empty).Trim();
            var summary = (rawBeat.Summary ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(summary))
            {
                continue;
            }
            if (string.IsNullOrWhiteSpace(title))
            {
                title = summary.Length > 32 ? summary[..32] + "…" : summary;
            }

            var key = $"{title}|{summary}";
            if (confirmedKeys.Contains(key))
            {
                continue;
            }

            var beat = new PlotBeat
            {
                IsCoreSeed = true,
                IsConfirmed = false,
                Angle = rawBeat.Angle,
                ArcStage = rawBeat.ArcStage,
                EstimatedEpisodes = Math.Clamp(rawBeat.EstimatedEpisodes <= 0 ? 1.0 : rawBeat.EstimatedEpisodes, 0.5, 5.0),
                Title = title,
                Summary = summary,
                StoryValue = string.IsNullOrWhiteSpace(rawBeat.StoryValue)
                    ? LocalizationService.Instance.Get("PlotGrowth.Beat.CoreSeedValue")
                    : rawBeat.StoryValue.Trim(),
                InvolvedCharacters = rawBeat.InvolvedCharacters?.Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.Trim()).Distinct(StringComparer.Ordinal).ToList() ?? [],
                Source = PlotBeatSource.Seed
            };

            session.Beats.Insert(insertIndex++, beat);
            added++;
        }

        if (added > 0)
        {
            ReindexBeatOrders(session);
            session.UpdatedAt = DateTimeOffset.Now;
        }

        return added;
    }

    /// <summary>
    /// Enqueues characters explicitly extracted from the seed plot into PendingCharacterProposals,
    /// skipping any character already present in AdoptedCharacters, PendingCharacterProposals,
    /// active Story Bible characters, or Consultation Concept characters.
    /// </summary>
    public static int EnqueueSeedCharacterProposals(
        PlotGrowthSession session,
        NovelProject novel,
        ConsultationSession? consultationSession,
        IReadOnlyList<PlotCharacterProposal>? proposals)
    {
        session.EnsureNonNullMembers();
        if (proposals is null || proposals.Count == 0)
        {
            return 0;
        }

        var existingNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in session.AdoptedCharacters)
            if (!string.IsNullOrWhiteSpace(c.Name)) existingNames.Add(c.Name.Trim());
        foreach (var p in session.PendingCharacterProposals.Where(p => p.Status == PlotProposalStatus.Pending))
            if (!string.IsNullOrWhiteSpace(p.Name)) existingNames.Add(p.Name.Trim());
        foreach (var c in novel.Bible.Characters.Where(c => c.IsEnabled))
            if (!string.IsNullOrWhiteSpace(c.Name)) existingNames.Add(c.Name.Trim());
        if (consultationSession is not null)
        {
            foreach (var c in consultationSession.Concept.Characters)
                if (!string.IsNullOrWhiteSpace(c.Name)) existingNames.Add(c.Name.Trim());
        }

        var added = 0;
        foreach (var raw in proposals)
        {
            var name = (raw.Name ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(name) || existingNames.Contains(name))
            {
                continue;
            }

            existingNames.Add(name);
            session.PendingCharacterProposals.Add(new PlotCharacterProposal
            {
                Name = name,
                Reading = (raw.Reading ?? string.Empty).Trim(),
                Role = (raw.Role ?? string.Empty).Trim(),
                Appearance = (raw.Appearance ?? string.Empty).Trim(),
                Personality = (raw.Personality ?? string.Empty).Trim(),
                SpeechStyle = (raw.SpeechStyle ?? string.Empty).Trim(),
                Abilities = (raw.Abilities ?? string.Empty).Trim(),
                StoryImpact = (raw.StoryImpact ?? string.Empty).Trim(),
                Status = PlotProposalStatus.Pending,
                CreatedAt = DateTimeOffset.Now
            });
            added++;
        }

        if (added > 0)
        {
            session.UpdatedAt = DateTimeOffset.Now;
        }

        return added;
    }

    public static void ReindexBeatOrders(PlotGrowthSession session)
    {
        for (var i = 0; i < session.Beats.Count; i++)
        {
            session.Beats[i].Order = i;
        }
    }

    /// <summary>
    /// Reorders session.Beats to match the given Beat ID sequence, appending any unlisted beats
    /// at the end safely. Returns true if the order changed.
    /// </summary>
    public static bool ReorderBeatsByIdOrder(PlotGrowthSession session, IReadOnlyList<string> orderedBeatIds)
    {
        session.EnsureNonNullMembers();
        if (session.Beats.Count < 2 || orderedBeatIds is null || orderedBeatIds.Count == 0)
        {
            return false;
        }

        var byId = session.Beats.ToDictionary(b => b.Id, StringComparer.Ordinal);
        var reordered = new List<PlotBeat>(session.Beats.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var id in orderedBeatIds)
        {
            if (!string.IsNullOrWhiteSpace(id) && seen.Add(id) && byId.TryGetValue(id, out var beat))
            {
                reordered.Add(beat);
            }
        }

        foreach (var beat in session.Beats)
        {
            if (seen.Add(beat.Id))
            {
                reordered.Add(beat);
            }
        }

        var changed = false;
        for (var i = 0; i < reordered.Count; i++)
        {
            if (!ReferenceEquals(reordered[i], session.Beats[i]))
            {
                changed = true;
                break;
            }
        }

        if (!changed) return false;

        session.Beats = reordered;
        ReindexBeatOrders(session);
        session.OrganizedStructure = null;
        session.UpdatedAt = DateTimeOffset.Now;
        return true;
    }

    /// <summary>
    /// Clears all unlocked beats, pending beat/character proposals, and any cached chapter structure
    /// while strictly preserving every locked (IsConfirmed == true) beat.
    /// </summary>
    public static int ClearUnlockedItems(PlotGrowthSession session)
    {
        session.EnsureNonNullMembers();
        var cleared = 0;
        cleared += session.Beats.RemoveAll(b => !b.IsConfirmed);
        ReindexBeatOrders(session);

        var pendingBeats = session.PendingProposals.Count(p => p.Status == PlotProposalStatus.Pending);
        session.PendingProposals.RemoveAll(p => p.Status == PlotProposalStatus.Pending);
        cleared += pendingBeats;

        var pendingChars = session.PendingCharacterProposals.Count(p => p.Status == PlotProposalStatus.Pending);
        session.PendingCharacterProposals.RemoveAll(p => p.Status == PlotProposalStatus.Pending);
        cleared += pendingChars;

        if (session.OrganizedStructure is not null)
        {
            session.OrganizedStructure = null;
        }

        return cleared;
    }

    public static PlotBeat AdoptBeatProposal(PlotGrowthSession session, PlotBeatProposal proposal)
    {
        session.EnsureNonNullMembers();
        var beat = new PlotBeat
        {
            IsCoreSeed = false,
            IsConfirmed = false,
            Angle = proposal.Angle,
            ArcStage = proposal.ArcStage,
            EstimatedEpisodes = Math.Clamp(Math.Round(proposal.EstimatedEpisodes * 2.0) / 2.0, 0.5, 5.0),
            Title = proposal.Title.Trim(),
            Summary = proposal.Summary.Trim(),
            StoryValue = proposal.StoryValue.Trim(),
            InvolvedCharacters = proposal.InvolvedCharacters.Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            Source = PlotBeatSource.AiAdopted
        };

        var insertIndex = ResolveInsertIndex(session, proposal);
        session.Beats.Insert(insertIndex, beat);
        ReindexBeatOrders(session);
        proposal.Status = PlotProposalStatus.Adopted;
        return beat;
    }

    public static void RejectBeatProposal(PlotGrowthSession session, PlotBeatProposal proposal)
    {
        session.EnsureNonNullMembers();
        proposal.Status = PlotProposalStatus.Rejected;
        RecordRejectionNote(session, $"[Episode] {proposal.Title}: {Truncate(proposal.Summary, 60)}");
    }

    public static PlotGrowthCharacter AdoptCharacterProposal(
        PlotGrowthSession session,
        PlotCharacterProposal proposal,
        ConsultationSession? consultationSessionToSync = null)
    {
        session.EnsureNonNullMembers();
        var existing = session.AdoptedCharacters.FirstOrDefault(c =>
            string.Equals(c.Name.Trim(), proposal.Name.Trim(), StringComparison.OrdinalIgnoreCase));

        PlotGrowthCharacter adopted;
        if (existing is not null)
        {
            if (!string.IsNullOrWhiteSpace(proposal.Role)) existing.Role = proposal.Role.Trim();
            if (!string.IsNullOrWhiteSpace(proposal.Appearance)) existing.Appearance = proposal.Appearance.Trim();
            if (!string.IsNullOrWhiteSpace(proposal.Personality)) existing.Personality = proposal.Personality.Trim();
            if (!string.IsNullOrWhiteSpace(proposal.SpeechStyle)) existing.SpeechStyle = proposal.SpeechStyle.Trim();
            if (!string.IsNullOrWhiteSpace(proposal.Abilities)) existing.Abilities = proposal.Abilities.Trim();
            if (!string.IsNullOrWhiteSpace(proposal.StoryImpact)) existing.StoryImpact = proposal.StoryImpact.Trim();
            adopted = existing;
        }
        else
        {
            adopted = new PlotGrowthCharacter
            {
                Name = proposal.Name.Trim(),
                Reading = proposal.Reading.Trim(),
                Role = proposal.Role.Trim(),
                Appearance = proposal.Appearance.Trim(),
                Personality = proposal.Personality.Trim(),
                SpeechStyle = proposal.SpeechStyle.Trim(),
                Abilities = proposal.Abilities.Trim(),
                StoryImpact = proposal.StoryImpact.Trim()
            };
            session.AdoptedCharacters.Add(adopted);
        }

        proposal.Status = PlotProposalStatus.Adopted;

        if (consultationSessionToSync is not null)
        {
            SyncCharacterToConsultationSession(adopted, consultationSessionToSync);
        }

        return adopted;
    }

    public static bool SyncCharacterToConsultationSession(
        PlotGrowthCharacter character,
        ConsultationSession consultationSession)
    {
        consultationSession.EnsureNonNullMembers();
        var concept = consultationSession.Concept;

        ConceptCharacterCard? match = null;
        if (!string.IsNullOrWhiteSpace(character.LinkedConceptCharacterId))
        {
            match = concept.Characters.FirstOrDefault(c =>
                string.Equals(c.Id, character.LinkedConceptCharacterId, StringComparison.Ordinal));
        }
        match ??= concept.Characters.FirstOrDefault(c =>
            string.Equals(c.Name.Trim(), character.Name.Trim(), StringComparison.OrdinalIgnoreCase));

        if (match is not null)
        {
            character.LinkedConceptCharacterId = match.Id;
            if (match.IsConfirmed)
            {
                // Never overwrite a confirmed/locked character card in Consultation Mode!
                return false;
            }
            if (string.IsNullOrWhiteSpace(match.Role) && !string.IsNullOrWhiteSpace(character.Role)) match.Role = character.Role;
            if (string.IsNullOrWhiteSpace(match.Appearance) && !string.IsNullOrWhiteSpace(character.Appearance)) match.Appearance = character.Appearance;
            if (string.IsNullOrWhiteSpace(match.Personality) && !string.IsNullOrWhiteSpace(character.Personality)) match.Personality = character.Personality;
            if (string.IsNullOrWhiteSpace(match.SpeechStyle) && !string.IsNullOrWhiteSpace(character.SpeechStyle)) match.SpeechStyle = character.SpeechStyle;
            if (string.IsNullOrWhiteSpace(match.Abilities) && !string.IsNullOrWhiteSpace(character.Abilities)) match.Abilities = character.Abilities;
            if (string.IsNullOrWhiteSpace(match.Notes) && !string.IsNullOrWhiteSpace(character.StoryImpact)) match.Notes = character.StoryImpact;
            return true;
        }

        var created = new ConceptCharacterCard
        {
            IsConfirmed = false,
            Name = character.Name.Trim(),
            Reading = character.Reading.Trim(),
            Role = character.Role.Trim(),
            Appearance = character.Appearance.Trim(),
            Personality = character.Personality.Trim(),
            SpeechStyle = character.SpeechStyle.Trim(),
            Abilities = character.Abilities.Trim(),
            Notes = character.StoryImpact.Trim()
        };
        concept.Characters.Add(created);
        character.LinkedConceptCharacterId = created.Id;
        return true;
    }

    public static void RejectCharacterProposal(PlotGrowthSession session, PlotCharacterProposal proposal)
    {
        session.EnsureNonNullMembers();
        proposal.Status = PlotProposalStatus.Rejected;
        RecordRejectionNote(session, $"[Character] {proposal.Name} ({proposal.Role}): {Truncate(proposal.StoryImpact, 60)}");
    }

    public static PlotGrowthProgressSummary ComputeProgress(PlotGrowthSession session)
    {
        session.EnsureNonNullMembers();
        var targetEp = Math.Max(1, session.ScaleTarget.TargetEpisodeCount);
        var targetWords = Math.Clamp(session.ScaleTarget.TargetWordsPerEpisode, 300, 30000);
        var currentEp = Math.Round(session.Beats.Sum(b => Math.Max(0.5, b.EstimatedEpisodes)), 1);
        var missing = Math.Max(0.0, Math.Round(targetEp - currentEp, 1));
        var coverage = Math.Round((currentEp / targetEp) * 100.0, 1);

        var balances = new List<PlotArcStageBalance>(IdealArcWeights.Length);
        var weakestStage = PlotArcStage.Development;
        var largestDeficit = double.MinValue;

        foreach (var (stage, weight) in IdealArcWeights)
        {
            var stageBeats = session.Beats.Where(b => b.ArcStage == stage).ToList();
            var stageEp = Math.Round(stageBeats.Sum(b => Math.Max(0.5, b.EstimatedEpisodes)), 1);
            var idealEp = Math.Round(Math.Max(0.5, targetEp * weight), 1);
            var isUnderweight = stageEp < idealEp * 0.6;
            var deficit = idealEp - stageEp;
            if (deficit > largestDeficit)
            {
                largestDeficit = deficit;
                weakestStage = stage;
            }
            balances.Add(new PlotArcStageBalance(stage, stageEp, idealEp, stageBeats.Count, isUnderweight));
        }

        return new PlotGrowthProgressSummary(
            CurrentEpisodes: currentEp,
            TargetEpisodes: targetEp,
            TargetWordsPerEpisode: targetWords,
            MissingEpisodes: missing,
            CoveragePercent: coverage,
            IsUnderfed: coverage < 85.0,
            IsOverloaded: coverage > 115.0,
            RecommendedFocusStage: weakestStage,
            StageBalances: balances);
    }

    public static PlotChapterStructureDraft BuildMechanicalStructureFromBeats(PlotGrowthSession session)
    {
        session.EnsureNonNullMembers();
        var loc = LocalizationService.Instance;
        var targetWords = Math.Clamp(session.ScaleTarget.TargetWordsPerEpisode, 300, 30000);

        var chapters = new List<ConceptChapterPlan>();
        var groupedByStage = new List<(PlotArcStage Stage, List<PlotBeat> Beats)>();
        foreach (var beat in session.Beats.OrderBy(b => b.Order))
        {
            if (groupedByStage.Count == 0 || groupedByStage[^1].Stage != beat.ArcStage)
            {
                groupedByStage.Add((beat.ArcStage, [beat]));
            }
            else
            {
                groupedByStage[^1].Beats.Add(beat);
            }
        }

        for (var chIdx = 0; chIdx < groupedByStage.Count; chIdx++)
        {
            var (stage, beats) = groupedByStage[chIdx];
            var stageName = loc.Get($"PlotGrowth.Arc.{stage}");
            var chTitle = $"{loc.Format("Common.ChapterNumberLabel", chIdx + 1)}: {stageName}";
            var episodes = new List<ConceptEpisodeOutline>();

            for (var i = 0; i < beats.Count; i++)
            {
                var beat = beats[i];
                var beatTitle = ResolveBeatDisplayTitle(beat, loc);
                var baseMemo = string.IsNullOrWhiteSpace(beat.StoryValue)
                    ? beat.Summary.Trim()
                    : $"{beat.Summary.Trim()}{Environment.NewLine}[{beat.StoryValue.Trim()}]";

                // Combine two consecutive 0.5-episode beats in the same stage into one balanced episode
                if (beat.EstimatedEpisodes <= 0.5 &&
                    i + 1 < beats.Count &&
                    beats[i + 1].EstimatedEpisodes <= 0.5)
                {
                    var next = beats[i + 1];
                    var nextTitle = ResolveBeatDisplayTitle(next, loc);
                    var nextMemo = string.IsNullOrWhiteSpace(next.StoryValue)
                        ? next.Summary.Trim()
                        : $"{next.Summary.Trim()}{Environment.NewLine}[{next.StoryValue.Trim()}]";

                    episodes.Add(new ConceptEpisodeOutline
                    {
                        Order = episodes.Count,
                        IsConfirmed = beat.IsConfirmed && next.IsConfirmed,
                        Title = $"{beatTitle} / {nextTitle}",
                        OutlineMemo = $"{beatTitle}: {baseMemo}{Environment.NewLine}{Environment.NewLine}{nextTitle}: {nextMemo}",
                        TargetWordCount = targetWords
                    });
                    i++;
                    continue;
                }

                // Expand multi-episode beats (e.g., 1.5 -> 2 eps, 2.0 -> 2 eps, 3.0 -> 3 eps) into sequential episodes
                var partCount = beat.EstimatedEpisodes >= 1.5
                    ? Math.Clamp((int)Math.Round(beat.EstimatedEpisodes, MidpointRounding.AwayFromZero), 2, 10)
                    : 1;

                if (partCount == 1)
                {
                    episodes.Add(new ConceptEpisodeOutline
                    {
                        Order = episodes.Count,
                        IsConfirmed = beat.IsConfirmed,
                        Title = beatTitle,
                        OutlineMemo = baseMemo,
                        TargetWordCount = targetWords
                    });
                }
                else
                {
                    for (var part = 1; part <= partCount; part++)
                    {
                        var phaseNote = part == 1
                            ? loc.Format("PlotGrowth.Split.PartFirst", part, partCount)
                            : part == partCount
                                ? loc.Format("PlotGrowth.Split.PartLast", part, partCount)
                                : loc.Format("PlotGrowth.Split.PartMiddle", part, partCount);

                        episodes.Add(new ConceptEpisodeOutline
                        {
                            Order = episodes.Count,
                            IsConfirmed = beat.IsConfirmed,
                            Title = $"{beatTitle} ({part}/{partCount})",
                            OutlineMemo = string.IsNullOrWhiteSpace(baseMemo)
                                ? phaseNote
                                : $"{phaseNote}{Environment.NewLine}{baseMemo}",
                            TargetWordCount = targetWords
                        });
                    }
                }
            }

            var chPlan = new ConceptChapterPlan
            {
                Order = chIdx,
                Title = chTitle,
                Summary = string.Join(" / ", beats.Select(b => ResolveBeatDisplayTitle(b, loc))),
                Episodes = episodes
            };
            chapters.Add(chPlan);
        }

        return new PlotChapterStructureDraft
        {
            Summary = loc.Format("PlotGrowth.Organize.MechanicalSummary", chapters.Count, chapters.Sum(c => c.Episodes.Count)),
            Chapters = chapters,
            GeneratedAt = DateTimeOffset.Now
        };
    }

    private static string ResolveBeatDisplayTitle(PlotBeat beat, LocalizationService loc)
    {
        if (!string.IsNullOrWhiteSpace(beat.Title))
        {
            return beat.Title.Trim();
        }

        var firstLine = (beat.Summary ?? string.Empty)
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault()?.Trim();
        if (!string.IsNullOrWhiteSpace(firstLine))
        {
            return firstLine.Length > 32 ? firstLine[..32] + "…" : firstLine;
        }

        return loc.Get("PlotGrowth.Default.NewBeatTitle");
    }

    public static PlotGrowthHandoffResult ApplyHandoff(
        WorkspaceRepository repository,
        NovelProject novel,
        IList<NovelEpisode> currentEpisodes,
        PlotGrowthSession plotSession,
        ConsultationSession? existingConsultationSession,
        PlotGrowthHandoffOptions options)
    {
        plotSession.EnsureNonNullMembers();
        var result = new PlotGrowthHandoffResult();

        var structure = plotSession.OrganizedStructure ?? BuildMechanicalStructureFromBeats(plotSession);
        if (structure.Chapters.Count == 0 && plotSession.AdoptedCharacters.Count == 0)
        {
            return result;
        }

        // 1. Consultation Mode handoff (Concept.ChapterPlans + Concept.Characters, protecting locked items)
        if (options.SendToConsultationMode || options.SyncAdoptedCharactersToConsultation)
        {
            var consultSession = existingConsultationSession ?? repository.LoadConsultationSession(novel) ?? new ConsultationSession
            {
                NovelId = novel.Id,
                SeedPlot = plotSession.CoreSeedPlot,
                IncludeExistingNovelContext = true
            };
            consultSession.EnsureNonNullMembers();

            if (string.IsNullOrWhiteSpace(consultSession.SeedPlot) && !string.IsNullOrWhiteSpace(plotSession.CoreSeedPlot))
            {
                consultSession.SeedPlot = plotSession.CoreSeedPlot;
            }

            if (options.SyncAdoptedCharactersToConsultation)
            {
                foreach (var ch in plotSession.AdoptedCharacters)
                {
                    if (SyncCharacterToConsultationSession(ch, consultSession))
                    {
                        result.SyncedConsultationCharacters++;
                    }
                }
            }

            if (options.SendToConsultationMode)
            {
                foreach (var srcCh in structure.Chapters.OrderBy(c => c.Order))
                {
                    var match = consultSession.Concept.ChapterPlans.FirstOrDefault(c =>
                        (!string.IsNullOrWhiteSpace(srcCh.LinkedChapterId) && string.Equals(c.LinkedChapterId, srcCh.LinkedChapterId, StringComparison.Ordinal)) ||
                        string.Equals(c.Title.Trim(), srcCh.Title.Trim(), StringComparison.OrdinalIgnoreCase));

                    if (match is not null)
                    {
                        if (match.IsConfirmed || match.Episodes.Any(e => e.IsConfirmed))
                        {
                            result.SkippedConfirmedConsultationChapters++;
                            continue;
                        }

                        match.Title = srcCh.Title.Trim();
                        match.Summary = srcCh.Summary.Trim();
                        match.Episodes = srcCh.Episodes.Select((e, idx) =>
                        {
                            var copy = e.Clone(newId: true);
                            copy.Order = idx;
                            return copy;
                        }).ToList();
                        result.AddedConsultationChapters++;
                    }
                    else
                    {
                        var copy = srcCh.Clone(newId: true);
                        copy.Order = consultSession.Concept.ChapterPlans.Count;
                        consultSession.Concept.ChapterPlans.Add(copy);
                        result.AddedConsultationChapters++;
                    }
                }
            }

            var consultMd = ConsultationConceptService.BuildStandaloneConceptMarkdown(novel, consultSession);
            repository.SaveConsultationSession(novel, consultSession, consultMd);
        }

        // 2. Story Bible character sync (optional, non-destructive)
        var novelModified = false;
        if (options.SyncAdoptedCharactersToStoryBible)
        {
            foreach (var src in plotSession.AdoptedCharacters.Where(c => !string.IsNullOrWhiteSpace(c.Name)))
            {
                var exists = (!string.IsNullOrWhiteSpace(src.LinkedStoryBibleId) &&
                              novel.Bible.Characters.Any(c => string.Equals(c.Id, src.LinkedStoryBibleId, StringComparison.Ordinal))) ||
                             novel.Bible.Characters.Any(c => c.IsEnabled && string.Equals(c.Name.Trim(), src.Name.Trim(), StringComparison.OrdinalIgnoreCase));
                if (exists) continue;

                var added = new CharacterProfile
                {
                    IsEnabled = true,
                    Name = src.Name.Trim(),
                    Reading = src.Reading.Trim(),
                    Role = src.Role.Trim(),
                    Appearance = src.Appearance.Trim(),
                    Personality = src.Personality.Trim(),
                    SpeechStyle = src.SpeechStyle.Trim(),
                    Abilities = src.Abilities.Trim(),
                    CurrentStatusAndChanges = src.StoryImpact.Trim()
                };
                novel.Bible.Characters.Add(added);
                src.LinkedStoryBibleId = added.Id;
                result.AddedStoryBibleCharacters++;
                novelModified = true;
            }
        }

        if (novelModified)
        {
            novel.Bible.LastUpdatedAt = DateTimeOffset.Now;
            repository.SaveNovel(novel, currentEpisodes.ToList());
        }

        // 3. Batch Writing draft and/or Novel Tree handoff via existing proven ConsultationHandoffService
        if (options.SendToBatchDraft || options.SendToNovelTree)
        {
            var bridgeSession = new ConsultationSession
            {
                NovelId = novel.Id,
                SeedPlot = plotSession.CoreSeedPlot,
                Concept = new NovelConceptDocument
                {
                    ChapterPlans = structure.Chapters.Select(c => c.Clone(newId: false)).ToList()
                }
            };
            bridgeSession.Concept.Synopsis.Value = string.IsNullOrWhiteSpace(structure.Summary)
                ? plotSession.CoreSeedPlot
                : $"{plotSession.CoreSeedPlot}{Environment.NewLine}{Environment.NewLine}{structure.Summary}";

            if (options.SendToBatchDraft)
            {
                var batchRes = ConsultationHandoffService.ApplyHandoff(
                    repository,
                    novel,
                    currentEpisodes,
                    bridgeSession,
                    new ConsultationHandoffOptions
                    {
                        ApplyBasicFields = false,
                        ApplyCharacters = false,
                        ApplyRelationships = false,
                        ApplyLoreEntries = false,
                        ApplyForeshadowings = false,
                        StructureTarget = ConceptStructureHandoffTarget.BatchDraft,
                        PersistConsultationSession = false
                    });

                // Apply default word count from Plot Growth target
                if (batchRes.ResultingBatchDraft is not null)
                {
                    batchRes.ResultingBatchDraft.DefaultTargetWordCount = Math.Clamp(plotSession.ScaleTarget.TargetWordsPerEpisode, 300, 30000);
                    repository.SaveBatchPlanDraft(novel, batchRes.ResultingBatchDraft);
                }

                result.BatchDraftUpdated = batchRes.BatchDraftUpdated;
                result.AddedBatchPlanItems = batchRes.AddedBatchPlanItemCount;
                result.SkippedWrittenEpisodes += batchRes.SkippedWrittenEpisodeCount;
            }

            if (options.SendToNovelTree)
            {
                var treeRes = ConsultationHandoffService.ApplyHandoff(
                    repository,
                    novel,
                    currentEpisodes,
                    bridgeSession,
                    new ConsultationHandoffOptions
                    {
                        ApplyBasicFields = false,
                        ApplyCharacters = false,
                        ApplyRelationships = false,
                        ApplyLoreEntries = false,
                        ApplyForeshadowings = false,
                        StructureTarget = ConceptStructureHandoffTarget.NovelTree,
                        PersistConsultationSession = false
                    });

                // Write back linked chapter/episode IDs to OrganizedStructure for idempotency
                for (var i = 0; i < structure.Chapters.Count && i < bridgeSession.Concept.ChapterPlans.Count; i++)
                {
                    structure.Chapters[i].LinkedChapterId = bridgeSession.Concept.ChapterPlans[i].LinkedChapterId;
                    for (var j = 0; j < structure.Chapters[i].Episodes.Count && j < bridgeSession.Concept.ChapterPlans[i].Episodes.Count; j++)
                    {
                        structure.Chapters[i].Episodes[j].LinkedEpisodeId = bridgeSession.Concept.ChapterPlans[i].Episodes[j].LinkedEpisodeId;
                    }
                }

                result.AddedTreeChapters = treeRes.AddedChapterCount;
                result.AddedTreeEpisodes = treeRes.AddedEpisodeCount;
                result.SkippedWrittenEpisodes += treeRes.SkippedWrittenEpisodeCount;
            }
        }

        plotSession.LastHandedOffAt = DateTimeOffset.Now;
        var md = BuildStandalonePlotGrowthMarkdown(novel, plotSession);
        repository.SavePlotGrowthSession(novel, plotSession, md);

        return result;
    }

    public static string BuildStandalonePlotGrowthMarkdown(NovelProject novel, PlotGrowthSession session)
    {
        session.EnsureNonNullMembers();
        var loc = LocalizationService.Instance;
        var sb = new StringBuilder();
        var progress = ComputeProgress(session);

        sb.AppendLine($"# {novel.DisplayTitle} - {loc.Get("PlotGrowth.Md.HeaderSuffix")}");
        sb.AppendLine();
        sb.AppendLine($"- {loc.Get("Consult.Md.UpdatedAt")}: {session.UpdatedAt:yyyy/MM/dd HH:mm}");
        sb.AppendLine($"- {loc.Get("PlotGrowth.Md.TargetScale")}: {session.ScaleTarget.TargetWordsPerEpisode} x {session.ScaleTarget.TargetEpisodeCount} ({session.ScaleTarget.TargetWordsPerEpisode * session.ScaleTarget.TargetEpisodeCount})");
        sb.AppendLine($"- {loc.Get("PlotGrowth.Md.Progress")}: {progress.CurrentEpisodes:0.0} / {progress.TargetEpisodes} ({progress.CoveragePercent:0}%)");
        sb.AppendLine();

        if (!string.IsNullOrWhiteSpace(session.CoreSeedPlot))
        {
            sb.AppendLine($"## {loc.Get("PlotGrowth.Md.CoreSeed")}");
            sb.AppendLine(session.CoreSeedPlot.Trim());
            sb.AppendLine();
        }

        if (session.Beats.Count > 0)
        {
            sb.AppendLine($"## {loc.Get("PlotGrowth.Md.BeatsHeading")}");
            foreach (var beat in session.Beats.OrderBy(b => b.Order))
            {
                var coreTag = beat.IsCoreSeed ? " ★" : string.Empty;
                var lockTag = beat.IsConfirmed ? " 🔒" : string.Empty;
                var stageLabel = loc.Get($"PlotGrowth.Arc.{beat.ArcStage}");
                sb.AppendLine($"### {beat.Order + 1}. {beat.Title} [{stageLabel} / {beat.EstimatedEpisodes:0.0}]{coreTag}{lockTag}");
                if (!string.IsNullOrWhiteSpace(beat.Summary)) sb.AppendLine(beat.Summary);
                if (!string.IsNullOrWhiteSpace(beat.StoryValue)) sb.AppendLine($"- {beat.StoryValue}");
                sb.AppendLine();
            }
        }

        if (session.AdoptedCharacters.Count > 0)
        {
            sb.AppendLine($"## {loc.Get("PlotGrowth.Md.CharactersHeading")}");
            foreach (var ch in session.AdoptedCharacters)
            {
                sb.AppendLine($"- **{ch.Name}** [{ch.Role}]: {ch.Personality} {ch.StoryImpact}".TrimEnd());
            }
            sb.AppendLine();
        }

        return sb.ToString().TrimEnd() + Environment.NewLine;
    }

    private static int ResolveInsertIndex(PlotGrowthSession session, PlotBeatProposal proposal)
    {
        if (!string.IsNullOrWhiteSpace(proposal.InsertAnchorBeatId) &&
            proposal.InsertPosition != PlotInsertPosition.End)
        {
            for (var i = 0; i < session.Beats.Count; i++)
            {
                if (string.Equals(session.Beats[i].Id, proposal.InsertAnchorBeatId, StringComparison.Ordinal))
                {
                    return proposal.InsertPosition == PlotInsertPosition.Before ? i : i + 1;
                }
            }
        }

        // Insert naturally by ArcStage ordering when no explicit anchor matched
        var targetStageOrder = (int)proposal.ArcStage;
        for (var i = session.Beats.Count - 1; i >= 0; i--)
        {
            if ((int)session.Beats[i].ArcStage <= targetStageOrder)
            {
                return i + 1;
            }
        }

        return 0;
    }

    private static void RecordRejectionNote(PlotGrowthSession session, string note)
    {
        if (string.IsNullOrWhiteSpace(note)) return;
        session.RejectedProposalNotes.Add(note.Trim());
        while (session.RejectedProposalNotes.Count > MaxRejectedNotes)
        {
            session.RejectedProposalNotes.RemoveAt(0);
        }
    }

    private static string Truncate(string s, int max) =>
        string.IsNullOrEmpty(s) || s.Length <= max ? s : s[..max] + "…";
}
