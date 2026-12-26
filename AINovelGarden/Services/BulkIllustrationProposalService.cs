using AINovelGarden.Models;

namespace AINovelGarden.Services;

public sealed record BulkComfyUiMissingSlotTarget(NovelEpisode Episode, IllustrationSlot Slot);

public sealed class BulkIllustrationProposalPlan
{
    public required NovelProject Novel { get; init; }
    public NovelChapter? TargetChapter { get; init; }
    public required string ScopeDisplayLabel { get; init; }
    public int TotalEpisodesInScope { get; init; }
    public List<NovelEpisode> EpisodesForNewProposal { get; init; } = [];
    public int SkippedAlreadyHasIllustrationsCount { get; init; }
    public int SkippedEmptyBodyCount { get; init; }
    public List<BulkComfyUiMissingSlotTarget> MissingComfyUiPromptSlots { get; init; } = [];

    public int TotalSkippedForNewProposal => SkippedAlreadyHasIllustrationsCount + SkippedEmptyBodyCount;

    public int CountWorkItems(bool includeComfyUiPrompt) =>
        EpisodesForNewProposal.Count + (includeComfyUiPrompt ? MissingComfyUiPromptSlots.Count : 0);
}

public sealed class BulkIllustrationProposalProgress
{
    public int CompletedSteps { get; init; }
    public int TotalSteps { get; init; }
    public string CurrentStatusText { get; init; } = string.Empty;
    public string? LogEntry { get; init; }
}

public sealed class BulkIllustrationProposalResult
{
    public int ProposedEpisodesCount { get; init; }
    public int CreatedSlotsCount { get; init; }
    public int FilledComfyUiPromptsCount { get; init; }
    public int ErrorCount { get; init; }
    public bool WasCanceled { get; init; }
    public List<string> Errors { get; init; } = [];
}

/// <summary>
/// UI-independent bulk illustration proposal planner &amp; executor for a Novel or Chapter.
/// - Skips episodes that already have >= 1 illustration or have an empty body.
/// - When includeComfyUiPrompt is true, generates ComfyUI prompts together with new proposals
///   AND backfills missing ComfyUiPrompt on existing slots without altering existing prompts/images.
/// - Saves immediately after each episode/slot so partial progress survives cancellation and re-runs are idempotent.
/// </summary>
public static class BulkIllustrationProposalService
{
    public static BulkIllustrationProposalPlan BuildPlan(
        WorkspaceRepository repository,
        NovelProject novel,
        IReadOnlyList<NovelEpisode> novelEpisodes,
        NovelChapter? targetChapter = null)
    {
        var loc = LocalizationService.Instance;
        var ordered = NovelStructureOrder.OrderEpisodes(novel, novelEpisodes);

        IEnumerable<NovelEpisode> scoped = ordered;
        if (targetChapter is not null)
        {
            scoped = ordered.Where(e => string.Equals(e.ChapterId, targetChapter.Id, StringComparison.Ordinal));
        }

        var scopedList = scoped.ToList();
        var forNewProposal = new List<NovelEpisode>();
        var missingComfySlots = new List<BulkComfyUiMissingSlotTarget>();
        var skippedHasIll = 0;
        var skippedEmpty = 0;

        foreach (var ep in scopedList)
        {
            repository.EnsureEpisodeBodyLoaded(novel, ep);

            if (ep.Illustrations.Count > 0)
            {
                skippedHasIll++;
                foreach (var slot in ep.Illustrations.OrderBy(s => s.Order))
                {
                    if (string.IsNullOrWhiteSpace(slot.ComfyUiPrompt))
                    {
                        missingComfySlots.Add(new BulkComfyUiMissingSlotTarget(ep, slot));
                    }
                }
            }
            else if (string.IsNullOrWhiteSpace(ep.BodyText))
            {
                skippedEmpty++;
            }
            else
            {
                forNewProposal.Add(ep);
            }
        }

        var scopeLabel = targetChapter is not null
            ? loc.Format("Illustrations.BulkProposal.ScopeChapter", novel.DisplayTitle, targetChapter.DisplayTitle)
            : loc.Format("Illustrations.BulkProposal.ScopeNovel", novel.DisplayTitle);

        return new BulkIllustrationProposalPlan
        {
            Novel = novel,
            TargetChapter = targetChapter,
            ScopeDisplayLabel = scopeLabel,
            TotalEpisodesInScope = scopedList.Count,
            EpisodesForNewProposal = forNewProposal,
            SkippedAlreadyHasIllustrationsCount = skippedHasIll,
            SkippedEmptyBodyCount = skippedEmpty,
            MissingComfyUiPromptSlots = missingComfySlots
        };
    }

