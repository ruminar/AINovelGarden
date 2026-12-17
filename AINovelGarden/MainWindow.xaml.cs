using System.ComponentModel;
using System.Windows;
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
                _viewModel.SaveCurrentEpisode(showStatus: false);
                _viewModel.SaveCurrentNovel(showStatus: false);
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
}
