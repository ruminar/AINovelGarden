using AINovelGarden.Infrastructure;
using AINovelGarden.Models;
using AINovelGarden.Services;

namespace AINovelGarden.ViewModels;

public sealed partial class MainViewModel
{
    /// <summary>
    /// Optional test/override hook for strict save-before-close verification.
    /// </summary>
    internal Action? SaveBeforeCloseTestHook { get; set; }

    /// <summary>
    /// Prepares a novel in the main window to be opened in a detached window:
    /// saves any pending edits for that novel, switches selection away if currently selected,
    /// and hides it from the main window tree without moving or modifying its files on disk.
    /// </summary>
    public bool TryPrepareDetachNovel(string novelId, out string? errorMessage)
    {
        errorMessage = null;
        if (!IsMainWindow)
        {
            return false;
        }

        var loc = LocalizationService.Instance;
        var targetVm = Novels.FirstOrDefault(n => string.Equals(n.Id, novelId, StringComparison.Ordinal));
        if (targetVm is null)
        {
            return false;
        }

        if (IsNovelLockedByBatch(novelId))
        {
            errorMessage = loc.Get("Batch.Error.TargetNovelLocked");
            return false;
        }

        if ((IsBusy || IsSendingConsultation || IsConsultationModeBusy || IsPlotGrowthBusy) &&
            SelectedNovel is not null &&
            string.Equals(SelectedNovel.Id, novelId, StringComparison.Ordinal))
        {
            errorMessage = loc.Get("Dialog.DetachBlockedBusy.Body");
            return false;
        }

        // Flush any dirty edits for this novel BEFORE transferring display ownership
        try
        {
            if (SelectedEpisode is not null &&
                !SelectedEpisode.Model.IsStandalone &&
                string.Equals(SelectedEpisode.Model.NovelId, novelId, StringComparison.Ordinal))
            {
                SaveCurrentEpisode(showStatus: false);
                SaveRevisionStateIfDirty();
            }

            if (SelectedNovel is not null &&
                string.Equals(SelectedNovel.Id, novelId, StringComparison.Ordinal))
            {
                SaveConsultationSessionIfDirty();
                SavePlotGrowthSessionIfDirty();
                SaveCurrentNovel(showStatus: false);
            }
        }
        catch (Exception ex)
        {
            errorMessage = ex.Message;
            return false;
        }

        // Switch main window away if this novel was selected so the same novel is never edited in two windows
        if (SelectedNovel is not null && string.Equals(SelectedNovel.Id, novelId, StringComparison.Ordinal))
        {
            var nextVisible = Novels.FirstOrDefault(n =>
                !string.Equals(n.Id, novelId, StringComparison.Ordinal) &&
                !_hiddenNovelIds.Contains(n.Id) &&
                !IsNovelDetached(n.Id));

            _suppressAutoSave = true;
            try
            {
                _isCurrentEpisodeDirty = false;
                _isCurrentNovelDirty = false;
                SelectedNovel = nextVisible;
                if (nextVisible is null)
                {
                    SelectedEpisode = _standaloneEpisodes.Count > 0
                        ? FindOrCreateEpisodeVmForTree(_standaloneEpisodes[0], loc.Get("Common.Standalone"))
                        : null;
                }
            }
            finally
            {
                _suppressAutoSave = false;
            }
        }

        RebuildExplorerTree();
        StatusMessage = loc.Format("Status.NovelOpenedInNewWindow", targetVm.DisplayTitle);
        RelayCommand.RaiseCanExecuteChanged();
        return true;
    }

    /// <summary>
    /// Restores a detached novel back into the main window tree at its exact original display position,
    /// reloading its latest saved metadata and episodes from disk.
    /// </summary>
    public void ReattachNovelFromDetachedWindow(string novelId, string? lastWorkedEpisodeId)
    {
        if (!IsMainWindow || string.IsNullOrWhiteSpace(novelId))
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(lastWorkedEpisodeId))
        {
            Settings.TreeNavigation.LastEpisodeIdByNovel[novelId] = lastWorkedEpisodeId;
        }

