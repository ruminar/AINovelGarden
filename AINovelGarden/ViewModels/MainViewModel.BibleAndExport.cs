using System.Collections.ObjectModel;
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
            vm.PropertyChanged += (_, _) => MarkNovelDirty();
            BibleCharacters.Add(vm);
        }
        foreach (var r in novel.Bible.Relationships)
        {
            var vm = new RelationshipItemViewModel(r);
            vm.PropertyChanged += (_, _) => MarkNovelDirty();
            BibleRelationships.Add(vm);
        }
        foreach (var l in novel.Bible.LoreEntries)
        {
            var vm = new LoreItemViewModel(l);
            vm.PropertyChanged += (_, _) => MarkNovelDirty();
            BibleLoreEntries.Add(vm);
        }
        foreach (var f in novel.Bible.Foreshadowings)
        {
            var vm = new ForeshadowingItemViewModel(f);
            vm.PropertyChanged += (_, _) => MarkNovelDirty();
            BibleForeshadowings.Add(vm);
        }
        foreach (var ev in novel.Bible.TimelineEvents)
        {
            var vm = new TimelineEventItemViewModel(ev);
            vm.PropertyChanged += (_, _) => MarkNovelDirty();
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

    private string _selectedAssetScopeFilter = "すべて";
    public string SelectedAssetScopeFilter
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

    private string _lastExportSummary = "まだ出力していません。右のボタンから4形式で書き出せます。";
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
            if (App.ReleaseProfile is { } profile && App.Installation is not null)
            {
                var mode = profile.Test ? "更新試験ビルド" : "署名付き正式リリース版";
                return $"{mode}（リポジトリ: {profile.Repository} / 公開鍵: {profile.PublicKeys.Count}件）";
            }
            return "ローカル未署名ビルドまたは直接起動（自動アップデートは署名付きポータブル版をトップフォルダの AINovelGarden.exe から起動した場合に有効）";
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

    private string _cliDiagnosticMessage = "「🔍 Antigravity CLI 接続・ログイン・クォータ診断」を押すと接続状態を確認できます。";
    public string CliDiagnosticMessage
    {
        get => _cliDiagnosticMessage;
        set => SetProperty(ref _cliDiagnosticMessage, value);
    }

    private string _geminiApiKeyStatusText = "未登録";
    public string GeminiApiKeyStatusText
    {
        get => _geminiApiKeyStatusText;
        set => SetProperty(ref _geminiApiKeyStatusText, value);
    }

    private string _nanoBananaApiKeyStatusText = "未登録";
    public string NanoBananaApiKeyStatusText
    {
        get => _nanoBananaApiKeyStatusText;
        set => SetProperty(ref _nanoBananaApiKeyStatusText, value);
    }

    public string? SecretLoadWarning => SecretStore.LastLoadWarning;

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
                AppThemeMode.Dark => "テーマをダークモードに切り替えました。",
                AppThemeMode.Light => "テーマをライトモードに切り替えました。",
                _ => "テーマを「システム設定に従う」に切り替えました。"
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
                ? "本文フォントをゴシック体に切り替えました。"
                : "本文フォントを明朝体に切り替えました。";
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
        StatusMessage = "フォントサイズを既定値に戻しました。";
    }

    private void PersistAppearanceSettings()
    {
        if (_readOnlyProbe) return;
        try
        {
            Repository.SaveSettings(Settings);
        }
        catch
        {
            // Avoid interrupting live zoom/theme interaction if disk is temporarily busy
        }
    }

    // --- Story Bible CRUD ---

    private void AddCharacter()
    {
        if (SelectedNovel is null) return;
        var profile = new CharacterProfile { Name = $"新キャラクター {BibleCharacters.Count + 1}" };
        SelectedNovel.Model.Bible.Characters.Add(profile);
        var vm = new CharacterItemViewModel(profile);
        vm.PropertyChanged += (_, _) => MarkNovelDirty();
        BibleCharacters.Add(vm);
        SelectedCharacter = vm;
        RebuildNovelScopeOptions();
        SaveCurrentNovel(showStatus: false);
        StatusMessage = $"登場人物「{profile.Name}」を追加しました。";
    }

    private void DeleteSelectedCharacter()
    {
        if (SelectedNovel is null || SelectedCharacter is null) return;
        var target = SelectedCharacter;
        SelectedNovel.Model.Bible.Characters.Remove(target.Model);
        BibleCharacters.Remove(target);
        SelectedCharacter = BibleCharacters.FirstOrDefault();
        RebuildNovelScopeOptions();
        SaveCurrentNovel(showStatus: false);
        StatusMessage = $"登場人物「{target.DisplayName}」を削除しました。";
    }

    private void ImportCharacterReferenceAsset()
    {
        if (SelectedNovel is null || SelectedCharacter is null) return;
        var dlg = new OpenFileDialog
        {
            Title = $"「{SelectedCharacter.DisplayName}」の参考画像・キャラクターシートを選択",
            Filter = "画像ファイル|*.png;*.jpg;*.jpeg;*.webp|すべてのファイル|*.*",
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
        SaveCurrentNovel(showStatus: false);
        SelectedCharacter.RefreshAssetCount();
        RebuildSelectedCharacterReferenceOptions();
        RefreshFilteredReferenceAssets();
        StatusMessage = $"「{SelectedCharacter.DisplayName}」に参考画像を追加しました。";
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
        var first = BibleCharacters.ElementAtOrDefault(0)?.Name ?? "人物A";
        var second = BibleCharacters.ElementAtOrDefault(1)?.Name ?? "人物B";
        var rel = new CharacterRelationship
        {
            FromCharacterName = first,
            ToCharacterName = second,
            RelationType = "仲間・協力関係"
        };
        SelectedNovel.Model.Bible.Relationships.Add(rel);
        var vm = new RelationshipItemViewModel(rel);
        vm.PropertyChanged += (_, _) => MarkNovelDirty();
        BibleRelationships.Add(vm);
        SaveCurrentNovel(showStatus: false);
        StatusMessage = "登場人物の関係を追加しました。";
    }

    private void DeleteRelationship(RelationshipItemViewModel? vm)
    {
        if (SelectedNovel is null || vm is null) return;
        SelectedNovel.Model.Bible.Relationships.Remove(vm.Model);
        BibleRelationships.Remove(vm);
        SaveCurrentNovel(showStatus: false);
    }

    private void AddLoreEntry()
    {
        if (SelectedNovel is null) return;
        var lore = new LoreEntry { Name = $"固有設定 {BibleLoreEntries.Count + 1}", Category = LoreCategory.Location };
        SelectedNovel.Model.Bible.LoreEntries.Add(lore);
        var vm = new LoreItemViewModel(lore);
        vm.PropertyChanged += (_, _) => MarkNovelDirty();
        BibleLoreEntries.Add(vm);
        SelectedLore = vm;
        SaveCurrentNovel(showStatus: false);
        StatusMessage = $"固有設定「{lore.Name}」を追加しました。";
    }

    private void DeleteSelectedLore()
    {
        if (SelectedNovel is null || SelectedLore is null) return;
        var target = SelectedLore;
        SelectedNovel.Model.Bible.LoreEntries.Remove(target.Model);
        BibleLoreEntries.Remove(target);
        SelectedLore = BibleLoreEntries.FirstOrDefault();
        SaveCurrentNovel(showStatus: false);
        StatusMessage = $"固有設定「{target.Name}」を削除しました。";
    }

    private void AddForeshadowing()
    {
        if (SelectedNovel is null) return;
        var fsh = new ForeshadowingEntry
        {
            Title = $"新しい伏線 {BibleForeshadowings.Count + 1}",
            PlantedInEpisode = SelectedEpisode?.EpisodeLabel ?? "第1話",
            Status = ForeshadowingStatus.Unresolved
        };
        SelectedNovel.Model.Bible.Foreshadowings.Add(fsh);
        var vm = new ForeshadowingItemViewModel(fsh);
        vm.PropertyChanged += (_, _) => MarkNovelDirty();
        BibleForeshadowings.Add(vm);
        SelectedForeshadowing = vm;
        SaveCurrentNovel(showStatus: false);
        StatusMessage = $"伏線「{fsh.Title}」を追加しました。";
    }

    private void DeleteSelectedForeshadowing()
    {
        if (SelectedNovel is null || SelectedForeshadowing is null) return;
        var target = SelectedForeshadowing;
        SelectedNovel.Model.Bible.Foreshadowings.Remove(target.Model);
        BibleForeshadowings.Remove(target);
        SelectedForeshadowing = BibleForeshadowings.FirstOrDefault();
        SaveCurrentNovel(showStatus: false);
        StatusMessage = $"伏線「{target.Title}」を削除しました。";
    }

    private void AddTimelineEvent()
    {
        if (SelectedNovel is null) return;
        var ev = new TimelineEvent
        {
            EpisodeLabel = SelectedEpisode?.EpisodeLabel ?? "第1話",
            Title = "重要な出来事"
        };
        SelectedNovel.Model.Bible.TimelineEvents.Add(ev);
        var vm = new TimelineEventItemViewModel(ev);
        vm.PropertyChanged += (_, _) => MarkNovelDirty();
        BibleTimelineEvents.Add(vm);
        SaveCurrentNovel(showStatus: false);
    }

    private void DeleteTimelineEvent(TimelineEventItemViewModel? vm)
    {
        if (SelectedNovel is null || vm is null) return;
        SelectedNovel.Model.Bible.TimelineEvents.Remove(vm.Model);
        BibleTimelineEvents.Remove(vm);
        SaveCurrentNovel(showStatus: false);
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
        StatusMessage = $"候補「{candidateVm.Name}」を却下しました。";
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

        string? customDir = null;
        if (ChooseCustomExportFolder)
        {
            var dlg = new OpenFolderDialog
            {
                Title = "出力先フォルダを選択"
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
            ExportFormatKind.PlainTextUtf8 => "プレーンテキスト (UTF-8)",
            ExportFormatKind.MarkdownWithImages => "Markdown ＋ 画像",
            ExportFormatKind.AozoraBunkoWithImages => "青空文庫形式 ＋ 画像",
            ExportFormatKind.HtmlWithImages => "HTML ＋ 画像",
            _ => format.ToString()
        };
        var scopeLabel = isFullNovelExport
            ? $"作品全体（{episodes.Count}話）"
            : isStandalone
                ? $"未所属エピソード「{SelectedEpisode.DisplayTitle}」"
                : SelectedEpisode.DisplayTitle;
        LastExportSummary = $"出力完了: {formatLabel}\n対象: {scopeLabel}\nファイル: {res.MainFilePath}\n同梱画像: {res.CopiedImageCount} 枚";
        StatusMessage = $"{formatLabel} で出力しました: {Path.GetFileName(res.MainFilePath)}";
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
        AssetNovelScopeOptions.Clear();
        AssetNovelScopeOptions.Add(new ScopeOption { Id = null, DisplayName = "全作品共通" });
        foreach (var n in Novels)
        {
            AssetNovelScopeOptions.Add(new ScopeOption { Id = n.Id, DisplayName = n.DisplayTitle });
        }

        AssetCharacterScopeOptions.Clear();
        AssetCharacterScopeOptions.Add(new ScopeOption { Id = null, DisplayName = "指定なし（作品全体）" });
        if (SelectedNovel is not null)
        {
            foreach (var c in SelectedNovel.Model.Bible.Characters)
            {
                AssetCharacterScopeOptions.Add(new ScopeOption { Id = c.Id, DisplayName = c.DisplayName });
            }
        }
    }

    private void RefreshFilteredReferenceAssets()
    {
        FilteredReferenceAssets.Clear();
        var novelId = SelectedNovel?.Id;
        IEnumerable<ReferenceAssetViewModel> query = SelectedAssetScopeFilter switch
        {
            "この作品の参考画像" => ReferenceAssets.Where(a => string.Equals(a.NovelId, novelId, StringComparison.Ordinal)),
            "全作品共通" => ReferenceAssets.Where(a => string.IsNullOrWhiteSpace(a.NovelId)),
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
        var dlg = new OpenFileDialog
        {
            Title = "参考画像・キャラクターシートを選択（複数選択可）",
            Filter = "画像ファイル|*.png;*.jpg;*.jpeg;*.webp|すべてのファイル|*.*",
            Multiselect = true
        };
        if (dlg.ShowDialog() != true) return;

        var scopeNovelId = SelectedAssetScopeFilter == "全作品共通" ? null : SelectedNovel?.Id;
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
        RefreshFilteredReferenceAssets();
        SelectedReferenceAsset = lastAdded ?? SelectedReferenceAsset;
        RebuildSelectedSlotReferenceOptions();
        RebuildSelectedCharacterReferenceOptions();
        StatusMessage = $"{dlg.FileNames.Length} 件の参考画像を登録しました。";
    }

    private void SaveReferenceAssets()
    {
        foreach (var vm in ReferenceAssets)
        {
            vm.Model.UpdatedAt = DateTimeOffset.Now;
        }
        Repository.SaveReferenceAssets(ReferenceAssets.Select(a => a.Model));
        RefreshFilteredReferenceAssets();
        RebuildSelectedSlotReferenceOptions();
        RebuildSelectedCharacterReferenceOptions();
        StatusMessage = "参考画像ライブラリを保存しました。";
    }

    private void DeleteSelectedReferenceAsset()
    {
        if (SelectedReferenceAsset is null) return;
        var target = SelectedReferenceAsset;
        Repository.DeleteReferenceAssetFileIfExists(target.Model);
        ReferenceAssets.Remove(target);
        Repository.SaveReferenceAssets(ReferenceAssets.Select(a => a.Model));
        RefreshFilteredReferenceAssets();
        RebuildSelectedSlotReferenceOptions();
        RebuildSelectedCharacterReferenceOptions();
        StatusMessage = $"参考画像「{target.Name}」を削除しました。";
    }

    // --- Settings, Secrets, CLI Diagnostics, Auto-Update ---

    public void SaveSettings()
    {
        Repository.SaveSettings(Settings);
        StatusMessage = "設定を保存しました (data/config/settings.json)。";
    }

    public void SetGeminiApiKey(string rawKey)
    {
        SecretStore.SetSecret(SecretKeys.GeminiApiKey, rawKey);
        RefreshSecretStatuses();
        StatusMessage = "Gemini API Key を DPAPI で暗号化保存しました。";
    }

    public void ClearGeminiApiKey()
    {
        SecretStore.RemoveSecret(SecretKeys.GeminiApiKey);
        RefreshSecretStatuses();
        StatusMessage = "Gemini API Key を削除しました。";
    }

    public void SetNanoBananaApiKey(string rawKey)
    {
        SecretStore.SetSecret(SecretKeys.NanoBananaApiKey, rawKey);
        RefreshSecretStatuses();
        StatusMessage = "Nano Banana API Key を DPAPI で暗号化保存しました。";
    }

    public void ClearNanoBananaApiKey()
    {
        SecretStore.RemoveSecret(SecretKeys.NanoBananaApiKey);
        RefreshSecretStatuses();
        StatusMessage = "Nano Banana API Key を削除しました。";
    }

    private void RefreshSecretStatuses()
    {
        ApplySecretStatuses(
            SecretStore.HasSecret(SecretKeys.GeminiApiKey),
            SecretStore.HasSecret(SecretKeys.NanoBananaApiKey));
    }

    private void ApplySecretStatuses(bool hasGemini, bool hasNanoBanana)
    {
        GeminiApiKeyStatusText = hasGemini ? "登録済み（DPAPI暗号化）" : "未登録";
        NanoBananaApiKeyStatusText = hasNanoBanana ? "登録済み（DPAPI暗号化）" : "未登録";
        OnPropertyChanged(nameof(SecretLoadWarning));
    }

    private async Task DiagnoseCliAsync()
    {
        await RunBusyAsync("Antigravity CLI (agy) のバージョン・ログイン状態・クォータを確認しています...", async ct =>
        {
            var res = await CliRunner.DiagnoseAsync(Settings, ct);
            CliDiagnosticMessage = res.Message;
            StatusMessage = res.IsAuthenticated
                ? "Antigravity CLI の接続とサインインを確認しました。"
                : "Antigravity CLI の診断が完了しました（詳細を確認してください）。";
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
