using System.Collections.ObjectModel;
using AINovelGarden.Infrastructure;
using AINovelGarden.Models;
using AINovelGarden.Services;

namespace AINovelGarden.ViewModels;

public sealed class NovelItemViewModel : ObservableObject
{
    public NovelProject Model { get; }

    public NovelItemViewModel(NovelProject model)
    {
        Model = model;
    }

    public string Id => Model.Id;
    public string DisplayTitle => Model.DisplayTitle;
    public string Author => Model.Author;
    public string Genre => Model.Genre;
    public DateTimeOffset UpdatedAt => Model.UpdatedAt;

    public void NotifyChanged()
    {
        OnPropertyChanged(nameof(DisplayTitle));
        OnPropertyChanged(nameof(Author));
        OnPropertyChanged(nameof(Genre));
        OnPropertyChanged(nameof(UpdatedAt));
    }
}

public sealed class ChapterItemViewModel : ObservableObject
{
    public NovelChapter Model { get; }

    public ChapterItemViewModel(NovelChapter model)
    {
        Model = model;
    }

    public string Id => Model.Id;

    public int Order
    {
        get => Model.Order;
        set
        {
            if (Model.Order != value)
            {
                Model.Order = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(DisplayTitle));
            }
        }
    }

    public int ChapterNumber
    {
        get => Model.EffectiveChapterNumber;
        set
        {
            var clamped = Math.Max(1, value);
            if (Model.ChapterNumber != clamped)
            {
                Model.ChapterNumber = clamped;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ChapterLabel));
                OnPropertyChanged(nameof(DisplayTitle));
            }
        }
    }

    public string ChapterLabel => Model.ChapterLabel;

    public string Title
    {
        get => Model.Title;
        set
        {
            if (Model.Title != value)
            {
                Model.Title = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(DisplayTitle));
            }
        }
    }

    public void NotifyChanged()
    {
        OnPropertyChanged(nameof(Order));
        OnPropertyChanged(nameof(ChapterNumber));
        OnPropertyChanged(nameof(ChapterLabel));
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(DisplayTitle));
    }

    public string Summary
    {
        get => Model.Summary;
        set
        {
            if (Model.Summary != value)
            {
                Model.Summary = value;
                OnPropertyChanged();
            }
        }
    }

    public string DisplayTitle => Model.DisplayTitle;
}

public sealed class EpisodeItemViewModel : ObservableObject
{
    public NovelEpisode Model { get; }
    private string _chapterDisplayName;

    public EpisodeItemViewModel(NovelEpisode model, string chapterDisplayName)
    {
        Model = model;
        _chapterDisplayName = chapterDisplayName;
    }

    public string Id => Model.Id;
    public string ChapterId => Model.ChapterId;
    public int EpisodeNumber => Model.EpisodeNumber;
    public string EpisodeLabel => Model.EpisodeLabel;
    public string DisplayTitle => Model.DisplayTitle;
    public string StatusDisplayName => Model.StatusDisplayName;
    public void NotifyLanguageChanged() => OnPropertyChanged(nameof(StatusDisplayName));
    public DateTimeOffset UpdatedAt => Model.UpdatedAt;
    public string ChapterDisplayName => _chapterDisplayName;
    public int WordCount => Model.IsBodyLoaded
        ? NovelExportService.CountReadableChars(Model.BodyText)
        : (Model.CachedWordCount ?? 0);
    public string WordCountText => (Model.IsBodyLoaded || Model.CachedWordCount.HasValue)
        ? LocalizationService.Instance.Format("Common.WordCountShort", WordCount)
        : "—";
    public int GeneratedIllustrationCount => Model.Illustrations.Count(i => i.HasImage);
    public int TotalIllustrationCount => Model.Illustrations.Count;
    public string SummaryPreview => string.IsNullOrWhiteSpace(Model.Summary)
        ? LocalizationService.Instance.Get("Common.NoSynopsis")
        : Model.Summary;

