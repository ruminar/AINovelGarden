using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows;
using AINovelGarden.Infrastructure;
using AINovelGarden.Models;
using AINovelGarden.Services;
using Microsoft.Win32;

namespace AINovelGarden.ViewModels;

public sealed partial class MainViewModel
{
    // --- Novel & World Properties ---
    public string NovelTitle
    {
        get => SelectedNovel?.Model.Title ?? string.Empty;
        set
        {
            if (SelectedNovel is null || SelectedNovel.Model.Title == value) return;
            SelectedNovel.Model.Title = value;
            MarkNovelDirty();
            OnPropertyChanged();
            SelectedNovel.NotifyChanged();
            NotifyTreeNodeUpdatedForNovel(SelectedNovel.Model);
            OnPropertyChanged(nameof(EpisodeAssignmentBadgeText));
        }
    }

    public string NovelAuthor
    {
        get => SelectedNovel?.Model.Author ?? string.Empty;
        set
        {
            if (SelectedNovel is null || SelectedNovel.Model.Author == value) return;
            SelectedNovel.Model.Author = value;
            MarkNovelDirty();
            OnPropertyChanged();
            SelectedNovel.NotifyChanged();
        }
    }

    public string NovelGenre
    {
        get => SelectedNovel?.Model.Genre ?? string.Empty;
        set
        {
            if (SelectedNovel is null || SelectedNovel.Model.Genre == value) return;
            SelectedNovel.Model.Genre = value;
            MarkNovelDirty();
            OnPropertyChanged();
            SelectedNovel.NotifyChanged();
        }
    }

    public string NovelSynopsis
    {
        get => SelectedNovel?.Model.Synopsis ?? string.Empty;
        set
        {
            if (SelectedNovel is null || SelectedNovel.Model.Synopsis == value) return;
            SelectedNovel.Model.Synopsis = value;
            MarkNovelDirty();
            OnPropertyChanged();
        }
    }

    public string BibleWorldSetting
    {
        get => SelectedNovel?.Model.Bible.WorldSetting ?? string.Empty;
        set
        {
            if (SelectedNovel is null || SelectedNovel.Model.Bible.WorldSetting == value) return;
            SelectedNovel.Model.Bible.WorldSetting = value;
            SelectedNovel.Model.Bible.LastUpdatedAt = DateTimeOffset.Now;
            MarkNovelDirty();
            OnPropertyChanged();
        }
    }

    public string BibleStyleGuide
    {
        get => SelectedNovel?.Model.Bible.StyleGuide ?? string.Empty;
        set
        {
            if (SelectedNovel is null || SelectedNovel.Model.Bible.StyleGuide == value) return;
            SelectedNovel.Model.Bible.StyleGuide = value;
            SelectedNovel.Model.Bible.LastUpdatedAt = DateTimeOffset.Now;
            MarkNovelDirty();
            OnPropertyChanged();
        }
    }

    public string BibleArtStyleHint
    {
        get => SelectedNovel?.Model.Bible.ArtStyleHint ?? string.Empty;
        set
        {
            if (SelectedNovel is null || SelectedNovel.Model.Bible.ArtStyleHint == value) return;
            SelectedNovel.Model.Bible.ArtStyleHint = value;
            SelectedNovel.Model.Bible.LastUpdatedAt = DateTimeOffset.Now;
            MarkNovelDirty();
            OnPropertyChanged();
        }
    }

    // --- Story Bible Selections ---
    private CharacterItemViewModel? _selectedCharacter;
    public CharacterItemViewModel? SelectedCharacter
    {
        get => _selectedCharacter;
        set
        {
            if (SetProperty(ref _selectedCharacter, value))
            {
                OnPropertyChanged(nameof(HasSelectedCharacter));
                RebuildSelectedCharacterReferenceOptions();
            }
        }
    }

    public bool HasSelectedCharacter => SelectedCharacter is not null;

    private LoreItemViewModel? _selectedLore;
    public LoreItemViewModel? SelectedLore
    {
        get => _selectedLore;
        set
        {
            if (SetProperty(ref _selectedLore, value))
            {
                OnPropertyChanged(nameof(HasSelectedLore));
            }
        }
    }

    public bool HasSelectedLore => SelectedLore is not null;

    private ForeshadowingItemViewModel? _selectedForeshadowing;
    public ForeshadowingItemViewModel? SelectedForeshadowing
    {
        get => _selectedForeshadowing;
        set
        {
            if (SetProperty(ref _selectedForeshadowing, value))
            {
                OnPropertyChanged(nameof(HasSelectedForeshadowing));
            }
        }
    }

    public bool HasSelectedForeshadowing => SelectedForeshadowing is not null;

    private int _pendingCandidatesCount;
    public int PendingCandidatesCount => _pendingCandidatesCount;
    public bool HasPendingCandidates => _pendingCandidatesCount > 0;
    public string PendingCandidatesNoticeText => LocalizationService.Instance.Format("Writing.PendingCandidatesNotice", _pendingCandidatesCount);

    internal void UpdatePendingCandidatesCountFast()
    {
        var count = 0;
        foreach (var epVm in CurrentEpisodes)
        {
            foreach (var c in epVm.Model.ExtractedCandidates)
            {
                if (!c.IsAdopted && !c.IsDismissed) count++;
            }
        }
        if (_pendingCandidatesCount != count)
        {
            _pendingCandidatesCount = count;
            OnPropertyChanged(nameof(PendingCandidatesCount));
            OnPropertyChanged(nameof(HasPendingCandidates));
            OnPropertyChanged(nameof(PendingCandidatesNoticeText));
        OnPropertyChanged(nameof(RedundancyTabLabel));
        }
    }

    internal void EnsureBibleCollectionsLoaded()
    {
        if (SelectedNovel is null)
        {
            _bibleSyncedNovelId = null;
            return;
        }

        if (string.Equals(_bibleSyncedNovelId, SelectedNovel.Id, StringComparison.Ordinal))
        {
            RefreshPendingCandidates();
            return;
        }

        var novel = SelectedNovel.Model;
        BibleCharacters.Clear();
        BibleRelationships.Clear();
        BibleLoreEntries.Clear();
        BibleForeshadowings.Clear();
        BibleTimelineEvents.Clear();

        foreach (var c in novel.Bible.Characters)
        {
            var vm = new CharacterItemViewModel(c);
            AttachBibleItemDirtyHandler(vm);
            BibleCharacters.Add(vm);
        }
        foreach (var r in novel.Bible.Relationships)
        {
            var vm = new RelationshipItemViewModel(r);
            AttachRelationshipHandlers(vm);
            BibleRelationships.Add(vm);
        }
        foreach (var l in novel.Bible.LoreEntries)
        {
            var vm = new LoreItemViewModel(l);
            AttachBibleItemDirtyHandler(vm);
            BibleLoreEntries.Add(vm);
        }
        foreach (var f in novel.Bible.Foreshadowings)
        {
            var vm = new ForeshadowingItemViewModel(f);
            AttachBibleItemDirtyHandler(vm);
            BibleForeshadowings.Add(vm);
        }
        foreach (var ev in novel.Bible.TimelineEvents)
        {
            var vm = new TimelineEventItemViewModel(ev);
            AttachTimelineEventHandlers(vm);
            BibleTimelineEvents.Add(vm);
        }

        SelectedCharacter = BibleCharacters.FirstOrDefault();
        SelectedLore = BibleLoreEntries.FirstOrDefault();
        SelectedForeshadowing = BibleForeshadowings.FirstOrDefault();
        RefreshPendingCandidates();
        _bibleSyncedNovelId = SelectedNovel.Id;
    }

    internal void EnsureAssetsCollectionsLoaded()
    {
        if (!_assetsCollectionsDirty) return;
        RebuildNovelScopeOptions();
        RefreshFilteredReferenceAssets();
        _assetsCollectionsDirty = false;
    }

    // --- Reference Assets ---
    private ReferenceAssetViewModel? _selectedReferenceAsset;
    public ReferenceAssetViewModel? SelectedReferenceAsset
    {
        get => _selectedReferenceAsset;
        set
        {
            if (SetProperty(ref _selectedReferenceAsset, value))
            {
                OnPropertyChanged(nameof(HasSelectedReferenceAsset));
            }
        }
    }

    public bool HasSelectedReferenceAsset => SelectedReferenceAsset is not null;

    private AssetScopeFilterKind _selectedAssetScopeFilter = AssetScopeFilterKind.All;
    public AssetScopeFilterKind SelectedAssetScopeFilter
    {
        get => _selectedAssetScopeFilter;
        set
        {
            if (SetProperty(ref _selectedAssetScopeFilter, value))
            {
                RefreshFilteredReferenceAssets();
            }
        }
    }

    public ObservableCollection<ScopeOption> AssetNovelScopeOptions { get; } = [];
    public ObservableCollection<ScopeOption> AssetCharacterScopeOptions { get; } = [];

    // --- Preview & Export ---
    private PreviewNavigationTarget? _currentPreviewTarget;
    public PreviewNavigationTarget? CurrentPreviewTarget
    {
        get => _currentPreviewTarget;
        private set => SetProperty(ref _currentPreviewTarget, value);
    }

    private bool _exportFullNovel;
    public bool ExportFullNovel
    {
        get => _exportFullNovel;
        set => SetProperty(ref _exportFullNovel, value);
    }

    private bool _chooseCustomExportFolder;
    public bool ChooseCustomExportFolder
    {
        get => _chooseCustomExportFolder;
        set => SetProperty(ref _chooseCustomExportFolder, value);
    }

    private bool _hasExportedOnce;
    private string _lastExportSummary = string.Empty;
    public string LastExportSummary
    {
        get => _lastExportSummary;
        set => SetProperty(ref _lastExportSummary, value);
    }

    private string _lastExportDirectory = string.Empty;
    public string LastExportDirectory
    {
        get => _lastExportDirectory;
        set => SetProperty(ref _lastExportDirectory, value);
    }

    private string _aozoraPreviewText = string.Empty;
    public string AozoraPreviewText
    {
        get => _aozoraPreviewText;
        set => SetProperty(ref _aozoraPreviewText, value);
    }

    // --- Settings, Secrets, CLI, Auto-Update ---
    public string PortableDataDirectory => Paths.DataDirectory;
    public string CliWorkspaceDirectory => Paths.CliWorkspaceDirectory;
    public string AppVersionDisplay => App.Version;

    public string UpdateProfileStatusText
    {
        get
        {
            var loc = LocalizationService.Instance;
            if (App.ReleaseProfile is { } profile && App.Installation is not null)
            {
                var mode = profile.Test
                    ? loc.Get("Settings.UpdateProfileTest")
                    : loc.Get("Settings.UpdateProfileRelease");
                return loc.Format("Settings.UpdateProfileSummary", mode, profile.Repository, profile.PublicKeys.Count);
            }
            return loc.Get("Settings.UpdateProfileLocal");
        }
    }

    private bool _isCheckingUpdate;
    public bool IsCheckingUpdate
    {
        get => _isCheckingUpdate;
        set => SetProperty(ref _isCheckingUpdate, value);
    }

