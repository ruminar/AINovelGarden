using System.Text.Json.Serialization;
using AINovelGarden.Services;

namespace AINovelGarden.Models;

public enum LoreCategory
{
    Location,
    Facility,
    Organization,
    MagicOrSystem,
    Item,
    CultureOrHistory,
    Other
}

public enum ForeshadowingStatus
{
    Unresolved,
    Hinted,
    Resolved
}

public sealed class NovelChapter
{
    public string Id { get; set; } = $"ch-{Guid.NewGuid().ToString("N")[..8]}";
    public int Order { get; set; }
    public int? ChapterNumber { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Summary { get; set; } = string.Empty;

    [JsonIgnore]
    public int EffectiveChapterNumber => ChapterNumber ?? (Order + 1);

    [JsonIgnore]
    public string ChapterLabel => LocalizationService.Instance.Format("Common.ChapterNumberLabel", EffectiveChapterNumber);

    [JsonIgnore]
    public string DisplayTitle => string.IsNullOrWhiteSpace(Title) ? ChapterLabel : Title;
}

public sealed class CharacterProfile
{
    public string Id { get; set; } = $"char-{Guid.NewGuid().ToString("N")[..8]}";
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Optional management label to distinguish multiple cards with the same in-story Name
    /// (e.g., "入学当初", "修行後", "魔法大会編", "終盤"). Does not affect the in-story Name.
    /// </summary>
    public string ManagementLabel { get; set; } = string.Empty;

    /// <summary>
    /// Whether this character card is active for AI Story Bible context.
    /// Defaults to true so all existing and newly created cards remain enabled.
    /// </summary>
    public bool IsEnabled { get; set; } = true;

    public string Reading { get; set; } = string.Empty;
    public string Role { get; set; } = string.Empty;
    public string AgeOrGeneration { get; set; } = string.Empty;
    public string Gender { get; set; } = string.Empty;
    public string Species { get; set; } = string.Empty;
    public string Appearance { get; set; } = string.Empty;
    public string Personality { get; set; } = string.Empty;
    public string SpeechStyle { get; set; } = string.Empty;
    public string Abilities { get; set; } = string.Empty;
    public string CurrentStatusAndChanges { get; set; } = string.Empty;

    /// <summary>
    /// Reference asset IDs (character sheets, portraits) linked to this character.
    /// </summary>
    public List<string> ReferenceAssetIds { get; set; } = [];

    [JsonIgnore]
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? LocalizationService.Instance.Get("Common.UnnamedCharacter") : Name;

    [JsonIgnore]
    public string ScopeDisplayName => string.IsNullOrWhiteSpace(ManagementLabel)
        ? DisplayName
        : $"{DisplayName} [{ManagementLabel.Trim()}]";
}

public sealed class CharacterProfileCompletionRequest
{
    public required NovelProject Novel { get; set; }
    public required CharacterProfile TargetCharacter { get; set; }
    public string? ConsultationContextSummary { get; set; }
}

public sealed class CharacterProfileCompletionResult
{
    public string Reading { get; set; } = string.Empty;
    public string Role { get; set; } = string.Empty;
    public string AgeOrGeneration { get; set; } = string.Empty;
    public string Gender { get; set; } = string.Empty;
    public string Species { get; set; } = string.Empty;
    public string Appearance { get; set; } = string.Empty;
    public string Personality { get; set; } = string.Empty;
    public string SpeechStyle { get; set; } = string.Empty;
    public string Abilities { get; set; } = string.Empty;
    public string CurrentStatusAndChanges { get; set; } = string.Empty;
}

public sealed class CharacterSheetGenerationOptions
{
    public string Prompt { get; set; } = string.Empty;
    public string AdditionalInstruction { get; set; } = string.Empty;
    public bool AppendAdditionalToAppearance { get; set; }
    public bool UseLinkedReferenceAssets { get; set; } = true;
    public string AspectRatio { get; set; } = "16:9";
}

public sealed class CharacterRelationship
{
    public string Id { get; set; } = $"rel-{Guid.NewGuid().ToString("N")[..8]}";
    public bool IsEnabled { get; set; } = true;
    public string FromCharacterName { get; set; } = string.Empty;
    public string ToCharacterName { get; set; } = string.Empty;
    public string RelationType { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;

    [JsonIgnore]
    public string SummaryLine => $"{FromCharacterName} ⇔ {ToCharacterName}（{RelationType}）";
}

public sealed class LoreEntry
{
    public string Id { get; set; } = $"lore-{Guid.NewGuid().ToString("N")[..8]}";
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Optional management label to distinguish multiple lore cards with the same in-story Name
    /// (e.g., "崩壊前", "再建後", "初期設定", "終盤"). Does not affect the in-story Name.
    /// </summary>
    public string ManagementLabel { get; set; } = string.Empty;

    /// <summary>
    /// Whether this lore card is active for AI Story Bible context.
    /// Defaults to true so all existing and newly created cards remain enabled.
    /// </summary>
    public bool IsEnabled { get; set; } = true;

    [JsonConverter(typeof(JsonStringEnumConverter<LoreCategory>))]
    public LoreCategory Category { get; set; } = LoreCategory.Location;

    public string Summary { get; set; } = string.Empty;
    public string Details { get; set; } = string.Empty;

