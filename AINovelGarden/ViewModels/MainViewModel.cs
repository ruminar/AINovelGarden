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
    public IReadOnlyList<string> AssetScopeFilters { get; } = ["すべて", "この作品の参考画像", "全作品共通"];
    public IReadOnlyList<ThemeModeOption> ThemeModeOptions { get; } =
    [
        new(AppThemeMode.System, "🖥 システム連動"),
        new(AppThemeMode.Light, "☀ ライト"),
        new(AppThemeMode.Dark, "🌙 ダーク")
    ];
    public IReadOnlyList<BodyFontOption> BodyFontOptions { get; } =
    [
        new(NovelFontFamilyKind.Mincho, "明朝体"),
        new(NovelFontFamilyKind.Gothic, "ゴシック体")
    ];
    public IReadOnlyList<ExportIndentOption> ExportIndentOptions { get; } =
    [
        new(ExportIndentMode.AutoByFormat, "自動（青空文庫＝縦書き／テキスト＝横書き）"),
        new(ExportIndentMode.Vertical, "縦書きの字下げ設定を適用"),
        new(ExportIndentMode.Horizontal, "横書きの字下げ設定を適用"),
        new(ExportIndentMode.PreserveOriginal, "原稿のまま出力（字下げ変換なし）")
    ];

    // Events for View code-behind
    public event EventHandler<PreviewNavigationTarget>? PreviewTargetUpdated;
    public event EventHandler<PreviewAppearanceState>? PreviewAppearanceChanged;
    public event EventHandler<string>? InsertTextAtCaretRequested;
    public Func<Task>? CheckForUpdatesHandlerAsync { get; set; }

    private string _activeTab = "Writing";
    public string ActiveTab
    {
        get => _activeTab;
        set
        {
            if (SetProperty(ref _activeTab, value))
            {
                OnPropertyChanged(nameof(IsWritingActive));
                OnPropertyChanged(nameof(IsBibleActive));
                OnPropertyChanged(nameof(IsIllustrationsActive));
                OnPropertyChanged(nameof(IsPreviewActive));
                OnPropertyChanged(nameof(IsAssetsActive));
                OnPropertyChanged(nameof(IsSettingsActive));

                if (value == "Preview")
                {
                    RefreshPreview();
                }
                else if (value == "Writing")
                {
                    if (IsQuickBibleSideActive)
                    {
                        OnPropertyChanged(nameof(QuickStoryBibleText));
                    }
                }
                else if (value == "Bible")
                {
                    RefreshPendingCandidates();
                }
                else if (value == "Assets")
                {
                    RefreshFilteredReferenceAssets();
                }
            }
        }
    }

    public bool IsWritingActive => ActiveTab == "Writing";
    public bool IsBibleActive => ActiveTab == "Bible";
    public bool IsIllustrationsActive => ActiveTab == "Illustrations";
    public bool IsPreviewActive => ActiveTab == "Preview";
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
                OnPropertyChanged(nameof(IsQuickBibleSideActive));
                if (value == "QuickBible")
                {
                    OnPropertyChanged(nameof(QuickStoryBibleText));
                }
            }
        }
    }

    public bool IsAiWriteSideActive => ActiveEditorSideTab == "AiWrite";
    public bool IsConsultSideActive => ActiveEditorSideTab == "Consult";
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

    private string _statusMessage = "準備完了 — 小説を選んで執筆を始めましょう。";
    public string StatusMessage
    {
        get => _statusMessage;
        set => SetProperty(ref _statusMessage, value);
    }

    private bool _isBusy;
    public bool IsBusy
    {
        get => _isBusy;
        set => SetProperty(ref _isBusy, value);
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

    private List<NovelEpisode>? _preloadedEpisodesForSelectedNovel;

    private CancellationTokenSource? _busyCts;

    private NovelItemViewModel? _selectedNovel;
    public NovelItemViewModel? SelectedNovel
    {
        get => _selectedNovel;
        set
        {
            if (_selectedNovel == value) return;
            if (_selectedNovel is not null && !_suppressAutoSave)
            {
                SaveCurrentEpisode(showStatus: false);
                SaveCurrentNovel(showStatus: false);
            }

            if (SetProperty(ref _selectedNovel, value))
            {
                LoadSelectedNovelWorkspace();
                OnPropertyChanged(nameof(HasSelectedNovel));
                OnPropertyChanged(nameof(NovelTitle));
                OnPropertyChanged(nameof(NovelAuthor));
                OnPropertyChanged(nameof(NovelGenre));
                OnPropertyChanged(nameof(NovelSynopsis));
                OnPropertyChanged(nameof(BibleWorldSetting));
                OnPropertyChanged(nameof(BibleStyleGuide));
                OnPropertyChanged(nameof(BibleArtStyleHint));
                OnPropertyChanged(nameof(QuickStoryBibleText));
                RefreshFilteredReferenceAssets();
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
                SaveCurrentEpisode(showStatus: false);
            }

            if (SetProperty(ref _selectedEpisode, value))
            {
                LoadSelectedEpisodeIntoEditor();
                OnPropertyChanged(nameof(HasSelectedEpisode));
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
            OnPropertyChanged();
            SelectedEpisode.NotifyChanged();
        }
    }

    public int EpisodeNumber
    {
        get => SelectedEpisode?.Model.EpisodeNumber ?? 1;
        set
        {
            if (SelectedEpisode is null || SelectedEpisode.Model.EpisodeNumber == value) return;
            SelectedEpisode.Model.EpisodeNumber = Math.Max(1, value);
            OnPropertyChanged();
            SelectedEpisode.NotifyChanged();
        }
    }

    public string? EpisodeChapterId
    {
        get => SelectedEpisode?.Model.ChapterId;
        set
        {
            if (SelectedEpisode is null || value is null || SelectedEpisode.Model.ChapterId == value) return;
            SelectedEpisode.Model.ChapterId = value;
            OnPropertyChanged();
            var chTitle = SelectedNovel?.Model.Chapters.FirstOrDefault(c => c.Id == value)?.DisplayTitle ?? "未分類";
            SelectedEpisode.NotifyChanged(chTitle);
        }
    }

    public EpisodeStatus EpisodeStatus
    {
        get => SelectedEpisode?.Model.Status ?? EpisodeStatus.Drafting;
        set
        {
            if (SelectedEpisode is null || SelectedEpisode.Model.Status == value) return;
            SelectedEpisode.Model.Status = value;
            OnPropertyChanged();
            SelectedEpisode.NotifyChanged();
        }
    }

    public string EpisodeOutlineMemo
    {
        get => SelectedEpisode?.Model.OutlineMemo ?? string.Empty;
        set
        {
            if (SelectedEpisode is null || SelectedEpisode.Model.OutlineMemo == value) return;
            SelectedEpisode.Model.OutlineMemo = value;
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
            OnPropertyChanged();
            OnPropertyChanged(nameof(CurrentWordCountText));
            SelectedEpisode.NotifyChanged();
        }
    }

    public string EpisodeSummary
    {
        get => SelectedEpisode?.Model.Summary ?? string.Empty;
        set
        {
            if (SelectedEpisode is null || SelectedEpisode.Model.Summary == value) return;
            SelectedEpisode.Model.Summary = value;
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
            OnPropertyChanged();
        }
    }

    public int EpisodeTargetWordCount
    {
        get => SelectedEpisode?.Model.TargetWordCount ?? Settings.DefaultEpisodeWordCount;
        set
        {
            if (SelectedEpisode is null || SelectedEpisode.Model.TargetWordCount == value) return;
            SelectedEpisode.Model.TargetWordCount = Math.Clamp(value, 300, 30000);
            OnPropertyChanged();
        }
    }

    public string CurrentWordCountText => $"約 {NovelExportService.CountReadableChars(EpisodeBodyText):N0} 文字";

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
        ? $"選択中: {EditorSelectedText.Length}文字（部分修正できます）"
        : "本文の一部を選択すると部分修正が使えます";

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

            var otherEpisodes = CurrentEpisodes
                .Select(e => e.Model)
                .Where(e => e.Id != SelectedEpisode?.Id)
                .ToList();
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

    // Story Bible commands
    public ICommand AddCharacterCommand { get; }
    public ICommand DeleteCharacterCommand { get; }
    public ICommand ImportCharacterReferenceAssetCommand { get; }
    public ICommand AddRelationshipCommand { get; }
    public ICommand DeleteRelationshipCommand { get; }
    public ICommand AddLoreEntryCommand { get; }
    public ICommand DeleteLoreEntryCommand { get; }
    public ICommand AddForeshadowingCommand { get; }
    public ICommand DeleteForeshadowingCommand { get; }
    public ICommand AddTimelineEventCommand { get; }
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
    public ICommand OpenDataFolderCommand { get; }
    public ICommand CheckForUpdatesCommand { get; }

    private readonly bool _readOnlyProbe;

    public MainViewModel(
        PortablePathService paths,
        INovelAiService? aiService = null,
        INanoBananaImageService? imageService = null,
        ISecretStore? secretStore = null,
        bool readOnlyProbe = false,
        AppSettings? preloadedSettings = null,
        bool deferWorkspaceLoad = false)
    {
        _readOnlyProbe = readOnlyProbe;
        Paths = paths;
        Repository = new WorkspaceRepository(paths);
        ExportService = new NovelExportService(paths);
        SecretStore = secretStore ?? new DpapiSecretStore(paths.SecretsFilePath);
        CliRunner = new AntigravityCliRunner(paths);
        AiService = aiService ?? new NovelAiService(CliRunner, SecretStore);
        ImageService = imageService ?? new NanoBananaImageService(paths, CliRunner, SecretStore);

        Settings = preloadedSettings ?? Repository.LoadSettings(readOnly: readOnlyProbe);

        NavigateCommand = new RelayCommand(p => { if (p is string tab) ActiveTab = tab; });
        SwitchEditorSideTabCommand = new RelayCommand(p => { if (p is string tab) ActiveEditorSideTab = tab; });
        SwitchBibleTabCommand = new RelayCommand(p => { if (p is string tab) ActiveBibleTab = tab; });
        CancelBusyCommand = new RelayCommand(CancelBusyOperation, () => IsBusy);

        NewNovelCommand = new RelayCommand(CreateNewNovel);
        SaveNovelCommand = new RelayCommand(() => SaveCurrentNovel(showStatus: true), () => SelectedNovel is not null);
        DeleteNovelCommand = new RelayCommand(DeleteCurrentNovel, () => SelectedNovel is not null);
        OpenNovelFolderCommand = new RelayCommand(OpenCurrentNovelFolder, () => SelectedNovel is not null);

        AddChapterCommand = new RelayCommand(AddChapter, () => SelectedNovel is not null);
        DeleteChapterCommand = new RelayCommand(DeleteSelectedChapter, () => SelectedNovel is not null && SelectedChapterForManagement is not null);
        MoveChapterUpCommand = new RelayCommand(() => MoveSelectedChapter(-1), () => SelectedChapterForManagement is not null);
        MoveChapterDownCommand = new RelayCommand(() => MoveSelectedChapter(1), () => SelectedChapterForManagement is not null);

        NewEpisodeCommand = new RelayCommand(CreateNewEpisode, () => SelectedNovel is not null);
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
        SendConsultationCommand = new AsyncRelayCommand(SendConsultationAsync, () => SelectedNovel is not null && !IsBusy && !IsSendingConsultation, HandleAsyncError);
        AppendConsultationSnippetToOutlineCommand = new RelayCommand(AppendConsultationSnippetToOutline, () => SelectedEpisode is not null && HasSuggestedOutlineSnippet);
        ClearConsultationHistoryCommand = new RelayCommand(ClearConsultationHistory, () => SelectedNovel is not null);
        AnalyzeAndExtractSettingsCommand = new AsyncRelayCommand(AnalyzeAndExtractSettingsAsync, () => SelectedEpisode is not null && !IsBusy, HandleAsyncError);
        CheckConsistencyCurrentCommand = new AsyncRelayCommand(() => CheckConsistencyAsync(allEpisodes: false), () => SelectedEpisode is not null && !IsBusy, HandleAsyncError);
        CheckConsistencyAllCommand = new AsyncRelayCommand(() => CheckConsistencyAsync(allEpisodes: true), () => SelectedNovel is not null && CurrentEpisodes.Count > 0 && !IsBusy, HandleAsyncError);
        JumpToConsistencyIssueCommand = new RelayCommand(p => { if (p is ConsistencyIssue issue) JumpToConsistencyIssue(issue); });

        AddCharacterCommand = new RelayCommand(AddCharacter, () => SelectedNovel is not null);
        DeleteCharacterCommand = new RelayCommand(DeleteSelectedCharacter, () => SelectedCharacter is not null);
        ImportCharacterReferenceAssetCommand = new RelayCommand(ImportCharacterReferenceAsset, () => SelectedCharacter is not null);
        AddRelationshipCommand = new RelayCommand(AddRelationship, () => SelectedNovel is not null);
        DeleteRelationshipCommand = new RelayCommand(p => DeleteRelationship(p as RelationshipItemViewModel));
        AddLoreEntryCommand = new RelayCommand(AddLoreEntry, () => SelectedNovel is not null);
        DeleteLoreEntryCommand = new RelayCommand(DeleteSelectedLore, () => SelectedLore is not null);
        AddForeshadowingCommand = new RelayCommand(AddForeshadowing, () => SelectedNovel is not null);
        DeleteForeshadowingCommand = new RelayCommand(DeleteSelectedForeshadowing, () => SelectedForeshadowing is not null);
        AddTimelineEventCommand = new RelayCommand(AddTimelineEvent, () => SelectedNovel is not null);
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
        OpenDataFolderCommand = new RelayCommand(() => OpenFolderInExplorer(Paths.DataDirectory));
        CheckForUpdatesCommand = new AsyncRelayCommand(CheckForUpdatesAsync, () => !IsCheckingUpdate, HandleAsyncError);

        ThemeService.EffectiveThemeChanged += (_, isDark) =>
        {
            OnPropertyChanged(nameof(IsDarkThemeActive));
            NotifyPreviewAppearanceChanged();
        };

        if (deferWorkspaceLoad)
        {
            StatusMessage = "作品データを読み込んでいます...";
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
        List<NovelEpisode>? FirstNovelEpisodes,
        bool HasGeminiKey,
        bool HasNanoBananaKey);

    public async Task LoadWorkspaceAsync(CancellationToken ct = default)
    {
        if (IsWorkspaceLoaded)
        {
            return;
        }

        WorkspaceLoadSnapshot snapshot = await Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            var assets = Repository.LoadReferenceAssets();
            var novels = Repository.LoadAllNovels(readOnly: _readOnlyProbe);

            List<NovelEpisode>? firstEpisodes = null;
            if (novels.Count == 0 && !_readOnlyProbe)
            {
                var (starterNovel, starterEpisode) = CreateStarterNovelData();
                novels.Add(starterNovel);
                firstEpisodes = [starterEpisode];
            }
            else if (novels.Count > 0)
            {
                firstEpisodes = Repository.LoadEpisodesForNovel(novels[0], readOnly: _readOnlyProbe, loadBodies: false);
                if (firstEpisodes.Count > 0)
                {
                    Repository.EnsureEpisodeBodyLoaded(novels[0], firstEpisodes[0]);
                }
            }

            bool hasGemini = SecretStore.HasSecret(SecretKeys.GeminiApiKey);
            bool hasNano = SecretStore.HasSecret(SecretKeys.NanoBananaApiKey);
            return new WorkspaceLoadSnapshot(assets, novels, firstEpisodes, hasGemini, hasNano);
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

            _preloadedEpisodesForSelectedNovel = snapshot.FirstNovelEpisodes;
            try
            {
                SelectedNovel = Novels.FirstOrDefault();
            }
            finally
            {
                _preloadedEpisodesForSelectedNovel = null;
            }

            RefreshFilteredReferenceAssets();
            ApplySecretStatuses(snapshot.HasGeminiKey, snapshot.HasNanoBananaKey);
            IsWorkspaceLoaded = true;
            StatusMessage = "準備完了 — 小説を選んで執筆を始めましょう。";
        }
        finally
        {
            _suppressAutoSave = false;
        }

        RelayCommand.RaiseCanExecuteChanged();
    }

    private void LoadInitialData(bool readOnlyProbe)
    {
        _suppressAutoSave = true;
        try
        {
            ReferenceAssets.Clear();
            foreach (var asset in Repository.LoadReferenceAssets())
            {
                ReferenceAssets.Add(new ReferenceAssetViewModel(asset, Paths));
            }

            Novels.Clear();
            var loadedNovels = Repository.LoadAllNovels(readOnly: readOnlyProbe);
            foreach (var novel in loadedNovels)
            {
                Novels.Add(new NovelItemViewModel(novel));
            }

            if (Novels.Count == 0 && !readOnlyProbe)
            {
                var (starterNovel, _) = CreateStarterNovelData();
                Novels.Add(new NovelItemViewModel(starterNovel));
            }

            SelectedNovel = Novels.FirstOrDefault();
            RefreshFilteredReferenceAssets();
            RefreshSecretStatuses();
        }
        finally
        {
            _suppressAutoSave = false;
        }
    }

    private (NovelProject Novel, NovelEpisode FirstEpisode) CreateStarterNovelData()
    {
        var chapter1 = new NovelChapter { Order = 0, Title = "第一章　はじまりの庭" };
        var novel = new NovelProject
        {
            Title = "新しい物語",
            Genre = "ファンタジー / 現代ドラマ",
            Synopsis = "ここに作品の構想やあらすじをメモできます。AIと相談しながら世界観や登場人物を育てていきましょう。",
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
            Title = "プロローグ",
            TargetWordCount = Settings.DefaultEpisodeWordCount,
            OutlineMemo = "・舞台となる街の朝の情景\n・主人公が不思議な手紙（または出来事）に出会う\n・物語が動き出す予感で締めくくる"
        };
        Repository.SaveEpisode(novel, ep1);
        return (novel, ep1);
    }

    private void LoadSelectedNovelWorkspace()
    {
        CurrentChapters.Clear();
        CurrentEpisodes.Clear();
        BibleCharacters.Clear();
        BibleRelationships.Clear();
        BibleLoreEntries.Clear();
        BibleForeshadowings.Clear();
        BibleTimelineEvents.Clear();
        ConsultationMessages.Clear();
        ConsistencyIssues.Clear();
        ConsistencySummary = string.Empty;

        if (SelectedNovel is null)
        {
            SelectedEpisode = null;
            return;
        }

        var novel = SelectedNovel.Model;
        foreach (var ch in novel.Chapters.OrderBy(c => c.Order))
        {
            CurrentChapters.Add(new ChapterItemViewModel(ch));
        }
        SelectedChapterForManagement = CurrentChapters.FirstOrDefault();

        var episodes = _preloadedEpisodesForSelectedNovel
            ?? Repository.LoadEpisodesForNovel(novel, readOnly: _readOnlyProbe, loadBodies: false);
        foreach (var ep in episodes)
        {
            var chName = novel.Chapters.FirstOrDefault(c => c.Id == ep.ChapterId)?.DisplayTitle ?? "未分類";
            CurrentEpisodes.Add(new EpisodeItemViewModel(ep, chName));
        }

        foreach (var c in novel.Bible.Characters) BibleCharacters.Add(new CharacterItemViewModel(c));
        foreach (var r in novel.Bible.Relationships) BibleRelationships.Add(new RelationshipItemViewModel(r));
        foreach (var l in novel.Bible.LoreEntries) BibleLoreEntries.Add(new LoreItemViewModel(l));
        foreach (var f in novel.Bible.Foreshadowings) BibleForeshadowings.Add(new ForeshadowingItemViewModel(f));
        foreach (var ev in novel.Bible.TimelineEvents) BibleTimelineEvents.Add(new TimelineEventItemViewModel(ev));
        foreach (var m in novel.ConsultationHistory) ConsultationMessages.Add(m);

        SelectedCharacter = BibleCharacters.FirstOrDefault();
        SelectedLore = BibleLoreEntries.FirstOrDefault();
        SelectedForeshadowing = BibleForeshadowings.FirstOrDefault();

        var prevSuppress = _suppressAutoSave;
        _suppressAutoSave = true;
        try
        {
            SelectedEpisode = CurrentEpisodes.FirstOrDefault();
        }
        finally
        {
            _suppressAutoSave = prevSuppress;
        }

        RefreshPendingCandidates();
        RebuildNovelScopeOptions();
    }

    private void LoadSelectedEpisodeIntoEditor()
    {
        CurrentIllustrations.Clear();

        if (SelectedEpisode is not null && SelectedNovel is not null)
        {
            Repository.EnsureEpisodeBodyLoaded(SelectedNovel.Model, SelectedEpisode.Model);
            SelectedEpisode.NotifyChanged();
            foreach (var slot in SelectedEpisode.Model.Illustrations.OrderBy(s => s.Order))
            {
                CurrentIllustrations.Add(CreateSlotViewModel(slot));
            }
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
        OnPropertyChanged(nameof(QuickStoryBibleText));

        if (IsPreviewActive)
        {
            RefreshPreview();
        }
    }

    private IllustrationSlotViewModel CreateSlotViewModel(IllustrationSlot slot) =>
        new(
            slot,
            Paths,
            () => SelectedNovel?.Model.FolderName ?? string.Empty,
            () => SelectedEpisode?.Model.FolderName ?? string.Empty);

    public void CreateNewNovel()
    {
        if (SelectedNovel is not null)
        {
            SaveCurrentEpisode(showStatus: false);
            SaveCurrentNovel(showStatus: false);
        }

        var ch1 = new NovelChapter { Order = 0, Title = "第一章" };
        var novel = new NovelProject
        {
            Title = $"新しい小説 {Novels.Count + 1}",
            Chapters = [ch1],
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
            ChapterId = ch1.Id,
            EpisodeNumber = 1,
            Title = "第1話",
            TargetWordCount = Settings.DefaultEpisodeWordCount
        };
        Repository.SaveEpisode(novel, ep1);

        var vm = new NovelItemViewModel(novel);
        Novels.Insert(0, vm);
        SelectedNovel = vm;
        StatusMessage = $"新しい作品「{novel.DisplayTitle}」を作成しました。";
    }

    public void SaveCurrentNovel(bool showStatus)
    {
        if (SelectedNovel is null) return;
        Repository.SaveNovel(SelectedNovel.Model, CurrentEpisodes.Select(e => e.Model).ToList());
        SelectedNovel.NotifyChanged();
        OnPropertyChanged(nameof(QuickStoryBibleText));
        if (showStatus)
        {
            StatusMessage = $"作品・設定資料を保存しました（story-bible.md も更新済み）: {SelectedNovel.DisplayTitle}";
        }
    }

    private void DeleteCurrentNovel()
    {
        if (SelectedNovel is null) return;
        var res = MessageBox.Show(
            $"作品「{SelectedNovel.DisplayTitle}」と全エピソード・挿絵を削除しますか？\n（この操作は元に戻せません）",
            "作品の削除",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (res != MessageBoxResult.Yes) return;

        var target = SelectedNovel;
        Repository.DeleteNovel(target.Model);
        _suppressAutoSave = true;
        try
        {
            Novels.Remove(target);
            SelectedNovel = Novels.FirstOrDefault();
        }
        finally
        {
            _suppressAutoSave = false;
        }
        StatusMessage = $"作品「{target.DisplayTitle}」を削除しました。";
    }

    private void OpenCurrentNovelFolder()
    {
        if (SelectedNovel is null) return;
        SaveCurrentNovel(showStatus: false);
        OpenFolderInExplorer(Paths.GetNovelDirectory(SelectedNovel.Model.FolderName));
    }

    public void CreateNewEpisode()
    {
        if (SelectedNovel is null) return;
        SaveCurrentEpisode(showStatus: false);

        var targetChapterId = SelectedEpisode?.ChapterId
                              ?? SelectedChapterForManagement?.Id
                              ?? SelectedNovel.Model.Chapters.First().Id;
        var nextNum = CurrentEpisodes.Count == 0 ? 1 : CurrentEpisodes.Max(e => e.EpisodeNumber) + 1;

        var ep = new NovelEpisode
        {
            NovelId = SelectedNovel.Id,
            ChapterId = targetChapterId,
            EpisodeNumber = nextNum,
            Title = $"第{nextNum}話",
            TargetWordCount = Settings.DefaultEpisodeWordCount
        };
        Repository.SaveEpisode(SelectedNovel.Model, ep);
        var chTitle = SelectedNovel.Model.Chapters.FirstOrDefault(c => c.Id == targetChapterId)?.DisplayTitle ?? "未分類";
        var vm = new EpisodeItemViewModel(ep, chTitle);
        CurrentEpisodes.Add(vm);
        SelectedEpisode = vm;
        ActiveTab = "Writing";
        StatusMessage = $"新しいエピソード「{ep.DisplayTitle}」を作成しました。";
    }

    public void SaveCurrentEpisode(bool showStatus)
    {
        if (SelectedNovel is null || SelectedEpisode is null) return;
        Repository.SaveEpisode(SelectedNovel.Model, SelectedEpisode.Model);
        SelectedEpisode.NotifyChanged();
        if (Settings.AutoExportPreviewOnSave)
        {
            ExportService.WriteEpisodePreviewHtml(
                SelectedNovel.Model,
                SelectedEpisode.Model,
                Settings.PreviewVerticalWriting,
                Settings.BodyFontFamily,
                Settings.PreviewFontSize,
                ThemeService.IsDarkActive,
                Settings.ParagraphIndent);
        }
        if (showStatus)
        {
            StatusMessage = $"エピソード「{SelectedEpisode.DisplayTitle}」を保存しました（body.txt 更新済み）。";
        }
    }

    private void DuplicateCurrentEpisode()
    {
        if (SelectedNovel is null || SelectedEpisode is null) return;
        SaveCurrentEpisode(showStatus: false);

        var src = SelectedEpisode.Model;
        Repository.EnsureEpisodeBodyLoaded(SelectedNovel.Model, src);
        var nextNum = CurrentEpisodes.Max(e => e.EpisodeNumber) + 1;
        var copy = new NovelEpisode
        {
            NovelId = SelectedNovel.Id,
            ChapterId = src.ChapterId,
            EpisodeNumber = nextNum,
            Title = $"{src.DisplayTitle} (コピー)",
            OutlineMemo = src.OutlineMemo,
            BodyText = src.BodyText,
            Summary = src.Summary,
            KeyEventsAndChanges = src.KeyEventsAndChanges,
            TargetWordCount = src.TargetWordCount,
            Status = EpisodeStatus.Drafting
        };
        Repository.SaveEpisode(SelectedNovel.Model, copy);
        var chTitle = SelectedNovel.Model.Chapters.FirstOrDefault(c => c.Id == copy.ChapterId)?.DisplayTitle ?? "未分類";
        var vm = new EpisodeItemViewModel(copy, chTitle);
        CurrentEpisodes.Add(vm);
        SelectedEpisode = vm;
        StatusMessage = $"エピソードを複製しました: {copy.DisplayTitle}";
    }

    private void DeleteCurrentEpisode()
    {
        if (SelectedNovel is null || SelectedEpisode is null) return;
        var res = MessageBox.Show(
            $"エピソード「{SelectedEpisode.EpisodeLabel} {SelectedEpisode.DisplayTitle}」を削除しますか？",
            "エピソードの削除",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (res != MessageBoxResult.Yes) return;

        var target = SelectedEpisode;
        Repository.DeleteEpisode(SelectedNovel.Model, target.Model);
        _suppressAutoSave = true;
        try
        {
            CurrentEpisodes.Remove(target);
            SelectedEpisode = CurrentEpisodes.FirstOrDefault();
        }
        finally
        {
            _suppressAutoSave = false;
        }
        RefreshPendingCandidates();
        StatusMessage = $"エピソード「{target.DisplayTitle}」を削除しました。";
    }

    private void OpenCurrentEpisodeFolder()
    {
        if (SelectedNovel is null || SelectedEpisode is null) return;
        SaveCurrentEpisode(showStatus: false);
        OpenFolderInExplorer(Paths.GetEpisodeDirectory(SelectedNovel.Model.FolderName, SelectedEpisode.Model.FolderName));
    }

    private void AddChapter()
    {
        if (SelectedNovel is null) return;
        var nextOrder = SelectedNovel.Model.Chapters.Count;
        var ch = new NovelChapter { Order = nextOrder, Title = $"第{nextOrder + 1}章" };
        SelectedNovel.Model.Chapters.Add(ch);
        var vm = new ChapterItemViewModel(ch);
        CurrentChapters.Add(vm);
        SelectedChapterForManagement = vm;
        SaveCurrentNovel(showStatus: false);
        StatusMessage = $"章「{ch.DisplayTitle}」を追加しました。";
    }

    private void DeleteSelectedChapter()
    {
        if (SelectedNovel is null || SelectedChapterForManagement is null) return;
        if (CurrentChapters.Count <= 1)
        {
            MessageBox.Show("最低1つの章が必要です。", "章の削除", MessageBoxButton.OK, MessageBoxImage.Information);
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
        SaveCurrentNovel(showStatus: false);
        StatusMessage = $"章「{target.DisplayTitle}」を削除しました（配下の話は「{fallback.DisplayTitle}」へ移動しました）。";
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
        SaveCurrentNovel(showStatus: false);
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

    private void CancelBusyOperation()
    {
        _busyCts?.Cancel();
        StatusMessage = "処理をキャンセルしています...";
    }

    private void HandleAsyncError(Exception ex)
    {
        if (ex is OperationCanceledException)
        {
            StatusMessage = "処理をキャンセルしました。";
            return;
        }

        StatusMessage = $"エラー: {ex.Message}";
        MessageBox.Show(ex.Message, "AINovelGarden", MessageBoxButton.OK, MessageBoxImage.Warning);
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
