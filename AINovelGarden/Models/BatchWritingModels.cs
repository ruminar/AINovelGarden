using System.Text.Json.Serialization;
using AINovelGarden.Services;

namespace AINovelGarden.Models;

public enum BatchTargetChapterMode
{
    ExistingChapter,
    NewChapter,
    Uncategorized,
    AutoMultiChapter
}

public enum BatchRunStatus
{
    Idle,
    Running,
    Paused,
    Completed,
    CompletedWithWarnings,
    Failed,
    Canceled
}

public enum BatchStage
{
    None,
    DraftingBody,
    ExtractingHandover,
    CheckingRedundancy,
    ApplyingRedundancyFixes,
    CheckingConsistency,
    ProposingIllustrations,
    DispatchingComfyUi
}

public enum BatchErrorSeverity
{
    NovelSpecific,
    GlobalHalt
}

public enum BatchQueueItemStatus
{
    Pending,
    Running,
    Paused,
    Completed,
    CompletedWithWarnings,
    Failed,
    Canceled,
    Skipped
}

public enum BatchEpisodeStatus
{
    Pending,
    SkippedExistingBody,
    Excluded,
    InProgress,
    Completed,
    NeedsReview,
    Failed,
    Canceled
}

public sealed class BatchExecutionOptions
{
    public bool RunRedundancyCheck { get; set; } = true;
    public bool AutoApplyRedundancySuggestions { get; set; }
    public bool RunConsistencyCheck { get; set; } = true;
    public bool RunIllustrationProposal { get; set; } = true;
    public bool GenerateComfyUiPrompt { get; set; } = true;
    public bool AutoApproveIllustrations { get; set; }
    public bool DispatchToComfyUi { get; set; }
    private int _comfyUiDispatchCount = 1;
    public int ComfyUiDispatchCount
    {
        get => _comfyUiDispatchCount;
        set => _comfyUiDispatchCount = Math.Clamp(value, 1, 20);
    }
    public int MaxRetriesPerStep { get; set; } = 2;

    public BatchExecutionOptions Clone() => new()
    {
        RunRedundancyCheck = RunRedundancyCheck,
        AutoApplyRedundancySuggestions = AutoApplyRedundancySuggestions,
        RunConsistencyCheck = RunConsistencyCheck,
        RunIllustrationProposal = RunIllustrationProposal,
        GenerateComfyUiPrompt = GenerateComfyUiPrompt,
        AutoApproveIllustrations = AutoApproveIllustrations,
        DispatchToComfyUi = DispatchToComfyUi,
        ComfyUiDispatchCount = Math.Clamp(ComfyUiDispatchCount, 1, 20),
        MaxRetriesPerStep = Math.Clamp(MaxRetriesPerStep, 0, 3)
    };
}

public sealed class BatchPlanItem
{
    public string PlanItemId { get; set; } = $"bpi-{Guid.NewGuid().ToString("N")[..8]}";
    public bool IsIncluded { get; set; } = true;
    public string? ExistingEpisodeId { get; set; }
    public string? ExistingChapterId { get; set; }
    public string ProposedChapterKey { get; set; } = string.Empty;
    public string ProposedChapterTitle { get; set; } = string.Empty;
    public int OrderIndex { get; set; }
    public int DisplayEpisodeNumber { get; set; } = 1;
    public string Title { get; set; } = string.Empty;
    public string OutlineMemo { get; set; } = string.Empty;
    public int TargetWordCount { get; set; } = 3000;
    public bool IsUserEdited { get; set; }
    public bool IsCommitted { get; set; }
}

public sealed class BatchPlanDraft
{
    public string NovelId { get; set; } = string.Empty;
    public string OverallConceptAndEnding { get; set; } = string.Empty;

    [JsonConverter(typeof(JsonStringEnumConverter<BatchTargetChapterMode>))]
    public BatchTargetChapterMode TargetChapterMode { get; set; } = BatchTargetChapterMode.ExistingChapter;

    public string? TargetChapterId { get; set; }
    public string NewChapterTitle { get; set; } = string.Empty;
    public int EpisodeCountToAdd { get; set; } = 3;
    public int DefaultTargetWordCount { get; set; } = 3000;
    public List<BatchPlanItem> Items { get; set; } = [];
    public Dictionary<string, string> CommittedChapterIdsByKey { get; set; } = new(StringComparer.Ordinal);
    public BatchExecutionOptions Options { get; set; } = new();
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;
}