    public void NotifyChanged(string? chapterDisplayName = null)
    {
        if (chapterDisplayName is not null)
        {
            _chapterDisplayName = chapterDisplayName;
            OnPropertyChanged(nameof(ChapterDisplayName));
        }

        OnPropertyChanged(nameof(ChapterId));
        OnPropertyChanged(nameof(EpisodeNumber));
        OnPropertyChanged(nameof(EpisodeLabel));
        OnPropertyChanged(nameof(DisplayTitle));
        OnPropertyChanged(nameof(StatusDisplayName));
        OnPropertyChanged(nameof(UpdatedAt));
        OnPropertyChanged(nameof(WordCount));
        OnPropertyChanged(nameof(WordCountText));
        OnPropertyChanged(nameof(GeneratedIllustrationCount));
        OnPropertyChanged(nameof(TotalIllustrationCount));
        OnPropertyChanged(nameof(SummaryPreview));
    }
}

public abstract class ReorderableBibleItemViewModel : ObservableObject
{
    private bool _isDropInsertBefore;
    public bool IsDropInsertBefore
    {
        get => _isDropInsertBefore;
        set => SetProperty(ref _isDropInsertBefore, value);
    }

    private bool _isDropInsertAfter;
    public bool IsDropInsertAfter
    {
        get => _isDropInsertAfter;
        set => SetProperty(ref _isDropInsertAfter, value);
    }

    public void ClearDropIndicators()
    {
        IsDropInsertBefore = false;
        IsDropInsertAfter = false;
    }
}

public sealed class CharacterItemViewModel : ReorderableBibleItemViewModel
{
    public CharacterProfile Model { get; }

    public CharacterItemViewModel(CharacterProfile model)
    {
        Model = model;
    }

    public string Id => Model.Id;

    public string Name
    {
        get => Model.Name;
        set
        {
            if (Model.Name != value)
            {
                Model.Name = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(DisplayName));
                OnPropertyChanged(nameof(ScopeDisplayName));
            }
        }
    }

    public string ManagementLabel
    {
        get => Model.ManagementLabel;
        set
        {
            var normalized = value ?? string.Empty;
            if (Model.ManagementLabel != normalized)
            {
                Model.ManagementLabel = normalized;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasManagementLabel));
                OnPropertyChanged(nameof(ScopeDisplayName));
            }
        }
    }

    public bool HasManagementLabel => !string.IsNullOrWhiteSpace(Model.ManagementLabel);

    public bool IsEnabled
    {
        get => Model.IsEnabled;
        set
        {
            if (Model.IsEnabled != value)
            {
                Model.IsEnabled = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsDisabled));
                OnPropertyChanged(nameof(CardOpacity));
            }
        }
    }

    public bool IsDisabled => !Model.IsEnabled;
    public double CardOpacity => Model.IsEnabled ? 1.0 : 0.52;

    public string Reading
    {
        get => Model.Reading;
        set { if (Model.Reading != value) { Model.Reading = value; OnPropertyChanged(); } }
    }

    public string Role
    {
        get => Model.Role;
        set { if (Model.Role != value) { Model.Role = value; OnPropertyChanged(); } }
    }

    public string AgeOrGeneration
    {
        get => Model.AgeOrGeneration;
        set { var v = value ?? string.Empty; if (Model.AgeOrGeneration != v) { Model.AgeOrGeneration = v; OnPropertyChanged(); } }
    }

    public string Gender
    {
        get => Model.Gender;
        set { var v = value ?? string.Empty; if (Model.Gender != v) { Model.Gender = v; OnPropertyChanged(); } }
    }

    public string Species
    {
        get => Model.Species;
        set { var v = value ?? string.Empty; if (Model.Species != v) { Model.Species = v; OnPropertyChanged(); } }
    }

    public string Appearance
    {
        get => Model.Appearance;
        set { if (Model.Appearance != value) { Model.Appearance = value; OnPropertyChanged(); } }
    }

    public string Personality
    {
        get => Model.Personality;
        set { if (Model.Personality != value) { Model.Personality = value; OnPropertyChanged(); } }
    }

    public string SpeechStyle
    {
        get => Model.SpeechStyle;
        set { if (Model.SpeechStyle != value) { Model.SpeechStyle = value; OnPropertyChanged(); } }
    }

    public string Abilities
    {
        get => Model.Abilities;
        set { if (Model.Abilities != value) { Model.Abilities = value; OnPropertyChanged(); } }
    }

    public string CurrentStatusAndChanges
    {
        get => Model.CurrentStatusAndChanges;
        set { if (Model.CurrentStatusAndChanges != value) { Model.CurrentStatusAndChanges = value; OnPropertyChanged(); } }
    }

    public string DisplayName => Model.DisplayName;
    public string ScopeDisplayName => Model.ScopeDisplayName;
    public int LinkedAssetCount => Model.ReferenceAssetIds.Count;

    public void RefreshAssetCount() => OnPropertyChanged(nameof(LinkedAssetCount));
    public void NotifyAllFieldsChanged()
    {
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(ScopeDisplayName));
        OnPropertyChanged(nameof(Reading));
        OnPropertyChanged(nameof(Role));
        OnPropertyChanged(nameof(AgeOrGeneration));
        OnPropertyChanged(nameof(Gender));
        OnPropertyChanged(nameof(Species));
        OnPropertyChanged(nameof(Appearance));
        OnPropertyChanged(nameof(Personality));
        OnPropertyChanged(nameof(SpeechStyle));
        OnPropertyChanged(nameof(Abilities));
        OnPropertyChanged(nameof(CurrentStatusAndChanges));
        OnPropertyChanged(nameof(LinkedAssetCount));
    }

    public void NotifyLanguageChanged()
    {
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(ScopeDisplayName));
    }
}

