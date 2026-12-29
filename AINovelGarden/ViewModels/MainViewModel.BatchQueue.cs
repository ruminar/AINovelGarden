using System.Collections.ObjectModel;
using System.Windows.Input;
using AINovelGarden.Infrastructure;
using AINovelGarden.Models;
using AINovelGarden.Services;

namespace AINovelGarden.ViewModels;

public sealed partial class MainViewModel
{
    private BatchQueueState _batchQueueState = new();
    private bool _batchQueueLoaded;
    private bool _suppressBatchQueueSave;
    private string _activeBatchSubTab = "Prepare";
    private BatchQueueItemViewModel? _selectedBatchQueueItem;
    private string _batchQueueProgressHeadline = string.Empty;
    private string _batchQueueEtaText = string.Empty;
    private string _batchQueueErrorBanner = string.Empty;
    private BatchRunState? _activeLiveBatchRunState;
    private string? _liveTrackedStageKey;
    private DateTimeOffset _liveTrackedStageStartedAt;
    private System.Windows.Threading.DispatcherTimer? _batchEtaRefreshTimer;

    public ObservableCollection<BatchQueueItemViewModel> BatchQueueItems { get; } = [];
    public ObservableCollection<BatchQueueEpisodeResultViewModel> SelectedQueueItemEpisodes { get; } = [];
    public ObservableCollection<string> BatchQueuePreFlightMessages { get; } = [];
    public IReadOnlyList<int> BatchQueueComfyUiDispatchCountOptions { get; } = [1, 2, 3, 4, 5, 10];

    public ICommand SwitchBatchSubTabCommand { get; private set; } = null!;
    public ICommand RegisterCurrentNovelToBatchQueueCommand { get; private set; } = null!;
    public ICommand RemoveBatchQueueItemCommand { get; private set; } = null!;
    public ICommand MoveBatchQueueItemUpCommand { get; private set; } = null!;
    public ICommand MoveBatchQueueItemDownCommand { get; private set; } = null!;
    public ICommand OpenBatchQueueItemInPrepareCommand { get; private set; } = null!;
    public ICommand ResetBatchQueueItemStatusCommand { get; private set; } = null!;
    public ICommand ClearCompletedBatchQueueItemsCommand { get; private set; } = null!;
    public ICommand RunBatchQueuePreFlightCommand { get; private set; } = null!;
    public ICommand StartBatchQueueCommand { get; private set; } = null!;
    public ICommand PauseBatchQueueCommand { get; private set; } = null!;
    public ICommand ResumeBatchQueueCommand { get; private set; } = null!;
    public ICommand CancelBatchQueueCommand { get; private set; } = null!;
    public ICommand OpenBatchQueueEpisodeResultCommand { get; private set; } = null!;
    public ICommand OpenBatchQueueEpisodeRedundancyCommand { get; private set; } = null!;
    public ICommand OpenBatchQueueEpisodeConsistencyCommand { get; private set; } = null!;
    public ICommand OpenBatchQueueEpisodeIllustrationsCommand { get; private set; } = null!;

    public BatchQueueState CurrentBatchQueueState => _batchQueueState;

    public string ActiveBatchSubTab
    {
        get => _activeBatchSubTab;
        set
        {
            var normalized = string.Equals(value, "Execute", StringComparison.OrdinalIgnoreCase)
                ? "Execute"
                : "Prepare";
            if (!SetProperty(ref _activeBatchSubTab, normalized))
            {
                return;
            }
            OnPropertyChanged(nameof(IsBatchPrepareActive));
            OnPropertyChanged(nameof(IsBatchExecuteActive));
            if (IsBatchExecuteActive)
            {
                EnsureBatchQueueLoaded();
                RefreshSelectedQueueItemEpisodes();
                RefreshBatchQueueEtaText();
            }
        }
    }

    public bool IsBatchPrepareActive => string.Equals(_activeBatchSubTab, "Prepare", StringComparison.Ordinal);
    public bool IsBatchExecuteActive => string.Equals(_activeBatchSubTab, "Execute", StringComparison.Ordinal);

    public int BatchQueueBadgeCount => BatchQueueItems.Count;

    public string BatchExecuteTabLabel =>
        LocalizationService.Instance.Format("Batch.SubTab.ExecuteWithCount", BatchQueueItems.Count);

    public bool IsCurrentNovelInBatchQueue =>
        SelectedNovel is not null &&
        _batchQueueState.Items.Any(i => string.Equals(i.NovelId, SelectedNovel.Id, StringComparison.Ordinal));

    public string BatchRegisterButtonLabel =>
        IsCurrentNovelInBatchQueue
            ? LocalizationService.Instance.Get("Batch.Queue.UpdateRegistrationButton")
            : LocalizationService.Instance.Get("Batch.Queue.RegisterButton");

    public bool HasBatchQueueItems => BatchQueueItems.Count > 0;
    public bool HasNoBatchQueueItems => BatchQueueItems.Count == 0;
    public bool HasBatchQueuePreFlightMessages => BatchQueuePreFlightMessages.Count > 0;

    public BatchQueueItemViewModel? SelectedBatchQueueItem
    {
        get => _selectedBatchQueueItem;
        set
        {
            if (SetProperty(ref _selectedBatchQueueItem, value))
            {
                OnPropertyChanged(nameof(HasSelectedBatchQueueItem));
                RefreshSelectedQueueItemEpisodes();
            }
        }
    }

    public bool HasSelectedBatchQueueItem => SelectedBatchQueueItem is not null;
    public bool HasSelectedQueueItemEpisodes => SelectedQueueItemEpisodes.Count > 0;

    // --- Queue Execution Options (persisted in batch-queue.json) ---

    public bool BatchQueueRunRedundancyCheck
    {
        get => _batchQueueState.Options.RunRedundancyCheck;
        set
        {
            if (_batchQueueState.Options.RunRedundancyCheck == value) return;
            _batchQueueState.Options.RunRedundancyCheck = value;
            if (!value && _batchQueueState.Options.AutoApplyRedundancySuggestions)
            {
                _batchQueueState.Options.AutoApplyRedundancySuggestions = false;
                OnPropertyChanged(nameof(BatchQueueAutoApplyRedundancy));
            }
            OnPropertyChanged();
            SaveBatchQueueIfReady();
            RefreshBatchQueueEtaText();
        }
    }