    private string _updateStatusMessage = string.Empty;
    public string UpdateStatusMessage
    {
        get => _updateStatusMessage;
        set => SetProperty(ref _updateStatusMessage, value);
    }

    private bool _hasDiagnosedCli;
    private string _cliDiagnosticMessage = string.Empty;
    public string CliDiagnosticMessage
    {
        get => _cliDiagnosticMessage;
        set => SetProperty(ref _cliDiagnosticMessage, value);
    }

    // --- Text AI Provider & Ollama Settings ---
    public TextAiProviderKind TextAiProvider
    {
        get => Settings.TextAiProvider;
        set
        {
            if (Settings.TextAiProvider == value) return;
            Settings.TextAiProvider = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsAntigravityCliSelected));
            OnPropertyChanged(nameof(IsOllamaSelected));
            OnPropertyChanged(nameof(IsGeminiApiSelected));
        }
    }

    public bool IsAntigravityCliSelected => Settings.TextAiProvider == TextAiProviderKind.AntigravityCli;
    public bool IsOllamaSelected => Settings.TextAiProvider == TextAiProviderKind.Ollama;
    public bool IsGeminiApiSelected => Settings.TextAiProvider == TextAiProviderKind.GeminiApi;

    public ObservableCollection<string> OllamaModelNames { get; } = [];

    private bool _hasDiagnosedOllama;
    private string _ollamaDiagnosticMessage = string.Empty;
    public string OllamaDiagnosticMessage
    {
        get => _ollamaDiagnosticMessage;
        set => SetProperty(ref _ollamaDiagnosticMessage, value);
    }

    public string OllamaBaseUrl
    {
        get => Settings.OllamaBaseUrl;
        set
        {
            var normalized = value ?? string.Empty;
            if (Settings.OllamaBaseUrl == normalized) return;
            Settings.OllamaBaseUrl = normalized;
            OllamaClient.InvalidateModelInfoCache();
            OnPropertyChanged();
        }
    }

    public string OllamaModel
    {
        get => Settings.OllamaModel;
        set
        {
            var normalized = value ?? string.Empty;
            if (Settings.OllamaModel == normalized) return;
            Settings.OllamaModel = normalized;
            OnPropertyChanged();
        }
    }

    private string _ollamaContextLengthText = string.Empty;
    public string OllamaContextLengthText
    {
        get => _ollamaContextLengthText;
        set
        {
            var text = value ?? string.Empty;
            if (!SetProperty(ref _ollamaContextLengthText, text)) return;
            Settings.OllamaContextLength = TryParseOptionalPositiveInt(text);
        }
    }

    private string _ollamaTemperatureText = string.Empty;
    public string OllamaTemperatureText
    {
        get => _ollamaTemperatureText;
        set
        {
            var text = value ?? string.Empty;
            if (!SetProperty(ref _ollamaTemperatureText, text)) return;
            Settings.OllamaTemperature = TryParseOptionalNonNegativeDouble(text);
        }
    }

    private string _ollamaTopPText = string.Empty;
    public string OllamaTopPText
    {
        get => _ollamaTopPText;
        set
        {
            var text = value ?? string.Empty;
            if (!SetProperty(ref _ollamaTopPText, text)) return;
            var parsed = TryParseOptionalNonNegativeDouble(text);
            Settings.OllamaTopP = parsed is >= 0.0 and <= 1.0 ? parsed : null;
        }
    }

    private string _ollamaMaxTokensText = string.Empty;
    public string OllamaMaxTokensText
    {
        get => _ollamaMaxTokensText;
        set
        {
            var text = value ?? string.Empty;
            if (!SetProperty(ref _ollamaMaxTokensText, text)) return;
            Settings.OllamaMaxTokens = TryParseOptionalNumPredict(text);
        }
    }

    private string _ollamaTimeoutSecondsText = string.Empty;
    public string OllamaTimeoutSecondsText
    {
        get => _ollamaTimeoutSecondsText;
        set
        {
            var text = value ?? string.Empty;
            if (!SetProperty(ref _ollamaTimeoutSecondsText, text)) return;
            Settings.OllamaTimeoutSeconds = TryParseOptionalPositiveInt(text);
        }
    }

    private void SyncOllamaSettingsToFields()
    {
        _ollamaContextLengthText = Settings.OllamaContextLength?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        _ollamaTemperatureText = Settings.OllamaTemperature?.ToString("0.###", CultureInfo.InvariantCulture) ?? string.Empty;
        _ollamaTopPText = Settings.OllamaTopP?.ToString("0.###", CultureInfo.InvariantCulture) ?? string.Empty;
        _ollamaMaxTokensText = Settings.OllamaMaxTokens?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        _ollamaTimeoutSecondsText = Settings.OllamaTimeoutSeconds?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;

        if (!string.IsNullOrWhiteSpace(Settings.OllamaModel) && !OllamaModelNames.Contains(Settings.OllamaModel))
        {
            OllamaModelNames.Add(Settings.OllamaModel);
        }
    }

    private static int? TryParseOptionalPositiveInt(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        return int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) && v > 0 ? v : null;
    }

    private static int? TryParseOptionalNumPredict(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        return int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) && (v > 0 || v == -1 || v == -2) ? v : null;
    }

    private static double? TryParseOptionalNonNegativeDouble(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        return double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) && v >= 0 ? v : null;
    }

    private void ResetOllamaParametersToDefaults()
    {
        OllamaContextLengthText = string.Empty;
        OllamaTemperatureText = string.Empty;
        OllamaTopPText = string.Empty;
        OllamaMaxTokensText = string.Empty;
        OllamaTimeoutSecondsText = string.Empty;
        StatusMessage = LocalizationService.Instance.Get("Status.OllamaParamsReset");
    }

    private void ApplyFetchedOllamaModels(IReadOnlyList<OllamaModelInfo> models)
    {
        var currentModel = Settings.OllamaModel;
        OllamaModelNames.Clear();
        foreach (var m in models)
        {
            OllamaModelNames.Add(m.Name);
        }

        if (!string.IsNullOrWhiteSpace(currentModel) && !OllamaModelNames.Contains(currentModel))
        {
            OllamaModelNames.Insert(0, currentModel);
        }
        else if (string.IsNullOrWhiteSpace(currentModel) && models.Count > 0)
        {
            OllamaModel = models[0].Name;
        }
    }

    private async Task TestOllamaConnectionAsync()
    {
        var loc = LocalizationService.Instance;
        await RunBusyAsync(loc.Get("Status.OllamaTestingBusy"), async ct =>
        {
            var res = await OllamaClient.TestConnectionAsync(Settings, ct);
            _hasDiagnosedOllama = true;
            if (res.Success)
            {
                ApplyFetchedOllamaModels(res.Models);
                var lines = new List<string> { res.Message };
                foreach (var m in res.Models)
                {
                    lines.Add($"  • {m.DisplaySummary}");
                }
                OllamaDiagnosticMessage = string.Join("\n", lines);
                StatusMessage = res.Message;
            }
            else
            {
                OllamaDiagnosticMessage = res.Message;
                StatusMessage = res.Message;
            }
        });
    }

    private async Task RefreshOllamaModelsAsync()
    {
        var loc = LocalizationService.Instance;
        await RunBusyAsync(loc.Get("Status.OllamaRefreshingModelsBusy"), async ct =>
        {
            var models = await OllamaClient.ListModelsAsync(Settings, ct);
            _hasDiagnosedOllama = true;
            ApplyFetchedOllamaModels(models);

            if (models.Count > 0)
            {
                var summary = loc.Format("Status.OllamaModelsRefreshed", models.Count);
                var lines = new List<string> { summary };
                foreach (var m in models)
                {
                    lines.Add($"  • {m.DisplaySummary}");
                }
                OllamaDiagnosticMessage = string.Join("\n", lines);
                StatusMessage = summary;
            }
            else
            {
                var noModels = loc.Get("Status.OllamaNoModelsFound");
                OllamaDiagnosticMessage = noModels;
                StatusMessage = noModels;
            }
        });
    }

    private string _geminiApiKeyStatusText = string.Empty;
    public string GeminiApiKeyStatusText
    {
        get => _geminiApiKeyStatusText;
        set => SetProperty(ref _geminiApiKeyStatusText, value);
    }

    private string _nanoBananaApiKeyStatusText = string.Empty;
    public string NanoBananaApiKeyStatusText
    {
        get => _nanoBananaApiKeyStatusText;
        set => SetProperty(ref _nanoBananaApiKeyStatusText, value);
    }

    public string? SecretLoadWarning => SecretStore.LastLoadWarning;

    // --- UI & Synchronized AI Generation Language ---
    public Func<string, string, bool>? ConfirmLanguageChangeHandler { get; set; }
    public bool CanChangeUiLanguage => !IsBusy && !IsSendingConsultation && !IsConsultationModeBusy && !IsPlotGrowthBusy && !IsAnyBatchRunning && !(_windowCoordinator?.IsAnyWindowBusy ?? false);

    public string SelectedUiLanguage
    {
        get => string.IsNullOrWhiteSpace(Settings.UiLanguage) ? LocalizationService.SystemSettingValue : Settings.UiLanguage;
        set
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            var current = SelectedUiLanguage;
            if (string.Equals(current, value, StringComparison.OrdinalIgnoreCase)) return;

            var loc = LocalizationService.Instance;
            if (!CanChangeUiLanguage)
            {
                StatusMessage = loc.Get("Status.LanguageChangeBlockedBusy");
                OnPropertyChanged();
                return;
            }

            var resolvedCode = LocalizationService.ResolveLanguageCode(value);
            var targetNativeName = LocalizationService.GetNativeName(resolvedCode);
            var displayTarget = string.Equals(value, LocalizationService.SystemSettingValue, StringComparison.OrdinalIgnoreCase)
                ? loc.Format("Settings.LanguageSystemOption", targetNativeName)
                : targetNativeName;

            if (ConfirmLanguageChangeHandler is not null)
            {
                var confirmed = ConfirmLanguageChangeHandler(
                    loc.Get("Dialog.LanguageChange.Title"),
                    loc.Format("Dialog.LanguageChange.Body", displayTarget));
                if (!confirmed)
                {
                    OnPropertyChanged();
                    return;
                }
            }

            Settings.UiLanguage = value;
            PersistAppearanceSettings();
            loc.ApplyLanguage(value);
            OnPropertyChanged();

            var newDisplayTarget = string.Equals(value, LocalizationService.SystemSettingValue, StringComparison.OrdinalIgnoreCase)
                ? loc.Format("Settings.LanguageSystemOption", targetNativeName)
                : targetNativeName;
            StatusMessage = loc.Format("Status.LanguageChanged", newDisplayTarget);
        }
    }

    private static IReadOnlyList<LanguageOption> BuildInitialLanguageOptions()
    {
        var osResolved = LocalizationService.ResolveLanguageCode(LocalizationService.SystemSettingValue);
        var list = new List<LanguageOption>
        {
            new(LocalizationService.SystemSettingValue,
                LocalizationService.Instance.Format("Settings.LanguageSystemOption", LocalizationService.GetNativeName(osResolved)))
        };
        foreach (var lang in LocalizationService.SupportedLanguages)
        {
            list.Add(new LanguageOption(lang.Code, lang.NativeName));
        }
        return list;
    }

    private static IReadOnlyList<ThemeModeOption> BuildInitialThemeModeOptions()
    {
        var loc = LocalizationService.Instance;
        return
        [
            new(AppThemeMode.System, $"🖥 {loc.Get("Enum.Theme.System")}"),
            new(AppThemeMode.Light, $"☀ {loc.Get("Enum.Theme.Light")}"),
            new(AppThemeMode.Dark, $"🌙 {loc.Get("Enum.Theme.Dark")}")
        ];
    }

    private static IReadOnlyList<BodyFontOption> BuildInitialBodyFontOptions()
    {
        var loc = LocalizationService.Instance;
        return
        [
            new(NovelFontFamilyKind.Mincho, loc.Get("Enum.Font.Mincho")),
            new(NovelFontFamilyKind.Gothic, loc.Get("Enum.Font.Gothic"))
        ];
    }

    private static IReadOnlyList<ExportIndentOption> BuildInitialExportIndentOptions()
    {
        var loc = LocalizationService.Instance;
        return
        [
            new(ExportIndentMode.AutoByFormat, loc.Get("Enum.ExportIndent.Auto")),
            new(ExportIndentMode.Vertical, loc.Get("Enum.ExportIndent.Vertical")),
            new(ExportIndentMode.Horizontal, loc.Get("Enum.ExportIndent.Horizontal")),
            new(ExportIndentMode.PreserveOriginal, loc.Get("Enum.ExportIndent.Preserve"))
        ];
    }

    private static IReadOnlyList<AssetScopeFilterOption> BuildInitialAssetScopeFilterOptions()
    {
        var loc = LocalizationService.Instance;
        return
        [
            new(AssetScopeFilterKind.All, loc.Get("Enum.AssetFilter.All")),
            new(AssetScopeFilterKind.CurrentNovel, loc.Get("Enum.AssetFilter.CurrentNovel")),
            new(AssetScopeFilterKind.Global, loc.Get("Enum.AssetFilter.Global"))
        ];
    }

    private static IReadOnlyList<EnumChoiceOption<EpisodeStatus>> BuildInitialEpisodeStatusOptions()
    {
        var loc = LocalizationService.Instance;
        return
        [
            new(EpisodeStatus.Idea, loc.Get("Enum.EpisodeStatus.Idea")),
            new(EpisodeStatus.Drafting, loc.Get("Enum.EpisodeStatus.Drafting")),
            new(EpisodeStatus.Revising, loc.Get("Enum.EpisodeStatus.Revising")),
            new(EpisodeStatus.Completed, loc.Get("Enum.EpisodeStatus.Completed"))
        ];
    }

    private static IReadOnlyList<EnumChoiceOption<ReferenceAssetCategory>> BuildInitialAssetCategoryOptions()
    {
        var loc = LocalizationService.Instance;
        return
        [
            new(ReferenceAssetCategory.CharacterSheet, loc.Get("Enum.AssetCategory.CharacterSheet")),
            new(ReferenceAssetCategory.Background, loc.Get("Enum.AssetCategory.Background")),
            new(ReferenceAssetCategory.ArtStyle, loc.Get("Enum.AssetCategory.ArtStyle")),
            new(ReferenceAssetCategory.Item, loc.Get("Enum.AssetCategory.Item")),
            new(ReferenceAssetCategory.Other, loc.Get("Enum.AssetCategory.Other"))
        ];
    }

    private static IReadOnlyList<EnumChoiceOption<LoreCategory>> BuildInitialLoreCategoryOptions()
    {
        var loc = LocalizationService.Instance;
        return
        [
            new(LoreCategory.Location, loc.Get("Enum.LoreCategory.Location")),
            new(LoreCategory.Facility, loc.Get("Enum.LoreCategory.Facility")),
            new(LoreCategory.Organization, loc.Get("Enum.LoreCategory.Organization")),
            new(LoreCategory.MagicOrSystem, loc.Get("Enum.LoreCategory.MagicOrSystem")),
            new(LoreCategory.Item, loc.Get("Enum.LoreCategory.Item")),
            new(LoreCategory.CultureOrHistory, loc.Get("Enum.LoreCategory.CultureOrHistory")),
            new(LoreCategory.Other, loc.Get("Enum.LoreCategory.Other"))
        ];
    }

    private static IReadOnlyList<EnumChoiceOption<ForeshadowingStatus>> BuildInitialForeshadowingStatusOptions()
    {
        var loc = LocalizationService.Instance;
        return
        [
            new(ForeshadowingStatus.Unresolved, loc.Get("Enum.Foreshadowing.Unresolved")),
            new(ForeshadowingStatus.Hinted, loc.Get("Enum.Foreshadowing.Hinted")),
            new(ForeshadowingStatus.Resolved, loc.Get("Enum.Foreshadowing.Resolved"))
        ];
    }

    private void OnLocalizationLanguageChanged(object? sender, string newLangCode)
    {
        var loc = LocalizationService.Instance;

        // Refresh option labels IN-PLACE so WPF ComboBox SelectedValue never resets to null
        var osResolved = LocalizationService.ResolveLanguageCode(LocalizationService.SystemSettingValue);
        LanguageOptions[0].DisplayName = loc.Format("Settings.LanguageSystemOption", LocalizationService.GetNativeName(osResolved));

        ThemeModeOptions[0].DisplayName = $"🖥 {loc.Get("Enum.Theme.System")}";
        ThemeModeOptions[1].DisplayName = $"☀ {loc.Get("Enum.Theme.Light")}";
        ThemeModeOptions[2].DisplayName = $"🌙 {loc.Get("Enum.Theme.Dark")}";

        BodyFontOptions[0].DisplayName = loc.Get("Enum.Font.Mincho");
        BodyFontOptions[1].DisplayName = loc.Get("Enum.Font.Gothic");

        ExportIndentOptions[0].DisplayName = loc.Get("Enum.ExportIndent.Auto");
        ExportIndentOptions[1].DisplayName = loc.Get("Enum.ExportIndent.Vertical");
        ExportIndentOptions[2].DisplayName = loc.Get("Enum.ExportIndent.Horizontal");
        ExportIndentOptions[3].DisplayName = loc.Get("Enum.ExportIndent.Preserve");

        AssetScopeFilterOptions[0].DisplayName = loc.Get("Enum.AssetFilter.All");
        AssetScopeFilterOptions[1].DisplayName = loc.Get("Enum.AssetFilter.CurrentNovel");
        AssetScopeFilterOptions[2].DisplayName = loc.Get("Enum.AssetFilter.Global");

        EpisodeStatusOptions[0].DisplayName = loc.Get("Enum.EpisodeStatus.Idea");
        EpisodeStatusOptions[1].DisplayName = loc.Get("Enum.EpisodeStatus.Drafting");
        EpisodeStatusOptions[2].DisplayName = loc.Get("Enum.EpisodeStatus.Revising");
        EpisodeStatusOptions[3].DisplayName = loc.Get("Enum.EpisodeStatus.Completed");

        AssetCategoryOptions[0].DisplayName = loc.Get("Enum.AssetCategory.CharacterSheet");
        AssetCategoryOptions[1].DisplayName = loc.Get("Enum.AssetCategory.Background");
        AssetCategoryOptions[2].DisplayName = loc.Get("Enum.AssetCategory.ArtStyle");
        AssetCategoryOptions[3].DisplayName = loc.Get("Enum.AssetCategory.Item");
        AssetCategoryOptions[4].DisplayName = loc.Get("Enum.AssetCategory.Other");

        LoreCategoryOptions[0].DisplayName = loc.Get("Enum.LoreCategory.Location");
        LoreCategoryOptions[1].DisplayName = loc.Get("Enum.LoreCategory.Facility");
        LoreCategoryOptions[2].DisplayName = loc.Get("Enum.LoreCategory.Organization");
        LoreCategoryOptions[3].DisplayName = loc.Get("Enum.LoreCategory.MagicOrSystem");
        LoreCategoryOptions[4].DisplayName = loc.Get("Enum.LoreCategory.Item");
        LoreCategoryOptions[5].DisplayName = loc.Get("Enum.LoreCategory.CultureOrHistory");
        LoreCategoryOptions[6].DisplayName = loc.Get("Enum.LoreCategory.Other");
        RefreshConsultationModeLocalization();
        RefreshPlotGrowthLocalization();
        RefreshRevisionLocalization();

        ForeshadowingStatusOptions[0].DisplayName = loc.Get("Enum.Foreshadowing.Unresolved");
        ForeshadowingStatusOptions[1].DisplayName = loc.Get("Enum.Foreshadowing.Hinted");
        ForeshadowingStatusOptions[2].DisplayName = loc.Get("Enum.Foreshadowing.Resolved");

        if (AssetNovelScopeOptions.Count > 0 && AssetNovelScopeOptions[0].Id is null)
            AssetNovelScopeOptions[0].DisplayName = loc.Get("Assets.ScopeAllNovelsOption");
        if (AssetCharacterScopeOptions.Count > 0 && AssetCharacterScopeOptions[0].Id is null)
            AssetCharacterScopeOptions[0].DisplayName = loc.Get("Assets.ScopeNoCharacterOption");

        RebuildBatchChapterModeOptions();
        foreach (var bi in BatchPlanItems) bi.NotifyAllDisplayProperties();
        foreach (var qi in BatchQueueItems) qi.NotifyAll();
        UpdateBatchBannersFromState();
        UpdateBatchQueueHeadlineFromState();
        NotifyBatchSummaryOnly();
        NotifyAllBatchQueueProperties();

        foreach (var n in Novels) n.NotifyChanged();
        foreach (var c in CurrentChapters) c.NotifyChanged();
        foreach (var e in CurrentEpisodes) e.NotifyChanged();
        foreach (var ch in BibleCharacters) ch.NotifyLanguageChanged();
        foreach (var l in BibleLoreEntries) l.NotifyLanguageChanged();
        foreach (var f in BibleForeshadowings) f.NotifyLanguageChanged();
        foreach (var cand in PendingSettingCandidates) cand.NotifyLanguageChanged();
        foreach (var red in RedundancySuggestions) red.NotifyLanguageChanged();
        foreach (var asset in ReferenceAssets) asset.NotifyLanguageChanged();
        foreach (var slot in CurrentIllustrations) slot.RefreshVersions();
        foreach (var node in _treeNodeByKey.Values) node.NotifyDisplayChanged();

        RebuildEpisodeChapterChoices();
        RefreshSecretStatuses();

        if (!_hasExportedOnce) LastExportSummary = loc.Get("Preview.NotExportedYet");
        if (!_hasDiagnosedCli) CliDiagnosticMessage = loc.Get("Settings.CliDiagDefault");
        if (!_hasDiagnosedOllama) OllamaDiagnosticMessage = loc.Get("Settings.OllamaDiagDefault");

        if (_consultationSynced)
        {
            _consultationSynced = false;
            EnsureConsultationMessagesLoaded();
        }

        OnPropertyChanged(nameof(SelectedUiLanguage));
        OnPropertyChanged(nameof(CurrentWordCountText));
        OnPropertyChanged(nameof(EditorSelectionStatusText));
        OnPropertyChanged(nameof(EpisodeAssignmentBadgeText));
        OnPropertyChanged(nameof(VisibilityButtonTooltip));
        OnPropertyChanged(nameof(UpdateProfileStatusText));
        OnPropertyChanged(nameof(PendingCandidatesNoticeText));
        OnPropertyChanged(nameof(RedundancyTabLabel));
        if (IsWritingActive && IsQuickBibleSideActive)
        {
            OnPropertyChanged(nameof(QuickStoryBibleText));
        }

        if (IsPreviewActive && SelectedEpisode is not null)
        {
            RefreshPreview();
        }
    }

    // --- Appearance: Theme, Body Font, Font Sizes (persisted immediately) ---
    public bool IsDarkThemeActive => ThemeService.IsDarkActive;

    public AppThemeMode ThemeMode
    {
        get => Settings.ThemeMode;
        set
        {
            if (Settings.ThemeMode == value) return;
            Settings.ThemeMode = value;
            ThemeService.ApplyTheme(value);
            PersistAppearanceSettings();
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsDarkThemeActive));
            NotifyPreviewAppearanceChanged();
            StatusMessage = value switch
            {
                AppThemeMode.Dark => LocalizationService.Instance.Get("Status.ThemeDark"),
                AppThemeMode.Light => LocalizationService.Instance.Get("Status.ThemeLight"),
                _ => LocalizationService.Instance.Get("Status.ThemeSystem")
            };
        }
    }

    public NovelFontFamilyKind BodyFontFamilyKind
    {
        get => Settings.BodyFontFamily;
        set
        {
            if (Settings.BodyFontFamily == value) return;
            Settings.BodyFontFamily = value;
            PersistAppearanceSettings();
            OnPropertyChanged();
            OnPropertyChanged(nameof(BodyFontFamily));
            NotifyPreviewAppearanceChanged();
            StatusMessage = value == NovelFontFamilyKind.Gothic
                ? LocalizationService.Instance.Get("Status.FontGothic")
                : LocalizationService.Instance.Get("Status.FontMincho");
        }
    }

    public System.Windows.Media.FontFamily BodyFontFamily => ThemeService.ResolveBodyFontFamily(Settings.BodyFontFamily);

    public double EditorFontSize
    {
        get => Settings.EditorFontSize;
        set
        {
            var clamped = AppSettings.ClampFontSize(value, AppSettings.MinEditorFontSize, AppSettings.MaxEditorFontSize, AppSettings.DefaultEditorFontSize);
            if (Math.Abs(Settings.EditorFontSize - clamped) < 0.01) return;
            Settings.EditorFontSize = clamped;
            PersistAppearanceSettings();
            OnPropertyChanged();
            OnPropertyChanged(nameof(EditorFontSizeDisplay));
        }
    }

    public string EditorFontSizeDisplay => $"{EditorFontSize:0.#}pt";

    public double PreviewFontSize
    {
        get => Settings.PreviewFontSize;
        set
        {
            var clamped = AppSettings.ClampFontSize(value, AppSettings.MinPreviewFontSize, AppSettings.MaxPreviewFontSize, AppSettings.DefaultPreviewFontSize);
            if (Math.Abs(Settings.PreviewFontSize - clamped) < 0.01) return;
            Settings.PreviewFontSize = clamped;
            PersistAppearanceSettings();
            OnPropertyChanged();
            OnPropertyChanged(nameof(PreviewFontSizeDisplay));
            NotifyPreviewAppearanceChanged();
        }
    }

    public string PreviewFontSizeDisplay => $"{PreviewFontSize:0.#}px";

    public double ConsultationFontSize
    {
        get => Settings.ConsultationFontSize;
        set
        {
            var clamped = AppSettings.ClampFontSize(value, AppSettings.MinConsultationFontSize, AppSettings.MaxConsultationFontSize, AppSettings.DefaultConsultationFontSize);
            if (Math.Abs(Settings.ConsultationFontSize - clamped) < 0.01) return;
            Settings.ConsultationFontSize = clamped;
            PersistAppearanceSettings();
            OnPropertyChanged();
            OnPropertyChanged(nameof(ConsultationFontSizeDisplay));
        }
    }

    public string ConsultationFontSizeDisplay => $"{ConsultationFontSize:0.#}pt";

    public void AdjustEditorFontSize(double delta) => EditorFontSize += delta;
    public void AdjustPreviewFontSize(double delta) => PreviewFontSize += delta;
    public void AdjustConsultationFontSize(double delta) => ConsultationFontSize += delta;

    public void SetPreviewFontSizeFromWebView(double size)
    {
        var clamped = AppSettings.ClampFontSize(size, AppSettings.MinPreviewFontSize, AppSettings.MaxPreviewFontSize, AppSettings.DefaultPreviewFontSize);
        if (Math.Abs(Settings.PreviewFontSize - clamped) < 0.01) return;
        Settings.PreviewFontSize = clamped;
        PersistAppearanceSettings();
        OnPropertyChanged(nameof(PreviewFontSize));
        OnPropertyChanged(nameof(PreviewFontSizeDisplay));
    }

    public bool HorizontalIndentFirstChar
    {
        get => Settings.ParagraphIndent.HorizontalIndentFirstChar;
        set
        {
            if (Settings.ParagraphIndent.HorizontalIndentFirstChar == value) return;
            Settings.ParagraphIndent.HorizontalIndentFirstChar = value;
            PersistAppearanceSettings();
            OnPropertyChanged();
            NotifyPreviewAppearanceChanged();
            RefreshAozoraPreviewText();
        }
    }

    public bool HorizontalIndentDialogue
    {
        get => Settings.ParagraphIndent.HorizontalIndentDialogue;
        set
        {
            if (Settings.ParagraphIndent.HorizontalIndentDialogue == value) return;
            Settings.ParagraphIndent.HorizontalIndentDialogue = value;
            PersistAppearanceSettings();
            OnPropertyChanged();
            NotifyPreviewAppearanceChanged();
            RefreshAozoraPreviewText();
        }
    }

    public bool VerticalIndentFirstChar
    {
        get => Settings.ParagraphIndent.VerticalIndentFirstChar;
        set
        {
            if (Settings.ParagraphIndent.VerticalIndentFirstChar == value) return;
            Settings.ParagraphIndent.VerticalIndentFirstChar = value;
            PersistAppearanceSettings();
            OnPropertyChanged();
            NotifyPreviewAppearanceChanged();
            RefreshAozoraPreviewText();
        }
    }

    public bool VerticalIndentDialogue
    {
        get => Settings.ParagraphIndent.VerticalIndentDialogue;
        set
        {
            if (Settings.ParagraphIndent.VerticalIndentDialogue == value) return;
            Settings.ParagraphIndent.VerticalIndentDialogue = value;
            PersistAppearanceSettings();
            OnPropertyChanged();
            NotifyPreviewAppearanceChanged();
            RefreshAozoraPreviewText();
        }
    }

    public ExportIndentMode ExportIndentMode
    {
        get => Settings.ExportIndentMode;
        set
        {
            if (Settings.ExportIndentMode == value) return;
            Settings.ExportIndentMode = value;
            PersistAppearanceSettings();
            OnPropertyChanged();
            RefreshAozoraPreviewText();
        }
    }

    public PreviewAppearanceState GetCurrentPreviewAppearance() =>
        new(
            Settings.BodyFontFamily,
            Settings.PreviewFontSize,
            ThemeService.IsDarkActive,
            Settings.ParagraphIndent.HorizontalIndentFirstChar,
            Settings.ParagraphIndent.HorizontalIndentDialogue,
            Settings.ParagraphIndent.VerticalIndentFirstChar,
            Settings.ParagraphIndent.VerticalIndentDialogue);

    private void NotifyPreviewAppearanceChanged() =>
        PreviewAppearanceChanged?.Invoke(this, GetCurrentPreviewAppearance());

    private void ResetAppearanceFontSizes()
    {
        EditorFontSize = AppSettings.DefaultEditorFontSize;
        PreviewFontSize = AppSettings.DefaultPreviewFontSize;
        ConsultationFontSize = AppSettings.DefaultConsultationFontSize;
        StatusMessage = LocalizationService.Instance.Get("Status.FontSizesReset");
    }

    private void PersistAppearanceSettings()
    {
        PersistSettingsSafely(swallowErrors: true);
    }

    private void PersistSettingsSafely(bool swallowErrors)
    {
        if (_readOnlyProbe) return;
        try
        {
            if (IsDetachedNovelWindow)
            {
                var latest = Repository.LoadSettings(readOnly: true);
                Settings.TreeNavigation = latest.TreeNavigation;
            }
            Repository.SaveSettings(Settings);
            _windowCoordinator?.NotifySharedSettingsChanged(WindowId, Settings);
        }
        catch
        {
            if (!swallowErrors) throw;
        }
    }

    // --- Story Bible CRUD & Drag Reordering ---

    private bool _suppressRelationshipEnabledHandler;

    private void AttachRelationshipHandlers(RelationshipItemViewModel vm)
    {
        AttachBibleItemDirtyHandler(vm);
        vm.PropertyChanged += (_, e) =>
        {
            if (_suppressRelationshipEnabledHandler || e.PropertyName != nameof(RelationshipItemViewModel.IsEnabled))
            {
                return;
            }
            PersistRelationshipEnabledChange(vm);
        };
    }

    private void PersistRelationshipEnabledChange(RelationshipItemViewModel target)
    {
        if (SelectedNovel is null) return;
        SelectedNovel.Model.Bible.LastUpdatedAt = DateTimeOffset.Now;
        MarkNovelDirty();
        SaveCurrentNovel(showStatus: false);
        if (IsWritingActive && IsQuickBibleSideActive)
        {
            OnPropertyChanged(nameof(QuickStoryBibleText));
        }
        RelayCommand.RaiseCanExecuteChanged();
        StatusMessage = LocalizationService.Instance.Format(
            target.IsEnabled ? "Status.RelationshipEnabled" : "Status.RelationshipDisabled",
            target.SummaryLine);
    }

    private bool _suppressTimelineEventEnabledHandler;

    private void AttachTimelineEventHandlers(TimelineEventItemViewModel vm)
    {
        AttachBibleItemDirtyHandler(vm);
        vm.PropertyChanged += (_, e) =>
        {
            if (_suppressTimelineEventEnabledHandler || e.PropertyName != nameof(TimelineEventItemViewModel.IsEnabled))
            {
                return;
            }
            PersistTimelineEventEnabledChange(vm);
        };
    }

    private void PersistTimelineEventEnabledChange(TimelineEventItemViewModel target)
    {
        if (SelectedNovel is null) return;
        SelectedNovel.Model.Bible.LastUpdatedAt = DateTimeOffset.Now;
        MarkNovelDirty();
        SaveCurrentNovel(showStatus: false);
        if (IsWritingActive && IsQuickBibleSideActive)
        {
            OnPropertyChanged(nameof(QuickStoryBibleText));
        }
        RelayCommand.RaiseCanExecuteChanged();
        StatusMessage = LocalizationService.Instance.Format(
            target.IsEnabled ? "Status.TimelineEventEnabled" : "Status.TimelineEventDisabled",
            target.DisplayLabel);
    }

    private void AttachBibleItemDirtyHandler(ReorderableBibleItemViewModel vm)
    {
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(ReorderableBibleItemViewModel.IsDropInsertBefore)
                or nameof(ReorderableBibleItemViewModel.IsDropInsertAfter))
            {
                return;
            }
            MarkNovelDirty();
        };
    }

    public bool ReorderBibleCharacter(CharacterItemViewModel source, CharacterItemViewModel target, bool insertAfter)
    {
        if (SelectedNovel is null) return false;
        if (!ReorderBibleCollection(BibleCharacters, SelectedNovel.Model.Bible.Characters, source, target, insertAfter, v => v.Model))
            return false;
        SelectedCharacter = source;
        RebuildNovelScopeOptions();
        FinalizeBibleReorder();
        return true;
    }

    public bool ReorderBibleRelationship(RelationshipItemViewModel source, RelationshipItemViewModel target, bool insertAfter)
    {
        if (SelectedNovel is null) return false;
        if (!ReorderBibleCollection(BibleRelationships, SelectedNovel.Model.Bible.Relationships, source, target, insertAfter, v => v.Model))
            return false;
        FinalizeBibleReorder();
        return true;
    }

    public bool ReorderBibleLoreEntry(LoreItemViewModel source, LoreItemViewModel target, bool insertAfter)
    {
        if (SelectedNovel is null) return false;
        if (!ReorderBibleCollection(BibleLoreEntries, SelectedNovel.Model.Bible.LoreEntries, source, target, insertAfter, v => v.Model))
            return false;
        SelectedLore = source;
        FinalizeBibleReorder();
        return true;
    }

    public bool ReorderBibleTimelineEvent(TimelineEventItemViewModel source, TimelineEventItemViewModel target, bool insertAfter)
    {
        if (SelectedNovel is null) return false;
        if (!ReorderBibleCollection(BibleTimelineEvents, SelectedNovel.Model.Bible.TimelineEvents, source, target, insertAfter, v => v.Model))
            return false;
        FinalizeBibleReorder();
        return true;
    }

    public bool ReorderBibleForeshadowing(ForeshadowingItemViewModel source, ForeshadowingItemViewModel target, bool insertAfter)
    {
        if (SelectedNovel is null) return false;
        if (!ReorderBibleCollection(BibleForeshadowings, SelectedNovel.Model.Bible.Foreshadowings, source, target, insertAfter, v => v.Model))
            return false;
        SelectedForeshadowing = source;
        FinalizeBibleReorder();
        return true;
    }

    private static bool ReorderBibleCollection<TVm, TModel>(
        ObservableCollection<TVm> vmList,
        List<TModel> modelList,
        TVm source,
        TVm target,
        bool insertAfter,
        Func<TVm, TModel> getModel)
        where TVm : class
        where TModel : class
    {
        if (ReferenceEquals(source, target)) return false;

        var oldIndex = vmList.IndexOf(source);
        var targetIndex = vmList.IndexOf(target);
        if (oldIndex < 0 || targetIndex < 0) return false;

        var newIndex = insertAfter ? targetIndex + 1 : targetIndex;
        if (oldIndex < newIndex)
        {
            newIndex--;
        }

        newIndex = Math.Clamp(newIndex, 0, vmList.Count - 1);
        if (oldIndex == newIndex) return false;

        vmList.Move(oldIndex, newIndex);

        var model = getModel(source);
        var modelOldIndex = modelList.IndexOf(model);
        if (modelOldIndex >= 0)
        {
            modelList.RemoveAt(modelOldIndex);
            var modelNewIndex = Math.Clamp(newIndex, 0, modelList.Count);
            modelList.Insert(modelNewIndex, model);
        }
        else
        {
            modelList.Clear();
            foreach (var item in vmList)
            {
                modelList.Add(getModel(item));
            }
        }

        return true;
    }

    private void FinalizeBibleReorder()
    {
        if (SelectedNovel is null) return;
        SelectedNovel.Model.Bible.LastUpdatedAt = DateTimeOffset.Now;
        MarkNovelDirty();
        SaveCurrentNovel(showStatus: false);
        if (IsWritingActive && IsQuickBibleSideActive)
        {
            OnPropertyChanged(nameof(QuickStoryBibleText));
        }
        StatusMessage = LocalizationService.Instance.Get("Status.BibleOrderChanged");
    }

    private void AddCharacter()
    {
        if (SelectedNovel is null) return;
        var loc = LocalizationService.Instance;
        var profile = new CharacterProfile
        {
            Name = loc.Format("Default.NewCharacterName", BibleCharacters.Count + 1),
            IsEnabled = true
        };
        SelectedNovel.Model.Bible.Characters.Add(profile);
        var vm = new CharacterItemViewModel(profile);
        AttachBibleItemDirtyHandler(vm);
        BibleCharacters.Add(vm);
        SelectedCharacter = vm;
        RebuildNovelScopeOptions();
        SaveCurrentNovel(showStatus: false);
        StatusMessage = loc.Format("Status.CharacterAdded", profile.Name);
    }

    public Action<string, string>? ShowErrorDialogHandler { get; set; }

    public bool CanAcceptCrossNovelBibleDrop(StoryBibleDragPayload? payload, StoryBibleCardKind targetKind)
    {
        if (payload is null || SelectedNovel is null)
        {
            return false;
        }

        if (payload.Kind != targetKind)
        {
            return false;
        }

        return !string.Equals(payload.SourceNovelId, SelectedNovel.Id, StringComparison.Ordinal);
    }

    public StoryBibleCardCopyResult CopyStoryBibleCardFromPayload(
        StoryBibleDragPayload? payload,
        StoryBibleCardKind targetKind,
        int? insertIndex = null,
        Action<string, string>? copyFileAction = null,
        Action<IEnumerable<ReferenceAsset>>? saveAssetsAction = null,
        Action<NovelProject, IReadOnlyList<NovelEpisode>>? saveNovelAction = null)
    {
        var loc = LocalizationService.Instance;
        if (!CanAcceptCrossNovelBibleDrop(payload, targetKind))
        {
            return StoryBibleCardCopyResult.Failed(targetKind, loc.Get("Status.BibleCopyInvalidTarget"));
        }

        EnsureBibleCollectionsLoaded();
        var targetNovel = SelectedNovel!.Model;
        var targetEpisodes = _episodesByNovelId.TryGetValue(targetNovel.Id, out var cached)
            ? cached
            : CurrentEpisodes.Select(e => e.Model).ToList();

        object? sourceModel = payload!.ItemViewModel switch
        {
            CharacterItemViewModel c => c.Model,
            RelationshipItemViewModel r => r.Model,
            LoreItemViewModel l => l.Model,
            TimelineEventItemViewModel ev => ev.Model,
            ForeshadowingItemViewModel f => f.Model,
            _ => null
        };

        if (sourceModel is null)
        {
            return StoryBibleCardCopyResult.Failed(targetKind, loc.Get("Status.BibleCopyInvalidTarget"));
        }

        var result = StoryBibleCardCopyService.CopyCardAcrossNovels(
            Paths,
            Repository,
            targetNovel,
            targetEpisodes,
            targetKind,
            sourceModel,
            insertIndex,
            copyFileAction,
            saveAssetsAction,
            saveNovelAction);

        if (!result.Success)
        {
            var errMsg = result.ErrorMessage ?? string.Empty;
            StatusMessage = loc.Format("Status.BibleCopyFailed", errMsg);
            ShowErrorDialogHandler?.Invoke(
                loc.Get("Dialog.BibleCopyFailed.Title"),
                loc.Format("Dialog.BibleCopyFailed.Body", errMsg));
            return result;
        }

        // Sync copied reference assets immediately in UI and notify peer windows
        if (result.CopiedAssets.Count > 0)
        {
            foreach (var asset in result.CopiedAssets)
            {
                ReferenceAssets.Add(new ReferenceAssetViewModel(asset, Paths));
            }
            _assetsCollectionsDirty = true;
            RefreshFilteredReferenceAssets();
            RebuildSelectedSlotReferenceOptions();
            _windowCoordinator?.NotifyReferenceAssetsChanged(WindowId);
        }

        string displayName = string.Empty;
        switch (result.ClonedModel)
        {
            case CharacterProfile clonedChar:
            {
                var vm = new CharacterItemViewModel(clonedChar);
                AttachBibleItemDirtyHandler(vm);
                var idx = Math.Clamp(result.InsertedIndex, 0, BibleCharacters.Count);
                BibleCharacters.Insert(idx, vm);
                SelectedCharacter = vm;
                RebuildNovelScopeOptions();
                RebuildSelectedCharacterReferenceOptions();
                displayName = clonedChar.DisplayName;
                break;
            }
            case CharacterRelationship clonedRel:
            {
                var vm = new RelationshipItemViewModel(clonedRel);
                AttachRelationshipHandlers(vm);
                var idx = Math.Clamp(result.InsertedIndex, 0, BibleRelationships.Count);
                BibleRelationships.Insert(idx, vm);
                displayName = clonedRel.SummaryLine;
                break;
            }
            case LoreEntry clonedLore:
            {
                var vm = new LoreItemViewModel(clonedLore);
                AttachBibleItemDirtyHandler(vm);
                var idx = Math.Clamp(result.InsertedIndex, 0, BibleLoreEntries.Count);
                BibleLoreEntries.Insert(idx, vm);
                SelectedLore = vm;
                displayName = clonedLore.Name;
                break;
            }
            case TimelineEvent clonedEv:
            {
                var vm = new TimelineEventItemViewModel(clonedEv);
                AttachTimelineEventHandlers(vm);
                var idx = Math.Clamp(result.InsertedIndex, 0, BibleTimelineEvents.Count);
                BibleTimelineEvents.Insert(idx, vm);
                displayName = clonedEv.DisplayLabel;
                break;
            }
            case ForeshadowingEntry clonedFsh:
            {
                var vm = new ForeshadowingItemViewModel(clonedFsh);
                AttachBibleItemDirtyHandler(vm);
                var idx = Math.Clamp(result.InsertedIndex, 0, BibleForeshadowings.Count);
                BibleForeshadowings.Insert(idx, vm);
                SelectedForeshadowing = vm;
                displayName = clonedFsh.Title;
                break;
            }
        }

        _isCurrentNovelDirty = false;
        SelectedNovel.NotifyChanged();
        NotifyTreeNodeUpdatedForNovel(SelectedNovel.Model);
        if (IsWritingActive && IsQuickBibleSideActive)
        {
            OnPropertyChanged(nameof(QuickStoryBibleText));
        }
        RelayCommand.RaiseCanExecuteChanged();

        StatusMessage = (result.CopiedImageCount, result.SkippedExistingImageCount) switch
        {
            (> 0, > 0) => loc.Format("Status.BibleCardCopiedWithImagesAndSkipped", displayName, result.CopiedImageCount, result.SkippedExistingImageCount),
            (> 0, 0) => loc.Format("Status.BibleCardCopiedWithImages", displayName, result.CopiedImageCount),
            (0, > 0) => loc.Format("Status.BibleCardCopiedWithSkippedImages", displayName, result.SkippedExistingImageCount),
            _ => loc.Format("Status.BibleCardCopied", displayName)
        };

        return result;
    }

    public CharacterItemViewModel? DuplicateCharacter(CharacterItemViewModel? source)
    {
        if (SelectedNovel is null || source is null) return null;
        var src = source.Model;
        var clone = StoryBibleCardCopyService.CloneCharacter(src, overrideIsEnabled: false, copyReferenceAssetIds: true);

        var vmIndex = BibleCharacters.IndexOf(source);
        var modelIndex = SelectedNovel.Model.Bible.Characters.IndexOf(src);
        var insertVmAt = vmIndex >= 0 ? vmIndex + 1 : BibleCharacters.Count;
        var insertModelAt = modelIndex >= 0 ? modelIndex + 1 : SelectedNovel.Model.Bible.Characters.Count;

        SelectedNovel.Model.Bible.Characters.Insert(insertModelAt, clone);
        SelectedNovel.Model.Bible.LastUpdatedAt = DateTimeOffset.Now;

        var vm = new CharacterItemViewModel(clone);
        AttachBibleItemDirtyHandler(vm);
        BibleCharacters.Insert(insertVmAt, vm);
        SelectedCharacter = vm;

        RebuildNovelScopeOptions();
        SaveCurrentNovel(showStatus: false);
        RelayCommand.RaiseCanExecuteChanged();
        StatusMessage = LocalizationService.Instance.Format("Status.CharacterDuplicated", clone.DisplayName);
        return vm;
    }

    public bool SetCharacterEnabled(CharacterItemViewModel? target, bool isEnabled)
    {
        if (SelectedNovel is null || target is null) return false;
        if (target.IsEnabled == isEnabled) return false;

        target.IsEnabled = isEnabled;
        SelectedNovel.Model.Bible.LastUpdatedAt = DateTimeOffset.Now;
        MarkNovelDirty();
        SaveCurrentNovel(showStatus: false);
        if (IsWritingActive && IsQuickBibleSideActive)
        {
            OnPropertyChanged(nameof(QuickStoryBibleText));
        }
        RelayCommand.RaiseCanExecuteChanged();
        StatusMessage = LocalizationService.Instance.Format(
            isEnabled ? "Status.CharacterEnabled" : "Status.CharacterDisabled",
            target.ScopeDisplayName);
        return true;
    }

    public void DeleteCharacter(CharacterItemViewModel? target)
    {
        if (SelectedNovel is null || target is null) return;
        var wasSelected = ReferenceEquals(SelectedCharacter, target);
        SelectedNovel.Model.Bible.Characters.Remove(target.Model);
        SelectedNovel.Model.Bible.LastUpdatedAt = DateTimeOffset.Now;
        BibleCharacters.Remove(target);
        if (wasSelected)
        {
            SelectedCharacter = BibleCharacters.FirstOrDefault();
        }
        RebuildNovelScopeOptions();
        SaveCurrentNovel(showStatus: false);
        if (IsWritingActive && IsQuickBibleSideActive)
        {
            OnPropertyChanged(nameof(QuickStoryBibleText));
        }
        RelayCommand.RaiseCanExecuteChanged();
        StatusMessage = LocalizationService.Instance.Format("Status.CharacterDeleted", target.DisplayName);
    }

    private void ImportCharacterReferenceAsset()
    {
        if (SelectedNovel is null || SelectedCharacter is null) return;
        var loc = LocalizationService.Instance;
        var dlg = new OpenFileDialog
        {
            Title = loc.Format("Dialog.SelectCharRefTitle", SelectedCharacter.DisplayName),
            Filter = loc.Get("Common.ImageFileFilter"),
            Multiselect = true
        };
        if (dlg.ShowDialog() != true) return;

        foreach (var file in dlg.FileNames)
        {
            var baseName = $"{SelectedCharacter.DisplayName} - {Path.GetFileNameWithoutExtension(file)}";
            var asset = Repository.ImportReferenceAsset(
                file,
                baseName,
                ReferenceAssetCategory.CharacterSheet,
                description: $"{SelectedNovel.DisplayTitle} / {SelectedCharacter.DisplayName}",
                promptHint: SelectedCharacter.Appearance,
                novelId: SelectedNovel.Id,
                characterId: SelectedCharacter.Id);
            ReferenceAssets.Add(new ReferenceAssetViewModel(asset, Paths));
            if (!SelectedCharacter.Model.ReferenceAssetIds.Contains(asset.Id))
            {
                SelectedCharacter.Model.ReferenceAssetIds.Add(asset.Id);
            }
        }

        Repository.SaveReferenceAssets(ReferenceAssets.Select(a => a.Model));
        _windowCoordinator?.NotifyReferenceAssetsChanged(WindowId);
        SaveCurrentNovel(showStatus: false);
        SelectedCharacter.RefreshAssetCount();
        RebuildSelectedCharacterReferenceOptions();
        RefreshFilteredReferenceAssets();
        StatusMessage = loc.Format("Status.CharacterRefAdded", SelectedCharacter.DisplayName);
    }

    private void RebuildSelectedCharacterReferenceOptions()
    {
        SelectedCharacterReferenceOptions.Clear();
        if (SelectedCharacter is null) return;

        var linked = SelectedCharacter.Model.ReferenceAssetIds.ToHashSet(StringComparer.Ordinal);
        foreach (var asset in GetRelevantReferenceAssetsForCurrentNovel())
        {
            SelectedCharacterReferenceOptions.Add(new SelectableReferenceAssetViewModel(
                asset,
                linked.Contains(asset.Id),
                (id, isChecked) =>
                {
                    if (SelectedCharacter is null) return;
                    if (isChecked)
                    {
                        if (!SelectedCharacter.Model.ReferenceAssetIds.Contains(id))
                            SelectedCharacter.Model.ReferenceAssetIds.Add(id);
                    }
                    else
                    {
                        SelectedCharacter.Model.ReferenceAssetIds.Remove(id);
                    }
                    SelectedCharacter.RefreshAssetCount();
                    SaveCurrentNovel(showStatus: false);
                }));
        }
    }

    private void AddRelationship()
    {
        if (SelectedNovel is null) return;
        var loc = LocalizationService.Instance;
        var activeChars = BibleCharacters.Where(c => c.IsEnabled).ToList();
        var pool = activeChars.Count > 0 ? activeChars : BibleCharacters.ToList();
        var first = pool.ElementAtOrDefault(0)?.Name ?? loc.Get("Default.CharacterA");
        var second = pool.ElementAtOrDefault(1)?.Name ?? loc.Get("Default.CharacterB");
        var rel = new CharacterRelationship
        {
            FromCharacterName = first,
            ToCharacterName = second,
            RelationType = loc.Get("Default.RelationType"),
            IsEnabled = true
        };
        SelectedNovel.Model.Bible.Relationships.Add(rel);
        SelectedNovel.Model.Bible.LastUpdatedAt = DateTimeOffset.Now;
        var vm = new RelationshipItemViewModel(rel);
        AttachRelationshipHandlers(vm);
        BibleRelationships.Add(vm);
        SaveCurrentNovel(showStatus: false);
        if (IsWritingActive && IsQuickBibleSideActive)
        {
            OnPropertyChanged(nameof(QuickStoryBibleText));
        }
        RelayCommand.RaiseCanExecuteChanged();
        StatusMessage = loc.Get("Status.RelationshipAdded");
    }

    public RelationshipItemViewModel? DuplicateRelationship(RelationshipItemViewModel? source)
    {
        if (SelectedNovel is null || source is null) return null;
        var src = source.Model;
        var clone = StoryBibleCardCopyService.CloneRelationship(src, overrideIsEnabled: false);

        var vmIndex = BibleRelationships.IndexOf(source);
        var modelIndex = SelectedNovel.Model.Bible.Relationships.IndexOf(src);
        var insertVmAt = vmIndex >= 0 ? vmIndex + 1 : BibleRelationships.Count;
        var insertModelAt = modelIndex >= 0 ? modelIndex + 1 : SelectedNovel.Model.Bible.Relationships.Count;

        SelectedNovel.Model.Bible.Relationships.Insert(insertModelAt, clone);
        SelectedNovel.Model.Bible.LastUpdatedAt = DateTimeOffset.Now;

        var vm = new RelationshipItemViewModel(clone);
        AttachRelationshipHandlers(vm);
        BibleRelationships.Insert(insertVmAt, vm);

        SaveCurrentNovel(showStatus: false);
        RelayCommand.RaiseCanExecuteChanged();
        StatusMessage = LocalizationService.Instance.Format("Status.RelationshipDuplicated", clone.SummaryLine);
        return vm;
    }

    public bool SetRelationshipEnabled(RelationshipItemViewModel? target, bool isEnabled)
    {
        if (SelectedNovel is null || target is null) return false;
        if (target.IsEnabled == isEnabled) return false;

        _suppressRelationshipEnabledHandler = true;
        try
        {
            target.IsEnabled = isEnabled;
        }
        finally
        {
            _suppressRelationshipEnabledHandler = false;
        }

        PersistRelationshipEnabledChange(target);
        return true;
    }

    public void DeleteRelationship(RelationshipItemViewModel? vm)
    {
        if (SelectedNovel is null || vm is null) return;
        SelectedNovel.Model.Bible.Relationships.Remove(vm.Model);
        SelectedNovel.Model.Bible.LastUpdatedAt = DateTimeOffset.Now;
        BibleRelationships.Remove(vm);
        SaveCurrentNovel(showStatus: false);
        if (IsWritingActive && IsQuickBibleSideActive)
        {
            OnPropertyChanged(nameof(QuickStoryBibleText));
        }
        RelayCommand.RaiseCanExecuteChanged();
        StatusMessage = LocalizationService.Instance.Format("Status.RelationshipDeleted", vm.SummaryLine);
    }

    private void AddLoreEntry()
    {
        if (SelectedNovel is null) return;
        var loc = LocalizationService.Instance;
        var lore = new LoreEntry
        {
            Name = loc.Format("Default.NewLoreName", BibleLoreEntries.Count + 1),
            Category = LoreCategory.Location,
            IsEnabled = true
        };
        SelectedNovel.Model.Bible.LoreEntries.Add(lore);
        var vm = new LoreItemViewModel(lore);
        AttachBibleItemDirtyHandler(vm);
        BibleLoreEntries.Add(vm);
        SelectedLore = vm;
        SaveCurrentNovel(showStatus: false);
        StatusMessage = loc.Format("Status.LoreAdded", lore.Name);
    }

    public LoreItemViewModel? DuplicateLoreEntry(LoreItemViewModel? source)
    {
        if (SelectedNovel is null || source is null) return null;
        var src = source.Model;
        var clone = StoryBibleCardCopyService.CloneLoreEntry(src, overrideIsEnabled: false);

        var vmIndex = BibleLoreEntries.IndexOf(source);
        var modelIndex = SelectedNovel.Model.Bible.LoreEntries.IndexOf(src);
        var insertVmAt = vmIndex >= 0 ? vmIndex + 1 : BibleLoreEntries.Count;
        var insertModelAt = modelIndex >= 0 ? modelIndex + 1 : SelectedNovel.Model.Bible.LoreEntries.Count;

        SelectedNovel.Model.Bible.LoreEntries.Insert(insertModelAt, clone);
        SelectedNovel.Model.Bible.LastUpdatedAt = DateTimeOffset.Now;

        var vm = new LoreItemViewModel(clone);
        AttachBibleItemDirtyHandler(vm);
        BibleLoreEntries.Insert(insertVmAt, vm);
        SelectedLore = vm;

        SaveCurrentNovel(showStatus: false);
        RelayCommand.RaiseCanExecuteChanged();
        StatusMessage = LocalizationService.Instance.Format("Status.LoreDuplicated", clone.Name);
        return vm;
    }

    public bool SetLoreEntryEnabled(LoreItemViewModel? target, bool isEnabled)
    {
        if (SelectedNovel is null || target is null) return false;
        if (target.IsEnabled == isEnabled) return false;

        target.IsEnabled = isEnabled;
        SelectedNovel.Model.Bible.LastUpdatedAt = DateTimeOffset.Now;
        MarkNovelDirty();
        SaveCurrentNovel(showStatus: false);
        if (IsWritingActive && IsQuickBibleSideActive)
        {
            OnPropertyChanged(nameof(QuickStoryBibleText));
        }
        RelayCommand.RaiseCanExecuteChanged();
        StatusMessage = LocalizationService.Instance.Format(
            isEnabled ? "Status.LoreEnabled" : "Status.LoreDisabled",
            target.ScopeDisplayName);
        return true;
    }

    public void DeleteLoreEntry(LoreItemViewModel? target)
    {
        if (SelectedNovel is null || target is null) return;
        var wasSelected = ReferenceEquals(SelectedLore, target);
        SelectedNovel.Model.Bible.LoreEntries.Remove(target.Model);
        SelectedNovel.Model.Bible.LastUpdatedAt = DateTimeOffset.Now;
        BibleLoreEntries.Remove(target);
        if (wasSelected)
        {
            SelectedLore = BibleLoreEntries.FirstOrDefault();
        }
        SaveCurrentNovel(showStatus: false);
        if (IsWritingActive && IsQuickBibleSideActive)
        {
            OnPropertyChanged(nameof(QuickStoryBibleText));
        }
        RelayCommand.RaiseCanExecuteChanged();
        StatusMessage = LocalizationService.Instance.Format("Status.LoreDeleted", target.Name);
    }

    private void AddForeshadowing()
    {
        if (SelectedNovel is null) return;
        var loc = LocalizationService.Instance;
        var fsh = new ForeshadowingEntry
        {
            Title = loc.Format("Default.NewForeshadowingTitle", BibleForeshadowings.Count + 1),
            PlantedInEpisode = SelectedEpisode?.EpisodeLabel ?? loc.Format("Common.EpisodeNumberLabel", 1),
            Status = ForeshadowingStatus.Unresolved
        };
        SelectedNovel.Model.Bible.Foreshadowings.Add(fsh);
        var vm = new ForeshadowingItemViewModel(fsh);
        AttachBibleItemDirtyHandler(vm);
        BibleForeshadowings.Add(vm);
        SelectedForeshadowing = vm;
        SaveCurrentNovel(showStatus: false);
        StatusMessage = loc.Format("Status.ForeshadowingAdded", fsh.Title);
    }

    private void DeleteSelectedForeshadowing()
    {
        if (SelectedNovel is null || SelectedForeshadowing is null) return;
        var target = SelectedForeshadowing;
        SelectedNovel.Model.Bible.Foreshadowings.Remove(target.Model);
        BibleForeshadowings.Remove(target);
        SelectedForeshadowing = BibleForeshadowings.FirstOrDefault();
        SaveCurrentNovel(showStatus: false);
        StatusMessage = LocalizationService.Instance.Format("Status.ForeshadowingDeleted", target.Title);
    }

    private void AddTimelineEvent()
    {
        if (SelectedNovel is null) return;
        var loc = LocalizationService.Instance;
        var ev = new TimelineEvent
        {
            EpisodeLabel = SelectedEpisode?.EpisodeLabel ?? loc.Format("Common.EpisodeNumberLabel", 1),
            Title = loc.Get("Default.NewTimelineTitle"),
            IsEnabled = true
        };
        SelectedNovel.Model.Bible.TimelineEvents.Add(ev);
        SelectedNovel.Model.Bible.LastUpdatedAt = DateTimeOffset.Now;
        var vm = new TimelineEventItemViewModel(ev);
        AttachTimelineEventHandlers(vm);
        BibleTimelineEvents.Add(vm);
        SaveCurrentNovel(showStatus: false);
        if (IsWritingActive && IsQuickBibleSideActive)
        {
            OnPropertyChanged(nameof(QuickStoryBibleText));
        }
        RelayCommand.RaiseCanExecuteChanged();
    }

    public TimelineEventItemViewModel? DuplicateTimelineEvent(TimelineEventItemViewModel? source)
    {
        if (SelectedNovel is null || source is null) return null;
        var src = source.Model;
        var clone = StoryBibleCardCopyService.CloneTimelineEvent(src, overrideIsEnabled: false);

        var vmIndex = BibleTimelineEvents.IndexOf(source);
        var modelIndex = SelectedNovel.Model.Bible.TimelineEvents.IndexOf(src);
        var insertVmAt = vmIndex >= 0 ? vmIndex + 1 : BibleTimelineEvents.Count;
        var insertModelAt = modelIndex >= 0 ? modelIndex + 1 : SelectedNovel.Model.Bible.TimelineEvents.Count;

        SelectedNovel.Model.Bible.TimelineEvents.Insert(insertModelAt, clone);
        SelectedNovel.Model.Bible.LastUpdatedAt = DateTimeOffset.Now;

        var vm = new TimelineEventItemViewModel(clone);
        AttachTimelineEventHandlers(vm);
        BibleTimelineEvents.Insert(insertVmAt, vm);

        SaveCurrentNovel(showStatus: false);
        RelayCommand.RaiseCanExecuteChanged();
        StatusMessage = LocalizationService.Instance.Format("Status.TimelineEventDuplicated", clone.DisplayLabel);
        return vm;
    }

    public bool SetTimelineEventEnabled(TimelineEventItemViewModel? target, bool isEnabled)
    {
        if (SelectedNovel is null || target is null) return false;
        if (target.IsEnabled == isEnabled) return false;

        _suppressTimelineEventEnabledHandler = true;
        try
        {
            target.IsEnabled = isEnabled;
        }
        finally
        {
            _suppressTimelineEventEnabledHandler = false;
        }

        PersistTimelineEventEnabledChange(target);
        return true;
    }

    public void DeleteTimelineEvent(TimelineEventItemViewModel? vm)
    {
        if (SelectedNovel is null || vm is null) return;
        SelectedNovel.Model.Bible.TimelineEvents.Remove(vm.Model);
        SelectedNovel.Model.Bible.LastUpdatedAt = DateTimeOffset.Now;
        BibleTimelineEvents.Remove(vm);
        SaveCurrentNovel(showStatus: false);
        if (IsWritingActive && IsQuickBibleSideActive)
        {
            OnPropertyChanged(nameof(QuickStoryBibleText));
        }
        RelayCommand.RaiseCanExecuteChanged();
        StatusMessage = LocalizationService.Instance.Format("Status.TimelineEventDeleted", vm.DisplayLabel);
    }

    public void RefreshPendingCandidates()
    {
        PendingSettingCandidates.Clear();
        foreach (var epVm in CurrentEpisodes)
        {
            foreach (var c in epVm.Model.ExtractedCandidates.Where(x => !x.IsAdopted && !x.IsDismissed))
            {
                PendingSettingCandidates.Add(new CandidateItemViewModel(c, epVm.Model));
            }
        }
        _pendingCandidatesCount = PendingSettingCandidates.Count;
        OnPropertyChanged(nameof(PendingCandidatesCount));
        OnPropertyChanged(nameof(HasPendingCandidates));
        OnPropertyChanged(nameof(PendingCandidatesNoticeText));
        OnPropertyChanged(nameof(RedundancyTabLabel));
    }

    private void AdoptCandidate(CandidateItemViewModel candidateVm)
    {
        if (SelectedNovel is null) return;
        var msg = StoryBibleService.AdoptCandidate(SelectedNovel.Model.Bible, candidateVm.Model);
        Repository.SaveEpisode(SelectedNovel.Model, candidateVm.SourceEpisode);
        SaveCurrentNovel(showStatus: false);

        // Reload Story Bible collections cleanly
        _bibleSyncedNovelId = null;
        EnsureBibleCollectionsLoaded();
        _assetsCollectionsDirty = true;
        if (IsAssetsActive) EnsureAssetsCollectionsLoaded();
        StatusMessage = msg;
    }

    private void DismissCandidate(CandidateItemViewModel candidateVm)
    {
        if (SelectedNovel is null) return;
        candidateVm.Model.IsDismissed = true;
        Repository.SaveEpisode(SelectedNovel.Model, candidateVm.SourceEpisode);
        RefreshPendingCandidates();
        StatusMessage = LocalizationService.Instance.Format("Status.CandidateDismissed", candidateVm.Name);
    }

    // --- Preview & Multi-Format Export ---

    public void RefreshPreview()
    {
        if (SelectedEpisode is null) return;
        var ownerNovel = GetRealOwnerNovel(SelectedEpisode.Model);
        var effectiveNovel = GetEffectiveNovelContext(SelectedEpisode.Model);
        Repository.EnsureEpisodeBodyLoaded(ownerNovel, SelectedEpisode.Model);
        SaveCurrentEpisodeIfDirty();
        var epDir = Paths.GetEpisodeDirectory(ownerNovel?.FolderName, SelectedEpisode.Model.FolderName);
        var previewPath = ExportService.WriteEpisodePreviewHtml(
            effectiveNovel,
            SelectedEpisode.Model,
            Settings.PreviewVerticalWriting,
            Settings.BodyFontFamily,
            Settings.PreviewFontSize,
            ThemeService.IsDarkActive,
            Settings.ParagraphIndent);

        RefreshAozoraPreviewText();

        var target = new PreviewNavigationTarget(epDir, previewPath, DateTime.UtcNow.Ticks);
        CurrentPreviewTarget = target;
        PreviewTargetUpdated?.Invoke(this, target);
    }

    private void RefreshAozoraPreviewText()
    {
        if (SelectedEpisode is null) return;
        var ownerNovel = GetRealOwnerNovel(SelectedEpisode.Model);
        var effectiveNovel = GetEffectiveNovelContext(SelectedEpisode.Model);
        Repository.EnsureEpisodeBodyLoaded(ownerNovel, SelectedEpisode.Model);
        var imageMap = new Dictionary<string, (string RelativePath, string AbsolutePath)>(StringComparer.OrdinalIgnoreCase);
        foreach (var slot in SelectedEpisode.Model.Illustrations)
        {
            if (!string.IsNullOrWhiteSpace(slot.SelectedImageRelativePath))
            {
                var abs = Paths.ResolveEpisodeRelativePath(ownerNovel?.FolderName, SelectedEpisode.Model.FolderName, slot.SelectedImageRelativePath);
                if (File.Exists(abs))
                    imageMap[slot.Id] = (slot.SelectedImageRelativePath.Replace('\\', '/'), abs);
            }
        }
        var ch = effectiveNovel.Chapters.FirstOrDefault(c => c.Id == SelectedEpisode.ChapterId);
        var (indentFirst, indentDialogue) = NovelExportService.ResolveTextExportIndent(
            Settings.ParagraphIndent,
            Settings.ExportIndentMode,
            ExportFormatKind.AozoraBunkoWithImages);
        AozoraPreviewText = NovelExportService.BuildAozoraBunkoText(
            effectiveNovel,
            [(ch, SelectedEpisode.Model, imageMap)],
            isFullNovel: false,
            indentFirstChar: indentFirst,
            indentDialogue: indentDialogue);
    }

    private void ExportCurrent(ExportFormatKind format)
    {
        if (SelectedEpisode is null) return;
        SaveCurrentEpisodeIfDirty();
        SaveCurrentNovelIfDirty();

        var loc = LocalizationService.Instance;
        string? customDir = null;
        if (ChooseCustomExportFolder)
        {
            var dlg = new OpenFolderDialog
            {
                Title = loc.Get("Dialog.SelectExportFolderTitle")
            };
            if (dlg.ShowDialog() != true) return;
            customDir = dlg.FolderName;
        }

        var isStandalone = SelectedEpisode.Model.IsStandalone || SelectedNovel is null;
        var isFullNovelExport = ExportFullNovel && !isStandalone;
        var ownerNovel = isStandalone ? null : SelectedNovel!.Model;
        var effectiveNovel = GetEffectiveNovelContext(SelectedEpisode.Model);

        var episodes = isFullNovelExport
            ? CurrentEpisodes.Select(e => e.Model).ToList()
            : [SelectedEpisode.Model];
        Repository.EnsureEpisodeBodiesLoaded(ownerNovel, episodes);

        var res = ExportService.Export(
            effectiveNovel,
            episodes,
            format,
            isFullNovelExport,
            customDir,
            Settings.ParagraphIndent,
            Settings.ExportIndentMode);
        LastExportDirectory = res.OutputDirectory;
        var formatLabel = format switch
        {
            ExportFormatKind.PlainTextUtf8 => loc.Get("Enum.ExportFormat.Plain"),
            ExportFormatKind.MarkdownWithImages => loc.Get("Enum.ExportFormat.Markdown"),
            ExportFormatKind.AozoraBunkoWithImages => loc.Get("Enum.ExportFormat.Aozora"),
            ExportFormatKind.HtmlWithImages => loc.Get("Enum.ExportFormat.Html"),
            _ => format.ToString()
        };
        var scopeLabel = isFullNovelExport
            ? loc.Format("Status.ExportScopeFullNovel", episodes.Count)
            : isStandalone
                ? loc.Format("Status.ExportScopeStandalone", SelectedEpisode.DisplayTitle)
                : SelectedEpisode.DisplayTitle;
        _hasExportedOnce = true;
        LastExportSummary = loc.Format("Status.ExportSummary", formatLabel, scopeLabel, res.MainFilePath, res.CopiedImageCount);
        StatusMessage = loc.Format("Status.ExportDone", formatLabel, Path.GetFileName(res.MainFilePath));
        RelayCommand.RaiseCanExecuteChanged();
    }

    private void OpenLastExportFolder()
    {
        if (!string.IsNullOrWhiteSpace(LastExportDirectory) && Directory.Exists(LastExportDirectory))
        {
            OpenFolderInExplorer(LastExportDirectory);
        }
    }

    // --- Reference Assets Management ---

    private void RebuildNovelScopeOptions()
    {
        var loc = LocalizationService.Instance;
        AssetNovelScopeOptions.Clear();
        AssetNovelScopeOptions.Add(new ScopeOption { Id = null, DisplayName = loc.Get("Assets.ScopeAllNovelsOption") });
        foreach (var n in Novels)
        {
            AssetNovelScopeOptions.Add(new ScopeOption { Id = n.Id, DisplayName = n.DisplayTitle });
        }

        AssetCharacterScopeOptions.Clear();
        AssetCharacterScopeOptions.Add(new ScopeOption { Id = null, DisplayName = loc.Get("Assets.ScopeNoCharacterOption") });
        if (SelectedNovel is not null)
        {
            foreach (var c in SelectedNovel.Model.Bible.Characters)
            {
                AssetCharacterScopeOptions.Add(new ScopeOption { Id = c.Id, DisplayName = c.ScopeDisplayName });
            }
        }
    }

    private void RefreshFilteredReferenceAssets()
    {
        FilteredReferenceAssets.Clear();
        var novelId = SelectedNovel?.Id;
        IEnumerable<ReferenceAssetViewModel> query = SelectedAssetScopeFilter switch
        {
            AssetScopeFilterKind.CurrentNovel => ReferenceAssets.Where(a => string.Equals(a.NovelId, novelId, StringComparison.Ordinal)),
            AssetScopeFilterKind.Global => ReferenceAssets.Where(a => string.IsNullOrWhiteSpace(a.NovelId)),
            _ => ReferenceAssets
        };

        foreach (var item in query)
        {
            FilteredReferenceAssets.Add(item);
        }

        if (SelectedReferenceAsset is null || !FilteredReferenceAssets.Contains(SelectedReferenceAsset))
        {
            SelectedReferenceAsset = FilteredReferenceAssets.FirstOrDefault();
        }
    }

    private void ImportReferenceAssets()
    {
        var loc = LocalizationService.Instance;
        var dlg = new OpenFileDialog
        {
            Title = loc.Get("Dialog.SelectRefAssetsTitle"),
            Filter = loc.Get("Common.ImageFileFilter"),
            Multiselect = true
        };
        if (dlg.ShowDialog() != true) return;

        var scopeNovelId = SelectedAssetScopeFilter == AssetScopeFilterKind.Global ? null : SelectedNovel?.Id;
        ReferenceAssetViewModel? lastAdded = null;
        foreach (var file in dlg.FileNames)
        {
            var asset = Repository.ImportReferenceAsset(
                file,
                Path.GetFileNameWithoutExtension(file),
                ReferenceAssetCategory.CharacterSheet,
                novelId: scopeNovelId);
            lastAdded = new ReferenceAssetViewModel(asset, Paths);
            ReferenceAssets.Add(lastAdded);
        }

        Repository.SaveReferenceAssets(ReferenceAssets.Select(a => a.Model));
        _windowCoordinator?.NotifyReferenceAssetsChanged(WindowId);
        RefreshFilteredReferenceAssets();
        SelectedReferenceAsset = lastAdded ?? SelectedReferenceAsset;
        RebuildSelectedSlotReferenceOptions();
        RebuildSelectedCharacterReferenceOptions();
        StatusMessage = loc.Format("Status.AssetsImported", dlg.FileNames.Length);
    }

    private void SaveReferenceAssets()
    {
        foreach (var vm in ReferenceAssets)
        {
            vm.Model.UpdatedAt = DateTimeOffset.Now;
        }
        Repository.SaveReferenceAssets(ReferenceAssets.Select(a => a.Model));
        _windowCoordinator?.NotifyReferenceAssetsChanged(WindowId);
        RefreshFilteredReferenceAssets();
        RebuildSelectedSlotReferenceOptions();
        RebuildSelectedCharacterReferenceOptions();
        StatusMessage = LocalizationService.Instance.Get("Status.AssetsSaved");
    }

    private void DeleteSelectedReferenceAsset()
    {
        if (SelectedReferenceAsset is null) return;
        var target = SelectedReferenceAsset;
        Repository.DeleteReferenceAssetFileIfExists(target.Model);
        ReferenceAssets.Remove(target);
        Repository.SaveReferenceAssets(ReferenceAssets.Select(a => a.Model));
        _windowCoordinator?.NotifyReferenceAssetsChanged(WindowId);
        RefreshFilteredReferenceAssets();
        RebuildSelectedSlotReferenceOptions();
        RebuildSelectedCharacterReferenceOptions();
        StatusMessage = LocalizationService.Instance.Format("Status.AssetDeleted", target.Name);
    }

    // --- Settings, Secrets, CLI Diagnostics, Auto-Update ---

    public void SaveSettings()
    {
        PersistSettingsSafely(swallowErrors: false);
        StatusMessage = LocalizationService.Instance.Get("Status.SettingsSaved");
    }

    public void SetGeminiApiKey(string rawKey)
    {
        SecretStore.SetSecret(SecretKeys.GeminiApiKey, rawKey);
        RefreshSecretStatuses();
        StatusMessage = LocalizationService.Instance.Get("Status.GeminiKeySaved");
    }

    public void ClearGeminiApiKey()
    {
        SecretStore.RemoveSecret(SecretKeys.GeminiApiKey);
        RefreshSecretStatuses();
        StatusMessage = LocalizationService.Instance.Get("Status.GeminiKeyCleared");
    }

    public void SetNanoBananaApiKey(string rawKey)
    {
        SecretStore.SetSecret(SecretKeys.NanoBananaApiKey, rawKey);
        RefreshSecretStatuses();
        StatusMessage = LocalizationService.Instance.Get("Status.NanoKeySaved");
    }

    public void ClearNanoBananaApiKey()
    {
        SecretStore.RemoveSecret(SecretKeys.NanoBananaApiKey);
        RefreshSecretStatuses();
        StatusMessage = LocalizationService.Instance.Get("Status.NanoKeyCleared");
    }

    private void RefreshSecretStatuses()
    {
        ApplySecretStatuses(
            SecretStore.HasSecret(SecretKeys.GeminiApiKey),
            SecretStore.HasSecret(SecretKeys.NanoBananaApiKey));
    }

    private void ApplySecretStatuses(bool hasGemini, bool hasNanoBanana)
    {
        var loc = LocalizationService.Instance;
        GeminiApiKeyStatusText = hasGemini ? loc.Get("Settings.KeyRegistered") : loc.Get("Settings.KeyNotRegistered");
        NanoBananaApiKeyStatusText = hasNanoBanana ? loc.Get("Settings.KeyRegistered") : loc.Get("Settings.KeyNotRegistered");
        OnPropertyChanged(nameof(SecretLoadWarning));
    }

    private async Task DiagnoseCliAsync()
    {
        var loc = LocalizationService.Instance;
        await RunBusyAsync(loc.Get("Status.CliDiagBusy"), async ct =>
        {
            var res = await CliRunner.DiagnoseAsync(Settings, ct);
            _hasDiagnosedCli = true;
            CliDiagnosticMessage = res.Message;
            StatusMessage = res.IsAuthenticated
                ? loc.Get("Status.CliDiagOk")
                : loc.Get("Status.CliDiagCheckDetails");
        });
    }

    private async Task CheckForUpdatesAsync()
    {
        if (CheckForUpdatesHandlerAsync is not null)
        {
            await CheckForUpdatesHandlerAsync();
        }
    }
}