public sealed class RelationshipItemViewModel : ReorderableBibleItemViewModel
{
    public CharacterRelationship Model { get; }

    public RelationshipItemViewModel(CharacterRelationship model)
    {
        Model = model;
    }

    public string Id => Model.Id;

    public bool IsEnabled
    {
        get => Model.IsEnabled;
        set
        {
            if (Model.IsEnabled != value)
            {
                Model.IsEnabled = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsDisabled));
                OnPropertyChanged(nameof(CardOpacity));
            }
        }
    }

    public bool IsDisabled => !Model.IsEnabled;
    public double CardOpacity => Model.IsEnabled ? 1.0 : 0.52;

    public string FromCharacterName
    {
        get => Model.FromCharacterName;
        set { if (Model.FromCharacterName != value) { Model.FromCharacterName = value; OnPropertyChanged(); OnPropertyChanged(nameof(SummaryLine)); } }
    }

    public string ToCharacterName
    {
        get => Model.ToCharacterName;
        set { if (Model.ToCharacterName != value) { Model.ToCharacterName = value; OnPropertyChanged(); OnPropertyChanged(nameof(SummaryLine)); } }
    }

    public string RelationType
    {
        get => Model.RelationType;
        set { if (Model.RelationType != value) { Model.RelationType = value; OnPropertyChanged(); OnPropertyChanged(nameof(SummaryLine)); } }
    }

    public string Description
    {
        get => Model.Description;
        set { if (Model.Description != value) { Model.Description = value; OnPropertyChanged(); } }
    }

    public string SummaryLine => Model.SummaryLine;
}

public sealed class LoreItemViewModel : ReorderableBibleItemViewModel
{
    public LoreEntry Model { get; }

    public LoreItemViewModel(LoreEntry model)
    {
        Model = model;
    }

    public string Id => Model.Id;

