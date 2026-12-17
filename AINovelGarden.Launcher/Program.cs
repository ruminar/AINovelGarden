using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using AINovelGarden.Update;

namespace AINovelGarden.Launcher;

internal static partial class Program
{
    private static readonly string Binary = Environment.ProcessPath!;
    private static readonly Assembly Assembly = typeof(Program).Assembly;
    private static readonly UpdateProfile? Profile = UpdateProfile.Load(Assembly);

    private static int Main(string[] args)
    {
        try
        {
            if (args is ["--supervise", var root, var parent] && int.TryParse(parent, out int pid))
            {
                UpdateLocalization.InitializeFromInstallationRoot(root);
                return SuperviseWorker(new UpdateLayout(root), pid, applyBeforeLaunch: false);
            }

            if (args is ["--apply-and-supervise", var applyRoot, var applyParent] && int.TryParse(applyParent, out int applyPid))
            {
                UpdateLocalization.InitializeFromInstallationRoot(applyRoot);
                return SuperviseWorker(new UpdateLayout(applyRoot), applyPid, applyBeforeLaunch: true);
            }

            if (args is ["--verify-entry", var location, var current, var candidate, var repository, var profileKind])
            {
                var layout = new UpdateLayout(location);
                if (!UpdateLayout.PathEquals(Binary, layout.Launcher) ||
                    Profile is null ||
                    !Profile.Repository.Equals(repository, StringComparison.OrdinalIgnoreCase) ||
                    Profile.Test != (profileKind == "test"))
                {
                    return 1;
                }

                CheckApplication(layout, current);
                CheckApplication(layout, candidate);
                return 0;
            }

            if (args.Length != 0)
            {
                return 1;
            }

            var installation = new UpdateLayout(Path.GetDirectoryName(Binary)!);
            UpdateLocalization.InitializeFromInstallationRoot(installation.Root);
            installation.EnsureUpdateDirectories();

            if (UpdateLayout.Exists(installation.AttemptPath))
            {
                return SpawnWorker(installation, "--supervise");
            }

            return SuperviseDirect(installation);
        }
        catch (Exception error) when (IsUpdateError(error))
        {
            Notify(UpdateLocalization.Get("Launcher.StartupErrorTitle"), error.Message);
            return 1;
        }
    }

    private static int SpawnWorker(UpdateLayout installation, string mode)
    {
        string worker = Path.Combine(installation.UpdateDirectory, $"worker-{Guid.NewGuid():N}.exe");
        File.Copy(Binary, worker, overwrite: false);
        using var process = Start(worker, installation.Root, mode, installation.Root, Environment.ProcessId.ToString());
        return 0;
    }

    private static int SuperviseDirect(UpdateLayout layout)
    {
        string lockPath = Path.Combine(layout.UpdateDirectory, "run.lock");
        if (UpdateLayout.Exists(lockPath))
        {
            UpdateLayout.RequireFile(lockPath);
        }

        var installationLock = OpenInstallationLock(lockPath);
        try
        {
            if (UpdateLayout.Exists(layout.AttemptPath))
            {
                installationLock.Dispose();
                installationLock = null;
                return SpawnWorker(layout, "--supervise");
            }

            var updater = new InstallationUpdater(layout, Profile);
            var state = ReadOrInitializeState(layout);

            CheckApplication(layout, state.Current);
            updater.RemoveObsolete(state);
            CleanOldWorkers(layout);
            updater.DiscardPending();
            updater.CleanStaleWork();

            using var app = Start(layout.ApplicationPath(state.Current), layout.Root, "--portable", layout.Root);
            app.WaitForExit();
            if (app.ExitCode != UpdateLayout.ApplyExitCode)
            {
                return app.ExitCode;
            }

            // Hand off update application to an isolated worker copy so top-level AINovelGarden.exe can be replaced safely.
            installationLock.Dispose();
            installationLock = null;
            return SpawnWorker(layout, "--apply-and-supervise");
        }
        finally
        {
            installationLock?.Dispose();
        }
    }

