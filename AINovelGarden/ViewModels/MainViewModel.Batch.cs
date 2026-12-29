using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using AINovelGarden.Infrastructure;
using AINovelGarden.Models;
using AINovelGarden.Services;

namespace AINovelGarden.ViewModels;

public sealed partial class MainViewModel
{
    private BatchPlanDraft? _currentBatchDraft;
    private BatchRunState? _currentBatchRunState;
    private CancellationTokenSource? _batchRunCts;
    private volatile bool _batchPauseRequested;
    private bool _isBatchRunningLocally;
    private string? _activeLocalBatchNovelId;
    private bool _suppressBatchDraftSave;
    private bool _isUpdatingBatchChapterChoices;
    private string? _batchLoadedNovelId;

    public ObservableCollection<BatchPlanItemViewModel> BatchPlanItems { get; } = [];
    public ObservableCollection<BatchChapterModeOption> BatchChapterModeOptions { get; } = [];
    public ObservableCollection<ScopeOption> BatchTargetChapterOptions { get; } = [];
    public ObservableCollection<string> BatchPreFlightMessages { get; } = [];

    /// <summary>
    /// Optional confirmation hook for resuming a batch when workspace changes were detected
    /// (null-safe for headless tests; defaults to true when not supplied in tests, wired to MessageBox in MainWindow).
    /// </summary>
    public Func<string, string, bool>? ConfirmBatchActionHandler { get; set; }

    public ICommand ProposeBatchOutlineCommand { get; private set; } = null!;
    public ICommand ReproposeBatchItemCommand { get; private set; } = null!;
    public ICommand ImportUnwrittenToBatchCommand { get; private set; } = null!;
    public ICommand AddBatchPlanRowCommand { get; private set; } = null!;
    public ICommand RemoveBatchPlanRowCommand { get; private set; } = null!;
    public ICommand CommitBatchPlanCommand { get; private set; } = null!;
    public ICommand RunBatchPreFlightCommand { get; private set; } = null!;
    public ICommand StartBatchWritingCommand { get; private set; } = null!;
    public ICommand PauseBatchWritingCommand { get; private set; } = null!;
    public ICommand ResumeBatchWritingCommand { get; private set; } = null!;
    public ICommand CancelBatchWritingCommand { get; private set; } = null!;
    public ICommand OpenBatchResultEpisodeCommand { get; private set; } = null!;
    public ICommand OpenBatchResultRedundancyCommand { get; private set; } = null!;
    public ICommand OpenBatchResultConsistencyCommand { get; private set; } = null!;
    public ICommand OpenBatchResultIllustrationsCommand { get; private set; } = null!;

    public bool IsBatchRunning => _isBatchRunningLocally;
    public bool IsAnyBatchRunning => _isBatchRunningLocally || (_windowCoordinator?.IsAnyBatchRunning ?? false);
    public bool IsSelectedNovelLockedByBatch =>
        SelectedNovel is not null && IsNovelLockedByBatch(SelectedNovel.Id);

    public bool IsNovelLockedByBatch(string? novelId)
    {
        if (string.IsNullOrWhiteSpace(novelId)) return false;
        if (_isBatchRunningLocally && string.Equals(_activeLocalBatchNovelId, novelId, StringComparison.Ordinal))
        {
            return true;
        }
        return _windowCoordinator?.IsNovelLockedByBatch(novelId) ?? false;
    }

    public bool HasBatchTargetNovel => SelectedNovel is not null;
    public bool HasNoBatchTargetNovel => SelectedNovel is null;

    public string BatchTargetNovelTitle =>
        SelectedNovel?.DisplayTitle ?? LocalizationService.Instance.Get("Batch.NoNovelSelected");

    public string BatchOutlineEngineSummary
    {
        get
        {
            var loc = LocalizationService.Instance;
            return Settings.TextAiProvider switch
            {
                TextAiProviderKind.Ollama => loc.Format("Batch.Engine.Ollama", string.IsNullOrWhiteSpace(Settings.OllamaModel) ? loc.Get("Common.Unset") : Settings.OllamaModel),
                TextAiProviderKind.GeminiApi => loc.Get("Batch.Engine.GeminiApi"),
                _ => loc.Get("Batch.Engine.Antigravity")
            };
        }
    }

    public string BatchExecutionTargetSummary
    {
        get
        {
            var loc = LocalizationService.Instance;
            var url = string.IsNullOrWhiteSpace(Settings.OllamaBaseUrl) ? AppSettings.DefaultOllamaBaseUrl : Settings.OllamaBaseUrl;
            var model = string.IsNullOrWhiteSpace(Settings.OllamaModel) ? loc.Get("Common.Unset") : Settings.OllamaModel;
            var lang = LocalizationService.Instance.CurrentLanguageCode;
            var count = BatchPlanItems.Count(i => i.IsCommitted && i.IsIncluded);
            return loc.Format("Batch.PreFlight.SummaryLine", BatchTargetNovelTitle, count, url, model, lang);
        }
    }

    public string BatchOverallConcept
    {
        get => _currentBatchDraft?.OverallConceptAndEnding ?? string.Empty;
        set
        {
            if (_currentBatchDraft is null || _currentBatchDraft.OverallConceptAndEnding == value) return;
            _currentBatchDraft.OverallConceptAndEnding = value ?? string.Empty;
            OnPropertyChanged();
            SaveBatchDraftIfReady();
        }
    }

