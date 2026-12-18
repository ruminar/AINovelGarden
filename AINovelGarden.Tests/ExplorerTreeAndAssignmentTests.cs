using System.IO;
using System.Text;
using AINovelGarden.Models;
using AINovelGarden.Services;
using AINovelGarden.ViewModels;
using Xunit;

namespace AINovelGarden.Tests;

public sealed class ExplorerTreeAndAssignmentTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"AINovelGardenTreeTests_{Guid.NewGuid():N}");

    public ExplorerTreeAndAssignmentTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch
        {
            // Ignore cleanup errors
        }
    }

    [Fact]
    public void ExplorerTree_BuildsThreeLevels_DistinguishesUncategorizedAndStandalone_AndPersistsState()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);

        var ch1 = new NovelChapter { Order = 0, Title = "第一章" };
        var ch2 = new NovelChapter { Order = 1, Title = "第二章" };
        var novel = new NovelProject { Title = "三階層テスト作品", Chapters = [ch1, ch2] };
        repo.SaveNovel(novel, []);

        var epCh1 = new NovelEpisode { NovelId = novel.Id, ChapterId = ch1.Id, EpisodeNumber = 1, Title = "一章の話", BodyText = "　一章本文" };
        var epUncat = new NovelEpisode { NovelId = novel.Id, ChapterId = string.Empty, EpisodeNumber = 2, Title = "未分類の話", BodyText = "　未分類本文" };
        repo.SaveEpisode(novel, epCh1);
        repo.SaveEpisode(novel, epUncat);

        var epStandalone = new NovelEpisode { NovelId = string.Empty, ChapterId = string.Empty, EpisodeNumber = 1, Title = "独立した話", BodyText = "　未所属本文" };
        repo.SaveEpisode(null, epStandalone);

        var vm = new MainViewModel(paths);

        // Roots: 1 visible novel + 1 standalone root
        Assert.Equal(2, vm.ExplorerTreeRoots.Count);
        var novelNode = vm.ExplorerTreeRoots[0];
        var standaloneRoot = vm.ExplorerTreeRoots[1];

        Assert.Equal(ExplorerNodeKind.Novel, novelNode.Kind);
        Assert.Equal(ExplorerNodeKind.StandaloneRoot, standaloneRoot.Kind);

        // Novel children: Ch1, Ch2, 未分類
        Assert.Equal(3, novelNode.Children.Count);
        Assert.Equal(ExplorerNodeKind.Chapter, novelNode.Children[0].Kind);
        Assert.Single(novelNode.Children[0].Children);
        Assert.Equal(ExplorerNodeKind.Chapter, novelNode.Children[1].Kind);
        Assert.Empty(novelNode.Children[1].Children);
        Assert.Equal(ExplorerNodeKind.UncategorizedGroup, novelNode.Children[2].Kind);
        Assert.Single(novelNode.Children[2].Children);
        Assert.Equal("未分類の話", novelNode.Children[2].Children[0].Episode!.DisplayTitle);

        // Standalone root child
        Assert.Equal("未所属の話", standaloneRoot.DisplayTitle);
        Assert.Single(standaloneRoot.Children);
        Assert.True(standaloneRoot.Children[0].IsStandaloneEpisode);
        Assert.Equal("独立した話", standaloneRoot.Children[0].Episode!.DisplayTitle);

        // Change expansion & select the standalone episode, persist to settings.json
        novelNode.IsExpanded = false;
        standaloneRoot.IsExpanded = true;
        vm.SelectedTreeNode = standaloneRoot.Children[0];
        vm.SyncTreeStateToSettings();
        repo.SaveSettings(vm.Settings);

        // Reload in fresh MainViewModel and verify expansion + selection restored
        var vm2 = new MainViewModel(paths);
        Assert.False(vm2.ExplorerTreeRoots[0].IsExpanded);
        Assert.True(vm2.ExplorerTreeRoots[1].IsExpanded);
        Assert.NotNull(vm2.SelectedEpisode);
        Assert.True(vm2.IsSelectedEpisodeStandalone);
        Assert.Equal(epStandalone.Id, vm2.SelectedEpisode!.Id);
        Assert.Equal("　未所属本文", vm2.EpisodeBodyText);
    }

    [Fact]
    public void NovelVisibilityManagement_HidesAndRestoresWithoutDeletingData()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);

        var chA = new NovelChapter { Order = 0, Title = "第一章" };
        var novelA = new NovelProject { Title = "作品A", Chapters = [chA] };
        repo.SaveNovel(novelA, []);
        var epA = new NovelEpisode { NovelId = novelA.Id, ChapterId = chA.Id, EpisodeNumber = 1, Title = "Aの第1話", BodyText = "　大切な原稿A" };
        repo.SaveEpisode(novelA, epA);

        var chB = new NovelChapter { Order = 0, Title = "第一章" };
        var novelB = new NovelProject { Title = "作品B", Chapters = [chB] };
        repo.SaveNovel(novelB, []);
        var epB = new NovelEpisode { NovelId = novelB.Id, ChapterId = chB.Id, EpisodeNumber = 1, Title = "Bの第1話", BodyText = "　大切な原稿B" };
        repo.SaveEpisode(novelB, epB);

        var novelADir = paths.GetNovelDirectory(novelA.FolderName);
        var epABodyPath = Path.Combine(paths.GetEpisodeDirectory(novelA.FolderName, epA.FolderName), "body.txt");

        var vm = new MainViewModel(paths);
        Assert.Equal(3, vm.ExplorerTreeRoots.Count); // A, B, StandaloneRoot

        // Hide novel A
        vm.ApplyNovelVisibility([novelA.Id]);

        Assert.Equal(1, vm.HiddenNovelsCount);
        Assert.Equal(2, vm.ExplorerTreeRoots.Count); // B, StandaloneRoot
        Assert.DoesNotContain(vm.ExplorerTreeRoots, r => r.Novel?.Id == novelA.Id);
        Assert.Equal(novelB.Id, vm.SelectedNovel?.Id);

        // Files on disk are completely untouched
        Assert.True(Directory.Exists(novelADir));
        Assert.Equal("　大切な原稿A", File.ReadAllText(epABodyPath, Encoding.UTF8));

        // Hidden state persists across restart
        var vmReloaded = new MainViewModel(paths);
        Assert.Equal(1, vmReloaded.HiddenNovelsCount);
        Assert.DoesNotContain(vmReloaded.ExplorerTreeRoots, r => r.Novel?.Id == novelA.Id);

        // Re-show novel A -> appears again with all data intact
        vmReloaded.ApplyNovelVisibility([]);
        Assert.Equal(0, vmReloaded.HiddenNovelsCount);
        Assert.Contains(vmReloaded.ExplorerTreeRoots, r => r.Novel?.Id == novelA.Id);
    }

    [Fact]
    public async Task EpisodeAssignment_MoveBetweenChaptersNovelsAndStandalone_PreservesBodyImagesAndFullWorkflow()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);

        var chA1 = new NovelChapter { Order = 0, Title = "A第一章" };
        var chA2 = new NovelChapter { Order = 1, Title = "A第二章" };
        var novelA = new NovelProject { Title = "作品A", Chapters = [chA1, chA2] };
        repo.SaveNovel(novelA, []);

        var chB1 = new NovelChapter { Order = 0, Title = "B第一章" };
        var novelB = new NovelProject { Title = "作品B", Chapters = [chB1] };
        repo.SaveNovel(novelB, []);

        // Create Episode 1 in Novel A / Ch1 with body + illustration + PNG image file
        var slot = new IllustrationSlot
        {
            Id = "ill-test01",
            Order = 0,
            Title = "扉絵",
            Prompt = "quiet morning town",
            Caption = "朝の街並み",
            Status = IllustrationStatus.Generated,
            SelectedImageRelativePath = "images/ill-test01_v1.png",
            Versions = [new IllustrationVersion { RelativeImagePath = "images/ill-test01_v1.png", PromptUsed = "quiet morning town" }]
        };
        var ep1 = new NovelEpisode
        {
            NovelId = novelA.Id,
            ChapterId = chA1.Id,
            EpisodeNumber = 1,
            Title = "旅立ちの朝",
            OutlineMemo = "朝の情景を描く",
            BodyText = "　朝の光が差し込んだ。\n\n{{ILLUSTRATION:ill-test01}}\n\n　物語が始まる。",
            Illustrations = [slot]
        };
        repo.SaveEpisode(novelA, ep1);
        var fakePngBytes = new byte[] { 137, 80, 78, 71, 13, 10, 26, 10, 1, 2, 3, 4 };
        var origImagePath = paths.ResolveEpisodeRelativePath(novelA.FolderName, ep1.FolderName, "images/ill-test01_v1.png");
        File.WriteAllBytes(origImagePath, fakePngBytes);

        // Also create an episode 2 that will remain UNLOADED while being moved
        var ep2 = new NovelEpisode
        {
            NovelId = novelA.Id,
            ChapterId = chA1.Id,
            EpisodeNumber = 2,
            Title = "未読込移動テスト",
            BodyText = "　未読込のまま移動しても消えない本文。"
        };
        repo.SaveEpisode(novelA, ep2);

        var fakeAi = new FakeAiService();
        var fakeImg = new FakeImageService();
        var vm = new MainViewModel(paths, aiService: fakeAi, imageService: fakeImg);
        var novelAVm = vm.Novels.First(n => n.Id == novelA.Id);
        var novelBVm = vm.Novels.First(n => n.Id == novelB.Id);

        // Select ep1
        vm.SelectedNovel = novelAVm;
        var ep1Vm = vm.CurrentEpisodes.First(e => e.Id == ep1.Id);
        vm.SelectedEpisode = ep1Vm;

        // 1. Unassign chapter -> 未分類 (belongs to Novel A, no chapter)
        vm.UnassignEpisodeChapter(ep1Vm);
        Assert.Equal(novelA.Id, ep1Vm.Model.NovelId);
        Assert.Equal(string.Empty, ep1Vm.Model.ChapterId);
        Assert.True(ep1Vm.Model.IsUncategorized);
        Assert.False(ep1Vm.Model.IsStandalone);
        Assert.Equal(fakePngBytes, File.ReadAllBytes(paths.ResolveEpisodeRelativePath(novelA.FolderName, ep1Vm.Model.FolderName, "images/ill-test01_v1.png")));

        // 2. Unassign novel -> 未所属 (standalone)
        var oldNovelAEp1Dir = paths.GetEpisodeDirectory(novelA.FolderName, ep1Vm.Model.FolderName);
        vm.UnassignEpisodeNovel(ep1Vm);
        Assert.True(ep1Vm.Model.IsStandalone);
        Assert.Equal(string.Empty, ep1Vm.Model.NovelId);
        Assert.Equal(string.Empty, ep1Vm.Model.ChapterId);
        Assert.True(vm.IsSelectedEpisodeStandalone);
        Assert.False(vm.CanExportFullNovel);
        Assert.False(Directory.Exists(oldNovelAEp1Dir));

        var standaloneImgPath = paths.ResolveEpisodeRelativePath(null, ep1Vm.Model.FolderName, "images/ill-test01_v1.png");
        Assert.True(File.Exists(standaloneImgPath));
        Assert.Equal(fakePngBytes, File.ReadAllBytes(standaloneImgPath));
        Assert.Contains("朝の光が差し込んだ", vm.EpisodeBodyText);

        // 3. Full workflow while 未所属 (standalone): AI revise, illustration generation, preview, all 4 exports!
        vm.RevisionInstruction = "情景を少し豊かにする";
        vm.ReviseWholeEpisodeCommand.Execute(null);
        await Task.Delay(100);
        Assert.Contains("AIリライト済み", vm.EpisodeBodyText);

        // Manual illustration + approve + generate while standalone
        vm.AddManualIllustrationCommand.Execute(null);
        Assert.Equal(2, vm.CurrentIllustrations.Count);
        vm.SelectedIllustration = vm.CurrentIllustrations[1];
        vm.SelectedIllustration.Prompt = "dramatic sky";
        vm.ToggleApproveIllustrationCommand.Execute(null);
        vm.GenerateIllustrationCommand.Execute(null);
        await Task.Delay(100);
        Assert.True(vm.SelectedIllustration.HasImage);
        Assert.True(File.Exists(vm.SelectedIllustration.SelectedImageAbsolutePath));

        // Preview while standalone
        vm.RefreshPreview();
        Assert.NotNull(vm.CurrentPreviewTarget);
        Assert.True(File.Exists(vm.CurrentPreviewTarget!.PreviewHtmlPath));
        Assert.Contains("旅立ちの朝", vm.AozoraPreviewText);

        // Export all 4 formats while standalone
        foreach (var cmd in new[] { vm.ExportPlainTextCommand, vm.ExportMarkdownCommand, vm.ExportAozoraCommand, vm.ExportHtmlCommand })
        {
            cmd.Execute(null);
            Assert.StartsWith(paths.StandaloneExportsDirectory, vm.LastExportDirectory, StringComparison.OrdinalIgnoreCase);
            Assert.True(Directory.Exists(vm.LastExportDirectory));
        }

        // 4. Re-assign standalone -> Novel B / ChB1
        var oldStandaloneDir = paths.GetEpisodeDirectory(null, ep1Vm.Model.FolderName);
        vm.AssignEpisode(ep1Vm, novelBVm, chB1.Id);
        Assert.False(ep1Vm.Model.IsStandalone);
        Assert.Equal(novelB.Id, ep1Vm.Model.NovelId);
        Assert.Equal(chB1.Id, ep1Vm.Model.ChapterId);
        Assert.False(Directory.Exists(oldStandaloneDir));
        var novelBImgPath = paths.ResolveEpisodeRelativePath(novelB.FolderName, ep1Vm.Model.FolderName, "images/ill-test01_v1.png");
        Assert.True(File.Exists(novelBImgPath));
        Assert.Equal(fakePngBytes, File.ReadAllBytes(novelBImgPath));

        // 5. Move an UNLOADED episode (ep2) from Novel A -> 未所属 without losing body.txt!
        var novelANode = vm.ExplorerTreeRoots.First(r => r.Novel?.Id == novelA.Id);
        var ep2Node = novelANode.Children.SelectMany(c => c.Children).First(e => e.Episode?.Id == ep2.Id);
        Assert.False(ep2Node.Episode!.Model.IsBodyLoaded);

        vm.UnassignEpisodeNovel(ep2Node.Episode);
        var movedEp2BodyPath = Path.Combine(paths.GetEpisodeDirectory(null, ep2Node.Episode.Model.FolderName), "body.txt");
        Assert.True(File.Exists(movedEp2BodyPath));
        Assert.Equal("　未読込のまま移動しても消えない本文。", File.ReadAllText(movedEp2BodyPath, Encoding.UTF8));
    }

    [Fact]
    public void SwitchingWithoutEdits_PerformsZeroDiskWrites_AndSavesOnlyWhenDirty()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);

        var ch1 = new NovelChapter { Order = 0, Title = "第一章" };
        var novel1 = new NovelProject { Title = "切替テスト1", Chapters = [ch1] };
        repo.SaveNovel(novel1, []);
        var ep1 = new NovelEpisode { NovelId = novel1.Id, ChapterId = ch1.Id, EpisodeNumber = 1, Title = "第1話", BodyText = "　本文1" };
        var ep2 = new NovelEpisode { NovelId = novel1.Id, ChapterId = ch1.Id, EpisodeNumber = 2, Title = "第2話", BodyText = "　本文2" };
        repo.SaveEpisode(novel1, ep1);
        repo.SaveEpisode(novel1, ep2);

        var ch2 = new NovelChapter { Order = 0, Title = "第一章" };
        var novel2 = new NovelProject { Title = "切替テスト2", Chapters = [ch2] };
        repo.SaveNovel(novel2, []);
        var ep3 = new NovelEpisode { NovelId = novel2.Id, ChapterId = ch2.Id, EpisodeNumber = 1, Title = "別作品第1話", BodyText = "　本文3" };
        repo.SaveEpisode(novel2, ep3);

        var watchedFiles = new[]
        {
            Path.Combine(paths.GetNovelDirectory(novel1.FolderName), "novel.json"),
            Path.Combine(paths.GetNovelDirectory(novel1.FolderName), "story-bible.md"),
            Path.Combine(paths.GetEpisodeDirectory(novel1.FolderName, ep1.FolderName), "episode.json"),
            Path.Combine(paths.GetEpisodeDirectory(novel1.FolderName, ep1.FolderName), "body.txt"),
            Path.Combine(paths.GetEpisodeDirectory(novel1.FolderName, ep2.FolderName), "episode.json"),
            Path.Combine(paths.GetEpisodeDirectory(novel1.FolderName, ep2.FolderName), "body.txt"),
            Path.Combine(paths.GetNovelDirectory(novel2.FolderName), "novel.json"),
            Path.Combine(paths.GetEpisodeDirectory(novel2.FolderName, ep3.FolderName), "episode.json")
        };

        var vm = new MainViewModel(paths);
        var beforeTimes = watchedFiles.ToDictionary(f => f, f => File.GetLastWriteTimeUtc(f));

        // Sleep briefly so any real write would produce a distinct timestamp
        Thread.Sleep(60);

        // Switch across episodes and novels repeatedly WITHOUT making any edits
        var n1Vm = vm.Novels.First(n => n.Id == novel1.Id);
        var n2Vm = vm.Novels.First(n => n.Id == novel2.Id);
        vm.SelectedNovel = n1Vm;
        vm.SelectedEpisode = vm.CurrentEpisodes.First(e => e.Id == ep2.Id);
        vm.SelectedNovel = n2Vm;
        vm.SelectedNovel = n1Vm;
        vm.SelectedEpisode = vm.CurrentEpisodes.First(e => e.Id == ep1.Id);

        Assert.False(vm.IsCurrentEpisodeDirty);
        Assert.False(vm.IsCurrentNovelDirty);

        foreach (var file in watchedFiles)
        {
            Assert.Equal(beforeTimes[file], File.GetLastWriteTimeUtc(file));
        }

        // Now edit ep1 body -> should mark dirty and save ONLY ep1 when switching to ep2
        vm.EpisodeBodyText = "　本文1（編集済み）";
        Assert.True(vm.IsCurrentEpisodeDirty);
        vm.SelectedEpisode = vm.CurrentEpisodes.First(e => e.Id == ep2.Id);
        Assert.False(vm.IsCurrentEpisodeDirty);

        var ep1BodyPath = Path.Combine(paths.GetEpisodeDirectory(novel1.FolderName, ep1.FolderName), "body.txt");
        Assert.Equal("　本文1（編集済み）", File.ReadAllText(ep1BodyPath, Encoding.UTF8));
    }

    [Fact]
    public void TargetNodeOperations_DoNotSwitchOrDisturbCurrentlyEditingStory_AndTrackIsEditingCurrent()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);

        var chA = new NovelChapter { Order = 0, Title = "第一章" };
        var novelA = new NovelProject { Title = "編集中の作品A", Chapters = [chA] };
        repo.SaveNovel(novelA, []);
        var epA1 = new NovelEpisode { NovelId = novelA.Id, ChapterId = chA.Id, EpisodeNumber = 1, Title = "編集中の一話", BodyText = "　編集中テキスト" };
        var epA2 = new NovelEpisode { NovelId = novelA.Id, ChapterId = chA.Id, EpisodeNumber = 2, Title = "別操作対象の二話", BodyText = "　二話テキスト" };
        repo.SaveEpisode(novelA, epA1);
        repo.SaveEpisode(novelA, epA2);

        var chB = new NovelChapter { Order = 0, Title = "第一章" };
        var novelB = new NovelProject { Title = "別の作品B", Chapters = [chB] };
        repo.SaveNovel(novelB, []);
        var epB1 = new NovelEpisode { NovelId = novelB.Id, ChapterId = chB.Id, EpisodeNumber = 1, Title = "Bの一話", BodyText = "　B本文" };
        repo.SaveEpisode(novelB, epB1);

        var vm = new MainViewModel(paths);
        var novelAVm = vm.Novels.First(n => n.Id == novelA.Id);
        var novelBVm = vm.Novels.First(n => n.Id == novelB.Id);
        vm.SelectedNovel = novelAVm;
        var epA1Vm = vm.CurrentEpisodes.First(e => e.Id == epA1.Id);
        var epA2Vm = vm.CurrentEpisodes.First(e => e.Id == epA2.Id);
        vm.SelectedEpisode = epA1Vm;

        // IsEditingCurrent highlights epA1 exclusively
        var epA1Node = FindEpisodeNode(vm.ExplorerTreeRoots, epA1.Id);
        var epA2Node = FindEpisodeNode(vm.ExplorerTreeRoots, epA2.Id);
        Assert.True(epA1Node.IsEditingCurrent);
        Assert.False(epA2Node.IsEditingCurrent);

        // Duplicate epA2 (NOT the editing story) -> editing story stays epA1!
        vm.DuplicateEpisode(epA2Vm);
        Assert.Equal(epA1.Id, vm.SelectedEpisode?.Id);
        Assert.Equal(3, vm.CurrentEpisodes.Count);
        Assert.True(FindEpisodeNode(vm.ExplorerTreeRoots, epA1.Id).IsEditingCurrent);

        // Delete epA2 (NOT the editing story) -> editing story stays epA1!
        vm.DeleteEpisode(epA2Vm, skipConfirmation: true);
        Assert.Equal(epA1.Id, vm.SelectedEpisode?.Id);
        Assert.Equal(2, vm.CurrentEpisodes.Count);
        Assert.True(FindEpisodeNode(vm.ExplorerTreeRoots, epA1.Id).IsEditingCurrent);

        // Add chapter to novelB (NOT the editing novel) -> editing novel & story stay novelA / epA1!
        vm.AddChapterToNovel(novelBVm);
        Assert.Equal(novelA.Id, vm.SelectedNovel?.Id);
        Assert.Equal(epA1.Id, vm.SelectedEpisode?.Id);
        Assert.Equal(2, novelBVm.Model.Chapters.Count);

        // Delete novelB (NOT the editing novel) -> editing novel & story stay novelA / epA1!
        vm.DeleteNovel(novelBVm, skipConfirmation: true);
        Assert.Equal(novelA.Id, vm.SelectedNovel?.Id);
        Assert.Equal(epA1.Id, vm.SelectedEpisode?.Id);
        Assert.True(FindEpisodeNode(vm.ExplorerTreeRoots, epA1.Id).IsEditingCurrent);
    }

    [Fact]
    public void AddEpisodeToNodeCommand_FromEpisodeNode_CreatesInSameChapterUncategorizedOrStandalone()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);

        var ch1 = new NovelChapter { Order = 0, ChapterNumber = 1, Title = "第一章" };
        var ch2 = new NovelChapter { Order = 1, ChapterNumber = 2, Title = "第二章" };
        var novel = new NovelProject { Title = "新規話追加テスト", Chapters = [ch1, ch2] };
        repo.SaveNovel(novel, []);

        var epCh1 = new NovelEpisode { NovelId = novel.Id, ChapterId = ch1.Id, EpisodeNumber = 1, Title = "1話", BodyText = "本文1" };
        var epCh2 = new NovelEpisode { NovelId = novel.Id, ChapterId = ch2.Id, EpisodeNumber = 2, Title = "2話", BodyText = "本文2" };
        var epUncat = new NovelEpisode { NovelId = novel.Id, ChapterId = string.Empty, EpisodeNumber = 3, Title = "未分類話", BodyText = "本文3" };
        var epStandalone = new NovelEpisode { NovelId = string.Empty, ChapterId = string.Empty, EpisodeNumber = 1, Title = "未所属話", BodyText = "独立本文" };
        repo.SaveEpisode(novel, epCh1);
        repo.SaveEpisode(novel, epCh2);
        repo.SaveEpisode(novel, epUncat);
        repo.SaveEpisode(null, epStandalone);

        var vm = new MainViewModel(paths);

        // 1. Trigger AddEpisodeToNodeCommand on episode in Chapter 2 (while Chapter 1 episode is selected)
        var ch2EpNode = FindEpisodeNode(vm.ExplorerTreeRoots, epCh2.Id);
        vm.AddEpisodeToNodeCommand.Execute(ch2EpNode);
        Assert.NotNull(vm.SelectedEpisode);
        Assert.Equal(novel.Id, vm.SelectedEpisode!.Model.NovelId);
        Assert.Equal(ch2.Id, vm.SelectedEpisode.Model.ChapterId);
        Assert.NotEqual(epCh2.Id, vm.SelectedEpisode.Id);

        // 2. Trigger AddEpisodeToNodeCommand on uncategorized episode -> creates new uncategorized episode in same novel
        var uncatEpNode = FindEpisodeNode(vm.ExplorerTreeRoots, epUncat.Id);
        vm.AddEpisodeToNodeCommand.Execute(uncatEpNode);
        Assert.NotNull(vm.SelectedEpisode);
        Assert.Equal(novel.Id, vm.SelectedEpisode!.Model.NovelId);
        Assert.Equal(string.Empty, vm.SelectedEpisode.Model.ChapterId);
        Assert.NotEqual(epUncat.Id, vm.SelectedEpisode.Id);

        // 3. Trigger AddEpisodeToNodeCommand on standalone episode -> creates new standalone episode
        var standaloneEpNode = FindEpisodeNode(vm.ExplorerTreeRoots, epStandalone.Id);
        vm.AddEpisodeToNodeCommand.Execute(standaloneEpNode);
        Assert.NotNull(vm.SelectedEpisode);
        Assert.True(vm.SelectedEpisode!.Model.IsStandalone);
        Assert.NotEqual(epStandalone.Id, vm.SelectedEpisode.Id);
    }

    private static ExplorerTreeNodeViewModel FindEpisodeNode(IEnumerable<ExplorerTreeNodeViewModel> nodes, string episodeId)
    {
        foreach (var n in nodes)
        {
            if (n.Kind == ExplorerNodeKind.Episode && n.Episode?.Id == episodeId)
            {
                return n;
            }
            foreach (var child in n.Children)
            {
                var found = TryFindEpisodeNode(child, episodeId);
                if (found is not null) return found;
            }
        }
        throw new InvalidOperationException($"Episode node not found: {episodeId}");
    }

    private static ExplorerTreeNodeViewModel? TryFindEpisodeNode(ExplorerTreeNodeViewModel node, string episodeId)
    {
        if (node.Kind == ExplorerNodeKind.Episode && node.Episode?.Id == episodeId) return node;
        foreach (var child in node.Children)
        {
            var found = TryFindEpisodeNode(child, episodeId);
            if (found is not null) return found;
        }
        return null;
    }

    private sealed class FakeAiService : INovelAiService
    {
        public Task<EpisodeDraftResult> DraftEpisodeAsync(EpisodeDraftRequest request, AppSettings settings, CancellationToken ct = default) =>
            Task.FromResult(new EpisodeDraftResult { Title = request.EpisodeTitleHint, BodyText = "　AI執筆本文。" });

        public Task<EpisodeContinueResult> ContinueEpisodeAsync(EpisodeContinueRequest request, AppSettings settings, CancellationToken ct = default) =>
            Task.FromResult(new EpisodeContinueResult { ContinuationText = "　続きの文章。" });

        public Task<EpisodeRevisionResult> ReviseEpisodeAsync(EpisodeRevisionRequest request, AppSettings settings, CancellationToken ct = default) =>
            Task.FromResult(new EpisodeRevisionResult { Title = request.Episode.Title, RevisedText = request.Episode.BodyText + "\n　AIリライト済み。", ChangeNotes = "ok" });

        public Task<ConsultationResult> ConsultStoryAsync(ConsultationRequest request, AppSettings settings, CancellationToken ct = default) =>
            Task.FromResult(new ConsultationResult { Reply = "相談への返答です。" });

        public Task<EpisodeAnalysisResult> AnalyzeEpisodeAndExtractSettingsAsync(NovelProject novel, NovelEpisode episode, AppSettings settings, CancellationToken ct = default) =>
            Task.FromResult(new EpisodeAnalysisResult { Summary = "要約", KeyEventsAndChanges = "変化" });

        public Task<ConsistencyCheckResult> CheckConsistencyAsync(NovelProject novel, IReadOnlyList<NovelEpisode> targetEpisodes, AppSettings settings, CancellationToken ct = default) =>
            Task.FromResult(new ConsistencyCheckResult { Summary = "矛盾なし" });

        public Task<RedundancyCheckResult> CheckRedundancyAsync(RedundancyCheckRequest request, AppSettings settings, CancellationToken ct = default) =>
            Task.FromResult(new RedundancyCheckResult { Summary = "冗長箇所なし", CheckedBodySnapshot = request.CurrentEpisode.BodyText });

        public Task<IllustrationProposalResult> ProposeIllustrationsAsync(NovelProject novel, NovelEpisode episode, IReadOnlyList<ReferenceAsset> availableAssets, AppSettings settings, CancellationToken ct = default) =>
            Task.FromResult(new IllustrationProposalResult());
    }

    private sealed class FakeImageService : INanoBananaImageService
    {
        public Task<IllustrationGenerationResult> GenerateAsync(IllustrationGenerationRequest request, AppSettings settings, CancellationToken ct = default)
        {
            var imagesDir = Path.Combine(request.EpisodeFolderAbsolutePath, "images");
            Directory.CreateDirectory(imagesDir);
            var rel = $"images/{request.Slot.Id}_v1.png";
            File.WriteAllBytes(Path.Combine(request.EpisodeFolderAbsolutePath, rel), [137, 80, 78, 71, 0, 0, 0, 1]);
            return Task.FromResult(new IllustrationGenerationResult
            {
                Success = true,
                RelativeImagePath = rel,
                SourceLabel = "FakeNanoBanana"
            });
        }
    }
}