    public bool BatchQueueAutoApplyRedundancy
    {
        get => _batchQueueState.Options.AutoApplyRedundancySuggestions;
        set
        {
            if (_batchQueueState.Options.AutoApplyRedundancySuggestions == value) return;
            _batchQueueState.Options.AutoApplyRedundancySuggestions = value;
            if (value && !_batchQueueState.Options.RunRedundancyCheck)
            {
                _batchQueueState.Options.RunRedundancyCheck = true;
                OnPropertyChanged(nameof(BatchQueueRunRedundancyCheck));
            }
            OnPropertyChanged();
            SaveBatchQueueIfReady();
            RefreshBatchQueueEtaText();
        }
    }

    public bool BatchQueueRunConsistencyCheck
    {
        get => _batchQueueState.Options.RunConsistencyCheck;
        set
        {
            if (_batchQueueState.Options.RunConsistencyCheck == value) return;
            _batchQueueState.Options.RunConsistencyCheck = value;
            OnPropertyChanged();
            SaveBatchQueueIfReady();
            RefreshBatchQueueEtaText();
        }
    }

    public bool BatchQueueRunIllustrationProposal
    {
        get => _batchQueueState.Options.RunIllustrationProposal;
        set
        {
            if (_batchQueueState.Options.RunIllustrationProposal == value) return;
            _batchQueueState.Options.RunIllustrationProposal = value;
            OnPropertyChanged();
            SaveBatchQueueIfReady();
            RefreshBatchQueueEtaText();
        }
    }

    public bool BatchQueueGenerateComfyUiPrompt
    {
        get => _batchQueueState.Options.GenerateComfyUiPrompt;
        set
        {
            if (_batchQueueState.Options.GenerateComfyUiPrompt == value) return;
            _batchQueueState.Options.GenerateComfyUiPrompt = value;
            OnPropertyChanged();
            SaveBatchQueueIfReady();
            RefreshBatchQueueEtaText();
        }
    }

    public bool BatchQueueAutoApproveIllustrations
    {
        get => _batchQueueState.Options.AutoApproveIllustrations;
        set
        {
            if (_batchQueueState.Options.AutoApproveIllustrations == value) return;
            _batchQueueState.Options.AutoApproveIllustrations = value;
            OnPropertyChanged();
            SaveBatchQueueIfReady();
        }
    }

    public bool BatchQueueDispatchToComfyUi
    {
        get => _batchQueueState.Options.DispatchToComfyUi;
        set
        {
            if (_batchQueueState.Options.DispatchToComfyUi == value) return;
            _batchQueueState.Options.DispatchToComfyUi = value;
            OnPropertyChanged();
            SaveBatchQueueIfReady();
            RefreshBatchQueueEtaText();
        }
    }

    public int BatchQueueComfyUiDispatchCount
    {
        get => Math.Clamp(_batchQueueState.Options.ComfyUiDispatchCount, 1, 20);
        set
        {
            var clamped = Math.Clamp(value, 1, 20);
            if (_batchQueueState.Options.ComfyUiDispatchCount == clamped) return;
            _batchQueueState.Options.ComfyUiDispatchCount = clamped;
            OnPropertyChanged();
            SaveBatchQueueIfReady();
        }
    }

    public string BatchQueueProgressHeadline
    {
        get => _batchQueueProgressHeadline;
        private set => SetProperty(ref _batchQueueProgressHeadline, value);
    }

    public string BatchQueueEtaText
    {
        get => _batchQueueEtaText;
        private set
        {
            if (SetProperty(ref _batchQueueEtaText, value))
            {
                OnPropertyChanged(nameof(HasBatchQueueEtaText));
            }
        }
    }

    public bool HasBatchQueueEtaText => !string.IsNullOrWhiteSpace(BatchQueueEtaText);

    public string BatchQueueErrorBanner
    {
        get => _batchQueueErrorBanner;
        private set
        {
            if (SetProperty(ref _batchQueueErrorBanner, value))
            {
                OnPropertyChanged(nameof(HasBatchQueueErrorBanner));
            }
        }
    }

    public bool HasBatchQueueErrorBanner => !string.IsNullOrWhiteSpace(BatchQueueErrorBanner);

    public string BatchQueueSummaryLine
    {
        get
        {
            var loc = LocalizationService.Instance;
            var url = string.IsNullOrWhiteSpace(Settings.OllamaBaseUrl)
                ? AppSettings.DefaultOllamaBaseUrl
                : Settings.OllamaBaseUrl;
            var model = string.IsNullOrWhiteSpace(Settings.OllamaModel)
                ? loc.Get("Common.Unset")
                : Settings.OllamaModel;
            var runnableNovels = _batchQueueState.Items.Count(i =>
                i.Status is BatchQueueItemStatus.Pending or BatchQueueItemStatus.Paused or BatchQueueItemStatus.Running);
            var totalEpisodes = _batchQueueState.Items
                .Where(i => i.Status is BatchQueueItemStatus.Pending or BatchQueueItemStatus.Paused or BatchQueueItemStatus.Running)
                .Sum(i => i.TotalEpisodeCount > 0 ? i.TotalEpisodeCount : i.EpisodeIds.Count);
            return loc.Format(
                "Batch.Queue.SummaryLine",
                runnableNovels,
                totalEpisodes,
                url,
                model,
                LocalizationService.Instance.CurrentLanguageCode);
        }
    }

    public double BatchQueueProgressPercent
    {
        get
        {
            var total = _batchQueueState.Items.Sum(i => i.TotalEpisodeCount > 0 ? i.TotalEpisodeCount : i.EpisodeIds.Count);
            if (total <= 0) return 0;
            var completed = _batchQueueState.Items.Sum(i => i.CompletedEpisodeCount);
            return Math.Clamp((completed * 100.0) / total, 0, 100);
        }
    }

    public bool CanRegisterCurrentNovelToBatchQueue =>
        SelectedNovel is not null &&
        !IsSelectedNovelLockedByBatch &&
        BatchPlanItems.Any(i => i.IsIncluded);

    public bool CanStartBatchQueue =>
        !IsAnyBatchRunning &&
        !IsBusy &&
        !IsSendingConsultation &&
        !IsConsultationModeBusy &&
        !IsPlotGrowthBusy &&
        _batchQueueState.Items.Any(i => i.Status is BatchQueueItemStatus.Pending or BatchQueueItemStatus.Paused);

    public bool CanPauseBatchQueue => _isBatchRunningLocally && !_batchPauseRequested;

