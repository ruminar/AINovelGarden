using System.Text.Json.Serialization;
using AINovelGarden.Services;

namespace AINovelGarden.Models;

public enum IllustrationStatus
{
    Proposed,
    Approved,
    Queued,
    Generating,
    Generated,
    Error
}

public sealed class IllustrationVersion
{
    public string VersionId { get; set; } = Guid.NewGuid().ToString("N")[..8];

    /// <summary>
    /// Path relative to the episode folder (e.g., "images/ill-01_v1.png").
    /// </summary>
    public string RelativeImagePath { get; set; } = string.Empty;

    public string PromptUsed { get; set; } = string.Empty;
    public string Source { get; set; } = "Nano Banana";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
}

public sealed class IllustrationSlot
{
    public string Id { get; set; } = $"ill-{Guid.NewGuid().ToString("N")[..6]}";
    public int Order { get; set; }
    public string Title { get; set; } = string.Empty;

    /// <summary>
    /// Human-readable description of where this illustration is inserted in the episode.
    /// </summary>
    public string PlacementDescription { get; set; } = string.Empty;

    /// <summary>
    /// Visual storytelling purpose / mood of this scene illustration.
    /// </summary>
    public string Purpose { get; set; } = string.Empty;

    /// <summary>
    /// Drawing prompt reviewed/edited/approved by the writer before Nano Banana generation.
    /// </summary>
    public string Prompt { get; set; } = string.Empty;

    /// <summary>
    /// Independent English prompt for ComfyUI (WorkflowDispatcher).
    /// Quality tags / style boilerplate are managed by the ComfyUI workflow itself.
    /// </summary>
    public string ComfyUiPrompt { get; set; } = string.Empty;

    /// <summary>
    /// Sanitized title-based filename prefix sent in the most recent ComfyUI dispatch
    /// so generated images (e.g. "&lt;filename&gt;_0001.jpg") remain detectable even if Title is edited later.
    /// </summary>
    public string? ComfyUiDispatchedFilename { get; set; }

    public DateTimeOffset? ComfyUiLastDispatchedAt { get; set; }
    public int ComfyUiDispatchTotalCount { get; set; }

    public string Caption { get; set; } = string.Empty;
    public string AspectRatio { get; set; } = "16:9";
    public bool IsCoverOrFrontispiece { get; set; }
    public List<string> ReferenceAssetIds { get; set; } = [];

    [JsonConverter(typeof(JsonStringEnumConverter<IllustrationStatus>))]
    public IllustrationStatus Status { get; set; } = IllustrationStatus.Proposed;

    /// <summary>
    /// Currently selected image path relative to the episode folder (e.g., "images/ill-01_v2.png").
    /// </summary>
    public string? SelectedImageRelativePath { get; set; }

    public List<IllustrationVersion> Versions { get; set; } = [];
    public DateTimeOffset? ApprovedAt { get; set; }
    public string? LastError { get; set; }

    /// <summary>
    /// Indicates whether {{ILLUSTRATION:Id}} has been inserted into the episode manuscript body.
    /// Defaults to true for backwards compatibility with slots created prior to 0.1.5.
    /// Batch-proposed unapproved slots set this to false and store PendingInsertAfterLine
    /// so body offsets remain unchanged for proofreading checks until approval.
    /// </summary>
    public bool IsMarkerInserted { get; set; } = true;

    /// <summary>
    /// Deferred anchor excerpt used to insert {{ILLUSTRATION:Id}} into BodyText when approved.
    /// </summary>
    public string? PendingInsertAfterLine { get; set; }

    [JsonIgnore]
    public string MarkerToken => $"{{{{ILLUSTRATION:{Id}}}}}";

    [JsonIgnore]
    public bool IsApproved => Status is IllustrationStatus.Approved or IllustrationStatus.Queued or IllustrationStatus.Generating or IllustrationStatus.Generated || ApprovedAt.HasValue;

    [JsonIgnore]
    public bool HasImage => !string.IsNullOrWhiteSpace(SelectedImageRelativePath);

    [JsonIgnore]
    public string StatusDisplayName => Status switch
    {
        IllustrationStatus.Proposed => LocalizationService.Instance.Get("Enum.IllustrationStatus.Proposed"),
        IllustrationStatus.Approved => LocalizationService.Instance.Get("Enum.IllustrationStatus.Approved"),
        IllustrationStatus.Queued => LocalizationService.Instance.Get("Enum.IllustrationStatus.Queued"),
        IllustrationStatus.Generating => LocalizationService.Instance.Get("Enum.IllustrationStatus.Generating"),
        IllustrationStatus.Generated => LocalizationService.Instance.Get("Enum.IllustrationStatus.Generated"),
        IllustrationStatus.Error => LocalizationService.Instance.Get("Enum.IllustrationStatus.Error"),
        _ => LocalizationService.Instance.Get("Enum.IllustrationStatus.Unknown")
    };
}
