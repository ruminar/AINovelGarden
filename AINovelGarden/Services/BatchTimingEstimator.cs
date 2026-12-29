using AINovelGarden.Models;

namespace AINovelGarden.Services;

/// <summary>
/// Estimates multi-novel batch execution duration and completion time from recorded
/// per-(ModelName, BatchStage) wall-clock timing samples using outlier-resistant medians.
/// </summary>
public static class BatchTimingEstimator
{
    private const int DefaultEpisodeTargetWords = 3000;
    private const int MinNormalizationWords = 300;
    private const int MaxNormalizationWords = 30000;
    private const double NegligibleLocalStageSeconds = 1.0;

    /// <summary>
    /// Builds a complete estimate for all runnable (Pending / Paused, and optionally Running) items in the queue.
    /// </summary>
    public static BatchExecutionEstimate EstimateQueue(
        BatchQueueState queue,
        Func<string, NovelProject?> novelLookup,
        Func<NovelProject, List<NovelEpisode>> episodesLookup,
        Func<NovelProject, BatchRunState?> savedRunStateLookup,
        Func<NovelProject, NovelEpisode, bool> hasExistingBodyOnDisk,
        Func<string, bool>? hasUnsavedBodyInEditor,
        AppSettings settings,
        BatchTimingHistory history,
        bool includeRunningItems = false,
        string? liveActiveNovelId = null,
        BatchRunState? liveActiveRunState = null,
        double liveActiveStageElapsedSeconds = 0.0,
        DateTimeOffset? nowOverride = null)
    {
        var now = nowOverride ?? DateTimeOffset.Now;
        var modelName = (settings.OllamaModel ?? string.Empty).Trim();
        var options = queue.Options?.Clone() ?? new BatchExecutionOptions();

        var result = new BatchExecutionEstimate
        {
            ModelName = modelName,
            OllamaBaseUrl = (settings.OllamaBaseUrl ?? string.Empty).Trim(),
            WritingLanguageCode = LocalizationService.Instance.CurrentLanguageCode,
            Options = options
        };

        // Filter timing history for the active model
        var modelSamples = (history?.Samples ?? [])
            .Where(s => !string.IsNullOrWhiteSpace(s.ModelName) &&
                        string.Equals(s.ModelName.Trim(), modelName, StringComparison.OrdinalIgnoreCase) &&
                        s.DurationSeconds > 0 &&
                        !double.IsNaN(s.DurationSeconds) &&
                        !double.IsInfinity(s.DurationSeconds))
            .ToList();

        result.TotalModelSampleCount = modelSamples.Count;
        foreach (var g in modelSamples.GroupBy(s => s.Stage))
        {
            result.StageSampleCounts[g.Key] = g.Count();
        }

        // Compute median unit duration per stage for this model
        var draftSecPer1kChars = ComputeDraftSecondsPer1000Chars(modelSamples);
        var handoverSec = ComputeStageMedianSeconds(modelSamples, BatchStage.ExtractingHandover);
        var redundancySec = ComputeStageMedianSeconds(modelSamples, BatchStage.CheckingRedundancy);
        var consistencySec = ComputeStageMedianSeconds(modelSamples, BatchStage.CheckingConsistency);
        var illustrationSec = ComputeIllustrationMedianSeconds(modelSamples, options.GenerateComfyUiPrompt);
        var comfyDispatchSec = ComputeStageMedianSeconds(modelSamples, BatchStage.DispatchingComfyUi) ?? NegligibleLocalStageSeconds;

        var runnableItems = queue.Items
            .OrderBy(i => i.OrderIndex)
            .Where(i => i.Status is BatchQueueItemStatus.Pending or BatchQueueItemStatus.Paused ||
                        (includeRunningItems && i.Status == BatchQueueItemStatus.Running))
            .ToList();

        var requiredStagesPresent = new HashSet<BatchStage>();
        var missingStagesSet = new HashSet<BatchStage>();
        var totalEstimatedSeconds = 0.0;
        var anyKnownStageEstimated = false;
        var displayOrder = 0;

        foreach (var item in runnableItems)
        {
            var novel = novelLookup(item.NovelId);
            if (novel is null)
            {
                continue;
            }

            var allEpisodes = episodesLookup(novel);
            var episodeById = allEpisodes.ToDictionary(e => e.Id, StringComparer.Ordinal);
            var orderedEpisodes = NovelStructureOrder.OrderEpisodes(novel, allEpisodes);

            // Resolve saved/live BatchRunState for Paused / Running items
            BatchRunState? runState = null;
            if (includeRunningItems &&
                item.Status == BatchQueueItemStatus.Running &&
                liveActiveRunState is not null &&
                string.Equals(liveActiveRunState.NovelId, novel.Id, StringComparison.Ordinal))
            {
                runState = liveActiveRunState;
            }
            else if (item.Status is BatchQueueItemStatus.Paused or BatchQueueItemStatus.Running)
            {
                var saved = savedRunStateLookup(novel);
                if (saved is not null &&
                    string.Equals(saved.NovelId, novel.Id, StringComparison.Ordinal) &&
                    saved.Episodes.Count > 0)
                {
                    runState = saved;
                }
            }

            var novelEstSec = 0.0;
            var novelHasAnyKnownEstimate = false;
            var novelRemainingEpCount = 0;
            var novelSkippedCount = 0;
            var novelTotalWords = 0;
            var isResumeItem = item.Status is BatchQueueItemStatus.Paused or BatchQueueItemStatus.Running && runState is not null;

            if (runState is not null)
            {
                foreach (var epProg in runState.Episodes)
                {
                    if (epProg.Status == BatchEpisodeStatus.SkippedExistingBody)
                    {
                        novelSkippedCount++;
                        continue;
                    }
                    if (epProg.Status is BatchEpisodeStatus.Completed or BatchEpisodeStatus.Excluded)
                    {
                        continue;
                    }

                    episodeById.TryGetValue(epProg.EpisodeId, out var episode);
                    var targetWords = ResolveTargetWordCount(episode);
                    var epRemainingStages = CollectRemainingStagesForProgress(epProg, options);
                    if (epRemainingStages.Count == 0)
                    {
                        continue;
                    }

                    novelRemainingEpCount++;
                    if (!epProg.BodySaved)
                    {
                        novelTotalWords += targetWords;
                    }

                    var isActiveEp = includeRunningItems &&
                                     item.Status == BatchQueueItemStatus.Running &&
                                     string.Equals(runState.CurrentEpisodeId, epProg.EpisodeId, StringComparison.Ordinal);

                    foreach (var stage in epRemainingStages)
                    {
                        var sec = EstimateStageDuration(
                            stage,
                            targetWords,
                            draftSecPer1kChars,
                            handoverSec,
                            redundancySec,
                            consistencySec,
                            illustrationSec,
                            comfyDispatchSec,
                            requiredStagesPresent,
                            missingStagesSet);

                        if (sec.HasValue)
                        {
                            var adjusted = sec.Value;
                            if (isActiveEp && stage == runState.CurrentStage && liveActiveStageElapsedSeconds > 0)
                            {
                                // Smoothly subtract elapsed time for the active stage, keeping at least 10% floor
                                adjusted = Math.Max(adjusted * 0.10, adjusted - liveActiveStageElapsedSeconds);
                            }
                            novelEstSec += adjusted;
                            novelHasAnyKnownEstimate = true;
                        }
                    }
                }
            }
            else
            {
                var selectedSet = new HashSet<string>(
                    item.EpisodeIds.Where(id => !string.IsNullOrWhiteSpace(id)),
                    StringComparer.Ordinal);

                foreach (var ep in orderedEpisodes)
                {
                    if (!selectedSet.Contains(ep.Id))
                    {
                        continue;
                    }

                    var hasExisting = hasExistingBodyOnDisk(novel, ep) ||
                                      (hasUnsavedBodyInEditor?.Invoke(ep.Id) == true);
                    if (hasExisting)
                    {
                        novelSkippedCount++;
                        continue;
                    }

                    if (string.IsNullOrWhiteSpace(ep.OutlineMemo))
                    {
                        continue;
                    }

                    novelRemainingEpCount++;
                    var targetWords = ResolveTargetWordCount(ep);
                    novelTotalWords += targetWords;

                    var stages = CollectAllEnabledStages(options);
                    foreach (var stage in stages)
                    {
                        var sec = EstimateStageDuration(
                            stage,
                            targetWords,
                            draftSecPer1kChars,
                            handoverSec,
                            redundancySec,
                            consistencySec,
                            illustrationSec,
                            comfyDispatchSec,
                            requiredStagesPresent,
                            missingStagesSet);

                        if (sec.HasValue)
                        {
                            novelEstSec += sec.Value;
                            novelHasAnyKnownEstimate = true;
                        }
                    }
                }
            }

            if (novelRemainingEpCount == 0 && novelSkippedCount == 0)
            {
                continue;
            }

            if (novelRemainingEpCount > 0)
            {
                result.RunnableNovelCount++;
            }
            result.RemainingEpisodeCount += novelRemainingEpCount;
            result.SkippedExistingBodyCount += novelSkippedCount;
            result.TotalTargetWordCount += novelTotalWords;

            if (novelHasAnyKnownEstimate)
            {
                totalEstimatedSeconds += novelEstSec;
                anyKnownStageEstimated = true;
            }

            result.Novels.Add(new BatchNovelEstimateItem
            {
                DisplayOrder = ++displayOrder,
                NovelId = novel.Id,
                NovelTitle = novel.DisplayTitle,
                IsResumeItem = isResumeItem,
                TargetEpisodeCount = novelRemainingEpCount,
                SkippedExistingBodyCount = novelSkippedCount,
                TotalTargetWordCount = novelTotalWords,
                EstimatedSeconds = novelHasAnyKnownEstimate ? novelEstSec : null
            });
        }

        // Order missing stages cleanly in pipeline order
        var stageOrder = new[]
        {
            BatchStage.DraftingBody,
            BatchStage.ExtractingHandover,
            BatchStage.CheckingRedundancy,
            BatchStage.CheckingConsistency,
            BatchStage.ProposingIllustrations
        };
        result.MissingStages = stageOrder.Where(missingStagesSet.Contains).ToList();

        // Determine confidence status
        var hasAnyLlmSample = result.StageSampleCounts.Any(kv =>
            kv.Key is BatchStage.DraftingBody
                or BatchStage.ExtractingHandover
                or BatchStage.CheckingRedundancy
                or BatchStage.CheckingConsistency
                or BatchStage.ProposingIllustrations &&
            kv.Value > 0);

        if (!anyKnownStageEstimated || !hasAnyLlmSample || result.RemainingEpisodeCount == 0)
        {
            result.Status = BatchEstimateStatus.NoData;
            result.EstimatedTotalSeconds = null;
            result.EstimatedCompletionAt = null;
        }
        else if (result.MissingStages.Count > 0)
        {
            result.Status = BatchEstimateStatus.Partial;
            result.EstimatedTotalSeconds = Math.Max(1.0, totalEstimatedSeconds);
            result.EstimatedCompletionAt = now.AddSeconds(result.EstimatedTotalSeconds.Value);
        }
        else
        {
            result.Status = BatchEstimateStatus.Ready;
            result.EstimatedTotalSeconds = Math.Max(1.0, totalEstimatedSeconds);
            result.EstimatedCompletionAt = now.AddSeconds(result.EstimatedTotalSeconds.Value);
        }

        return result;
    }