    public BatchTargetChapterMode BatchTargetChapterMode
    {
        get => _currentBatchDraft?.TargetChapterMode ?? BatchTargetChapterMode.ExistingChapter;
        set
        {
            if (_currentBatchDraft is null || _currentBatchDraft.TargetChapterMode == value) return;
            _currentBatchDraft.TargetChapterMode = value;
            if (value == BatchTargetChapterMode.ExistingChapter && SelectedNovel is not null && SelectedNovel.Model.Chapters.Count > 0)
            {
                var orderedChapters = NovelStructureOrder.OrderChapters(SelectedNovel.Model);
                var valid = !string.IsNullOrWhiteSpace(_currentBatchDraft.TargetChapterId) &&
                            orderedChapters.Any(c => string.Equals(c.Id, _currentBatchDraft.TargetChapterId, StringComparison.Ordinal));
                if (!valid)
                {
                    _currentBatchDraft.TargetChapterId = orderedChapters[^1].Id;
                    OnPropertyChanged(nameof(BatchTargetChapterId));
                }
            }
            if (value is BatchTargetChapterMode.ExistingChapter or BatchTargetChapterMode.NewChapter or BatchTargetChapterMode.Uncategorized)
            {
                SyncUncommittedDraftRowsToTargetChapter();
            }
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsBatchExistingChapterMode));
            OnPropertyChanged(nameof(IsBatchNewChapterMode));
            SaveBatchDraftIfReady();
        }
    }

    public bool IsBatchExistingChapterMode => BatchTargetChapterMode == BatchTargetChapterMode.ExistingChapter;
    public bool IsBatchNewChapterMode => BatchTargetChapterMode == BatchTargetChapterMode.NewChapter;

    public string? BatchTargetChapterId
    {
        get => _currentBatchDraft?.TargetChapterId;
        set
        {
            // Ignore null pushed by WPF ComboBox when ItemsSource is temporarily cleared/rebuilt.
            if (_currentBatchDraft is null || _isUpdatingBatchChapterChoices || _suppressBatchDraftSave || string.IsNullOrWhiteSpace(value))
            {
                return;
            }
            if (string.Equals(_currentBatchDraft.TargetChapterId, value, StringComparison.Ordinal)) return;
            _currentBatchDraft.TargetChapterId = value;
            OnPropertyChanged();
            if (_currentBatchDraft.TargetChapterMode == BatchTargetChapterMode.ExistingChapter)
            {
                SyncUncommittedDraftRowsToTargetChapter();
            }
            SaveBatchDraftIfReady();
        }
    }

    public string BatchNewChapterTitle
    {
        get => _currentBatchDraft?.NewChapterTitle ?? string.Empty;
        set
        {
            if (_currentBatchDraft is null || _currentBatchDraft.NewChapterTitle == value) return;
            _currentBatchDraft.NewChapterTitle = value ?? string.Empty;
            OnPropertyChanged();
            if (_currentBatchDraft.TargetChapterMode == BatchTargetChapterMode.NewChapter)
            {
                SyncUncommittedDraftRowsToTargetChapter();
            }
            SaveBatchDraftIfReady();
        }
    }

    public int BatchEpisodeCountToAdd
    {
        get => _currentBatchDraft?.EpisodeCountToAdd ?? 3;
        set
        {
            var clamped = Math.Clamp(value, 1, 20);
            if (_currentBatchDraft is null || _currentBatchDraft.EpisodeCountToAdd == clamped) return;
            _currentBatchDraft.EpisodeCountToAdd = clamped;
            OnPropertyChanged();
            SaveBatchDraftIfReady();
        }
    }

    public int BatchDefaultTargetWordCount
    {
        get => _currentBatchDraft?.DefaultTargetWordCount ?? Settings.DefaultEpisodeWordCount;
        set
        {
            var clamped = Math.Clamp(value, 300, 30000);
            if (_currentBatchDraft is null || _currentBatchDraft.DefaultTargetWordCount == clamped) return;
            _currentBatchDraft.DefaultTargetWordCount = clamped;
            OnPropertyChanged();
            SaveBatchDraftIfReady();
        }
    }

    public bool BatchRunRedundancyCheck
    {
        get => _currentBatchDraft?.Options.RunRedundancyCheck ?? true;
        set
        {
            if (_currentBatchDraft is null || _currentBatchDraft.Options.RunRedundancyCheck == value) return;
            _currentBatchDraft.Options.RunRedundancyCheck = value;
            OnPropertyChanged();
            SaveBatchDraftIfReady();
        }
    }

    public bool BatchRunConsistencyCheck
    {
        get => _currentBatchDraft?.Options.RunConsistencyCheck ?? true;
        set
        {
            if (_currentBatchDraft is null || _currentBatchDraft.Options.RunConsistencyCheck == value) return;
            _currentBatchDraft.Options.RunConsistencyCheck = value;
            OnPropertyChanged();
            SaveBatchDraftIfReady();
        }
    }

    public bool BatchRunIllustrationProposal
    {
        get => _currentBatchDraft?.Options.RunIllustrationProposal ?? true;
        set
        {
            if (_currentBatchDraft is null || _currentBatchDraft.Options.RunIllustrationProposal == value) return;
            _currentBatchDraft.Options.RunIllustrationProposal = value;
            OnPropertyChanged();
            SaveBatchDraftIfReady();
        }
    }

    private string _batchProgressHeadline = string.Empty;
    public string BatchProgressHeadline
    {
        get => _batchProgressHeadline;
        private set => SetProperty(ref _batchProgressHeadline, value);
    }

    private string _batchErrorBanner = string.Empty;
    public string BatchErrorBanner
    {
        get => _batchErrorBanner;
        private set
        {
            if (SetProperty(ref _batchErrorBanner, value))
            {
                OnPropertyChanged(nameof(HasBatchErrorBanner));
            }
        }
    }

    public bool HasBatchErrorBanner => !string.IsNullOrWhiteSpace(BatchErrorBanner);

    private string _batchResumeBanner = string.Empty;
    public string BatchResumeBanner
    {
        get => _batchResumeBanner;
        private set
        {
            if (SetProperty(ref _batchResumeBanner, value))
            {
                OnPropertyChanged(nameof(HasBatchResumeBanner));
            }
        }
    }

    public bool HasBatchResumeBanner => !string.IsNullOrWhiteSpace(BatchResumeBanner);
    public bool HasBatchPreFlightMessages => BatchPreFlightMessages.Count > 0;

    public int BatchCompletedCount =>
        _currentBatchRunState?.Episodes.Count(e => e.Status is BatchEpisodeStatus.Completed or BatchEpisodeStatus.NeedsReview) ?? 0;

    public int BatchTargetTotalCount =>
        _currentBatchRunState?.Episodes.Count(e => e.Status is not BatchEpisodeStatus.SkippedExistingBody and not BatchEpisodeStatus.Excluded) ?? 0;

    public double BatchProgressPercent =>
        BatchTargetTotalCount > 0 ? (BatchCompletedCount * 100.0) / BatchTargetTotalCount : 0.0;

    public bool CanStartBatch =>
        SelectedNovel is not null &&
        !IsAnyBatchRunning &&
        !IsBusy &&
        !IsSendingConsultation &&
        !IsConsultationModeBusy &&
        !IsPlotGrowthBusy &&
        BatchPlanItems.Any(i => i.IsCommitted && i.IsIncluded);

    public bool CanPauseBatch => _isBatchRunningLocally && !_batchPauseRequested;

    public bool CanResumeBatch =>
        SelectedNovel is not null &&
        !IsAnyBatchRunning &&
        !IsBusy &&
        !IsSendingConsultation &&
        !IsConsultationModeBusy &&
        !IsPlotGrowthBusy &&
        _currentBatchRunState is not null &&
        _currentBatchRunState.Status is BatchRunStatus.Paused or BatchRunStatus.Failed or BatchRunStatus.Canceled or BatchRunStatus.Running;

    public bool CanCancelBatch => _isBatchRunningLocally;

    public bool HasUncommittedDraftRows => BatchPlanItems.Any(i => !i.IsCommitted && i.IsIncluded);

    public BatchRunState? CurrentBatchRunState => _currentBatchRunState;
    public BatchPlanDraft? CurrentBatchPlanDraft => _currentBatchDraft;

    private void InitializeBatchCommands()
    {
        RebuildBatchChapterModeOptions();
        InitializeBatchQueueCommands();

        ProposeBatchOutlineCommand = new AsyncRelayCommand(
            ProposeBatchOutlineAsync,
            () => SelectedNovel is not null && !IsBusy && !IsAnyBatchRunning,
            HandleAsyncError);
        ReproposeBatchItemCommand = new AsyncRelayCommand(
            p => ReproposeBatchItemAsync(p as BatchPlanItemViewModel),
            p => SelectedNovel is not null && !IsBusy && !IsAnyBatchRunning && p is BatchPlanItemViewModel,
            HandleAsyncError);
        ImportUnwrittenToBatchCommand = new RelayCommand(
            ImportUnwrittenEpisodesToBatch,
            () => SelectedNovel is not null && !IsSelectedNovelLockedByBatch);
        AddBatchPlanRowCommand = new RelayCommand(
            AddManualBatchPlanRow,
            () => SelectedNovel is not null && !IsSelectedNovelLockedByBatch);
        RemoveBatchPlanRowCommand = new RelayCommand(
            p => RemoveOrExcludeBatchPlanRow(p as BatchPlanItemViewModel),
            p => p is BatchPlanItemViewModel && !IsSelectedNovelLockedByBatch);
        CommitBatchPlanCommand = new RelayCommand(
            () => CommitBatchPlan(),
            () => SelectedNovel is not null && !IsSelectedNovelLockedByBatch && BatchPlanItems.Count > 0);
        RunBatchPreFlightCommand = new AsyncRelayCommand(
            async () => { await RunBatchPreFlightAsync(); },
            () => SelectedNovel is not null && !IsAnyBatchRunning && !IsBusy,
            HandleAsyncError);
        StartBatchWritingCommand = new AsyncRelayCommand(
            async () => { await StartBatchWritingAsync(); },
            () => CanStartBatch,
            HandleAsyncError);
        PauseBatchWritingCommand = new RelayCommand(RequestPauseBatchWriting, () => CanPauseBatch);
        ResumeBatchWritingCommand = new AsyncRelayCommand(
            async () => { await ResumeBatchWritingAsync(); },
            () => CanResumeBatch,
            HandleAsyncError);
        CancelBatchWritingCommand = new RelayCommand(RequestCancelBatchWriting, () => CanCancelBatch);
        OpenBatchResultEpisodeCommand = new RelayCommand(p => OpenBatchResult(p as BatchPlanItemViewModel, "Writing"));
        OpenBatchResultRedundancyCommand = new RelayCommand(p => OpenBatchResult(p as BatchPlanItemViewModel, "Redundancy"));
        OpenBatchResultConsistencyCommand = new RelayCommand(p => OpenBatchResult(p as BatchPlanItemViewModel, "Consistency"));
        OpenBatchResultIllustrationsCommand = new RelayCommand(p => OpenBatchResult(p as BatchPlanItemViewModel, "Illustrations"));

        if (_windowCoordinator is not null)
        {
            _windowCoordinator.BatchLockChanged += OnCoordinatorBatchLockChanged;
        }
    }

    private void OnCoordinatorBatchLockChanged(object? sender, EventArgs e)
    {
        RunOnUiThread(NotifyBatchLockAndControlStates);
    }

    private void RebuildBatchChapterModeOptions()
    {
        var loc = LocalizationService.Instance;
        if (BatchChapterModeOptions.Count == 4)
        {
            // Update labels IN-PLACE so WPF ComboBox SelectedValue never resets to null!
            BatchChapterModeOptions[0].DisplayName = loc.Get("Batch.ChapterMode.Existing");
            BatchChapterModeOptions[1].DisplayName = loc.Get("Batch.ChapterMode.New");
            BatchChapterModeOptions[2].DisplayName = loc.Get("Batch.ChapterMode.AutoMulti");
            BatchChapterModeOptions[3].DisplayName = loc.Get("Batch.ChapterMode.Uncategorized");
            return;
        }

        BatchChapterModeOptions.Clear();
        BatchChapterModeOptions.Add(new BatchChapterModeOption(BatchTargetChapterMode.ExistingChapter, loc.Get("Batch.ChapterMode.Existing")));
        BatchChapterModeOptions.Add(new BatchChapterModeOption(BatchTargetChapterMode.NewChapter, loc.Get("Batch.ChapterMode.New")));
        BatchChapterModeOptions.Add(new BatchChapterModeOption(BatchTargetChapterMode.AutoMultiChapter, loc.Get("Batch.ChapterMode.AutoMulti")));
        BatchChapterModeOptions.Add(new BatchChapterModeOption(BatchTargetChapterMode.Uncategorized, loc.Get("Batch.ChapterMode.Uncategorized")));
    }

    internal void EnsureBatchWorkspaceLoaded(bool forceReload = false)
    {
        EnsureBatchQueueLoaded(forceReload);
        if (SelectedNovel is null)
        {
            _batchLoadedNovelId = null;
            _currentBatchDraft = null;
            _currentBatchRunState = null;
            BatchPlanItems.Clear();
            _isUpdatingBatchChapterChoices = true;
            try { BatchTargetChapterOptions.Clear(); }
            finally { _isUpdatingBatchChapterChoices = false; }
            BatchPreFlightMessages.Clear();
            BatchProgressHeadline = string.Empty;
            BatchErrorBanner = string.Empty;
            BatchResumeBanner = string.Empty;
            NotifyAllBatchProperties();
            return;
        }

        if (!forceReload && string.Equals(_batchLoadedNovelId, SelectedNovel.Id, StringComparison.Ordinal))
        {
            RefreshBatchTargetChapterOptions();
            NotifyBatchSummaryOnly();
            return;
        }

        _batchLoadedNovelId = SelectedNovel.Id;
        _suppressBatchDraftSave = true;
        try
        {
            var novel = SelectedNovel.Model;
            var orderedChapters = NovelStructureOrder.OrderChapters(novel);

            // Load draft FIRST so RefreshBatchTargetChapterOptions validates against the real draft!
            _currentBatchDraft = Repository.LoadBatchPlanDraft(novel) ?? new BatchPlanDraft
            {
                NovelId = novel.Id,
                TargetChapterMode = orderedChapters.Count > 0 ? BatchTargetChapterMode.ExistingChapter : BatchTargetChapterMode.NewChapter,
                TargetChapterId = orderedChapters.LastOrDefault()?.Id,
                EpisodeCountToAdd = 3,
                DefaultTargetWordCount = Settings.DefaultEpisodeWordCount
            };

            if (orderedChapters.Count > 0)
            {
                var hasValidTarget = !string.IsNullOrWhiteSpace(_currentBatchDraft.TargetChapterId) &&
                                     orderedChapters.Any(c => string.Equals(c.Id, _currentBatchDraft.TargetChapterId, StringComparison.Ordinal));
                if (!hasValidTarget)
                {
                    _currentBatchDraft.TargetChapterId = orderedChapters[^1].Id;
                }
            }

            // Load persisted run state (crash recovery: NEVER auto-runs AI on startup!)
            _currentBatchRunState = Repository.LoadBatchRunState(novel);
            if (_currentBatchRunState is not null &&
                _currentBatchRunState.Status == BatchRunStatus.Running &&
                !IsNovelLockedByBatch(novel.Id))
            {
                // App terminated abnormally mid-run -> surface as paused/recoverable awaiting human Resume
                _currentBatchRunState.Status = BatchRunStatus.Paused;
                _currentBatchRunState.CurrentStage = BatchStage.None;
                if (!_readOnlyProbe)
                {
                    Repository.SaveBatchRunState(novel, _currentBatchRunState);
                }
            }

            RefreshBatchTargetChapterOptions();
            RebuildBatchPlanItemViewModels();
            UpdateBatchBannersFromState();
            NotifyAllBatchProperties();
        }
        finally
        {
            _suppressBatchDraftSave = false;
        }
    }

    internal void RefreshBatchTargetChapterOptions()
    {
        if (SelectedNovel is null)
        {
            if (BatchTargetChapterOptions.Count > 0)
            {
                _isUpdatingBatchChapterChoices = true;
                try { BatchTargetChapterOptions.Clear(); }
                finally { _isUpdatingBatchChapterChoices = false; }
            }
            return;
        }

        var orderedChapters = NovelStructureOrder.OrderChapters(SelectedNovel.Model);

        // Validate _currentBatchDraft.TargetChapterId against live ordered chapters FIRST
        if (_currentBatchDraft is not null && orderedChapters.Count > 0)
        {
            var hasValid = !string.IsNullOrWhiteSpace(_currentBatchDraft.TargetChapterId) &&
                           orderedChapters.Any(c => string.Equals(c.Id, _currentBatchDraft.TargetChapterId, StringComparison.Ordinal));
            if (!hasValid)
            {
                _currentBatchDraft.TargetChapterId = orderedChapters[^1].Id;
            }
        }

        // Fast path: if chapter ID sequence is unchanged, update DisplayName IN-PLACE!
        // Never calls Clear(), so WPF ComboBox NEVER loses its visual selection!
        var sameSequence = BatchTargetChapterOptions.Count == orderedChapters.Count;
        if (sameSequence)
        {
            for (var i = 0; i < orderedChapters.Count; i++)
            {
                if (!string.Equals(BatchTargetChapterOptions[i].Id, orderedChapters[i].Id, StringComparison.Ordinal))
                {
                    sameSequence = false;
                    break;
                }
            }
        }

        if (sameSequence)
        {
            for (var i = 0; i < orderedChapters.Count; i++)
            {
                if (BatchTargetChapterOptions[i].DisplayName != orderedChapters[i].DisplayTitle)
                {
                    BatchTargetChapterOptions[i].DisplayName = orderedChapters[i].DisplayTitle;
                }
            }
            OnPropertyChanged(nameof(BatchTargetChapterId));
            return;
        }

        // Chapters actually changed (added/removed/reordered/switched novel): rebuild safely
        _isUpdatingBatchChapterChoices = true;
        try
        {
            BatchTargetChapterOptions.Clear();
            foreach (var ch in orderedChapters)
            {
                BatchTargetChapterOptions.Add(new ScopeOption { Id = ch.Id, DisplayName = ch.DisplayTitle });
            }
        }
        finally
        {
            _isUpdatingBatchChapterChoices = false;
        }

        OnPropertyChanged(nameof(BatchTargetChapterId));
    }

    private void SyncUncommittedDraftRowsToTargetChapter()
    {
        if (SelectedNovel is null || _currentBatchDraft is null) return;

        var mode = _currentBatchDraft.TargetChapterMode;
        if (mode == BatchTargetChapterMode.ExistingChapter)
        {
            var orderedChapters = NovelStructureOrder.OrderChapters(SelectedNovel.Model);
            var targetCh = !string.IsNullOrWhiteSpace(_currentBatchDraft.TargetChapterId)
                ? orderedChapters.FirstOrDefault(c => string.Equals(c.Id, _currentBatchDraft.TargetChapterId, StringComparison.Ordinal))
                : orderedChapters.LastOrDefault();
            if (targetCh is null) return;

            foreach (var itemVm in BatchPlanItems)
            {
                if (itemVm.IsCommitted) continue;
                itemVm.Model.ExistingChapterId = targetCh.Id;
                itemVm.Model.ProposedChapterKey = string.Empty;
                itemVm.Model.ProposedChapterTitle = targetCh.DisplayTitle;
                itemVm.NotifyAllDisplayProperties();
            }
        }
        else if (mode == BatchTargetChapterMode.NewChapter)
        {
            var sharedKey = BatchPlanItems.FirstOrDefault(i => !i.IsCommitted && !string.IsNullOrWhiteSpace(i.Model.ProposedChapterKey))?.Model.ProposedChapterKey
                ?? $"newch-{Guid.NewGuid().ToString("N")[..6]}";
            var title = !string.IsNullOrWhiteSpace(_currentBatchDraft.NewChapterTitle)
                ? _currentBatchDraft.NewChapterTitle.Trim()
                : LocalizationService.Instance.Format("Common.ChapterNumberLabel", SelectedNovel.Model.Chapters.Count + 1);

            foreach (var itemVm in BatchPlanItems)
            {
                if (itemVm.IsCommitted) continue;
                itemVm.Model.ExistingChapterId = null;
                itemVm.Model.ProposedChapterKey = sharedKey;
                itemVm.Model.ProposedChapterTitle = title;
                itemVm.NotifyAllDisplayProperties();
            }
        }
        else if (mode == BatchTargetChapterMode.Uncategorized)
        {
            var uncat = LocalizationService.Instance.Get("Common.Uncategorized");
            foreach (var itemVm in BatchPlanItems)
            {
                if (itemVm.IsCommitted) continue;
                itemVm.Model.ExistingChapterId = string.Empty;
                itemVm.Model.ProposedChapterKey = string.Empty;
                itemVm.Model.ProposedChapterTitle = uncat;
                itemVm.NotifyAllDisplayProperties();
            }
        }
    }

    private void RebuildBatchPlanItemViewModels()
    {
        BatchPlanItems.Clear();
        if (_currentBatchDraft is null) return;

        var progressByEpisodeId = _currentBatchRunState?.Episodes
            .ToDictionary(e => e.EpisodeId, StringComparer.Ordinal)
            ?? new Dictionary<string, BatchEpisodeProgress>(StringComparer.Ordinal);

        // Refresh metadata for committed items from live novel episodes
        var liveEpisodesById = SelectedNovel is not null
            ? GetOrLoadCachedEpisodes(SelectedNovel.Model).ToDictionary(e => e.Id, StringComparer.Ordinal)
            : new Dictionary<string, NovelEpisode>(StringComparer.Ordinal);
        var chapterById = SelectedNovel is not null
            ? SelectedNovel.Model.Chapters.ToDictionary(c => c.Id, StringComparer.Ordinal)
            : new Dictionary<string, NovelChapter>(StringComparer.Ordinal);

        // Prune orphaned committed rows (deleted in Explorer tree) when no resumable run state references them
        var hasResumableRun = _currentBatchRunState is not null &&
                              _currentBatchRunState.Status is BatchRunStatus.Paused or BatchRunStatus.Failed or BatchRunStatus.Canceled or BatchRunStatus.Running;
        if (!hasResumableRun && SelectedNovel is not null)
        {
            var removed = _currentBatchDraft.Items.RemoveAll(i =>
                i.IsCommitted &&
                !string.IsNullOrWhiteSpace(i.ExistingEpisodeId) &&
                !liveEpisodesById.ContainsKey(i.ExistingEpisodeId));
            if (removed > 0)
            {
                BatchPlanService.ReindexDraftItems(_currentBatchDraft);
                if (!_readOnlyProbe)
                {
                    Repository.SaveBatchPlanDraft(SelectedNovel.Model, _currentBatchDraft);
                }
            }
        }

        BatchPlanService.ReindexDraftItems(_currentBatchDraft);
        foreach (var item in _currentBatchDraft.Items)
        {
            if (item.IsCommitted && !string.IsNullOrWhiteSpace(item.ExistingEpisodeId) &&
                liveEpisodesById.TryGetValue(item.ExistingEpisodeId, out var liveEp))
            {
                item.DisplayEpisodeNumber = liveEp.EpisodeNumber;
                if (!string.IsNullOrWhiteSpace(liveEp.ChapterId) && chapterById.TryGetValue(liveEp.ChapterId, out var ch))
                {
                    item.ExistingChapterId = ch.Id;
                    item.ProposedChapterTitle = ch.DisplayTitle;
                }
                else
                {
                    item.ExistingChapterId = string.Empty;
                    item.ProposedChapterTitle = LocalizationService.Instance.Get("Common.Uncategorized");
                }
            }

            var vm = new BatchPlanItemViewModel(item, OnBatchPlanItemEdited);
            if (!string.IsNullOrWhiteSpace(item.ExistingEpisodeId) &&
                progressByEpisodeId.TryGetValue(item.ExistingEpisodeId, out var prog))
            {
                vm.UpdateProgress(prog);
            }
            BatchPlanItems.Add(vm);
        }
    }

    private void OnBatchPlanItemEdited()
    {
        SaveBatchDraftIfReady();
        NotifyBatchSummaryOnly();
    }

    private void SaveBatchDraftIfReady()
    {
        if (_suppressBatchDraftSave || _readOnlyProbe || SelectedNovel is null || _currentBatchDraft is null)
        {
            return;
        }
        if (IsNovelLockedByBatch(SelectedNovel.Id))
        {
            return;
        }

        try
        {
            BatchPlanService.ReindexDraftItems(_currentBatchDraft);
            Repository.SaveBatchPlanDraft(SelectedNovel.Model, _currentBatchDraft);
        }
        catch
        {
            // Ignore background draft autosave failures; surfaced explicitly on Commit/Start
        }
    }

    public async Task<bool> ProposeBatchOutlineAsync()
    {
        if (SelectedNovel is null || IsAnyBatchRunning || IsBusy) return false;
        EnsureBatchWorkspaceLoaded();
        if (_currentBatchDraft is null) return false;

        var loc = LocalizationService.Instance;
        if (string.IsNullOrWhiteSpace(_currentBatchDraft.OverallConceptAndEnding))
        {
            BatchErrorBanner = loc.Get("Batch.Error.NeedConceptForProposal");
            return false;
        }

        BatchErrorBanner = string.Empty;
        var novel = SelectedNovel.Model;
        var cachedEpisodes = GetOrLoadCachedEpisodes(novel);
        foreach (var ep in cachedEpisodes)
        {
            if (string.IsNullOrWhiteSpace(ep.Summary) && Repository.HasExistingEpisodeBody(novel, ep))
            {
                Repository.EnsureEpisodeBodyLoaded(novel, ep);
            }
        }

        var targetChapter = _currentBatchDraft.TargetChapterMode == BatchTargetChapterMode.ExistingChapter
            ? (!string.IsNullOrWhiteSpace(_currentBatchDraft.TargetChapterId)
                ? novel.Chapters.FirstOrDefault(c => string.Equals(c.Id, _currentBatchDraft.TargetChapterId, StringComparison.Ordinal))
                : null)
              ?? NovelStructureOrder.OrderChapters(novel).LastOrDefault()
            : null;
        if (targetChapter is not null && !string.Equals(_currentBatchDraft.TargetChapterId, targetChapter.Id, StringComparison.Ordinal))
        {
            _currentBatchDraft.TargetChapterId = targetChapter.Id;
        }

        var req = new BatchOutlineProposalRequest
        {
            Novel = novel,
            ExistingEpisodes = cachedEpisodes.ToList(),
            OverallConceptAndEnding = _currentBatchDraft.OverallConceptAndEnding,
            TargetChapterMode = _currentBatchDraft.TargetChapterMode,
            TargetChapter = targetChapter,
            NewChapterTitleHint = _currentBatchDraft.NewChapterTitle,
            EpisodeCountToAdd = _currentBatchDraft.EpisodeCountToAdd,
            DefaultTargetWordCount = _currentBatchDraft.DefaultTargetWordCount
        };

        var succeeded = false;
        await RunBusyAsync(loc.Format("Batch.Status.ProposingOutline", req.EpisodeCountToAdd), async ct =>
        {
            try
            {
                var proposal = await AiService.ProposeBatchOutlineAsync(req, Settings, ct);
                BatchPlanService.ApplyOutlineProposalToDraft(novel, cachedEpisodes, _currentBatchDraft, proposal, Repository);
                Repository.SaveBatchPlanDraft(novel, _currentBatchDraft);
                RebuildBatchPlanItemViewModels();
                NotifyAllBatchProperties();
                StatusMessage = AppendAiGenerationWarning(loc.Format("Batch.Status.OutlineProposed", proposal.Episodes.Count));
                succeeded = true;
            }
            catch (OperationCanceledException)
            {
                StatusMessage = loc.Get("Main.Status.Canceled");
            }
            catch (Exception ex)
            {
                BatchErrorBanner = ex.Message;
                StatusMessage = loc.Format("Main.Status.ErrorPrefix", ex.Message);
            }
        });

        return succeeded;
    }

    public async Task<bool> ReproposeBatchItemAsync(BatchPlanItemViewModel? itemVm)
    {
        if (SelectedNovel is null || _currentBatchDraft is null || itemVm is null || IsAnyBatchRunning || IsBusy)
        {
            return false;
        }

        var novel = SelectedNovel.Model;
        var cachedEpisodes = GetOrLoadCachedEpisodes(novel);

        // Protect already-written episodes from being re-proposed!
        if (!string.IsNullOrWhiteSpace(itemVm.ExistingEpisodeId))
        {
            var existingEp = cachedEpisodes.FirstOrDefault(e => string.Equals(e.Id, itemVm.ExistingEpisodeId, StringComparison.Ordinal));
            if (existingEp is not null && Repository.HasExistingEpisodeBody(novel, existingEp))
            {
                BatchErrorBanner = LocalizationService.Instance.Format("Batch.PreFlight.ExistingBodyWillSkip", existingEp.EpisodeLabel, existingEp.DisplayTitle);
                return false;
            }
        }

        BatchPlanService.ReindexDraftItems(_currentBatchDraft);
        var idx = _currentBatchDraft.Items.IndexOf(itemVm.Model);
        if (idx < 0) return false;

        var loc = LocalizationService.Instance;
        BatchErrorBanner = string.Empty;
        var written = NovelStructureOrder.OrderEpisodes(novel, cachedEpisodes)
            .Where(e => !string.IsNullOrWhiteSpace(e.Summary) || Repository.HasExistingEpisodeBody(novel, e))
            .ToList();

        var req = new BatchSingleEpisodeReproposalRequest
        {
            Novel = novel,
            ExistingWrittenEpisodes = written,
            OverallConceptAndEnding = _currentBatchDraft.OverallConceptAndEnding,
            AllPlanItems = _currentBatchDraft.Items.ToList(),
            TargetItemIndex = idx
        };

        var succeeded = false;
        await RunBusyAsync(loc.Format("Batch.Status.ReproposingEpisode", itemVm.EpisodeNumberLabel), async ct =>
        {
            try
            {
                var res = await AiService.ReproposeBatchEpisodeAsync(req, Settings, ct);
                BatchPlanService.ApplySingleReproposalToDraft(_currentBatchDraft, idx, res);
                // If this row is already committed (unwritten), immediately sync changes to the live NovelEpisode too!
                if (itemVm.IsCommitted)
                {
                    BatchPlanService.SyncCommittedUnwrittenEditsToEpisodes(Repository, novel, cachedEpisodes, _currentBatchDraft);
                    ReloadCurrentEpisodesListFromCache(novel);
                    RebuildExplorerTree();
                }
                Repository.SaveBatchPlanDraft(novel, _currentBatchDraft);
                itemVm.NotifyAllDisplayProperties();
                StatusMessage = AppendAiGenerationWarning(loc.Format("Batch.Status.ReproposedEpisode", itemVm.Title));
                succeeded = true;
            }
            catch (OperationCanceledException)
            {
                StatusMessage = loc.Get("Main.Status.Canceled");
            }
            catch (Exception ex)
            {
                BatchErrorBanner = ex.Message;
                StatusMessage = loc.Format("Main.Status.ErrorPrefix", ex.Message);
            }
        });

        return succeeded;
    }

    public void ImportUnwrittenEpisodesToBatch()
    {
        if (SelectedNovel is null || IsSelectedNovelLockedByBatch) return;
        EnsureBatchWorkspaceLoaded();
        if (_currentBatchDraft is null) return;

        var cached = GetOrLoadCachedEpisodes(SelectedNovel.Model);
        var added = BatchPlanService.ImportUnwrittenEpisodesIntoDraft(Repository, SelectedNovel.Model, cached, _currentBatchDraft);
        Repository.SaveBatchPlanDraft(SelectedNovel.Model, _currentBatchDraft);
        RebuildBatchPlanItemViewModels();
        NotifyAllBatchProperties();
        StatusMessage = LocalizationService.Instance.Format("Batch.Status.ImportedUnwritten", added);
    }

    public void AddManualBatchPlanRow()
    {
        if (SelectedNovel is null || IsSelectedNovelLockedByBatch) return;
        EnsureBatchWorkspaceLoaded();
        if (_currentBatchDraft is null) return;

        var cached = GetOrLoadCachedEpisodes(SelectedNovel.Model);
        BatchPlanService.AddManualDraftItem(SelectedNovel.Model, cached, _currentBatchDraft);
        Repository.SaveBatchPlanDraft(SelectedNovel.Model, _currentBatchDraft);
        RebuildBatchPlanItemViewModels();
        NotifyAllBatchProperties();
    }

    public void RemoveOrExcludeBatchPlanRow(BatchPlanItemViewModel? itemVm)
    {
        if (SelectedNovel is null || _currentBatchDraft is null || itemVm is null || IsSelectedNovelLockedByBatch) return;

        if (itemVm.IsCommitted)
        {
            // Committed episodes are NEVER deleted from the novel; only excluded from the batch!
            itemVm.IsIncluded = false;
            SaveBatchDraftIfReady();
            NotifyBatchSummaryOnly();
            return;
        }

        _currentBatchDraft.Items.Remove(itemVm.Model);
        BatchPlanService.ReindexDraftItems(_currentBatchDraft);
        Repository.SaveBatchPlanDraft(SelectedNovel.Model, _currentBatchDraft);
        RebuildBatchPlanItemViewModels();
        NotifyAllBatchProperties();
    }

    public bool ReorderBatchPlanItem(BatchPlanItemViewModel source, BatchPlanItemViewModel target, bool insertAfter)
    {
        if (SelectedNovel is null || _currentBatchDraft is null || IsSelectedNovelLockedByBatch) return false;
        if (ReferenceEquals(source, target) || !source.CanDragReorder || !target.CanDragReorder) return false;

        var oldIndex = BatchPlanItems.IndexOf(source);
        var targetIndex = BatchPlanItems.IndexOf(target);
        if (oldIndex < 0 || targetIndex < 0) return false;

        var newIndex = insertAfter ? targetIndex + 1 : targetIndex;
        if (oldIndex < newIndex) newIndex--;
        newIndex = Math.Clamp(newIndex, 0, BatchPlanItems.Count - 1);
        if (oldIndex == newIndex) return false;

        BatchPlanItems.Move(oldIndex, newIndex);
        _currentBatchDraft.Items.Clear();
        for (var i = 0; i < BatchPlanItems.Count; i++)
        {
            BatchPlanItems[i].OrderIndex = i;
            _currentBatchDraft.Items.Add(BatchPlanItems[i].Model);
        }

        Repository.SaveBatchPlanDraft(SelectedNovel.Model, _currentBatchDraft);
        return true;
    }

    public BatchPlanCommitResult? CommitBatchPlan()
    {
        if (SelectedNovel is null || IsSelectedNovelLockedByBatch) return null;
        EnsureBatchWorkspaceLoaded();
        if (_currentBatchDraft is null) return null;

        SaveCurrentEpisodeIfDirty();
        SaveCurrentNovelIfDirty();

        var novel = SelectedNovel.Model;
        var cached = GetOrLoadCachedEpisodes(novel);
        var commitResult = BatchPlanService.CommitPlan(Repository, novel, cached, _currentBatchDraft);

        // Sync live episode/chapter collections and Explorer tree immediately
        BatchErrorBanner = string.Empty;
        SyncChaptersFromSelectedNovel();
        ReloadCurrentEpisodesListFromCache(novel);
        RefreshBatchTargetChapterOptions();
        RebuildBatchPlanItemViewModels();
        RebuildExplorerTree();
        NotifyAllBatchProperties();

        StatusMessage = LocalizationService.Instance.Format(
            "Batch.Status.PlanCommitted",
            commitResult.CreatedChapters.Count,
            commitResult.CreatedEpisodes.Count,
            commitResult.UpdatedEpisodes.Count);
        return commitResult;
    }

    public async Task<BatchPreFlightReport?> RunBatchPreFlightAsync(CancellationToken ct = default)
    {
        if (SelectedNovel is null) return null;
        EnsureBatchWorkspaceLoaded();
        if (_currentBatchDraft is null) return null;

        BatchErrorBanner = string.Empty;
        var novel = SelectedNovel.Model;
        var cached = GetOrLoadCachedEpisodes(novel);

        // Sync any edits made directly to committed unwritten rows in the Batch screen before checking!
        if (!IsNovelLockedByBatch(novel.Id))
        {
            var synced = BatchPlanService.SyncCommittedUnwrittenEditsToEpisodes(Repository, novel, cached, _currentBatchDraft);
            if (synced > 0)
            {
                ReloadCurrentEpisodesListFromCache(novel);
                RebuildExplorerTree();
            }
        }

        var runner = new BatchWritingRunner(Paths, Repository, AiService, OllamaClient);
        var selectedIds = _currentBatchDraft.Items
            .Where(i => i.IsCommitted && i.IsIncluded && !string.IsNullOrWhiteSpace(i.ExistingEpisodeId))
            .Select(i => i.ExistingEpisodeId!)
            .ToList();

        var report = await runner.ValidatePreFlightAsync(
            novel,
            cached,
            selectedIds,
            Settings,
            hasUnsavedBodyInEditor: HasUnsavedNonEmptyEditorBody,
            ct: ct);

        BatchPreFlightMessages.Clear();
        foreach (var issue in report.Issues)
        {
            var prefix = issue.IsBlocking ? "⛔ " : "⚠ ";
            BatchPreFlightMessages.Add(prefix + issue.Message);
        }

        var loc = LocalizationService.Instance;
        if (report.CanStart)
        {
            var okMsg = loc.Format("Batch.PreFlight.OkSummary", report.EligibleEpisodeIds.Count);
            BatchPreFlightMessages.Insert(0, "✅ " + okMsg);
            StatusMessage = okMsg;
        }

        OnPropertyChanged(nameof(HasBatchPreFlightMessages));
        NotifyBatchSummaryOnly();
        return report;
    }

    public async Task<BatchRunState?> StartBatchWritingAsync(
        Action<NovelProject, NovelEpisode>? saveEpisodeAction = null,
        Action<NovelProject, BatchRunState>? saveStateAction = null)
    {
        if (SelectedNovel is null || IsBusy || IsSendingConsultation) return null;
        EnsureBatchWorkspaceLoaded();
        if (_currentBatchDraft is null) return null;

        BatchErrorBanner = string.Empty;
        var loc = LocalizationService.Instance;
        var novel = SelectedNovel.Model;

        // Flush any dirty edits for this novel BEFORE locking & pre-flight checking
        if (SelectedEpisode is not null &&
            !SelectedEpisode.Model.IsStandalone &&
            string.Equals(SelectedEpisode.Model.NovelId, novel.Id, StringComparison.Ordinal))
        {
            SaveCurrentEpisodeIfDirty();
        }
        SaveCurrentNovelIfDirty();

        // Sync edits made directly to committed unwritten rows in the Batch screen to live NovelEpisodes
        var cachedBeforeLock = GetOrLoadCachedEpisodes(novel);
        BatchPlanService.SyncCommittedUnwrittenEditsToEpisodes(Repository, novel, cachedBeforeLock, _currentBatchDraft);

        // Acquire app-wide single-batch lock
        if (_windowCoordinator is not null &&
            !_windowCoordinator.TryAcquireBatchLock(novel.Id, WindowId, out var lockConflict))
        {
            BatchErrorBanner = lockConflict ?? loc.Get("Batch.Error.AnotherBatchRunning");
            return null;
        }
        if (_windowCoordinator is null && _isBatchRunningLocally)
        {
            BatchErrorBanner = loc.Get("Batch.Error.AnotherBatchRunning");
            return null;
        }

        try
        {
            var report = await RunBatchPreFlightAsync();
            if (report is null || !report.CanStart)
            {
                BatchErrorBanner = report?.Issues.FirstOrDefault(i => i.IsBlocking)?.Message
                                   ?? loc.Get("Batch.PreFlight.NoUnwrittenTargets");
                return null;
            }

            var cached = GetOrLoadCachedEpisodes(novel);
            var runner = new BatchWritingRunner(Paths, Repository, AiService, OllamaClient);
            var state = runner.CreateInitialRunState(novel, cached, report, _currentBatchDraft.Options);
            _currentBatchRunState = state;
            return await ExecuteBatchRunCoreAsync(novel, cached, state, saveEpisodeAction, saveStateAction);
        }
        finally
        {
            _windowCoordinator?.ReleaseBatchLock(novel.Id, WindowId);
        }
    }

    public async Task<BatchRunState?> ResumeBatchWritingAsync(
        Action<NovelProject, NovelEpisode>? saveEpisodeAction = null,
        Action<NovelProject, BatchRunState>? saveStateAction = null)
    {
        if (SelectedNovel is null || _currentBatchRunState is null || IsBusy || IsSendingConsultation) return null;

        var loc = LocalizationService.Instance;
        var novel = SelectedNovel.Model;
        var cached = GetOrLoadCachedEpisodes(novel);
        var runner = new BatchWritingRunner(Paths, Repository, AiService, OllamaClient);

        // Inspect workspace changes before resuming
        var inspection = runner.InspectResumeState(novel, cached, _currentBatchRunState);
        if (!inspection.CanResume)
        {
            BatchErrorBanner = string.Join("\n", inspection.BlockingReasons);
            return null;
        }

        if (inspection.RequiresUserConfirmation && ConfirmBatchActionHandler is not null)
        {
            var body = loc.Format(
                "Batch.Resume.ConfirmChangesBody",
                string.Join("\n• ", inspection.Warnings),
                inspection.NextEpisodeLabel ?? "-",
                BatchPlanItemViewModel.GetStageDisplayName(inspection.NextStage));
            if (!ConfirmBatchActionHandler(loc.Get("Batch.Resume.ConfirmChangesTitle"), body))
            {
                return null;
            }
        }

        // Verify Ollama connection before resuming
        var lockedCheck = BatchWritingRunner.CreateLockedOllamaSettings(Settings);
        var conn = await OllamaClient.TestConnectionAsync(lockedCheck);
        if (!conn.Success)
        {
            BatchErrorBanner = loc.Format("Batch.PreFlight.OllamaConnectionFailed", conn.Message);
            return null;
        }

        if (_windowCoordinator is not null &&
            !_windowCoordinator.TryAcquireBatchLock(novel.Id, WindowId, out var lockConflict))
        {
            BatchErrorBanner = lockConflict ?? loc.Get("Batch.Error.AnotherBatchRunning");
            return null;
        }
        if (_windowCoordinator is null && _isBatchRunningLocally)
        {
            BatchErrorBanner = loc.Get("Batch.Error.AnotherBatchRunning");
            return null;
        }

        try
        {
            // Refresh fingerprints after user confirmed changes
            _currentBatchRunState.StoryBibleFingerprint = BatchContextBuilder.ComputeStoryBibleFingerprint(novel);
            return await ExecuteBatchRunCoreAsync(novel, cached, _currentBatchRunState, saveEpisodeAction, saveStateAction);
        }
        finally
        {
            _windowCoordinator?.ReleaseBatchLock(novel.Id, WindowId);
        }
    }

    private async Task<BatchRunState> ExecuteBatchRunCoreAsync(
        NovelProject novel,
        List<NovelEpisode> cachedEpisodes,
        BatchRunState state,
        Action<NovelProject, NovelEpisode>? saveEpisodeAction,
        Action<NovelProject, BatchRunState>? saveStateAction)
    {
        _batchPauseRequested = false;
        _batchRunCts?.Dispose();
        _batchRunCts = new CancellationTokenSource();
        _isBatchRunningLocally = true;
        _activeLocalBatchNovelId = novel.Id;
        BatchErrorBanner = string.Empty;
        NotifyBatchLockAndControlStates();

        var runner = new BatchWritingRunner(Paths, Repository, AiService, OllamaClient);
        try
        {
            var finalState = await Task.Run(() => runner.RunAsync(
                novel,
                cachedEpisodes,
                state,
                Settings,
                isPauseRequested: () => _batchPauseRequested,
                onStateUpdated: updated => PostToUiThread(() => ApplyLiveBatchStateToUi(updated)),
                onEpisodeSaved: savedEp => PostToUiThread(() => SyncBatchSavedEpisodeToUi(novel, savedEp)),
                hasUnsavedBodyInEditor: HasUnsavedNonEmptyEditorBody,
                saveEpisodeAction: saveEpisodeAction,
                saveStateAction: saveStateAction,
                ct: _batchRunCts.Token));

            _currentBatchRunState = finalState;
            await RunOnUiThreadAsync(() => ApplyLiveBatchStateToUi(finalState));
            return finalState;
        }
        finally
        {
            _isBatchRunningLocally = false;
            _activeLocalBatchNovelId = null;
            _batchPauseRequested = false;
            await RunOnUiThreadAsync(() =>
            {
                UpdateBatchBannersFromState();
                NotifyBatchLockAndControlStates();
                if (SelectedNovel is not null && string.Equals(SelectedNovel.Id, novel.Id, StringComparison.Ordinal))
                {
                    ReloadCurrentEpisodesListFromCache(novel);
                    RebuildExplorerTree();
                    UpdatePendingCandidatesCountFast();
                    if (IsBibleActive) RefreshPendingCandidates();
                }
            });
        }
    }

    public void RequestPauseBatchWriting()
    {
        if (!_isBatchRunningLocally) return;
        _batchPauseRequested = true;
        BatchProgressHeadline = LocalizationService.Instance.Get("Batch.Status.PausingAfterCurrentStage");
        NotifyBatchLockAndControlStates();
    }

    public void RequestCancelBatchWriting()
    {
        if (!_isBatchRunningLocally) return;
        _batchRunCts?.Cancel();
        BatchProgressHeadline = LocalizationService.Instance.Get("Main.Status.Canceling");
        NotifyBatchLockAndControlStates();
    }

    private bool HasUnsavedNonEmptyEditorBody(string episodeId)
    {
        return SelectedEpisode is not null &&
               string.Equals(SelectedEpisode.Id, episodeId, StringComparison.Ordinal) &&
               _isCurrentEpisodeDirty &&
               !string.IsNullOrWhiteSpace(SelectedEpisode.Model.BodyText);
    }

    private void ApplyLiveBatchStateToUi(BatchRunState state)
    {
        if (SelectedNovel is null || !string.Equals(SelectedNovel.Id, state.NovelId, StringComparison.Ordinal))
        {
            return;
        }

        var progById = state.Episodes.ToDictionary(e => e.EpisodeId, StringComparer.Ordinal);
        foreach (var itemVm in BatchPlanItems)
        {
            if (!string.IsNullOrWhiteSpace(itemVm.ExistingEpisodeId) &&
                progById.TryGetValue(itemVm.ExistingEpisodeId, out var prog))
            {
                itemVm.UpdateProgress(prog);
            }
        }

        UpdateBatchBannersFromState();
        OnPropertyChanged(nameof(BatchCompletedCount));
        OnPropertyChanged(nameof(BatchTargetTotalCount));
        OnPropertyChanged(nameof(BatchProgressPercent));
        RelayCommand.RaiseCanExecuteChanged();
    }

    private void SyncBatchSavedEpisodeToUi(NovelProject novel, NovelEpisode savedEpisode)
    {
        if (SelectedNovel is null || !string.Equals(SelectedNovel.Id, novel.Id, StringComparison.Ordinal))
        {
            return;
        }

        var epVm = CurrentEpisodes.FirstOrDefault(e => string.Equals(e.Id, savedEpisode.Id, StringComparison.Ordinal));
        epVm?.NotifyChanged();
        NotifyTreeNodeUpdatedForEpisode(savedEpisode);

        // If the user is currently viewing this exact episode in read-only mode, refresh the displayed fields without marking dirty
        if (SelectedEpisode is not null && string.Equals(SelectedEpisode.Id, savedEpisode.Id, StringComparison.Ordinal))
        {
            _suppressAutoSave = true;
            try
            {
                _isCurrentEpisodeDirty = false;
                LoadSelectedEpisodeIntoEditor();
            }
            finally
            {
                _suppressAutoSave = false;
            }
        }
    }

    private void UpdateBatchBannersFromState()
    {
        var loc = LocalizationService.Instance;
        if (_currentBatchRunState is null)
        {
            BatchProgressHeadline = string.Empty;
            BatchResumeBanner = string.Empty;
            return;
        }

        var st = _currentBatchRunState;
        if (st.Status == BatchRunStatus.Running)
        {
            var currentEp = st.Episodes.FirstOrDefault(e => string.Equals(e.EpisodeId, st.CurrentEpisodeId, StringComparison.Ordinal));
            BatchProgressHeadline = loc.Format(
                "Batch.Status.RunningStage",
                currentEp?.EpisodeTitleSnapshot ?? "-",
                BatchPlanItemViewModel.GetStageDisplayName(st.CurrentStage),
                BatchCompletedCount,
                BatchTargetTotalCount);
            BatchResumeBanner = string.Empty;
        }
        else if (st.Status == BatchRunStatus.Paused)
        {
            BatchProgressHeadline = loc.Format("Batch.Status.PausedSummary", BatchCompletedCount, BatchTargetTotalCount);
            if (SelectedNovel is not null)
            {
                var runner = new BatchWritingRunner(Paths, Repository, AiService, OllamaClient);
                var inspect = runner.InspectResumeState(SelectedNovel.Model, GetOrLoadCachedEpisodes(SelectedNovel.Model), st);
                BatchResumeBanner = inspect.CanResume
                    ? loc.Format("Batch.Resume.Banner", inspect.NextEpisodeLabel ?? "-", BatchPlanItemViewModel.GetStageDisplayName(inspect.NextStage))
                    : string.Empty;
            }
        }
        else if (st.Status == BatchRunStatus.Completed)
        {
            BatchProgressHeadline = loc.Format("Batch.Status.CompletedSummary", BatchCompletedCount, BatchTargetTotalCount);
            BatchResumeBanner = string.Empty;
        }
        else if (st.Status == BatchRunStatus.CompletedWithWarnings)
        {
            BatchProgressHeadline = loc.Format("Batch.Status.CompletedWarningsSummary", BatchCompletedCount, BatchTargetTotalCount);
            BatchResumeBanner = string.Empty;
        }
        else if (st.Status == BatchRunStatus.Failed)
        {
            BatchProgressHeadline = loc.Format("Batch.Status.FailedSummary", BatchCompletedCount, BatchTargetTotalCount);
            BatchErrorBanner = string.IsNullOrWhiteSpace(st.LastErrorGuidance)
                ? (st.LastErrorMessage ?? string.Empty)
                : $"{st.LastErrorMessage}\n{st.LastErrorGuidance}";
            BatchResumeBanner = loc.Get("Batch.Resume.FailedAvailableBanner");
        }
        else if (st.Status == BatchRunStatus.Canceled)
        {
            BatchProgressHeadline = loc.Format("Batch.Status.CanceledSummary", BatchCompletedCount, BatchTargetTotalCount);
            BatchResumeBanner = loc.Get("Batch.Resume.CanceledAvailableBanner");
        }
        else
        {
            BatchProgressHeadline = string.Empty;
            BatchResumeBanner = string.Empty;
        }
    }

    public void OpenBatchResult(BatchPlanItemViewModel? itemVm, string destination)
    {
        if (SelectedNovel is null || itemVm is null || string.IsNullOrWhiteSpace(itemVm.ExistingEpisodeId)) return;

        var epVm = CurrentEpisodes.FirstOrDefault(e => string.Equals(e.Id, itemVm.ExistingEpisodeId, StringComparison.Ordinal));
        if (epVm is null)
        {
            ReloadCurrentEpisodesListFromCache(SelectedNovel.Model);
            epVm = CurrentEpisodes.FirstOrDefault(e => string.Equals(e.Id, itemVm.ExistingEpisodeId, StringComparison.Ordinal));
        }
        if (epVm is null) return;

        SelectedEpisode = epVm;
        SyncSelectedTreeNodeFromCurrentSelection();

        switch (destination)
        {
            case "Redundancy":
                ActiveTab = "Writing";
                ActiveEditorSideTab = "Redundancy";
                break;

            case "Consistency":
                RestorePersistedConsistencyCheckForEpisode(epVm.Model);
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

    private void SyncChaptersFromSelectedNovel()
    {
        if (SelectedNovel is null) return;
        CurrentChapters.Clear();
        foreach (var ch in NovelStructureOrder.OrderChapters(SelectedNovel.Model))
        {
            var vm = new ChapterItemViewModel(ch);
            vm.PropertyChanged += (_, _) =>
            {
                MarkNovelDirty();
                RebuildEpisodeChapterChoices();
            };
            CurrentChapters.Add(vm);
        }
        RebuildEpisodeChapterChoices();
    }

    private void ReloadCurrentEpisodesListFromCache(NovelProject novel)
    {
        var prevSelectedId = SelectedEpisode?.Id;
        var cached = GetOrLoadCachedEpisodes(novel);
        var ordered = NovelStructureOrder.OrderEpisodes(novel, cached);
        var chapterById = novel.Chapters.ToDictionary(c => c.Id, StringComparer.Ordinal);
        var uncatLabel = LocalizationService.Instance.Get("Common.Uncategorized");

        CurrentEpisodes.Clear();
        foreach (var ep in ordered)
        {
            var chTitle = !string.IsNullOrWhiteSpace(ep.ChapterId) && chapterById.TryGetValue(ep.ChapterId, out var ch)
                ? ch.DisplayTitle
                : uncatLabel;
            CurrentEpisodes.Add(new EpisodeItemViewModel(ep, chTitle));
        }

        if (!string.IsNullOrWhiteSpace(prevSelectedId))
        {
            var match = CurrentEpisodes.FirstOrDefault(e => string.Equals(e.Id, prevSelectedId, StringComparison.Ordinal));
            if (match is not null)
            {
                _suppressAutoSave = true;
                try
                {
                    _selectedEpisode = match;
                    OnPropertyChanged(nameof(SelectedEpisode));
                }
                finally
                {
                    _suppressAutoSave = false;
                }
            }
        }
    }

    private void NotifyAllBatchProperties()
    {
        OnPropertyChanged(nameof(HasBatchTargetNovel));
        OnPropertyChanged(nameof(HasNoBatchTargetNovel));
        OnPropertyChanged(nameof(BatchTargetNovelTitle));
        OnPropertyChanged(nameof(BatchOutlineEngineSummary));
        OnPropertyChanged(nameof(BatchExecutionTargetSummary));
        OnPropertyChanged(nameof(BatchOverallConcept));
        OnPropertyChanged(nameof(BatchTargetChapterMode));
        OnPropertyChanged(nameof(IsBatchExistingChapterMode));
        OnPropertyChanged(nameof(IsBatchNewChapterMode));
        OnPropertyChanged(nameof(BatchTargetChapterId));
        OnPropertyChanged(nameof(BatchNewChapterTitle));
        OnPropertyChanged(nameof(BatchEpisodeCountToAdd));
        OnPropertyChanged(nameof(BatchDefaultTargetWordCount));
        OnPropertyChanged(nameof(BatchRunRedundancyCheck));
        OnPropertyChanged(nameof(BatchRunConsistencyCheck));
        OnPropertyChanged(nameof(BatchRunIllustrationProposal));
        OnPropertyChanged(nameof(BatchCompletedCount));
        OnPropertyChanged(nameof(BatchTargetTotalCount));
        OnPropertyChanged(nameof(BatchProgressPercent));
        OnPropertyChanged(nameof(HasUncommittedDraftRows));
        NotifyAllBatchQueueProperties();
        NotifyBatchLockAndControlStates();
    }

    private void NotifyBatchSummaryOnly()
    {
        OnPropertyChanged(nameof(BatchOutlineEngineSummary));
        OnPropertyChanged(nameof(ConsultationEngineSummary));
        OnPropertyChanged(nameof(BatchExecutionTargetSummary));
        OnPropertyChanged(nameof(HasUncommittedDraftRows));
        OnPropertyChanged(nameof(CanStartBatch));
        OnPropertyChanged(nameof(CanResumeBatch));
        RelayCommand.RaiseCanExecuteChanged();
    }

    private void NotifyBatchLockAndControlStates()
    {
        OnPropertyChanged(nameof(IsBatchRunning));
        OnPropertyChanged(nameof(IsAnyBatchRunning));
        OnPropertyChanged(nameof(IsSelectedNovelLockedByBatch));
        OnPropertyChanged(nameof(CanStartBatch));
        OnPropertyChanged(nameof(CanPauseBatch));
        OnPropertyChanged(nameof(CanResumeBatch));
        OnPropertyChanged(nameof(CanCancelBatch));
        OnPropertyChanged(nameof(CanChangeUiLanguage));
        OnPropertyChanged(nameof(CanSendConsultation));
        OnPropertyChanged(nameof(CanEditConsultationMode));
        OnPropertyChanged(nameof(CanSendConceptConsultation));
        OnPropertyChanged(nameof(CanEditPlotGrowth));
        OnPropertyChanged(nameof(CanSendPlotGrowthChat));
        OnPropertyChanged(nameof(CanApplyRedundancySuggestions));
        OnPropertyChanged(nameof(CanRegisterCurrentNovelToBatchQueue));
        OnPropertyChanged(nameof(CanStartBatchQueue));
        OnPropertyChanged(nameof(CanPauseBatchQueue));
        OnPropertyChanged(nameof(CanResumeBatchQueue));
        OnPropertyChanged(nameof(CanCancelBatchQueue));
        OnPropertyChanged(nameof(CanModifyBatchQueue));
        RelayCommand.RaiseCanExecuteChanged();
    }

    private static void PostToUiThread(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is not null &&
            !dispatcher.HasShutdownStarted &&
            !dispatcher.HasShutdownFinished &&
            dispatcher.Thread.IsAlive &&
            !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(action);
        }
        else
        {
            action();
        }
    }

    private static async Task RunOnUiThreadAsync(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is not null &&
            !dispatcher.HasShutdownStarted &&
            !dispatcher.HasShutdownFinished &&
            dispatcher.Thread.IsAlive &&
            !dispatcher.CheckAccess())
        {
            await dispatcher.InvokeAsync(action);
        }
        else
        {
            action();
        }
    }

    private static void RunOnUiThread(Action action) => PostToUiThread(action);
}
