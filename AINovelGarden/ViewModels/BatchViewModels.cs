using AINovelGarden.Infrastructure;
using AINovelGarden.Models;
using AINovelGarden.Services;

namespace AINovelGarden.ViewModels;

public sealed class BatchChapterModeOption : ObservableObject
{
    private string _displayName = string.Empty;

    public BatchTargetChapterMode Mode { get; }

    public string DisplayName
    {
        get => _displayName;
        set => SetProperty(ref _displayName, value);
    }

    public BatchChapterModeOption(BatchTargetChapterMode mode, string displayName)
    {
        Mode = mode;
        _displayName = displayName;
    }

    public override string ToString() => DisplayName;
}

public sealed class BatchPlanItemViewModel : ObservableObject
{
    private readonly Action? _onUserEdited;
    private bool _isDropInsertBefore;
    private bool _isDropInsertAfter;

    public BatchPlanItem Model { get; }
    public BatchEpisodeProgress? Progress { get; private set; }

    public BatchPlanItemViewModel(BatchPlanItem model, Action? onUserEdited = null)
    {
        Model = model;
        _onUserEdited = onUserEdited;
    }

    public string PlanItemId => Model.PlanItemId;
    public string? ExistingEpisodeId => Model.ExistingEpisodeId;
    public bool IsCommitted => Model.IsCommitted;
    public bool CanDragReorder => !Model.IsCommitted;

    public bool IsIncluded
    {
        get => Model.IsIncluded;
        set
        {
            if (Model.IsIncluded == value) return;
            Model.IsIncluded = value;
            OnPropertyChanged();
            _onUserEdited?.Invoke();
        }
    }