    /// <summary>
    /// Formats an approximate duration using localized units (e.g. "約 45秒", "約 18分", "約 1時間 25分").
    /// </summary>
    public static string FormatDurationApprox(double totalSeconds, LocalizationService? loc = null)
    {
        loc ??= LocalizationService.Instance;
        var roundedSec = Math.Max(1, (int)Math.Round(totalSeconds));
        if (roundedSec < 60)
        {
            return loc.Format("Batch.Eta.DurationSeconds", roundedSec);
        }

        var totalMinutes = Math.Max(1, (int)Math.Round(totalSeconds / 60.0));
        var hours = totalMinutes / 60;
        var minutes = totalMinutes % 60;

        if (hours == 0)
        {
            return loc.Format("Batch.Eta.DurationMinutes", minutes);
        }

        if (minutes == 0)
        {
            return loc.Format("Batch.Eta.DurationHours", hours);
        }

        return loc.Format("Batch.Eta.DurationHoursMinutes", hours, minutes);
    }

    /// <summary>
    /// Formats a predicted completion clock time ("HH:mm" if today, or "MM/dd HH:mm" if another day).
    /// </summary>
    public static string FormatCompletionClock(DateTimeOffset completionAt, DateTimeOffset? nowOverride = null)
    {
        var now = (nowOverride ?? DateTimeOffset.Now).ToLocalTime();
        var local = completionAt.ToLocalTime();
        return local.Date == now.Date
            ? local.ToString("HH:mm")
            : local.ToString("MM/dd HH:mm");
    }

