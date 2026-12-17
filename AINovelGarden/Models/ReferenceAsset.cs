using System.Text.Json.Serialization;
using AINovelGarden.Services;

namespace AINovelGarden.Models;

public enum ReferenceAssetCategory
{
    CharacterSheet,
    Background,
    ArtStyle,
    Item,
    Other
}

public sealed class ReferenceAsset
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public string Name { get; set; } = string.Empty;

    [JsonConverter(typeof(JsonStringEnumConverter<ReferenceAssetCategory>))]
    public ReferenceAssetCategory Category { get; set; } = ReferenceAssetCategory.CharacterSheet;

    /// <summary>
    /// Path relative to the portable data directory (e.g., "assets/images/ref_abc123.png").
    /// </summary>
    public string RelativeImagePath { get; set; } = string.Empty;

    public string Description { get; set; } = string.Empty;

    /// <summary>
    /// Visual traits / drawing cues passed alongside the reference image to Nano Banana.
    /// </summary>
    public string PromptHint { get; set; } = string.Empty;

    public List<string> Tags { get; set; } = [];

    /// <summary>
    /// Optional novel link. Empty means globally reusable across all novels.
    /// </summary>
    public string? NovelId { get; set; }

    /// <summary>
    /// Optional character link inside the novel.
    /// </summary>
    public string? CharacterId { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;

    [JsonIgnore]
    public string CategoryDisplayName => Category switch
    {
        ReferenceAssetCategory.CharacterSheet => LocalizationService.Instance.Get("Enum.AssetCategory.CharacterSheet"),
        ReferenceAssetCategory.Background => LocalizationService.Instance.Get("Enum.AssetCategory.Background"),
        ReferenceAssetCategory.ArtStyle => LocalizationService.Instance.Get("Enum.AssetCategory.ArtStyle"),
        ReferenceAssetCategory.Item => LocalizationService.Instance.Get("Enum.AssetCategory.Item"),
        _ => LocalizationService.Instance.Get("Enum.AssetCategory.Other")
    };

    [JsonIgnore]
    public string TagsText
    {
        get => string.Join(", ", Tags);
        set => Tags = value
            .Split([',', '、', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