    public bool CanResumeBatchQueue =>
        !IsAnyBatchRunning &&
        !IsBusy &&
        !IsSendingConsultation &&
        !IsConsultationModeBusy &&
        !IsPlotGrowthBusy &&
        (_batchQueueState.RunStatus is BatchRunStatus.Paused or BatchRunStatus.Failed or BatchRunStatus.Canceled) &&
        _batchQueueState.Items.Any(i => i.Status is BatchQueueItemStatus.Pending or BatchQueueItemStatus.Paused);

    public bool CanCancelBatchQueue => _isBatchRunningLocally;

    public bool CanModifyBatchQueue => !IsAnyBatchRunning;

    private void InitializeBatchQueueCommands()
    {
        SwitchBatchSubTabCommand = new RelayCommand(p =>
        {
            if (p is string tab)
            {
                ActiveBatchSubTab = tab;
            }
        });

        RegisterCurrentNovelToBatchQueueCommand = new RelayCommand(
            () => RegisterCurrentNovelToBatchQueue(),
            () => CanRegisterCurrentNovelToBatchQueue);

        RemoveBatchQueueItemCommand = new RelayCommand(
            p => RemoveBatchQueueItem(p as BatchQueueItemViewModel ?? SelectedBatchQueueItem),
            p => CanModifyBatchQueue && (p is BatchQueueItemViewModel || SelectedBatchQueueItem is not null));

        MoveBatchQueueItemUpCommand = new RelayCommand(
            p =>
            {
                var item = p as BatchQueueItemViewModel ?? SelectedBatchQueueItem;
                if (item is null) return;
                var idx = BatchQueueItems.IndexOf(item);
                if (idx > 0) MoveBatchQueueItem(idx, idx - 1);
            },
            p =>
            {
                if (!CanModifyBatchQueue) return false;
                var item = p as BatchQueueItemViewModel ?? SelectedBatchQueueItem;
                return item is not null && BatchQueueItems.IndexOf(item) > 0;
            });

        MoveBatchQueueItemDownCommand = new RelayCommand(
            p =>
            {
                var item = p as BatchQueueItemViewModel ?? SelectedBatchQueueItem;
                if (item is null) return;
                var idx = BatchQueueItems.IndexOf(item);
                if (idx >= 0 && idx < BatchQueueItems.Count - 1) MoveBatchQueueItem(idx, idx + 1);
            },
            p =>
            {
                if (!CanModifyBatchQueue) return false;
                var item = p as BatchQueueItemViewModel ?? SelectedBatchQueueItem;
                return item is not null && BatchQueueItems.IndexOf(item) is >= 0 and var i && i < BatchQueueItems.Count - 1;
            });

        OpenBatchQueueItemInPrepareCommand = new RelayCommand(
            p => OpenBatchQueueItemInPrepare(p as BatchQueueItemViewModel ?? SelectedBatchQueueItem),
            p => p is BatchQueueItemViewModel || SelectedBatchQueueItem is not null);

        ResetBatchQueueItemStatusCommand = new RelayCommand(
            p => ResetBatchQueueItemStatus(p as BatchQueueItemViewModel ?? SelectedBatchQueueItem),
            p => CanModifyBatchQueue && (p as BatchQueueItemViewModel ?? SelectedBatchQueueItem)?.CanResetStatus == true);

        ClearCompletedBatchQueueItemsCommand = new RelayCommand(
            ClearCompletedBatchQueueItems,
            () => CanModifyBatchQueue && _batchQueueState.Items.Any(i =>
                i.Status is BatchQueueItemStatus.Completed or BatchQueueItemStatus.CompletedWithWarnings or BatchQueueItemStatus.Skipped));

        RunBatchQueuePreFlightCommand = new AsyncRelayCommand(
            async () => { await RunBatchQueuePreFlightAsync(); },
            () => !IsAnyBatchRunning && !IsBusy && BatchQueueItems.Count > 0,
            HandleAsyncError);

        StartBatchQueueCommand = new AsyncRelayCommand(
            async () => { await StartOrResumeBatchQueueWithConfirmAsync(isResume: false); },
            () => CanStartBatchQueue,
            HandleAsyncError);

        PauseBatchQueueCommand = new RelayCommand(RequestPauseBatchWriting, () => CanPauseBatchQueue);

        ResumeBatchQueueCommand = new AsyncRelayCommand(
            async () => { await StartOrResumeBatchQueueWithConfirmAsync(isResume: true); },
            () => CanResumeBatchQueue,
            HandleAsyncError);

        CancelBatchQueueCommand = new RelayCommand(RequestCancelBatchWriting, () => CanCancelBatchQueue);

        OpenBatchQueueEpisodeResultCommand = new RelayCommand(p => OpenBatchQueueEpisodeResult(p as BatchQueueEpisodeResultViewModel, "Writing"));
        OpenBatchQueueEpisodeRedundancyCommand = new RelayCommand(p => OpenBatchQueueEpisodeResult(p as BatchQueueEpisodeResultViewModel, "Redundancy"));
        OpenBatchQueueEpisodeConsistencyCommand = new RelayCommand(p => OpenBatchQueueEpisodeResult(p as BatchQueueEpisodeResultViewModel, "Consistency"));
        OpenBatchQueueEpisodeIllustrationsCommand = new RelayCommand(p => OpenBatchQueueEpisodeResult(p as BatchQueueEpisodeResultViewModel, "Illustrations"));
    }

    internal void EnsureBatchQueueLoaded(bool forceReload = false)
    {
        if (_batchQueueLoaded && !forceReload)
        {
            RefreshBatchQueueNovelSnapshots();
            NotifyAllBatchQueueProperties();
            return;
        }

        _batchQueueLoaded = true;
        _suppressBatchQueueSave = true;
        try
        {
            _batchQueueState = Repository.LoadBatchQueue();
            var normalized = MultiNovelBatchOrchestrator.NormalizeInterruptedQueue(_batchQueueState);
            if (normalized && !_readOnlyProbe)
            {
                Repository.SaveBatchQueue(_batchQueueState);
            }

            RefreshBatchQueueNovelSnapshots();
            RebuildBatchQueueItemViewModels();
            UpdateBatchQueueHeadlineFromState();
            RefreshBatchQueueEtaText();
            NotifyAllBatchQueueProperties();
        }
        finally
        {
            _suppressBatchQueueSave = false;
        }
    }

    private void RefreshBatchQueueNovelSnapshots()
    {
        var novelById = Novels.ToDictionary(n => n.Id, StringComparer.Ordinal);
        foreach (var item in _batchQueueState.Items)
        {
            if (novelById.TryGetValue(item.NovelId, out var novel))
            {
                item.NovelTitleSnapshot = novel.DisplayTitle;
            }
        }
    }