    private static List<BatchStage> CollectAllEnabledStages(BatchExecutionOptions options)
    {
        var stages = new List<BatchStage>
        {
            BatchStage.DraftingBody,
            BatchStage.ExtractingHandover
        };
        if (options.RunRedundancyCheck) stages.Add(BatchStage.CheckingRedundancy);
        if (options.RunConsistencyCheck) stages.Add(BatchStage.CheckingConsistency);
        if (options.RunIllustrationProposal) stages.Add(BatchStage.ProposingIllustrations);
        if (options.DispatchToComfyUi) stages.Add(BatchStage.DispatchingComfyUi);
        return stages;
    }

    private static List<BatchStage> CollectRemainingStagesForProgress(BatchEpisodeProgress epProg, BatchExecutionOptions options)
    {
        var stages = new List<BatchStage>();
        if (!epProg.BodySaved) stages.Add(BatchStage.DraftingBody);
        if (!epProg.HandoverSaved) stages.Add(BatchStage.ExtractingHandover);
        if (options.RunRedundancyCheck && !epProg.RedundancyCheckDone) stages.Add(BatchStage.CheckingRedundancy);
        if (options.RunConsistencyCheck && !epProg.ConsistencyCheckDone) stages.Add(BatchStage.CheckingConsistency);
        if (options.RunIllustrationProposal && !epProg.IllustrationProposalDone) stages.Add(BatchStage.ProposingIllustrations);
        if (options.DispatchToComfyUi && !epProg.ComfyUiDispatchDone) stages.Add(BatchStage.DispatchingComfyUi);
        return stages;
    }

