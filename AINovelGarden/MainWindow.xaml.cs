using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using AINovelGarden.Models;
using AINovelGarden.Services;
using AINovelGarden.ViewModels;
using AINovelGarden.Views;

namespace AINovelGarden;

public partial class MainWindow : Window, IManagedNovelWindow
{
    private readonly PortablePathService _paths;
    private readonly WindowWorkspaceCoordinator? _windowCoordinator;
    private readonly MainViewModel _viewModel;
    private readonly CancellationTokenSource _windowLifetime = new();
    private bool _postRenderStarted;
    private bool _closedAfterSave;
    private ExplorerTreeNodeViewModel? _contextMenuTargetNode;
    private Point _dragStartPoint;
    private ExplorerTreeNodeViewModel? _dragCandidateNode;
    private ExplorerTreeNodeViewModel? _leftMouseDownNode;
    private bool _wasAlreadySelectedAtMouseDown;
    private bool _didDragMove;
    private ExplorerTreeNodeViewModel? _activeDropTargetNode;
    private ExplorerDropPosition _activeDropPosition = ExplorerDropPosition.None;

    internal bool ProbeSucceeded { get; private set; }

    public Guid WindowId => _viewModel.WindowId;
    public bool IsDetachedWindow => _viewModel.IsDetachedNovelWindow;
    public string? DetachedNovelId => _viewModel.DetachedNovelId;
    public MainViewModel ViewModel => _viewModel;

    public MainWindow() : this(null, null, null, null)
    {
    }