    private void RebuildBatchQueueItemViewModels()
    {
        var prevSelectedId = SelectedBatchQueueItem?.QueueItemId;
        BatchQueueItems.Clear();
        foreach (var item in _batchQueueState.Items.OrderBy(i => i.OrderIndex))
        {
            BatchQueueItems.Add(new BatchQueueItemViewModel(item));
        }

        if (!string.IsNullOrWhiteSpace(prevSelectedId))
        {
            SelectedBatchQueueItem = BatchQueueItems.FirstOrDefault(i => string.Equals(i.QueueItemId, prevSelectedId, StringComparison.Ordinal))
                                     ?? BatchQueueItems.FirstOrDefault();
        }
        else
        {
            SelectedBatchQueueItem = BatchQueueItems.FirstOrDefault();
        }
    }

    /// <summary>
    /// Registers (or updates) the currently selected novel into the multi-novel batch queue.
    /// Does NOT auto-commit uncommitted rows: if any checked row is uncommitted, shows an error and returns false.
    /// </summary>
    public bool RegisterCurrentNovelToBatchQueue()
    {
        EnsureBatchWorkspaceLoaded();
        EnsureBatchQueueLoaded();

        var loc = LocalizationService.Instance;
        if (SelectedNovel is null || _currentBatchDraft is null)
        {
            return false;
        }

        var includedRows = _currentBatchDraft.Items.Where(i => i.IsIncluded).ToList();
        if (includedRows.Count == 0)
        {
            BatchErrorBanner = loc.Get("Batch.PreFlight.NoTargetsSelected");
            return false;
        }

        // Strict spec requirement: never auto-commit uncommitted rows on registration!
        if (includedRows.Any(i => !i.IsCommitted || string.IsNullOrWhiteSpace(i.ExistingEpisodeId)))
        {
            BatchErrorBanner = loc.Get("Batch.Queue.UncommittedError");
            return false;
        }

        var novel = SelectedNovel.Model;

        // Sync edits on committed unwritten rows to live episodes before registering
        if (!_readOnlyProbe)
        {
            var cached = GetOrLoadCachedEpisodes(novel);
            BatchPlanService.SyncCommittedUnwrittenEditsToEpisodes(Repository, novel, cached, _currentBatchDraft);
        }

        var episodeIds = includedRows
            .Select(i => i.ExistingEpisodeId!)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var existing = _batchQueueState.Items.FirstOrDefault(i =>
            string.Equals(i.NovelId, novel.Id, StringComparison.Ordinal));

        if (existing is not null)
        {
            if (existing.Status == BatchQueueItemStatus.Running)
            {
                BatchErrorBanner = loc.Get("Batch.Queue.CannotModifyRunningItem");
                return false;
            }

            existing.NovelTitleSnapshot = novel.DisplayTitle;
            existing.EpisodeIds = episodeIds;
            existing.TotalEpisodeCount = episodeIds.Count;
            existing.CompletedEpisodeCount = 0;
            existing.WarningCount = 0;
            existing.ComfyUiDispatchedCount = 0;
            existing.CurrentEpisodeTitle = null;
            existing.CurrentStage = BatchStage.None;
            existing.ErrorMessage = null;
            existing.Status = BatchQueueItemStatus.Pending;
            existing.CompletedAt = null;
            existing.EnqueuedAt = DateTimeOffset.Now;
            StatusMessage = loc.Format("Batch.Queue.UpdatedStatus", novel.DisplayTitle, episodeIds.Count);
        }
        else
        {
            _batchQueueState.Items.Add(new BatchQueueItem
            {
                NovelId = novel.Id,
                NovelTitleSnapshot = novel.DisplayTitle,
                EpisodeIds = episodeIds,
                OrderIndex = _batchQueueState.Items.Count,
                TotalEpisodeCount = episodeIds.Count,
                Status = BatchQueueItemStatus.Pending,
                EnqueuedAt = DateTimeOffset.Now
            });
            StatusMessage = loc.Format("Batch.Queue.RegisteredStatus", novel.DisplayTitle, episodeIds.Count);
        }

        ReindexBatchQueueItems();
        SaveBatchQueueIfReady();
        RebuildBatchQueueItemViewModels();
        BatchErrorBanner = string.Empty;
        NotifyAllBatchQueueProperties();
        return true;
    }

    public bool MoveBatchQueueItem(int fromIndex, int toIndex)
    {
        if (!CanModifyBatchQueue) return false;
        if (fromIndex < 0 || fromIndex >= _batchQueueState.Items.Count ||
            toIndex < 0 || toIndex >= _batchQueueState.Items.Count ||
            fromIndex == toIndex)
        {
            return false;
        }

        var sorted = _batchQueueState.Items.OrderBy(i => i.OrderIndex).ToList();
        var moved = sorted[fromIndex];
        sorted.RemoveAt(fromIndex);
        sorted.Insert(toIndex, moved);
        _batchQueueState.Items = sorted;
        ReindexBatchQueueItems();
        SaveBatchQueueIfReady();
        RebuildBatchQueueItemViewModels();
        SelectedBatchQueueItem = BatchQueueItems.FirstOrDefault(i =>
            string.Equals(i.QueueItemId, moved.QueueItemId, StringComparison.Ordinal));
        NotifyAllBatchQueueProperties();
        return true;
    }

    public bool RemoveBatchQueueItem(BatchQueueItemViewModel? itemVm)
    {
        if (!CanModifyBatchQueue || itemVm is null) return false;
        var removed = _batchQueueState.Items.RemoveAll(i =>
            string.Equals(i.QueueItemId, itemVm.QueueItemId, StringComparison.Ordinal));
        if (removed == 0) return false;

        ReindexBatchQueueItems();
        SaveBatchQueueIfReady();
        RebuildBatchQueueItemViewModels();
        NotifyAllBatchQueueProperties();
        StatusMessage = LocalizationService.Instance.Format("Batch.Queue.RemovedStatus", itemVm.NovelTitle);
        return true;
    }

    public void OpenBatchQueueItemInPrepare(BatchQueueItemViewModel? itemVm)
    {
        if (itemVm is null) return;
        var novelVm = Novels.FirstOrDefault(n => string.Equals(n.Id, itemVm.NovelId, StringComparison.Ordinal));
        if (novelVm is not null)
        {
            SelectedNovel = novelVm;
            SyncSelectedTreeNodeFromCurrentSelection();
            EnsureBatchWorkspaceLoaded();
        }
        ActiveBatchSubTab = "Prepare";
    }

