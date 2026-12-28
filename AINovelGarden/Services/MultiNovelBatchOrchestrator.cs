using AINovelGarden.Models;

namespace AINovelGarden.Services;

/// <summary>
/// Orchestrates serial unattended batch execution across multiple novels in a BatchQueueState.
/// Delegates per-novel execution (including per-episode ComfyUI dispatch) to BatchWritingRunner,
/// classifies errors into NovelSpecific (advance to next novel) vs GlobalHalt (stop entire queue),
/// and persists queue progress after every state transition.
/// </summary>
public sealed class MultiNovelBatchOrchestrator
{
    private readonly PortablePathService _paths;
    private readonly WorkspaceRepository _repository;
    private readonly BatchWritingRunner _runner;
    private readonly IOllamaClient _ollamaClient;

    public MultiNovelBatchOrchestrator(
        PortablePathService paths,
        WorkspaceRepository repository,
        BatchWritingRunner runner,
        IOllamaClient ollamaClient)
    {
        _paths = paths;
        _repository = repository;
        _runner = runner;
        _ollamaClient = ollamaClient;
    }

    /// <summary>
    /// Normalizes a queue loaded after an unexpected shutdown: any stale Running status
    /// is converted to Paused so the user can explicitly decide when to resume (never auto-runs).
    /// </summary>
    public static bool NormalizeInterruptedQueue(BatchQueueState queue)
    {
        var changed = false;

        if (queue.RunStatus == BatchRunStatus.Running)
        {
            queue.RunStatus = BatchRunStatus.Paused;
            changed = true;
        }

        var sorted = queue.Items.OrderBy(i => i.OrderIndex).ToList();
        for (var i = 0; i < sorted.Count; i++)
        {
            if (sorted[i].OrderIndex != i)
            {
                sorted[i].OrderIndex = i;
                changed = true;
            }

            if (sorted[i].Status == BatchQueueItemStatus.Running)
            {
                sorted[i].Status = BatchQueueItemStatus.Paused;
                changed = true;
            }
        }

        if (changed)
        {
            queue.Items = sorted;
            queue.UpdatedAt = DateTimeOffset.Now;
        }

        return changed;
    }