        var idx = -1;
        for (var i = 0; i < Novels.Count; i++)
        {
            if (string.Equals(Novels[i].Id, novelId, StringComparison.Ordinal))
            {
                idx = i;
                break;
            }
        }

        NovelItemViewModel? restoredVm = null;
        if (idx >= 0)
        {
            var existing = Novels[idx];
            var reloaded = Repository.LoadNovelByFolder(existing.Model.FolderName)
                ?? Repository.LoadAllNovels(readOnly: _readOnlyProbe).FirstOrDefault(n => string.Equals(n.Id, novelId, StringComparison.Ordinal));
            if (reloaded is not null)
            {
                restoredVm = new NovelItemViewModel(reloaded);
                Novels[idx] = restoredVm;
                _episodesByNovelId[novelId] = Repository.LoadEpisodesForNovel(reloaded, readOnly: _readOnlyProbe, loadBodies: false);
            }
            else
            {
                Novels.RemoveAt(idx);
                _episodesByNovelId.Remove(novelId);
            }
        }

        RebuildExplorerTree();

        // Only auto-select the returned novel if main window currently has nothing selected
        if (restoredVm is not null &&
            SelectedNovel is null &&
            SelectedEpisode is null &&
            !_hiddenNovelIds.Contains(restoredVm.Id) &&
            !IsNovelDetached(restoredVm.Id))
        {
            _suppressAutoSave = true;
            try
            {
                SelectedNovel = restoredVm;
            }
            finally
            {
                _suppressAutoSave = false;
            }
            RebuildExplorerTree();
        }