public sealed class BatchEpisodeProgress
{
    public string EpisodeId { get; set; } = string.Empty;
    public int OrderIndex { get; set; }
    public string EpisodeTitleSnapshot { get; set; } = string.Empty;
    public string OutlineFingerprint { get; set; } = string.Empty;

    public bool BodySaved { get; set; }
    public string? BodyHashAfterSave { get; set; }
    public bool HandoverSaved { get; set; }

    public bool RedundancyCheckDone { get; set; }
    public bool RedundancyCheckFailed { get; set; }
    public string? RedundancyError { get; set; }
    public int RedundancySuggestionCount { get; set; }
    public int RedundancyAutoAppliedCount { get; set; }
    public int RedundancyLockedSkippedCount { get; set; }

    public bool ConsistencyCheckDone { get; set; }
    public bool ConsistencyCheckFailed { get; set; }
    public string? ConsistencyError { get; set; }
    public int ConsistencyIssueCount { get; set; }

    public bool IllustrationProposalDone { get; set; }
    public bool IllustrationProposalFailed { get; set; }
    public string? IllustrationError { get; set; }
    public int IllustrationProposalCount { get; set; }

    public bool ComfyUiDispatchDone { get; set; }
    public bool ComfyUiDispatchFailed { get; set; }
    public string? ComfyUiDispatchError { get; set; }
    public List<string> ComfyUiDispatchedSlotIds { get; set; } = [];
    public int ComfyUiDispatchedCount { get; set; }

    [JsonConverter(typeof(JsonStringEnumConverter<BatchEpisodeStatus>))]
    public BatchEpisodeStatus Status { get; set; } = BatchEpisodeStatus.Pending;

    public int WordCount { get; set; }
    public int CandidateCount { get; set; }

    [JsonConverter(typeof(JsonStringEnumConverter<BatchStage>))]
    public BatchStage FailedStage { get; set; } = BatchStage.None;

    public string? FailureReason { get; set; }
    public string? SuggestedAction { get; set; }
    public int AttemptCount { get; set; }
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;
}

public sealed class BatchRunState
{
    public string RunId { get; set; } = $"batch-{Guid.NewGuid().ToString("N")[..10]}";
    public string NovelId { get; set; } = string.Empty;

    [JsonConverter(typeof(JsonStringEnumConverter<BatchRunStatus>))]
    public BatchRunStatus Status { get; set; } = BatchRunStatus.Idle;