    public MainWindow(
        PortablePathService? paths,
        AppSettings? preloadedSettings,
        WindowWorkspaceCoordinator? windowCoordinator = null,
        string? detachedNovelId = null)
    {
        paths ??= new PortablePathService(App.PortableRootDirectory, readOnly: App.IsProbe);
        _paths = paths;
        _windowCoordinator = windowCoordinator;

        if (preloadedSettings is null)
        {
            preloadedSettings = new WorkspaceRepository(paths).LoadSettings(readOnly: App.IsProbe);
            LocalizationService.Instance.ApplyLanguage(preloadedSettings.UiLanguage);
            ThemeService.ApplyTheme(preloadedSettings.ThemeMode);
        }

        InitializeComponent();

        _viewModel = new MainViewModel(
            paths,
            preloadedSettings: preloadedSettings,
            readOnlyProbe: App.IsProbe,
            deferWorkspaceLoad: !App.IsProbe,
            windowCoordinator: windowCoordinator,
            detachedNovelId: detachedNovelId);
        _viewModel.CheckForUpdatesHandlerAsync = () => CheckForAppUpdateAsync(automatic: false);
        _viewModel.ShowNovelVisibilityDialogHandler = items =>
        {
            var dlg = new NovelVisibilityWindow(items) { Owner = this };
            return dlg.ShowDialog() == true;
        };
        _viewModel.ShowEpisodeAssignmentDialogHandler = (episode, ownerNovel) =>
        {
            var dlg = new EpisodeAssignmentWindow(_viewModel, episode, ownerNovel) { Owner = this };
            return dlg.ShowDialog() == true
                ? (true, dlg.SelectedTargetNovel, dlg.SelectedTargetChapterId)
                : (false, null, null);
        };
        _viewModel.ShowRenameDialogHandler = (title, currentName) =>
        {
            var dlg = new RenameItemWindow(title, currentName) { Owner = this };
            return dlg.ShowDialog() == true ? dlg.NewName : null;
        };
        _viewModel.OpenNovelInNewWindowHandler = OpenNovelInNewWindow;
        _viewModel.ShowErrorDialogHandler = (title, body) =>
            MessageBox.Show(this, body, title, MessageBoxButton.OK, MessageBoxImage.Error);
        _viewModel.ConfirmLanguageChangeHandler = (title, body) =>
            MessageBox.Show(this, body, title, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
        _viewModel.ConfirmBatchActionHandler = (title, body) =>
            MessageBox.Show(this, body, title, MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;
        _viewModel.ConfirmConsultationActionHandler = (title, body) =>
            MessageBox.Show(this, body, title, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
        _viewModel.ShowConsultationHandoffDialogHandler = (novel, session) =>
        {
            var dlg = new ConsultationHandoffWindow(novel, session) { Owner = this };
            return dlg.ShowDialog() == true ? dlg.ResultOptions : null;
        };
        _viewModel.ShowPlotGrowthHandoffDialogHandler = (novel, session) =>
        {
            var dlg = new PlotGrowthHandoffWindow(novel, session) { Owner = this };
            return dlg.ShowDialog() == true ? dlg.ResultOptions : null;
        };
        _viewModel.ShowEpisodeImagePickerDialogHandler = (imagesDir, initialItems) =>
        {
            var epVm = _viewModel.SelectedEpisode;
            var slotVm = _viewModel.SelectedIllustration;
            var ownerNovel = epVm is not null ? _viewModel.GetRealOwnerNovelForUi(epVm.Model) : null;
            Func<List<EpisodeFolderImageItem>> reloader = () =>
                epVm is null
                    ? []
                    : EpisodeImageSyncService.ListEpisodeFolderImages(_paths, ownerNovel, epVm.Model, slotVm?.Model);

            var dlg = new EpisodeImagePickerWindow(imagesDir, initialItems, reloader) { Owner = this };
            return dlg.ShowDialog() == true ? dlg.SelectedItem : null;
        };
        _viewModel.ShowBatchIllustrationDispatchDialogHandler = (approvedSlots, defaultCount, isComfyConfigured) =>
        {
            var dlg = new BatchIllustrationDispatchWindow(approvedSlots, defaultCount, isComfyConfigured) { Owner = this };
            return dlg.ShowDialog() == true ? dlg.Result : null;
        };
        _viewModel.ShowBulkIllustrationProposalDialogHandler = (plan, defaultIncludeComfy, executor) =>
        {
            var dlg = new BulkIllustrationProposalWindow(plan, defaultIncludeComfy, executor) { Owner = this };
            dlg.ShowDialog();
            return dlg.ExecutionResult;
        };
        _viewModel.BrowseDirectoryDialogHandler = (title, initialPath) =>
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog
            {
                Title = title
            };
            if (!string.IsNullOrWhiteSpace(initialPath) && System.IO.Directory.Exists(initialPath))
            {
                dlg.InitialDirectory = initialPath;
            }
            return dlg.ShowDialog(this) == true ? dlg.FolderName : null;
        };
        _viewModel.ShowNovelImportDialogHandler = (initialDest, availableNovels) =>
        {
            var dlg = new NovelImportWindow(
                Array.Empty<string>(),
                initialDest,
                availableNovels,
                _viewModel.BodyFontFamily)
            {
                Owner = this
            };

            if (dlg.ShowDialog() != true)
            {
                return null;
            }

            return new NovelImportDialogOutput
            {
                DestinationKind = dlg.ResultDestinationKind,
                TargetNovel = dlg.ResultTargetNovel,
                TargetChapterId = dlg.ResultTargetChapterId,
                NovelTitle = dlg.ResultNovelTitle,
                Author = dlg.ResultAuthor,
                Drafts = dlg.ResultDrafts,
                InitialLockAllParagraphs = dlg.ResultInitialLockAllParagraphs
            };
        };
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        LocalizationService.Instance.LanguageChanged += OnWindowLanguageChanged;
        DataContext = _viewModel;

        if (!IsDetachedWindow && _windowCoordinator is not null)
        {
            _windowCoordinator.RegisterMainWindow(this);
        }

        SourceInitialized += (_, _) => ThemeService.ApplyWindowChrome(this);

        if (App.IsProbe)
        {
            IsEnabled = false;
            ProbeSucceeded = true;
        }

        Loaded += OnWindowLoaded;
        ContentRendered += OnContentRendered;
        Closing += OnWindowClosing;
        Closed += OnWindowClosed;
    }

    public void BringToFront()
    {
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Show();
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    public bool RequestCloseWithSave()
    {
        _closedAfterSave = false;
        Close();
        return _closedAfterSave;
    }

    private void OpenNovelInNewWindow(NovelItemViewModel novelVm)
    {
        if (_windowCoordinator is null || IsDetachedWindow)
        {
            return;
        }

        var opened = _windowCoordinator.TryOpenNovelInNewWindow(
            novelVm.Id,
            id =>
            {
                var settingsCopy = _viewModel.Repository.LoadSettings(readOnly: true);
                var detachedWindow = new MainWindow(_paths, settingsCopy, _windowCoordinator, detachedNovelId: id)
                {
                    Title = App.FormatDetachedWindowTitle(novelVm.DisplayTitle),
                    WindowStartupLocation = WindowStartupLocation.CenterScreen
                };
                detachedWindow.Show();
                return detachedWindow;
            },
            out var errorMessage);

        if (!opened && !string.IsNullOrWhiteSpace(errorMessage))
        {
            MessageBox.Show(
                this,
                LocalizationService.Instance.Format("Dialog.DetachFailed.Body", errorMessage),
                LocalizationService.Instance.Get("Dialog.DetachFailed.Title"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void UpdateWindowTitle()
    {
        Title = IsDetachedWindow
            ? App.FormatDetachedWindowTitle(_viewModel.SelectedNovel?.DisplayTitle ?? LocalizationService.Instance.Get("Common.UntitledNovel"))
            : App.FormatMainWindowTitle();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.ActiveTab))
        {
            EnsureViewCreated(_viewModel.ActiveTab);
        }
        else if (IsDetachedWindow && e.PropertyName is nameof(MainViewModel.SelectedNovel) or nameof(MainViewModel.NovelTitle))
        {
            UpdateWindowTitle();
        }
    }

    internal void EnsureViewCreated(string tab)
    {
        switch (tab)
        {
            case "Consultation":
                ConsultationHost.Content ??= new ConsultationModeView();
                break;
            case "Revision":
                RevisionHost.Content ??= new RevisionModeView();
                break;
            case "Bible":
                BibleHost.Content ??= new StoryBibleView();
                break;
            case "Illustrations":
                IllustrationsHost.Content ??= new IllustrationsView();
                break;
            case "Preview":
                PreviewHost.Content ??= new PreviewExportView();
                break;
            case "Batch":
                BatchHost.Content ??= new BatchWritingView();
                break;
            case "Assets":
                AssetsHost.Content ??= new ReferenceAssetsView();
                break;
            case "Settings":
                SettingsHost.Content ??= new SettingsView();
                break;
        }
    }

    private void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        ThemeService.ApplyWindowChrome(this);
    }

    private async void OnContentRendered(object? sender, EventArgs e)
    {
        if (_postRenderStarted || App.IsProbe)
        {
            return;
        }
        _postRenderStarted = true;

        var token = _windowLifetime.Token;
        try
        {
            await _viewModel.LoadWorkspaceAsync(token);
            UpdateWindowTitle();

            if (_viewModel.IsMainWindow && _viewModel.Settings.CheckUpdatesOnStartup && !token.IsCancellationRequested)
            {
                await Task.Delay(1500, token);
                _ = CheckForAppUpdateAsync(automatic: true);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void OnWindowLanguageChanged(object? sender, string newLangCode)
    {
        UpdateWindowTitle();
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (App.IsProbe)
        {
            LocalizationService.Instance.LanguageChanged -= OnWindowLanguageChanged;
            _windowLifetime.Cancel();
            return;
        }

        // Main window must safely save and close all detached windows first.
        if (!IsDetachedWindow && _windowCoordinator is not null)
        {
            if (!_windowCoordinator.TryCloseAllDetachedWindows())
            {
                e.Cancel = true;
                return;
            }
        }

        if (!_viewModel.TrySaveBeforeClose(out var errorMessage))
        {
            var loc = LocalizationService.Instance;
            MessageBox.Show(
                this,
                loc.Format("Dialog.CloseSaveFailed.Body", errorMessage ?? string.Empty),
                loc.Get("Dialog.CloseSaveFailed.Title"),
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            e.Cancel = true;
            return;
        }

        _closedAfterSave = true;
        LocalizationService.Instance.LanguageChanged -= OnWindowLanguageChanged;
        _viewModel.ReleaseEventSubscriptions();
        _windowLifetime.Cancel();
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        if (App.IsProbe || _windowCoordinator is null)
        {
            return;
        }

        if (IsDetachedWindow && !string.IsNullOrWhiteSpace(DetachedNovelId))
        {
            _windowCoordinator.NotifyDetachedWindowClosed(
                DetachedNovelId,
                WindowId,
                _viewModel.GetLastWorkedEpisodeIdForDetachedNovel());
        }
        else if (!IsDetachedWindow)
        {
            _windowCoordinator.UnregisterMainWindow(WindowId);
        }
    }

    private void ExplorerTreeView_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (e.NewValue is ExplorerTreeNodeViewModel node)
        {
            _viewModel.SelectedTreeNode = node;
        }
    }

    private void ExplorerTreeView_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        // Do NOT change SelectedItem on right-click so the currently editing story is never accidentally switched or affected.
        var item = FindAncestor<TreeViewItem>(e.OriginalSource as DependencyObject);
        if (_contextMenuTargetNode is not null)
        {
            _contextMenuTargetNode.IsContextTarget = false;
        }
        _contextMenuTargetNode = item?.DataContext as ExplorerTreeNodeViewModel;
    }

    private void ExplorerTreeView_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var item = FindAncestor<TreeViewItem>(e.OriginalSource as DependencyObject);
        var node = item?.DataContext as ExplorerTreeNodeViewModel;
        if (item is null && e.CursorLeft >= 0)
        {
            node = null; // Right-clicked blank space inside TreeView
        }
        else if (node is null)
        {
            node = _contextMenuTargetNode;
        }

        if (_contextMenuTargetNode is not null)
        {
            _contextMenuTargetNode.IsContextTarget = false;
        }
        _contextMenuTargetNode = node;
        if (_contextMenuTargetNode is not null)
        {
            _contextMenuTargetNode.IsContextTarget = true;
        }

        ExplorerNodeContextMenu.Items.Clear();

        var loc = LocalizationService.Instance;
        if (node is null)
        {
            // Blank space menu
            if (_viewModel.IsMainWindow)
            {
                AddContextMenuItem($"＋ {loc.Get("Explorer.Context.NewNovel")}", _viewModel.NewNovelCommand, null);
                AddContextMenuItem($"📥 {loc.Get("Explorer.Context.ImportNovel")}", _viewModel.ImportNovelFromContextNodeCommand, null);
                AddContextMenuItem($"＋ {loc.Get("Explorer.Context.AddStandaloneStory")}", _viewModel.NewStandaloneEpisodeCommand, null);
                ExplorerNodeContextMenu.Items.Add(new Separator());
                AddContextMenuItem($"👁 {loc.Get("Explorer.Context.VisibilityManager")}", _viewModel.OpenNovelVisibilityManagerCommand, null);
            }
            AddContextMenuItem($"📁 {loc.Get("Settings.Section4.OpenDataButton")}", _viewModel.OpenDataFolderCommand, null);
            return;
        }

        switch (node.Kind)
        {
            case ExplorerNodeKind.Episode:
                AddContextMenuItem($"＋ {loc.Get("Explorer.Context.AddStory")}", _viewModel.AddEpisodeToNodeCommand, node);
                ExplorerNodeContextMenu.Items.Add(new Separator());
                AddContextMenuItem($"✏ {loc.Get("Explorer.Context.RenameStory")}...", _viewModel.RenameTreeNodeCommand, node);
                AddContextMenuItem($"📂 {loc.Get("Explorer.Context.ChangeAssignment")}", _viewModel.AssignEpisodeCommand, node);
                AddContextMenuItem($"📑 {loc.Get("Explorer.Context.UnassignChapter")}", _viewModel.UnassignEpisodeChapterCommand, node, enabled: node.CanUnassignChapter);
                if (_viewModel.IsMainWindow)
                {
                    AddContextMenuItem($"📄 {loc.Get("Explorer.Context.UnassignNovel")}", _viewModel.UnassignEpisodeNovelCommand, node, enabled: node.CanUnassignNovel);
                }
                ExplorerNodeContextMenu.Items.Add(new Separator());
                AddContextMenuItem($"📋 {loc.Get("Explorer.Context.DuplicateStory")}", _viewModel.DuplicateEpisodeNodeCommand, node);
                AddContextMenuItem($"📁 {loc.Get("Explorer.Context.OpenInExplorer")}", _viewModel.OpenTreeNodeFolderCommand, node);
                AddContextMenuItem($"🗑 {loc.Get("Explorer.Context.DeleteStory")}", _viewModel.DeleteEpisodeNodeCommand, node);
                break;

            case ExplorerNodeKind.Chapter:
                AddContextMenuItem($"＋ {loc.Get("Explorer.Context.AddStory")}", _viewModel.AddEpisodeToNodeCommand, node);
                AddContextMenuItem($"📥 {loc.Get("Explorer.Context.ImportHere")}", _viewModel.ImportNovelFromContextNodeCommand, node);
                AddContextMenuItem($"🎨 {loc.Get("Explorer.Context.BulkProposeIllustrations")}", _viewModel.BulkProposeIllustrationsForNodeCommand, node);
                AddContextMenuItem($"✏ {loc.Get("Explorer.Context.RenameChapter")}...", _viewModel.RenameTreeNodeCommand, node);
                ExplorerNodeContextMenu.Items.Add(new Separator());
                AddContextMenuItem($"🔢 {loc.Get("Explorer.Context.RenumberStories")}", _viewModel.RenumberEpisodesInChapterCommand, node);
                AddContextMenuItem($"↩ {loc.Get("Explorer.Context.RestoreStoriesByNumber")}", _viewModel.RestoreEpisodesByNumberInChapterCommand, node);
                ExplorerNodeContextMenu.Items.Add(new Separator());
                AddContextMenuItem($"🗑 {loc.Get("Explorer.Context.DeleteChapter")}", _viewModel.DeleteChapterNodeCommand, node);
                break;

            case ExplorerNodeKind.UncategorizedGroup:
                AddContextMenuItem($"＋ {loc.Get("Explorer.Context.AddStory")}", _viewModel.AddEpisodeToNodeCommand, node);
                AddContextMenuItem($"📥 {loc.Get("Explorer.Context.ImportHere")}", _viewModel.ImportNovelFromContextNodeCommand, node);
                break;

            case ExplorerNodeKind.Novel:
                if (_viewModel.IsMainWindow)
                {
                    AddContextMenuItem($"＋ {loc.Get("Explorer.Context.NewNovel")}", _viewModel.NewNovelCommand, null);
                    ExplorerNodeContextMenu.Items.Add(new Separator());
                }
                AddContextMenuItem($"＋ {loc.Get("Explorer.Context.AddStory")}", _viewModel.AddEpisodeToNodeCommand, node);
                AddContextMenuItem($"＋ {loc.Get("Explorer.Context.AddChapter")}", _viewModel.AddChapterToNovelNodeCommand, node);
                AddContextMenuItem($"📥 {loc.Get("Explorer.Context.ImportHere")}", _viewModel.ImportNovelFromContextNodeCommand, node);
                AddContextMenuItem($"🎨 {loc.Get("Explorer.Context.BulkProposeIllustrations")}", _viewModel.BulkProposeIllustrationsForNodeCommand, node);
                AddContextMenuItem($"✏ {loc.Get("Explorer.Context.RenameNovel")}...", _viewModel.RenameTreeNodeCommand, node);
                ExplorerNodeContextMenu.Items.Add(new Separator());
                AddContextMenuItem($"🔢 {loc.Get("Explorer.Context.RenumberChapters")}", _viewModel.RenumberChaptersCommand, node);
                AddContextMenuItem($"🔢 {loc.Get("Explorer.Context.RenumberStories")}", _viewModel.RenumberEpisodesInNovelCommand, node);
                AddContextMenuItem($"↩ {loc.Get("Explorer.Context.RestoreChaptersByNumber")}", _viewModel.RestoreChaptersByNumberCommand, node);
                AddContextMenuItem($"↩ {loc.Get("Explorer.Context.RestoreStoriesByNumber")}", _viewModel.RestoreEpisodesByNumberInNovelCommand, node);
                ExplorerNodeContextMenu.Items.Add(new Separator());
                if (_viewModel.IsMainWindow)
                {
                    AddContextMenuItem($"🪟 {loc.Get("Explorer.Context.OpenInNewWindow")}", _viewModel.OpenNovelInNewWindowCommand, node);
                    AddContextMenuItem($"📋 {loc.Get("Explorer.Context.DuplicateNovel")}", _viewModel.DuplicateNovelNodeCommand, node);
                }
                AddContextMenuItem($"📚 {loc.Get("Explorer.Context.OpenBible")}", _viewModel.OpenNovelBibleNodeCommand, node);
                AddContextMenuItem($"📁 {loc.Get("Explorer.Context.OpenInExplorer")}", _viewModel.OpenTreeNodeFolderCommand, node);
                if (_viewModel.IsMainWindow)
                {
                    ExplorerNodeContextMenu.Items.Add(new Separator());
                    AddContextMenuItem($"👁 {loc.Get("Explorer.Context.HideNovel")}", _viewModel.HideNovelFromTreeCommand, node);
                    AddContextMenuItem($"🗑 {loc.Get("Explorer.Context.DeleteNovel")}...", _viewModel.DeleteNovelNodeCommand, node);
                }
                break;

            case ExplorerNodeKind.StandaloneRoot:
                AddContextMenuItem($"＋ {loc.Get("Explorer.Context.AddStandaloneStory")}", _viewModel.NewStandaloneEpisodeCommand, null);
                if (_viewModel.IsMainWindow)
                {
                    AddContextMenuItem($"📥 {loc.Get("Explorer.Context.ImportHere")}", _viewModel.ImportNovelFromContextNodeCommand, node);
                }
                AddContextMenuItem($"📁 {loc.Get("Explorer.Context.OpenInExplorer")}", _viewModel.OpenStandaloneFolderCommand, null);
                break;
        }
    }

    private void ExplorerNodeContextMenu_Closed(object sender, RoutedEventArgs e)
    {
        if (_contextMenuTargetNode is not null)
        {
            _contextMenuTargetNode.IsContextTarget = false;
            _contextMenuTargetNode = null;
        }
    }

    private void ExplorerTreeView_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragCandidateNode = null;
        _leftMouseDownNode = null;
        _wasAlreadySelectedAtMouseDown = false;
        _didDragMove = false;
        if (FindAncestor<ToggleButton>(e.OriginalSource as DependencyObject) is not null)
        {
            return;
        }

        var item = FindAncestor<TreeViewItem>(e.OriginalSource as DependencyObject);
        if (item?.DataContext is ExplorerTreeNodeViewModel node)
        {
            _leftMouseDownNode = node;
            _wasAlreadySelectedAtMouseDown = ReferenceEquals(node, _viewModel.SelectedTreeNode);
            if (node.Kind is ExplorerNodeKind.Novel or ExplorerNodeKind.Chapter or ExplorerNodeKind.Episode)
            {
                _dragStartPoint = e.GetPosition(ExplorerTreeView);
                _dragCandidateNode = node;
            }
        }
    }

    private void ExplorerTreeView_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        var clickedNode = _leftMouseDownNode;
        var wasAlreadySelected = _wasAlreadySelectedAtMouseDown;
        var wasDrag = _didDragMove;
        _leftMouseDownNode = null;
        _wasAlreadySelectedAtMouseDown = false;
        _dragCandidateNode = null;
        _didDragMove = false;

        if (wasDrag || clickedNode is null)
        {
            return;
        }

        if (FindAncestor<ToggleButton>(e.OriginalSource as DependencyObject) is not null)
        {
            return;
        }

        // Handle clicks on an already-selected node (where SelectedItemChanged does not re-fire)
        // so re-clicking the current Novel/Chapter/Episode switches back to its remembered scope tab.
        if (wasAlreadySelected && ReferenceEquals(clickedNode, _viewModel.SelectedTreeNode))
        {
            _viewModel.ActivateTreeNode(clickedNode);
        }
    }

    private void ExplorerTreeView_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _dragCandidateNode is null)
        {
            _dragCandidateNode = null;
            return;
        }

        var currentPos = e.GetPosition(ExplorerTreeView);
        var diff = currentPos - _dragStartPoint;
        if (Math.Abs(diff.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(diff.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        var sourceNode = _dragCandidateNode;
        _dragCandidateNode = null;
        _didDragMove = true;
        try
        {
            var data = new DataObject(typeof(ExplorerTreeNodeViewModel), sourceNode);
            DragDrop.DoDragDrop(ExplorerTreeView, data, DragDropEffects.Move);
        }
        finally
        {
            ClearDropIndicator();
        }
    }

    private void ExplorerTreeView_DragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(typeof(ExplorerTreeNodeViewModel)) ||
            e.Data.GetData(typeof(ExplorerTreeNodeViewModel)) is not ExplorerTreeNodeViewModel sourceNode)
        {
            ClearDropIndicator();
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        var targetItem = FindAncestor<TreeViewItem>(e.OriginalSource as DependencyObject);
        var targetNode = targetItem?.DataContext as ExplorerTreeNodeViewModel;
        if (targetItem is null || targetNode is null)
        {
            ClearDropIndicator();
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        var position = ComputeDropPosition(sourceNode, targetNode, targetItem, e);
        if (_viewModel.CanDropTreeNode(sourceNode, targetNode, position))
        {
            SetDropIndicator(targetNode, position);
            e.Effects = DragDropEffects.Move;
        }
        else
        {
            ClearDropIndicator();
            e.Effects = DragDropEffects.None;
        }

        e.Handled = true;
    }

    private void ExplorerTreeView_DragLeave(object sender, DragEventArgs e)
    {
        ClearDropIndicator();
    }

    private void ExplorerTreeView_Drop(object sender, DragEventArgs e)
    {
        try
        {
            if (e.Data.GetDataPresent(typeof(ExplorerTreeNodeViewModel)) &&
                e.Data.GetData(typeof(ExplorerTreeNodeViewModel)) is ExplorerTreeNodeViewModel sourceNode &&
                _activeDropTargetNode is not null &&
                _activeDropPosition != ExplorerDropPosition.None &&
                _viewModel.CanDropTreeNode(sourceNode, _activeDropTargetNode, _activeDropPosition))
            {
                _viewModel.DropTreeNode(sourceNode, _activeDropTargetNode, _activeDropPosition);
                e.Handled = true;
            }
        }
        finally
        {
            ClearDropIndicator();
        }
    }

    private static ExplorerDropPosition ComputeDropPosition(
        ExplorerTreeNodeViewModel source,
        ExplorerTreeNodeViewModel target,
        TreeViewItem targetItem,
        DragEventArgs e)
    {
        if (source.Kind == ExplorerNodeKind.Episode &&
            target.Kind is ExplorerNodeKind.Chapter or ExplorerNodeKind.UncategorizedGroup or ExplorerNodeKind.StandaloneRoot)
        {
            return ExplorerDropPosition.DropInto;
        }

        // Measure cursor Y inside the row header (excluding expanded children height)
        var rowElement = targetItem.Template?.FindName("RowBorder", targetItem) as FrameworkElement ?? targetItem;
        var pos = e.GetPosition(rowElement);
        var rowHeight = rowElement.ActualHeight > 0 ? rowElement.ActualHeight : 28.0;
        return pos.Y < rowHeight * 0.5
            ? ExplorerDropPosition.InsertBefore
            : ExplorerDropPosition.InsertAfter;
    }

    private void SetDropIndicator(ExplorerTreeNodeViewModel targetNode, ExplorerDropPosition position)
    {
        if (_activeDropTargetNode is not null && !ReferenceEquals(_activeDropTargetNode, targetNode))
        {
            _activeDropTargetNode.DropIndicator = ExplorerDropPosition.None;
        }
        _activeDropTargetNode = targetNode;
        _activeDropPosition = position;
        targetNode.DropIndicator = position;
    }

    private void ClearDropIndicator()
    {
        if (_activeDropTargetNode is not null)
        {
            _activeDropTargetNode.DropIndicator = ExplorerDropPosition.None;
            _activeDropTargetNode = null;
        }
        _activeDropPosition = ExplorerDropPosition.None;
    }

    private void AddContextMenuItem(string header, ICommand command, object? parameter, bool enabled = true)
    {
        ExplorerNodeContextMenu.Items.Add(new MenuItem
        {
            Header = header,
            Command = command,
            CommandParameter = parameter,
            IsEnabled = enabled
        });
    }

    private static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current is not null)
        {
            if (current is T match)
            {
                return match;
            }
            current = current is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }
        return null;
    }
}
