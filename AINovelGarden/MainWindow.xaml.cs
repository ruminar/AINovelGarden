using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AINovelGarden.Models;
using AINovelGarden.Services;
using AINovelGarden.ViewModels;
using AINovelGarden.Views;

namespace AINovelGarden;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly CancellationTokenSource _windowLifetime = new();
    private bool _postRenderStarted;

    internal bool ProbeSucceeded { get; private set; }

    public MainWindow() : this(null, null)
    {
    }

    public MainWindow(PortablePathService? paths, AppSettings? preloadedSettings)
    {
        paths ??= new PortablePathService(App.PortableRootDirectory, readOnly: App.IsProbe);
        if (preloadedSettings is null)
        {
            preloadedSettings = new WorkspaceRepository(paths).LoadSettings(readOnly: App.IsProbe);
            ThemeService.ApplyTheme(preloadedSettings.ThemeMode);
        }

        InitializeComponent();

        _viewModel = new MainViewModel(
            paths,
            preloadedSettings: preloadedSettings,
            readOnlyProbe: App.IsProbe,
            deferWorkspaceLoad: !App.IsProbe);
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
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        DataContext = _viewModel;

        SourceInitialized += (_, _) => ThemeService.ApplyWindowChrome(this);

        if (App.IsProbe)
        {
            IsEnabled = false;
            ProbeSucceeded = true;
        }

        Loaded += OnWindowLoaded;
        ContentRendered += OnContentRendered;
        Closing += OnWindowClosing;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.ActiveTab))
        {
            EnsureViewCreated(_viewModel.ActiveTab);
        }
    }

    internal void EnsureViewCreated(string tab)
    {
        switch (tab)
        {
            case "Bible":
                BibleHost.Content ??= new StoryBibleView();
                break;
            case "Illustrations":
                IllustrationsHost.Content ??= new IllustrationsView();
                break;
            case "Preview":
                PreviewHost.Content ??= new PreviewExportView();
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

            if (_viewModel.Settings.CheckUpdatesOnStartup && !token.IsCancellationRequested)
            {
                await Task.Delay(1500, token);
                _ = CheckForAppUpdateAsync(automatic: true);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (App.IsProbe)
        {
            _windowLifetime.Cancel();
            return;
        }

        try
        {
            if (_viewModel.IsWorkspaceLoaded)
            {
                _viewModel.SaveCurrentEpisodeIfDirty();
                _viewModel.SaveCurrentNovelIfDirty();
                _viewModel.SyncTreeStateToSettings();
            }
            _viewModel.Repository.SaveSettings(_viewModel.Settings);
        }
        catch
        {
            if (App.ExitForUpdate)
            {
                e.Cancel = true;
                return;
            }
        }

        _windowLifetime.Cancel();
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
        var item = FindAncestor<TreeViewItem>(e.OriginalSource as DependencyObject);
        if (item is not null)
        {
            item.IsSelected = true;
            item.Focus();
        }
    }

    private void ExplorerTreeView_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var item = FindAncestor<TreeViewItem>(e.OriginalSource as DependencyObject);
        var node = item?.DataContext as ExplorerTreeNodeViewModel ?? _viewModel.SelectedTreeNode;
        if (node is null)
        {
            e.Handled = true;
            return;
        }

        ExplorerNodeContextMenu.Items.Clear();

        switch (node.Kind)
        {
            case ExplorerNodeKind.Episode:
                AddContextMenuItem("📂 所属を変更...", _viewModel.AssignEpisodeCommand, node);
                AddContextMenuItem("📑 章の所属を解除（未分類へ）", _viewModel.UnassignEpisodeChapterCommand, node, enabled: node.CanUnassignChapter);
                AddContextMenuItem("📄 作品の所属を解除（未所属へ）", _viewModel.UnassignEpisodeNovelCommand, node, enabled: node.CanUnassignNovel);
                ExplorerNodeContextMenu.Items.Add(new Separator());
                AddContextMenuItem("📋 複製", _viewModel.DuplicateEpisodeNodeCommand, node);
                AddContextMenuItem("📁 フォルダを開く", _viewModel.OpenTreeNodeFolderCommand, node);
                AddContextMenuItem("🗑 削除", _viewModel.DeleteEpisodeNodeCommand, node);
                break;

            case ExplorerNodeKind.Chapter:
                AddContextMenuItem("＋ この章にエピソードを追加", _viewModel.AddEpisodeToNodeCommand, node);
                ExplorerNodeContextMenu.Items.Add(new Separator());
                AddContextMenuItem("🗑 この章を削除", _viewModel.DeleteChapterNodeCommand, node);
                break;

            case ExplorerNodeKind.UncategorizedGroup:
                AddContextMenuItem("＋ 未分類のエピソードを追加", _viewModel.AddEpisodeToNodeCommand, node);
                break;

            case ExplorerNodeKind.Novel:
                AddContextMenuItem("＋ 新しいエピソードを追加", _viewModel.AddEpisodeToNodeCommand, node);
                AddContextMenuItem("＋ 新しい章を追加", _viewModel.AddChapterToNovelNodeCommand, node);
                ExplorerNodeContextMenu.Items.Add(new Separator());
                AddContextMenuItem("📚 設定資料を開く", _viewModel.OpenNovelBibleNodeCommand, node);
                AddContextMenuItem("📁 作品フォルダを開く", _viewModel.OpenTreeNodeFolderCommand, node);
                ExplorerNodeContextMenu.Items.Add(new Separator());
                AddContextMenuItem("👁 ツリーから非表示（データは保持）", _viewModel.HideNovelFromTreeCommand, node);
                AddContextMenuItem("🗑 作品を削除...", _viewModel.DeleteNovelNodeCommand, node);
                break;

            case ExplorerNodeKind.StandaloneRoot:
                AddContextMenuItem("＋ 新しい未所属エピソードを追加", _viewModel.NewStandaloneEpisodeCommand, null);
                AddContextMenuItem("📁 未所属フォルダを開く", _viewModel.OpenStandaloneFolderCommand, null);
                break;
        }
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