        if (restoredVm is not null)
        {
            StatusMessage = LocalizationService.Instance.Format("Status.NovelReturnedFromWindow", restoredVm.DisplayTitle);
        }
        RelayCommand.RaiseCanExecuteChanged();
    }

    public string? GetLastWorkedEpisodeIdForDetachedNovel()
    {
        if (!IsDetachedNovelWindow || string.IsNullOrWhiteSpace(_detachedNovelId))
        {
            return null;
        }

        if (SelectedEpisode is not null && !SelectedEpisode.Model.IsStandalone)
        {
            return SelectedEpisode.Id;
        }

        return Settings.TreeNavigation.LastEpisodeIdByNovel.TryGetValue(_detachedNovelId, out var id) ? id : null;
    }

    /// <summary>
    /// Strict fail-closed save invoked when closing a window.
    /// Returns false (with an error message) if an AI task is running or saving fails,
    /// signaling the caller to cancel closing so no user data is ever lost.
    /// </summary>
    public bool TrySaveBeforeClose(out string? errorMessage)
    {
        errorMessage = null;
        var loc = LocalizationService.Instance;

        if (IsBusy || IsSendingConsultation || IsConsultationModeBusy || IsPlotGrowthBusy || IsBatchRunning)
        {
            errorMessage = loc.Get("Dialog.CloseBlockedBusy.Body");
            return false;
        }

        try
        {
            SaveBeforeCloseTestHook?.Invoke();

            if (IsWorkspaceLoaded)
            {
                SaveConsultationSessionIfDirty();
                SavePlotGrowthSessionIfDirty();

                if (SelectedEpisode is not null)
                {
                    SaveCurrentEpisode(showStatus: false);
                    SaveRevisionStateIfDirty();
                }

                if (SelectedNovel is not null)
                {
                    SaveCurrentNovel(showStatus: false);
                }

                if (IsMainWindow)
                {
                    SyncTreeStateToSettings();
                }
            }

            if (IsMainWindow && !_readOnlyProbe)
            {
                Repository.SaveSettings(Settings);
            }

            return true;
        }
        catch (Exception ex)
        {
            errorMessage = ex.Message;
            return false;
        }
    }

    public void ReloadReferenceAssetsFromDisk()
    {
        if (!IsWorkspaceLoaded) return;
        var selectedId = SelectedReferenceAsset?.Id;
        ReferenceAssets.Clear();
        foreach (var asset in Repository.LoadReferenceAssets())
        {
            ReferenceAssets.Add(new ReferenceAssetViewModel(asset, Paths));
        }
        _assetsCollectionsDirty = true;
        if (IsAssetsActive)
        {
            EnsureAssetsCollectionsLoaded();
            if (!string.IsNullOrWhiteSpace(selectedId))
            {
                SelectedReferenceAsset = FilteredReferenceAssets.FirstOrDefault(a => string.Equals(a.Id, selectedId, StringComparison.Ordinal))
                    ?? FilteredReferenceAssets.FirstOrDefault();
            }
        }
        RebuildSelectedSlotReferenceOptions();
        RebuildSelectedCharacterReferenceOptions();
    }

    public void SyncSharedSettingsFromPeerWindow(AppSettings source)
    {
        Settings.UiLanguage = source.UiLanguage;
        Settings.ThemeMode = source.ThemeMode;
        Settings.BodyFontFamily = source.BodyFontFamily;
        Settings.EditorFontSize = source.EditorFontSize;
        Settings.PreviewFontSize = source.PreviewFontSize;
        Settings.ConsultationFontSize = source.ConsultationFontSize;
        Settings.ParagraphIndent.HorizontalIndentFirstChar = source.ParagraphIndent.HorizontalIndentFirstChar;
        Settings.ParagraphIndent.HorizontalIndentDialogue = source.ParagraphIndent.HorizontalIndentDialogue;
        Settings.ParagraphIndent.VerticalIndentFirstChar = source.ParagraphIndent.VerticalIndentFirstChar;
        Settings.ParagraphIndent.VerticalIndentDialogue = source.ParagraphIndent.VerticalIndentDialogue;
        Settings.ExportIndentMode = source.ExportIndentMode;
        Settings.TextAiProvider = source.TextAiProvider;
        Settings.OllamaBaseUrl = source.OllamaBaseUrl;
        Settings.OllamaModel = source.OllamaModel;
        Settings.OllamaContextLength = source.OllamaContextLength;
        Settings.OllamaTemperature = source.OllamaTemperature;
        Settings.OllamaTopP = source.OllamaTopP;
        Settings.OllamaMaxTokens = source.OllamaMaxTokens;
        Settings.OllamaTimeoutSeconds = source.OllamaTimeoutSeconds;
        Settings.DefaultAuthor = source.DefaultAuthor;
        Settings.DefaultGenre = source.DefaultGenre;
        Settings.DefaultSynopsis = source.DefaultSynopsis;
        Settings.DefaultWorldSetting = source.DefaultWorldSetting;
        Settings.DefaultNovelStyle = source.DefaultNovelStyle;
        Settings.DefaultArtStyleHint = source.DefaultArtStyleHint;
        Settings.DefaultEpisodeWordCount = source.DefaultEpisodeWordCount;
        SyncOllamaSettingsToFields();

        OnPropertyChanged(nameof(ThemeMode));
        OnPropertyChanged(nameof(BodyFontFamilyKind));
        OnPropertyChanged(nameof(BodyFontFamily));
        OnPropertyChanged(nameof(EditorFontSize));
        OnPropertyChanged(nameof(EditorFontSizeDisplay));
        OnPropertyChanged(nameof(PreviewFontSize));
        OnPropertyChanged(nameof(PreviewFontSizeDisplay));
        OnPropertyChanged(nameof(ConsultationFontSize));
        OnPropertyChanged(nameof(ConsultationFontSizeDisplay));
        OnPropertyChanged(nameof(HorizontalIndentFirstChar));
        OnPropertyChanged(nameof(HorizontalIndentDialogue));
        OnPropertyChanged(nameof(VerticalIndentFirstChar));
        OnPropertyChanged(nameof(VerticalIndentDialogue));
        OnPropertyChanged(nameof(ExportIndentMode));
        OnPropertyChanged(nameof(SelectedUiLanguage));
        NotifyPreviewAppearanceChanged();
    }

    public void ReleaseEventSubscriptions()
    {
        LocalizationService.Instance.LanguageChanged -= OnLocalizationLanguageChanged;
        if (_windowCoordinator is not null)
        {
            _windowCoordinator.BatchLockChanged -= OnCoordinatorBatchLockChanged;
        }
    }
}
