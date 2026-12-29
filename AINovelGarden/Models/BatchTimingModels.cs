using System.Text.Json.Serialization;

namespace AINovelGarden.Models;

/// <summary>
/// A single measured execution sample for one batch stage under a specific Ollama model.
/// </summary>
public sealed class BatchTimingSample
{
    public string ModelName { get; set; } = string.Empty;

    [JsonConverter(typeof(JsonStringEnumConverter<BatchStage>))]
    public BatchStage Stage { get; set; } = BatchStage.None;

    /// <summary>
    /// Measured wall-clock duration in seconds for this stage.
    /// </summary>
    public double DurationSeconds { get; set; }

    /// <summary>
    /// Target word count of the episode (primarily used to normalize DraftingBody speed).
    /// </summary>
    public int TargetWordCount { get; set; }

    /// <summary>
    /// Actual generated readable character count (primarily used to normalize DraftingBody speed).
    /// </summary>
    public int ActualWordCount { get; set; }

    /// <summary>
    /// Whether ComfyUI prompt generation was enabled during ProposingIllustrations.
    /// </summary>
    public bool IncludedComfyUiPrompt { get; set; }

    public DateTimeOffset RecordedAt { get; set; } = DateTimeOffset.Now;
}

/// <summary>
/// Persisted per-stage timing history stored at data/config/batch-timing-history.json.
/// </summary>
public sealed class BatchTimingHistory
{
    public int SchemaVersion { get; set; } = 1;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;
    public List<BatchTimingSample> Samples { get; set; } = [];
}

public enum BatchEstimateStatus
{
    /// <summary>No usable timing samples exist yet for the current model.</summary>
    NoData,

    /// <summary>Some enabled LLM stages have timing samples, while others do not yet.</summary>
    Partial,

    /// <summary>All enabled major LLM stages have at least one timing sample for the current model.</summary>
    Ready
}

/// <summary>
/// Per-novel breakdown displayed in the pre-execution confirmation dialog.
/// </summary>
public sealed class BatchNovelEstimateItem
{
    public int DisplayOrder { get; set; }
    public string NovelId { get; set; } = string.Empty;
    public string NovelTitle { get; set; } = string.Empty;
    public bool IsResumeItem { get; set; }
    public int TargetEpisodeCount { get; set; }
    public int SkippedExistingBodyCount { get; set; }
    public int TotalTargetWordCount { get; set; }
    public double? EstimatedSeconds { get; set; }
}

/// <summary>
/// Full pre-execution or live-remaining estimate for a multi-novel batch queue.
/// </summary>
public sealed class BatchExecutionEstimate
{
    public BatchEstimateStatus Status { get; set; } = BatchEstimateStatus.NoData;
    public string ModelName { get; set; } = string.Empty;
    public string OllamaBaseUrl { get; set; } = string.Empty;
    public string WritingLanguageCode { get; set; } = string.Empty;
    public BatchExecutionOptions Options { get; set; } = new();

    public int RunnableNovelCount { get; set; }
    public int RemainingEpisodeCount { get; set; }
    public int SkippedExistingBodyCount { get; set; }
    public int TotalTargetWordCount { get; set; }

    /// <summary>
    /// Total estimated remaining duration in seconds (null when Status == NoData).
    /// </summary>
    public double? EstimatedTotalSeconds { get; set; }

    /// <summary>
    /// Predicted local completion timestamp (null when Status == NoData).
    /// </summary>
    public DateTimeOffset? EstimatedCompletionAt { get; set; }

    /// <summary>
    /// Sample counts per stage for the active model (used for transparency / basis text).
    /// </summary>
    public Dictionary<BatchStage, int> StageSampleCounts { get; set; } = new();

    /// <summary>
    /// Enabled LLM stages that currently lack any recorded samples for this model.
    /// </summary>
    public List<BatchStage> MissingStages { get; set; } = [];

    /// <summary>
    /// Total recorded samples across all stages for the current model.
    /// </summary>
    public int TotalModelSampleCount { get; set; }

    /// <summary>
    /// Per-novel breakdown in queue execution order.
    /// </summary>
    public List<BatchNovelEstimateItem> Novels { get; set; } = [];
}
