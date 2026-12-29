using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using AINovelGarden.Services;
using AINovelGarden.Update;

namespace AINovelGarden;

public partial class App : Application
{
    internal static UpdateLayout? Installation { get; private set; }
    internal static UpdateProfile? ReleaseProfile { get; private set; }
    internal static bool IsProbe { get; private set; }
    internal static bool ExitForUpdate { get; set; }
    internal static string Version { get; } = UpdatePackage.CurrentVersion(typeof(App).Assembly);
    internal static string PortableRootDirectory => Installation?.Root ?? AppContext.BaseDirectory;
    internal static WindowWorkspaceCoordinator WindowCoordinator { get; } = new();

    private SingleInstanceGuard? _singleInstanceGuard;

    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        base.OnStartup(e);

        try
        {
            if (e.Args is [var mode, var root] && mode is "--portable" or "--probe")
            {
                IsProbe = mode == "--probe";
                Installation = new UpdateLayout(root);
                if (!UpdateLayout.PathEquals(AppContext.BaseDirectory, Installation.VersionDirectory(Version)) ||
                    !UpdateLayout.PathEquals(Environment.ProcessPath!, Installation.ApplicationPath(Version)))
                {
                    throw new InvalidDataException(LocalizationService.Instance.Get("App.InvalidPortableLocation"));
                }

                UpdateLayout.RequireDirectory(Installation.Root);
                if (UpdateLayout.Exists(Installation.Data))
                {
                    UpdateLayout.RequireDirectory(Installation.Data);
                }
                else if (!IsProbe)
                {
                    UpdateLayout.EnsureDirectory(Installation.Data);
                }

                ReleaseProfile = UpdateProfile.Load(typeof(App).Assembly);
            }
            else if (e.Args.Length != 0)
            {
                throw new InvalidDataException(LocalizationService.Instance.Get("App.InvalidArguments"));
            }
            else if (Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)) is { } parent &&
                     string.Equals(Path.GetFileName(parent), "versions", StringComparison.OrdinalIgnoreCase) &&
                     string.Equals(Path.GetFileName(Path.GetDirectoryName(parent)), "app", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(LocalizationService.Instance.Get("App.DirectLaunchForbidden"));
            }
            else
            {
                ReleaseProfile = UpdateProfile.Load(typeof(App).Assembly);
            }

            // Load settings once and apply effective theme & UI language BEFORE constructing MainWindow
            // so WPF builds the visual tree directly in the right theme and language without redundant swaps.
            var paths = new PortablePathService(PortableRootDirectory, readOnly: IsProbe);
            var preloadedSettings = new WorkspaceRepository(paths).LoadSettings(readOnly: IsProbe);
            LocalizationService.Instance.ApplyLanguage(preloadedSettings.UiLanguage);
            ThemeService.ApplyTheme(preloadedSettings.ThemeMode);
            AppIconService.Initialize(PortableRootDirectory, readOnly: IsProbe);
            EventManager.RegisterClassHandler(
                typeof(Window),
                FrameworkElement.LoadedEvent,
                new RoutedEventHandler((s, _) => AppIconService.ApplyToWindow(s as Window)));

            if (!IsProbe)
            {
                _singleInstanceGuard = SingleInstanceGuard.TryAcquire();
                if (!_singleInstanceGuard.IsPrimaryInstance)
                {
                    var activated = _singleInstanceGuard.TrySignalPrimaryInstance();
                    if (!activated)
                    {
                        MessageBox.Show(
                            LocalizationService.Instance.Get("App.AlreadyRunningBody"),
                            LocalizationService.Instance.Get("App.AlreadyRunningTitle"),
                            MessageBoxButton.OK,
                            MessageBoxImage.Information);
                    }
                    Shutdown(0);
                    return;
                }
            }

            var window = new MainWindow(paths, preloadedSettings, WindowCoordinator, detachedNovelId: null);
            AppIconService.ApplyToWindow(window);
            MainWindow = window;
            window.Title = FormatMainWindowTitle();

            if (!IsProbe && _singleInstanceGuard is not null)
            {
                _singleInstanceGuard.StartActivationListener(() =>
                {
                    Dispatcher.BeginInvoke(() =>
                    {
                        if (MainWindow is MainWindow mw)
                        {
                            mw.BringToFront();
                        }
                    });
                });
            }

            if (IsProbe)
            {
                window.ShowInTaskbar = false;
                window.ShowActivated = false;
                window.Opacity = 0;
            }

            window.Show();

            if (IsProbe)
            {
                Dispatcher.BeginInvoke(() => Shutdown(window.ProbeSucceeded ? 0 : 1), DispatcherPriority.ApplicationIdle);
            }
        }
        catch (Exception error) when (IsStartupError(error))
        {
            if (!IsProbe)
            {
                WriteCrashLog("StartupError", error);
                MessageBox.Show(error.Message, LocalizationService.Instance.Get("App.StartupErrorTitle"), MessageBoxButton.OK, MessageBoxImage.Error);
            }
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _singleInstanceGuard?.Dispose();
        _singleInstanceGuard = null;
        base.OnExit(e);
        if (ExitForUpdate)
        {
            e.ApplicationExitCode = UpdateLayout.ApplyExitCode;
        }
    }

    internal static string FormatMainWindowTitle() =>
        ReleaseProfile?.Test == true
            ? LocalizationService.Instance.Format("App.TitleTestBuild", Version)
            : LocalizationService.Instance.Format("App.TitleWithVersion", Version);

    internal static string FormatDetachedWindowTitle(string novelDisplayTitle) =>
        LocalizationService.Instance.Format("App.DetachedWindowTitle", novelDisplayTitle, FormatMainWindowTitle());

    internal static bool IsStartupError(Exception error) =>
        error is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or JsonException or InvalidOperationException;

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        if (IsProbe)
        {
            e.Handled = true;
            Current.Shutdown(1);
            return;
        }

        var logPath = WriteCrashLog("DispatcherUnhandledException", e.Exception);
        MessageBox.Show(
            LocalizationService.Instance.Format("App.UnhandledErrorBody", e.Exception.Message, logPath),
            LocalizationService.Instance.Get("App.UnhandledErrorTitle"),
            MessageBoxButton.OK,
            MessageBoxImage.Error);
        e.Handled = true;
    }

    private static void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (!IsProbe && e.ExceptionObject is Exception ex)
        {
            WriteCrashLog("AppDomainUnhandledException", ex);
        }
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        if (!IsProbe)
        {
            WriteCrashLog("UnobservedTaskException", e.Exception);
        }
        e.SetObserved();
    }

    private static string WriteCrashLog(string source, Exception ex)
    {
        try
        {
            var paths = new PortablePathService(PortableRootDirectory, readOnly: false);
            var logFile = Path.Combine(paths.LogsDirectory, "crash.log");
            var sb = new StringBuilder();
            sb.AppendLine($"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}] {source}");
            sb.AppendLine(ex.ToString());
            sb.AppendLine(new string('-', 60));
            File.AppendAllText(logFile, sb.ToString(), Encoding.UTF8);
            return logFile;
        }
        catch
        {
            return LocalizationService.Instance.Get("App.LogWriteFailed");
        }
    }
}
