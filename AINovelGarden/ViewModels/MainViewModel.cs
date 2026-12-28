using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using AINovelGarden.Infrastructure;
using AINovelGarden.Models;
using AINovelGarden.Services;

namespace AINovelGarden.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    public PortablePathService Paths { get; }
    public WorkspaceRepository Repository { get; }
    public NovelExportService ExportService { get; }
    public ISecretStore SecretStore { get; }
    public AntigravityCliRunner CliRunner { get; }
    public IOllamaClient OllamaClient { get; }
    public INovelAiService AiService { get; }
    public INanoBananaImageService ImageService { get; }

    public AppSettings Settings { get; }

    // Top-level workspace collections
    public ObservableCollection<NovelItemViewModel> Novels { get; } = [];
    public ObservableCollection<ChapterItemViewModel> CurrentChapters { get; } = [];
    public ObservableCollection<EpisodeItemViewModel> CurrentEpisodes { get; } = [];
    public ObservableCollection<IllustrationSlotViewModel> CurrentIllustrations { get; } = [];
    public ObservableCollection<ReferenceAssetViewModel> ReferenceAssets { get; } = [];
    public ObservableCollection<ReferenceAssetViewModel> FilteredReferenceAssets { get; } = [];
    public ObservableCollection<SelectableReferenceAssetViewModel> SelectedSlotReferenceOptions { get; } = [];
    public ObservableCollection<SelectableReferenceAssetViewModel> SelectedCharacterReferenceOptions { get; } = [];

    // Story Bible collections
    public ObservableCollection<CharacterItemViewModel> BibleCharacters { get; } = [];
    public ObservableCollection<RelationshipItemViewModel> BibleRelationships { get; } = [];
    public ObservableCollection<LoreItemViewModel> BibleLoreEntries { get; } = [];
    public ObservableCollection<ForeshadowingItemViewModel> BibleForeshadowings { get; } = [];
    public ObservableCollection<TimelineEventItemViewModel> BibleTimelineEvents { get; } = [];
    public ObservableCollection<CandidateItemViewModel> PendingSettingCandidates { get; } = [];
    public ObservableCollection<ConsistencyIssue> ConsistencyIssues { get; } = [];
    public ObservableCollection<RedundancySuggestionViewModel> RedundancySuggestions { get; } = [];
    public ObservableCollection<ConsultationMessage> ConsultationMessages { get; } = [];

    // Presets
    public IReadOnlyList<string> AspectRatioPresets { get; } = ["16:9", "4:3", "1:1", "3:4", "9:16", "3:2", "2:3"];
    public IReadOnlyList<EpisodeStatus> EpisodeStatuses { get; } = Enum.GetValues<EpisodeStatus>();
    public IReadOnlyList<ReferenceAssetCategory> AssetCategories { get; } = Enum.GetValues<ReferenceAssetCategory>();
    public IReadOnlyList<LoreCategory> LoreCategories { get; } = Enum.GetValues<LoreCategory>();
    public IReadOnlyList<ForeshadowingStatus> ForeshadowingStatuses { get; } = Enum.GetValues<ForeshadowingStatus>();
    public IReadOnlyList<string> AntigravityModelPresets { get; } =
        ["", "gemini-4-neon-high", "gemini-4-neon-medium", "gemini-4-hydrogen-high", "gemini-4-carbon-high"];
    public IReadOnlyList<string> AntigravityEffortPresets { get; } = ["", "low", "medium", "high", "xhigh", "max"];
    public IReadOnlyList<string> NanoBananaApiModelPresets { get; } =
        ["gemini-3.1-flash-image-preview", "gemini-2.5-flash-image"];
    public IReadOnlyList<AssetScopeFilterOption> AssetScopeFilterOptions { get; }
    public IReadOnlyList<EnumChoiceOption<EpisodeStatus>> EpisodeStatusOptions { get; }
    public IReadOnlyList<EnumChoiceOption<ReferenceAssetCategory>> AssetCategoryOptions { get; }
    public IReadOnlyList<EnumChoiceOption<LoreCategory>> LoreCategoryOptions { get; }
    public IReadOnlyList<EnumChoiceOption<ForeshadowingStatus>> ForeshadowingStatusOptions { get; }
    public IReadOnlyList<LanguageOption> LanguageOptions { get; }
    public IReadOnlyList<ThemeModeOption> ThemeModeOptions { get; }
    public IReadOnlyList<BodyFontOption> BodyFontOptions { get; }
    public IReadOnlyList<ExportIndentOption> ExportIndentOptions { get; }

    // Events for View code-behind
    public event EventHandler<PreviewNavigationTarget>? PreviewTargetUpdated;
    public event EventHandler<PreviewAppearanceState>? PreviewAppearanceChanged;
    public event EventHandler<string>? InsertTextAtCaretRequested;
    public event EventHandler<(int Start, int Length)>? SelectEditorRangeRequested;
    public Func<Task>? CheckForUpdatesHandlerAsync { get; set; }

    public static bool IsNovelScopeTab(string? tab) => tab is "Consultation" or "Bible" or "Batch";
    public static bool IsEpisodeScopeTab(string? tab) => tab is "Writing" or "Revision" or "Illustrations" or "Preview";

    private static string NormalizeNovelScopeTab(string? tab) =>
        IsNovelScopeTab(tab) ? tab! : "Consultation";

    private static string NormalizeEpisodeScopeTab(string? tab) =>
        IsEpisodeScopeTab(tab) ? tab! : "Writing";

    public string LastNovelScopeTab
    {
        get => NormalizeNovelScopeTab(Settings.TreeNavigation.LastNovelScopeTab);
        private set
        {
            var normalized = NormalizeNovelScopeTab(value);
            if (!string.Equals(Settings.TreeNavigation.LastNovelScopeTab, normalized, StringComparison.Ordinal))
            {
                Settings.TreeNavigation.LastNovelScopeTab = normalized;
                OnPropertyChanged();
            }
        }
    }

    public string LastEpisodeScopeTab
    {
        get => NormalizeEpisodeScopeTab(Settings.TreeNavigation.LastEpisodeScopeTab);
        private set
        {
            var normalized = NormalizeEpisodeScopeTab(value);
            if (!string.Equals(Settings.TreeNavigation.LastEpisodeScopeTab, normalized, StringComparison.Ordinal))
            {
                Settings.TreeNavigation.LastEpisodeScopeTab = normalized;
                OnPropertyChanged();
            }
        }
    }

    private bool _suppressAutoSelectEpisodeOnNovelSwitch;

    private string _activeTab = "Writing";
    public string ActiveTab
    {
        get => _activeTab;
        set
        {
            if (IsNovelScopeTab(value))
            {
                LastNovelScopeTab = value;
            }
            else if (IsEpisodeScopeTab(value))
            {
                LastEpisodeScopeTab = value;
            }

            if (_activeTab == "Consultation" && value != "Consultation")
            {
                SaveConsultationSessionIfDirty();
                SavePlotGrowthSessionIfDirty();
            }
            else if (_activeTab == "Revision" && value != "Revision")
            {
                RevisionPointerMode = RevisionPointerMode.NormalEdit;
                SaveRevisionStateIfDirty();
            }

            if (SetProperty(ref _activeTab, value))
            {
                OnPropertyChanged(nameof(IsConsultationActive));
                OnPropertyChanged(nameof(IsWritingActive));
                OnPropertyChanged(nameof(IsRevisionActive));
                OnPropertyChanged(nameof(IsBibleActive));
                OnPropertyChanged(nameof(IsIllustrationsActive));
                OnPropertyChanged(nameof(IsPreviewActive));
                OnPropertyChanged(nameof(IsBatchActive));
                OnPropertyChanged(nameof(IsAssetsActive));
                OnPropertyChanged(nameof(IsSettingsActive));

                // When manually entering an episode-scope tab while a novel is selected without an active episode,
                // automatically restore that novel's most-recently-worked episode (preserving per-novel history).
                if (IsEpisodeScopeTab(value))
                {
                    EnsureLastWorkedEpisodeSelectedForCurrentNovel();
                }

                if (value == "Consultation")
                {
                    NotifyConsultationModeHeaderProperties();
                    if (IsPlotGrowthSubModeActive)
                    {
                        EnsurePlotGrowthLoaded();
                    }
                    else
                    {
                        EnsureConsultationModeLoaded();
                    }
                }
                else if (value == "Preview")
                {
                    SyncCurrentEpisodeImagesFromDisk(saveIfChanged: true);
                    RefreshPreview();
                }
                else if (value == "Batch")
                {
                    EnsureBatchWorkspaceLoaded();
                }
                else if (value == "Writing")
                {
                    if (IsQuickBibleSideActive)
                    {
                        OnPropertyChanged(nameof(QuickStoryBibleText));
                    }
                    if (IsConsultSideActive)
                    {
                        EnsureConsultationMessagesLoaded();
                    }
                }
                else if (value == "Revision")
                {
                    EnsureRevisionModeLoaded();
                }
                else if (value == "Bible")
                {
                    EnsureBibleCollectionsLoaded();
                }
                else if (value == "Illustrations")
                {
                    SyncCurrentEpisodeImagesFromDisk(saveIfChanged: true);
                    RebuildSelectedSlotReferenceOptions();
                    if (IsIllustrationRightPlacementActive)
                    {
                        RebuildIllustrationPlacementItems();
                    }
                }
                else if (value == "Assets")
                {
                    EnsureAssetsCollectionsLoaded();
                }
            }
            else if (IsEpisodeScopeTab(value))
            {
                EnsureLastWorkedEpisodeSelectedForCurrentNovel();
            }
        }
    }

    public bool IsConsultationActive => ActiveTab == "Consultation";
    public bool IsWritingActive => ActiveTab == "Writing";
    public bool IsRevisionActive => ActiveTab == "Revision";
    public bool IsBibleActive => ActiveTab == "Bible";
    public bool IsIllustrationsActive => ActiveTab == "Illustrations";
    public bool IsPreviewActive => ActiveTab == "Preview";
    public bool IsBatchActive => ActiveTab == "Batch";
    public bool IsAssetsActive => ActiveTab == "Assets";
    public bool IsSettingsActive => ActiveTab == "Settings";

    private string _activeEditorSideTab = "AiWrite";
    public string ActiveEditorSideTab
    {
        get => _activeEditorSideTab;
        set
        {
            if (SetProperty(ref _activeEditorSideTab, value))
            {
                OnPropertyChanged(nameof(IsAiWriteSideActive));
                OnPropertyChanged(nameof(IsConsultSideActive));
                OnPropertyChanged(nameof(IsRedundancySideActive));
                OnPropertyChanged(nameof(IsQuickBibleSideActive));
                if (value == "QuickBible")
                {
                    OnPropertyChanged(nameof(QuickStoryBibleText));
                }
                else if (value == "Consult")
                {
                    EnsureConsultationMessagesLoaded();
                }
            }
        }
    }

    public bool IsAiWriteSideActive => ActiveEditorSideTab == "AiWrite";
    public bool IsConsultSideActive => ActiveEditorSideTab == "Consult";
    public bool IsRedundancySideActive => ActiveEditorSideTab == "Redundancy";
    public bool IsQuickBibleSideActive => ActiveEditorSideTab == "QuickBible";

    private string _activeBibleTab = "World";
    public string ActiveBibleTab
    {
        get => _activeBibleTab;
        set
        {
            if (SetProperty(ref _activeBibleTab, value))
            {
                OnPropertyChanged(nameof(IsBibleWorldActive));
                OnPropertyChanged(nameof(IsBibleCharactersActive));
                OnPropertyChanged(nameof(IsBibleRelationshipsActive));
                OnPropertyChanged(nameof(IsBibleLoreActive));
                OnPropertyChanged(nameof(IsBibleTimelineActive));
                OnPropertyChanged(nameof(IsBibleForeshadowingActive));
                OnPropertyChanged(nameof(IsBibleCandidatesActive));
                OnPropertyChanged(nameof(IsBibleConsistencyActive));
            }
        }
    }

    public bool IsBibleWorldActive => ActiveBibleTab == "World";
    public bool IsBibleCharactersActive => ActiveBibleTab == "Characters";
    public bool IsBibleRelationshipsActive => ActiveBibleTab == "Relationships";
    public bool IsBibleLoreActive => ActiveBibleTab == "Lore";
    public bool IsBibleTimelineActive => ActiveBibleTab == "Timeline";
    public bool IsBibleForeshadowingActive => ActiveBibleTab == "Foreshadowing";
    public bool IsBibleCandidatesActive => ActiveBibleTab == "Candidates";
    public bool IsBibleConsistencyActive => ActiveBibleTab == "Consistency";

    private string _activeSettingsTab = "Appearance";
    public string ActiveSettingsTab
    {
        get => _activeSettingsTab;
        set
        {
            if (SetProperty(ref _activeSettingsTab, value))
            {
                OnPropertyChanged(nameof(IsSettingsAppearanceActive));
                OnPropertyChanged(nameof(IsSettingsNovelDefaultsActive));
                OnPropertyChanged(nameof(IsSettingsTextAiActive));
                OnPropertyChanged(nameof(IsSettingsImageAndVaultActive));
                OnPropertyChanged(nameof(IsSettingsDataAndUpdateActive));
            }
        }
    }

    public bool IsSettingsAppearanceActive => ActiveSettingsTab == "Appearance";
    public bool IsSettingsNovelDefaultsActive => ActiveSettingsTab == "NovelDefaults";
    public bool IsSettingsTextAiActive => ActiveSettingsTab == "TextAi";
    public bool IsSettingsImageAndVaultActive => ActiveSettingsTab == "ImageAndVault";
    public bool IsSettingsDataAndUpdateActive => ActiveSettingsTab == "DataAndUpdate";

    private string _statusMessage = LocalizationService.Instance.Get("Main.Status.ReadyInitial");
    public string StatusMessage
    {
        get => _statusMessage;
        set => SetProperty(ref _statusMessage, value);
    }

    private bool _isBusy;
    public bool IsBusy
    {
        get => _isBusy;
        set
        {
            if (SetProperty(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(CanChangeUiLanguage));
                OnPropertyChanged(nameof(CanSendConsultation));
                OnPropertyChanged(nameof(CanApplyRedundancySuggestions));
            }
        }
    }

    private string _busyMessage = string.Empty;
    public string BusyMessage
    {
        get => _busyMessage;
        set => SetProperty(ref _busyMessage, value);
    }

    private bool _isWorkspaceLoaded;
    public bool IsWorkspaceLoaded
    {
        get => _isWorkspaceLoaded;
        private set => SetProperty(ref _isWorkspaceLoaded, value);
    }

    private bool _isCurrentEpisodeDirty;
    private bool _isCurrentNovelDirty;
    internal bool IsCurrentEpisodeDirty => _isCurrentEpisodeDirty;
    internal bool IsCurrentNovelDirty => _isCurrentNovelDirty;

    private string? _bibleSyncedNovelId;
    private bool _assetsCollectionsDirty = true;
    private bool _consultationSynced;
    private bool _isUpdatingChapterChoices;

    private CancellationTokenSource? _busyCts;

    internal void MarkEpisodeDirty()
    {
        if (!_suppressAutoSave)
        {
            _isCurrentEpisodeDirty = true;
        }
    }

    internal void MarkNovelDirty()
    {
        if (!_suppressAutoSave)
        {
            _isCurrentNovelDirty = true;
        }
    }

    public void SaveCurrentEpisodeIfDirty()
    {
        if (_isCurrentEpisodeDirty)
        {
            SaveCurrentEpisode(showStatus: false);
        }
    }

    public void SaveCurrentNovelIfDirty()
    {
        if (_isCurrentNovelDirty)
        {
            SaveCurrentNovel(showStatus: false);
        }
    }

    private NovelItemViewModel? _selectedNovel;
    public NovelItemViewModel? SelectedNovel
    {
        get => _selectedNovel;
        set
        {
            if (_selectedNovel == value) return;
            if (value is not null && IsNovelDetached(value.Id)) return;
            if (_selectedNovel is not null && !_suppressAutoSave)
            {
                SaveCurrentEpisodeIfDirty();
                SaveCurrentNovelIfDirty();
                SaveConsultationSessionIfDirty();
                SavePlotGrowthSessionIfDirty();
            }

            if (SetProperty(ref _selectedNovel, value))
            {
                _isCurrentNovelDirty = false;
                _bibleSyncedNovelId = null;
                _batchLoadedNovelId = null;
                _consultationLoadedNovelId = null;
                _currentConsultationSession = null;
                _isConsultationSessionDirty = false;
                _plotGrowthLoadedNovelId = null;
                _currentPlotGrowthSession = null;
                _isPlotGrowthSessionDirty = false;
                _assetsCollectionsDirty = true;
                _consultationSynced = false;

                LoadSelectedNovelWorkspace();
                if (IsConsultationActive)
                {
                    NotifyConsultationModeHeaderProperties();
                    if (IsPlotGrowthSubModeActive)
                    {
                        EnsurePlotGrowthLoaded(forceReload: true);
                    }
                    else
                    {
                        EnsureConsultationModeLoaded(forceReload: true);
                    }
                }
                else
                {
                    NotifyConsultationModeHeaderProperties();
                }
                if (IsBatchActive)
                {
                    EnsureBatchWorkspaceLoaded(forceReload: true);
                }
                else
                {
                    OnPropertyChanged(nameof(IsSelectedNovelLockedByBatch));
                    OnPropertyChanged(nameof(HasBatchTargetNovel));
                    OnPropertyChanged(nameof(BatchTargetNovelTitle));
                }
                OnPropertyChanged(nameof(HasSelectedNovel));
                OnPropertyChanged(nameof(CanSendConsultation));
                OnPropertyChanged(nameof(CanExportFullNovel));
                OnPropertyChanged(nameof(NovelTitle));
                OnPropertyChanged(nameof(NovelAuthor));
                OnPropertyChanged(nameof(NovelGenre));
                OnPropertyChanged(nameof(NovelSynopsis));
                OnPropertyChanged(nameof(BibleWorldSetting));
                OnPropertyChanged(nameof(BibleStyleGuide));
                OnPropertyChanged(nameof(BibleArtStyleHint));
                OnPropertyChanged(nameof(EpisodeAssignmentBadgeText));
                if (IsWritingActive && IsQuickBibleSideActive)
                {
                    OnPropertyChanged(nameof(QuickStoryBibleText));
                }
                if (IsBibleActive)
                {
                    EnsureBibleCollectionsLoaded();
                }
                if (IsAssetsActive)
                {
                    EnsureAssetsCollectionsLoaded();
                }
                if (IsWritingActive && IsConsultSideActive)
                {
                    EnsureConsultationMessagesLoaded();
                }
            }
        }
    }

    public bool HasSelectedNovel => SelectedNovel is not null;

    private EpisodeItemViewModel? _selectedEpisode;
    public EpisodeItemViewModel? SelectedEpisode
    {
        get => _selectedEpisode;
        set
        {
            if (_selectedEpisode == value) return;
            if (_selectedEpisode is not null && !_suppressAutoSave)
            {
                SaveCurrentEpisodeIfDirty();
                SaveRevisionStateIfDirty();
            }

            if (SetProperty(ref _selectedEpisode, value))
            {
                _isCurrentEpisodeDirty = false;
                ClearRedundancyCheckState();
                LoadSelectedEpisodeIntoEditor();
                if (IsRevisionActive)
                {
                    EnsureRevisionModeLoaded(forceReload: true);
                }
                RecordLastWorkedEpisode(value?.Model);
                UpdateEditingCurrentTreeNode();
                OnPropertyChanged(nameof(HasSelectedEpisode));
                OnPropertyChanged(nameof(IsSelectedEpisodeStandalone));
                OnPropertyChanged(nameof(CanChangeEpisodeChapter));
                OnPropertyChanged(nameof(CanExportFullNovel));
                OnPropertyChanged(nameof(CanSendConsultation));
                OnPropertyChanged(nameof(EpisodeAssignmentBadgeText));
                if (IsSelectedEpisodeStandalone && ExportFullNovel)
                {
                    ExportFullNovel = false;
                }
            }
        }
    }

    public bool HasSelectedEpisode => SelectedEpisode is not null;

    private ChapterItemViewModel? _selectedChapterForManagement;
    public ChapterItemViewModel? SelectedChapterForManagement
    {
        get => _selectedChapterForManagement;
        set => SetProperty(ref _selectedChapterForManagement, value);
    }

    private bool _suppressAutoSave;

    // Editor-bound episode properties
    public string EpisodeTitle
    {
        get => SelectedEpisode?.Model.Title ?? string.Empty;
        set
        {
            if (SelectedEpisode is null || SelectedEpisode.Model.Title == value) return;
            SelectedEpisode.Model.Title = value;
            MarkEpisodeDirty();
            OnPropertyChanged();
            SelectedEpisode.NotifyChanged();
            NotifyTreeNodeUpdatedForEpisode(SelectedEpisode.Model);
        }
    }

    public int EpisodeNumber
    {
        get => SelectedEpisode?.Model.EpisodeNumber ?? 1;
        set
        {
            var clamped = Math.Max(1, value);
            if (SelectedEpisode is null || SelectedEpisode.Model.EpisodeNumber == clamped) return;
            SelectedEpisode.Model.EpisodeNumber = clamped;
            MarkEpisodeDirty();
            OnPropertyChanged();
            SelectedEpisode.NotifyChanged();
            NotifyTreeNodeUpdatedForEpisode(SelectedEpisode.Model);
        }
    }

    public string? EpisodeChapterId
    {
        get => SelectedEpisode?.Model.ChapterId ?? string.Empty;
        set
        {
            // Ignore null pushed by WPF ComboBox when ItemsSource is temporarily cleared/rebuilt.
            if (value is null || _suppressAutoSave || _isUpdatingChapterChoices)
            {
                return;
            }
            if (SelectedEpisode is null || SelectedEpisode.Model.IsStandalone || (SelectedEpisode.Model.ChapterId ?? string.Empty) == value)
            {
                return;
            }
            SelectedEpisode.Model.ChapterId = value;
            MarkEpisodeDirty();
            OnPropertyChanged();
            var chTitle = string.IsNullOrWhiteSpace(value)
                ? LocalizationService.Instance.Get("Common.Uncategorized")
                : SelectedNovel?.Model.Chapters.FirstOrDefault(c => c.Id == value)?.DisplayTitle ?? LocalizationService.Instance.Get("Common.Uncategorized");
            SelectedEpisode.NotifyChanged(chTitle);
            OnPropertyChanged(nameof(EpisodeAssignmentBadgeText));
            RebuildExplorerTree(ExplorerTreeNodeViewModel.BuildEpisodeKey(SelectedEpisode.Model));
        }
    }

    public EpisodeStatus EpisodeStatus
    {
        get => SelectedEpisode?.Model.Status ?? EpisodeStatus.Drafting;
        set
        {
            if (SelectedEpisode is null || SelectedEpisode.Model.Status == value) return;
            SelectedEpisode.Model.Status = value;
            MarkEpisodeDirty();
            OnPropertyChanged();
            SelectedEpisode.NotifyChanged();
            NotifyTreeNodeUpdatedForEpisode(SelectedEpisode.Model);
        }
    }

    public string EpisodeOutlineMemo
    {
        get => SelectedEpisode?.Model.OutlineMemo ?? string.Empty;
        set
        {
            if (SelectedEpisode is null || SelectedEpisode.Model.OutlineMemo == value) return;
            SelectedEpisode.Model.OutlineMemo = value;
            MarkEpisodeDirty();
            OnPropertyChanged();
        }
    }

    public string EpisodeBodyText
    {
        get => SelectedEpisode?.Model.BodyText ?? string.Empty;
        set
        {
            if (SelectedEpisode is null || SelectedEpisode.Model.BodyText == value) return;
            SelectedEpisode.Model.BodyText = value;
            MarkEpisodeDirty();
            OnEpisodeBodyTextChangedForRedundancyCheck(value);
            OnPropertyChanged();
            OnPropertyChanged(nameof(CurrentWordCountText));
            SelectedEpisode.NotifyChanged();
            NotifyTreeNodeUpdatedForEpisode(SelectedEpisode.Model);
        }
    }

    public string EpisodeSummary
    {
        get => SelectedEpisode?.Model.Summary ?? string.Empty;
        set
        {
            if (SelectedEpisode is null || SelectedEpisode.Model.Summary == value) return;
            SelectedEpisode.Model.Summary = value;
            MarkEpisodeDirty();
            OnPropertyChanged();
            SelectedEpisode.NotifyChanged();
        }
    }

    public string EpisodeKeyEventsAndChanges
    {
        get => SelectedEpisode?.Model.KeyEventsAndChanges ?? string.Empty;
        set
        {
            if (SelectedEpisode is null || SelectedEpisode.Model.KeyEventsAndChanges == value) return;
            SelectedEpisode.Model.KeyEventsAndChanges = value;
            MarkEpisodeDirty();
            OnPropertyChanged();
        }
    }

    public int EpisodeTargetWordCount
    {
        get => SelectedEpisode?.Model.TargetWordCount ?? Settings.DefaultEpisodeWordCount;
        set
        {
            var clamped = Math.Clamp(value, 300, 30000);
            if (SelectedEpisode is null || SelectedEpisode.Model.TargetWordCount == clamped) return;
            SelectedEpisode.Model.TargetWordCount = clamped;
            MarkEpisodeDirty();
            OnPropertyChanged();
        }
    }

    public string CurrentWordCountText => LocalizationService.Instance.Format("Common.WordCountApprox", NovelExportService.CountReadableChars(EpisodeBodyText));

    // AI writing input fields
    private string _continuationGuidance = string.Empty;
    public string ContinuationGuidance
    {
        get => _continuationGuidance;
        set => SetProperty(ref _continuationGuidance, value);
    }

    private int _continueAdditionalWordCount = 1500;
    public int ContinueAdditionalWordCount
    {
        get => _continueAdditionalWordCount;
        set => SetProperty(ref _continueAdditionalWordCount, Math.Clamp(value, 300, 15000));
    }

    private string _revisionInstruction = string.Empty;
    public string RevisionInstruction
    {
        get => _revisionInstruction;
        set => SetProperty(ref _revisionInstruction, value);
    }

    private string _editorSelectedText = string.Empty;
    public string EditorSelectedText
    {
        get => _editorSelectedText;
        set
        {
            if (SetProperty(ref _editorSelectedText, value))
            {
                OnPropertyChanged(nameof(HasEditorSelection));
                OnPropertyChanged(nameof(EditorSelectionStatusText));
            }
        }
    }

    public int EditorSelectionStart { get; set; }
    public int EditorSelectionLength { get; set; }
    public bool HasEditorSelection => !string.IsNullOrWhiteSpace(EditorSelectedText);
    public string EditorSelectionStatusText => HasEditorSelection
        ? LocalizationService.Instance.Format("Writing.AiWrite.SelectionActive", EditorSelectedText.Length)
        : LocalizationService.Instance.Get("Writing.AiWrite.SelectionNone");

    private string _consultationInput = string.Empty;
    public string ConsultationInput
    {
        get => _consultationInput;
        set => SetProperty(ref _consultationInput, value);
    }

    private string _lastSuggestedOutlineSnippet = string.Empty;
    public string LastSuggestedOutlineSnippet
    {
        get => _lastSuggestedOutlineSnippet;
        set
        {
            if (SetProperty(ref _lastSuggestedOutlineSnippet, value))
            {
                OnPropertyChanged(nameof(HasSuggestedOutlineSnippet));
            }
        }
    }

    public bool HasSuggestedOutlineSnippet => !string.IsNullOrWhiteSpace(LastSuggestedOutlineSnippet);

    public string QuickStoryBibleText
    {
        get
        {
            if (SelectedNovel is null || !IsQuickBibleSideActive)
            {
                return string.Empty;
            }

            var otherEpisodes = NovelStructureOrder.OrderEpisodes(
                SelectedNovel.Model,
                CurrentEpisodes.Select(e => e.Model).Where(e => e.Id != SelectedEpisode?.Id));
            foreach (var ep in otherEpisodes)
            {
                if (string.IsNullOrWhiteSpace(ep.Summary))
                {
                    Repository.EnsureEpisodeBodyLoaded(SelectedNovel.Model, ep);
                }
            }

            return StoryBibleService.BuildPromptContext(SelectedNovel.Model, otherEpisodes);
        }
    }

    // Commands
    public ICommand NavigateCommand { get; }
    public ICommand SwitchEditorSideTabCommand { get; }
    public ICommand SwitchBibleTabCommand { get; }
    public ICommand SwitchSettingsTabCommand { get; }
    public ICommand CancelBusyCommand { get; }

    public ICommand NewNovelCommand { get; }
    public ICommand SaveNovelCommand { get; }
    public ICommand DeleteNovelCommand { get; }
    public ICommand OpenNovelFolderCommand { get; }

    public ICommand AddChapterCommand { get; }
    public ICommand DeleteChapterCommand { get; }
    public ICommand MoveChapterUpCommand { get; }
    public ICommand MoveChapterDownCommand { get; }

    public ICommand NewEpisodeCommand { get; }
    public ICommand SaveEpisodeCommand { get; }
    public ICommand DuplicateEpisodeCommand { get; }
    public ICommand DeleteEpisodeCommand { get; }
    public ICommand OpenEpisodeFolderCommand { get; }
    public ICommand InsertRubyTemplateCommand { get; }
    public ICommand InsertSceneBreakCommand { get; }

    // AI commands
    public ICommand DraftEpisodeCommand { get; }
    public ICommand ContinueEpisodeCommand { get; }
    public ICommand ReviseSelectedExcerptCommand { get; }
    public ICommand ReviseWholeEpisodeCommand { get; }
    public ICommand SendConsultationCommand { get; }
    public ICommand AppendConsultationSnippetToOutlineCommand { get; }
    public ICommand ClearConsultationHistoryCommand { get; }
    public ICommand AnalyzeAndExtractSettingsCommand { get; }
    public ICommand CheckConsistencyCurrentCommand { get; }
    public ICommand CheckConsistencyAllCommand { get; }
    public ICommand JumpToConsistencyIssueCommand { get; }
    public ICommand CheckRedundancyCommand { get; }
    public ICommand ApproveRedundancySuggestionCommand { get; }
    public ICommand DismissRedundancySuggestionCommand { get; }
    public ICommand ApproveAllRedundancySuggestionsCommand { get; }
    public ICommand DismissAllRedundancySuggestionsCommand { get; }
    public ICommand FocusRedundancySuggestionCommand { get; }

    // Story Bible commands
    public ICommand AddCharacterCommand { get; }
    public ICommand DuplicateCharacterCommand { get; }
    public ICommand EnableCharacterCommand { get; }
    public ICommand DisableCharacterCommand { get; }
    public ICommand DeleteCharacterCommand { get; }
    public ICommand ImportCharacterReferenceAssetCommand { get; }
    public ICommand AddRelationshipCommand { get; }
    public ICommand DuplicateRelationshipCommand { get; }
    public ICommand EnableRelationshipCommand { get; }
    public ICommand DisableRelationshipCommand { get; }
    public ICommand DeleteRelationshipCommand { get; }
    public ICommand AddLoreEntryCommand { get; }
    public ICommand DuplicateLoreEntryCommand { get; }
    public ICommand EnableLoreEntryCommand { get; }
    public ICommand DisableLoreEntryCommand { get; }
    public ICommand DeleteLoreEntryCommand { get; }
    public ICommand AddForeshadowingCommand { get; }
    public ICommand DeleteForeshadowingCommand { get; }
    public ICommand AddTimelineEventCommand { get; }
    public ICommand DuplicateTimelineEventCommand { get; }
    public ICommand EnableTimelineEventCommand { get; }
    public ICommand DisableTimelineEventCommand { get; }
    public ICommand DeleteTimelineEventCommand { get; }
    public ICommand AdoptCandidateCommand { get; }
    public ICommand DismissCandidateCommand { get; }

    // Illustration commands
    public ICommand ProposeIllustrationsCommand { get; }
    public ICommand AddManualIllustrationCommand { get; }
    public ICommand DeleteIllustrationCommand { get; }
    public ICommand InsertIllustrationMarkerCommand { get; }
    public ICommand ToggleApproveIllustrationCommand { get; }
    public ICommand GenerateIllustrationCommand { get; }
    public ICommand GenerateAllApprovedCommand { get; }
    public ICommand ReplaceIllustrationImageCommand { get; }
    public ICommand SelectIllustrationVersionCommand { get; }
    public ICommand CopyIllustrationImageCommand { get; }
    public ICommand OpenIllustrationExternalCommand { get; }

    // Preview & Export commands
    public ICommand RefreshPreviewCommand { get; }
    public ICommand ExportPlainTextCommand { get; }
    public ICommand ExportMarkdownCommand { get; }
    public ICommand ExportAozoraCommand { get; }
    public ICommand ExportHtmlCommand { get; }
    public ICommand OpenLastExportFolderCommand { get; }

    // Reference Assets & Settings commands
    public ICommand ImportReferenceAssetsCommand { get; }
    public ICommand SaveReferenceAssetsCommand { get; }
    public ICommand DeleteReferenceAssetCommand { get; }
    public ICommand SaveSettingsCommand { get; }
    public ICommand ResetAppearanceFontSizesCommand { get; }
    public ICommand DiagnoseCliCommand { get; }
    public ICommand TestOllamaConnectionCommand { get; }
    public ICommand RefreshOllamaModelsCommand { get; }
    public ICommand ResetOllamaParamsToDefaultCommand { get; }
    public ICommand OpenDataFolderCommand { get; }
    public ICommand CheckForUpdatesCommand { get; }

    private readonly bool _readOnlyProbe;
    private readonly WindowWorkspaceCoordinator? _windowCoordinator;
    private readonly string? _detachedNovelId;

    public Guid WindowId { get; } = Guid.NewGuid();
    public WindowWorkspaceCoordinator? WindowCoordinator => _windowCoordinator;
    public string? DetachedNovelId => _detachedNovelId;
    public bool IsDetachedNovelWindow => !string.IsNullOrWhiteSpace(_detachedNovelId);
    public bool IsMainWindow => !IsDetachedNovelWindow;

    public bool IsNovelDetached(string? novelId)
    {
        if (string.IsNullOrWhiteSpace(novelId) || _windowCoordinator is null)
        {
            return false;
        }

        if (IsDetachedNovelWindow && string.Equals(novelId, _detachedNovelId, StringComparison.Ordinal))
        {
            return false;
        }

        return _windowCoordinator.IsNovelDetached(novelId);
    }

    public MainViewModel(
        PortablePathService paths,
        INovelAiService? aiService = null,
        INanoBananaImageService? imageService = null,
        ISecretStore? secretStore = null,
        bool readOnlyProbe = false,
        AppSettings? preloadedSettings = null,
        bool deferWorkspaceLoad = false,
        IOllamaClient? ollamaClient = null,
        WindowWorkspaceCoordinator? windowCoordinator = null,
        string? detachedNovelId = null)
    {
        _readOnlyProbe = readOnlyProbe;
        _windowCoordinator = windowCoordinator;
        _detachedNovelId = string.IsNullOrWhiteSpace(detachedNovelId) ? null : detachedNovelId.Trim();
        Paths = paths;
        Repository = new WorkspaceRepository(paths);
        ExportService = new NovelExportService(paths);
        SecretStore = secretStore ?? new DpapiSecretStore(paths.SecretsFilePath);
        CliRunner = new AntigravityCliRunner(paths);
        OllamaClient = ollamaClient ?? new OllamaClient();
        AiService = aiService ?? new NovelAiService(CliRunner, SecretStore, ollamaClient: OllamaClient);
        ImageService = imageService ?? new NanoBananaImageService(paths, CliRunner, SecretStore);

        if (AiService is IAiGenerationStatusReporter reporter)
        {
            reporter.GenerationStatusUpdated += OnAiGenerationStatusUpdated;
        }

        Settings = preloadedSettings ?? Repository.LoadSettings(readOnly: readOnlyProbe);
        SyncOllamaSettingsToFields();

        LanguageOptions = BuildInitialLanguageOptions();
        ThemeModeOptions = BuildInitialThemeModeOptions();
        BodyFontOptions = BuildInitialBodyFontOptions();
        ExportIndentOptions = BuildInitialExportIndentOptions();
        AssetScopeFilterOptions = BuildInitialAssetScopeFilterOptions();
        EpisodeStatusOptions = BuildInitialEpisodeStatusOptions();
        AssetCategoryOptions = BuildInitialAssetCategoryOptions();
        LoreCategoryOptions = BuildInitialLoreCategoryOptions();
        ForeshadowingStatusOptions = BuildInitialForeshadowingStatusOptions();

        _lastExportSummary = LocalizationService.Instance.Get("Preview.NotExportedYet");
        _cliDiagnosticMessage = LocalizationService.Instance.Get("Settings.CliDiagDefault");
        _ollamaDiagnosticMessage = LocalizationService.Instance.Get("Settings.OllamaDiagDefault");
        _geminiApiKeyStatusText = LocalizationService.Instance.Get("Settings.KeyNotRegistered");
        _nanoBananaApiKeyStatusText = LocalizationService.Instance.Get("Settings.KeyNotRegistered");

        NavigateCommand = new RelayCommand(p => { if (p is string tab) ActiveTab = tab; });
        SwitchEditorSideTabCommand = new RelayCommand(p => { if (p is string tab) ActiveEditorSideTab = tab; });
        SwitchBibleTabCommand = new RelayCommand(p => { if (p is string tab) ActiveBibleTab = tab; });
        SwitchSettingsTabCommand = new RelayCommand(p => { if (p is string tab) ActiveSettingsTab = tab; });
        CancelBusyCommand = new RelayCommand(CancelBusyOperation, () => IsBusy);

        NewNovelCommand = new RelayCommand(CreateNewNovel, () => IsMainWindow);
        SaveNovelCommand = new RelayCommand(() => SaveCurrentNovel(showStatus: true), () => SelectedNovel is not null);
        DeleteNovelCommand = new RelayCommand(DeleteCurrentNovel, () => IsMainWindow && SelectedNovel is not null);
        OpenNovelFolderCommand = new RelayCommand(OpenCurrentNovelFolder, () => SelectedNovel is not null || IsSelectedEpisodeStandalone);

        AddChapterCommand = new RelayCommand(AddChapter, () => SelectedNovel is not null);
        DeleteChapterCommand = new RelayCommand(DeleteSelectedChapter, () => SelectedNovel is not null && SelectedChapterForManagement is not null);
        MoveChapterUpCommand = new RelayCommand(() => MoveSelectedChapter(-1), () => SelectedChapterForManagement is not null);
        MoveChapterDownCommand = new RelayCommand(() => MoveSelectedChapter(1), () => SelectedChapterForManagement is not null);

        NewEpisodeCommand = new RelayCommand(CreateNewEpisode);
        SaveEpisodeCommand = new RelayCommand(() => SaveCurrentEpisode(showStatus: true), () => SelectedEpisode is not null);
        DuplicateEpisodeCommand = new RelayCommand(DuplicateCurrentEpisode, () => SelectedEpisode is not null);
        DeleteEpisodeCommand = new RelayCommand(DeleteCurrentEpisode, () => SelectedEpisode is not null);
        OpenEpisodeFolderCommand = new RelayCommand(OpenCurrentEpisodeFolder, () => SelectedEpisode is not null);
        InsertRubyTemplateCommand = new RelayCommand(() => InsertTextAtCaretRequested?.Invoke(this, "｜漢字《かんじ》"), () => SelectedEpisode is not null);
        InsertSceneBreakCommand = new RelayCommand(() => InsertTextAtCaretRequested?.Invoke(this, "\n\n＊　＊　＊\n\n"), () => SelectedEpisode is not null);

        DraftEpisodeCommand = new AsyncRelayCommand(DraftEpisodeWithAiAsync, () => SelectedEpisode is not null && !IsBusy, HandleAsyncError);
        ContinueEpisodeCommand = new AsyncRelayCommand(ContinueEpisodeWithAiAsync, () => SelectedEpisode is not null && !IsBusy, HandleAsyncError);
        ReviseSelectedExcerptCommand = new AsyncRelayCommand(ReviseSelectedExcerptAsync, () => SelectedEpisode is not null && HasEditorSelection && !IsBusy, HandleAsyncError);
        ReviseWholeEpisodeCommand = new AsyncRelayCommand(ReviseWholeEpisodeAsync, () => SelectedEpisode is not null && !IsBusy, HandleAsyncError);
        SendConsultationCommand = new AsyncRelayCommand(SendConsultationAsync, () => (SelectedNovel is not null || SelectedEpisode is not null) && !IsBusy && !IsSendingConsultation, HandleAsyncError);
        AppendConsultationSnippetToOutlineCommand = new RelayCommand(AppendConsultationSnippetToOutline, () => SelectedEpisode is not null && HasSuggestedOutlineSnippet);
        ClearConsultationHistoryCommand = new RelayCommand(ClearConsultationHistory, () => SelectedNovel is not null || IsSelectedEpisodeStandalone);
        AnalyzeAndExtractSettingsCommand = new AsyncRelayCommand(AnalyzeAndExtractSettingsAsync, () => SelectedEpisode is not null && !IsBusy, HandleAsyncError);
        CheckConsistencyCurrentCommand = new AsyncRelayCommand(() => CheckConsistencyAsync(allEpisodes: false), () => SelectedNovel is not null && SelectedEpisode is not null && !IsSelectedEpisodeStandalone && !IsBusy, HandleAsyncError);
        CheckConsistencyAllCommand = new AsyncRelayCommand(() => CheckConsistencyAsync(allEpisodes: true), () => SelectedNovel is not null && CurrentEpisodes.Count > 0 && !IsBusy, HandleAsyncError);
        JumpToConsistencyIssueCommand = new RelayCommand(p => { if (p is ConsistencyIssue issue) JumpToConsistencyIssue(issue); });
        CheckRedundancyCommand = new AsyncRelayCommand(CheckRedundancyAsync, () => SelectedEpisode is not null && !IsBusy, HandleAsyncError);
        ApproveRedundancySuggestionCommand = new RelayCommand(
            p => ApproveRedundancySuggestion(p as RedundancySuggestionViewModel),
            p => SelectedEpisode is not null && !IsBusy && !IsRedundancyCheckStale && p is RedundancySuggestionViewModel);
        DismissRedundancySuggestionCommand = new RelayCommand(
            p => DismissRedundancySuggestion(p as RedundancySuggestionViewModel),
            p => p is RedundancySuggestionViewModel);
        ApproveAllRedundancySuggestionsCommand = new RelayCommand(
            () => ApproveAllRedundancySuggestions(),
            () => SelectedEpisode is not null && !IsBusy && !IsRedundancyCheckStale && RedundancySuggestions.Count > 0);
        DismissAllRedundancySuggestionsCommand = new RelayCommand(
            DismissAllRedundancySuggestions,
            () => RedundancySuggestions.Count > 0);
        FocusRedundancySuggestionCommand = new RelayCommand(
            p => FocusRedundancySuggestion(p as RedundancySuggestionViewModel),
            p => SelectedEpisode is not null && p is RedundancySuggestionViewModel);

        InitializeExplorerCommands();

        AddCharacterCommand = new RelayCommand(AddCharacter, () => SelectedNovel is not null);
        DuplicateCharacterCommand = new RelayCommand(
            p => DuplicateCharacter(p as CharacterItemViewModel ?? SelectedCharacter),
            p => SelectedNovel is not null && (p as CharacterItemViewModel ?? SelectedCharacter) is not null);
        EnableCharacterCommand = new RelayCommand(
            p => SetCharacterEnabled(p as CharacterItemViewModel ?? SelectedCharacter, true),
            p => SelectedNovel is not null && (p as CharacterItemViewModel ?? SelectedCharacter) is { IsEnabled: false });
        DisableCharacterCommand = new RelayCommand(
            p => SetCharacterEnabled(p as CharacterItemViewModel ?? SelectedCharacter, false),
            p => SelectedNovel is not null && (p as CharacterItemViewModel ?? SelectedCharacter) is { IsEnabled: true });
        DeleteCharacterCommand = new RelayCommand(
            p => DeleteCharacter(p as CharacterItemViewModel ?? SelectedCharacter),
            p => SelectedNovel is not null && (p as CharacterItemViewModel ?? SelectedCharacter) is not null);
        ImportCharacterReferenceAssetCommand = new RelayCommand(ImportCharacterReferenceAsset, () => SelectedCharacter is not null);
        AddRelationshipCommand = new RelayCommand(AddRelationship, () => SelectedNovel is not null);
        DuplicateRelationshipCommand = new RelayCommand(
            p => DuplicateRelationship(p as RelationshipItemViewModel),
            p => SelectedNovel is not null && p is RelationshipItemViewModel);
        EnableRelationshipCommand = new RelayCommand(
            p => SetRelationshipEnabled(p as RelationshipItemViewModel, true),
            p => SelectedNovel is not null && p is RelationshipItemViewModel { IsEnabled: false });
        DisableRelationshipCommand = new RelayCommand(
            p => SetRelationshipEnabled(p as RelationshipItemViewModel, false),
            p => SelectedNovel is not null && p is RelationshipItemViewModel { IsEnabled: true });
        DeleteRelationshipCommand = new RelayCommand(p => DeleteRelationship(p as RelationshipItemViewModel));
        AddLoreEntryCommand = new RelayCommand(AddLoreEntry, () => SelectedNovel is not null);
        DuplicateLoreEntryCommand = new RelayCommand(
            p => DuplicateLoreEntry(p as LoreItemViewModel ?? SelectedLore),
            p => SelectedNovel is not null && (p as LoreItemViewModel ?? SelectedLore) is not null);
        EnableLoreEntryCommand = new RelayCommand(
            p => SetLoreEntryEnabled(p as LoreItemViewModel ?? SelectedLore, true),
            p => SelectedNovel is not null && (p as LoreItemViewModel ?? SelectedLore) is { IsEnabled: false });
        DisableLoreEntryCommand = new RelayCommand(
            p => SetLoreEntryEnabled(p as LoreItemViewModel ?? SelectedLore, false),
            p => SelectedNovel is not null && (p as LoreItemViewModel ?? SelectedLore) is { IsEnabled: true });
        DeleteLoreEntryCommand = new RelayCommand(
            p => DeleteLoreEntry(p as LoreItemViewModel ?? SelectedLore),
            p => SelectedNovel is not null && (p as LoreItemViewModel ?? SelectedLore) is not null);
        AddForeshadowingCommand = new RelayCommand(AddForeshadowing, () => SelectedNovel is not null);
        DeleteForeshadowingCommand = new RelayCommand(DeleteSelectedForeshadowing, () => SelectedForeshadowing is not null);
        AddTimelineEventCommand = new RelayCommand(AddTimelineEvent, () => SelectedNovel is not null);
        DuplicateTimelineEventCommand = new RelayCommand(
            p => DuplicateTimelineEvent(p as TimelineEventItemViewModel),
            p => SelectedNovel is not null && p is TimelineEventItemViewModel);
        EnableTimelineEventCommand = new RelayCommand(
            p => SetTimelineEventEnabled(p as TimelineEventItemViewModel, true),
            p => SelectedNovel is not null && p is TimelineEventItemViewModel { IsEnabled: false });
        DisableTimelineEventCommand = new RelayCommand(
            p => SetTimelineEventEnabled(p as TimelineEventItemViewModel, false),
            p => SelectedNovel is not null && p is TimelineEventItemViewModel { IsEnabled: true });
        DeleteTimelineEventCommand = new RelayCommand(p => DeleteTimelineEvent(p as TimelineEventItemViewModel));
        AdoptCandidateCommand = new RelayCommand(p => { if (p is CandidateItemViewModel c) AdoptCandidate(c); });
        DismissCandidateCommand = new RelayCommand(p => { if (p is CandidateItemViewModel c) DismissCandidate(c); });

        ProposeIllustrationsCommand = new AsyncRelayCommand(ProposeIllustrationsAsync, () => SelectedEpisode is not null && !IsBusy, HandleAsyncError);
        AddManualIllustrationCommand = new RelayCommand(AddManualIllustrationSlot, () => SelectedEpisode is not null);
        DeleteIllustrationCommand = new RelayCommand(DeleteSelectedIllustration, () => SelectedIllustration is not null);
        InsertIllustrationMarkerCommand = new RelayCommand(InsertSelectedIllustrationMarker, () => SelectedIllustration is not null);
        ToggleApproveIllustrationCommand = new RelayCommand(ToggleApproveSelectedIllustration, () => SelectedIllustration is not null);
        GenerateIllustrationCommand = new AsyncRelayCommand(GenerateSelectedIllustrationAsync, () => SelectedIllustration is not null && SelectedIllustration.IsApproved && !IsBusy, HandleAsyncError);
        GenerateAllApprovedCommand = new AsyncRelayCommand(GenerateAllApprovedIllustrationsAsync, () => SelectedEpisode is not null && !IsBusy, HandleAsyncError);
        ReplaceIllustrationImageCommand = new RelayCommand(ReplaceSelectedIllustrationImage, () => SelectedIllustration is not null);
        SelectIllustrationVersionCommand = new RelayCommand(p => { if (p is IllustrationVersionViewModel v) SelectIllustrationVersion(v); });
        CopyIllustrationImageCommand = new RelayCommand(p => CopyIllustrationImage(p as IllustrationSlotViewModel ?? SelectedIllustration));
        OpenIllustrationExternalCommand = new RelayCommand(OpenSelectedIllustrationExternal, () => SelectedIllustration is not null && SelectedIllustration.HasImage);

        RefreshPreviewCommand = new RelayCommand(RefreshPreview, () => SelectedEpisode is not null);
        ExportPlainTextCommand = new RelayCommand(() => ExportCurrent(ExportFormatKind.PlainTextUtf8), () => SelectedEpisode is not null);
        ExportMarkdownCommand = new RelayCommand(() => ExportCurrent(ExportFormatKind.MarkdownWithImages), () => SelectedEpisode is not null);
        ExportAozoraCommand = new RelayCommand(() => ExportCurrent(ExportFormatKind.AozoraBunkoWithImages), () => SelectedEpisode is not null);
        ExportHtmlCommand = new RelayCommand(() => ExportCurrent(ExportFormatKind.HtmlWithImages), () => SelectedEpisode is not null);
        OpenLastExportFolderCommand = new RelayCommand(OpenLastExportFolder, () => !string.IsNullOrWhiteSpace(LastExportDirectory) && Directory.Exists(LastExportDirectory));

        ImportReferenceAssetsCommand = new RelayCommand(ImportReferenceAssets);
        SaveReferenceAssetsCommand = new RelayCommand(SaveReferenceAssets);
        DeleteReferenceAssetCommand = new RelayCommand(DeleteSelectedReferenceAsset, () => SelectedReferenceAsset is not null);
        SaveSettingsCommand = new RelayCommand(SaveSettings);
        ResetAppearanceFontSizesCommand = new RelayCommand(ResetAppearanceFontSizes);
        DiagnoseCliCommand = new AsyncRelayCommand(DiagnoseCliAsync, () => !IsBusy, HandleAsyncError);
        TestOllamaConnectionCommand = new AsyncRelayCommand(TestOllamaConnectionAsync, () => !IsBusy, HandleAsyncError);
        RefreshOllamaModelsCommand = new AsyncRelayCommand(RefreshOllamaModelsAsync, () => !IsBusy, HandleAsyncError);
        ResetOllamaParamsToDefaultCommand = new RelayCommand(ResetOllamaParametersToDefaults);
        OpenDataFolderCommand = new RelayCommand(() => OpenFolderInExplorer(Paths.DataDirectory));
        CheckForUpdatesCommand = new AsyncRelayCommand(CheckForUpdatesAsync, () => !IsCheckingUpdate && !IsAnyBatchRunning, HandleAsyncError);
        InitializeBatchCommands();
        InitializeConsultationModeCommands();
        InitializePlotGrowthCommands();
        InitializeRevisionModeCommands();
        InitializeIllustrationPlacementCommands();
        InitializeNovelImportCommands();
        InitializeComfyUiSupport();
        InitializeCharacterAndClipboardCommands();

        ThemeService.EffectiveThemeChanged += (_, isDark) =>
        {
            OnPropertyChanged(nameof(IsDarkThemeActive));
            NotifyPreviewAppearanceChanged();
        };

        LocalizationService.Instance.LanguageChanged += OnLocalizationLanguageChanged;

        if (deferWorkspaceLoad)
        {
            StatusMessage = LocalizationService.Instance.Get("Main.Status.LoadingWorkspace");
        }
        else
        {
            LoadInitialData(readOnlyProbe);
            IsWorkspaceLoaded = true;
        }
    }

    private sealed record WorkspaceLoadSnapshot(
        List<ReferenceAsset> Assets,
        List<NovelProject> Novels,
        Dictionary<string, List<NovelEpisode>> VisibleNovelEpisodes,
        List<NovelEpisode> StandaloneEpisodes,
        bool HasGeminiKey,
        bool HasNanoBananaKey);

    public async Task LoadWorkspaceAsync(CancellationToken ct = default)
    {
        if (IsWorkspaceLoaded)
        {
            return;
        }

        LoadTreeNavigationSettingsIntoMemory();
        var hiddenSnapshot = new HashSet<string>(_hiddenNovelIds, StringComparer.Ordinal);
        var savedSelectedKey = Settings.TreeNavigation.HasSavedState ? Settings.TreeNavigation.SelectedNodeKey : null;

        WorkspaceLoadSnapshot snapshot = await Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            var assets = Repository.LoadReferenceAssets();
            var allNovels = SortNovelsBySavedDisplayOrder(Repository.LoadAllNovels(readOnly: _readOnlyProbe));
            var novels = IsDetachedNovelWindow
                ? allNovels.Where(n => string.Equals(n.Id, _detachedNovelId, StringComparison.Ordinal)).ToList()
                : allNovels;
            var standalone = IsDetachedNovelWindow
                ? new List<NovelEpisode>()
                : Repository.LoadStandaloneEpisodes(readOnly: _readOnlyProbe, loadBodies: false);
            var episodesByNovel = new Dictionary<string, List<NovelEpisode>>(StringComparer.Ordinal);

            if (!IsDetachedNovelWindow && novels.Count == 0 && standalone.Count == 0 && !_readOnlyProbe)
            {
                var (starterNovel, starterEpisode) = CreateStarterNovelData();
                novels.Add(starterNovel);
                episodesByNovel[starterNovel.Id] = [starterEpisode];
            }
            else
            {
                foreach (var novel in novels)
                {
                    if (IsDetachedNovelWindow || !hiddenSnapshot.Contains(novel.Id))
                    {
                        episodesByNovel[novel.Id] = Repository.LoadEpisodesForNovel(novel, readOnly: _readOnlyProbe, loadBodies: false);
                    }
                }
            }

            if (IsDetachedNovelWindow && novels.Count > 0 &&
                episodesByNovel.TryGetValue(novels[0].Id, out var detachedEps) &&
                detachedEps.Count > 0)
            {
                var preferredEp = Settings.TreeNavigation.LastEpisodeIdByNovel.TryGetValue(novels[0].Id, out var lastEpId)
                    ? detachedEps.FirstOrDefault(e => string.Equals(e.Id, lastEpId, StringComparison.Ordinal))
                    : null;
                Repository.EnsureEpisodeBodyLoaded(novels[0], preferredEp ?? detachedEps[0]);
            }
            else
            {
                PreloadInitialEpisodeBody(novels, episodesByNovel, standalone, hiddenSnapshot, savedSelectedKey);
            }

            bool hasGemini = SecretStore.HasSecret(SecretKeys.GeminiApiKey);
            bool hasNano = SecretStore.HasSecret(SecretKeys.NanoBananaApiKey);
            return new WorkspaceLoadSnapshot(assets, novels, episodesByNovel, standalone, hasGemini, hasNano);
        }, ct);

        if (ct.IsCancellationRequested || IsWorkspaceLoaded)
        {
            return;
        }

        _suppressAutoSave = true;
        try
        {
            ReferenceAssets.Clear();
            foreach (var asset in snapshot.Assets)
            {
                ReferenceAssets.Add(new ReferenceAssetViewModel(asset, Paths));
            }

            Novels.Clear();
            foreach (var novel in snapshot.Novels)
            {
                Novels.Add(new NovelItemViewModel(novel));
            }

            _episodesByNovelId.Clear();
            foreach (var kv in snapshot.VisibleNovelEpisodes)
            {
                _episodesByNovelId[kv.Key] = kv.Value;
            }

            _standaloneEpisodes.Clear();
            _standaloneEpisodes.AddRange(snapshot.StandaloneEpisodes);

            RebuildExplorerTree();
            RestoreInitialSelectionFromTreeState();
            ApplySecretStatuses(snapshot.HasGeminiKey, snapshot.HasNanoBananaKey);
            _assetsCollectionsDirty = true;
            if (IsAssetsActive)
            {
                EnsureAssetsCollectionsLoaded();
            }
            IsWorkspaceLoaded = true;
            StatusMessage = LocalizationService.Instance.Get("Main.Status.Ready");
        }
        finally
        {
            _suppressAutoSave = false;
        }

        RelayCommand.RaiseCanExecuteChanged();
    }

    private void PreloadInitialEpisodeBody(
        List<NovelProject> novels,
        Dictionary<string, List<NovelEpisode>> episodesByNovel,
        List<NovelEpisode> standalone,
        HashSet<string> hiddenIds,
        string? savedSelectedKey)
    {
        if (!string.IsNullOrWhiteSpace(savedSelectedKey))
        {
            if (savedSelectedKey.StartsWith("standalone:", StringComparison.Ordinal))
            {
                var epId = savedSelectedKey["standalone:".Length..];
                var ep = standalone.FirstOrDefault(e => e.Id == epId);
                if (ep is not null)
                {
                    Repository.EnsureEpisodeBodyLoaded(null, ep);
                    return;
                }
            }
            else if (savedSelectedKey.StartsWith("episode:", StringComparison.Ordinal))
            {
                var parts = savedSelectedKey.Split(':', 3);
                if (parts.Length == 3 &&
                    episodesByNovel.TryGetValue(parts[1], out var list))
                {
                    var owner = novels.FirstOrDefault(n => n.Id == parts[1]);
                    var ep = list.FirstOrDefault(e => e.Id == parts[2]);
                    if (owner is not null && ep is not null)
                    {
                        Repository.EnsureEpisodeBodyLoaded(owner, ep);
                        return;
                    }
                }
            }
        }

        var firstVisible = novels.FirstOrDefault(n => !hiddenIds.Contains(n.Id));
        if (firstVisible is not null &&
            episodesByNovel.TryGetValue(firstVisible.Id, out var firstList) &&
            firstList.Count > 0)
        {
            Repository.EnsureEpisodeBodyLoaded(firstVisible, firstList[0]);
            return;
        }

        if (standalone.Count > 0)
        {
            Repository.EnsureEpisodeBodyLoaded(null, standalone[0]);
        }
    }

    private void LoadInitialData(bool readOnlyProbe)
    {
        _suppressAutoSave = true;
        try
        {
            LoadTreeNavigationSettingsIntoMemory();

            ReferenceAssets.Clear();
            foreach (var asset in Repository.LoadReferenceAssets())
            {
                ReferenceAssets.Add(new ReferenceAssetViewModel(asset, Paths));
            }

            Novels.Clear();
            var allLoadedNovels = SortNovelsBySavedDisplayOrder(Repository.LoadAllNovels(readOnly: readOnlyProbe));
            var loadedNovels = IsDetachedNovelWindow
                ? allLoadedNovels.Where(n => string.Equals(n.Id, _detachedNovelId, StringComparison.Ordinal)).ToList()
                : allLoadedNovels;
            var standalone = IsDetachedNovelWindow
                ? new List<NovelEpisode>()
                : Repository.LoadStandaloneEpisodes(readOnly: readOnlyProbe, loadBodies: false);

            _episodesByNovelId.Clear();
            _standaloneEpisodes.Clear();
            _standaloneEpisodes.AddRange(standalone);

            foreach (var novel in loadedNovels)
            {
                Novels.Add(new NovelItemViewModel(novel));
                if (IsDetachedNovelWindow || !_hiddenNovelIds.Contains(novel.Id))
                {
                    _episodesByNovelId[novel.Id] = Repository.LoadEpisodesForNovel(novel, readOnly: readOnlyProbe, loadBodies: false);
                }
            }

            if (!IsDetachedNovelWindow && Novels.Count == 0 && _standaloneEpisodes.Count == 0 && !readOnlyProbe)
            {
                var (starterNovel, starterEpisode) = CreateStarterNovelData();
                Novels.Add(new NovelItemViewModel(starterNovel));
                _episodesByNovelId[starterNovel.Id] = [starterEpisode];
            }

            RebuildExplorerTree();
            RestoreInitialSelectionFromTreeState();
            _assetsCollectionsDirty = true;
            RefreshSecretStatuses();
        }
        finally
        {
            _suppressAutoSave = false;
        }
    }

    private (NovelProject Novel, NovelEpisode FirstEpisode) CreateStarterNovelData()
    {
        var loc = LocalizationService.Instance;
        var chapter1 = new NovelChapter { Order = 0, ChapterNumber = 1, Title = loc.Get("Default.StarterChapterTitle") };
        var novel = new NovelProject
        {
            Title = loc.Get("Default.StarterNovelTitle"),
            Genre = loc.Get("Default.StarterNovelGenre"),
            Synopsis = loc.Get("Default.StarterNovelSynopsis"),
            Chapters = [chapter1],
            Bible = new StoryBible
            {
                StyleGuide = Settings.DefaultNovelStyle,
                ArtStyleHint = Settings.DefaultArtStyleHint
            }
        };
        Repository.SaveNovel(novel, []);

        var ep1 = new NovelEpisode
        {
            NovelId = novel.Id,
            ChapterId = chapter1.Id,
            EpisodeNumber = 1,
            Title = loc.Get("Default.StarterEpisodeTitle"),
            TargetWordCount = Settings.DefaultEpisodeWordCount,
            OutlineMemo = loc.Get("Default.StarterEpisodeOutline")
        };
        Repository.SaveEpisode(novel, ep1);
        return (novel, ep1);
    }

    private void LoadSelectedNovelWorkspace()
    {
        CurrentChapters.Clear();
        CurrentEpisodes.Clear();
        ConsistencyIssues.Clear();
        ConsistencySummary = string.Empty;

        if (SelectedNovel is null)
        {
            BibleCharacters.Clear();
            BibleRelationships.Clear();
            BibleLoreEntries.Clear();
            BibleForeshadowings.Clear();
            BibleTimelineEvents.Clear();
            PendingSettingCandidates.Clear();
            SelectedChapterForManagement = null;
            SelectedCharacter = null;
            SelectedLore = null;
            SelectedForeshadowing = null;
            UpdatePendingCandidatesCountFast();
            RebuildEpisodeChapterChoices();
            if (SelectedEpisode is not null && !SelectedEpisode.Model.IsStandalone)
            {
                SelectedEpisode = null;
            }
            return;
        }

        var novel = SelectedNovel.Model;
        foreach (var ch in novel.Chapters.OrderBy(c => c.Order))
        {
            var chVm = new ChapterItemViewModel(ch);
            chVm.PropertyChanged += (_, _) =>
            {
                MarkNovelDirty();
                RebuildEpisodeChapterChoices();
            };
            CurrentChapters.Add(chVm);
        }
        SelectedChapterForManagement = CurrentChapters.FirstOrDefault();
        RebuildEpisodeChapterChoices();

        var episodes = GetOrLoadCachedEpisodes(novel);
        foreach (var ep in episodes)
        {
            var chName = string.IsNullOrWhiteSpace(ep.ChapterId)
                ? LocalizationService.Instance.Get("Common.Uncategorized")
                : novel.Chapters.FirstOrDefault(c => c.Id == ep.ChapterId)?.DisplayTitle ?? LocalizationService.Instance.Get("Common.Uncategorized");
            CurrentEpisodes.Add(new EpisodeItemViewModel(ep, chName));
        }

        var prevSuppress = _suppressAutoSave;
        _suppressAutoSave = true;
        try
        {
            if (_suppressAutoSelectEpisodeOnNovelSwitch)
            {
                SelectedEpisode = null;
            }
            else
            {
                var preferred = _pendingEpisodeToSelectOnNovelSwitch ?? ResolveLastWorkedEpisodeForNovel(novel);
                if (preferred is not null)
                {
                    SelectedEpisode = CurrentEpisodes.FirstOrDefault(e => ReferenceEquals(e.Model, preferred) || e.Id == preferred.Id)
                        ?? CurrentEpisodes.FirstOrDefault();
                }
                else
                {
                    SelectedEpisode = CurrentEpisodes.FirstOrDefault();
                }
            }
        }
        finally
        {
            _suppressAutoSave = prevSuppress;
        }

        UpdatePendingCandidatesCountFast();
    }

    private void LoadSelectedEpisodeIntoEditor()
    {
        CurrentIllustrations.Clear();
        EnsureEpisodeChapterChoicesUpToDate();

        if (SelectedEpisode is not null)
        {
            var ownerNovel = GetRealOwnerNovel(SelectedEpisode.Model);
            Repository.EnsureEpisodeBodyLoaded(ownerNovel, SelectedEpisode.Model);
            var synced = EpisodeImageSyncService.SyncEpisodeSlots(Paths, ownerNovel, SelectedEpisode.Model);
            if (synced.AnyChanges && !_suppressAutoSave && !_readOnlyProbe)
            {
                Repository.SaveEpisode(ownerNovel, SelectedEpisode.Model);
            }
            SelectedEpisode.NotifyChanged();
            NotifyTreeNodeUpdatedForEpisode(SelectedEpisode.Model);
            foreach (var slot in SelectedEpisode.Model.Illustrations.OrderBy(s => s.Order))
            {
                CurrentIllustrations.Add(CreateSlotViewModel(slot));
            }
            RestorePersistedRedundancyCheckForEpisode(SelectedEpisode.Model);
        }

        SelectedIllustration = CurrentIllustrations.FirstOrDefault();
        EditorSelectedText = string.Empty;

        OnPropertyChanged(nameof(EpisodeTitle));
        OnPropertyChanged(nameof(EpisodeNumber));
        OnPropertyChanged(nameof(EpisodeChapterId));
        OnPropertyChanged(nameof(EpisodeStatus));
        OnPropertyChanged(nameof(EpisodeOutlineMemo));
        OnPropertyChanged(nameof(EpisodeBodyText));
        OnPropertyChanged(nameof(EpisodeSummary));
        OnPropertyChanged(nameof(EpisodeKeyEventsAndChanges));
        OnPropertyChanged(nameof(EpisodeTargetWordCount));
        OnPropertyChanged(nameof(CurrentWordCountText));
        if (IsWritingActive && IsQuickBibleSideActive)
        {
            OnPropertyChanged(nameof(QuickStoryBibleText));
        }

        if (IsPreviewActive)
        {
            RefreshPreview();
        }
        if (IsIllustrationsActive && IsIllustrationRightPlacementActive)
        {
            RebuildIllustrationPlacementItems();
        }
    }

    private IllustrationSlotViewModel CreateSlotViewModel(IllustrationSlot slot)
    {
        var vm = new IllustrationSlotViewModel(
            slot,
            Paths,
            () => SelectedEpisode?.Model.IsStandalone == true ? null : GetRealOwnerNovel(SelectedEpisode?.Model)?.FolderName,
            () => SelectedEpisode?.Model.FolderName ?? string.Empty);
        vm.PropertyChanged += (_, _) => MarkEpisodeDirty();
        return vm;
    }

    public void CreateNewNovel()
    {
        SaveCurrentEpisodeIfDirty();
        SaveCurrentNovelIfDirty();

        var loc = LocalizationService.Instance;
        var ch1 = new NovelChapter { Order = 0, ChapterNumber = 1, Title = string.Empty };
        var novel = new NovelProject
        {
            Title = loc.Format("Default.NewNovelTitle", Novels.Count + 1),
            Author = Settings.DefaultAuthor ?? string.Empty,
            Genre = Settings.DefaultGenre ?? string.Empty,
            Synopsis = Settings.DefaultSynopsis ?? string.Empty,
            Chapters = [ch1],
            Bible = new StoryBible
            {
                WorldSetting = Settings.DefaultWorldSetting ?? string.Empty,
                StyleGuide = Settings.DefaultNovelStyle ?? string.Empty,
                ArtStyleHint = Settings.DefaultArtStyleHint ?? string.Empty
            }
        };
        Repository.SaveNovel(novel, []);
        _episodesByNovelId[novel.Id] = [];

        var vm = new NovelItemViewModel(novel);
        Novels.Insert(0, vm);
        SelectedNovel = vm;
        var novelKey = ExplorerTreeNodeViewModel.BuildNovelKey(novel.Id);
        _expandedNodeKeys.Add(novelKey);
        RebuildExplorerTree(novelKey);
        StatusMessage = loc.Format("Status.NovelCreated", novel.DisplayTitle);
    }

    public void SaveCurrentNovel(bool showStatus)
    {
        if (SelectedNovel is null || IsNovelLockedByBatch(SelectedNovel.Id)) return;
        var episodes = _episodesByNovelId.TryGetValue(SelectedNovel.Id, out var cached)
            ? cached
            : CurrentEpisodes.Select(e => e.Model).ToList();
        Repository.SaveNovel(SelectedNovel.Model, episodes);
        _isCurrentNovelDirty = false;
        SelectedNovel.NotifyChanged();
        NotifyTreeNodeUpdatedForNovel(SelectedNovel.Model);
        if (IsWritingActive && IsQuickBibleSideActive)
        {
            OnPropertyChanged(nameof(QuickStoryBibleText));
        }
        if (showStatus)
        {
            StatusMessage = LocalizationService.Instance.Format("Status.NovelSaved", SelectedNovel.DisplayTitle);
        }
    }

    private void DeleteCurrentNovel()
    {
        if (SelectedNovel is null) return;
        DeleteNovel(SelectedNovel);
    }

    private void OpenCurrentNovelFolder()
    {
        if (IsSelectedEpisodeStandalone)
        {
            OpenFolderInExplorer(Paths.StandaloneEpisodesDirectory);
            return;
        }
        if (SelectedNovel is null) return;
        SaveCurrentNovelIfDirty();
        OpenFolderInExplorer(Paths.GetNovelDirectory(SelectedNovel.Model.FolderName));
    }

    public void CreateNewEpisode()
    {
        if (SelectedNovel is null)
        {
            CreateStandaloneEpisode();
            return;
        }

        var targetChapterId = SelectedEpisode is not null && !SelectedEpisode.Model.IsStandalone
            ? SelectedEpisode.ChapterId
            : SelectedChapterForManagement?.Id
              ?? SelectedNovel.Model.Chapters.FirstOrDefault()?.Id
              ?? string.Empty;
        CreateNewEpisodeInChapter(targetChapterId);
    }

    public void CreateNewEpisodeInChapter(string targetChapterId)
    {
        if (SelectedNovel is null)
        {
            CreateStandaloneEpisode();
            return;
        }

        SaveCurrentEpisodeIfDirty();

        var cached = GetOrLoadCachedEpisodes(SelectedNovel.Model);
        var nextNum = cached.Count == 0 ? 1 : cached.Max(e => e.EpisodeNumber) + 1;
        var normalizedChapterId = targetChapterId ?? string.Empty;
        var sameGroup = cached.Where(e => string.Equals(e.ChapterId ?? string.Empty, normalizedChapterId, StringComparison.Ordinal)).ToList();
        var nextSortOrder = sameGroup.Count == 0 ? 0 : sameGroup.Max(e => e.SortOrder ?? (sameGroup.Count - 1)) + 1;

        var loc = LocalizationService.Instance;
        var ep = new NovelEpisode
        {
            NovelId = SelectedNovel.Id,
            ChapterId = normalizedChapterId,
            EpisodeNumber = nextNum,
            SortOrder = nextSortOrder,
            Title = loc.Format("Common.EpisodeNumberLabel", nextNum),
            TargetWordCount = Settings.DefaultEpisodeWordCount
        };
        Repository.SaveEpisode(SelectedNovel.Model, ep);
        cached.Add(ep);

        var chTitle = string.IsNullOrWhiteSpace(ep.ChapterId)
            ? loc.Get("Common.Uncategorized")
            : SelectedNovel.Model.Chapters.FirstOrDefault(c => c.Id == ep.ChapterId)?.DisplayTitle ?? loc.Get("Common.Uncategorized");
        var vm = new EpisodeItemViewModel(ep, chTitle);
        CurrentEpisodes.Add(vm);
        SelectedEpisode = vm;
        RebuildExplorerTree(ExplorerTreeNodeViewModel.BuildEpisodeKey(ep));
        ActiveTab = "Writing";
        StatusMessage = loc.Format("Status.StoryCreated", ep.DisplayTitle);
    }

    public void SaveCurrentEpisode(bool showStatus)
    {
        if (SelectedEpisode is null) return;
        var ownerNovel = GetRealOwnerNovel(SelectedEpisode.Model);
        if (ownerNovel is not null && IsNovelLockedByBatch(ownerNovel.Id)) return;
        Repository.SaveEpisode(ownerNovel, SelectedEpisode.Model);
        SaveRevisionStateIfDirty();
        _isCurrentEpisodeDirty = false;
        SelectedEpisode.NotifyChanged();
        NotifyTreeNodeUpdatedForEpisode(SelectedEpisode.Model);
        if (Settings.AutoExportPreviewOnSave && (IsPreviewActive || showStatus))
        {
            var effectiveNovel = GetEffectiveNovelContext(SelectedEpisode.Model);
            ExportService.WriteEpisodePreviewHtml(
                effectiveNovel,
                SelectedEpisode.Model,
                Settings.PreviewVerticalWriting,
                Settings.BodyFontFamily,
                Settings.PreviewFontSize,
                ThemeService.IsDarkActive,
                Settings.ParagraphIndent);
        }
        if (showStatus)
        {
            StatusMessage = LocalizationService.Instance.Format("Status.StorySaved", SelectedEpisode.DisplayTitle);
        }
    }

    private void DuplicateCurrentEpisode()
    {
        if (SelectedEpisode is null) return;
        DuplicateEpisode(SelectedEpisode);
    }

    private void DeleteCurrentEpisode()
    {
        if (SelectedEpisode is null) return;
        DeleteEpisode(SelectedEpisode);
    }

    private void OpenCurrentEpisodeFolder()
    {
        if (SelectedEpisode is null) return;
        SaveCurrentEpisodeIfDirty();
        var ownerNovel = GetRealOwnerNovel(SelectedEpisode.Model);
        OpenFolderInExplorer(Paths.GetEpisodeDirectory(ownerNovel?.FolderName, SelectedEpisode.Model.FolderName));
    }

    private void AddChapter()
    {
        if (SelectedNovel is null) return;
        NovelStructureOrder.EnsureChapterNumbersInitialized(SelectedNovel.Model);
        var nextOrder = SelectedNovel.Model.Chapters.Count;
        var nextChapterNum = SelectedNovel.Model.Chapters.Count == 0 ? 1 : SelectedNovel.Model.Chapters.Max(c => c.EffectiveChapterNumber) + 1;
        var ch = new NovelChapter { Order = nextOrder, ChapterNumber = nextChapterNum, Title = string.Empty };
        SelectedNovel.Model.Chapters.Add(ch);
        var vm = new ChapterItemViewModel(ch);
        vm.PropertyChanged += (_, _) =>
        {
            MarkNovelDirty();
            RebuildEpisodeChapterChoices();
        };
        CurrentChapters.Add(vm);
        SelectedChapterForManagement = vm;
        RebuildEpisodeChapterChoices();
        SaveCurrentNovel(showStatus: false);
        RebuildExplorerTree(ExplorerTreeNodeViewModel.BuildChapterKey(SelectedNovel.Id, ch.Id));
        StatusMessage = LocalizationService.Instance.Format("Status.ChapterAdded", ch.DisplayTitle);
    }

    private void DeleteSelectedChapter()
    {
        if (SelectedNovel is null || SelectedChapterForManagement is null) return;
        if (CurrentChapters.Count <= 1)
        {
            MessageBox.Show(
                LocalizationService.Instance.Get("Dialog.DeleteChapter.MinOneBody"),
                LocalizationService.Instance.Get("Dialog.DeleteChapter.MinOneTitle"),
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var target = SelectedChapterForManagement;
        var fallback = CurrentChapters.First(c => c.Id != target.Id);
        foreach (var ep in CurrentEpisodes.Where(e => e.ChapterId == target.Id))
        {
            ep.Model.ChapterId = fallback.Id;
            Repository.SaveEpisode(SelectedNovel.Model, ep.Model);
            ep.NotifyChanged(fallback.DisplayTitle);
        }

        SelectedNovel.Model.Chapters.Remove(target.Model);
        CurrentChapters.Remove(target);
        ReorderChapters();
        SelectedChapterForManagement = CurrentChapters.FirstOrDefault();
        RebuildEpisodeChapterChoices();
        SaveCurrentNovel(showStatus: false);
        RebuildExplorerTree();
        StatusMessage = LocalizationService.Instance.Format("Status.ChapterDeleted", target.DisplayTitle, fallback.DisplayTitle);
    }

    private void MoveSelectedChapter(int delta)
    {
        if (SelectedNovel is null || SelectedChapterForManagement is null) return;
        var idx = CurrentChapters.IndexOf(SelectedChapterForManagement);
        var targetIdx = idx + delta;
        if (idx < 0 || targetIdx < 0 || targetIdx >= CurrentChapters.Count) return;

        CurrentChapters.Move(idx, targetIdx);
        SelectedNovel.Model.Chapters.Clear();
        for (var i = 0; i < CurrentChapters.Count; i++)
        {
            CurrentChapters[i].Order = i;
            SelectedNovel.Model.Chapters.Add(CurrentChapters[i].Model);
        }
        RebuildEpisodeChapterChoices();
        SaveCurrentNovel(showStatus: false);
        RebuildExplorerTree();
    }

    private void ReorderChapters()
    {
        for (var i = 0; i < CurrentChapters.Count; i++)
        {
            CurrentChapters[i].Order = i;
        }
    }

    private async Task RunBusyAsync(string message, Func<CancellationToken, Task> action)
    {
        _busyCts?.Dispose();
        _busyCts = new CancellationTokenSource();
        IsBusy = true;
        BusyMessage = message;
        RelayCommand.RaiseCanExecuteChanged();
        try
        {
            await action(_busyCts.Token);
        }
        finally
        {
            IsBusy = false;
            BusyMessage = string.Empty;
            RelayCommand.RaiseCanExecuteChanged();
        }
    }

    private void OnAiGenerationStatusUpdated(object? sender, string status)
    {
        if ((!IsBusy && !IsConsultationModeBusy && !IsPlotGrowthBusy) || string.IsNullOrWhiteSpace(status)) return;
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.HasShutdownStarted && !dispatcher.HasShutdownFinished && dispatcher.Thread.IsAlive && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(() =>
            {
                if (IsBusy) BusyMessage = status;
                if (IsConsultationModeBusy) ConsultationModeStatusBanner = status;
                if (IsPlotGrowthBusy) PlotGrowthStatusBanner = status;
            });
        }
        else
        {
            if (IsBusy) BusyMessage = status;
            if (IsConsultationModeBusy) ConsultationModeStatusBanner = status;
            if (IsPlotGrowthBusy) PlotGrowthStatusBanner = status;
        }
    }

    private string AppendAiGenerationWarning(string baseStatus)
    {
        if (AiService is IAiGenerationStatusReporter reporter && !string.IsNullOrWhiteSpace(reporter.LastGenerationWarning))
        {
            return baseStatus + LocalizationService.Instance.Format("Status.AiWarningSuffix", reporter.LastGenerationWarning);
        }
        return baseStatus;
    }

    private void CancelBusyOperation()
    {
        _busyCts?.Cancel();
        StatusMessage = LocalizationService.Instance.Get("Main.Status.Canceling");
    }

    private void HandleAsyncError(Exception ex)
    {
        if (ex is OperationCanceledException)
        {
            StatusMessage = LocalizationService.Instance.Get("Main.Status.Canceled");
            return;
        }

        StatusMessage = LocalizationService.Instance.Format("Main.Status.ErrorPrefix", ex.Message);
        MessageBox.Show(ex.Message, LocalizationService.Instance.Get("App.Title"), MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private static void OpenFolderInExplorer(string path)
    {
        if (!Directory.Exists(path))
        {
            Directory.CreateDirectory(path);
        }
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
    }
}
