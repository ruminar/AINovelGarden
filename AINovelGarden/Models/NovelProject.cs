using System.Text.Json.Serialization;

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
    public string ChapterLabel => $"第{EffectiveChapterNumber}章";

    [JsonIgnore]
    public string DisplayTitle => string.IsNullOrWhiteSpace(Title) ? ChapterLabel : Title;
}

public sealed class CharacterProfile
{
    public string Id { get; set; } = $"char-{Guid.NewGuid().ToString("N")[..8]}";
    public string Name { get; set; } = string.Empty;
    public string Reading { get; set; } = string.Empty;
    public string Role { get; set; } = string.Empty;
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
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? "(無名の人物)" : Name;
}

public sealed class CharacterRelationship
{
    public string Id { get; set; } = $"rel-{Guid.NewGuid().ToString("N")[..8]}";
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

    [JsonConverter(typeof(JsonStringEnumConverter<LoreCategory>))]
    public LoreCategory Category { get; set; } = LoreCategory.Location;

    public string Summary { get; set; } = string.Empty;
    public string Details { get; set; } = string.Empty;

    [JsonIgnore]
    public string CategoryDisplayName => Category switch
    {
        LoreCategory.Location => "地名・地理",
        LoreCategory.Facility => "施設・建物",
        LoreCategory.Organization => "組織・勢力",
        LoreCategory.MagicOrSystem => "魔法・法則・技術",
        LoreCategory.Item => "道具・遺物",
        LoreCategory.CultureOrHistory => "歴史・文化・風習",
        _ => "その他"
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
        ForeshadowingStatus.Unresolved => "未回収",
        ForeshadowingStatus.Hinted => "進展中",
        ForeshadowingStatus.Resolved => "回収済み",
        _ => "未回収"
    };
}

public sealed class TimelineEvent
{
    public string Id { get; set; } = $"ev-{Guid.NewGuid().ToString("N")[..8]}";
    public string EpisodeLabel { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string CharacterChanges { get; set; } = string.Empty;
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
    public string RoleLabel => IsAssistant ? "🤖 AI相談パートナー" : "✍ あなた";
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
    public string DisplayTitle => string.IsNullOrWhiteSpace(Title) ? "(無題の作品)" : Title;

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
