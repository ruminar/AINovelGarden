using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using AINovelGarden.Services;
using AINovelGarden.Update;

namespace AINovelGarden;

public partial class MainWindow
{
    private bool _checkingUpdate;

    private async Task CheckForAppUpdateAsync(bool automatic)
    {
        if (_checkingUpdate || App.IsProbe)
        {
            return;
        }

        var loc = LocalizationService.Instance;
        if (App.Installation is not { } installation || App.ReleaseProfile is not { } profile)
        {
            if (!automatic)
            {
                MessageBox.Show(
                    this,
                    $"{loc.Get("Settings.Section4.VersionLabel")}: {App.Version}\n\n{loc.Get("Update.NoPortableInstall")}",
                    loc.Get("Update.AlreadyLatestDialogTitle"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            return;
        }

        _checkingUpdate = true;
        _viewModel.IsCheckingUpdate = true;
        _viewModel.UpdateStatusMessage = loc.Get("Update.CheckingStatus");
        bool approved = false;
        var token = _windowLifetime.Token;

        try
        {
            using var updates = new GitHubUpdates(profile);
            var candidate = await updates.CheckAsync(Version.Parse(App.Version), token);
            if (candidate is null)
            {
                _viewModel.UpdateStatusMessage = loc.Format("Update.AlreadyLatest", App.Version);
                if (!automatic)
                {
                    await WaitForIdleAsync(token);
                    MessageBox.Show(
                        this,
                        loc.Format("Update.AlreadyLatest", App.Version),
                        loc.Get("Update.AlreadyLatestDialogTitle"),
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                }
                return;
            }

            await WaitForIdleAsync(token);
            string notesSection = string.IsNullOrWhiteSpace(candidate.Notes)
                ? string.Empty
                : loc.Format("Update.NotesHeader", candidate.Notes);

            approved = MessageBox.Show(
                this,
                loc.Format("Update.AvailableBody", candidate.Version, App.Version, notesSection),
                loc.Get("Update.AvailableTitle"),
                MessageBoxButton.OKCancel,
                MessageBoxImage.Question,
                MessageBoxResult.Cancel) == MessageBoxResult.OK;

            if (!approved)
            {
                _viewModel.UpdateStatusMessage = loc.Get("Main.Status.Canceled");
                return;
            }

            _viewModel.UpdateStatusMessage = loc.Format("Update.Downloading", candidate.Version);
            ValidateUpdateDataBoundary(installation);
            await Task.Run(() => updates.StageAsync(candidate, installation, token), token);

            _viewModel.UpdateStatusMessage = loc.Get("Update.BusyChecking");
            await WaitForIdleAsync(token);

            IsEnabled = false;
            try
            {
                ValidateUpdateDataBoundary(installation);
            }
            finally
            {
                IsEnabled = true;
            }

            token.ThrowIfCancellationRequested();
            _viewModel.UpdateStatusMessage = loc.Format("Update.ReadyStatus", candidate.Version);
            App.ExitForUpdate = true;
            Close();

            if (!_windowLifetime.IsCancellationRequested)
            {
                App.ExitForUpdate = false;
                MessageBox.Show(
                    this,
                    loc.Format("Update.ApplyFailedMessage", loc.Get("Main.Status.Canceled")),
                    loc.Get("Update.ApplyFailedTitle"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception error) when (IsUpdateOperationError(error))
        {
            string message = error.Message;
            _viewModel.UpdateStatusMessage = automatic
                ? loc.Format("Update.StartupCheckFailed", message)
                : loc.Format("Update.CheckFailedMessage", message);

            if (IsLoaded && (!automatic || approved))
            {
                try
                {
                    await WaitForIdleAsync(token);
                    MessageBox.Show(
                        this,
                        approved ? loc.Format("Update.ApplyFailedMessage", message) : loc.Format("Update.CheckFailedMessage", message),
                        approved ? loc.Get("Update.ApplyFailedTitle") : loc.Get("Update.CheckFailedTitle"),
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                }
            }
        }
        finally
        {
            _checkingUpdate = false;
            _viewModel.IsCheckingUpdate = false;
        }
    }

    private void ValidateUpdateDataBoundary(AINovelGarden.Update.UpdateLayout installation)
    {
        if (AINovelGarden.Update.UpdateLayout.PathsOverlap(_viewModel.Paths.DataDirectory, installation.AppDirectory))
        {
            throw new IOException(UpdateLocalization.Get("Layout.WorkFolderOutsideAllowed"));
        }
    }

    private bool CanPresentUpdate() =>
        IsLoaded &&
        IsEnabled &&
        !_viewModel.IsBusy &&
        !_viewModel.IsAnyBatchRunning &&
        !OwnedWindows.OfType<Window>().Any(w => w.IsVisible) &&
        IsWindowEnabled(new WindowInteropHelper(this).Handle);

    private async Task WaitForIdleAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        while (!CanPresentUpdate())
        {
            await Task.Delay(300, token);
        }
    }

    private static bool IsUpdateOperationError(Exception error) =>
        error is IOException or UnauthorizedAccessException or InvalidDataException or
            ArgumentException or System.ComponentModel.Win32Exception or JsonException or
            InvalidOperationException or HttpRequestException or OperationCanceledException or KeyNotFoundException;

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowEnabled(IntPtr window);
}
