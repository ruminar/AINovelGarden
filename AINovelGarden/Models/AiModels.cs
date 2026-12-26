using System.Text.Json.Serialization;
using AINovelGarden.Services;

namespace AINovelGarden.Models;

public enum ConsistencySeverity
{
    Low,
    Medium,
    High
}

public enum ExportFormatKind
{
    PlainTextUtf8,
    MarkdownWithImages,
    AozoraBunkoWithImages,
    HtmlWithImages
}

public sealed class EpisodeDraftRequest
{
    public required NovelProject Novel { get; set; }
    public NovelChapter? Chapter { get; set; }
    public int EpisodeNumber { get; set; } = 1;
    public string EpisodeTitleHint { get; set; } = string.Empty;
    public string OutlineMemo { get; set; } = string.Empty;
    public int TargetWordCount { get; set; } = 3000;
    public List<NovelEpisode> PreviousEpisodes { get; set; } = [];

    /// <summary>
    /// Optional pre-assembled Story Bible + past context override (used by batch writing for strict token budgeting).
    /// </summary>
    public string? OverrideBibleContext { get; set; }

    /// <summary>
    /// Optional extra rules appended to the outline section (e.g., anti-spoiler boundaries in batch writing).
    /// </summary>
    public string? AdditionalPromptGuidance { get; set; }
}

public sealed class EpisodeDraftResult
{
    public string Title { get; set; } = string.Empty;
    public string BodyText { get; set; } = string.Empty;
    public string Summary { get; set; } = string.Empty;
    public string KeyEventsAndChanges { get; set; } = string.Empty;
    public List<SettingCandidate> NewSettingCandidates { get; set; } = [];
    public string RawResponse { get; set; } = string.Empty;
}

public sealed class EpisodeContinueRequest
{
    public required NovelProject Novel { get; set; }
    public required NovelEpisode Episode { get; set; }
    public NovelChapter? Chapter { get; set; }
    public string ContinuationGuidance { get; set; } = string.Empty;
    public int AdditionalWordCount { get; set; } = 1500;
    public List<NovelEpisode> PreviousEpisodes { get; set; } = [];
}

public sealed class EpisodeContinueResult
{
    public string ContinuationText { get; set; } = string.Empty;
    public string Notes { get; set; } = string.Empty;
}

public sealed class EpisodeRevisionRequest
{
    public required NovelProject Novel { get; set; }
    public required NovelEpisode Episode { get; set; }
    public string? SelectedExcerpt { get; set; }
    public string RevisionInstruction { get; set; } = string.Empty;
    public List<NovelEpisode> PreviousEpisodes { get; set; } = [];
}

public sealed class EpisodeRevisionResult
{
    public string Title { get; set; } = string.Empty;
    public string RevisedText { get; set; } = string.Empty;
    public bool IsPartialReplacement { get; set; }
    public string ChangeNotes { get; set; } = string.Empty;
}

public sealed class ConsultationRequest
{
    public required NovelProject Novel { get; set; }
    public NovelEpisode? CurrentEpisode { get; set; }
    public List<NovelEpisode> AllEpisodes { get; set; } = [];
    public required string UserMessage { get; set; }
}

public sealed class ConsultationResult
{
    public string Reply { get; set; } = string.Empty;
    public string SuggestedOutlineSnippet { get; set; } = string.Empty;
}

public sealed class EpisodeAnalysisResult
{
    public string Summary { get; set; } = string.Empty;
    public string KeyEventsAndChanges { get; set; } = string.Empty;
    public List<SettingCandidate> Candidates { get; set; } = [];
}

