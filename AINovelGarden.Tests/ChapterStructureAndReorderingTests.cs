using System.IO;
using System.Text;
using AINovelGarden.Models;
using AINovelGarden.Services;
using AINovelGarden.ViewModels;
using Xunit;

namespace AINovelGarden.Tests;

public sealed class ChapterStructureAndReorderingTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"AINovelGardenStructTests_{Guid.NewGuid():N}");

    public ChapterStructureAndReorderingTests()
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
            // Ignore cleanup issues
        }
    }

    [Fact]
    public async Task DragDropReordering_KeepsNumbersIndependent_PersistsOrder_AndReflectsInAiAndExport()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);

        var ch1 = new NovelChapter { Order = 0, ChapterNumber = 1, Title = "第一章・出発" };
        var ch2 = new NovelChapter { Order = 1, ChapterNumber = 2, Title = "第二章・迷宮" };
        var ch3 = new NovelChapter { Order = 2, ChapterNumber = 3, Title = "第三章・帰還" };
        var novel = new NovelProject { Title = "構成順テスト作品", Chapters = [ch1, ch2, ch3] };
        repo.SaveNovel(novel, []);

        var ep1 = new NovelEpisode
        {
            NovelId = novel.Id, ChapterId = ch1.Id, EpisodeNumber = 1, SortOrder = 0,
            Title = "一話目", Summary = "一話要約", BodyText = "　MARKER_EP1",
            Illustrations = [new IllustrationSlot { Id = "ill-1", Title = "挿絵1", SelectedImageRelativePath = "images/ill-1_v1.png" }]
        };
        var ep2 = new NovelEpisode
        {
            NovelId = novel.Id, ChapterId = ch1.Id, EpisodeNumber = 2, SortOrder = 1,
            Title = "二話目", Summary = "二話要約", BodyText = "　MARKER_EP2"
        };
        var ep3 = new NovelEpisode
        {
            NovelId = novel.Id, ChapterId = ch1.Id, EpisodeNumber = 3, SortOrder = 2,
            Title = "三話目", Summary = "三話要約", BodyText = "　MARKER_EP3"
        };
        var ep4 = new NovelEpisode
        {
            NovelId = novel.Id, ChapterId = ch2.Id, EpisodeNumber = 4, SortOrder = 0,
            Title = "四話目", Summary = "四話要約", BodyText = "　MARKER_EP4"
        };
        repo.SaveEpisode(novel, ep1);
        repo.SaveEpisode(novel, ep2);
        repo.SaveEpisode(novel, ep3);
        repo.SaveEpisode(novel, ep4);

        var imgPath = paths.ResolveEpisodeRelativePath(novel.FolderName, ep1.FolderName, "images/ill-1_v1.png");
        File.WriteAllBytes(imgPath, [137, 80, 78, 71, 1, 2, 3, 4]);

        var capturingAi = new CapturingAiService();
        var vm = new MainViewModel(paths, aiService: capturingAi);
        var novelVm = vm.Novels.First(n => n.Id == novel.Id);

        // 1. Drag ch3 before ch1 -> order becomes [ch3, ch1, ch2], ChapterNumbers STAY [3, 1, 2]!
        var novelNode = vm.ExplorerTreeRoots[0];
        var ch1Node = novelNode.Children.First(c => c.Chapter?.Id == ch1.Id);
        var ch3Node = novelNode.Children.First(c => c.Chapter?.Id == ch3.Id);
        Assert.True(vm.CanDropTreeNode(ch3Node, ch1Node, ExplorerDropPosition.InsertBefore));
        vm.DropTreeNode(ch3Node, ch1Node, ExplorerDropPosition.InsertBefore);

        var chaptersAfterDrag = vm.ExplorerTreeRoots[0].Children.Where(c => c.Kind == ExplorerNodeKind.Chapter).ToList();
        Assert.Equal([ch3.Id, ch1.Id, ch2.Id], chaptersAfterDrag.Select(c => c.Chapter!.Id).ToArray());
        Assert.Equal([3, 1, 2], chaptersAfterDrag.Select(c => c.Chapter!.ChapterNumber).ToArray());

        // 2. Drag ep3 before ep1 inside ch1 -> order becomes [ep3, ep1, ep2], EpisodeNumbers STAY [3, 1, 2]!
        ch1Node = vm.ExplorerTreeRoots[0].Children.First(c => c.Chapter?.Id == ch1.Id);
        var ep1Node = ch1Node.Children.First(e => e.Episode?.Id == ep1.Id);
        var ep3Node = ch1Node.Children.First(e => e.Episode?.Id == ep3.Id);
        Assert.True(vm.CanDropTreeNode(ep3Node, ep1Node, ExplorerDropPosition.InsertBefore));
        vm.DropTreeNode(ep3Node, ep1Node, ExplorerDropPosition.InsertBefore);

        ch1Node = vm.ExplorerTreeRoots[0].Children.First(c => c.Chapter?.Id == ch1.Id);
        Assert.Equal([ep3.Id, ep1.Id, ep2.Id], ch1Node.Children.Select(e => e.Episode!.Id).ToArray());
        Assert.Equal([3, 1, 2], ch1Node.Children.Select(e => e.Episode!.EpisodeNumber).ToArray());

        // 3. Reload from disk -> persisted tree order is restored!
        var vmReloaded = new MainViewModel(paths, aiService: capturingAi);
        var reloadedNovelNode = vmReloaded.ExplorerTreeRoots[0];
        Assert.Equal([ch3.Id, ch1.Id, ch2.Id], reloadedNovelNode.Children.Select(c => c.Chapter!.Id).ToArray());
        var reloadedCh1 = reloadedNovelNode.Children.First(c => c.Chapter?.Id == ch1.Id);
        Assert.Equal([ep3.Id, ep1.Id, ep2.Id], reloadedCh1.Children.Select(e => e.Episode!.Id).ToArray());
        Assert.Equal([3, 1, 2], reloadedCh1.Children.Select(e => e.Episode!.EpisodeNumber).ToArray());

        // 4. Full-novel export follows official tree order: ep3 -> ep1 -> ep2 -> ep4!
        vmReloaded.ExportFullNovel = true;
        vmReloaded.ExportPlainTextCommand.Execute(null);
        var exportedTxt = File.ReadAllText(Directory.GetFiles(vmReloaded.LastExportDirectory, "*.txt").Single(), Encoding.UTF8);
        var idx3 = exportedTxt.IndexOf("MARKER_EP3", StringComparison.Ordinal);
        var idx1 = exportedTxt.IndexOf("MARKER_EP1", StringComparison.Ordinal);
        var idx2 = exportedTxt.IndexOf("MARKER_EP2", StringComparison.Ordinal);
        var idx4 = exportedTxt.IndexOf("MARKER_EP4", StringComparison.Ordinal);
        Assert.True(idx3 >= 0 && idx3 < idx1 && idx1 < idx2 && idx2 < idx4,
            $"Export order did not match tree order: ep3={idx3}, ep1={idx1}, ep2={idx2}, ep4={idx4}");

        // 5. AI continuation on ep2 receives [ep3, ep1] as PreviousEpisodes in exact tree order!
        vmReloaded.SelectedEpisode = vmReloaded.CurrentEpisodes.First(e => e.Id == ep2.Id);
        vmReloaded.ContinueEpisodeCommand.Execute(null);
        await Task.Delay(100);
        Assert.NotNull(capturingAi.LastContinuePreviousIds);
        Assert.Equal([ep3.Id, ep1.Id], capturingAi.LastContinuePreviousIds!);

        // 6. Illustration image & episode ID remain intact after reordering
        Assert.True(File.Exists(imgPath));
    }

    [Fact]
    public void RenumberAndRestoreByNumber_RespectScope_PreserveStableTies_AndNeverAlterIdsOrBody()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);

        // Chapters with duplicate ChapterNumbers: [3, 2(A), 2(B), 1]
        var ch3 = new NovelChapter { Order = 0, ChapterNumber = 3, Title = "章3" };
        var ch2A = new NovelChapter { Order = 1, ChapterNumber = 2, Title = "章2A" };
        var ch2B = new NovelChapter { Order = 2, ChapterNumber = 2, Title = "章2B" };
        var ch1 = new NovelChapter { Order = 3, ChapterNumber = 1, Title = "章1" };
        var novel = new NovelProject { Title = "番号操作テスト", Chapters = [ch3, ch2A, ch2B, ch1] };
        repo.SaveNovel(novel, []);

        // Episodes inside ch3 with duplicate EpisodeNumbers: [3, 2(A), 2(B), 1]
        var e3 = new NovelEpisode { NovelId = novel.Id, ChapterId = ch3.Id, EpisodeNumber = 3, SortOrder = 0, Title = "E3", BodyText = "　Body-E3" };
        var e2A = new NovelEpisode { NovelId = novel.Id, ChapterId = ch3.Id, EpisodeNumber = 2, SortOrder = 1, Title = "E2A", BodyText = "　Body-E2A" };
        var e2B = new NovelEpisode { NovelId = novel.Id, ChapterId = ch3.Id, EpisodeNumber = 2, SortOrder = 2, Title = "E2B", BodyText = "　Body-E2B" };
        var e1 = new NovelEpisode { NovelId = novel.Id, ChapterId = ch3.Id, EpisodeNumber = 1, SortOrder = 3, Title = "E1", BodyText = "　Body-E1" };
        // Episode inside ch1 (must remain untouched by ch3-scoped operations)
        var eOther = new NovelEpisode { NovelId = novel.Id, ChapterId = ch1.Id, EpisodeNumber = 99, SortOrder = 0, Title = "Other", BodyText = "　Body-Other" };
        foreach (var ep in new[] { e3, e2A, e2B, e1, eOther }) repo.SaveEpisode(novel, ep);

        var vm = new MainViewModel(paths);
        var novelVm = vm.Novels.First(n => n.Id == novel.Id);

        // 1. Restore episodes by number inside ch3 -> [e1, e2A, e2B, e3], preserving relative tie order e2A before e2B, WITHOUT changing numbers!
        vm.RestoreEpisodesByNumberOrderInChapter(novelVm, ch3.Id);
        var ch3Node = vm.ExplorerTreeRoots[0].Children.First(c => c.Chapter?.Id == ch3.Id);
        Assert.Equal([e1.Id, e2A.Id, e2B.Id, e3.Id], ch3Node.Children.Select(e => e.Episode!.Id).ToArray());
        Assert.Equal([1, 2, 2, 3], ch3Node.Children.Select(e => e.Episode!.EpisodeNumber).ToArray());

        // 2. Renumber episodes inside ch3 ONLY -> [1, 2, 3, 4], while ch1's eOther stays 99!
        vm.RenumberEpisodesInChapter(novelVm, ch3.Id);
        ch3Node = vm.ExplorerTreeRoots[0].Children.First(c => c.Chapter?.Id == ch3.Id);
        Assert.Equal([1, 2, 3, 4], ch3Node.Children.Select(e => e.Episode!.EpisodeNumber).ToArray());
        var ch1Node = vm.ExplorerTreeRoots[0].Children.First(c => c.Chapter?.Id == ch1.Id);
        Assert.Equal(99, ch1Node.Children.Single().Episode!.EpisodeNumber);

        // 3. Restore chapters by number -> [ch1, ch2A, ch2B, ch3], preserving relative tie order ch2A before ch2B, WITHOUT changing numbers!
        vm.RestoreChaptersByNumberOrder(novelVm);
        var restoredChapters = vm.ExplorerTreeRoots[0].Children.Where(c => c.Kind == ExplorerNodeKind.Chapter).ToList();
        Assert.Equal([ch1.Id, ch2A.Id, ch2B.Id, ch3.Id], restoredChapters.Select(c => c.Chapter!.Id).ToArray());
        Assert.Equal([1, 2, 2, 3], restoredChapters.Select(c => c.Chapter!.ChapterNumber).ToArray());

        // 4. Renumber chapters in novel -> [1, 2, 3, 4] matching current tree order [ch1, ch2A, ch2B, ch3]
        vm.RenumberChapters(novelVm);
        restoredChapters = vm.ExplorerTreeRoots[0].Children.Where(c => c.Kind == ExplorerNodeKind.Chapter).ToList();
        Assert.Equal([1, 2, 3, 4], restoredChapters.Select(c => c.Chapter!.ChapterNumber).ToArray());

        // 5. Renumber episodes across entire novel -> eOther (in ch1, first in tree) becomes 1, then ch3's 4 episodes become 2..5!
        vm.RenumberEpisodesInNovel(novelVm);
        var reloadedCh1 = vm.ExplorerTreeRoots[0].Children.First(c => c.Chapter?.Id == ch1.Id);
        var reloadedCh3 = vm.ExplorerTreeRoots[0].Children.First(c => c.Chapter?.Id == ch3.Id);
        Assert.Equal(1, reloadedCh1.Children.Single().Episode!.EpisodeNumber);
        Assert.Equal([2, 3, 4, 5], reloadedCh3.Children.Select(e => e.Episode!.EpisodeNumber).ToArray());

        // 6. Verify all IDs and body.txt contents on disk were completely preserved (even for unloaded episodes)
        var diskEpisodes = repo.LoadEpisodesForNovel(novelVm.Model, readOnly: true, loadBodies: true);
        Assert.Equal("　Body-E2A", diskEpisodes.Single(e => e.Id == e2A.Id).BodyText);
        Assert.Equal("　Body-E2B", diskEpisodes.Single(e => e.Id == e2B.Id).BodyText);
        Assert.Equal("　Body-Other", diskEpisodes.Single(e => e.Id == eOther.Id).BodyText);
    }

    [Fact]
    public void RenameOperations_UpdateTitleAndPersistWithoutChangingIdsOrSwitchingEditingStory()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);

        var ch1 = new NovelChapter { Order = 0, ChapterNumber = 1, Title = "旧章名" };
        var novel = new NovelProject { Title = "旧作品名", Chapters = [ch1] };
        repo.SaveNovel(novel, []);

        var ep1 = new NovelEpisode { NovelId = novel.Id, ChapterId = ch1.Id, EpisodeNumber = 1, Title = "編集中話", BodyText = "　本文1" };
        var ep2 = new NovelEpisode { NovelId = novel.Id, ChapterId = ch1.Id, EpisodeNumber = 2, Title = "旧二話名", BodyText = "　本文2" };
        repo.SaveEpisode(novel, ep1);
        repo.SaveEpisode(novel, ep2);

        var vm = new MainViewModel(paths);
        var novelVm = vm.Novels.Single();
        var ep1Vm = vm.CurrentEpisodes.Single(e => e.Id == ep1.Id);
        var ep2Vm = vm.CurrentEpisodes.Single(e => e.Id == ep2.Id);
        vm.SelectedEpisode = ep1Vm;

        // Rename novel, chapter, and NON-selected episode ep2
        vm.RenameNovel(novelVm, "新作品名");
        vm.RenameChapter(novelVm, vm.CurrentChapters.Single(), "新章名");
        vm.RenameEpisode(ep2Vm, "新二話名");

        // Editing story must remain ep1!
        Assert.Equal(ep1.Id, vm.SelectedEpisode?.Id);
        Assert.Equal("新作品名", vm.NovelTitle);

        // Reload from disk and verify persistence + untouched IDs & bodies
        var reloadedNovel = repo.LoadAllNovels().Single();
        Assert.Equal(novel.Id, reloadedNovel.Id);
        Assert.Equal("新作品名", reloadedNovel.Title);
        Assert.Equal(ch1.Id, reloadedNovel.Chapters.Single().Id);
        Assert.Equal("新章名", reloadedNovel.Chapters.Single().Title);

        var reloadedEps = repo.LoadEpisodesForNovel(reloadedNovel, loadBodies: true);
        var reloadedEp2 = reloadedEps.Single(e => e.Id == ep2.Id);
        Assert.Equal("新二話名", reloadedEp2.Title);
        Assert.Equal("　本文2", reloadedEp2.BodyText);
    }

    [Fact]
    public void RenumberChapters_VisiblyUpdatesBothDefaultBareTitlesAndCustomTitlesInTree()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);

        var ch1 = new NovelChapter { Order = 0, ChapterNumber = 1, Title = "第一章" };
        var ch2 = new NovelChapter { Order = 1, ChapterNumber = 2, Title = "第2章" };
        var ch3 = new NovelChapter { Order = 2, ChapterNumber = 3, Title = "迷宮編" };
        var novel = new NovelProject { Title = "章番号表示テスト", Chapters = [ch1, ch2, ch3] };
        repo.SaveNovel(novel, []);

        var vm = new MainViewModel(paths);
        var novelVm = vm.Novels.Single();

        // Drag ch3 ("迷宮編", #3) before ch1 ("第一章", #1), and ch2 ("第2章", #2) after ch3 -> [ch3, ch2, ch1]
        vm.ReorderChapterByDrop(novelVm, ch3.Id, ch1.Id, insertAfter: false);
        vm.ReorderChapterByDrop(novelVm, ch2.Id, ch3.Id, insertAfter: true);

        var beforeNodes = vm.ExplorerTreeRoots[0].Children.Where(c => c.Kind == ExplorerNodeKind.Chapter).ToList();
        Assert.Equal("第3章 迷宮編", beforeNodes[0].DisplayTitle);
        Assert.Equal("第2章", beforeNodes[1].DisplayTitle);

        // Renumber chapters -> [ch3 -> #1, ch2 -> #2, ch1 -> #3]
        vm.RenumberChapters(novelVm);

        var afterNodes = vm.ExplorerTreeRoots[0].Children.Where(c => c.Kind == ExplorerNodeKind.Chapter).ToList();
        Assert.Equal([1, 2, 3], afterNodes.Select(c => c.Chapter!.ChapterNumber).ToArray());
        Assert.Equal("第1章 迷宮編", afterNodes[0].DisplayTitle);
        Assert.Equal("第2章", afterNodes[1].DisplayTitle);
        Assert.Equal("第3章", afterNodes[2].DisplayTitle);
    }

    [Fact]
    public void SelectingEpisodeAndNullComboPushback_NeverEjectsEpisodeFromChapter_AndRenameCanClearToUnset()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);

        var ch1 = new NovelChapter { Order = 0, ChapterNumber = 1, Title = "出発編" };
        var ch2 = new NovelChapter { Order = 1, ChapterNumber = 2, Title = "迷宮編" };
        var novel = new NovelProject { Title = "作品テスト", Chapters = [ch1, ch2] };
        repo.SaveNovel(novel, []);

        var ep1 = new NovelEpisode { NovelId = novel.Id, ChapterId = ch1.Id, EpisodeNumber = 1, Title = "一話", BodyText = "　本文1" };
        var ep2 = new NovelEpisode { NovelId = novel.Id, ChapterId = ch2.Id, EpisodeNumber = 2, Title = "二話", BodyText = "　本文2" };
        repo.SaveEpisode(novel, ep1);
        repo.SaveEpisode(novel, ep2);

        var vm = new MainViewModel(paths);

        // Simulate clicking ep2 then ep1 in tree, plus WPF ComboBox pushing null on ItemsSource rebuild
        var ch2EpNode = vm.ExplorerTreeRoots[0].Children.First(c => c.Chapter?.Id == ch2.Id).Children.Single();
        vm.SelectedTreeNode = ch2EpNode;
        vm.EpisodeChapterId = null; // Must be ignored (never turns into "" / 未分類!)
        Assert.Equal(ch2.Id, vm.SelectedEpisode?.ChapterId);
        Assert.Equal(ch2.Id, vm.EpisodeChapterId);
        Assert.False(vm.IsCurrentEpisodeDirty);

        var ch1EpNode = vm.ExplorerTreeRoots[0].Children.First(c => c.Chapter?.Id == ch1.Id).Children.Single();
        vm.SelectedTreeNode = ch1EpNode;
        Assert.Equal(ch1.Id, vm.SelectedEpisode?.ChapterId);
        Assert.DoesNotContain(vm.ExplorerTreeRoots[0].Children, c => c.Kind == ExplorerNodeKind.UncategorizedGroup);

        // Rename to empty string (未設定) works for Novel, Chapter, and Episode
        var novelVm = vm.Novels.Single();
        vm.RenameNovel(novelVm, string.Empty);
        vm.RenameChapter(novelVm, vm.CurrentChapters.First(c => c.Id == ch1.Id), string.Empty);
        vm.RenameEpisode(vm.CurrentEpisodes.First(e => e.Id == ep1.Id), string.Empty);

        Assert.Equal("(無題の作品)", novelVm.DisplayTitle);
        Assert.Equal("第1章", vm.ExplorerTreeRoots[0].Children.First(c => c.Chapter?.Id == ch1.Id).DisplayTitle);
        Assert.Equal("第1話（無題）", vm.ExplorerTreeRoots[0].Children.First(c => c.Chapter?.Id == ch1.Id).Children.Single().DisplayTitle);
    }

    [Fact]
    public void NovelDragReorder_PersistsOrder_TreeClickReturnsFromBible_AndRestoresLastWorkedStoryWithAutoExpand()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);

        var chA1 = new NovelChapter { Order = 0, ChapterNumber = 1, Title = "第一章" };
        var chA2 = new NovelChapter { Order = 1, ChapterNumber = 2, Title = "第二章" };
        var novelA = new NovelProject { Title = "作品A", Chapters = [chA1, chA2] };
        repo.SaveNovel(novelA, []);
        var epA1 = new NovelEpisode { NovelId = novelA.Id, ChapterId = chA1.Id, EpisodeNumber = 1, SortOrder = 0, Title = "A1-1", BodyText = "　A1-1" };
        var epA2 = new NovelEpisode { NovelId = novelA.Id, ChapterId = chA1.Id, EpisodeNumber = 2, SortOrder = 1, Title = "A1-2", BodyText = "　A1-2" };
        var epA3 = new NovelEpisode { NovelId = novelA.Id, ChapterId = chA2.Id, EpisodeNumber = 3, SortOrder = 0, Title = "A2-1", BodyText = "　A2-1" };
        var epA4 = new NovelEpisode { NovelId = novelA.Id, ChapterId = chA2.Id, EpisodeNumber = 4, SortOrder = 1, Title = "A2-2", BodyText = "　A2-2" };
        foreach (var ep in new[] { epA1, epA2, epA3, epA4 }) repo.SaveEpisode(novelA, ep);

        var chB1 = new NovelChapter { Order = 0, ChapterNumber = 1, Title = "第一章" };
        var novelB = new NovelProject { Title = "作品B", Chapters = [chB1] };
        repo.SaveNovel(novelB, []);
        var epB1 = new NovelEpisode { NovelId = novelB.Id, ChapterId = chB1.Id, EpisodeNumber = 1, SortOrder = 0, Title = "B1", BodyText = "　B1" };
        repo.SaveEpisode(novelB, epB1);

        var chC1 = new NovelChapter { Order = 0, ChapterNumber = 1, Title = "第一章" };
        var novelC = new NovelProject { Title = "作品C", Chapters = [chC1] };
        repo.SaveNovel(novelC, []);
        var epC1 = new NovelEpisode { NovelId = novelC.Id, ChapterId = chC1.Id, EpisodeNumber = 1, SortOrder = 0, Title = "C1", BodyText = "　C1" };
        repo.SaveEpisode(novelC, epC1);

        var vm = new MainViewModel(paths);

        // 1. Drag Novel C before Novel A -> custom novel display order persists across reload!
        var novelANode = vm.ExplorerTreeRoots.First(r => r.Novel?.Id == novelA.Id);
        var novelCNode = vm.ExplorerTreeRoots.First(r => r.Novel?.Id == novelC.Id);
        Assert.True(vm.CanDropTreeNode(novelCNode, novelANode, ExplorerDropPosition.InsertBefore));
        vm.DropTreeNode(novelCNode, novelANode, ExplorerDropPosition.InsertBefore);

        var expectedNovelIds = vm.ExplorerTreeRoots
            .Where(r => r.Kind == ExplorerNodeKind.Novel)
            .Select(r => r.Novel!.Id)
            .ToArray();
        Assert.True(Array.IndexOf(expectedNovelIds, novelC.Id) < Array.IndexOf(expectedNovelIds, novelA.Id));

        // 2. Work on epA4 (in Ch2), then epA2 (in Ch1), then switch to Novel B
        var epA4Node = vm.ExplorerTreeRoots.First(r => r.Novel?.Id == novelA.Id)
            .Children.First(c => c.Chapter?.Id == chA2.Id)
            .Children.First(e => e.Episode?.Id == epA4.Id);
        vm.ActivateTreeNode(epA4Node);
        Assert.Equal(epA4.Id, vm.SelectedEpisode?.Id);

        var epA2Node = vm.ExplorerTreeRoots.First(r => r.Novel?.Id == novelA.Id)
            .Children.First(c => c.Chapter?.Id == chA1.Id)
            .Children.First(e => e.Episode?.Id == epA2.Id);
        vm.ActivateTreeNode(epA2Node);
        Assert.Equal(epA2.Id, vm.SelectedEpisode?.Id);

        var novelBNode = vm.ExplorerTreeRoots.First(r => r.Novel?.Id == novelB.Id);
        vm.ActivateTreeNode(novelBNode);
        Assert.Equal(novelB.Id, vm.SelectedNovel?.Id);
        Assert.Null(vm.SelectedEpisode); // Clicking a novel does NOT auto-open an episode
        Assert.Equal("Consultation", vm.ActiveTab); // Opens remembered novel-scope tab

        // 3. Switch to Story Bible (updates remembered novel-scope tab to "Bible"),
        //    collapse Novel A and its chapters, then click Novel A ->
        //    - Opens Novel A in remembered novel-scope tab ("Bible")
        //    - Does NOT auto-select an episode or expand collapsed Novel A!
        vm.ActiveTab = "Bible";
        Assert.True(vm.IsBibleActive);

        novelANode = vm.ExplorerTreeRoots.First(r => r.Novel?.Id == novelA.Id);
        var chA1Node = novelANode.Children.First(c => c.Chapter?.Id == chA1.Id);
        var chA2Node = novelANode.Children.First(c => c.Chapter?.Id == chA2.Id);
        chA1Node.IsExpanded = false;
        chA2Node.IsExpanded = false;
        novelANode.IsExpanded = false;

        vm.ActivateTreeNode(novelANode);
        Assert.Equal(novelA.Id, vm.SelectedNovel?.Id);
        Assert.Equal("Bible", vm.ActiveTab);
        Assert.Null(vm.SelectedEpisode);
        Assert.False(novelANode.IsExpanded);

        // Manually clicking an episode-scope tab ("Writing") restores epA2 (last worked in Novel A, NOT epA1!)
        vm.ActiveTab = "Writing";
        Assert.Equal(epA2.Id, vm.SelectedEpisode?.Id);
        Assert.True(novelANode.IsExpanded);
        Assert.True(chA1Node.IsExpanded);

        // 4. Click collapsed Ch2 -> switches to novel-scope tab WITHOUT auto-selecting an episode!
        chA2Node.IsExpanded = false;
        vm.ActivateTreeNode(chA2Node);
        Assert.Equal("Bible", vm.ActiveTab);
        Assert.Null(vm.SelectedEpisode);
        Assert.False(chA2Node.IsExpanded);

        // 5. Persist & reload -> custom novel display order, scope-tab memory & last-worked story memory all survive restart!
        vm.SyncTreeStateToSettings();
        repo.SaveSettings(vm.Settings);

        var vmReloaded = new MainViewModel(paths);
        var reloadedNovelIds = vmReloaded.ExplorerTreeRoots
            .Where(r => r.Kind == ExplorerNodeKind.Novel)
            .Select(r => r.Novel!.Id)
            .ToArray();
        Assert.Equal(expectedNovelIds, reloadedNovelIds);
        Assert.Equal("Bible", vmReloaded.LastNovelScopeTab);
        Assert.Equal("Writing", vmReloaded.LastEpisodeScopeTab);

        var reloadedNovelANode = vmReloaded.ExplorerTreeRoots.First(r => r.Novel?.Id == novelA.Id);
        vmReloaded.ActivateTreeNode(reloadedNovelANode);
        Assert.Equal("Bible", vmReloaded.ActiveTab);
        Assert.Null(vmReloaded.SelectedEpisode);

        // Manually switching to Writing restores epA2 from persisted LastEpisodeIdByNovel!
        vmReloaded.ActiveTab = "Writing";
        Assert.Equal(epA2.Id, vmReloaded.SelectedEpisode?.Id);
    }

    [Fact]
    public void StoryBibleDragReorder_ReordersAllAddableSections_PersistsOrderAndReflectsInMarkdownAndAi()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);

        var ch1 = new NovelChapter { Order = 0, ChapterNumber = 1, Title = "第一章" };
        var novel = new NovelProject
        {
            Title = "設定資料並べ替え作品",
            Chapters = [ch1],
            Bible = new StoryBible
            {
                Characters =
                [
                    new CharacterProfile { Name = "キャラA", Role = "主人公" },
                    new CharacterProfile { Name = "キャラB", Role = "相棒" },
                    new CharacterProfile { Name = "キャラC", Role = "宿敵" }
                ],
                Relationships =
                [
                    new CharacterRelationship { FromCharacterName = "キャラA", ToCharacterName = "キャラB", RelationType = "相棒" },
                    new CharacterRelationship { FromCharacterName = "キャラA", ToCharacterName = "キャラC", RelationType = "宿敵" },
                    new CharacterRelationship { FromCharacterName = "キャラB", ToCharacterName = "キャラC", RelationType = "元同門" }
                ],
                LoreEntries =
                [
                    new LoreEntry { Name = "固有設定1", Category = LoreCategory.Location, Summary = "港町" },
                    new LoreEntry { Name = "固有設定2", Category = LoreCategory.MagicOrSystem, Summary = "星術" },
                    new LoreEntry { Name = "固有設定3", Category = LoreCategory.Organization, Summary = "観測団" }
                ],
                TimelineEvents =
                [
                    new TimelineEvent { EpisodeLabel = "第1話", Title = "出来事1" },
                    new TimelineEvent { EpisodeLabel = "第2話", Title = "出来事2" },
                    new TimelineEvent { EpisodeLabel = "第3話", Title = "出来事3" }
                ],
                Foreshadowings =
                [
                    new ForeshadowingEntry { Title = "伏線1", PlantedInEpisode = "第1話" },
                    new ForeshadowingEntry { Title = "伏線2", PlantedInEpisode = "第2話" },
                    new ForeshadowingEntry { Title = "伏線3", PlantedInEpisode = "第3話" }
                ]
            }
        };
        repo.SaveNovel(novel, []);
        var ep1 = new NovelEpisode { NovelId = novel.Id, ChapterId = ch1.Id, EpisodeNumber = 1, Title = "第1話", BodyText = "本文" };
        repo.SaveEpisode(novel, ep1);

        var vm = new MainViewModel(paths);
        vm.ActiveTab = "Bible";

        // 1. Characters: move C before A -> [C, A, B]
        var charA = vm.BibleCharacters[0];
        var charC = vm.BibleCharacters[2];
        var charCId = charC.Id;
        Assert.False(vm.ReorderBibleCharacter(charC, charC, insertAfter: false));
        Assert.True(vm.ReorderBibleCharacter(charC, charA, insertAfter: false));
        Assert.Equal(["キャラC", "キャラA", "キャラB"], vm.BibleCharacters.Select(c => c.Name).ToArray());
        Assert.Equal(charCId, vm.BibleCharacters[0].Id);
        Assert.Same(charC, vm.SelectedCharacter);

        // 2. Relationships: move Rel0 after Rel2 -> [Rel1, Rel2, Rel0]
        var rel0 = vm.BibleRelationships[0];
        var rel2 = vm.BibleRelationships[2];
        Assert.True(vm.ReorderBibleRelationship(rel0, rel2, insertAfter: true));
        Assert.Equal(["宿敵", "元同門", "相棒"], vm.BibleRelationships.Select(r => r.RelationType).ToArray());

        // 3. Lore entries: move Lore2 before Lore1 -> [Lore1(0), Lore3(2), Lore2(1)]
        var lore1 = vm.BibleLoreEntries[1];
        var lore2 = vm.BibleLoreEntries[2];
        Assert.True(vm.ReorderBibleLoreEntry(lore2, lore1, insertAfter: false));
        Assert.Equal(["固有設定1", "固有設定3", "固有設定2"], vm.BibleLoreEntries.Select(l => l.Name).ToArray());

        // 4. Timeline events: move Event0 after Event1 -> [Event2, Event1, Event3]
        var ev0 = vm.BibleTimelineEvents[0];
        var ev1 = vm.BibleTimelineEvents[1];
        Assert.True(vm.ReorderBibleTimelineEvent(ev0, ev1, insertAfter: true));
        Assert.Equal(["出来事2", "出来事1", "出来事3"], vm.BibleTimelineEvents.Select(e => e.Title).ToArray());

        // 5. Foreshadowings: move Fsh2 before Fsh0 -> [伏線3, 伏線1, 伏線2]
        var fsh0 = vm.BibleForeshadowings[0];
        var fsh2 = vm.BibleForeshadowings[2];
        Assert.True(vm.ReorderBibleForeshadowing(fsh2, fsh0, insertAfter: false));
        Assert.Equal(["伏線3", "伏線1", "伏線2"], vm.BibleForeshadowings.Select(f => f.Title).ToArray());

        // 6. Reload in fresh MainViewModel -> all 5 orders persist cleanly
        var vmReloaded = new MainViewModel(paths);
        vmReloaded.ActiveTab = "Bible";
        Assert.Equal(["キャラC", "キャラA", "キャラB"], vmReloaded.BibleCharacters.Select(c => c.Name).ToArray());
        Assert.Equal(["宿敵", "元同門", "相棒"], vmReloaded.BibleRelationships.Select(r => r.RelationType).ToArray());
        Assert.Equal(["固有設定1", "固有設定3", "固有設定2"], vmReloaded.BibleLoreEntries.Select(l => l.Name).ToArray());
        Assert.Equal(["出来事2", "出来事1", "出来事3"], vmReloaded.BibleTimelineEvents.Select(e => e.Title).ToArray());
        Assert.Equal(["伏線3", "伏線1", "伏線2"], vmReloaded.BibleForeshadowings.Select(f => f.Title).ToArray());

        // 7. Reflected in story-bible.md and AI prompt context
        var md = File.ReadAllText(Path.Combine(paths.GetNovelDirectory(novel.FolderName), "story-bible.md"));
        Assert.True(md.IndexOf("キャラC", StringComparison.Ordinal) < md.IndexOf("キャラA", StringComparison.Ordinal));
        Assert.True(md.IndexOf("伏線3", StringComparison.Ordinal) < md.IndexOf("伏線1", StringComparison.Ordinal));

        var promptContext = StoryBibleService.BuildPromptContext(vmReloaded.SelectedNovel!.Model);
        Assert.True(promptContext.IndexOf("キャラC", StringComparison.Ordinal) < promptContext.IndexOf("キャラA", StringComparison.Ordinal));
        Assert.True(promptContext.IndexOf("出来事2", StringComparison.Ordinal) < promptContext.IndexOf("出来事1", StringComparison.Ordinal));
    }

    private sealed class CapturingAiService : INovelAiService
    {
        public List<string>? LastContinuePreviousIds { get; private set; }

        public Task<EpisodeContinueResult> ContinueEpisodeAsync(EpisodeContinueRequest request, AppSettings settings, CancellationToken ct = default)
        {
            LastContinuePreviousIds = request.PreviousEpisodes.Select(e => e.Id).ToList();
            return Task.FromResult(new EpisodeContinueResult { ContinuationText = "　続き" });
        }

        public Task<EpisodeDraftResult> DraftEpisodeAsync(EpisodeDraftRequest request, AppSettings settings, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<EpisodeRevisionResult> ReviseEpisodeAsync(EpisodeRevisionRequest request, AppSettings settings, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<ConsultationResult> ConsultStoryAsync(ConsultationRequest request, AppSettings settings, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<EpisodeAnalysisResult> AnalyzeEpisodeAndExtractSettingsAsync(NovelProject novel, NovelEpisode episode, AppSettings settings, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<ConsistencyCheckResult> CheckConsistencyAsync(NovelProject novel, IReadOnlyList<NovelEpisode> targetEpisodes, AppSettings settings, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<RedundancyCheckResult> CheckRedundancyAsync(RedundancyCheckRequest request, AppSettings settings, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IllustrationProposalResult> ProposeIllustrationsAsync(NovelProject novel, NovelEpisode episode, IReadOnlyList<ReferenceAsset> availableAssets, AppSettings settings, CancellationToken ct = default) => throw new NotImplementedException();
    }
}