    public string Name
    {
        get => Model.Name;
        set
        {
            if (Model.Name != value)
            {
                Model.Name = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(ScopeDisplayName));
            }
        }
    }

    public string ManagementLabel
    {
        get => Model.ManagementLabel;
        set
        {
            var normalized = value ?? string.Empty;
            if (Model.ManagementLabel != normalized)
            {
                Model.ManagementLabel = normalized;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasManagementLabel));
                OnPropertyChanged(nameof(ScopeDisplayName));
            }
        }
    }

    public bool HasManagementLabel => !string.IsNullOrWhiteSpace(Model.ManagementLabel);

    public bool IsEnabled
    {
        get => Model.IsEnabled;
        set
        {
            if (Model.IsEnabled != value)
            {
                Model.IsEnabled = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsDisabled));
                OnPropertyChanged(nameof(CardOpacity));
            }
        }
    }

    public bool IsDisabled => !Model.IsEnabled;
    public double CardOpacity => Model.IsEnabled ? 1.0 : 0.52;
    public string ScopeDisplayName => Model.ScopeDisplayName;

    public LoreCategory Category
    {
        get => Model.Category;
        set { if (Model.Category != value) { Model.Category = value; OnPropertyChanged(); OnPropertyChanged(nameof(CategoryDisplayName)); } }
    }

    public string Summary
    {
        get => Model.Summary;
        set { if (Model.Summary != value) { Model.Summary = value; OnPropertyChanged(); } }
    }

    public string Details
    {
        get => Model.Details;
        set { if (Model.Details != value) { Model.Details = value; OnPropertyChanged(); } }
    }

    public string CategoryDisplayName => Model.CategoryDisplayName;
    public void NotifyLanguageChanged() => OnPropertyChanged(nameof(CategoryDisplayName));
}

public sealed class ForeshadowingItemViewModel : ReorderableBibleItemViewModel
{
    public ForeshadowingEntry Model { get; }

    public ForeshadowingItemViewModel(ForeshadowingEntry model)
    {
        Model = model;
    }

    public string Title
    {
        get => Model.Title;
        set { if (Model.Title != value) { Model.Title = value; OnPropertyChanged(); } }
    }

    public string Description
    {
        get => Model.Description;
        set { if (Model.Description != value) { Model.Description = value; OnPropertyChanged(); } }
    }

    public string PlantedInEpisode
    {
        get => Model.PlantedInEpisode;
        set { if (Model.PlantedInEpisode != value) { Model.PlantedInEpisode = value; OnPropertyChanged(); } }
    }

    public ForeshadowingStatus Status
    {
        get => Model.Status;
        set { if (Model.Status != value) { Model.Status = value; OnPropertyChanged(); OnPropertyChanged(nameof(StatusDisplayName)); } }
    }

    public string ResolutionNotes
    {
        get => Model.ResolutionNotes;
        set { if (Model.ResolutionNotes != value) { Model.ResolutionNotes = value; OnPropertyChanged(); } }
    }

    public string StatusDisplayName => Model.StatusDisplayName;
    public void NotifyLanguageChanged() => OnPropertyChanged(nameof(StatusDisplayName));
}

public sealed class TimelineEventItemViewModel : ReorderableBibleItemViewModel
{
    public TimelineEvent Model { get; }

    public TimelineEventItemViewModel(TimelineEvent model)
    {
        Model = model;
    }

    public string Id => Model.Id;

    public bool IsEnabled
    {
        get => Model.IsEnabled;
        set
        {
            if (Model.IsEnabled != value)
            {
                Model.IsEnabled = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsDisabled));
                OnPropertyChanged(nameof(CardOpacity));
            }
        }
    }

    public bool IsDisabled => !Model.IsEnabled;
    public double CardOpacity => Model.IsEnabled ? 1.0 : 0.52;

    public string EpisodeLabel
    {
        get => Model.EpisodeLabel;
        set { if (Model.EpisodeLabel != value) { Model.EpisodeLabel = value; OnPropertyChanged(); OnPropertyChanged(nameof(DisplayLabel)); } }
    }

    public string Title
    {
        get => Model.Title;
        set { if (Model.Title != value) { Model.Title = value; OnPropertyChanged(); OnPropertyChanged(nameof(DisplayLabel)); } }
    }

    public string Description
    {
        get => Model.Description;
        set { if (Model.Description != value) { Model.Description = value; OnPropertyChanged(); } }
    }

    public string CharacterChanges
    {
        get => Model.CharacterChanges;
        set { if (Model.CharacterChanges != value) { Model.CharacterChanges = value; OnPropertyChanged(); } }
    }

    public string DisplayLabel => Model.DisplayLabel;
}

