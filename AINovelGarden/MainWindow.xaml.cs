using System.ComponentModel;
using System.Windows;
using AINovelGarden.Services;
using AINovelGarden.ViewModels;

namespace AINovelGarden;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly CancellationTokenSource _windowLifetime = new();

    internal bool ProbeSucceeded { get; private set; }

    public MainWindow()
    {
        InitializeComponent();
        var paths = new PortablePathService(App.PortableRootDirectory, readOnly: App.IsProbe);
        _viewModel = new MainViewModel(paths, readOnlyProbe: App.IsProbe);
        _viewModel.CheckForUpdatesHandlerAsync = () => CheckForAppUpdateAsync(automatic: false);
        DataContext = _viewModel;

        ThemeService.ApplyTheme(_viewModel.Settings.ThemeMode);
        SourceInitialized += (_, _) => ThemeService.ApplyWindowChrome(this);

        if (App.IsProbe)
        {
            IsEnabled = false;
            ProbeSucceeded = true;
        }

        Loaded += OnWindowLoaded;
        Closing += OnWindowClosing;
    }

    private void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        ThemeService.ApplyWindowChrome(this);
        if (!App.IsProbe && _viewModel.Settings.CheckUpdatesOnStartup)
        {
            _ = CheckForAppUpdateAsync(automatic: true);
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
            _viewModel.SaveCurrentEpisode(showStatus: false);
            _viewModel.SaveCurrentNovel(showStatus: false);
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