public sealed class ConsistencyIssue
{
    public string EpisodeId { get; set; } = string.Empty;
    public string EpisodeLabel { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;

    [JsonConverter(typeof(JsonStringEnumConverter<ConsistencySeverity>))]
    public ConsistencySeverity Severity { get; set; } = ConsistencySeverity.Medium;

    public string Excerpt { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string Suggestion { get; set; } = string.Empty;

    [JsonIgnore]
    public string SeverityDisplayName => Severity switch
    {
        ConsistencySeverity.High => LocalizationService.Instance.Get("Enum.ConsistencySeverity.High"),
        ConsistencySeverity.Medium => LocalizationService.Instance.Get("Enum.ConsistencySeverity.Medium"),
        _ => LocalizationService.Instance.Get("Enum.ConsistencySeverity.Low")
    };
}

public sealed class ConsistencyCheckResult
{
    public string Summary { get; set; } = string.Empty;
    public List<ConsistencyIssue> Issues { get; set; } = [];
}

public enum RedundancyCategory
{
    Appearance,
    Scenery,
    Psychology,
    Exposition,
    MeaningOrPlot,
    ExcessiveModifier,
    ForeignCharacter,
    GarbledText,
    Typo,
    Grammar,
    UnnaturalExpression,
    Other
}

public sealed class RedundancyCheckRequest
{
    public required NovelProject Novel { get; set; }
    public required NovelEpisode CurrentEpisode { get; set; }
    public List<NovelEpisode> RecentPreviousEpisodes { get; set; } = [];
}

public sealed class RedundancySuggestion
{
    public string Id { get; set; } = $"red-{Guid.NewGuid().ToString("N")[..8]}";

    [JsonConverter(typeof(JsonStringEnumConverter<RedundancyCategory>))]
    public RedundancyCategory Category { get; set; } = RedundancyCategory.Other;

    public string BeforeText { get; set; } = string.Empty;
    public string AfterText { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
    public string ReferenceNote { get; set; } = string.Empty;

    [JsonIgnore]
    public bool IsDeletion => string.IsNullOrEmpty(AfterText);

    [JsonIgnore]
    public string CategoryDisplayName => Category switch
    {
        RedundancyCategory.Appearance => LocalizationService.Instance.Get("Enum.RedundancyCategory.Appearance"),
        RedundancyCategory.Scenery => LocalizationService.Instance.Get("Enum.RedundancyCategory.Scenery"),
        RedundancyCategory.Psychology => LocalizationService.Instance.Get("Enum.RedundancyCategory.Psychology"),
        RedundancyCategory.Exposition => LocalizationService.Instance.Get("Enum.RedundancyCategory.Exposition"),
        RedundancyCategory.MeaningOrPlot => LocalizationService.Instance.Get("Enum.RedundancyCategory.MeaningOrPlot"),
        RedundancyCategory.ExcessiveModifier => LocalizationService.Instance.Get("Enum.RedundancyCategory.ExcessiveModifier"),
        RedundancyCategory.ForeignCharacter => LocalizationService.Instance.Get("Enum.RedundancyCategory.ForeignCharacter"),
        RedundancyCategory.GarbledText => LocalizationService.Instance.Get("Enum.RedundancyCategory.GarbledText"),
        RedundancyCategory.Typo => LocalizationService.Instance.Get("Enum.RedundancyCategory.Typo"),
        RedundancyCategory.Grammar => LocalizationService.Instance.Get("Enum.RedundancyCategory.Grammar"),
        RedundancyCategory.UnnaturalExpression => LocalizationService.Instance.Get("Enum.RedundancyCategory.UnnaturalExpression"),
        _ => LocalizationService.Instance.Get("Enum.RedundancyCategory.Other")
    };

    [JsonIgnore]
    public string AfterDisplayText => IsDeletion
        ? LocalizationService.Instance.Get("Writing.Redundancy.DeletionPlaceholder")
        : AfterText;
}

public sealed class RedundancyCheckResult
{
    public string Summary { get; set; } = string.Empty;
    public List<RedundancySuggestion> Suggestions { get; set; } = [];

    [JsonIgnore]
    public string CheckedBodySnapshot { get; set; } = string.Empty;
}

public sealed class IllustrationProposalItem
{
    public string Title { get; set; } = string.Empty;
    public string PlacementDescription { get; set; } = string.Empty;
    public string InsertAfterLine { get; set; } = string.Empty;
    public string Purpose { get; set; } = string.Empty;
    public string Prompt { get; set; } = string.Empty;
    public string ComfyUiPrompt { get; set; } = string.Empty;
    public string Caption { get; set; } = string.Empty;
    public string AspectRatio { get; set; } = "16:9";
    public bool IsCoverOrFrontispiece { get; set; }
    public List<string> SuggestedReferenceAssetNames { get; set; } = [];
}

public sealed class IllustrationProposalResult
{
    public List<IllustrationProposalItem> Proposals { get; set; } = [];
    public string RawResponse { get; set; } = string.Empty;
}

public sealed class IllustrationGenerationRequest
{
    public required IllustrationSlot Slot { get; set; }
    public required string EpisodeFolderAbsolutePath { get; set; }
    public string ArtStyleHint { get; set; } = string.Empty;
    public List<ResolvedReferenceAsset> ReferenceAssets { get; set; } = [];
}

public sealed class ResolvedReferenceAsset
{
    public required ReferenceAsset Asset { get; set; }
    public required string AbsoluteImagePath { get; set; }
}

public sealed class IllustrationGenerationResult
{
    public bool Success { get; set; }
    public string? RelativeImagePath { get; set; }
    public string? AbsoluteImagePath { get; set; }
    public string SourceLabel { get; set; } = "Nano Banana";
    public string? Message { get; set; }
    public string? ErrorDetail { get; set; }
}

public sealed class CliDiagnosticResult
{
    public bool IsAvailable { get; set; }
    public bool IsAuthenticated { get; set; }
    public string ResolvedExecutable { get; set; } = string.Empty;
    public string VersionInfo { get; set; } = string.Empty;
    public string UsageSummary { get; set; } = string.Empty;
    public List<string> AvailableModels { get; set; } = [];
    public string Message { get; set; } = string.Empty;
}

public sealed record PreviewNavigationTarget(
    string BaseDirectory,
    string PreviewHtmlPath,
    long VersionTicks);

public sealed record ExportOutputResult(
    ExportFormatKind Format,
    string OutputDirectory,
    string MainFilePath,
    int CopiedImageCount);