public sealed class CandidateItemViewModel : ObservableObject
{
    public SettingCandidate Model { get; }
    public NovelEpisode SourceEpisode { get; }

    public CandidateItemViewModel(SettingCandidate model, NovelEpisode sourceEpisode)
    {
        Model = model;
        SourceEpisode = sourceEpisode;
    }

    public string KindDisplayName => Model.KindDisplayName;
    public void NotifyLanguageChanged()
    {
        OnPropertyChanged(nameof(KindDisplayName));
        OnPropertyChanged(nameof(SourceEpisodeTitle));
    }
    public string Name => Model.Name;
    public string SubCategory => Model.SubCategory;
    public string Summary => Model.Summary;
    public string Details => Model.Details;
    public string SourceEpisodeTitle => string.IsNullOrWhiteSpace(Model.SourceEpisodeTitle) ? SourceEpisode.DisplayTitle : Model.SourceEpisodeTitle;
    public bool IsAdopted => Model.IsAdopted;
    public bool IsDismissed => Model.IsDismissed;

    public string ExtraSummary
    {
        get
        {
            var parts = new[] { Model.ExtraField1, Model.ExtraField2, Model.ExtraField3, Model.ExtraField4 }
                .Where(s => !string.IsNullOrWhiteSpace(s));
            return string.Join(" / ", parts);
        }
    }
}

public sealed class RedundancySuggestionViewModel : ObservableObject
{
    public RedundancySuggestion Model { get; }

    public RedundancySuggestionViewModel(RedundancySuggestion model)
    {
        Model = model;
    }

    public string Id => Model.Id;
    public RedundancyCategory Category => Model.Category;
    public string CategoryDisplayName => Model.CategoryDisplayName;
    public string BeforeText => Model.BeforeText;
    public string AfterText => Model.AfterText;
    public string AfterDisplayText => Model.AfterDisplayText;
    public bool IsDeletion => Model.IsDeletion;
    public string Reason => Model.Reason;
    public string ReferenceNote => Model.ReferenceNote;
    public bool HasReferenceNote => !string.IsNullOrWhiteSpace(Model.ReferenceNote);

    public void NotifyLanguageChanged()
    {
        OnPropertyChanged(nameof(CategoryDisplayName));
        OnPropertyChanged(nameof(AfterDisplayText));
    }
}

public sealed class ReferenceAssetViewModel : ObservableObject
{
    private readonly PortablePathService _paths;
    public ReferenceAsset Model { get; }

    public ReferenceAssetViewModel(ReferenceAsset model, PortablePathService paths)
    {
        Model = model;
        _paths = paths;
    }

    public string Id => Model.Id;

    public string Name
    {
        get => Model.Name;
        set { if (Model.Name != value) { Model.Name = value; OnPropertyChanged(); } }
    }

    public ReferenceAssetCategory Category
    {
        get => Model.Category;
        set { if (Model.Category != value) { Model.Category = value; OnPropertyChanged(); OnPropertyChanged(nameof(CategoryDisplayName)); } }
    }

    public string CategoryDisplayName => Model.CategoryDisplayName;

    public string Description
    {
        get => Model.Description;
        set { if (Model.Description != value) { Model.Description = value; OnPropertyChanged(); } }
    }

    public string PromptHint
    {
        get => Model.PromptHint;
        set { if (Model.PromptHint != value) { Model.PromptHint = value; OnPropertyChanged(); } }
    }

    public string TagsText
    {
        get => Model.TagsText;
        set { if (Model.TagsText != value) { Model.TagsText = value; OnPropertyChanged(); } }
    }

