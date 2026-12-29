using System.IO;
using System.Windows;
using System.Windows.Input;
using AINovelGarden.Infrastructure;
using AINovelGarden.Models;
using AINovelGarden.Services;
using AINovelGarden.Views;

namespace AINovelGarden.ViewModels;

public sealed partial class MainViewModel
{
    public ICommand CompleteSelectedCharacterWithAiCommand { get; private set; } = null!;
    public ICommand GenerateCharacterSheetCommand { get; private set; } = null!;
    public ICommand PasteCharacterReferenceImageCommand { get; private set; } = null!;
    public ICommand PasteReferenceAssetsFromClipboardCommand { get; private set; } = null!;
    public ICommand PasteIllustrationImageFromClipboardCommand { get; private set; } = null!;
    public ICommand DeleteReferenceAssetByIdCommand { get; private set; } = null!;
    public ICommand OpenReferenceAssetPreviewCommand { get; private set; } = null!;

    /// <summary>
    /// Optional dialog factory hook for Character Sheet generation (allows headless unit testing).
    /// Parameters: (characterDisplayName, initialPrompt, hasLinkedRefs) -> selected options or null if canceled.
    /// </summary>
    public Func<string, string, bool, CharacterSheetGenerationOptions?>? ShowCharacterSheetDialogHandler { get; set; }

    /// <summary>
    /// Optional confirmation hook when deleting a ReferenceAsset that is still checked/referenced
    /// by a character or illustration slot (defaults to Yes/No warning MessageBox in UI).
    /// </summary>
    public Func<string, string, bool>? ConfirmReferenceAssetDeleteHandler { get; set; }

    private void InitializeCharacterAndClipboardCommands()
    {
        CompleteSelectedCharacterWithAiCommand = new AsyncRelayCommand(
            async () => { await CompleteSelectedCharacterWithAiAsync(); },
            () => SelectedNovel is not null && SelectedCharacter is not null && !IsSelectedNovelLockedByBatch && !IsBusy,
            HandleAsyncError);

        GenerateCharacterSheetCommand = new AsyncRelayCommand(
            async () => { await GenerateCharacterSheetForSelectedCharacterAsync(); },
            () => SelectedNovel is not null && SelectedCharacter is not null && !IsSelectedNovelLockedByBatch && !IsBusy,
            HandleAsyncError);

        PasteCharacterReferenceImageCommand = new RelayCommand(
            PasteCharacterReferenceImageFromClipboard,
            () => SelectedNovel is not null && SelectedCharacter is not null && !IsSelectedNovelLockedByBatch);

        PasteReferenceAssetsFromClipboardCommand = new RelayCommand(
            PasteReferenceAssetsFromClipboard,
            () => !IsBusy);

        PasteIllustrationImageFromClipboardCommand = new RelayCommand(
            PasteIllustrationImageFromClipboard,
            () => SelectedEpisode is not null && SelectedIllustration is not null && !IsSelectedNovelLockedByBatch);

        DeleteReferenceAssetByIdCommand = new RelayCommand(
            p => DeleteReferenceAssetByParameter(p),
            p => p is not null && !IsSelectedNovelLockedByBatch);

        OpenReferenceAssetPreviewCommand = new RelayCommand(
            p => OpenReferenceAssetPreview(p),
            p => ResolveAssetPreviewTarget(p).Path is not null);
    }