    public void ResetBatchQueueItemStatus(BatchQueueItemViewModel? itemVm)
    {
        if (!CanModifyBatchQueue || itemVm is null) return;
        itemVm.Model.Status = BatchQueueItemStatus.Pending;
        itemVm.Model.CompletedEpisodeCount = 0;
        itemVm.Model.WarningCount = 0;
        itemVm.Model.ComfyUiDispatchedCount = 0;
        itemVm.Model.CurrentEpisodeTitle = null;
        itemVm.Model.CurrentStage = BatchStage.None;
        itemVm.Model.ErrorMessage = null;
        itemVm.Model.CompletedAt = null;
        itemVm.NotifyAll();
        SaveBatchQueueIfReady();
        NotifyAllBatchQueueProperties();
    }

    public void ClearCompletedBatchQueueItems()
    {
        if (!CanModifyBatchQueue) return;
        var removed = _batchQueueState.Items.RemoveAll(i =>
            i.Status is BatchQueueItemStatus.Completed or BatchQueueItemStatus.CompletedWithWarnings or BatchQueueItemStatus.Skipped);
        if (removed == 0) return;

        ReindexBatchQueueItems();
        SaveBatchQueueIfReady();
        RebuildBatchQueueItemViewModels();
        NotifyAllBatchQueueProperties();
    }

    public async Task<MultiNovelBatchPreFlightReport?> RunBatchQueuePreFlightAsync()
    {
        EnsureBatchQueueLoaded();
        BatchQueuePreFlightMessages.Clear();
        BatchQueueErrorBanner = string.Empty;

        var runner = new BatchWritingRunner(Paths, Repository, AiService, OllamaClient);
        var orchestrator = new MultiNovelBatchOrchestrator(Paths, Repository, runner, OllamaClient);
        var novelById = Novels.ToDictionary(n => n.Id, n => n.Model, StringComparer.Ordinal);

        var report = await orchestrator.ValidateQueuePreFlightAsync(
            _batchQueueState,
            novelLookup: id => novelById.TryGetValue(id, out var n) ? n : null,
            episodesLookup: n => GetOrLoadCachedEpisodes(n),
            settings: Settings,
            isNovelDetachedInOtherWindow: id =>
                (_windowCoordinator?.IsNovelDetached(id) ?? false) &&
                (!IsDetachedNovelWindow || !string.Equals(DetachedNovelId, id, StringComparison.Ordinal)),
            hasUnsavedBodyInEditor: HasUnsavedNonEmptyEditorBody);

        var loc = LocalizationService.Instance;
        foreach (var err in report.BlockingIssues)
        {
            BatchQueuePreFlightMessages.Add($"[!] {err}");
        }
        foreach (var warn in report.Warnings)
        {
            BatchQueuePreFlightMessages.Add($"[i] {warn}");
        }
        if (report.CanStart)
        {
            BatchQueuePreFlightMessages.Add(loc.Format(
                "Batch.Queue.PreFlight.Ready",
                report.EligibleNovelCount,
                report.TotalEligibleEpisodeCount));
        }
        else if (report.BlockingIssues.Count > 0)
        {
            BatchQueueErrorBanner = report.BlockingIssues[0];
        }

        OnPropertyChanged(nameof(HasBatchQueuePreFlightMessages));
        return report;
    }

    public BatchExecutionEstimate BuildBatchQueueEstimate(bool includeRunning = false)
    {
        if (!_batchQueueLoaded)
        {
            EnsureBatchQueueLoaded();
        }
        var novelById = Novels.ToDictionary(n => n.Id, n => n.Model, StringComparer.Ordinal);
        var history = Repository.LoadBatchTimingHistory();

        var elapsedSec = 0.0;
        if (includeRunning && _isBatchRunningLocally && !string.IsNullOrWhiteSpace(_liveTrackedStageKey))
        {
            elapsedSec = Math.Max(0.0, (DateTimeOffset.Now - _liveTrackedStageStartedAt).TotalSeconds);
        }

        return BatchTimingEstimator.EstimateQueue(
            _batchQueueState,
            novelLookup: id => novelById.TryGetValue(id, out var n) ? n : null,
            episodesLookup: n => GetOrLoadCachedEpisodes(n),
            savedRunStateLookup: n => Repository.LoadBatchRunState(n),
            hasExistingBodyOnDisk: (n, ep) => Repository.HasExistingEpisodeBody(n, ep),
            hasUnsavedBodyInEditor: HasUnsavedNonEmptyEditorBody,
            settings: Settings,
            history: history,
            includeRunningItems: includeRunning,
            liveActiveNovelId: _activeLocalBatchNovelId,
            liveActiveRunState: _activeLiveBatchRunState,
            liveActiveStageElapsedSeconds: elapsedSec);
    }

    public async Task<BatchQueueState?> StartOrResumeBatchQueueWithConfirmAsync(bool isResume)
    {
        EnsureBatchQueueLoaded();
        if (isResume ? !CanResumeBatchQueue : !CanStartBatchQueue)
        {
            return null;
        }

        var loc = LocalizationService.Instance;

        // Flush any dirty edits before pre-flight and confirmation
        SaveCurrentEpisodeIfDirty();
        SaveCurrentNovelIfDirty();

        var report = await RunBatchQueuePreFlightAsync();
        if (report is null || !report.CanStart)
        {
            BatchQueueErrorBanner = report?.BlockingIssues.FirstOrDefault()
                                    ?? loc.Get("Batch.Queue.PreFlight.NoRunnableItems");
            return null;
        }

        var estimate = BuildBatchQueueEstimate(includeRunning: false);
        var app = System.Windows.Application.Current;
        if (app is not null)
        {
            var dlg = new Views.BatchExecutionConfirmWindow(
                estimate,
                report,
                isResume,
                rebuildEstimate: () => BuildBatchQueueEstimate(includeRunning: false),
                clearTimingHistory: modelName =>
                {
                    Repository.ClearBatchTimingHistory(modelName);
                    RefreshBatchQueueEtaText();
                });

            var owner = app.Windows.OfType<System.Windows.Window>().FirstOrDefault(w => w.IsActive)
                        ?? app.MainWindow;
            if (owner is not null && owner != dlg)
            {
                dlg.Owner = owner;
            }

            if (dlg.ShowDialog() != true)
            {
                return null;
            }
        }

        return await StartBatchQueueAsync(preFlightOverride: report);
    }