    /// <summary>
    /// Validates Ollama connectivity, optional ComfyUI dispatcher availability, and all runnable
    /// queued novels before starting a multi-novel batch run.
    /// </summary>
    public async Task<MultiNovelBatchPreFlightReport> ValidateQueuePreFlightAsync(
        BatchQueueState queue,
        Func<string, NovelProject?> novelLookup,
        Func<NovelProject, IReadOnlyList<NovelEpisode>> episodesLookup,
        AppSettings settings,
        Func<string, bool>? isNovelDetachedInOtherWindow = null,
        Func<string, bool>? hasUnsavedBodyInEditor = null,
        CancellationToken ct = default)
    {
        var loc = LocalizationService.Instance;
        var blocking = new List<string>();
        var warnings = new List<string>();
        var locked = BatchWritingRunner.CreateLockedOllamaSettings(settings);

        var runnableItems = queue.Items
            .OrderBy(i => i.OrderIndex)
            .Where(i => i.Status is BatchQueueItemStatus.Pending or BatchQueueItemStatus.Paused)
            .ToList();

        if (runnableItems.Count == 0)
        {
            blocking.Add(loc.Get("Batch.Queue.PreFlight.NoRunnableItems"));
            return new MultiNovelBatchPreFlightReport
            {
                EligibleNovelCount = 0,
                TotalEligibleEpisodeCount = 0,
                BlockingIssues = blocking,
                Warnings = warnings
            };
        }

        // 1. Validate Ollama once for the entire queue
        try
        {
            OllamaClient.NormalizeBaseUrl(locked.OllamaBaseUrl);
        }
        catch (Exception ex)
        {
            blocking.Add(ex.Message);
        }

        if (string.IsNullOrWhiteSpace(locked.OllamaModel))
        {
            blocking.Add(loc.Get("Batch.PreFlight.OllamaModelMissing"));
        }
        else if (blocking.Count == 0)
        {
            var conn = await _ollamaClient.TestConnectionAsync(locked, ct);
            if (!conn.Success)
            {
                blocking.Add(loc.Format("Batch.PreFlight.OllamaConnectionFailed", conn.Message));
            }
            else if (conn.Models.Count > 0 &&
                     !conn.Models.Any(m => string.Equals(m.Name, locked.OllamaModel, StringComparison.OrdinalIgnoreCase)))
            {
                blocking.Add(loc.Format("Batch.PreFlight.OllamaModelNotFound", locked.OllamaModel));
            }
        }

        // 2. Validate ComfyUI WorkflowDispatcher directory if ComfyUI dispatch is enabled
        if (queue.Options.DispatchToComfyUi)
        {
            var diag = ComfyUiWorkflowDispatcherClient.Diagnose(
                locked.ComfyUiDispatcherDataDirectory,
                _paths.DataDirectory,
                locked.ComfyUiRemoteDataRootPath);
            if (!diag.Success)
            {
                blocking.Add(loc.Format("Batch.Queue.PreFlight.ComfyUiNotReady", diag.Summary));
            }
        }

        // 3. Validate each runnable novel's episodes
        var eligibleNovelCount = 0;
        var totalEligibleEpisodes = 0;

        foreach (var item in runnableItems)
        {
            var novel = novelLookup(item.NovelId);
            if (novel is null)
            {
                warnings.Add(loc.Format("Batch.Queue.PreFlight.NovelNotFound", item.NovelTitleSnapshot));
                continue;
            }

            if (isNovelDetachedInOtherWindow?.Invoke(novel.Id) == true)
            {
                blocking.Add(loc.Format("Batch.Queue.PreFlight.NovelDetached", novel.DisplayTitle));
                continue;
            }

            var episodes = episodesLookup(novel);

            // Paused item with resumable saved BatchRunState
            if (item.Status == BatchQueueItemStatus.Paused)
            {
                var saved = _repository.LoadBatchRunState(novel);
                if (saved is not null)
                {
                    saved.Options = queue.Options.Clone();
                    var resumeCheck = _runner.InspectResumeState(novel, episodes, saved);
                    if (resumeCheck.CanResume)
                    {
                        eligibleNovelCount++;
                        var remaining = saved.Episodes.Count(e =>
                            e.Status is not BatchEpisodeStatus.Completed
                                and not BatchEpisodeStatus.SkippedExistingBody
                                and not BatchEpisodeStatus.Excluded);
                        totalEligibleEpisodes += Math.Max(1, remaining);
                        foreach (var w in resumeCheck.Warnings)
                        {
                            warnings.Add($"[{novel.DisplayTitle}] {w}");
                        }
                        continue;
                    }
                }
            }

            var selectedSet = new HashSet<string>(
                item.EpisodeIds.Where(id => !string.IsNullOrWhiteSpace(id)),
                StringComparer.Ordinal);

            if (selectedSet.Count == 0)
            {
                warnings.Add(loc.Format("Batch.Queue.PreFlight.NoEpisodesInNovel", novel.DisplayTitle));
                continue;
            }

            var ordered = NovelStructureOrder.OrderEpisodes(novel, episodes);
            var novelEligible = 0;

            foreach (var ep in ordered)
            {
                if (!selectedSet.Contains(ep.Id))
                {
                    continue;
                }

                if (ep.IsStandalone)
                {
                    blocking.Add($"[{novel.DisplayTitle}] {loc.Format("Batch.PreFlight.StandaloneNotAllowed", ep.DisplayTitle)}");
                    continue;
                }

                var hasBody = _repository.HasExistingEpisodeBody(novel, ep) ||
                              (hasUnsavedBodyInEditor?.Invoke(ep.Id) == true);
                if (hasBody)
                {
                    warnings.Add($"[{novel.DisplayTitle}] {loc.Format("Batch.PreFlight.ExistingBodyWillSkip", ep.EpisodeLabel, ep.DisplayTitle)}");
                    continue;
                }

                if (string.IsNullOrWhiteSpace(ep.OutlineMemo))
                {
                    blocking.Add($"[{novel.DisplayTitle}] {loc.Format("Batch.PreFlight.MissingOutline", ep.EpisodeLabel, ep.DisplayTitle)}");
                    continue;
                }

                novelEligible++;
            }

            if (novelEligible > 0)
            {
                eligibleNovelCount++;
                totalEligibleEpisodes += novelEligible;
            }
            else
            {
                warnings.Add(loc.Format("Batch.Queue.PreFlight.NoUnwrittenInNovel", novel.DisplayTitle));
            }
        }

        if (eligibleNovelCount == 0 && blocking.Count == 0)
        {
            blocking.Add(loc.Get("Batch.Queue.PreFlight.NoRunnableItems"));
        }

        return new MultiNovelBatchPreFlightReport
        {
            EligibleNovelCount = eligibleNovelCount,
            TotalEligibleEpisodeCount = totalEligibleEpisodes,
            BlockingIssues = blocking,
            Warnings = warnings
        };
    }