    public string? NovelId
    {
        get => Model.NovelId;
        set { if (Model.NovelId != value) { Model.NovelId = value; OnPropertyChanged(); OnPropertyChanged(nameof(ScopeLabel)); } }
    }

    public string? CharacterId
    {
        get => Model.CharacterId;
        set { if (Model.CharacterId != value) { Model.CharacterId = value; OnPropertyChanged(); OnPropertyChanged(nameof(ScopeLabel)); } }
    }

    public string ScopeLabel => string.IsNullOrWhiteSpace(Model.NovelId)
        ? LocalizationService.Instance.Get("Assets.ScopeGlobal")
        : string.IsNullOrWhiteSpace(Model.CharacterId)
            ? LocalizationService.Instance.Get("Assets.ScopeNovelOnly")
            : LocalizationService.Instance.Get("Assets.ScopeCharacter");

    public string AbsoluteImagePath => _paths.ResolveDataRelativePath(Model.RelativeImagePath);

    public void NotifyLanguageChanged()
    {
        OnPropertyChanged(nameof(CategoryDisplayName));
        OnPropertyChanged(nameof(ScopeLabel));
    }
}

public sealed class SelectableReferenceAssetViewModel : ObservableObject
{
    private bool _isSelected;
    private readonly Action<string, bool> _onToggled;

    public ReferenceAssetViewModel Asset { get; }

    public SelectableReferenceAssetViewModel(ReferenceAssetViewModel asset, bool isSelected, Action<string, bool> onToggled)
    {
        Asset = asset;
        _isSelected = isSelected;
        _onToggled = onToggled;
    }

    public string Id => Asset.Id;
    public string Name => Asset.Name;
    public string CategoryDisplayName => Asset.CategoryDisplayName;
    public string AbsoluteImagePath => Asset.AbsoluteImagePath;

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (SetProperty(ref _isSelected, value))
            {
                _onToggled(Asset.Id, value);
            }
        }
    }
}

public sealed class IllustrationVersionViewModel : ObservableObject
{
    public IllustrationVersion Model { get; }
    public string AbsoluteImagePath { get; }
    public int VersionNumber { get; }
    public bool IsCurrent { get; }

    public IllustrationVersionViewModel(IllustrationVersion model, string absoluteImagePath, int versionNumber, bool isCurrent)
    {
        Model = model;
        AbsoluteImagePath = absoluteImagePath;
        VersionNumber = versionNumber;
        IsCurrent = isCurrent;
    }

    public string Label => IsCurrent
        ? LocalizationService.Instance.Format("Illustrations.VersionCurrent", VersionNumber, Model.Source)
        : LocalizationService.Instance.Format("Illustrations.VersionItem", VersionNumber, Model.Source);
    public string TimestampText => Model.CreatedAt.ToString("yyyy/MM/dd HH:mm");
}

public sealed class IllustrationSlotViewModel : ObservableObject
{
    private readonly PortablePathService _paths;
    private readonly Func<string?> _novelFolderProvider;
    private readonly Func<string> _episodeFolderProvider;

    public IllustrationSlot Model { get; }
    public ObservableCollection<IllustrationVersionViewModel> Versions { get; } = [];

    public IllustrationSlotViewModel(
        IllustrationSlot model,
        PortablePathService paths,
        Func<string?> novelFolderProvider,
        Func<string> episodeFolderProvider)
    {
        Model = model;
        _paths = paths;
        _novelFolderProvider = novelFolderProvider;
        _episodeFolderProvider = episodeFolderProvider;
        RefreshVersions();
    }

    public string Id => Model.Id;
    public string MarkerToken => Model.MarkerToken;

    public string Title
    {
        get => Model.Title;
        set { if (Model.Title != value) { Model.Title = value; OnPropertyChanged(); } }
    }

    public string PlacementDescription
    {
        get => Model.PlacementDescription;
        set { if (Model.PlacementDescription != value) { Model.PlacementDescription = value; OnPropertyChanged(); } }
    }