    [JsonIgnore]
    public string ScopeDisplayName => string.IsNullOrWhiteSpace(ManagementLabel)
        ? Name
        : $"{Name} [{ManagementLabel.Trim()}]";

    [JsonIgnore]
    public string CategoryDisplayName => Category switch
    {
        LoreCategory.Location => LocalizationService.Instance.Get("Enum.LoreCategory.Location"),
        LoreCategory.Facility => LocalizationService.Instance.Get("Enum.LoreCategory.Facility"),
        LoreCategory.Organization => LocalizationService.Instance.Get("Enum.LoreCategory.Organization"),
        LoreCategory.MagicOrSystem => LocalizationService.Instance.Get("Enum.LoreCategory.MagicOrSystem"),
        LoreCategory.Item => LocalizationService.Instance.Get("Enum.LoreCategory.Item"),
        LoreCategory.CultureOrHistory => LocalizationService.Instance.Get("Enum.LoreCategory.CultureOrHistory"),
        _ => LocalizationService.Instance.Get("Enum.LoreCategory.Other")
    };
}

public sealed class ForeshadowingEntry
{
    public string Id { get; set; } = $"fsh-{Guid.NewGuid().ToString("N")[..8]}";
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string PlantedInEpisode { get; set; } = string.Empty;

    [JsonConverter(typeof(JsonStringEnumConverter<ForeshadowingStatus>))]
    public ForeshadowingStatus Status { get; set; } = ForeshadowingStatus.Unresolved;

    public string ResolutionNotes { get; set; } = string.Empty;

    [JsonIgnore]
    public string StatusDisplayName => Status switch
    {
        ForeshadowingStatus.Unresolved => LocalizationService.Instance.Get("Enum.Foreshadowing.Unresolved"),
        ForeshadowingStatus.Hinted => LocalizationService.Instance.Get("Enum.Foreshadowing.Hinted"),
        ForeshadowingStatus.Resolved => LocalizationService.Instance.Get("Enum.Foreshadowing.Resolved"),
        _ => LocalizationService.Instance.Get("Enum.Foreshadowing.Unresolved")
    };
}

public sealed class TimelineEvent
{
    public string Id { get; set; } = $"ev-{Guid.NewGuid().ToString("N")[..8]}";
    public bool IsEnabled { get; set; } = true;
    public string EpisodeLabel { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string CharacterChanges { get; set; } = string.Empty;

    [JsonIgnore]
    public string DisplayLabel => string.IsNullOrWhiteSpace(EpisodeLabel)
        ? Title
        : string.IsNullOrWhiteSpace(Title) ? EpisodeLabel : $"[{EpisodeLabel}] {Title}";
}

public sealed class ConsultationMessage
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public string Role { get; set; } = "user"; // "user" or "assistant"
    public string Content { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;

    [JsonIgnore]
    public bool IsAssistant => string.Equals(Role, "assistant", StringComparison.OrdinalIgnoreCase);

    [JsonIgnore]
    public string RoleLabel => IsAssistant
        ? $"🤖 {LocalizationService.Instance.Get("Writing.Consult.RoleAi")}"
        : $"✍ {LocalizationService.Instance.Get("Writing.Consult.RoleUser")}";
}

public sealed class StoryBible
{
    public string WorldSetting { get; set; } = string.Empty;
    public string StyleGuide { get; set; } = string.Empty;
    public string ArtStyleHint { get; set; } = string.Empty;
    public List<CharacterProfile> Characters { get; set; } = [];
    public List<CharacterRelationship> Relationships { get; set; } = [];
    public List<LoreEntry> LoreEntries { get; set; } = [];
    public List<TimelineEvent> TimelineEvents { get; set; } = [];
    public List<ForeshadowingEntry> Foreshadowings { get; set; } = [];
    public DateTimeOffset LastUpdatedAt { get; set; } = DateTimeOffset.Now;
}

public sealed class NovelProject
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string FolderName { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Author { get; set; } = string.Empty;
    public string Genre { get; set; } = string.Empty;
    public string Synopsis { get; set; } = string.Empty;
    public List<NovelChapter> Chapters { get; set; } = [];
    public StoryBible Bible { get; set; } = new();
    public List<string> DefaultReferenceAssetIds { get; set; } = [];
    public List<ConsultationMessage> ConsultationHistory { get; set; } = [];
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;

    [JsonIgnore]
    public string DisplayTitle => string.IsNullOrWhiteSpace(Title) ? LocalizationService.Instance.Get("Common.UntitledNovel") : Title;

    /// <summary>
    /// Creates an in-memory virtual NovelProject context for standalone (unassigned) episodes
    /// so AI writing, illustration generation, preview, and export work cleanly without creating a novel on disk.
    /// </summary>
    public static NovelProject CreateStandaloneContext(NovelEpisode episode, AppSettings? settings = null) =>
        new()
        {
            Id = string.Empty,
            FolderName = string.Empty,
            Title = episode.DisplayTitle,
            Chapters = [],
            Bible = new StoryBible
            {
                StyleGuide = settings?.DefaultNovelStyle ?? string.Empty,
                ArtStyleHint = settings?.DefaultArtStyleHint ?? string.Empty
            }
        };
}