    /// <summary>
    /// Executes all Pending/Paused items in the queue serially, advancing across novel-specific
    /// errors and halting immediately on global errors (LLM unreachable, quota exceeded, disk full).
    /// </summary>
    public async Task<BatchQueueState> RunQueueAsync(
        BatchQueueState queue,
        Func<string, NovelProject?> novelLookup,
        Func<NovelProject, List<NovelEpisode>> episodesLookup,
        AppSettings settingsSnapshot,
        Func<bool> isPauseRequested,
        Func<string, bool>? isNovelDetachedInOtherWindow = null,
        Func<string, bool>? hasUnsavedBodyInEditor = null,
        Action<string?>? setActiveBatchNovelId = null,
        Action<BatchQueueState>? onQueueUpdated = null,
        Action<NovelProject, BatchRunState>? onNovelRunStateUpdated = null,
        Action<NovelProject, NovelEpisode>? onEpisodeSaved = null,
        Action<NovelProject, NovelEpisode>? saveEpisodeAction = null,
        Action<NovelProject, BatchRunState>? saveNovelStateAction = null,
        Action<BatchQueueState>? saveQueueAction = null,
        CancellationToken ct = default)
    {
        var loc = LocalizationService.Instance;
        var saveQueue = saveQueueAction ?? _repository.SaveBatchQueue;
        var lockedSettings = BatchWritingRunner.CreateLockedOllamaSettings(settingsSnapshot);

        queue.RunStatus = BatchRunStatus.Running;
        queue.LastGlobalError = null;
        queue.UpdatedAt = DateTimeOffset.Now;
        PersistQueue(queue, saveQueue, onQueueUpdated);

        var itemsToRun = queue.Items
            .OrderBy(i => i.OrderIndex)
            .Where(i => i.Status is BatchQueueItemStatus.Pending or BatchQueueItemStatus.Paused)
            .ToList();

        foreach (var item in itemsToRun)
        {
            if (ct.IsCancellationRequested)
            {
                queue.RunStatus = BatchRunStatus.Canceled;
                queue.ActiveQueueItemId = null;
                PersistQueue(queue, saveQueue, onQueueUpdated);
                return queue;
            }

            if (isPauseRequested())
            {
                queue.RunStatus = BatchRunStatus.Paused;
                queue.ActiveQueueItemId = item.QueueItemId;
                PersistQueue(queue, saveQueue, onQueueUpdated);
                return queue;
            }

            var novel = novelLookup(item.NovelId);
            if (novel is null)
            {
                item.Status = BatchQueueItemStatus.Failed;
                item.ErrorMessage = loc.Format("Batch.Queue.PreFlight.NovelNotFound", item.NovelTitleSnapshot);
                item.CurrentStage = BatchStage.None;
                PersistQueue(queue, saveQueue, onQueueUpdated);
                continue;
            }

            item.NovelTitleSnapshot = novel.DisplayTitle;

            if (isNovelDetachedInOtherWindow?.Invoke(novel.Id) == true)
            {
                item.Status = BatchQueueItemStatus.Failed;
                item.ErrorMessage = loc.Format("Batch.Queue.PreFlight.NovelDetached", novel.DisplayTitle);
                item.CurrentStage = BatchStage.None;
                PersistQueue(queue, saveQueue, onQueueUpdated);
                continue;
            }

            var allEpisodes = episodesLookup(novel);
            BatchRunState? runState = null;

            // Resume existing BatchRunState if the item was Paused
            if (item.Status == BatchQueueItemStatus.Paused)
            {
                var saved = _repository.LoadBatchRunState(novel);
                if (saved is not null &&
                    string.Equals(saved.NovelId, novel.Id, StringComparison.Ordinal))
                {
                    saved.Options = queue.Options.Clone();
                    saved.StoppedByGlobalError = false;
                    var resumeCheck = _runner.InspectResumeState(novel, allEpisodes, saved);
                    if (resumeCheck.CanResume)
                    {
                        runState = saved;
                    }
                }
            }

            // Otherwise create a fresh BatchRunState for this queued novel
            if (runState is null)
            {
                var report = BuildPerNovelPreFlightSnapshot(novel, allEpisodes, item.EpisodeIds, lockedSettings, hasUnsavedBodyInEditor);
                if (report.EligibleEpisodeIds.Count == 0)
                {
                    item.Status = report.SkippedExistingBodyEpisodeIds.Count > 0
                        ? BatchQueueItemStatus.Completed
                        : BatchQueueItemStatus.Skipped;
                    item.CurrentStage = BatchStage.None;
                    item.CompletedAt = DateTimeOffset.Now;
                    PersistQueue(queue, saveQueue, onQueueUpdated);
                    continue;
                }

                runState = _runner.CreateInitialRunState(novel, allEpisodes, report, queue.Options);
            }

            item.Status = BatchQueueItemStatus.Running;
            item.ErrorMessage = null;
            item.TotalEpisodeCount = runState.Episodes.Count(e =>
                e.Status is not BatchEpisodeStatus.SkippedExistingBody and not BatchEpisodeStatus.Excluded);
            queue.ActiveQueueItemId = item.QueueItemId;
            PersistQueue(queue, saveQueue, onQueueUpdated);

            try
            {
                setActiveBatchNovelId?.Invoke(novel.Id);

                runState = await _runner.RunAsync(
                    novel,
                    allEpisodes,
                    runState,
                    lockedSettings,
                    isPauseRequested,
                    onStateUpdated: rs =>
                    {
                        SyncQueueItemFromRunState(item, rs, allEpisodes);
                        PersistQueue(queue, saveQueue, onQueueUpdated);
                        onNovelRunStateUpdated?.Invoke(novel, rs);
                    },
                    onEpisodeSaved: ep => onEpisodeSaved?.Invoke(novel, ep),
                    hasUnsavedBodyInEditor: hasUnsavedBodyInEditor,
                    saveEpisodeAction: saveEpisodeAction,
                    saveStateAction: saveNovelStateAction,
                    ct: ct);
            }
            catch (OperationCanceledException)
            {
                item.Status = BatchQueueItemStatus.Canceled;
                item.CurrentStage = BatchStage.None;
                queue.RunStatus = BatchRunStatus.Canceled;
                queue.ActiveQueueItemId = null;
                PersistQueue(queue, saveQueue, onQueueUpdated);
                return queue;
            }
            catch (Exception ex)
            {
                item.Status = BatchQueueItemStatus.Failed;
                item.ErrorMessage = ex.Message;
                item.CurrentStage = BatchStage.None;

                if (BatchErrorClassifier.Classify(ex, ex.Message) == BatchErrorSeverity.GlobalHalt)
                {
                    queue.RunStatus = BatchRunStatus.Failed;
                    queue.LastGlobalError = ex.Message;
                    queue.ActiveQueueItemId = item.QueueItemId;
                    PersistQueue(queue, saveQueue, onQueueUpdated);
                    return queue;
                }

                PersistQueue(queue, saveQueue, onQueueUpdated);
                continue;
            }
            finally
            {
                setActiveBatchNovelId?.Invoke(null);
            }

            SyncQueueItemFromRunState(item, runState, allEpisodes);

            switch (runState.Status)
            {
                case BatchRunStatus.Completed:
                    item.Status = BatchQueueItemStatus.Completed;
                    item.CurrentStage = BatchStage.None;
                    item.CurrentEpisodeTitle = null;
                    item.CompletedAt = DateTimeOffset.Now;
                    PersistQueue(queue, saveQueue, onQueueUpdated);
                    break;

                case BatchRunStatus.CompletedWithWarnings:
                    item.Status = BatchQueueItemStatus.CompletedWithWarnings;
                    item.CurrentStage = BatchStage.None;
                    item.CurrentEpisodeTitle = null;
                    item.CompletedAt = DateTimeOffset.Now;
                    PersistQueue(queue, saveQueue, onQueueUpdated);
                    break;

                case BatchRunStatus.Paused:
                    item.Status = BatchQueueItemStatus.Paused;
                    queue.RunStatus = BatchRunStatus.Paused;
                    queue.ActiveQueueItemId = item.QueueItemId;
                    PersistQueue(queue, saveQueue, onQueueUpdated);
                    return queue;

                case BatchRunStatus.Canceled:
                    item.Status = BatchQueueItemStatus.Canceled;
                    item.CurrentStage = BatchStage.None;
                    queue.RunStatus = BatchRunStatus.Canceled;
                    queue.ActiveQueueItemId = null;
                    PersistQueue(queue, saveQueue, onQueueUpdated);
                    return queue;

                case BatchRunStatus.Failed:
                default:
                    item.Status = BatchQueueItemStatus.Failed;
                    item.ErrorMessage = runState.LastErrorMessage;
                    item.CurrentStage = BatchStage.None;

                    var isGlobal = runState.StoppedByGlobalError ||
                                   BatchErrorClassifier.Classify(null, runState.LastErrorMessage) == BatchErrorSeverity.GlobalHalt;
                    if (isGlobal)
                    {
                        queue.RunStatus = BatchRunStatus.Failed;
                        queue.LastGlobalError = runState.LastErrorMessage;
                        queue.ActiveQueueItemId = item.QueueItemId;
                        PersistQueue(queue, saveQueue, onQueueUpdated);
                        return queue;
                    }

                    // Novel-specific error: preserve completed work and advance to the next queued novel
                    PersistQueue(queue, saveQueue, onQueueUpdated);
                    break;
            }
        }

        // All eligible items processed
        queue.ActiveQueueItemId = null;
        var anyFailed = queue.Items.Any(i => i.Status == BatchQueueItemStatus.Failed);
        var anyWarnings = queue.Items.Any(i => i.Status == BatchQueueItemStatus.CompletedWithWarnings);
        var anySucceeded = queue.Items.Any(i => i.Status is BatchQueueItemStatus.Completed or BatchQueueItemStatus.CompletedWithWarnings);

        queue.RunStatus = (anyFailed, anySucceeded, anyWarnings) switch
        {
            (true, false, _) => BatchRunStatus.Failed,
            (true, true, _) => BatchRunStatus.CompletedWithWarnings,
            (_, _, true) => BatchRunStatus.CompletedWithWarnings,
            _ => BatchRunStatus.Completed
        };

        PersistQueue(queue, saveQueue, onQueueUpdated);
        return queue;
    }

