using System.IO;
using System.Windows;
using System.Windows.Input;
using AINovelGarden.Infrastructure;
using AINovelGarden.Models;
using AINovelGarden.Services;

namespace AINovelGarden.ViewModels;

public enum BatchIllustrationEngineChoice
{
    NanoBanana,
    ComfyUi
}

public sealed class BatchIllustrationDispatchRequest
{
    public BatchIllustrationEngineChoice Engine { get; init; } = BatchIllustrationEngineChoice.NanoBanana;
    public int ComfyUiDispatchCount { get; init; } = 1;
    public bool AutoGenerateMissingComfyUiPrompts { get; init; } = true;
}

public partial class MainViewModel
{
    private string _comfyUiDiagnosticMessage = string.Empty;
    private int _comfyUiSlotDispatchCount = 1;

    /// <summary>
    /// Host window hook to display the Episode Image Folder Picker dialog.
    /// </summary>
    public Func<string, IReadOnlyList<EpisodeFolderImageItem>, EpisodeFolderImageItem?>? ShowEpisodeImagePickerDialogHandler { get; set; }

    /// <summary>
    /// Host window hook to display the Batch Illustration Engine Choice dialog when clicking "Generate All Approved".
    /// </summary>
    public Func<IReadOnlyList<IllustrationSlot>, int, bool, BatchIllustrationDispatchRequest?>? ShowBatchIllustrationDispatchDialogHandler { get; set; }

    /// <summary>
    /// Host window hook for picking a directory path in Settings.
    /// </summary>
    public Func<string, string?, string?>? BrowseDirectoryDialogHandler { get; set; }

    /// <summary>
    /// Host window hook to display the Bulk Illustration Proposal confirmation &amp; live progress dialog.
    /// </summary>
    public Func<
        BulkIllustrationProposalPlan,
        bool,
        Func<bool, bool, IProgress<BulkIllustrationProposalProgress>, CancellationToken, Task<BulkIllustrationProposalResult>>,
        BulkIllustrationProposalResult?>? ShowBulkIllustrationProposalDialogHandler { get; set; }

    public ICommand SwitchIllustrationPromptTabCommand { get; private set; } = null!;
    public ICommand GenerateComfyUiPromptCommand { get; private set; } = null!;
    public ICommand DispatchToComfyUiCommand { get; private set; } = null!;
    public ICommand PickFromEpisodeImagesCommand { get; private set; } = null!;
    public ICommand RefreshEpisodeImagesCommand { get; private set; } = null!;
    public ICommand BrowseComfyUiDispatcherDirCommand { get; private set; } = null!;
    public ICommand DiagnoseComfyUiSettingsCommand { get; private set; } = null!;
    public ICommand BulkProposeIllustrationsForNodeCommand { get; private set; } = null!;

    public int ComfyUiSlotDispatchCount
    {
        get => _comfyUiSlotDispatchCount;
        set => SetProperty(ref _comfyUiSlotDispatchCount, Math.Clamp(value, 1, 20));
    }

    public IReadOnlyList<int> ComfyUiDispatchCountPresets { get; } = [1, 2, 3, 4, 5, 8, 10];

    public string ComfyUiDiagnosticMessage
    {
        get => _comfyUiDiagnosticMessage;
        set => SetProperty(ref _comfyUiDiagnosticMessage, value);
    }

    public string ComfyUiDispatcherDataDirectory
    {
        get => Settings.ComfyUiDispatcherDataDirectory;
        set
        {
            var next = value ?? string.Empty;
            if (!string.Equals(Settings.ComfyUiDispatcherDataDirectory, next, StringComparison.Ordinal))
            {
                Settings.ComfyUiDispatcherDataDirectory = next;
                OnPropertyChanged();
            }
        }
    }

    public string ComfyUiRemoteDataRootPath
    {
        get => Settings.ComfyUiRemoteDataRootPath;
        set
        {
            var next = value ?? string.Empty;
            if (!string.Equals(Settings.ComfyUiRemoteDataRootPath, next, StringComparison.Ordinal))
            {
                Settings.ComfyUiRemoteDataRootPath = next;
                OnPropertyChanged();
            }
        }
    }

    public int ComfyUiDefaultDispatchCount
    {
        get => Settings.ComfyUiDefaultDispatchCount;
        set
        {
            var clamped = Math.Clamp(value, 1, 20);
            if (Settings.ComfyUiDefaultDispatchCount != clamped)
            {
                Settings.ComfyUiDefaultDispatchCount = clamped;
                OnPropertyChanged();
                ComfyUiSlotDispatchCount = clamped;
            }
        }
    }

