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
                              Progress?.IllustrationProposalFailed == true;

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
            }
            if (Progress.ConsistencyCheckDone)
            {
                parts.Add(loc.Format("Batch.Progress.ConsistencyCount", Progress.ConsistencyIssueCount));
            }
            if (Progress.IllustrationProposalDone)
            {
                parts.Add(loc.Format("Batch.Progress.IllustrationCount", Progress.IllustrationProposalCount));
            }
            if (!string.IsNullOrWhiteSpace(Progress.FailureReason))
            {
                parts.Add(loc.Format("Batch.Progress.ErrorSummary", GetStageDisplayName(Progress.FailedStage), Progress.FailureReason));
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
            BatchStage.CheckingConsistency => loc.Get("Batch.Stage.CheckingConsistency"),
            BatchStage.ProposingIllustrations => loc.Get("Batch.Stage.ProposingIllustrations"),
            _ => loc.Get("Batch.Stage.None")
        };
    }
}