    public int OrderIndex
    {
        get => Model.OrderIndex;
        set
        {
            if (Model.OrderIndex == value) return;
            Model.OrderIndex = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SequenceDisplay));
        }
    }

    public string SequenceDisplay => $"#{Model.OrderIndex + 1}";

    public int DisplayEpisodeNumber
    {
        get => Model.DisplayEpisodeNumber;
        set
        {
            if (Model.DisplayEpisodeNumber == value) return;
            Model.DisplayEpisodeNumber = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(EpisodeNumberLabel));
        }
    }

    public string EpisodeNumberLabel =>
        LocalizationService.Instance.Format("Common.EpisodeNumberLabel", Model.DisplayEpisodeNumber);

    public string ChapterTitle
    {
        get => Model.ProposedChapterTitle;
        set
        {
            var next = value ?? string.Empty;
            if (Model.ProposedChapterTitle == next) return;
            Model.ProposedChapterTitle = next;
            Model.IsUserEdited = true;
            OnPropertyChanged();
            _onUserEdited?.Invoke();
        }
    }

    public string Title
    {
        get => Model.Title;
        set
        {
            var next = value ?? string.Empty;
            if (Model.Title == next) return;
            Model.Title = next;
            Model.IsUserEdited = true;
            OnPropertyChanged();
            _onUserEdited?.Invoke();
        }
    }

    public string OutlineMemo
    {
        get => Model.OutlineMemo;
        set
        {
            var next = value ?? string.Empty;
            if (Model.OutlineMemo == next) return;
            Model.OutlineMemo = next;
            Model.IsUserEdited = true;
            OnPropertyChanged();
            _onUserEdited?.Invoke();
        }
    }

    public int TargetWordCount
    {
        get => Model.TargetWordCount;
        set
        {
            var clamped = Math.Clamp(value, 300, 30000);
            if (Model.TargetWordCount == clamped) return;
            Model.TargetWordCount = clamped;
            Model.IsUserEdited = true;
            OnPropertyChanged();
            _onUserEdited?.Invoke();
        }
    }

    public bool IsDropInsertBefore
    {
        get => _isDropInsertBefore;
        set => SetProperty(ref _isDropInsertBefore, value);
    }

    public bool IsDropInsertAfter
    {
        get => _isDropInsertAfter;
        set => SetProperty(ref _isDropInsertAfter, value);
    }

    public bool HasOpenableEpisode => !string.IsNullOrWhiteSpace(Model.ExistingEpisodeId);
    public bool HasRedundancyResults => (Progress?.RedundancySuggestionCount ?? 0) > 0;
    public bool HasConsistencyResults => (Progress?.ConsistencyIssueCount ?? 0) > 0;
    public bool HasIllustrationProposals => (Progress?.IllustrationProposalCount ?? 0) > 0;
    public bool HasFailure => Progress?.Status == BatchEpisodeStatus.Failed ||
                              Progress?.RedundancyCheckFailed == true ||
                              Progress?.ConsistencyCheckFailed == true ||
                              Progress?.IllustrationProposalFailed == true ||
                              Progress?.ComfyUiDispatchFailed == true;

    public string StatusBadgeText
    {
        get
        {
            var loc = LocalizationService.Instance;
            if (!Model.IsCommitted)
            {
                return loc.Get("Batch.EpisodeStatus.Draft");
            }

            if (Progress is null)
            {
                return Model.IsIncluded
                    ? loc.Get("Batch.EpisodeStatus.Ready")
                    : loc.Get("Batch.EpisodeStatus.Excluded");
            }

            return Progress.Status switch
            {
                BatchEpisodeStatus.Pending => loc.Get("Batch.EpisodeStatus.Pending"),
                BatchEpisodeStatus.SkippedExistingBody => loc.Get("Batch.EpisodeStatus.SkippedExistingBody"),
                BatchEpisodeStatus.Excluded => loc.Get("Batch.EpisodeStatus.Excluded"),
                BatchEpisodeStatus.InProgress => loc.Get("Batch.EpisodeStatus.InProgress"),
                BatchEpisodeStatus.Completed => loc.Get("Batch.EpisodeStatus.Completed"),
                BatchEpisodeStatus.NeedsReview => loc.Get("Batch.EpisodeStatus.NeedsReview"),
                BatchEpisodeStatus.Failed => loc.Get("Batch.EpisodeStatus.Failed"),
                BatchEpisodeStatus.Canceled => loc.Get("Batch.EpisodeStatus.Canceled"),
                _ => loc.Get("Batch.EpisodeStatus.Pending")
            };
        }
    }

    public string ProgressDetailText
    {
        get
        {
            var loc = LocalizationService.Instance;
            if (Progress is null)
            {
                return string.Empty;
            }

            var parts = new List<string>();
            if (Progress.WordCount > 0)
            {
                parts.Add(loc.Format("Batch.Progress.WordCount", Progress.WordCount));
            }
            if (Progress.CandidateCount > 0)
            {
                parts.Add(loc.Format("Batch.Progress.Candidates", Progress.CandidateCount));
            }
            if (Progress.RedundancyCheckDone)
            {
                parts.Add(loc.Format("Batch.Progress.RedundancyCount", Progress.RedundancySuggestionCount));
                if (Progress.RedundancyAutoAppliedCount > 0)
                {
                    parts.Add(loc.Format("Batch.Progress.AutoAppliedCount", Progress.RedundancyAutoAppliedCount));
                }
            }
            if (Progress.ConsistencyCheckDone)
            {
                parts.Add(loc.Format("Batch.Progress.ConsistencyCount", Progress.ConsistencyIssueCount));
            }
            if (Progress.IllustrationProposalDone)
            {
                parts.Add(loc.Format("Batch.Progress.IllustrationCount", Progress.IllustrationProposalCount));
            }
            if (Progress.ComfyUiDispatchedCount > 0)
            {
                parts.Add(loc.Format("Batch.Progress.ComfyUiDispatchedCount", Progress.ComfyUiDispatchedCount));
            }
            if (!string.IsNullOrWhiteSpace(Progress.FailureReason))
            {
                parts.Add(loc.Format("Batch.Progress.ErrorSummary", GetStageDisplayName(Progress.FailedStage), Progress.FailureReason));
            }
            else if (Progress.ComfyUiDispatchFailed && !string.IsNullOrWhiteSpace(Progress.ComfyUiDispatchError))
            {
                parts.Add(loc.Format("Batch.Progress.ErrorSummary", GetStageDisplayName(BatchStage.DispatchingComfyUi), Progress.ComfyUiDispatchError));
            }

            return string.Join(" / ", parts);
        }
    }

    public bool HasProgressDetail => !string.IsNullOrWhiteSpace(ProgressDetailText);

    public void UpdateProgress(BatchEpisodeProgress? progress)
    {
        Progress = progress;
        NotifyAllDisplayProperties();
    }

    public void NotifyAllDisplayProperties()
    {
        OnPropertyChanged(nameof(IsCommitted));
        OnPropertyChanged(nameof(CanDragReorder));
        OnPropertyChanged(nameof(ExistingEpisodeId));
        OnPropertyChanged(nameof(HasOpenableEpisode));
        OnPropertyChanged(nameof(OrderIndex));
        OnPropertyChanged(nameof(SequenceDisplay));
        OnPropertyChanged(nameof(DisplayEpisodeNumber));
        OnPropertyChanged(nameof(EpisodeNumberLabel));
        OnPropertyChanged(nameof(ChapterTitle));
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(OutlineMemo));
        OnPropertyChanged(nameof(TargetWordCount));
        OnPropertyChanged(nameof(StatusBadgeText));
        OnPropertyChanged(nameof(ProgressDetailText));
        OnPropertyChanged(nameof(HasProgressDetail));
        OnPropertyChanged(nameof(HasRedundancyResults));
        OnPropertyChanged(nameof(HasConsistencyResults));
        OnPropertyChanged(nameof(HasIllustrationProposals));
        OnPropertyChanged(nameof(HasFailure));
    }

    public static string GetStageDisplayName(BatchStage stage)
    {
        var loc = LocalizationService.Instance;
        return stage switch
        {
            BatchStage.DraftingBody => loc.Get("Batch.Stage.DraftingBody"),
            BatchStage.ExtractingHandover => loc.Get("Batch.Stage.ExtractingHandover"),
            BatchStage.CheckingRedundancy => loc.Get("Batch.Stage.CheckingRedundancy"),
            BatchStage.ApplyingRedundancyFixes => loc.Get("Batch.Stage.ApplyingRedundancyFixes"),
            BatchStage.CheckingConsistency => loc.Get("Batch.Stage.CheckingConsistency"),
            BatchStage.ProposingIllustrations => loc.Get("Batch.Stage.ProposingIllustrations"),
            BatchStage.DispatchingComfyUi => loc.Get("Batch.Stage.DispatchingComfyUi"),
            _ => loc.Get("Batch.Stage.None")
        };
    }
}

