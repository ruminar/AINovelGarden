using AINovelGarden.Models;
using AINovelGarden.ViewModels;

namespace AINovelGarden.Services;

/// <summary>
/// Abstraction for an open AINovelGarden workspace window (either the main window
/// or a detached single-novel window), keeping coordination testable without requiring
/// a live WPF message pump.
/// </summary>
public interface IManagedNovelWindow
{
    Guid WindowId { get; }
    bool IsDetachedWindow { get; }
    string? DetachedNovelId { get; }
    MainViewModel ViewModel { get; }
    void BringToFront();
    bool RequestCloseWithSave();
}

/// <summary>
/// Coordinates the main window and detached single-novel windows in-process:
/// - Guarantees each novel is editable in at most one window at a time.
/// - Keeps detachment state purely in memory (never persisted across restarts).
/// - Orchestrates safe save-before-close when closing detached windows or the main window.
/// - Synchronizes shared settings/reference assets and provides window-ID lookup
///   for future cross-window drag-and-drop card copying.
/// </summary>
public sealed class WindowWorkspaceCoordinator
{
    private readonly Dictionary<string, IManagedNovelWindow> _detachedByNovelId = new(StringComparer.Ordinal);
    private readonly Dictionary<Guid, IManagedNovelWindow> _windowsById = [];
    private readonly HashSet<string> _detachingNovelIds = new(StringComparer.Ordinal);
    private readonly object _batchLockGate = new();
    private string? _activeBatchNovelId;
    private Guid? _activeBatchOwnerWindowId;

    public event EventHandler? BatchLockChanged;

    public IManagedNovelWindow? MainWindowHost { get; private set; }

    public int DetachedWindowCount => _detachedByNovelId.Count;

    public IReadOnlyCollection<string> DetachedNovelIds => _detachedByNovelId.Keys.ToList();

    public bool IsAnyWindowBusy =>
        _windowsById.Values.Any(w => w.ViewModel.IsBusy || w.ViewModel.IsSendingConsultation || w.ViewModel.IsConsultationModeBusy || w.ViewModel.IsPlotGrowthBusy);

    public bool IsAnyBatchRunning
    {
        get
        {
            lock (_batchLockGate)
            {
                return !string.IsNullOrWhiteSpace(_activeBatchNovelId);
            }
        }
    }

    public string? ActiveBatchNovelId
    {
        get
        {
            lock (_batchLockGate)
            {
                return _activeBatchNovelId;
            }
        }
    }

    public bool IsNovelLockedByBatch(string? novelId)
    {
        if (string.IsNullOrWhiteSpace(novelId))
        {
            return false;
        }

        lock (_batchLockGate)
        {
            return string.Equals(_activeBatchNovelId, novelId, StringComparison.Ordinal);
        }
    }