    public static async Task<BulkIllustrationProposalResult> ExecuteAsync(
        INovelAiService aiService,
        WorkspaceRepository repository,
        BulkIllustrationProposalPlan plan,
        IReadOnlyList<ReferenceAsset> availableAssets,
        AppSettings settings,
        bool includeComfyUiPrompt,
        IProgress<BulkIllustrationProposalProgress>? progress = null,
        Action<NovelEpisode>? onEpisodeUpdated = null,
        CancellationToken ct = default)
    {
        var loc = LocalizationService.Instance;
        var totalSteps = plan.CountWorkItems(includeComfyUiPrompt);
        var completedSteps = 0;
        var proposedEpisodes = 0;
        var createdSlots = 0;
        var filledComfy = 0;
        var errors = new List<string>();
        var wasCanceled = false;

        var aiEligibleAssets = StoryBibleService.GetAiEligibleReferenceAssets(plan.Novel, availableAssets);

        // Clone settings flag locally so we do not mutate the user's global AppSettings instance
        var effectiveSettings = new AppSettings
        {
            TextAiProvider = settings.TextAiProvider,
            AntigravityCliExecutable = settings.AntigravityCliExecutable,
            AntigravityCliModel = settings.AntigravityCliModel,
            AntigravityCliEffort = settings.AntigravityCliEffort,
            AntigravityCliExtraArgs = settings.AntigravityCliExtraArgs,
            GeminiApiTextModel = settings.GeminiApiTextModel,
            OllamaBaseUrl = settings.OllamaBaseUrl,
            OllamaModel = settings.OllamaModel,
            OllamaContextLength = settings.OllamaContextLength,
            OllamaTemperature = settings.OllamaTemperature,
            OllamaTopP = settings.OllamaTopP,
            OllamaMaxTokens = settings.OllamaMaxTokens,
            OllamaTimeoutSeconds = settings.OllamaTimeoutSeconds,
            OllamaKeepAlive = settings.OllamaKeepAlive,
            AiTimeoutSeconds = settings.AiTimeoutSeconds,
            GenerateComfyUiPromptOnIllustrationProposal = includeComfyUiPrompt
        };

        // Phase 1: Propose illustrations for episodes that currently have none
        foreach (var ep in plan.EpisodesForNewProposal)
        {
            if (ct.IsCancellationRequested)
            {
                wasCanceled = true;
                break;
            }

            // Re-check in case episode was modified concurrently
            if (ep.Illustrations.Count > 0 || string.IsNullOrWhiteSpace(ep.BodyText))
            {
                completedSteps++;
                continue;
            }

            progress?.Report(new BulkIllustrationProposalProgress
            {
                CompletedSteps = completedSteps,
                TotalSteps = totalSteps,
                CurrentStatusText = loc.Format(
                    "Illustrations.BulkProposal.ProgressNew",
                    completedSteps + 1,
                    totalSteps,
                    ep.DisplayTitle)
            });

            try
            {
                var proposalRes = await aiService.ProposeIllustrationsAsync(
                    plan.Novel,
                    ep,
                    aiEligibleAssets,
                    effectiveSettings,
                    ct);

                var addedForEp = 0;
                var nextOrder = ep.Illustrations.Count;
                foreach (var item in proposalRes.Proposals)
                {
                    var slot = new IllustrationSlot
                    {
                        Order = nextOrder++,
                        Title = string.IsNullOrWhiteSpace(item.Title)
                            ? loc.Format("Default.IllustrationTitle", nextOrder)
                            : item.Title.Trim(),
                        PlacementDescription = item.PlacementDescription,
                        Purpose = item.Purpose,
                        Prompt = item.Prompt ?? string.Empty,
                        ComfyUiPrompt = includeComfyUiPrompt ? (item.ComfyUiPrompt?.Trim() ?? string.Empty) : string.Empty,
                        Caption = item.Caption ?? string.Empty,
                        AspectRatio = string.IsNullOrWhiteSpace(item.AspectRatio) ? "16:9" : item.AspectRatio,
                        IsCoverOrFrontispiece = item.IsCoverOrFrontispiece,
                        Status = IllustrationStatus.Proposed
                    };

                    foreach (var name in item.SuggestedReferenceAssetNames ?? [])
                    {
                        var match = aiEligibleAssets.FirstOrDefault(a =>
                            string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase) ||
                            a.Name.Contains(name, StringComparison.OrdinalIgnoreCase));
                        if (match is not null && !slot.ReferenceAssetIds.Contains(match.Id))
                        {
                            slot.ReferenceAssetIds.Add(match.Id);
                        }
                    }

                    if (slot.ReferenceAssetIds.Count == 0 && plan.Novel.DefaultReferenceAssetIds.Count > 0)
                    {
                        slot.ReferenceAssetIds.AddRange(plan.Novel.DefaultReferenceAssetIds);
                    }

                    ep.Illustrations.Add(slot);
                    ep.BodyText = NovelExportService.InsertMarkerInBody(
                        ep.BodyText,
                        slot.Id,
                        item.InsertAfterLine,
                        slot.IsCoverOrFrontispiece);
                    addedForEp++;
                }

                repository.SaveEpisode(plan.Novel, ep);
                onEpisodeUpdated?.Invoke(ep);

                proposedEpisodes++;
                createdSlots += addedForEp;
                completedSteps++;

                progress?.Report(new BulkIllustrationProposalProgress
                {
                    CompletedSteps = completedSteps,
                    TotalSteps = totalSteps,
                    CurrentStatusText = loc.Format("Illustrations.BulkProposal.LogNewDone", ep.DisplayTitle, addedForEp),
                    LogEntry = $"✅ {loc.Format("Illustrations.BulkProposal.LogNewDone", ep.DisplayTitle, addedForEp)}"
                });
            }
            catch (OperationCanceledException)
            {
                wasCanceled = true;
                break;
            }
            catch (Exception ex)
            {
                completedSteps++;
                var msg = loc.Format("Illustrations.BulkProposal.LogError", ep.DisplayTitle, ex.Message);
                errors.Add(msg);
                progress?.Report(new BulkIllustrationProposalProgress
                {
                    CompletedSteps = completedSteps,
                    TotalSteps = totalSteps,
                    CurrentStatusText = msg,
                    LogEntry = $"⚠ {msg}"
                });
            }
        }