    public string Purpose
    {
        get => Model.Purpose;
        set { if (Model.Purpose != value) { Model.Purpose = value; OnPropertyChanged(); } }
    }

    public string Prompt
    {
        get => Model.Prompt;
        set { if (Model.Prompt != value) { Model.Prompt = value; OnPropertyChanged(); } }
    }

    public string ComfyUiPrompt
    {
        get => Model.ComfyUiPrompt;
        set { if (Model.ComfyUiPrompt != value) { Model.ComfyUiPrompt = value; OnPropertyChanged(); } }
    }

    private string _activePromptTab = "NanoBanana";
    public string ActivePromptTab
    {
        get => _activePromptTab;
        set
        {
            var normalized = string.Equals(value, "ComfyUI", StringComparison.OrdinalIgnoreCase)
                ? "ComfyUI"
                : "NanoBanana";
            if (SetProperty(ref _activePromptTab, normalized))
            {
                OnPropertyChanged(nameof(IsNanoBananaPromptTabActive));
                OnPropertyChanged(nameof(IsComfyUiPromptTabActive));
            }
        }
    }

    public bool IsNanoBananaPromptTabActive => _activePromptTab == "NanoBanana";
    public bool IsComfyUiPromptTabActive => _activePromptTab == "ComfyUI";

    public bool HasComfyUiDispatchedInfo =>
        Model.ComfyUiLastDispatchedAt.HasValue && !string.IsNullOrWhiteSpace(Model.ComfyUiDispatchedFilename);

    public string ComfyUiDispatchedInfo => HasComfyUiDispatchedInfo
        ? LocalizationService.Instance.Format(
            "Illustrations.ComfyUi.DispatchedSummary",
            Model.ComfyUiDispatchedFilename!,
            Model.ComfyUiLastDispatchedAt!.Value.ToString("MM/dd HH:mm"),
            Math.Max(1, Model.ComfyUiDispatchTotalCount))
        : string.Empty;

    public string Caption
    {
        get => Model.Caption;
        set { if (Model.Caption != value) { Model.Caption = value; OnPropertyChanged(); } }
    }

    public string AspectRatio
    {
        get => Model.AspectRatio;
        set { if (Model.AspectRatio != value) { Model.AspectRatio = value; OnPropertyChanged(); } }
    }

    public bool IsCoverOrFrontispiece
    {
        get => Model.IsCoverOrFrontispiece;
        set { if (Model.IsCoverOrFrontispiece != value) { Model.IsCoverOrFrontispiece = value; OnPropertyChanged(); } }
    }

    public IllustrationStatus Status => Model.Status;
    public string StatusDisplayName => Model.StatusDisplayName;
    public void NotifyLanguageChanged()
    {
        OnPropertyChanged(nameof(StatusDisplayName));
        OnPropertyChanged(nameof(ApproveButtonLabel));
        OnPropertyChanged(nameof(ComfyUiDispatchedInfo));
    }
    public bool IsApproved => Model.IsApproved;
    public bool HasImage => Model.HasImage;
    public string? LastError => Model.LastError;