public sealed class BatchQueueItemViewModel : ObservableObject
{
    private bool _isDropInsertBefore;
    private bool _isDropInsertAfter;

    public BatchQueueItem Model { get; }

    public BatchQueueItemViewModel(BatchQueueItem model)
    {
        Model = model;
    }

    public string QueueItemId => Model.QueueItemId;
    public string NovelId => Model.NovelId;
    public int OrderIndex => Model.OrderIndex;
    public string OrderDisplay => $"#{Model.OrderIndex + 1}";
    public string NovelTitle => Model.NovelTitleSnapshot;
    public int TotalEpisodeCount => Model.TotalEpisodeCount > 0 ? Model.TotalEpisodeCount : Model.EpisodeIds.Count;
    public int CompletedEpisodeCount => Model.CompletedEpisodeCount;
    public string ProgressCountText => $"{CompletedEpisodeCount} / {TotalEpisodeCount}";
    public BatchQueueItemStatus Status => Model.Status;
    public string? ErrorMessage => Model.ErrorMessage;
    public bool HasError => !string.IsNullOrWhiteSpace(Model.ErrorMessage);
    public bool IsRunning => Model.Status == BatchQueueItemStatus.Running;
    public bool CanResetStatus => Model.Status is BatchQueueItemStatus.Completed
        or BatchQueueItemStatus.CompletedWithWarnings
        or BatchQueueItemStatus.Failed
        or BatchQueueItemStatus.Canceled
        or BatchQueueItemStatus.Skipped;