    public DateTimeOffset StartedAt { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset? CompletedAt { get; set; }

    public string LockedOllamaBaseUrl { get; set; } = string.Empty;
    public string LockedOllamaModel { get; set; } = string.Empty;
    public string LockedLanguageCode { get; set; } = string.Empty;

    public BatchExecutionOptions Options { get; set; } = new();
    public string? CurrentEpisodeId { get; set; }

    [JsonConverter(typeof(JsonStringEnumConverter<BatchStage>))]
    public BatchStage CurrentStage { get; set; } = BatchStage.None;

    public string? LastErrorMessage { get; set; }
    public string? LastErrorGuidance { get; set; }
    public bool StoppedByGlobalError { get; set; }
    public List<string> TargetOrderSnapshot { get; set; } = [];
    public string StoryBibleFingerprint { get; set; } = string.Empty;
    public List<BatchEpisodeProgress> Episodes { get; set; } = [];
    public List<string> SafeLogEntries { get; set; } = [];
}

public sealed class PersistedRedundancyCheck
{
    public string Summary { get; set; } = string.Empty;
    public string ComparedEpisodesInfo { get; set; } = string.Empty;
    public string CheckedBodySnapshot { get; set; } = string.Empty;
    public List<RedundancySuggestion> Suggestions { get; set; } = [];
    public DateTimeOffset CheckedAt { get; set; } = DateTimeOffset.Now;
}

public sealed class PersistedConsistencyCheck
{
    public string Summary { get; set; } = string.Empty;
    public string CheckedBodySnapshot { get; set; } = string.Empty;
    public List<ConsistencyIssue> Issues { get; set; } = [];
    public DateTimeOffset CheckedAt { get; set; } = DateTimeOffset.Now;
}

public sealed class BatchOutlineProposalRequest
{
    public required NovelProject Novel { get; set; }
    public List<NovelEpisode> ExistingEpisodes { get; set; } = [];
    public string OverallConceptAndEnding { get; set; } = string.Empty;
    public BatchTargetChapterMode TargetChapterMode { get; set; } = BatchTargetChapterMode.ExistingChapter;
    public NovelChapter? TargetChapter { get; set; }
    public string NewChapterTitleHint { get; set; } = string.Empty;
    public int EpisodeCountToAdd { get; set; } = 3;
    public int DefaultTargetWordCount { get; set; } = 3000;
}

public sealed class BatchOutlineProposalEpisode
{
    public string ChapterTitle { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string OutlineMemo { get; set; } = string.Empty;
    public int TargetWordCount { get; set; } = 3000;
}

public sealed class BatchOutlineProposalResult
{
    public string Summary { get; set; } = string.Empty;
    public List<BatchOutlineProposalEpisode> Episodes { get; set; } = [];
    public string RawResponse { get; set; } = string.Empty;
}

public sealed class BatchSingleEpisodeReproposalRequest
{
    public required NovelProject Novel { get; set; }
    public List<NovelEpisode> ExistingWrittenEpisodes { get; set; } = [];
    public string OverallConceptAndEnding { get; set; } = string.Empty;
    public List<BatchPlanItem> AllPlanItems { get; set; } = [];
    public int TargetItemIndex { get; set; }
}

public sealed class BatchSingleEpisodeReproposalResult
{
    public string Title { get; set; } = string.Empty;
    public string OutlineMemo { get; set; } = string.Empty;
    public int TargetWordCount { get; set; } = 3000;
}

public sealed class BatchPreFlightIssue
{
    public bool IsBlocking { get; init; }
    public string? EpisodeId { get; init; }
    public string Message { get; init; } = string.Empty;
}

public sealed class BatchPreFlightReport
{
    public bool CanStart => !Issues.Any(i => i.IsBlocking) && EligibleEpisodeIds.Count > 0;
    public string NovelId { get; init; } = string.Empty;
    public string NovelTitle { get; init; } = string.Empty;
    public string OllamaBaseUrl { get; init; } = string.Empty;
    public string OllamaModel { get; init; } = string.Empty;
    public string WritingLanguageCode { get; init; } = string.Empty;
    public List<string> EligibleEpisodeIds { get; init; } = [];
    public List<string> SkippedExistingBodyEpisodeIds { get; init; } = [];
    public List<BatchPreFlightIssue> Issues { get; init; } = [];
}

public sealed class BatchResumeInspectionResult
{
    public bool CanResume { get; init; }
    public bool RequiresUserConfirmation { get; init; }
    public string? NextEpisodeId { get; init; }
    public string? NextEpisodeLabel { get; init; }
    public BatchStage NextStage { get; init; }
    public List<string> Warnings { get; init; } = [];
    public List<string> BlockingReasons { get; init; } = [];
}

public sealed class BatchQueueItem
{
    public string QueueItemId { get; set; } = $"bq-{Guid.NewGuid().ToString("N")[..8]}";
    public string NovelId { get; set; } = string.Empty;
    public string NovelTitleSnapshot { get; set; } = string.Empty;
    public List<string> EpisodeIds { get; set; } = [];
    public int OrderIndex { get; set; }

    [JsonConverter(typeof(JsonStringEnumConverter<BatchQueueItemStatus>))]
    public BatchQueueItemStatus Status { get; set; } = BatchQueueItemStatus.Pending;

    public int CompletedEpisodeCount { get; set; }
    public int TotalEpisodeCount { get; set; }
    public int WarningCount { get; set; }
    public int ComfyUiDispatchedCount { get; set; }
    public string? CurrentEpisodeTitle { get; set; }

    [JsonConverter(typeof(JsonStringEnumConverter<BatchStage>))]
    public BatchStage CurrentStage { get; set; } = BatchStage.None;

    public string? ErrorMessage { get; set; }
    public DateTimeOffset EnqueuedAt { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset? CompletedAt { get; set; }
}

public sealed class BatchQueueState
{
    public int SchemaVersion { get; set; } = 1;
    public BatchExecutionOptions Options { get; set; } = new();
    public List<BatchQueueItem> Items { get; set; } = [];

    [JsonConverter(typeof(JsonStringEnumConverter<BatchRunStatus>))]
    public BatchRunStatus RunStatus { get; set; } = BatchRunStatus.Idle;

    public string? ActiveQueueItemId { get; set; }
    public string? LastGlobalError { get; set; }
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;
}

public sealed class MultiNovelBatchPreFlightReport
{
    public bool CanStart => !BlockingIssues.Any() && EligibleNovelCount > 0;
    public int EligibleNovelCount { get; init; }
    public int TotalEligibleEpisodeCount { get; init; }
    public List<string> BlockingIssues { get; init; } = [];
    public List<string> Warnings { get; init; } = [];
}