    private BatchPreFlightReport BuildPerNovelPreFlightSnapshot(
        NovelProject novel,
        IReadOnlyList<NovelEpisode> allEpisodes,
        IReadOnlyList<string> selectedEpisodeIds,
        AppSettings lockedSettings,
        Func<string, bool>? hasUnsavedBodyInEditor)
    {
        var selectedSet = new HashSet<string>(
            selectedEpisodeIds.Where(id => !string.IsNullOrWhiteSpace(id)),
            StringComparer.Ordinal);
        var ordered = NovelStructureOrder.OrderEpisodes(novel, allEpisodes);
        var eligible = new List<string>();
        var skipped = new List<string>();

        foreach (var ep in ordered)
        {
            if (!selectedSet.Contains(ep.Id) || ep.IsStandalone)
            {
                continue;
            }

            var hasBody = _repository.HasExistingEpisodeBody(novel, ep) ||
                          (hasUnsavedBodyInEditor?.Invoke(ep.Id) == true);
            if (hasBody)
            {
                skipped.Add(ep.Id);
                continue;
            }

            if (string.IsNullOrWhiteSpace(ep.OutlineMemo))
            {
                continue;
            }

            eligible.Add(ep.Id);
        }

        return new BatchPreFlightReport
        {
            NovelId = novel.Id,
            NovelTitle = novel.DisplayTitle,
            OllamaBaseUrl = lockedSettings.OllamaBaseUrl,
            OllamaModel = lockedSettings.OllamaModel,
            WritingLanguageCode = LocalizationService.Instance.CurrentLanguageCode,
            EligibleEpisodeIds = eligible,
            SkippedExistingBodyEpisodeIds = skipped
        };
    }