    public void OpenReferenceAssetPreview(object? parameter)
    {
        var (path, title) = ResolveAssetPreviewTarget(parameter);
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;

        var win = new ImagePreviewWindow(path, title);
        var owner = Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive)
                    ?? Application.Current?.MainWindow;
        if (owner is not null && owner != win)
        {
            win.Owner = owner;
        }
        win.Show();
    }

    private static (string? Path, string? Title) ResolveAssetPreviewTarget(object? parameter) => parameter switch
    {
        SelectableReferenceAssetViewModel sel => (sel.AbsoluteImagePath, sel.Name),
        ReferenceAssetViewModel vm => (vm.AbsoluteImagePath, vm.Name),
        string path when !string.IsNullOrWhiteSpace(path) => (path, Path.GetFileName(path)),
        _ => (null, null)
    };

    public int ImportDroppedImageFilesToSelectedCharacter(IEnumerable<string> droppedPaths)
    {
        var valid = droppedPaths.Where(p => ClipboardImageService.IsSupportedImageFile(p) && File.Exists(p)).ToList();
        return valid.Count == 0 ? 0 : ImportClipboardPayloadToSelectedCharacter(new ClipboardImagePayload { FilePaths = valid });
    }

    public int ImportDroppedImageFilesToReferenceAssets(IEnumerable<string> droppedPaths)
    {
        var valid = droppedPaths.Where(p => ClipboardImageService.IsSupportedImageFile(p) && File.Exists(p)).ToList();
        return valid.Count == 0 ? 0 : ImportClipboardPayloadToReferenceAssets(new ClipboardImagePayload { FilePaths = valid });
    }

    public bool ImportDroppedImageFileToSelectedIllustration(IEnumerable<string> droppedPaths)
    {
        var valid = droppedPaths.Where(p => ClipboardImageService.IsSupportedImageFile(p) && File.Exists(p)).ToList();
        return valid.Count > 0 && ImportClipboardPayloadToSelectedIllustration(new ClipboardImagePayload { FilePaths = valid });
    }

    public List<string> FindReferenceAssetUsages(string assetId)
    {
        var usages = new List<string>();
        if (string.IsNullOrWhiteSpace(assetId)) return usages;

        var loc = LocalizationService.Instance;
        foreach (var novelVm in Novels)
        {
            var novel = novelVm.Model;
            foreach (var ch in novel.Bible.Characters)
            {
                if (ch.ReferenceAssetIds.Contains(assetId, StringComparer.Ordinal))
                {
                    usages.Add(loc.Format("Assets.DeleteInUseCharEntry", novel.DisplayTitle, ch.DisplayName));
                }
            }

            foreach (var ep in GetOrLoadCachedEpisodes(novel))
            {
                foreach (var slot in ep.Illustrations)
                {
                    if (slot.ReferenceAssetIds.Contains(assetId, StringComparer.Ordinal))
                    {
                        usages.Add(loc.Format("Assets.DeleteInUseIllEntry", novel.DisplayTitle, ep.EpisodeLabel, slot.Title));
                    }
                }
            }
        }

        foreach (var ep in _standaloneEpisodes)
        {
            foreach (var slot in ep.Illustrations)
            {
                if (slot.ReferenceAssetIds.Contains(assetId, StringComparer.Ordinal))
                {
                    usages.Add(loc.Format("Assets.DeleteInUseStandaloneIllEntry", ep.DisplayTitle, slot.Title));
                }
            }
        }

        return usages;
    }

    public bool DeleteReferenceAssetByParameter(object? parameter)
    {
        var assetId = parameter switch
        {
            SelectableReferenceAssetViewModel sel => sel.Asset.Id,
            ReferenceAssetViewModel vm => vm.Id,
            string id => id,
            _ => null
        };
        if (string.IsNullOrWhiteSpace(assetId)) return false;

        var target = ReferenceAssets.FirstOrDefault(a => string.Equals(a.Id, assetId, StringComparison.Ordinal));
        if (target is null) return false;

        var loc = LocalizationService.Instance;
        var usages = FindReferenceAssetUsages(assetId);
        if (usages.Count > 0)
        {
            const int maxDisplay = 8;
            var lines = usages.Take(maxDisplay).Select(u => $"・{u}").ToList();
            if (usages.Count > maxDisplay)
            {
                lines.Add(loc.Format("Assets.DeleteInUseMore", usages.Count - maxDisplay));
            }

            var title = loc.Get("Assets.DeleteInUseTitle");
            var body = loc.Format("Assets.DeleteInUseMessage", target.Name, usages.Count, string.Join("\n", lines));

            bool confirmed;
            if (ConfirmReferenceAssetDeleteHandler is not null)
            {
                confirmed = ConfirmReferenceAssetDeleteHandler(title, body);
            }
            else
            {
                var owner = Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive)
                            ?? Application.Current?.MainWindow;
                var result = owner is not null
                    ? MessageBox.Show(owner, body, title, MessageBoxButton.YesNo, MessageBoxImage.Warning)
                    : MessageBox.Show(body, title, MessageBoxButton.YesNo, MessageBoxImage.Warning);
                confirmed = result == MessageBoxResult.Yes;
            }

            if (!confirmed)
            {
                return false;
            }
        }

        Repository.DeleteReferenceAssetFileIfExists(target.Model);
        ReferenceAssets.Remove(target);
        if (ReferenceEquals(SelectedReferenceAsset, target))
        {
            SelectedReferenceAsset = null;
        }

        // Clean up links across ALL novels (characters & episodes) and standalone episodes
        foreach (var novelVm in Novels)
        {
            var novel = novelVm.Model;
            var novelModified = false;
            foreach (var ch in novel.Bible.Characters)
            {
                if (ch.ReferenceAssetIds.RemoveAll(id => string.Equals(id, assetId, StringComparison.Ordinal)) > 0)
                {
                    novelModified = true;
                }
            }
            if (novelModified)
            {
                var eps = GetOrLoadCachedEpisodes(novel);
                Repository.SaveNovel(novel, eps);
                if (SelectedNovel is not null && string.Equals(SelectedNovel.Id, novel.Id, StringComparison.Ordinal))
                {
                    foreach (var chVm in BibleCharacters)
                    {
                        chVm.RefreshAssetCount();
                    }
                }
            }

            foreach (var ep in GetOrLoadCachedEpisodes(novel))
            {
                var epModified = false;
                foreach (var slot in ep.Illustrations)
                {
                    if (slot.ReferenceAssetIds.RemoveAll(id => string.Equals(id, assetId, StringComparison.Ordinal)) > 0)
                    {
                        epModified = true;
                    }
                }
                if (epModified)
                {
                    Repository.EnsureEpisodeBodyLoaded(novel, ep);
                    Repository.SaveEpisode(novel, ep);
                }
            }
        }

        foreach (var ep in _standaloneEpisodes)
        {
            var epModified = false;
            foreach (var slot in ep.Illustrations)
            {
                if (slot.ReferenceAssetIds.RemoveAll(id => string.Equals(id, assetId, StringComparison.Ordinal)) > 0)
                {
                    epModified = true;
                }
            }
            if (epModified)
            {
                Repository.EnsureEpisodeBodyLoaded(null, ep);
                Repository.SaveEpisode(null, ep);
            }
        }

        Repository.SaveReferenceAssets(ReferenceAssets.Select(a => a.Model));
        _windowCoordinator?.NotifyReferenceAssetsChanged(WindowId);
        RefreshFilteredReferenceAssets();
        RebuildSelectedSlotReferenceOptions();
        RebuildSelectedCharacterReferenceOptions();
        StatusMessage = loc.Format("Status.AssetDeleted", target.Name);
        return true;
    }

    public async Task<int> CompleteSelectedCharacterWithAiAsync()
    {
        if (SelectedNovel is null || SelectedCharacter is null || IsSelectedNovelLockedByBatch || IsBusy)
        {
            return 0;
        }

        var loc = LocalizationService.Instance;
        var novel = SelectedNovel.Model;
        var charVm = SelectedCharacter;
        var targetProfile = charVm.Model;

        // Gather optional Consultation Mode summary for richer context
        string? consultSummary = null;
        var consultSession = Repository.LoadConsultationSession(novel);
        if (consultSession is not null)
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(consultSession.Concept.ThemeAndHook.Value))
                parts.Add(consultSession.Concept.ThemeAndHook.Value.Trim());
            if (!string.IsNullOrWhiteSpace(consultSession.Concept.Synopsis.Value))
                parts.Add(consultSession.Concept.Synopsis.Value.Trim());
            if (!string.IsNullOrWhiteSpace(consultSession.Concept.WorldSetting.Value))
                parts.Add(consultSession.Concept.WorldSetting.Value.Trim());
            if (parts.Count > 0)
                consultSummary = string.Join("\n", parts);
        }

        var filled = 0;
        await RunBusyAsync(loc.Format("Bible.CharComplete.BusyMessage", charVm.DisplayName), async ct =>
        {
            var result = await AiService.CompleteCharacterProfileAsync(
                new CharacterProfileCompletionRequest
                {
                    Novel = novel,
                    TargetCharacter = targetProfile,
                    ConsultationContextSummary = consultSummary
                },
                Settings,
                ct);

            filled = StoryBibleService.ApplyCharacterCompletion(targetProfile, result);
            charVm.NotifyAllFieldsChanged();
            if (filled > 0)
            {
                SaveCurrentNovel(showStatus: false);
                RebuildNovelScopeOptions();
                StatusMessage = loc.Format("Bible.CharComplete.CompletedStatus", charVm.DisplayName, filled);
            }
            else
            {
                StatusMessage = loc.Format("Bible.CharComplete.NoBlankFieldsStatus", charVm.DisplayName);
            }
        });

        return filled;
    }

    public async Task<bool> GenerateCharacterSheetForSelectedCharacterAsync(
        CharacterSheetGenerationOptions? preconfiguredOptions = null)
    {
        if (SelectedNovel is null || SelectedCharacter is null || IsSelectedNovelLockedByBatch || IsBusy)
        {
            return false;
        }

        var loc = LocalizationService.Instance;
        var novel = SelectedNovel.Model;
        var charVm = SelectedCharacter;
        var profile = charVm.Model;

        var fallbackArtStyle = Settings.DefaultArtStyleHint;
        var defaultPrompt = StoryBibleService.BuildCharacterSheetDefaultPrompt(novel, profile, fallbackArtStyle);
        var linkedRefs = ResolveLinkedReferenceAssetsForCharacter(profile);

        CharacterSheetGenerationOptions? options = preconfiguredOptions;
        if (options is null)
        {
            if (ShowCharacterSheetDialogHandler is not null)
            {
                options = ShowCharacterSheetDialogHandler(charVm.DisplayName, defaultPrompt, linkedRefs.Count > 0);
            }
            else
            {
                var dlg = new CharacterSheetGenerateWindow(charVm.DisplayName, defaultPrompt, linkedRefs.Count > 0);
                var owner = Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive)
                            ?? Application.Current?.MainWindow;
                if (owner is not null && owner != dlg)
                {
                    dlg.Owner = owner;
                }

                if (dlg.ShowDialog() != true)
                {
                    return false;
                }
                options = dlg.ResultOptions;
            }
        }

        if (options is null || string.IsNullOrWhiteSpace(options.Prompt))
        {
            return false;
        }

        var finalPrompt = string.IsNullOrWhiteSpace(options.AdditionalInstruction)
            ? options.Prompt.Trim()
            : $"{options.Prompt.Trim()}\n\n{options.AdditionalInstruction.Trim()}";

        var artStyle = !string.IsNullOrWhiteSpace(novel.Bible.ArtStyleHint)
            ? novel.Bible.ArtStyleHint.Trim()
            : Settings.DefaultArtStyleHint;

        var refsToUse = options.UseLinkedReferenceAssets ? linkedRefs : [];
        var tempWorkDir = Path.Combine(Paths.DataDirectory, "cli-workspace", $"charsheet-{Guid.NewGuid():N}");
        var generatedSuccess = false;

        await RunBusyAsync(loc.Format("Bible.CharSheet.BusyMessage", charVm.DisplayName), async ct =>
        {
            try
            {
                Directory.CreateDirectory(tempWorkDir);
                var tempSlot = new IllustrationSlot
                {
                    Title = $"{charVm.DisplayName} Character Sheet",
                    Prompt = finalPrompt,
                    AspectRatio = string.IsNullOrWhiteSpace(options.AspectRatio) ? "16:9" : options.AspectRatio,
                    Status = IllustrationStatus.Approved
                };

                var req = new IllustrationGenerationRequest
                {
                    Slot = tempSlot,
                    EpisodeFolderAbsolutePath = tempWorkDir,
                    ArtStyleHint = artStyle,
                    ReferenceAssets = refsToUse
                };

                var genResult = await ImageService.GenerateAsync(req, Settings, ct);
                if (!genResult.Success || string.IsNullOrWhiteSpace(genResult.RelativeImagePath))
                {
                    var rawErr = !string.IsNullOrWhiteSpace(genResult.ErrorDetail)
                        ? genResult.ErrorDetail
                        : genResult.Message;
                    var errMsg = string.IsNullOrWhiteSpace(rawErr)
                        ? loc.Get("Bible.CharSheet.GenerateFailedFallback")
                        : rawErr;
                    StatusMessage = errMsg;
                    ShowErrorDialogHandler?.Invoke(loc.Get("Bible.CharSheet.DialogTitle"), errMsg);
                    return;
                }

                var generatedAbsPath = Path.Combine(tempWorkDir, genResult.RelativeImagePath.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(generatedAbsPath))
                {
                    StatusMessage = loc.Get("Bible.CharSheet.GenerateFailedFallback");
                    return;
                }

                // Optionally append the user's extra instruction to Appearance if explicitly requested
                if (options.AppendAdditionalToAppearance && !string.IsNullOrWhiteSpace(options.AdditionalInstruction))
                {
                    profile.Appearance = string.IsNullOrWhiteSpace(profile.Appearance)
                        ? options.AdditionalInstruction.Trim()
                        : $"{profile.Appearance.Trim()}\n{options.AdditionalInstruction.Trim()}";
                    charVm.NotifyAllFieldsChanged();
                }

                var assetName = $"{charVm.DisplayName} - {loc.Get("Bible.CharSheet.AssetNameSuffix")} ({DateTime.Now:MMdd-HHmm})";
                var asset = Repository.ImportReferenceAsset(
                    generatedAbsPath,
                    assetName,
                    ReferenceAssetCategory.CharacterSheet,
                    description: $"{SelectedNovel.DisplayTitle} / {charVm.DisplayName}",
                    promptHint: finalPrompt,
                    novelId: novel.Id,
                    characterId: profile.Id);

                ReferenceAssets.Add(new ReferenceAssetViewModel(asset, Paths));
                if (!profile.ReferenceAssetIds.Contains(asset.Id))
                {
                    profile.ReferenceAssetIds.Add(asset.Id);
                }

                Repository.SaveReferenceAssets(ReferenceAssets.Select(a => a.Model));
                _windowCoordinator?.NotifyReferenceAssetsChanged(WindowId);
                SaveCurrentNovel(showStatus: false);
                charVm.RefreshAssetCount();
                RebuildSelectedCharacterReferenceOptions();
                RefreshFilteredReferenceAssets();

                StatusMessage = loc.Format("Bible.CharSheet.CompletedStatus", charVm.DisplayName);
                generatedSuccess = true;
            }
            finally
            {
                try
                {
                    if (Directory.Exists(tempWorkDir))
                        Directory.Delete(tempWorkDir, recursive: true);
                }
                catch
                {
                    // Ignore temp cleanup failure
                }
            }
        });

        return generatedSuccess;
    }

    private List<ResolvedReferenceAsset> ResolveLinkedReferenceAssetsForCharacter(CharacterProfile profile)
    {
        var refs = new List<ResolvedReferenceAsset>();
        foreach (var refId in profile.ReferenceAssetIds)
        {
            var assetVm = ReferenceAssets.FirstOrDefault(a => string.Equals(a.Id, refId, StringComparison.Ordinal));
            if (assetVm is not null && File.Exists(assetVm.AbsoluteImagePath))
            {
                refs.Add(new ResolvedReferenceAsset
                {
                    Asset = assetVm.Model,
                    AbsoluteImagePath = assetVm.AbsoluteImagePath
                });
            }
        }
        return refs;
    }

    // --- Clipboard Image Paste (Character / Reference Assets / Illustrations) ---

    public void PasteCharacterReferenceImageFromClipboard()
    {
        if (SelectedNovel is null || SelectedCharacter is null || IsSelectedNovelLockedByBatch) return;
        var payload = ClipboardImageService.TryReadImageFromClipboard();
        if (payload is null || !payload.HasAny)
        {
            StatusMessage = LocalizationService.Instance.Get("Clipboard.NoImageFound");
            return;
        }
        ImportClipboardPayloadToSelectedCharacter(payload);
    }

    public int ImportClipboardPayloadToSelectedCharacter(ClipboardImagePayload payload)
    {
        if (SelectedNovel is null || SelectedCharacter is null || payload is null || !payload.HasAny) return 0;

        var loc = LocalizationService.Instance;
        var tempDir = Path.Combine(Paths.DataDirectory, "cli-workspace", "clipboard-tmp");
        var (files, tempToCleanup) = ClipboardImageService.MaterializeToFiles(payload, tempDir, "char-paste");
        if (files.Count == 0) return 0;

        try
        {
            var added = 0;
            foreach (var file in files)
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
                added++;
            }

            if (added > 0)
            {
                Repository.SaveReferenceAssets(ReferenceAssets.Select(a => a.Model));
                _windowCoordinator?.NotifyReferenceAssetsChanged(WindowId);
                SaveCurrentNovel(showStatus: false);
                SelectedCharacter.RefreshAssetCount();
                RebuildSelectedCharacterReferenceOptions();
                RefreshFilteredReferenceAssets();
                StatusMessage = loc.Format("Clipboard.CharacterRefPasted", SelectedCharacter.DisplayName, added);
            }
            return added;
        }
        finally
        {
            TryDeleteTempFile(tempToCleanup);
        }
    }

    public void PasteReferenceAssetsFromClipboard()
    {
        if (IsBusy) return;
        var payload = ClipboardImageService.TryReadImageFromClipboard();
        if (payload is null || !payload.HasAny)
        {
            StatusMessage = LocalizationService.Instance.Get("Clipboard.NoImageFound");
            return;
        }
        ImportClipboardPayloadToReferenceAssets(payload);
    }

    public int ImportClipboardPayloadToReferenceAssets(ClipboardImagePayload payload)
    {
        if (payload is null || !payload.HasAny) return 0;

        var loc = LocalizationService.Instance;
        var tempDir = Path.Combine(Paths.DataDirectory, "cli-workspace", "clipboard-tmp");
        var (files, tempToCleanup) = ClipboardImageService.MaterializeToFiles(payload, tempDir, "asset-paste");
        if (files.Count == 0) return 0;

        try
        {
            var scopeNovelId = SelectedAssetScopeFilter == AssetScopeFilterKind.Global ? null : SelectedNovel?.Id;
            ReferenceAssetViewModel? lastAdded = null;
            var added = 0;

            foreach (var file in files)
            {
                var asset = Repository.ImportReferenceAsset(
                    file,
                    Path.GetFileNameWithoutExtension(file),
                    ReferenceAssetCategory.CharacterSheet,
                    description: string.Empty,
                    promptHint: string.Empty,
                    novelId: scopeNovelId,
                    characterId: null);
                lastAdded = new ReferenceAssetViewModel(asset, Paths);
                ReferenceAssets.Add(lastAdded);
                added++;
            }

            if (added > 0)
            {
                Repository.SaveReferenceAssets(ReferenceAssets.Select(a => a.Model));
                _windowCoordinator?.NotifyReferenceAssetsChanged(WindowId);
                RefreshFilteredReferenceAssets();
                if (lastAdded is not null)
                {
                    SelectedReferenceAsset = lastAdded;
                }
                RebuildSelectedCharacterReferenceOptions();
                RebuildSelectedSlotReferenceOptions();
                StatusMessage = loc.Format("Clipboard.AssetsPasted", added);
            }

            return added;
        }
        finally
        {
            TryDeleteTempFile(tempToCleanup);
        }
    }

    public void PasteIllustrationImageFromClipboard()
    {
        if (SelectedEpisode is null || SelectedIllustration is null || IsSelectedNovelLockedByBatch) return;
        var payload = ClipboardImageService.TryReadImageFromClipboard();
        if (payload is null || !payload.HasAny)
        {
            StatusMessage = LocalizationService.Instance.Get("Clipboard.NoImageFound");
            return;
        }
        ImportClipboardPayloadToSelectedIllustration(payload);
    }

    public bool ImportClipboardPayloadToSelectedIllustration(ClipboardImagePayload payload)
    {
        if (SelectedEpisode is null || SelectedIllustration is null || payload is null || !payload.HasAny) return false;

        var loc = LocalizationService.Instance;
        var tempDir = Path.Combine(Paths.DataDirectory, "cli-workspace", "clipboard-tmp");
        var (files, tempToCleanup) = ClipboardImageService.MaterializeToFiles(payload, tempDir, "ill-paste");
        if (files.Count == 0) return false;

        try
        {
            var ownerNovel = GetRealOwnerNovel(SelectedEpisode.Model);
            Repository.ImportLocalImageForSlot(ownerNovel, SelectedEpisode.Model, SelectedIllustration.Model, files[0]);
            SelectedIllustration.RefreshVersions();
            SaveCurrentEpisode(showStatus: false);
            if (IsIllustrationRightPlacementActive)
            {
                RebuildIllustrationPlacementItems();
            }
            StatusMessage = loc.Format("Clipboard.IllustrationPasted", SelectedIllustration.Title);
            return true;
        }
        finally
        {
            TryDeleteTempFile(tempToCleanup);
        }
    }

    private static void TryDeleteTempFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // Ignore cleanup failure
        }
    }
}