    public async Task<BatchQueueState?> StartBatchQueueAsync(
        Action<NovelProject, NovelEpisode>? saveEpisodeAction = null,
        Action<NovelProject, BatchRunState>? saveNovelStateAction = null,
        Action<BatchQueueState>? saveQueueAction = null,
        MultiNovelBatchPreFlightReport? preFlightOverride = null)
    {
        EnsureBatchQueueLoaded();
        if (!CanStartBatchQueue) return null;

        var loc = LocalizationService.Instance;

        // Flush any dirty edits before starting unattended queue execution
        SaveCurrentEpisodeIfDirty();
        SaveCurrentNovelIfDirty();

        var report = preFlightOverride ?? await RunBatchQueuePreFlightAsync();
        if (report is null || !report.CanStart)
        {
            BatchQueueErrorBanner = report?.BlockingIssues.FirstOrDefault()
                                    ?? loc.Get("Batch.Queue.PreFlight.NoRunnableItems");
            return null;
        }

        _batchPauseRequested = false;
        _batchRunCts?.Dispose();
        _batchRunCts = new CancellationTokenSource();
        _isBatchRunningLocally = true;
        _activeLiveBatchRunState = null;
        _liveTrackedStageKey = null;
        _liveTrackedStageStartedAt = DateTimeOffset.Now;
        BatchQueueErrorBanner = string.Empty;
        StartBatchEtaTimer();
        RefreshBatchQueueEtaText();
        NotifyAllBatchQueueProperties();
        NotifyBatchLockAndControlStates();

        var runner = new BatchWritingRunner(Paths, Repository, AiService, OllamaClient);
        var orchestrator = new MultiNovelBatchOrchestrator(Paths, Repository, runner, OllamaClient);
        var novelById = Novels.ToDictionary(n => n.Id, n => n.Model, StringComparer.Ordinal);
        string? lockedNovelIdInCoordinator = null;

        try
        {
            var finalQueue = await Task.Run(() => orchestrator.RunQueueAsync(
                _batchQueueState,
                novelLookup: id => novelById.TryGetValue(id, out var n) ? n : null,
                episodesLookup: n => GetOrLoadCachedEpisodes(n),
                settingsSnapshot: Settings,
                isPauseRequested: () => _batchPauseRequested,
                isNovelDetachedInOtherWindow: id =>
                (_windowCoordinator?.IsNovelDetached(id) ?? false) &&
                (!IsDetachedNovelWindow || !string.Equals(DetachedNovelId, id, StringComparison.Ordinal)),
                hasUnsavedBodyInEditor: HasUnsavedNonEmptyEditorBody,
                setActiveBatchNovelId: novelId =>
                {
                    if (!string.IsNullOrWhiteSpace(lockedNovelIdInCoordinator))
                    {
                        _windowCoordinator?.ReleaseBatchLock(lockedNovelIdInCoordinator, WindowId);
                        lockedNovelIdInCoordinator = null;
                    }

                    _activeLocalBatchNovelId = novelId;
                    if (!string.IsNullOrWhiteSpace(novelId) && _windowCoordinator is not null)
                    {
                        _windowCoordinator.TryAcquireBatchLock(novelId, WindowId, out _);
                        lockedNovelIdInCoordinator = novelId;
                    }

                    PostToUiThread(NotifyBatchLockAndControlStates);
                },
                onQueueUpdated: q => PostToUiThread(() => ApplyLiveBatchQueueToUi(q)),
                onNovelRunStateUpdated: (novel, rs) => PostToUiThread(() =>
                {
                    _activeLiveBatchRunState = rs;
                    var stageKey = $"{novel.Id}|{rs.CurrentEpisodeId}|{rs.CurrentStage}";
                    if (!string.Equals(_liveTrackedStageKey, stageKey, StringComparison.Ordinal))
                    {
                        _liveTrackedStageKey = stageKey;
                        _liveTrackedStageStartedAt = DateTimeOffset.Now;
                    }

                    if (SelectedNovel is not null && string.Equals(SelectedNovel.Id, novel.Id, StringComparison.Ordinal))
                    {
                        _currentBatchRunState = rs;
                        ApplyLiveBatchStateToUi(rs);
                    }
                    if (SelectedBatchQueueItem is not null && string.Equals(SelectedBatchQueueItem.NovelId, novel.Id, StringComparison.Ordinal))
                    {
                        RefreshSelectedQueueItemEpisodes(rs);
                    }
                    RefreshBatchQueueEtaText();
                }),
                onEpisodeSaved: (novel, ep) => PostToUiThread(() => SyncBatchSavedEpisodeToUi(novel, ep)),
                saveEpisodeAction: saveEpisodeAction,
                saveNovelStateAction: saveNovelStateAction,
                saveQueueAction: saveQueueAction,
                ct: _batchRunCts.Token));

            _batchQueueState = finalQueue;
            await RunOnUiThreadAsync(() => ApplyLiveBatchQueueToUi(finalQueue));
            return finalQueue;
        }
        finally
        {
            if (!string.IsNullOrWhiteSpace(lockedNovelIdInCoordinator))
            {
                _windowCoordinator?.ReleaseBatchLock(lockedNovelIdInCoordinator, WindowId);
            }

            _isBatchRunningLocally = false;
            _activeLocalBatchNovelId = null;
            _activeLiveBatchRunState = null;
            _liveTrackedStageKey = null;
            _batchPauseRequested = false;
            StopBatchEtaTimer();

            await RunOnUiThreadAsync(() =>
            {
                UpdateBatchQueueHeadlineFromState();
                RefreshBatchQueueEtaText();
                RefreshSelectedQueueItemEpisodes();
                NotifyAllBatchQueueProperties();
                NotifyBatchLockAndControlStates();
                if (SelectedNovel is not null)
                {
                    ReloadCurrentEpisodesListFromCache(SelectedNovel.Model);
                    RebuildExplorerTree();
                    UpdatePendingCandidatesCountFast();
                }
            });
        }
    }

    private void ApplyLiveBatchQueueToUi(BatchQueueState queue)
    {
        foreach (var itemVm in BatchQueueItems)
        {
            itemVm.NotifyAll();
        }
        UpdateBatchQueueHeadlineFromState();
        RefreshBatchQueueEtaText();
        OnPropertyChanged(nameof(BatchQueueProgressPercent));
        OnPropertyChanged(nameof(BatchQueueSummaryLine));
        RelayCommand.RaiseCanExecuteChanged();
    }