    public bool GenerateComfyUiPromptOnProposal
    {
        get => Settings.GenerateComfyUiPromptOnIllustrationProposal;
        set
        {
            if (Settings.GenerateComfyUiPromptOnIllustrationProposal != value)
            {
                Settings.GenerateComfyUiPromptOnIllustrationProposal = value;
                OnPropertyChanged();
                if (!_readOnlyProbe)
                {
                    try { Repository.SaveSettings(Settings); } catch { }
                }
            }
        }
    }

    internal NovelProject? GetRealOwnerNovelForUi(NovelEpisode episode) => GetRealOwnerNovel(episode);

    private void InitializeComfyUiSupport()
    {
        _comfyUiSlotDispatchCount = Math.Clamp(Settings.ComfyUiDefaultDispatchCount, 1, 20);

        SwitchIllustrationPromptTabCommand = new RelayCommand(
            p =>
            {
                if (SelectedIllustration is not null && p is string tab)
                {
                    SelectedIllustration.ActivePromptTab = tab;
                }
            },
            _ => SelectedIllustration is not null);

        GenerateComfyUiPromptCommand = new AsyncRelayCommand(
            GenerateComfyUiPromptForSelectedSlotAsync,
            () => SelectedEpisode is not null && SelectedIllustration is not null && !IsBusy,
            HandleAsyncError);

        DispatchToComfyUiCommand = new AsyncRelayCommand(
            DispatchSelectedIllustrationToComfyUiAsync,
            () => SelectedEpisode is not null && SelectedIllustration is not null && SelectedIllustration.IsApproved && !IsBusy,
            HandleAsyncError);

        PickFromEpisodeImagesCommand = new RelayCommand(
            PickImageFromEpisodeFolder,
            () => SelectedEpisode is not null && SelectedIllustration is not null);

        RefreshEpisodeImagesCommand = new RelayCommand(
            () =>
            {
                var sync = SyncCurrentEpisodeImagesFromDisk(saveIfChanged: true);
                var loc = LocalizationService.Instance;
                StatusMessage = sync.AnyChanges
                    ? loc.Format("Status.ComfyUiImagesSynced", sync.AddedVersionsCount, sync.AutoSelectedSlotsCount)
                    : loc.Get("Status.ComfyUiImagesUpToDate");
            },
            () => SelectedEpisode is not null);

        BrowseComfyUiDispatcherDirCommand = new RelayCommand(BrowseComfyUiDispatcherDirectory);
        DiagnoseComfyUiSettingsCommand = new RelayCommand(DiagnoseComfyUiSettings);
        BulkProposeIllustrationsForNodeCommand = new RelayCommand(
            p => RunBulkIllustrationProposalForNode(p as ExplorerTreeNodeViewModel),
            p => CanBulkProposeIllustrationsForNode(p as ExplorerTreeNodeViewModel));
    }

    private bool CanBulkProposeIllustrationsForNode(ExplorerTreeNodeViewModel? node)
    {
        if (IsBusy || node is null) return false;
        if (node.Kind is not (ExplorerNodeKind.Novel or ExplorerNodeKind.Chapter)) return false;
        var novel = node.Novel;
        return novel is not null && !IsNovelLockedByBatch(novel.Id);
    }

