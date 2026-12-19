using System.Text.Json.Serialization;
using AINovelGarden.Services;

namespace AINovelGarden.Models;

public enum EpisodeStatus
{
    Idea,
    Drafting,
    Revising,
    Completed
}

public enum SettingCandidateKind
{
    Character,
    Relationship,
    Lore,
    Foreshadowing,
    TimelineEvent
}

public sealed class SettingCandidate
{
    public string Id { get; set; } = $"cand-{Guid.NewGuid().ToString("N")[..8]}";

    [JsonConverter(typeof(JsonStringEnumConverter<SettingCandidateKind>))]
    public SettingCandidateKind Kind { get; set; } = SettingCandidateKind.Lore;

    public string Name { get; set; } = string.Empty;
    public string SubCategory { get; set; } = string.Empty;
    public string Summary { get; set; } = string.Empty;
    public string Details { get; set; } = string.Empty;
    public string ExtraField1 { get; set; } = string.Empty; // e.g., Appearance / ToCharacter / PlantedInEpisode
    public string ExtraField2 { get; set; } = string.Empty; // e.g., Personality / RelationType / CharacterChanges
    public string ExtraField3 { get; set; } = string.Empty; // e.g., SpeechStyle
    public string ExtraField4 { get; set; } = string.Empty; // e.g., Abilities
    public string SourceEpisodeTitle { get; set; } = string.Empty;
    public bool IsAdopted { get; set; }
    public bool IsDismissed { get; set; }

    [JsonIgnore]
    public string KindDisplayName => Kind switch
    {
        SettingCandidateKind.Character => LocalizationService.Instance.Get("Enum.CandidateKind.Character"),
        SettingCandidateKind.Relationship => LocalizationService.Instance.Get("Enum.CandidateKind.Relationship"),
        SettingCandidateKind.Lore => LocalizationService.Instance.Get("Enum.CandidateKind.Lore"),
        SettingCandidateKind.Foreshadowing => LocalizationService.Instance.Get("Enum.CandidateKind.Foreshadowing"),
        SettingCandidateKind.TimelineEvent => LocalizationService.Instance.Get("Enum.CandidateKind.TimelineEvent"),
        _ => LocalizationService.Instance.Get("Enum.CandidateKind.Default")
    };
}

public sealed class NovelEpisode
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string NovelId { get; set; } = string.Empty;
    public string ChapterId { get; set; } = string.Empty;
    public string FolderName { get; set; } = string.Empty;
    public int EpisodeNumber { get; set; } = 1;

    /// <summary>
    /// Structural display order within the chapter (or uncategorized/standalone group),
    /// managed independently from EpisodeNumber so drag-and-drop reordering does not alter episode numbers.
    /// </summary>
    public int? SortOrder { get; set; }

    public string Title { get; set; } = string.Empty;

    /// <summary>
    /// Rough plot points / scene outline provided by the writer before or during AI drafting.
    /// </summary>
    public string OutlineMemo { get; set; } = string.Empty;

    /// <summary>
    /// Novel manuscript text (UTF-8 plain prose with optional Aozora ruby and {{ILLUSTRATION:id}} markers).
    /// Also persisted directly as body.txt inside the episode folder so it is usable without the app.
    /// </summary>
    [JsonIgnore]
    public string BodyText { get; set; } = string.Empty;

    /// <summary>
    /// Tracks whether body.txt has been loaded into BodyText (false when loaded in lazy metadata-only mode).
    /// </summary>
    [JsonIgnore]
    public bool IsBodyLoaded { get; set; } = true;

    /// <summary>
    /// Cached readable character count persisted in episode.json so episode lists display word counts
    /// without reading every episode's body.txt on startup.
    /// </summary>
    public int? CachedWordCount { get; set; }

    /// <summary>
    /// Episode synopsis carried forward into subsequent chapters.
    /// </summary>
    public string Summary { get; set; } = string.Empty;

    /// <summary>
    /// Key plot events, status changes, character growth, or clues revealed in this episode.
    /// </summary>
    public string KeyEventsAndChanges { get; set; } = string.Empty;

    public int TargetWordCount { get; set; } = 3000;

    [JsonConverter(typeof(JsonStringEnumConverter<EpisodeStatus>))]
    public EpisodeStatus Status { get; set; } = EpisodeStatus.Drafting;

    public List<IllustrationSlot> Illustrations { get; set; } = [];

    /// <summary>
    /// Newly invented characters, lore, relationships, or foreshadowing extracted by AI for user review.
    /// </summary>
    public List<SettingCandidate> ExtractedCandidates { get; set; } = [];

    /// <summary>
    /// Persisted latest redundancy & proofreading check result (optional, preserved across restarts).
    /// </summary>
    public PersistedRedundancyCheck? LastRedundancyCheck { get; set; }

    /// <summary>
    /// Persisted latest Story Bible consistency check result for this episode (optional, preserved across restarts).
    /// </summary>
    public PersistedConsistencyCheck? LastConsistencyCheck { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;

    [JsonIgnore]
    public bool IsStandalone => string.IsNullOrWhiteSpace(NovelId);

    [JsonIgnore]
    public bool IsUncategorized => !IsStandalone && string.IsNullOrWhiteSpace(ChapterId);

    [JsonIgnore]
    public string DisplayTitle => string.IsNullOrWhiteSpace(Title)
        ? LocalizationService.Instance.Format("Common.EpisodeUntitled", EpisodeNumber)
        : Title;

    [JsonIgnore]
    public string EpisodeLabel => LocalizationService.Instance.Format("Common.EpisodeNumberLabel", EpisodeNumber);

    [JsonIgnore]
    public string StatusDisplayName => Status switch
    {
        EpisodeStatus.Idea => LocalizationService.Instance.Get("Enum.EpisodeStatus.Idea"),
        EpisodeStatus.Drafting => LocalizationService.Instance.Get("Enum.EpisodeStatus.Drafting"),
        EpisodeStatus.Revising => LocalizationService.Instance.Get("Enum.EpisodeStatus.Revising"),
        EpisodeStatus.Completed => LocalizationService.Instance.Get("Enum.EpisodeStatus.Completed"),
        _ => LocalizationService.Instance.Get("Enum.EpisodeStatus.Drafting")
    };
}