    private static void SyncQueueItemFromRunState(
        BatchQueueItem item,
        BatchRunState runState,
        IReadOnlyList<NovelEpisode> allEpisodes)
    {
        var activeEpisodes = runState.Episodes
            .Where(e => e.Status is not BatchEpisodeStatus.SkippedExistingBody and not BatchEpisodeStatus.Excluded)
            .ToList();

        item.TotalEpisodeCount = activeEpisodes.Count;
        item.CompletedEpisodeCount = activeEpisodes.Count(e =>
            e.Status is BatchEpisodeStatus.Completed or BatchEpisodeStatus.NeedsReview);
        item.WarningCount = activeEpisodes.Count(e => e.Status == BatchEpisodeStatus.NeedsReview);
        item.ComfyUiDispatchedCount = activeEpisodes.Sum(e => e.ComfyUiDispatchedCount);
        item.CurrentStage = runState.CurrentStage;

        if (!string.IsNullOrWhiteSpace(runState.CurrentEpisodeId))
        {
            var ep = allEpisodes.FirstOrDefault(e => string.Equals(e.Id, runState.CurrentEpisodeId, StringComparison.Ordinal));
            item.CurrentEpisodeTitle = ep is not null
                ? $"{ep.EpisodeLabel} {ep.DisplayTitle}"
                : runState.Episodes.FirstOrDefault(e => e.EpisodeId == runState.CurrentEpisodeId)?.EpisodeTitleSnapshot;
        }
    }

    private static void PersistQueue(
        BatchQueueState queue,
        Action<BatchQueueState> saveQueue,
        Action<BatchQueueState>? onQueueUpdated)
    {
        queue.UpdatedAt = DateTimeOffset.Now;
        saveQueue(queue);
        onQueueUpdated?.Invoke(queue);
    }
}