    private void RunBulkIllustrationProposalForNode(ExplorerTreeNodeViewModel? node)
    {
        if (node is null || ShowBulkIllustrationProposalDialogHandler is null) return;
        var novel = node.Novel?.Model;
        if (novel is null) return;

        var loc = LocalizationService.Instance;
        if (IsNovelLockedByBatch(novel.Id))
        {
            MessageBox.Show(
                loc.Get("Batch.Status.TargetNovelLocked"),
                loc.Get("Illustrations.BulkProposal.Title"),
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        // Flush any unsaved edits on the active episode first so latest prose is included
        SaveCurrentEpisode(showStatus: false);

        if (!_episodesByNovelId.TryGetValue(novel.Id, out var episodes))
        {
            episodes = Repository.LoadEpisodesForNovel(novel, loadBodies: false);
            _episodesByNovelId[novel.Id] = episodes;
        }

        var chapter = node.Kind == ExplorerNodeKind.Chapter ? node.Chapter?.Model : null;
        var plan = BulkIllustrationProposalService.BuildPlan(Repository, novel, episodes, chapter);

        var scopedAssets = ReferenceAssets
            .Where(a => string.IsNullOrWhiteSpace(a.Model.NovelId) || string.Equals(a.Model.NovelId, novel.Id, StringComparison.Ordinal))
            .Select(a => a.Model)
            .ToList();

        void NotifyEpisodeUpdatedOnUi(NovelEpisode updatedEp)
        {
            var dispatcher = Application.Current?.Dispatcher;
            void Apply()
            {
                if (SelectedEpisode is not null && string.Equals(SelectedEpisode.Model.Id, updatedEp.Id, StringComparison.Ordinal))
                {
                    var prevSuppress = _suppressAutoSave;
                    _suppressAutoSave = true;
                    try
                    {
                        CurrentIllustrations.Clear();
                        foreach (var slot in updatedEp.Illustrations.OrderBy(s => s.Order))
                        {
                            CurrentIllustrations.Add(CreateSlotViewModel(slot));
                        }
                        SelectedIllustration ??= CurrentIllustrations.FirstOrDefault();
                        if (SelectedIllustration is null || !CurrentIllustrations.Contains(SelectedIllustration))
                        {
                            SelectedIllustration = CurrentIllustrations.FirstOrDefault();
                        }

                        OnPropertyChanged(nameof(EpisodeBodyText));
                        if (IsIllustrationRightPlacementActive)
                        {
                            RebuildIllustrationPlacementItems();
                        }
                        if (IsPreviewActive)
                        {
                            RefreshPreview();
                        }
                    }
                    finally
                    {
                        _suppressAutoSave = prevSuppress;
                    }
                }
                NotifyTreeNodeUpdatedForEpisode(updatedEp);
            }

            if (dispatcher is null || dispatcher.CheckAccess())
            {
                Apply();
            }
            else
            {
                dispatcher.Invoke(Apply);
            }
        }

        var result = ShowBulkIllustrationProposalDialogHandler(
            plan,
            Settings.GenerateComfyUiPromptOnIllustrationProposal,
            (includeComfy, autoApprove, progress, ct) => BulkIllustrationProposalService.ExecuteAsync(
                AiService,
                Repository,
                plan,
                scopedAssets,
                Settings,
                includeComfy,
                autoApprove,
                progress,
                NotifyEpisodeUpdatedOnUi,
                ct));

        if (result is not null)
        {
            StatusMessage = result.WasCanceled
                ? loc.Format(
                    "Illustrations.BulkProposal.CanceledSummary",
                    result.ProposedEpisodesCount,
                    result.CreatedSlotsCount,
                    result.FilledComfyUiPromptsCount,
                    result.ApprovedSlotsCount)
                : loc.Format(
                    "Illustrations.BulkProposal.CompletedSummary",
                    result.ProposedEpisodesCount,
                    result.CreatedSlotsCount,
                    result.FilledComfyUiPromptsCount,
                    result.ApprovedSlotsCount,
                    result.ErrorCount);
        }
    }

    /// <summary>
    /// Scans the active episode's images/ folder for newly generated ComfyUI (or external) images,
    /// integrates them into Versions, and auto-selects the first image ONLY for slots without a selected image.
    /// </summary>
    public EpisodeImageSyncResult SyncCurrentEpisodeImagesFromDisk(bool saveIfChanged)
    {
        if (SelectedEpisode is null)
        {
            return new EpisodeImageSyncResult();
        }

        var ownerNovel = GetRealOwnerNovel(SelectedEpisode.Model);
        var result = EpisodeImageSyncService.SyncEpisodeSlots(Paths, ownerNovel, SelectedEpisode.Model);
        if (result.AnyChanges)
        {
            foreach (var vm in CurrentIllustrations)
            {
                vm.RefreshVersions();
            }

            if (IsIllustrationRightPlacementActive)
            {
                RebuildIllustrationPlacementItems();
            }

            if (saveIfChanged && !_suppressAutoSave)
            {
                SaveCurrentEpisode(showStatus: false);
            }
        }

        return result;
    }

    private async Task GenerateComfyUiPromptForSelectedSlotAsync()
    {
        if (SelectedEpisode is null || SelectedIllustration is null) return;
        var slotVm = SelectedIllustration;
        var loc = LocalizationService.Instance;

        SaveCurrentEpisode(showStatus: false);
        await RunBusyAsync(loc.Format("Status.ComfyUiGeneratingPrompt", slotVm.Title), async ct =>
        {
            var effectiveNovel = GetEffectiveNovelContext(SelectedEpisode.Model);
            var generated = await AiService.GenerateComfyUiPromptAsync(effectiveNovel, SelectedEpisode.Model, slotVm.Model, Settings, ct);
            slotVm.ComfyUiPrompt = generated;
            slotVm.ActivePromptTab = "ComfyUI";
            SaveCurrentEpisode(showStatus: false);
            StatusMessage = AppendAiGenerationWarning(loc.Format("Status.ComfyUiPromptGenerated", slotVm.Title));
        });
    }

    private async Task DispatchSelectedIllustrationToComfyUiAsync()
    {
        if (SelectedEpisode is null || SelectedIllustration is null) return;
        var loc = LocalizationService.Instance;
        var slotVm = SelectedIllustration;

        if (string.IsNullOrWhiteSpace(Settings.ComfyUiDispatcherDataDirectory))
        {
            MessageBox.Show(
                loc.Get("ComfyUi.Error.DispatcherDirNotConfigured"),
                loc.Get("ComfyUi.Dialog.Title"),
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        // If ComfyUI prompt is empty, offer automatic LLM generation from existing prompt/settings before dispatching
        if (string.IsNullOrWhiteSpace(slotVm.ComfyUiPrompt))
        {
            if (string.IsNullOrWhiteSpace(slotVm.Prompt) && string.IsNullOrWhiteSpace(slotVm.Title))
            {
                MessageBox.Show(
                    loc.Get("ComfyUi.Error.PromptEmpty"),
                    loc.Get("ComfyUi.Dialog.Title"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            var confirm = MessageBox.Show(
                loc.Get("ComfyUi.Dialog.AutoGeneratePromptConfirm"),
                loc.Get("ComfyUi.Dialog.Title"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes)
            {
                slotVm.ActivePromptTab = "ComfyUI";
                return;
            }

            await GenerateComfyUiPromptForSelectedSlotAsync();
            if (string.IsNullOrWhiteSpace(slotVm.ComfyUiPrompt))
            {
                return;
            }
        }

        SaveCurrentEpisode(showStatus: false);
        var ownerNovel = GetRealOwnerNovel(SelectedEpisode.Model);
        var count = Math.Clamp(ComfyUiSlotDispatchCount, 1, 20);

        var res = ComfyUiIllustrationService.DispatchSlot(
            Paths,
            Settings,
            ownerNovel,
            SelectedEpisode.Model,
            slotVm.Model,
            count);

        slotVm.RefreshVersions();
        SaveCurrentEpisode(showStatus: false);

        if (res.Success)
        {
            StatusMessage = loc.Format("Status.ComfyUiDispatchedOne", slotVm.Title, res.DispatchedCount, res.DispatchedFilename);
        }
        else
        {
            StatusMessage = loc.Format("Status.ComfyUiDispatchError", slotVm.Title, res.ErrorMessage ?? string.Empty);
            MessageBox.Show(
                res.ErrorMessage ?? loc.Get("Status.IllGenerateFailed"),
                loc.Get("ComfyUi.Dialog.Title"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private async Task DispatchApprovedIllustrationsToComfyUiAsync(
        IReadOnlyList<IllustrationSlotViewModel> targets,
        int dispatchCountPerSlot,
        bool autoGenerateMissingPrompts)
    {
        if (SelectedEpisode is null || targets.Count == 0) return;
        var loc = LocalizationService.Instance;

        if (string.IsNullOrWhiteSpace(Settings.ComfyUiDispatcherDataDirectory))
        {
            MessageBox.Show(
                loc.Get("ComfyUi.Error.DispatcherDirNotConfigured"),
                loc.Get("ComfyUi.Dialog.Title"),
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        SaveCurrentEpisode(showStatus: false);

        var missingPrompts = targets.Where(s => string.IsNullOrWhiteSpace(s.ComfyUiPrompt)).ToList();
        if (autoGenerateMissingPrompts && missingPrompts.Count > 0)
        {
            await RunBusyAsync(loc.Format("Status.ComfyUiBatchGeneratingPrompts", missingPrompts.Count), async ct =>
            {
                var effectiveNovel = GetEffectiveNovelContext(SelectedEpisode.Model);
                for (var i = 0; i < missingPrompts.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var vm = missingPrompts[i];
                    BusyMessage = loc.Format("Status.ComfyUiBatchPromptProgress", i + 1, missingPrompts.Count, vm.Title);
                    var generated = await AiService.GenerateComfyUiPromptAsync(effectiveNovel, SelectedEpisode.Model, vm.Model, Settings, ct);
                    vm.ComfyUiPrompt = generated;
                }
            });
            SaveCurrentEpisode(showStatus: false);
        }

        var readyTargets = targets.Where(s => !string.IsNullOrWhiteSpace(s.ComfyUiPrompt)).ToList();
        if (readyTargets.Count == 0)
        {
            StatusMessage = loc.Get("ComfyUi.Status.BatchNoReadySlots");
            return;
        }

        var ownerNovel = GetRealOwnerNovel(SelectedEpisode.Model);
        var results = ComfyUiIllustrationService.DispatchSlots(
            Paths,
            Settings,
            ownerNovel,
            SelectedEpisode.Model,
            readyTargets.Select(v => v.Model),
            dispatchCountPerSlot);

        foreach (var vm in readyTargets)
        {
            vm.RefreshVersions();
        }
        SaveCurrentEpisode(showStatus: false);

        var okSlots = results.Count(r => r.Success);
        var totalInstructions = results.Where(r => r.Success).Sum(r => r.DispatchedCount);
        var firstError = results.FirstOrDefault(r => !r.Success)?.ErrorMessage;

        if (okSlots == readyTargets.Count)
        {
            StatusMessage = loc.Format("Status.ComfyUiBatchDispatched", okSlots, totalInstructions);
        }
        else
        {
            StatusMessage = loc.Format("Status.ComfyUiBatchPartial", okSlots, readyTargets.Count, totalInstructions);
            if (!string.IsNullOrWhiteSpace(firstError))
            {
                MessageBox.Show(firstError, loc.Get("ComfyUi.Dialog.Title"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }

    private void PickImageFromEpisodeFolder()
    {
        if (SelectedEpisode is null || SelectedIllustration is null) return;
        var loc = LocalizationService.Instance;

        // First sync any newly arrived ComfyUI images
        SyncCurrentEpisodeImagesFromDisk(saveIfChanged: false);

        var ownerNovel = GetRealOwnerNovel(SelectedEpisode.Model);
        if (string.IsNullOrWhiteSpace(SelectedEpisode.Model.FolderName))
        {
            SaveCurrentEpisode(showStatus: false);
        }

        var imagesDir = Paths.GetEpisodeImagesDirectory(ownerNovel?.FolderName, SelectedEpisode.Model.FolderName);
        Directory.CreateDirectory(imagesDir);

        var items = EpisodeImageSyncService.ListEpisodeFolderImages(Paths, ownerNovel, SelectedEpisode.Model, SelectedIllustration.Model);
        if (ShowEpisodeImagePickerDialogHandler is null)
        {
            return;
        }

        var chosen = ShowEpisodeImagePickerDialogHandler(imagesDir, items);
        if (chosen is null)
        {
            return;
        }

        EpisodeImageSyncService.AdoptExistingEpisodeImage(SelectedIllustration.Model, chosen);
        SelectedIllustration.RefreshVersions();
        SaveCurrentEpisode(showStatus: false);
        if (IsIllustrationRightPlacementActive)
        {
            RebuildIllustrationPlacementItems();
        }

        StatusMessage = loc.Format("Status.IllPickedFromFolder", SelectedIllustration.Title, chosen.FileName);
    }

    private void BrowseComfyUiDispatcherDirectory()
    {
        if (BrowseDirectoryDialogHandler is null) return;
        var selected = BrowseDirectoryDialogHandler(
            LocalizationService.Instance.Get("Settings.ComfyUi.BrowseDispatcherTitle"),
            ComfyUiDispatcherDataDirectory);
        if (!string.IsNullOrWhiteSpace(selected))
        {
            ComfyUiDispatcherDataDirectory = selected;
        }
    }

    private void DiagnoseComfyUiSettings()
    {
        var diag = ComfyUiWorkflowDispatcherClient.Diagnose(
            Settings.ComfyUiDispatcherDataDirectory,
            Paths.DataDirectory,
            Settings.ComfyUiRemoteDataRootPath);
        ComfyUiDiagnosticMessage = diag.Summary;
        StatusMessage = diag.Success
            ? LocalizationService.Instance.Get("Status.ComfyUiDiagOk")
            : LocalizationService.Instance.Get("Status.ComfyUiDiagFailed");
    }
}