    private void UpdateBatchQueueHeadlineFromState()
    {
        var loc = LocalizationService.Instance;
        var totalNovels = _batchQueueState.Items.Count;
        var doneNovels = _batchQueueState.Items.Count(i =>
            i.Status is BatchQueueItemStatus.Completed or BatchQueueItemStatus.CompletedWithWarnings);
        var totalEps = _batchQueueState.Items.Sum(i => i.TotalEpisodeCount > 0 ? i.TotalEpisodeCount : i.EpisodeIds.Count);
        var doneEps = _batchQueueState.Items.Sum(i => i.CompletedEpisodeCount);

        if (_batchQueueState.RunStatus == BatchRunStatus.Running)
        {
            var active = _batchQueueState.Items.FirstOrDefault(i =>
                string.Equals(i.QueueItemId, _batchQueueState.ActiveQueueItemId, StringComparison.Ordinal))
                ?? _batchQueueState.Items.FirstOrDefault(i => i.Status == BatchQueueItemStatus.Running);
            BatchQueueProgressHeadline = loc.Format(
                "Batch.Queue.Status.Running",
                active?.NovelTitleSnapshot ?? "-",
                active?.CurrentEpisodeTitle ?? "-",
                BatchPlanItemViewModel.GetStageDisplayName(active?.CurrentStage ?? BatchStage.None),
                doneNovels,
                totalNovels,
                doneEps,
                totalEps);
        }
        else if (_batchQueueState.RunStatus == BatchRunStatus.Paused)
        {
            BatchQueueProgressHeadline = loc.Format("Batch.Queue.Status.Paused", doneNovels, totalNovels, doneEps, totalEps);
        }
        else if (_batchQueueState.RunStatus == BatchRunStatus.Completed)
        {
            BatchQueueProgressHeadline = loc.Format("Batch.Queue.Status.Completed", doneNovels, totalNovels, doneEps, totalEps);
        }
        else if (_batchQueueState.RunStatus == BatchRunStatus.CompletedWithWarnings)
        {
            BatchQueueProgressHeadline = loc.Format("Batch.Queue.Status.CompletedWithWarnings", doneNovels, totalNovels, doneEps, totalEps);
        }
        else if (_batchQueueState.RunStatus == BatchRunStatus.Failed)
        {
            BatchQueueProgressHeadline = loc.Format("Batch.Queue.Status.Failed", doneNovels, totalNovels, doneEps, totalEps);
            if (!string.IsNullOrWhiteSpace(_batchQueueState.LastGlobalError))
            {
                BatchQueueErrorBanner = _batchQueueState.LastGlobalError;
            }
        }
        else if (_batchQueueState.RunStatus == BatchRunStatus.Canceled)
        {
            BatchQueueProgressHeadline = loc.Format("Batch.Queue.Status.Canceled", doneNovels, totalNovels, doneEps, totalEps);
        }
        else
        {
            BatchQueueProgressHeadline = string.Empty;
        }
    }

    private void RefreshSelectedQueueItemEpisodes(BatchRunState? liveRunState = null)
    {
        SelectedQueueItemEpisodes.Clear();
        if (SelectedBatchQueueItem is null)
        {
            OnPropertyChanged(nameof(HasSelectedQueueItemEpisodes));
            return;
        }

        var novelVm = Novels.FirstOrDefault(n => string.Equals(n.Id, SelectedBatchQueueItem.NovelId, StringComparison.Ordinal));
        if (novelVm is null)
        {
            OnPropertyChanged(nameof(HasSelectedQueueItemEpisodes));
            return;
        }

        var runState = liveRunState ?? Repository.LoadBatchRunState(novelVm.Model);
        if (runState is not null && runState.Episodes.Count > 0)
        {
            foreach (var epProg in runState.Episodes)
            {
                SelectedQueueItemEpisodes.Add(new BatchQueueEpisodeResultViewModel(novelVm.Id, epProg));
            }
        }
        else
        {
            var epById = GetOrLoadCachedEpisodes(novelVm.Model).ToDictionary(e => e.Id, StringComparer.Ordinal);
            var idx = 0;
            foreach (var epId in SelectedBatchQueueItem.Model.EpisodeIds)
            {
                var title = epById.TryGetValue(epId, out var ep)
                    ? $"{ep.EpisodeLabel} {ep.DisplayTitle}"
                    : epId;
                SelectedQueueItemEpisodes.Add(new BatchQueueEpisodeResultViewModel(
                    novelVm.Id,
                    new BatchEpisodeProgress
                    {
                        EpisodeId = epId,
                        OrderIndex = idx++,
                        EpisodeTitleSnapshot = title,
                        Status = BatchEpisodeStatus.Pending
                    }));
            }
        }

        OnPropertyChanged(nameof(HasSelectedQueueItemEpisodes));
    }

    public void OpenBatchQueueEpisodeResult(BatchQueueEpisodeResultViewModel? epVm, string destination)
    {
        if (epVm is null) return;
        var novelVm = Novels.FirstOrDefault(n => string.Equals(n.Id, epVm.NovelId, StringComparison.Ordinal));
        if (novelVm is null) return;

        if (SelectedNovel is null || !string.Equals(SelectedNovel.Id, novelVm.Id, StringComparison.Ordinal))
        {
            SelectedNovel = novelVm;
        }

        var targetEpVm = CurrentEpisodes.FirstOrDefault(e => string.Equals(e.Id, epVm.EpisodeId, StringComparison.Ordinal));
        if (targetEpVm is null)
        {
            ReloadCurrentEpisodesListFromCache(novelVm.Model);
            targetEpVm = CurrentEpisodes.FirstOrDefault(e => string.Equals(e.Id, epVm.EpisodeId, StringComparison.Ordinal));
        }
        if (targetEpVm is null) return;

        SelectedEpisode = targetEpVm;
        SyncSelectedTreeNodeFromCurrentSelection();

        switch (destination)
        {
            case "Redundancy":
                ActiveTab = "Writing";
                ActiveEditorSideTab = "Redundancy";
                break;

            case "Consistency":
                RestorePersistedConsistencyCheckForEpisode(targetEpVm.Model);
                ActiveTab = "Bible";
                ActiveBibleTab = "Consistency";
                break;

            case "Illustrations":
                ActiveTab = "Illustrations";
                break;

            default:
                ActiveTab = "Writing";
                break;
        }
    }