        // Phase 2: Backfill missing ComfyUI prompts on existing slots when includeComfyUiPrompt is true
        if (!wasCanceled && includeComfyUiPrompt)
        {
            foreach (var target in plan.MissingComfyUiPromptSlots)
            {
                if (ct.IsCancellationRequested)
                {
                    wasCanceled = true;
                    break;
                }

                if (!string.IsNullOrWhiteSpace(target.Slot.ComfyUiPrompt))
                {
                    completedSteps++;
                    continue;
                }

                progress?.Report(new BulkIllustrationProposalProgress
                {
                    CompletedSteps = completedSteps,
                    TotalSteps = totalSteps,
                    CurrentStatusText = loc.Format(
                        "Illustrations.BulkProposal.ProgressFillComfy",
                        completedSteps + 1,
                        totalSteps,
                        target.Episode.DisplayTitle,
                        target.Slot.Title)
                });

                try
                {
                    var generated = await aiService.GenerateComfyUiPromptAsync(
                        plan.Novel,
                        target.Episode,
                        target.Slot,
                        effectiveSettings,
                        ct);

                    target.Slot.ComfyUiPrompt = generated;
                    repository.SaveEpisode(plan.Novel, target.Episode);
                    onEpisodeUpdated?.Invoke(target.Episode);

                    filledComfy++;
                    completedSteps++;

                    var okLine = loc.Format(
                        "Illustrations.BulkProposal.LogFillComfyDone",
                        target.Episode.DisplayTitle,
                        target.Slot.Title);
                    progress?.Report(new BulkIllustrationProposalProgress
                    {
                        CompletedSteps = completedSteps,
                        TotalSteps = totalSteps,
                        CurrentStatusText = okLine,
                        LogEntry = $"✨ {okLine}"
                    });
                }
                catch (OperationCanceledException)
                {
                    wasCanceled = true;
                    break;
                }
                catch (Exception ex)
                {
                    completedSteps++;
                    var msg = loc.Format(
                        "Illustrations.BulkProposal.LogError",
                        $"{target.Episode.DisplayTitle} / {target.Slot.Title}",
                        ex.Message);
                    errors.Add(msg);
                    progress?.Report(new BulkIllustrationProposalProgress
                    {
                        CompletedSteps = completedSteps,
                        TotalSteps = totalSteps,
                        CurrentStatusText = msg,
                        LogEntry = $"⚠ {msg}"
                    });
                }
            }
        }

        return new BulkIllustrationProposalResult
        {
            ProposedEpisodesCount = proposedEpisodes,
            CreatedSlotsCount = createdSlots,
            FilledComfyUiPromptsCount = filledComfy,
            ErrorCount = errors.Count,
            WasCanceled = wasCanceled,
            Errors = errors
        };
    }
}