    public string SelectedImageAbsolutePath
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Model.SelectedImageRelativePath))
                return string.Empty;

            var novelFolder = _novelFolderProvider();
            var epFolder = _episodeFolderProvider();
            if (string.IsNullOrWhiteSpace(epFolder))
                return string.Empty;

            return _paths.ResolveEpisodeRelativePath(novelFolder, epFolder, Model.SelectedImageRelativePath);
        }
    }

    public string ApproveButtonLabel => IsApproved
        ? LocalizationService.Instance.Get("Illustrations.ApprovedLabel")
        : $"✅ {LocalizationService.Instance.Get("Illustrations.ApproveLabel")}";

    public void RefreshVersions()
    {
        Versions.Clear();
        var novelFolder = _novelFolderProvider();
        var epFolder = _episodeFolderProvider();
        for (var i = 0; i < Model.Versions.Count; i++)
        {
            var v = Model.Versions[i];
            var abs = string.IsNullOrWhiteSpace(epFolder)
                ? string.Empty
                : _paths.ResolveEpisodeRelativePath(novelFolder, epFolder, v.RelativeImagePath);
            var isCurrent = string.Equals(v.RelativeImagePath, Model.SelectedImageRelativePath, StringComparison.OrdinalIgnoreCase);
            Versions.Add(new IllustrationVersionViewModel(v, abs, i + 1, isCurrent));
        }

        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(StatusDisplayName));
        OnPropertyChanged(nameof(IsApproved));
        OnPropertyChanged(nameof(HasImage));
        OnPropertyChanged(nameof(LastError));
        OnPropertyChanged(nameof(SelectedImageAbsolutePath));
        OnPropertyChanged(nameof(ApproveButtonLabel));
        OnPropertyChanged(nameof(HasComfyUiDispatchedInfo));
        OnPropertyChanged(nameof(ComfyUiDispatchedInfo));
    }
}

public sealed class ScopeOption : ObservableObject
{
    private string _displayName = string.Empty;
    public string? Id { get; init; }
    public string DisplayName
    {
        get => _displayName;
        set => SetProperty(ref _displayName, value);
    }
}

public enum AssetScopeFilterKind
{
    All,
    CurrentNovel,
    Global
}

public sealed class AssetScopeFilterOption : ObservableObject
{
    private string _displayName;
    public AssetScopeFilterKind Kind { get; }
    public string DisplayName
    {
        get => _displayName;
        set => SetProperty(ref _displayName, value);
    }

    public AssetScopeFilterOption(AssetScopeFilterKind kind, string displayName)
    {
        Kind = kind;
        _displayName = displayName;
    }
}

public sealed class EnumChoiceOption<T> : ObservableObject where T : struct, Enum
{
    private string _displayName;
    public T Value { get; }
    public string DisplayName
    {
        get => _displayName;
        set => SetProperty(ref _displayName, value);
    }

    public EnumChoiceOption(T value, string displayName)
    {
        Value = value;
        _displayName = displayName;
    }
}

public sealed class LanguageOption : ObservableObject
{
    private string _displayName;
    public string Code { get; }
    public string DisplayName
    {
        get => _displayName;
        set => SetProperty(ref _displayName, value);
    }

    public LanguageOption(string code, string displayName)
    {
        Code = code;
        _displayName = displayName;
    }
}

public sealed class ThemeModeOption : ObservableObject
{
    private string _displayName;
    public AppThemeMode Mode { get; }
    public string DisplayName
    {
        get => _displayName;
        set => SetProperty(ref _displayName, value);
    }

    public ThemeModeOption(AppThemeMode mode, string displayName)
    {
        Mode = mode;
        _displayName = displayName;
    }
}

public sealed class BodyFontOption : ObservableObject
{
    private string _displayName;
    public NovelFontFamilyKind Kind { get; }
    public string DisplayName
    {
        get => _displayName;
        set => SetProperty(ref _displayName, value);
    }

    public BodyFontOption(NovelFontFamilyKind kind, string displayName)
    {
        Kind = kind;
        _displayName = displayName;
    }
}

public sealed class ExportIndentOption : ObservableObject
{
    private string _displayName;
    public ExportIndentMode Mode { get; }
    public string DisplayName
    {
        get => _displayName;
        set => SetProperty(ref _displayName, value);
    }

    public ExportIndentOption(ExportIndentMode mode, string displayName)
    {
        Mode = mode;
        _displayName = displayName;
    }
}

public sealed record PreviewAppearanceState(
    NovelFontFamilyKind FontKind,
    double FontSize,
    bool IsDark,
    bool HorizontalIndentFirstChar,
    bool HorizontalIndentDialogue,
    bool VerticalIndentFirstChar,
    bool VerticalIndentDialogue);