    public string StatusDisplayName
    {
        get
        {
            var loc = LocalizationService.Instance;
            return Model.Status switch
            {
                BatchQueueItemStatus.Pending => loc.Get("Enum.BatchQueueItemStatus.Pending"),
                BatchQueueItemStatus.Running => loc.Get("Enum.BatchQueueItemStatus.Running"),
                BatchQueueItemStatus.Paused => loc.Get("Enum.BatchQueueItemStatus.Paused"),
                BatchQueueItemStatus.Completed => loc.Get("Enum.BatchQueueItemStatus.Completed"),
                BatchQueueItemStatus.CompletedWithWarnings => loc.Get("Enum.BatchQueueItemStatus.CompletedWithWarnings"),
                BatchQueueItemStatus.Failed => loc.Get("Enum.BatchQueueItemStatus.Failed"),
                BatchQueueItemStatus.Canceled => loc.Get("Enum.BatchQueueItemStatus.Canceled"),
                BatchQueueItemStatus.Skipped => loc.Get("Enum.BatchQueueItemStatus.Skipped"),
                _ => loc.Get("Enum.BatchQueueItemStatus.Pending")
            };
        }
    }

    public string StatusBadgeKind => Model.Status switch
    {
        BatchQueueItemStatus.Running => "Running",
        BatchQueueItemStatus.Completed => "Completed",
        BatchQueueItemStatus.CompletedWithWarnings => "Warning",
        BatchQueueItemStatus.Failed => "Failed",
        BatchQueueItemStatus.Paused => "Paused",
        BatchQueueItemStatus.Canceled => "Canceled",
        _ => "Pending"
    };

    public string DetailSummaryText
    {
        get
        {
            var loc = LocalizationService.Instance;
            if (Model.Status == BatchQueueItemStatus.Running && Model.CurrentStage != BatchStage.None)
            {
                return $"{Model.CurrentEpisodeTitle ?? "-"} · {BatchPlanItemViewModel.GetStageDisplayName(Model.CurrentStage)}";
            }

            if (!string.IsNullOrWhiteSpace(Model.ErrorMessage))
            {
                return Model.ErrorMessage;
            }

            if (Model.ComfyUiDispatchedCount > 0)
            {
                return loc.Format("Batch.Progress.ComfyUiDispatchedCount", Model.ComfyUiDispatchedCount);
            }

            return string.Empty;
        }
    }

    public bool HasDetailSummary => !string.IsNullOrWhiteSpace(DetailSummaryText);

    public bool IsDropInsertBefore
    {
        get => _isDropInsertBefore;
        set => SetProperty(ref _isDropInsertBefore, value);
    }

    public bool IsDropInsertAfter
    {
        get => _isDropInsertAfter;
        set => SetProperty(ref _isDropInsertAfter, value);
    }

    public void NotifyAll()
    {
        OnPropertyChanged(nameof(OrderIndex));
        OnPropertyChanged(nameof(OrderDisplay));
        OnPropertyChanged(nameof(NovelTitle));
        OnPropertyChanged(nameof(TotalEpisodeCount));
        OnPropertyChanged(nameof(CompletedEpisodeCount));
        OnPropertyChanged(nameof(ProgressCountText));
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(StatusDisplayName));
        OnPropertyChanged(nameof(StatusBadgeKind));
        OnPropertyChanged(nameof(ErrorMessage));
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(CanResetStatus));
        OnPropertyChanged(nameof(DetailSummaryText));
        OnPropertyChanged(nameof(HasDetailSummary));
    }
}

public sealed class BatchQueueEpisodeResultViewModel : ObservableObject
{
    public string NovelId { get; }
    public BatchEpisodeProgress Progress { get; }