    private static double? EstimateStageDuration(
        BatchStage stage,
        int targetWords,
        double? draftSecPer1kChars,
        double? handoverSec,
        double? redundancySec,
        double? consistencySec,
        double? illustrationSec,
        double comfyDispatchSec,
        HashSet<BatchStage> requiredStagesPresent,
        HashSet<BatchStage> missingStages)
    {
        switch (stage)
        {
            case BatchStage.DraftingBody:
                requiredStagesPresent.Add(stage);
                if (draftSecPer1kChars.HasValue)
                {
                    return draftSecPer1kChars.Value * (Math.Clamp(targetWords, MinNormalizationWords, MaxNormalizationWords) / 1000.0);
                }
                missingStages.Add(stage);
                return null;

            case BatchStage.ExtractingHandover:
                requiredStagesPresent.Add(stage);
                if (handoverSec.HasValue)
                {
                    return handoverSec.Value;
                }
                // Handover often reuses DraftEpisode output inline (< 1s), so only flag missing if DraftingBody also has no samples
                if (!draftSecPer1kChars.HasValue)
                {
                    missingStages.Add(stage);
                    return null;
                }
                return NegligibleLocalStageSeconds;

            case BatchStage.CheckingRedundancy:
                requiredStagesPresent.Add(stage);
                if (redundancySec.HasValue) return redundancySec.Value;
                missingStages.Add(stage);
                return null;

            case BatchStage.CheckingConsistency:
                requiredStagesPresent.Add(stage);
                if (consistencySec.HasValue) return consistencySec.Value;
                missingStages.Add(stage);
                return null;

            case BatchStage.ProposingIllustrations:
                requiredStagesPresent.Add(stage);
                if (illustrationSec.HasValue) return illustrationSec.Value;
                missingStages.Add(stage);
                return null;

            case BatchStage.DispatchingComfyUi:
            case BatchStage.ApplyingRedundancyFixes:
                return comfyDispatchSec;

            default:
                return null;
        }
    }

    private static double? ComputeDraftSecondsPer1000Chars(List<BatchTimingSample> modelSamples)
    {
        var values = modelSamples
            .Where(s => s.Stage == BatchStage.DraftingBody)
            .OrderByDescending(s => s.RecordedAt)
            .Take(30)
            .Select(s =>
            {
                var effectiveWords = s.ActualWordCount > 0
                    ? s.ActualWordCount
                    : (s.TargetWordCount > 0 ? s.TargetWordCount : DefaultEpisodeTargetWords);
                effectiveWords = Math.Clamp(effectiveWords, MinNormalizationWords, MaxNormalizationWords);
                return s.DurationSeconds / (effectiveWords / 1000.0);
            })
            .ToList();

        return ComputeMedian(values);
    }

    private static double? ComputeStageMedianSeconds(List<BatchTimingSample> modelSamples, BatchStage stage)
    {
        var values = modelSamples
            .Where(s => s.Stage == stage)
            .OrderByDescending(s => s.RecordedAt)
            .Take(30)
            .Select(s => s.DurationSeconds)
            .ToList();

        return ComputeMedian(values);
    }

    private static double? ComputeIllustrationMedianSeconds(List<BatchTimingSample> modelSamples, bool includeComfyUiPrompt)
    {
        var all = modelSamples
            .Where(s => s.Stage == BatchStage.ProposingIllustrations)
            .OrderByDescending(s => s.RecordedAt)
            .Take(30)
            .ToList();

        if (all.Count == 0) return null;

        var matching = all.Where(s => s.IncludedComfyUiPrompt == includeComfyUiPrompt).ToList();
        var source = matching.Count >= 2 ? matching : all;
        return ComputeMedian(source.Select(s => s.DurationSeconds).ToList());
    }

    internal static double? ComputeMedian(List<double> values)
    {
        if (values.Count == 0) return null;
        values.Sort();
        var mid = values.Count / 2;
        return values.Count % 2 == 1
            ? values[mid]
            : (values[mid - 1] + values[mid]) * 0.5;
    }

    private static int ResolveTargetWordCount(NovelEpisode? episode) =>
        episode is not null && episode.TargetWordCount > 0
            ? episode.TargetWordCount
            : DefaultEpisodeTargetWords;
}
