using System.IO;
using AINovelGarden.Models;
using AINovelGarden.Services;
using AINovelGarden.ViewModels;
using Xunit;

namespace AINovelGarden.Tests;

public sealed class MultiWindowTests : IDisposable
{
    private readonly string _root;

    public MultiWindowTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "AINovelGarden_MultiWinTests_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_root);
        LocalizationService.Instance.ApplyLanguage("ja");
    }

    public void Dispose()
    {
        LocalizationService.Instance.ApplyLanguage(LocalizationService.SystemSettingValue);
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch
        {
            // Ignore cleanup errors
        }
    }

    [Fact]
    public async Task SingleInstanceGuard_BlocksSecondInstanceAndSignalsPrimary()
    {
        var key = "AINovelGarden_Test_" + Guid.NewGuid().ToString("N");
        var activationReceived = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        using (var primary = SingleInstanceGuard.TryAcquire(key))
        {
            Assert.True(primary.IsPrimaryInstance);
            primary.StartActivationListener(() => activationReceived.TrySetResult(true));

            // Run secondary check on a separate thread to match cross-process Mutex ownership semantics
            var (secondaryIsPrimary, signaled) = await Task.Run(() =>
            {
                using var secondary = SingleInstanceGuard.TryAcquire(key);
                var sent = secondary.TrySignalPrimaryInstance(timeoutMs: 1500);
                return (secondary.IsPrimaryInstance, sent);
            });

            Assert.False(secondaryIsPrimary);
            Assert.True(signaled);

            var activated = await activationReceived.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.True(activated);
        }

        // After primary disposes, a new launch acquires primary ownership cleanly
        using var restarted = SingleInstanceGuard.TryAcquire(key);
        Assert.True(restarted.IsPrimaryInstance);
    }

    [Fact]
    public void MultiWindow_DetachHidesInMain_PreventsDuplicateEdit_ReattachesInOrderWithEdits_AndNeverPersistsDetachment()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);

        var novelA = CreateNovelWithEpisode(repo, "作品A", "A-1本文");
        var novelB = CreateNovelWithEpisode(repo, "作品B", "B-1本文");
        var novelC = CreateNovelWithEpisode(repo, "作品C", "C-1本文");

        // Save explicit display order [A, B, C]
        var settings = repo.LoadSettings();
        settings.TreeNavigation.HasSavedState = true;
        settings.TreeNavigation.NovelDisplayOrderIds = [novelA.Id, novelB.Id, novelC.Id];
        repo.SaveSettings(settings);

        var novelBFolderBefore = Path.Combine(paths.NovelsDirectory, novelB.FolderName);
        Assert.True(Directory.Exists(novelBFolderBefore));

        var coordinator = new WindowWorkspaceCoordinator();
        var mainVm = new MainViewModel(paths, windowCoordinator: coordinator);
        var mainHost = new FakeManagedWindow(mainVm, coordinator);
        coordinator.RegisterMainWindow(mainHost);

        // Select Novel B in main window before detaching it
        var novelBVmInMain = mainVm.Novels.First(n => n.Id == novelB.Id);
        mainVm.SelectedNovel = novelBVmInMain;
        mainVm.EpisodeBodyText = "B-1本文（メイン側で未保存編集）";

        // Detach Novel B into a separate window
        FakeManagedWindow? detachedHost = null;
        var opened = coordinator.TryOpenNovelInNewWindow(
            novelB.Id,
            id =>
            {
                var detachedVm = new MainViewModel(paths, windowCoordinator: coordinator, detachedNovelId: id);
                detachedHost = new FakeManagedWindow(detachedVm, coordinator);
                return detachedHost;
            },
            out var err);

        Assert.True(opened, err);
        Assert.NotNull(detachedHost);
        Assert.Equal(1, coordinator.DetachedWindowCount);
        Assert.True(coordinator.IsNovelDetached(novelB.Id));

        // Real files were NOT moved
        Assert.True(Directory.Exists(novelBFolderBefore));
        Assert.True(File.Exists(Path.Combine(novelBFolderBefore, "novel.json")));

        // Novel B is hidden from main window tree, while A and C remain in order
        var visibleNovelIdsInMain = mainVm.ExplorerTreeRoots
            .Where(n => n.Kind == ExplorerNodeKind.Novel)
            .Select(n => n.Novel!.Id)
            .ToList();
        Assert.Equal([novelA.Id, novelC.Id], visibleNovelIdsInMain);

        // Main window switched away from Novel B and refuses re-selecting it while detached
        Assert.NotEqual(novelB.Id, mainVm.SelectedNovel?.Id);
        mainVm.SelectedNovel = novelBVmInMain;
        Assert.NotEqual(novelB.Id, mainVm.SelectedNovel?.Id);

        // Attempting to open Novel B again focuses existing window instead of creating a duplicate
        Assert.False(coordinator.TryOpenNovelInNewWindow(novelB.Id, _ => throw new InvalidOperationException("Should not create duplicate"), out _));
        Assert.Equal(1, detachedHost!.BringToFrontCount);

        // Coordinator lookup by WindowId and NovelId works (foundation for future cross-window drag & drop)
        Assert.True(coordinator.TryGetWindowById(detachedHost.WindowId, out var lookedUpById));
        Assert.Same(detachedHost, lookedUpById);
        Assert.True(coordinator.TryGetDetachedWindow(novelB.Id, out var lookedUpByNovel));
        Assert.Same(detachedHost, lookedUpByNovel);

        // Detached window shows ONLY Novel B (no other novels, no standalone root, no global novel create/delete/visibility)
        var detachedVm = detachedHost.ViewModel;
        Assert.True(detachedVm.IsDetachedNovelWindow);
        Assert.Single(detachedVm.Novels);
        Assert.Equal(novelB.Id, detachedVm.SelectedNovel?.Id);
        Assert.Equal("B-1本文（メイン側で未保存編集）", detachedVm.EpisodeBodyText); // flushed before detach!
        Assert.DoesNotContain(detachedVm.ExplorerTreeRoots, r => r.Kind == ExplorerNodeKind.StandaloneRoot);
        Assert.False(detachedVm.NewNovelCommand.CanExecute(null));
        Assert.False(detachedVm.DeleteNovelCommand.CanExecute(null));
        Assert.False(detachedVm.OpenNovelVisibilityManagerCommand.CanExecute(null));

        // Detached state is NOT persisted in settings even if main window saves settings while detached
        mainVm.SyncTreeStateToSettings();
        repo.SaveSettings(mainVm.Settings);
        Assert.DoesNotContain(novelB.Id, repo.LoadSettings().TreeNavigation.HiddenNovelIds);

        // Visibility dialog marks detached novel as non-toggleable so it won't accidentally be persisted as hidden
        var visItems = mainVm.GetNovelVisibilityItems();
        var visB = visItems.First(i => i.NovelId == novelB.Id);
        Assert.True(visB.IsDetached);
        Assert.False(visB.CanToggleVisibility);

        // Edit Novel B inside the detached window, then close it
        detachedVm.NovelTitle = "作品B（別ウィンドウ改題）";
        detachedVm.EpisodeBodyText = "B-1本文（別ウィンドウで更新完了）";
        Assert.True(detachedHost.RequestCloseWithSave());

        Assert.Equal(0, coordinator.DetachedWindowCount);
        Assert.False(coordinator.IsNovelDetached(novelB.Id));

        // Novel B returned to main window tree at its EXACT original order [A, B, C] with updated title & body
        var restoredNovelIds = mainVm.ExplorerTreeRoots
            .Where(n => n.Kind == ExplorerNodeKind.Novel)
            .Select(n => n.Novel!.Id)
            .ToList();
        Assert.Equal([novelA.Id, novelB.Id, novelC.Id], restoredNovelIds);
        Assert.Equal("作品B（別ウィンドウ改題）", mainVm.Novels[1].DisplayTitle);

        // Simulate next startup -> all 3 novels appear in main window in exact order [A, B, C]
        var nextLaunchVm = new MainViewModel(paths);
        var nextLaunchNovelIds = nextLaunchVm.ExplorerTreeRoots
            .Where(n => n.Kind == ExplorerNodeKind.Novel)
            .Select(n => n.Novel!.Id)
            .ToList();
        Assert.Equal([novelA.Id, novelB.Id, novelC.Id], nextLaunchNovelIds);
        nextLaunchVm.SelectedNovel = nextLaunchVm.Novels[1];
        Assert.Equal("B-1本文（別ウィンドウで更新完了）", nextLaunchVm.EpisodeBodyText);
    }

    [Fact]
    public void MultiWindow_SaveFailureOrBusyBlocksDetachedCloseAndMainWindowExit()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);

        var novelA = CreateNovelWithEpisode(repo, "作品A", "A本文");
        var novelB = CreateNovelWithEpisode(repo, "作品B", "B本文");

        var coordinator = new WindowWorkspaceCoordinator();
        var mainVm = new MainViewModel(paths, windowCoordinator: coordinator);
        var mainHost = new FakeManagedWindow(mainVm, coordinator);
        coordinator.RegisterMainWindow(mainHost);

        FakeManagedWindow? winA = null;
        FakeManagedWindow? winB = null;

        Assert.True(coordinator.TryOpenNovelInNewWindow(novelA.Id, id =>
        {
            winA = new FakeManagedWindow(new MainViewModel(paths, windowCoordinator: coordinator, detachedNovelId: id), coordinator);
            return winA;
        }, out _));

        Assert.True(coordinator.TryOpenNovelInNewWindow(novelB.Id, id =>
        {
            winB = new FakeManagedWindow(new MainViewModel(paths, windowCoordinator: coordinator, detachedNovelId: id), coordinator);
            return winB;
        }, out _));

        Assert.Equal(2, coordinator.DetachedWindowCount);

        // Simulate save failure on winB
        winB!.ViewModel.EpisodeBodyText = "保存失敗テスト本文";
        winB.ViewModel.SaveBeforeCloseTestHook = () => throw new IOException("Simulated disk full");

        // Closing winB directly fails and keeps it open
        Assert.False(winB.RequestCloseWithSave());
        Assert.False(winB.IsClosed);
        Assert.True(coordinator.IsNovelDetached(novelB.Id));

        // Closing main window tries to close all detached windows -> winA closes cleanly, winB fails -> blocks main exit!
        Assert.False(coordinator.TryCloseAllDetachedWindows());
        Assert.True(winA!.IsClosed);
        Assert.False(winB.IsClosed);
        Assert.Equal(1, coordinator.DetachedWindowCount);
        Assert.False(coordinator.IsNovelDetached(novelA.Id));
        Assert.True(coordinator.IsNovelDetached(novelB.Id));

        // While AI is busy on winB, close is also blocked
        winB.ViewModel.SaveBeforeCloseTestHook = null;
        winB.ViewModel.IsBusy = true;
        Assert.False(winB.RequestCloseWithSave());
        Assert.False(winB.IsClosed);

        // Once idle and writable again, main window close saves & closes winB cleanly
        winB.ViewModel.IsBusy = false;
        Assert.True(coordinator.TryCloseAllDetachedWindows());
        Assert.True(winB.IsClosed);
        Assert.Equal(0, coordinator.DetachedWindowCount);

        // Verify winB's edits were persisted safely before closing
        var reloadedNovelB = repo.LoadNovelByFolder(novelB.FolderName)!;
        var reloadedEpB = Assert.Single(repo.LoadEpisodesForNovel(reloadedNovelB, loadBodies: true));
        Assert.Equal("保存失敗テスト本文", reloadedEpB.BodyText);
    }

    private static NovelProject CreateNovelWithEpisode(WorkspaceRepository repo, string title, string body)
    {
        var ch = new NovelChapter { Order = 0, ChapterNumber = 1, Title = "第一章" };
        var novel = new NovelProject { Title = title, Chapters = [ch] };
        repo.SaveNovel(novel, []);
        var ep = new NovelEpisode
        {
            NovelId = novel.Id,
            ChapterId = ch.Id,
            EpisodeNumber = 1,
            Title = "第1話",
            BodyText = body
        };
        repo.SaveEpisode(novel, ep);
        return novel;
    }

    private sealed class FakeManagedWindow : IManagedNovelWindow
    {
        private readonly WindowWorkspaceCoordinator _coordinator;

        public FakeManagedWindow(MainViewModel viewModel, WindowWorkspaceCoordinator coordinator)
        {
            ViewModel = viewModel;
            _coordinator = coordinator;
        }

        public Guid WindowId => ViewModel.WindowId;
        public bool IsDetachedWindow => ViewModel.IsDetachedNovelWindow;
        public string? DetachedNovelId => ViewModel.DetachedNovelId;
        public MainViewModel ViewModel { get; }
        public int BringToFrontCount { get; private set; }
        public bool IsClosed { get; private set; }

        public void BringToFront() => BringToFrontCount++;

        public bool RequestCloseWithSave()
        {
            if (IsClosed) return true;
            if (!ViewModel.TrySaveBeforeClose(out _))
            {
                return false;
            }

            IsClosed = true;
            if (IsDetachedWindow && !string.IsNullOrWhiteSpace(DetachedNovelId))
            {
                _coordinator.NotifyDetachedWindowClosed(
                    DetachedNovelId,
                    WindowId,
                    ViewModel.GetLastWorkedEpisodeIdForDetachedNovel());
            }
            return true;
        }
    }
}