    public BatchQueueEpisodeResultViewModel(string novelId, BatchEpisodeProgress progress)
    {
        NovelId = novelId;
        Progress = progress;
    }

    public string EpisodeId => Progress.EpisodeId;
    public string EpisodeTitle => Progress.EpisodeTitleSnapshot;
    public bool HasRedundancyResults => Progress.RedundancySuggestionCount > 0;
    public bool HasConsistencyResults => Progress.ConsistencyIssueCount > 0;
    public bool HasIllustrationProposals => Progress.IllustrationProposalCount > 0 || Progress.ComfyUiDispatchedCount > 0;
    public bool HasFailure => Progress.Status == BatchEpisodeStatus.Failed ||
                              Progress.RedundancyCheckFailed ||
                              Progress.ConsistencyCheckFailed ||
                              Progress.IllustrationProposalFailed ||
                              Progress.ComfyUiDispatchFailed;

    public string StatusBadgeText
    {
        get
        {
            var loc = LocalizationService.Instance;
            return Progress.Status switch
            {
                BatchEpisodeStatus.Pending => loc.Get("Batch.EpisodeStatus.Pending"),
                BatchEpisodeStatus.SkippedExistingBody => loc.Get("Batch.EpisodeStatus.SkippedExistingBody"),
                BatchEpisodeStatus.Excluded => loc.Get("Batch.EpisodeStatus.Excluded"),
                BatchEpisodeStatus.InProgress => loc.Get("Batch.EpisodeStatus.InProgress"),
                BatchEpisodeStatus.Completed => loc.Get("Batch.EpisodeStatus.Completed"),
                BatchEpisodeStatus.NeedsReview => loc.Get("Batch.EpisodeStatus.NeedsReview"),
                BatchEpisodeStatus.Failed => loc.Get("Batch.EpisodeStatus.Failed"),
                BatchEpisodeStatus.Canceled => loc.Get("Batch.EpisodeStatus.Canceled"),
                _ => loc.Get("Batch.EpisodeStatus.Pending")
            };
        }
    }

    public string DetailText
    {
        get
        {
            var loc = LocalizationService.Instance;
            var parts = new List<string>();
            if (Progress.WordCount > 0) parts.Add(loc.Format("Batch.Progress.WordCount", Progress.WordCount));
            if (Progress.CandidateCount > 0) parts.Add(loc.Format("Batch.Progress.Candidates", Progress.CandidateCount));
            if (Progress.RedundancyCheckDone)
            {
                parts.Add(loc.Format("Batch.Progress.RedundancyCount", Progress.RedundancySuggestionCount));
                if (Progress.RedundancyAutoAppliedCount > 0)
                {
                    parts.Add(loc.Format("Batch.Progress.AutoAppliedCount", Progress.RedundancyAutoAppliedCount));
                }
            }
            if (Progress.ConsistencyCheckDone) parts.Add(loc.Format("Batch.Progress.ConsistencyCount", Progress.ConsistencyIssueCount));
            if (Progress.IllustrationProposalDone) parts.Add(loc.Format("Batch.Progress.IllustrationCount", Progress.IllustrationProposalCount));
            if (Progress.ComfyUiDispatchedCount > 0) parts.Add(loc.Format("Batch.Progress.ComfyUiDispatchedCount", Progress.ComfyUiDispatchedCount));
            if (!string.IsNullOrWhiteSpace(Progress.FailureReason))
            {
                parts.Add(loc.Format("Batch.Progress.ErrorSummary", BatchPlanItemViewModel.GetStageDisplayName(Progress.FailedStage), Progress.FailureReason));
            }
            else if (Progress.ComfyUiDispatchFailed && !string.IsNullOrWhiteSpace(Progress.ComfyUiDispatchError))
            {
                parts.Add(loc.Format("Batch.Progress.ErrorSummary", BatchPlanItemViewModel.GetStageDisplayName(BatchStage.DispatchingComfyUi), Progress.ComfyUiDispatchError));
            }
            return string.Join(" / ", parts);
        }
    }
}