    public bool TryAcquireBatchLock(string novelId, Guid ownerWindowId, out string? conflictReason)
    {
        conflictReason = null;
        if (string.IsNullOrWhiteSpace(novelId))
        {
            return false;
        }

        lock (_batchLockGate)
        {
            if (!string.IsNullOrWhiteSpace(_activeBatchNovelId))
            {
                conflictReason = LocalizationService.Instance.Get("Batch.Error.AnotherBatchRunning");
                return false;
            }

            _activeBatchNovelId = novelId;
            _activeBatchOwnerWindowId = ownerWindowId;
        }

        BatchLockChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public void ReleaseBatchLock(string novelId, Guid ownerWindowId)
    {
        var released = false;
        lock (_batchLockGate)
        {
            if (string.Equals(_activeBatchNovelId, novelId, StringComparison.Ordinal) &&
                _activeBatchOwnerWindowId == ownerWindowId)
            {
                _activeBatchNovelId = null;
                _activeBatchOwnerWindowId = null;
                released = true;
            }
        }

        if (released)
        {
            BatchLockChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void RegisterMainWindow(IManagedNovelWindow mainWindow)
    {
        if (mainWindow.IsDetachedWindow)
        {
            throw new ArgumentException("A detached window cannot be registered as the main window.", nameof(mainWindow));
        }

        MainWindowHost = mainWindow;
        _windowsById[mainWindow.WindowId] = mainWindow;
    }

    public void UnregisterMainWindow(Guid windowId)
    {
        if (MainWindowHost?.WindowId == windowId)
        {
            MainWindowHost = null;
        }
        _windowsById.Remove(windowId);
    }

    public bool IsNovelDetached(string? novelId)
    {
        if (string.IsNullOrWhiteSpace(novelId))
        {
            return false;
        }

        return _detachedByNovelId.ContainsKey(novelId) || _detachingNovelIds.Contains(novelId);
    }

    public bool TryGetWindowById(Guid windowId, out IManagedNovelWindow? window)
        => _windowsById.TryGetValue(windowId, out window);

    public bool TryGetDetachedWindow(string novelId, out IManagedNovelWindow? window)
        => _detachedByNovelId.TryGetValue(novelId, out window);

    public IReadOnlyList<IManagedNovelWindow> GetOpenWindows()
        => _windowsById.Values.ToList();

    public bool TryOpenNovelInNewWindow(
        string novelId,
        Func<string, IManagedNovelWindow> detachedWindowFactory,
        out string? errorMessage)
    {
        errorMessage = null;

        if (string.IsNullOrWhiteSpace(novelId) || MainWindowHost is null)
        {
            return false;
        }

        if (IsNovelLockedByBatch(novelId))
        {
            errorMessage = LocalizationService.Instance.Get("Batch.Error.TargetNovelLocked");
            return false;
        }

        // Never open the same novel in multiple windows simultaneously; focus the existing one instead.
        if (_detachedByNovelId.TryGetValue(novelId, out var existing))
        {
            existing.BringToFront();
            return false;
        }

        if (!_detachingNovelIds.Add(novelId))
        {
            return false;
        }

        var mainPrepared = false;
        try
        {
            if (!MainWindowHost.ViewModel.TryPrepareDetachNovel(novelId, out errorMessage))
            {
                return false;
            }
            mainPrepared = true;

            var detachedWindow = detachedWindowFactory(novelId);
            _detachedByNovelId[novelId] = detachedWindow;
            _windowsById[detachedWindow.WindowId] = detachedWindow;
            return true;
        }
        catch (Exception ex)
        {
            errorMessage = ex.Message;
            if (mainPrepared)
            {
                // Roll back visibility in main window so the novel is never orphaned
                _detachingNovelIds.Remove(novelId);
                MainWindowHost.ViewModel.ReattachNovelFromDetachedWindow(novelId, lastWorkedEpisodeId: null);
            }
            return false;
        }
        finally
        {
            _detachingNovelIds.Remove(novelId);
        }
    }

    public void NotifyDetachedWindowClosed(string novelId, Guid windowId, string? lastWorkedEpisodeId)
    {
        _detachedByNovelId.Remove(novelId);
        _windowsById.Remove(windowId);
        MainWindowHost?.ViewModel.ReattachNovelFromDetachedWindow(novelId, lastWorkedEpisodeId);
    }

    /// <summary>
    /// Attempts to save and close all open detached windows before the main window exits.
    /// Stops immediately and returns false if any detached window fails to save or cancels closing.
    /// </summary>
    public bool TryCloseAllDetachedWindows()
    {
        var snapshot = _detachedByNovelId.Values.ToList();
        foreach (var detached in snapshot)
        {
            if (!_detachedByNovelId.ContainsKey(detached.DetachedNovelId ?? string.Empty))
            {
                continue;
            }

            if (!detached.RequestCloseWithSave())
            {
                return false;
            }
        }

        return _detachedByNovelId.Count == 0;
    }

    public void NotifyReferenceAssetsChanged(Guid sourceWindowId)
    {
        foreach (var win in _windowsById.Values.ToList())
        {
            if (win.WindowId == sourceWindowId)
            {
                continue;
            }

            win.ViewModel.ReloadReferenceAssetsFromDisk();
        }
    }

    public void NotifySharedSettingsChanged(Guid sourceWindowId, AppSettings sourceSettings)
    {
        foreach (var win in _windowsById.Values.ToList())
        {
            if (win.WindowId == sourceWindowId)
            {
                continue;
            }

            win.ViewModel.SyncSharedSettingsFromPeerWindow(sourceSettings);
        }
    }
}