    private void ReindexBatchQueueItems()
    {
        for (var i = 0; i < _batchQueueState.Items.Count; i++)
        {
            _batchQueueState.Items[i].OrderIndex = i;
        }
    }

    private void SaveBatchQueueIfReady()
    {
        if (_suppressBatchQueueSave || _readOnlyProbe) return;
        _batchQueueState.UpdatedAt = DateTimeOffset.Now;
        Repository.SaveBatchQueue(_batchQueueState);
    }

    private void StartBatchEtaTimer()
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null) return;

        void InitTimer()
        {
            _batchEtaRefreshTimer?.Stop();
            _batchEtaRefreshTimer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(5)
            };
            _batchEtaRefreshTimer.Tick += (_, _) =>
            {
                if (_isBatchRunningLocally)
                {
                    RefreshBatchQueueEtaText();
                }
                else
                {
                    _batchEtaRefreshTimer?.Stop();
                }
            };
            _batchEtaRefreshTimer.Start();
        }

        if (dispatcher.CheckAccess()) InitTimer();
        else dispatcher.BeginInvoke(InitTimer);
    }

    private void StopBatchEtaTimer()
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || _batchEtaRefreshTimer is null) return;

        void Stop()
        {
            _batchEtaRefreshTimer?.Stop();
            _batchEtaRefreshTimer = null;
        }

        if (dispatcher.CheckAccess()) Stop();
        else dispatcher.BeginInvoke(Stop);
    }

    internal void RefreshBatchQueueEtaText()
    {
        if (!_batchQueueLoaded)
        {
            BatchQueueEtaText = string.Empty;
            return;
        }

        var loc = LocalizationService.Instance;
        if (_isBatchRunningLocally)
        {
            var est = BuildBatchQueueEstimate(includeRunning: true);
            if (est.Status == BatchEstimateStatus.Ready &&
                est.EstimatedTotalSeconds.HasValue &&
                est.EstimatedCompletionAt.HasValue)
            {
                var dur = BatchTimingEstimator.FormatDurationApprox(est.EstimatedTotalSeconds.Value, loc);
                var clock = BatchTimingEstimator.FormatCompletionClock(est.EstimatedCompletionAt.Value);
                BatchQueueEtaText = loc.Format("Batch.Queue.EtaRunning", dur, clock);
            }
            else if (est.Status == BatchEstimateStatus.Partial &&
                     est.EstimatedTotalSeconds.HasValue &&
                     est.EstimatedCompletionAt.HasValue)
            {
                var dur = BatchTimingEstimator.FormatDurationApprox(est.EstimatedTotalSeconds.Value, loc);
                var clock = BatchTimingEstimator.FormatCompletionClock(est.EstimatedCompletionAt.Value);
                BatchQueueEtaText = loc.Format("Batch.Queue.EtaRunningPartial", dur, clock);
            }
            else
            {
                BatchQueueEtaText = loc.Get("Batch.Queue.EtaMeasuring");
            }
            return;
        }

        var hasRunnable = _batchQueueState.Items.Any(i =>
            i.Status is BatchQueueItemStatus.Pending or BatchQueueItemStatus.Paused);
        if (!hasRunnable)
        {
            BatchQueueEtaText = string.Empty;
            return;
        }

        var preview = BuildBatchQueueEstimate(includeRunning: false);
        if (preview.RemainingEpisodeCount == 0)
        {
            BatchQueueEtaText = string.Empty;
            return;
        }

        if (preview.Status == BatchEstimateStatus.Ready &&
            preview.EstimatedTotalSeconds.HasValue &&
            preview.EstimatedCompletionAt.HasValue)
        {
            var dur = BatchTimingEstimator.FormatDurationApprox(preview.EstimatedTotalSeconds.Value, loc);
            var clock = BatchTimingEstimator.FormatCompletionClock(preview.EstimatedCompletionAt.Value);
            BatchQueueEtaText = loc.Format("Batch.Queue.EtaPreview", dur, clock);
        }
        else if (preview.Status == BatchEstimateStatus.Partial &&
                 preview.EstimatedTotalSeconds.HasValue &&
                 preview.EstimatedCompletionAt.HasValue)
        {
            var dur = BatchTimingEstimator.FormatDurationApprox(preview.EstimatedTotalSeconds.Value, loc);
            var clock = BatchTimingEstimator.FormatCompletionClock(preview.EstimatedCompletionAt.Value);
            BatchQueueEtaText = loc.Format("Batch.Queue.EtaPreviewPartial", dur, clock);
        }
        else
        {
            BatchQueueEtaText = loc.Get("Batch.Queue.EtaPreviewNoData");
        }
    }

    private void NotifyAllBatchQueueProperties()
    {
        RefreshBatchQueueEtaText();
        OnPropertyChanged(nameof(BatchQueueBadgeCount));
        OnPropertyChanged(nameof(BatchExecuteTabLabel));
        OnPropertyChanged(nameof(IsCurrentNovelInBatchQueue));
        OnPropertyChanged(nameof(BatchRegisterButtonLabel));
        OnPropertyChanged(nameof(HasBatchQueueItems));
        OnPropertyChanged(nameof(HasNoBatchQueueItems));
        OnPropertyChanged(nameof(HasBatchQueuePreFlightMessages));
        OnPropertyChanged(nameof(BatchQueueRunRedundancyCheck));
        OnPropertyChanged(nameof(BatchQueueAutoApplyRedundancy));
        OnPropertyChanged(nameof(BatchQueueRunConsistencyCheck));
        OnPropertyChanged(nameof(BatchQueueRunIllustrationProposal));
        OnPropertyChanged(nameof(BatchQueueGenerateComfyUiPrompt));
        OnPropertyChanged(nameof(BatchQueueAutoApproveIllustrations));
        OnPropertyChanged(nameof(BatchQueueDispatchToComfyUi));
        OnPropertyChanged(nameof(BatchQueueComfyUiDispatchCount));
        OnPropertyChanged(nameof(BatchQueueSummaryLine));
        OnPropertyChanged(nameof(BatchQueueProgressPercent));
        OnPropertyChanged(nameof(CanRegisterCurrentNovelToBatchQueue));
        OnPropertyChanged(nameof(CanStartBatchQueue));
        OnPropertyChanged(nameof(CanPauseBatchQueue));
        OnPropertyChanged(nameof(CanResumeBatchQueue));
        OnPropertyChanged(nameof(CanCancelBatchQueue));
        OnPropertyChanged(nameof(CanModifyBatchQueue));
        RelayCommand.RaiseCanExecuteChanged();
    }
}