    private static int SuperviseWorker(UpdateLayout layout, int parent, bool applyBeforeLaunch)
    {
        string name = Path.GetFileNameWithoutExtension(Binary);
        if (!name.StartsWith("worker-", StringComparison.Ordinal) ||
            !Guid.TryParseExact(name[7..], "N", out _) ||
            !UpdateLayout.PathEquals(Path.GetDirectoryName(Binary)!, layout.UpdateDirectory))
        {
            return 1;
        }

        try
        {
            using var source = Process.GetProcessById(parent);
            if (!source.WaitForExit(10000))
            {
                return 1;
            }
        }
        catch (ArgumentException)
        {
            // Parent process already exited
        }

        layout.EnsureUpdateDirectories();
        string lockPath = Path.Combine(layout.UpdateDirectory, "run.lock");
        if (UpdateLayout.Exists(lockPath))
        {
            UpdateLayout.RequireFile(lockPath);
        }

        using var installationLock = OpenInstallationLock(lockPath);
        var updater = new InstallationUpdater(layout, Profile);
        var state = ReadOrInitializeState(layout);

        CheckApplication(layout, state.Current);
        bool recoveryFinished = updater.Recover(state);
        updater.RemoveObsolete(state);
        CleanOldWorkers(layout);

        if (applyBeforeLaunch)
        {
            if (recoveryFinished)
            {
                if (!TryApplyWithRecovery(layout, updater, ref state))
                {
                    return 1;
                }
                updater.RemoveObsolete(state);
            }
            updater.CleanStaleWork();
        }
        else
        {
            if (recoveryFinished)
            {
                updater.DiscardPending();
            }
            updater.CleanStaleWork();
        }

        while (true)
        {
            using var app = Start(layout.ApplicationPath(state.Current), layout.Root, "--portable", layout.Root);
            app.WaitForExit();
            if (app.ExitCode != UpdateLayout.ApplyExitCode)
            {
                return app.ExitCode;
            }

            if (!TryApplyWithRecovery(layout, updater, ref state))
            {
                return 1;
            }
            updater.RemoveObsolete(state);
        }
    }

    private static InstallationState ReadOrInitializeState(UpdateLayout layout)
    {
        var state = UpdateLayout.Read<InstallationState>(layout.StatePath);
        if (state is null)
        {
            string initial = UpdatePackage.CurrentVersion(Assembly);
            CheckApplication(layout, initial);
            state = new InstallationState(initial);
            layout.WriteState(state);
        }
        return state;
    }

    private static bool TryApplyWithRecovery(UpdateLayout layout, InstallationUpdater updater, ref InstallationState state)
    {
        try
        {
            state = updater.Apply(state);
            return true;
        }
        catch (Exception error) when (IsUpdateError(error))
        {
            state = UpdateLayout.Read<InstallationState>(layout.StatePath) ?? state;
            try
            {
                updater.Recover(state);
            }
            catch (Exception recovery) when (IsUpdateError(recovery))
            {
                Notify(
                    UpdateLocalization.Get("Launcher.RecoveryAttentionTitle"),
                    $"{error.Message}\n{recovery.Message}");
                return false;
            }

            Notify(
                UpdateLocalization.Get("Launcher.UpdateResultTitle"),
                UpdateLocalization.Format("Launcher.FallbackRunningCurrent", state.Current, error.Message));
            return true;
        }
    }

    private static FileStream OpenInstallationLock(string path)
    {
        try
        {
            return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException error) when ((error.HResult & 0xffff) is 32 or 33)
        {
            throw new IOException(UpdateLocalization.Get("Launcher.AlreadyRunning"), error);
        }
    }

    private static void CleanOldWorkers(UpdateLayout layout)
    {
        foreach (string path in Directory.EnumerateFiles(layout.UpdateDirectory, "worker-*.exe"))
        {
            string name = Path.GetFileNameWithoutExtension(path);
            if (Guid.TryParseExact(name[7..], "N", out _) && !UpdateLayout.PathEquals(path, Binary))
            {
                try
                {
                    UpdateLayout.RequireFile(path);
                    File.Delete(path);
                }
                catch (Exception error) when (IsUpdateError(error))
                {
                }
            }
        }
    }

    internal static void CheckApplication(UpdateLayout layout, string version)
    {
        UpdateLayout.RequireDirectory(layout.VersionDirectory(version));
        UpdateLayout.RequireFile(layout.ApplicationPath(version));
    }

    internal static void Probe(UpdateLayout layout, string version)
    {
        CheckApplication(layout, version);
        using var probe = Start(layout.ApplicationPath(version), layout.Root, "--probe", layout.Root);
        if (!probe.WaitForExit(30000) || probe.ExitCode != 0)
        {
            throw new IOException(UpdateLocalization.Format("Launcher.ProbeFailed", version));
        }
    }

    internal static Process Start(string exe, string workingDirectory, params string[] arguments)
    {
        UpdateLayout.RequireFile(exe);
        var start = new ProcessStartInfo(exe)
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false
        };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }
        return Process.Start(start) ?? throw new IOException(UpdateLocalization.Format("Launcher.StartProcessFailed", exe));
    }

    internal static bool IsUpdateError(Exception error) =>
        error is IOException or UnauthorizedAccessException or InvalidDataException or
            ArgumentException or System.ComponentModel.Win32Exception or JsonException or InvalidOperationException;

    internal static void Notify(string title, string text) => MessageBox(IntPtr.Zero, text, title, 0x00000030);

    [DllImport("user32.dll", EntryPoint = "MessageBoxW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int MessageBox(IntPtr window, string text, string caption, uint options);
}
