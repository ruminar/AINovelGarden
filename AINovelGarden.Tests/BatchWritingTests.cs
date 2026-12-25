using System.IO;
using System.Net.Http;
using System.Text;
using AINovelGarden.Models;
using AINovelGarden.Services;
using AINovelGarden.ViewModels;
using Xunit;

namespace AINovelGarden.Tests;

public sealed class BatchWritingTests : IDisposable
{
    private readonly string _root;

    public BatchWritingTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "AINovelGarden_BatchTests_" + Guid.NewGuid().ToString("N")[..8]);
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

    private static AppSettings CreateOllamaSettings(string model = "qwen2.5:14b", int? numCtx = 8192) => new()
    {
        TextAiProvider = TextAiProviderKind.Ollama,
        OllamaBaseUrl = "http://localhost:11434",
        OllamaModel = model,
        OllamaContextLength = numCtx,
        OllamaTimeoutSeconds = 120
    };

    private static NovelProject CreateTestNovel(WorkspaceRepository repo, string title, string synopsis = "既存の概要")
    {
        var novel = new NovelProject
        {
            Title = title,
            Synopsis = synopsis,
            Chapters = [new NovelChapter { Order = 0, ChapterNumber = 1, Title = "第一章" }]
        };
        repo.SaveNovel(novel, []);
        return novel;
    }

    [Fact]
    public async Task Case1_OutlineDraftSaveAndRestart_PreservesEditsWithoutModifyingTree_AndSingleReproposeKeepsOtherRows()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);
        repo.SaveSettings(CreateOllamaSettings());
        var novel = CreateTestNovel(repo, "構成テスト作品", synopsis: "絶対に書き換えない既存概要");

        var fakeOllama = new ControlledFakeOllamaClient("qwen2.5:14b");
        var fakeAi = new ControlledBatchFakeAiService();

        var vm = new MainViewModel(paths, aiService: fakeAi, ollamaClient: fakeOllama);
        await vm.LoadWorkspaceAsync();
        vm.SelectedNovel = vm.Novels.Single(n => n.Id == novel.Id);
        vm.ActiveTab = "Batch";

        vm.BatchOverallConcept = "三話で小さな謎を解決して終わる構想";
        vm.BatchEpisodeCountToAdd = 3;

        Assert.True(await vm.ProposeBatchOutlineAsync());
        Assert.Equal(3, vm.BatchPlanItems.Count);
        // Existing novel synopsis must NEVER be overwritten by overall concept!
        Assert.Equal("絶対に書き換えない既存概要", vm.SelectedNovel.Model.Synopsis);
        // Explorer tree must NOT have any new episodes added before Commit!
        Assert.Empty(repo.LoadEpisodesForNovel(novel, loadBodies: false));

        // Manually edit Episode 2
        vm.BatchPlanItems[1].Title = "人間が手直しした第2話";
        vm.BatchPlanItems[1].OutlineMemo = "第2話の手動修正あらすじ：ここで重要なヒントだけ出し、まだ真相は明かさない。";

        // Re-propose ONLY Episode 3 -> Episode 2 edits MUST survive untouched!
        Assert.True(await vm.ReproposeBatchItemAsync(vm.BatchPlanItems[2]));
        Assert.Equal("人間が手直しした第2話", vm.BatchPlanItems[1].Title);
        Assert.Contains("手動修正あらすじ", vm.BatchPlanItems[1].OutlineMemo);
        Assert.Contains("再提案", vm.BatchPlanItems[2].OutlineMemo);

        // Simulate full app restart BEFORE commit
        var restartedVm = new MainViewModel(paths, aiService: fakeAi, ollamaClient: fakeOllama);
        await restartedVm.LoadWorkspaceAsync();
        restartedVm.SelectedNovel = restartedVm.Novels.Single(n => n.Id == novel.Id);
        restartedVm.ActiveTab = "Batch";

        Assert.Equal(3, restartedVm.BatchPlanItems.Count);
        Assert.Equal("人間が手直しした第2話", restartedVm.BatchPlanItems[1].Title);
        Assert.Contains("手動修正あらすじ", restartedVm.BatchPlanItems[1].OutlineMemo);
        Assert.Empty(repo.LoadEpisodesForNovel(novel, loadBodies: false));

        // Commit plan twice -> strictly idempotent (never duplicates episodes!)
        var commit1 = restartedVm.CommitBatchPlan();
        var commit2 = restartedVm.CommitBatchPlan();
        Assert.NotNull(commit1);
        Assert.NotNull(commit2);
        Assert.Equal(3, commit1!.CreatedEpisodes.Count);
        Assert.Empty(commit2!.CreatedEpisodes);
        Assert.Equal(3, repo.LoadEpisodesForNovel(novel, loadBodies: false).Count);
    }

    [Fact]
    public async Task Case2_AppendThreeToExistingTwo_ProtectsExistingBodiesAndDraftsOnlyNewThreeInTreeOrder()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);
        repo.SaveSettings(CreateOllamaSettings());

        var novel = CreateTestNovel(repo, "長編テスト");
        var ch1 = novel.Chapters[0];
        var ep1 = new NovelEpisode
        {
            NovelId = novel.Id,
            ChapterId = ch1.Id,
            EpisodeNumber = 1,
            SortOrder = 0,
            Title = "既存第1話",
            BodyText = "既存の第一話本文（絶対に改変しない）。",
            Summary = "第1話で旅が始まった。",
            KeyEventsAndChanges = "主人公が鍵を拾った。"
        };
        var ep2 = new NovelEpisode
        {
            NovelId = novel.Id,
            ChapterId = ch1.Id,
            EpisodeNumber = 2,
            SortOrder = 1,
            Title = "既存第2話",
            BodyText = "既存の第二話本文（絶対に改変しない）。",
            Summary = "第2話で港町に到着した。",
            KeyEventsAndChanges = "相棒と合流した。"
        };
        repo.SaveEpisode(novel, ep1);
        repo.SaveEpisode(novel, ep2);
        repo.SaveNovel(novel, [ep1, ep2]);

        var fakeOllama = new ControlledFakeOllamaClient("qwen2.5:14b");
        var fakeAi = new ControlledBatchFakeAiService();

        var vm = new MainViewModel(paths, aiService: fakeAi, ollamaClient: fakeOllama);
        await vm.LoadWorkspaceAsync();
        vm.SelectedNovel = vm.Novels.Single(n => n.Id == novel.Id);
        vm.ActiveTab = "Batch";
        vm.BatchOverallConcept = "港町から塔へ向かう3話";
        vm.BatchEpisodeCountToAdd = 3;

        Assert.True(await vm.ProposeBatchOutlineAsync());
        vm.BatchPlanItems[0].Title = "人間確定タイトル3";
        vm.BatchPlanItems[1].Title = "人間確定タイトル4";
        vm.BatchPlanItems[2].Title = "人間確定タイトル5";
        vm.CommitBatchPlan();

        var finalState = await vm.StartBatchWritingAsync();
        Assert.NotNull(finalState);
        Assert.Equal(BatchRunStatus.Completed, finalState!.Status);

        var reloaded = repo.LoadEpisodesForNovel(novel, loadBodies: true);
        Assert.Equal(5, reloaded.Count);

        // Existing 2 episodes are completely untouched!
        Assert.Equal("既存の第一話本文（絶対に改変しない）。", reloaded[0].BodyText);
        Assert.Equal("既存の第二話本文（絶対に改変しない）。", reloaded[1].BodyText);

        // Only the 3 new episodes were drafted, in tree order!
        Assert.Equal(3, fakeAi.DraftCalls.Count);
        Assert.Equal(["人間確定タイトル3", "人間確定タイトル4", "人間確定タイトル5"],
            fakeAi.DraftCalls.Select(c => c.EpisodeTitleHint).ToList());

        // Confirmed titles & OutlineMemos preserved (NOT overwritten by AI's returned title), Status NOT Completed!
        for (var i = 2; i < 5; i++)
        {
            Assert.Equal($"人間確定タイトル{i + 1}", reloaded[i].Title);
            Assert.False(string.IsNullOrWhiteSpace(reloaded[i].OutlineMemo));
            Assert.False(string.IsNullOrWhiteSpace(reloaded[i].BodyText));
            Assert.False(string.IsNullOrWhiteSpace(reloaded[i].Summary));
            Assert.NotEqual(EpisodeStatus.Completed, reloaded[i].Status);
        }

        // Continuity: Episode 3's actual summary was passed into Episode 4's prompt!
        Assert.Contains("実測要約:人間確定タイトル3", fakeAi.DraftCalls[1].OverrideBibleContext);
        // Efficiency: Zero redundant Analyze calls because Draft returned Summary & KeyEvents!
        Assert.Equal(0, fakeAi.AnalyzeCallCount);
    }

    [Fact]
    public async Task Case3_TreeOrderDiffersFromEpisodeNumber_AndDuplicateTitlesExist_SavesByEpisodeIdInDisplayOrder()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);
        repo.SaveSettings(CreateOllamaSettings());

        var novel = CreateTestNovel(repo, "並び順・同名話テスト");
        var ch1 = novel.Chapters[0];

        // Deliberately reversed: EpisodeNumber=10 comes FIRST (SortOrder=0), EpisodeNumber=2 comes SECOND (SortOrder=1), BOTH have identical titles!
        var epFirstInTree = new NovelEpisode
        {
            NovelId = novel.Id,
            ChapterId = ch1.Id,
            EpisodeNumber = 10,
            SortOrder = 0,
            Title = "同じタイトル",
            OutlineMemo = "ツリー先頭のあらすじA"
        };
        var epSecondInTree = new NovelEpisode
        {
            NovelId = novel.Id,
            ChapterId = ch1.Id,
            EpisodeNumber = 2,
            SortOrder = 1,
            Title = "同じタイトル",
            OutlineMemo = "ツリー2番目のあらすじB"
        };
        // Also an uncategorized episode (ChapterId="") which MUST be supported!
        var epUncat = new NovelEpisode
        {
            NovelId = novel.Id,
            ChapterId = string.Empty,
            EpisodeNumber = 1,
            SortOrder = 0,
            Title = "同じタイトル",
            OutlineMemo = "未分類のあらすじC"
        };
        repo.SaveEpisode(novel, epFirstInTree);
        repo.SaveEpisode(novel, epSecondInTree);
        repo.SaveEpisode(novel, epUncat);
        repo.SaveNovel(novel, [epFirstInTree, epSecondInTree, epUncat]);

        var fakeOllama = new ControlledFakeOllamaClient("qwen2.5:14b");
        var fakeAi = new ControlledBatchFakeAiService();

        var vm = new MainViewModel(paths, aiService: fakeAi, ollamaClient: fakeOllama);
        await vm.LoadWorkspaceAsync();
        vm.SelectedNovel = vm.Novels.Single(n => n.Id == novel.Id);
        vm.ActiveTab = "Batch";

        // Import unwritten episodes directly (no AI outline proposal needed!)
        vm.ImportUnwrittenEpisodesToBatch();
        Assert.Equal(3, vm.BatchPlanItems.Count);

        var finalState = await vm.StartBatchWritingAsync();
        Assert.NotNull(finalState);
        Assert.Equal(BatchRunStatus.Completed, finalState!.Status);

        // Executed strictly in NovelStructureOrder: epFirstInTree -> epSecondInTree -> epUncat
        Assert.Equal([epFirstInTree.Id, epSecondInTree.Id, epUncat.Id], finalState.TargetOrderSnapshot);

        var reloadedById = repo.LoadEpisodesForNovel(novel, loadBodies: true).ToDictionary(e => e.Id);
        Assert.Contains("ツリー先頭のあらすじA", reloadedById[epFirstInTree.Id].BodyText);
        Assert.Contains("ツリー2番目のあらすじB", reloadedById[epSecondInTree.Id].BodyText);
        Assert.Contains("未分類のあらすじC", reloadedById[epUncat.Id].BodyText);
    }

    [Fact]
    public async Task Case4_UnloadedExistingBodyOnDisk_IsNeverMistakenForEmptyAndNeverOverwritten()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);
        var settings = CreateOllamaSettings();
        repo.SaveSettings(settings);

        var novel = CreateTestNovel(repo, "遅延読み込み保護テスト");
        var ch1 = novel.Chapters[0];
        var epExisting = new NovelEpisode
        {
            NovelId = novel.Id,
            ChapterId = ch1.Id,
            EpisodeNumber = 1,
            SortOrder = 0,
            Title = "既執筆話",
            OutlineMemo = "元のメモ",
            BodyText = "ディスク上にのみ存在する大切な原稿。"
        };
        var epBlank = new NovelEpisode
        {
            NovelId = novel.Id,
            ChapterId = ch1.Id,
            EpisodeNumber = 2,
            SortOrder = 1,
            Title = "未執筆話",
            OutlineMemo = "第2話のあらすじ"
        };
        repo.SaveEpisode(novel, epExisting);
        repo.SaveEpisode(novel, epBlank);
        repo.SaveNovel(novel, [epExisting, epBlank]);

        // Load episodes in LAZY mode (IsBodyLoaded == false, BodyText == "")
        var lazyLoaded = repo.LoadEpisodesForNovel(novel, loadBodies: false);
        Assert.False(lazyLoaded[0].IsBodyLoaded);
        Assert.Equal(string.Empty, lazyLoaded[0].BodyText);

        var fakeOllama = new ControlledFakeOllamaClient("qwen2.5:14b");
        var fakeAi = new ControlledBatchFakeAiService();
        var runner = new BatchWritingRunner(paths, repo, fakeAi, fakeOllama);

        var preFlight = await runner.ValidatePreFlightAsync(
            novel,
            lazyLoaded,
            [epExisting.Id, epBlank.Id],
            settings);

        Assert.True(preFlight.CanStart);
        Assert.Contains(epExisting.Id, preFlight.SkippedExistingBodyEpisodeIds);
        Assert.Equal([epBlank.Id], preFlight.EligibleEpisodeIds);

        var state = runner.CreateInitialRunState(novel, lazyLoaded, preFlight, new BatchExecutionOptions());
        var finalState = await runner.RunAsync(novel, lazyLoaded, state, settings, () => false);

        Assert.Equal(BatchRunStatus.Completed, finalState.Status);
        Assert.Single(fakeAi.DraftCalls);

        // Existing body.txt on disk was NEVER modified!
        var diskReload = repo.LoadEpisodesForNovel(novel, loadBodies: true).ToDictionary(e => e.Id);
        Assert.Equal("ディスク上にのみ存在する大切な原稿。", diskReload[epExisting.Id].BodyText);
        Assert.False(string.IsNullOrWhiteSpace(diskReload[epBlank.Id].BodyText));
    }

    [Fact]
    public async Task Case5_CrashAfterEpisode2BodySave_ResumesFromHandoverWithoutRegeneratingEp1OrEp2Body()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);
        var settings = CreateOllamaSettings();
        repo.SaveSettings(settings);

        var novel = CreateTestNovel(repo, "中断復旧テスト");
        var ch1 = novel.Chapters[0];
        var ep1 = new NovelEpisode { NovelId = novel.Id, ChapterId = ch1.Id, EpisodeNumber = 1, SortOrder = 0, Title = "第1話", OutlineMemo = "1話あらすじ" };
        var ep2 = new NovelEpisode { NovelId = novel.Id, ChapterId = ch1.Id, EpisodeNumber = 2, SortOrder = 1, Title = "第2話", OutlineMemo = "2話あらすじ" };
        var ep3 = new NovelEpisode { NovelId = novel.Id, ChapterId = ch1.Id, EpisodeNumber = 3, SortOrder = 2, Title = "第3話", OutlineMemo = "3話あらすじ" };
        repo.SaveEpisode(novel, ep1);
        repo.SaveEpisode(novel, ep2);
        repo.SaveEpisode(novel, ep3);
        repo.SaveNovel(novel, [ep1, ep2, ep3]);

        var fakeOllama = new ControlledFakeOllamaClient("qwen2.5:14b");
        var fakeAi = new ControlledBatchFakeAiService
        {
            OmitSummaryForEpisodeTitle = "第2話" // Forces ExtractingHandover step on Episode 2!
        };

        var runner = new BatchWritingRunner(paths, repo, fakeAi, fakeOllama);
        var episodes = repo.LoadEpisodesForNovel(novel, loadBodies: false);
        var preFlight = await runner.ValidatePreFlightAsync(novel, episodes, [ep1.Id, ep2.Id, ep3.Id], settings);
        var initialState = runner.CreateInitialRunState(novel, episodes, preFlight, new BatchExecutionOptions());

        // Simulate forced kill / crash immediately after Episode 2's BodySaved == true!
        using var crashCts = new CancellationTokenSource();
        var crashed = false;
        fakeAi.OnAnalyzeStarted = () =>
        {
            crashed = true;
            crashCts.Cancel();
        };

        var stateBeforeCrash = await runner.RunAsync(
            novel,
            episodes,
            initialState,
            settings,
            () => false,
            ct: crashCts.Token);

        Assert.True(crashed);
        // Simulate abrupt crash state saved as Running on disk (no clean shutdown)
        stateBeforeCrash.Status = BatchRunStatus.Running;
        repo.SaveBatchRunState(novel, stateBeforeCrash);

        // Restart fresh MainViewModel -> MUST NOT auto-call AI on startup, and MUST surface recoverable Paused state!
        var restartAi = new ControlledBatchFakeAiService();
        var restartedVm = new MainViewModel(paths, aiService: restartAi, ollamaClient: fakeOllama);
        await restartedVm.LoadWorkspaceAsync();
        restartedVm.SelectedNovel = restartedVm.Novels.Single(n => n.Id == novel.Id);
        restartedVm.ActiveTab = "Batch";

        Assert.Empty(restartAi.DraftCalls);
        Assert.Equal(0, restartAi.AnalyzeCallCount);
        Assert.True(restartedVm.CanResumeBatch);
        Assert.Equal(BatchRunStatus.Paused, restartedVm.CurrentBatchRunState!.Status);

        // Inspect resume point -> must point directly to Episode 2 ExtractingHandover!
        var resumeRunner = new BatchWritingRunner(paths, repo, restartAi, fakeOllama);
        var inspection = resumeRunner.InspectResumeState(
            restartedVm.SelectedNovel.Model,
            repo.LoadEpisodesForNovel(restartedVm.SelectedNovel.Model, loadBodies: false),
            restartedVm.CurrentBatchRunState);
        Assert.True(inspection.CanResume);
        Assert.Equal(ep2.Id, inspection.NextEpisodeId);
        Assert.Equal(BatchStage.ExtractingHandover, inspection.NextStage);

        // Resume -> Episode 1 and Episode 2 bodies MUST NOT be regenerated; ONLY Episode 2 handover + Episode 3 draft run!
        var resumedState = await restartedVm.ResumeBatchWritingAsync();
        Assert.NotNull(resumedState);
        Assert.Equal(BatchRunStatus.Completed, resumedState!.Status);

        Assert.Single(restartAi.DraftCalls); // ONLY Episode 3 drafted!
        Assert.Equal("第3話", restartAi.DraftCalls[0].EpisodeTitleHint);
        Assert.Equal(1, restartAi.AnalyzeCallCount); // ONLY Episode 2 handover extracted!

        var finalEpisodes = repo.LoadEpisodesForNovel(novel, loadBodies: true).ToDictionary(e => e.Id);
        Assert.False(string.IsNullOrWhiteSpace(finalEpisodes[ep1.Id].BodyText));
        Assert.False(string.IsNullOrWhiteSpace(finalEpisodes[ep2.Id].BodyText));
        Assert.False(string.IsNullOrWhiteSpace(finalEpisodes[ep2.Id].Summary));
        Assert.False(string.IsNullOrWhiteSpace(finalEpisodes[ep3.Id].BodyText));
    }

    [Fact]
    public async Task Case6_MultiWindowIsolation_OtherNovelEditableWhileTargetLocked_AndConcurrentBatchBlocked()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);
        repo.SaveSettings(CreateOllamaSettings());

        var novelA = CreateTestNovel(repo, "バッチ対象作品A");
        var epA = new NovelEpisode { NovelId = novelA.Id, ChapterId = novelA.Chapters[0].Id, EpisodeNumber = 1, Title = "A第1話", OutlineMemo = "Aのあらすじ" };
        repo.SaveEpisode(novelA, epA);
        repo.SaveNovel(novelA, [epA]);

        var novelB = CreateTestNovel(repo, "他作品B");
        var epB = new NovelEpisode { NovelId = novelB.Id, ChapterId = novelB.Chapters[0].Id, EpisodeNumber = 1, Title = "B第1話", OutlineMemo = "Bのあらすじ" };
        repo.SaveEpisode(novelB, epB);
        repo.SaveNovel(novelB, [epB]);

        var gateStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gateRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var fakeOllama = new ControlledFakeOllamaClient("qwen2.5:14b");
        var fakeAiA = new ControlledBatchFakeAiService
        {
            OnDraftAsync = async ct =>
            {
                gateStarted.TrySetResult();
                await gateRelease.Task.WaitAsync(ct);
            }
        };
        var fakeAiB = new ControlledBatchFakeAiService();

        var coordinator = new WindowWorkspaceCoordinator();
        var mainVm = new MainViewModel(paths, aiService: fakeAiA, ollamaClient: fakeOllama, windowCoordinator: coordinator);
        await mainVm.LoadWorkspaceAsync();
        coordinator.RegisterMainWindow(new StubManagedWindow(mainVm));

        MainViewModel? detachedVm = null;
        Assert.True(coordinator.TryOpenNovelInNewWindow(
            novelB.Id,
            id =>
            {
                detachedVm = new MainViewModel(paths, aiService: fakeAiB, ollamaClient: fakeOllama, detachedNovelId: id, windowCoordinator: coordinator);
                detachedVm.LoadWorkspaceAsync().GetAwaiter().GetResult();
                return new StubManagedWindow(detachedVm, id);
            },
            out _));

        // Start batch on Novel A in main window
        mainVm.SelectedNovel = mainVm.Novels.Single(n => n.Id == novelA.Id);
        mainVm.ActiveTab = "Batch";
        mainVm.ImportUnwrittenEpisodesToBatch();
        var batchTask = mainVm.StartBatchWritingAsync();

        await gateStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // While Novel A's batch is running:
        Assert.True(coordinator.IsAnyBatchRunning);
        Assert.True(coordinator.IsNovelLockedByBatch(novelA.Id));
        Assert.False(coordinator.IsNovelLockedByBatch(novelB.Id));
        Assert.False(mainVm.CanChangeUiLanguage);
        Assert.False(detachedVm!.CanChangeUiLanguage);
        Assert.False(mainVm.TrySaveBeforeClose(out _)); // Cannot close window while running batch!
        Assert.False(coordinator.TryOpenNovelInNewWindow(novelA.Id, _ => throw new Exception(), out _)); // Cannot detach locked novel!

        // Starting a concurrent batch on Novel B MUST be blocked!
        detachedVm.ActiveTab = "Batch";
        detachedVm.ImportUnwrittenEpisodesToBatch();
        var concurrentResult = await detachedVm.StartBatchWritingAsync();
        Assert.Null(concurrentResult);
        Assert.Empty(fakeAiB.DraftCalls);

        // Normal editing & saving on Novel B in the detached window STILL WORKS cleanly without mixing data!
        detachedVm.ActiveTab = "Writing";
        detachedVm.EpisodeBodyText = "別ウィンドウで通常執筆したBの本文。";
        detachedVm.SaveCurrentEpisode(showStatus: false);
        Assert.Equal("別ウィンドウで通常執筆したBの本文。", repo.LoadEpisodesForNovel(novelB, loadBodies: true).Single().BodyText);

        // Release batch A and verify clean completion
        gateRelease.SetResult();
        var resultA = await batchTask;
        Assert.NotNull(resultA);
        Assert.Equal(BatchRunStatus.Completed, resultA!.Status);
        Assert.False(coordinator.IsAnyBatchRunning);
        Assert.Contains("Aのあらすじ", repo.LoadEpisodesForNovel(novelA, loadBodies: true).Single().BodyText);
        Assert.Equal("別ウィンドウで通常執筆したBの本文。", repo.LoadEpisodesForNovel(novelB, loadBodies: true).Single().BodyText);
    }

    [Fact]
    public async Task Case7_OllamaErrorsTruncationSaveFailureContextOverflowAndCancel_StopCleanlyAndProtectData()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);
        var settings = CreateOllamaSettings(numCtx: 8192);
        repo.SaveSettings(settings);

        var novel = CreateTestNovel(repo, "障害テスト作品");
        var ep1 = new NovelEpisode { NovelId = novel.Id, ChapterId = novel.Chapters[0].Id, EpisodeNumber = 1, Title = "第1話", OutlineMemo = "第1話あらすじ" };
        var ep2 = new NovelEpisode { NovelId = novel.Id, ChapterId = novel.Chapters[0].Id, EpisodeNumber = 2, Title = "第2話", OutlineMemo = "第2話あらすじ" };
        repo.SaveEpisode(novel, ep1);
        repo.SaveEpisode(novel, ep2);
        repo.SaveNovel(novel, [ep1, ep2]);

        var fakeOllama = new ControlledFakeOllamaClient("qwen2.5:14b");

        // 7a. Truncated response (DoneReason == "length") -> finite retries (1 initial + 2 retries = 3), stops before Episode 2!
        var truncAi = new ControlledBatchFakeAiService { SimulateDoneReason = "length" };
        var runner1 = new BatchWritingRunner(paths, repo, truncAi, fakeOllama);
        var eps = repo.LoadEpisodesForNovel(novel, loadBodies: false);
        var pf1 = await runner1.ValidatePreFlightAsync(novel, eps, [ep1.Id, ep2.Id], settings);
        var st1 = runner1.CreateInitialRunState(novel, eps, pf1, new BatchExecutionOptions { MaxRetriesPerStep = 2 });
        var res1 = await runner1.RunAsync(novel, eps, st1, settings, () => false);

        Assert.Equal(BatchRunStatus.Failed, res1.Status);
        Assert.Equal(3, truncAi.DraftCalls.Count); // finite retries!
        Assert.Equal(BatchStage.DraftingBody, res1.Episodes[0].FailedStage);
        Assert.False(string.IsNullOrWhiteSpace(res1.LastErrorGuidance));
        Assert.Equal(string.Empty, repo.LoadEpisodesForNovel(novel, loadBodies: true)[0].BodyText);

        // 7b. Save failure (IOException) -> NEVER auto-retries!
        var okAi = new ControlledBatchFakeAiService();
        var runner2 = new BatchWritingRunner(paths, repo, okAi, fakeOllama);
        var st2 = runner2.CreateInitialRunState(novel, eps, pf1, new BatchExecutionOptions { MaxRetriesPerStep = 2 });
        var res2 = await runner2.RunAsync(
            novel,
            eps,
            st2,
            settings,
            () => false,
            saveEpisodeAction: (_, _) => throw new IOException("Disk full"));

        Assert.Equal(BatchRunStatus.Failed, res2.Status);
        Assert.Single(okAi.DraftCalls); // Did NOT retry on save failure!
        Assert.Contains("Disk full", res2.LastErrorMessage);

        // 7c. Context overflow -> stops without truncating Story Bible or OutlineMemo!
        var tinyCtxSettings = CreateOllamaSettings(numCtx: 400);
        novel.Bible.WorldSetting = new string('あ', 1500);
        var runner3 = new BatchWritingRunner(paths, repo, new ControlledBatchFakeAiService(), fakeOllama);
        var st3 = runner3.CreateInitialRunState(novel, eps, pf1, new BatchExecutionOptions());
        var res3 = await runner3.RunAsync(novel, eps, st3, tinyCtxSettings, () => false);

        Assert.Equal(BatchRunStatus.Failed, res3.Status);
        Assert.Contains("コンテキスト", res3.LastErrorMessage);
        Assert.Contains("num_ctx", res3.LastErrorGuidance);

        // 7d. Late response after Cancel MUST be discarded and NEVER saved!
        novel.Bible.WorldSetting = string.Empty;
        using var cancelCts = new CancellationTokenSource();
        var cancelAi = new ControlledBatchFakeAiService
        {
            OnDraftAsync = _ =>
            {
                cancelCts.Cancel();
                return Task.CompletedTask; // Returns normally even after cancel requested (simulating late arrival)
            }
        };
        var runner4 = new BatchWritingRunner(paths, repo, cancelAi, fakeOllama);
        var st4 = runner4.CreateInitialRunState(novel, eps, pf1, new BatchExecutionOptions());
        var res4 = await runner4.RunAsync(novel, eps, st4, settings, () => false, ct: cancelCts.Token);

        Assert.Equal(BatchRunStatus.Canceled, res4.Status);
        Assert.Equal(string.Empty, repo.LoadEpisodesForNovel(novel, loadBodies: true)[0].BodyText);
    }

    [Fact]
    public async Task Case8_PostChecksAllEnabled_PersistsResultsAcrossRestart_KeepsProofreadingOffsetsValid_NoImageGen()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);
        repo.SaveSettings(CreateOllamaSettings());

        var novel = CreateTestNovel(repo, "追加処理統合テスト");
        var ch1 = novel.Chapters[0];
        var ep1 = new NovelEpisode { NovelId = novel.Id, ChapterId = ch1.Id, EpisodeNumber = 1, SortOrder = 0, Title = "第1話", OutlineMemo = "第1話あらすじ" };
        var ep2 = new NovelEpisode { NovelId = novel.Id, ChapterId = ch1.Id, EpisodeNumber = 2, SortOrder = 1, Title = "第2話", OutlineMemo = "第2話あらすじ" };
        repo.SaveEpisode(novel, ep1);
        repo.SaveEpisode(novel, ep2);
        repo.SaveNovel(novel, [ep1, ep2]);

        var fakeOllama = new ControlledFakeOllamaClient("qwen2.5:14b");
        var fakeAi = new ControlledBatchFakeAiService();

        var vm = new MainViewModel(paths, aiService: fakeAi, ollamaClient: fakeOllama);
        await vm.LoadWorkspaceAsync();
        vm.SelectedNovel = vm.Novels.Single(n => n.Id == novel.Id);
        vm.ActiveTab = "Batch";
        vm.ImportUnwrittenEpisodesToBatch();
        vm.BatchRunRedundancyCheck = true;
        vm.BatchRunConsistencyCheck = true;
        vm.BatchRunIllustrationProposal = true;

        var finalState = await vm.StartBatchWritingAsync();
        Assert.NotNull(finalState);
        Assert.Equal(BatchRunStatus.Completed, finalState!.Status);

        // Temporal isolation: Episode 1's redundancy & consistency checks MUST NOT receive Episode 2!
        Assert.Empty(fakeAi.RedundancyCalls[0].RecentPreviousEpisodes);
        Assert.Single(fakeAi.RedundancyCalls[1].RecentPreviousEpisodes);
        Assert.Equal(ep1.Id, fakeAi.RedundancyCalls[1].RecentPreviousEpisodes[0].Id);
        Assert.Empty(fakeAi.ConsistencyPrecedingCounts[0]);
        Assert.Equal([ep1.Id], fakeAi.ConsistencyPrecedingCounts[1]);

        // Phase ordering: ALL drafts completed BEFORE any post-check started!
        var lastDraftSeq = fakeAi.CallOrder.LastIndexOf("Draft");
        var firstPostCheckSeq = fakeAi.CallOrder.FindIndex(c => c is "Redundancy" or "Consistency" or "Illustration");
        Assert.True(lastDraftSeq < firstPostCheckSeq);

        // Illustration slots are unapproved (NO image generated) and marker insertion is deferred so body offsets stay 100% intact!
        var diskEps = repo.LoadEpisodesForNovel(novel, loadBodies: true);
        Assert.All(diskEps, ep =>
        {
            Assert.NotNull(ep.LastRedundancyCheck);
            Assert.Single(ep.LastRedundancyCheck!.Suggestions);
            Assert.NotNull(ep.LastConsistencyCheck);
            Assert.Single(ep.LastConsistencyCheck!.Issues);
            Assert.Single(ep.Illustrations);
            Assert.Equal(IllustrationStatus.Proposed, ep.Illustrations[0].Status);
            Assert.False(ep.Illustrations[0].HasImage);
            Assert.False(ep.Illustrations[0].IsMarkerInserted);
            Assert.DoesNotContain("{{ILLUSTRATION:", ep.BodyText);
            Assert.Equal(ep.BodyText, ep.LastRedundancyCheck.CheckedBodySnapshot);
        });

        // Simulate full restart -> opening Episode 1 restores persisted proofreading suggestions and applies cleanly at exact offset!
        var restartedVm = new MainViewModel(paths, aiService: fakeAi, ollamaClient: fakeOllama);
        await restartedVm.LoadWorkspaceAsync();
        restartedVm.SelectedNovel = restartedVm.Novels.Single(n => n.Id == novel.Id);
        restartedVm.SelectedEpisode = restartedVm.CurrentEpisodes.Single(e => e.Id == ep1.Id);

        Assert.Single(restartedVm.RedundancySuggestions);
        Assert.False(restartedVm.IsRedundancyCheckStale);
        Assert.True(restartedVm.ApproveRedundancySuggestion(restartedVm.RedundancySuggestions[0]));
        Assert.Contains("洗練された描写", restartedVm.EpisodeBodyText);
        Assert.Empty(restartedVm.RedundancySuggestions);

        // Approving the deferred illustration slot now inserts its {{ILLUSTRATION:id}} marker cleanly!
        restartedVm.SelectedIllustration = restartedVm.CurrentIllustrations.Single();
        restartedVm.ToggleApproveIllustrationCommand.Execute(null);
        Assert.True(restartedVm.SelectedIllustration.IsApproved);
        Assert.True(restartedVm.SelectedIllustration.Model.IsMarkerInserted);
        Assert.Contains(restartedVm.SelectedIllustration.MarkerToken, restartedVm.EpisodeBodyText);
    }

    [Fact]
    public async Task Case9_TaiyakiShopLastDayScenario_EnforcesAntiSpoilerBoundaryAndPreservesIntentionalRepetitionRule()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);
        var settings = CreateOllamaSettings();
        repo.SaveSettings(settings);

        var novel = CreateTestNovel(repo, "たい焼き屋の最後の日");
        novel.Bible.Characters.AddRange([
            new CharacterProfile { Name = "ChatGPTちゃん", Role = "主人公", IsEnabled = true },
            new CharacterProfile { Name = "Geminiちゃん", Role = "相談役", IsEnabled = true },
            new CharacterProfile { Name = "DeepSeekちゃん", Role = "幸運の持ち主", Abilities = "幸運が働くのはChatGPTちゃんを呼び寄せるところまで", IsEnabled = true },
            new CharacterProfile { Name = "無効キャラ", Role = "除外対象", IsEnabled = false }
        ]);
        var ch1 = novel.Chapters[0];
        var ep1 = new NovelEpisode
        {
            NovelId = novel.Id,
            ChapterId = ch1.Id,
            EpisodeNumber = 1,
            SortOrder = 0,
            Title = "第1話・取り壊しの朝",
            OutlineMemo = "朝、DeepSeekちゃんの幸運でChatGPTちゃんが呼び寄せられるが、たい焼き屋は予定通り取り壊されてしまう。まだ店を救わないこと。"
        };
        var ep2 = new NovelEpisode
        {
            NovelId = novel.Id,
            ChapterId = ch1.Id,
            EpisodeNumber = 2,
            SortOrder = 1,
            Title = "第2話・Geminiちゃんへの相談",
            OutlineMemo = "取り壊し後、ChatGPTちゃんがGeminiちゃんに相談し、事前の情報を書き換えて同じ一日をやり直す策を得る。"
        };
        var ep3 = new NovelEpisode
        {
            NovelId = novel.Id,
            ChapterId = ch1.Id,
            EpisodeNumber = 3,
            SortOrder = 2,
            Title = "第3話・もう一度の朝",
            OutlineMemo = "事前の情報を書き換えた同じ一日を意図的な反復描写でもう一度描き、ついにたい焼き屋が残る。"
        };
        repo.SaveEpisode(novel, ep1);
        repo.SaveEpisode(novel, ep2);
        repo.SaveEpisode(novel, ep3);
        repo.SaveNovel(novel, [ep1, ep2, ep3]);

        var fakeOllama = new ControlledFakeOllamaClient("qwen2.5:14b");
        var fakeAi = new ControlledBatchFakeAiService();
        var runner = new BatchWritingRunner(paths, repo, fakeAi, fakeOllama);
        var episodes = repo.LoadEpisodesForNovel(novel, loadBodies: false);

        var pf = await runner.ValidatePreFlightAsync(novel, episodes, [ep1.Id, ep2.Id, ep3.Id], settings);
        var st = runner.CreateInitialRunState(novel, episodes, pf, new BatchExecutionOptions { RunRedundancyCheck = true });
        var finalState = await runner.RunAsync(novel, episodes, st, settings, () => false);

        Assert.Equal(BatchRunStatus.Completed, finalState.Status);
        Assert.Equal(3, fakeAi.DraftCalls.Count);

        // Episode 1 prompt checks:
        var ep1Prompt = NovelAiService.BuildDraftPrompt(fakeAi.DraftCalls[0]);
        Assert.Contains("DeepSeekちゃん", ep1Prompt);
        Assert.Contains("ChatGPTちゃんを呼び寄せるところまで", ep1Prompt);
        Assert.DoesNotContain("無効キャラ", ep1Prompt);
        // Must NOT contain "直近の執筆済みエピソード" (no past episodes yet!), and MUST isolate Episode 2/3 strictly under anti-spoiler boundary!
        Assert.DoesNotContain("直近の執筆済みエピソード", ep1Prompt);
        Assert.Contains("未執筆の後続予定（絶対に先取り・解決しないこと", ep1Prompt);

        // Episode 2 prompt checks: receives Episode 1 ACTUAL written summary + tail, while Episode 3 stays under anti-spoiler boundary!
        var ep2Prompt = NovelAiService.BuildDraftPrompt(fakeAi.DraftCalls[1]);
        Assert.Contains("実測要約:第1話・取り壊しの朝", ep2Prompt);
        Assert.Contains("直前の話（第1話「第1話・取り壊しの朝」）の末尾抜粋", ep2Prompt);
        Assert.Contains("未執筆の後続予定（絶対に先取り・解決しないこと", ep2Prompt);

        // Episode 3 prompt checks: receives Episode 1 & 2 ACTUAL summaries + Episode 2 tail!
        var ep3Prompt = NovelAiService.BuildDraftPrompt(fakeAi.DraftCalls[2]);
        Assert.Contains("実測要約:第1話・取り壊しの朝", ep3Prompt);
        Assert.Contains("実測要約:第2話・Geminiちゃんへの相談", ep3Prompt);

        // Episode 3 redundancy prompt explicitly instructs preserving intentional repetition!
        var ep3RedPrompt = NovelAiService.BuildRedundancyCheckPrompt(fakeAi.RedundancyCalls[2]);
        Assert.Contains("意図的な反復表現", ep3RedPrompt);
    }

    [Fact]
    public async Task Case10_NovelDuplication_DoesNotCopyBatchDraftOrBatchRunState()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);
        var novel = CreateTestNovel(repo, "複製元バッチ作品");
        repo.SaveBatchPlanDraft(novel, new BatchPlanDraft { NovelId = novel.Id, OverallConceptAndEnding = "複製先に引き継がない下書き" });
        repo.SaveBatchRunState(novel, new BatchRunState { NovelId = novel.Id, Status = BatchRunStatus.Paused });

        var result = await NovelDuplicationService.DuplicateNovelAsync(
            paths,
            repo,
            novel,
            [],
            [novel.Title]);

        Assert.True(result.Success);
        Assert.NotNull(result.DuplicatedNovel);
        Assert.Null(repo.LoadBatchPlanDraft(result.DuplicatedNovel!));
        Assert.Null(repo.LoadBatchRunState(result.DuplicatedNovel!));
    }

    [Fact]
    public async Task CreateNewNovel_CreatesZeroEpisodes_AndBatchExistingChapterNeverCreatesDuplicateChapter()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);
        repo.SaveSettings(CreateOllamaSettings());

        var fakeOllama = new ControlledFakeOllamaClient("qwen2.5:14b");
        var fakeAi = new ControlledBatchFakeAiService();

        var vm = new MainViewModel(paths, aiService: fakeAi, ollamaClient: fakeOllama);
        await vm.LoadWorkspaceAsync();

        // ② CreateNewNovel should create 1 chapter and 0 episodes (ready for batch writing from Ep 1)
        vm.CreateNewNovel();
        var createdNovel = vm.SelectedNovel;
        Assert.NotNull(createdNovel);
        Assert.Single(createdNovel!.Model.Chapters);
        var existingChapterId = createdNovel.Model.Chapters[0].Id;
        Assert.Empty(repo.LoadEpisodesForNovel(createdNovel.Model, loadBodies: false));
        Assert.Null(vm.SelectedEpisode);

        // ③ Open Batch tab in ExistingChapter mode, verify all 3 post-check options default to ON,
        //    and simulate WPF ComboBox pushing null on ItemsSource rebuild
        vm.ActiveTab = "Batch";
        Assert.True(vm.BatchRunRedundancyCheck);
        Assert.True(vm.BatchRunConsistencyCheck);
        Assert.True(vm.BatchRunIllustrationProposal);
        Assert.Equal(BatchTargetChapterMode.ExistingChapter, vm.BatchTargetChapterMode);
        Assert.Equal(existingChapterId, vm.BatchTargetChapterId);
        vm.BatchTargetChapterId = null; // WPF ComboBox Clear() side-effect MUST be ignored!
        Assert.Equal(existingChapterId, vm.BatchTargetChapterId);

        vm.BatchOverallConcept = "第一章に3話構成を作る";
        vm.BatchEpisodeCountToAdd = 3;
        Assert.True(await vm.ProposeBatchOutlineAsync());

        // Commit -> MUST add all 3 episodes into the EXISTING chapter (ZERO new chapters created!)
        var commit = vm.CommitBatchPlan();
        Assert.NotNull(commit);
        Assert.Empty(commit!.CreatedChapters);
        Assert.Equal(3, commit.CreatedEpisodes.Count);
        Assert.Single(createdNovel.Model.Chapters);
        Assert.All(commit.CreatedEpisodes, ep => Assert.Equal(existingChapterId, ep.ChapterId));
        Assert.Equal([1, 2, 3], commit.CreatedEpisodes.Select(e => e.EpisodeNumber).ToList());
    }

    [Fact]
    public async Task CollapseActiveNovelInTree_StaysCollapsedWithoutSwitchingStory_AndClickingOtherNovelExpandsOnlyOtherNovel()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);

        var novelA = CreateTestNovel(repo, "作品A");
        var epA1 = new NovelEpisode { NovelId = novelA.Id, ChapterId = novelA.Chapters[0].Id, EpisodeNumber = 1, Title = "A第1話" };
        repo.SaveEpisode(novelA, epA1);
        repo.SaveNovel(novelA, [epA1]);

        var novelB = CreateTestNovel(repo, "作品B");
        var epB1 = new NovelEpisode { NovelId = novelB.Id, ChapterId = novelB.Chapters[0].Id, EpisodeNumber = 1, Title = "B第1話" };
        repo.SaveEpisode(novelB, epB1);
        repo.SaveNovel(novelB, [epB1]);

        var vm = new MainViewModel(paths);
        await vm.LoadWorkspaceAsync();

        var nodeA = vm.ExplorerTreeRoots.Single(n => n.Kind == ExplorerNodeKind.Novel && n.Novel?.Id == novelA.Id);
        var nodeB = vm.ExplorerTreeRoots.Single(n => n.Kind == ExplorerNodeKind.Novel && n.Novel?.Id == novelB.Id);
        var epA1Node = nodeA.Children.Single().Children.Single(e => e.Episode?.Id == epA1.Id);

        // Select epA1 under novelA (novelA and its chapter are expanded)
        vm.ActivateTreeNode(epA1Node);
        Assert.Equal(epA1.Id, vm.SelectedEpisode?.Id);
        Assert.True(nodeA.IsExpanded);

        // Simulate WPF collapsing novelA while descendant epA1 is selected:
        // 1) ToggleButton sets nodeA.IsExpanded = false
        // 2) WPF TreeViewItem.OnCollapsed automatically sets SelectedTreeNode = nodeA
        nodeA.IsExpanded = false;
        vm.SelectedTreeNode = nodeA;

        // novelA MUST remain collapsed (NOT bounce back open!) and epA1 remains open in editor
        Assert.False(nodeA.IsExpanded);
        Assert.Equal(epA1.Id, vm.SelectedEpisode?.Id);

        // Clicking another novel (novelB) selects novelB in novel-scope tab without auto-expanding or auto-opening an episode
        nodeB.IsExpanded = false;
        vm.SelectedTreeNode = nodeB;
        Assert.Equal(novelB.Id, vm.SelectedNovel?.Id);
        Assert.Null(vm.SelectedEpisode);
        Assert.False(nodeB.IsExpanded);
        Assert.False(nodeA.IsExpanded);

        // Manually switching to Writing restores novelB's last-worked episode (epB1) and expands novelB!
        vm.ActiveTab = "Writing";
        Assert.True(nodeB.IsExpanded);
        Assert.Equal(epB1.Id, vm.SelectedEpisode?.Id);
        Assert.False(nodeA.IsExpanded);
    }

    [Fact]
    public async Task BatchRegressionAudit_TargetChapterOptionsStayStableInPlace_CommittedEditsSyncBeforeStart_AndWrittenRowsProtectedFromRepropose()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);
        repo.SaveSettings(CreateOllamaSettings());

        var novel = CreateTestNovel(repo, "詳細バグ監査作品");
        var ch1 = novel.Chapters[0];
        var ch2 = new NovelChapter { Order = 1, ChapterNumber = 2, Title = "第二章" };
        novel.Chapters.Add(ch2);
        var epUnwritten = new NovelEpisode
        {
            NovelId = novel.Id,
            ChapterId = ch1.Id,
            EpisodeNumber = 1,
            SortOrder = 0,
            Title = "未執筆話1",
            OutlineMemo = string.Empty // Initially empty!
        };
        repo.SaveEpisode(novel, epUnwritten);
        repo.SaveNovel(novel, [epUnwritten]);

        var fakeOllama = new ControlledFakeOllamaClient("qwen2.5:14b");
        var fakeAi = new ControlledBatchFakeAiService();
        var vm = new MainViewModel(paths, aiService: fakeAi, ollamaClient: fakeOllama);
        await vm.LoadWorkspaceAsync();

        vm.SelectedNovel = vm.Novels.Single(n => n.Id == novel.Id);
        vm.ActiveTab = "Batch";

        // 1. Select Chapter 1 as ExistingChapter target and capture the exact ScopeOption object reference!
        vm.BatchTargetChapterMode = BatchTargetChapterMode.ExistingChapter;
        vm.BatchTargetChapterId = ch1.Id;
        var ch1OptionRefBefore = vm.BatchTargetChapterOptions[0];

        // 2. Propose outline -> BatchTargetChapterOptions MUST NOT clear/recreate instances (prevents WPF ComboBox blank-out!)
        vm.BatchOverallConcept = "第一章に追加するテスト";
        vm.BatchEpisodeCountToAdd = 2;
        Assert.True(await vm.ProposeBatchOutlineAsync());
        Assert.Same(ch1OptionRefBefore, vm.BatchTargetChapterOptions[0]);
        Assert.Equal(ch1.Id, vm.BatchTargetChapterId);

        // 3. Import existing unwritten episode, edit its OutlineMemo directly in Batch screen WITHOUT re-clicking Commit,
        //    and run Pre-Flight + Start -> edited OutlineMemo MUST sync automatically to NovelEpisode!
        vm.ImportUnwrittenEpisodesToBatch();
        var importedRow = vm.BatchPlanItems.Single(i => i.ExistingEpisodeId == epUnwritten.Id);
        importedRow.OutlineMemo = "バッチ画面で直接入力したあらすじ";
        importedRow.Title = "バッチ画面で変更したタイトル";

        // Uncheck uncommitted proposed rows so we test Start on the committed imported row
        foreach (var draftRow in vm.BatchPlanItems.Where(i => !i.IsCommitted))
        {
            draftRow.IsIncluded = false;
        }

        var preFlight = await vm.RunBatchPreFlightAsync();
        Assert.NotNull(preFlight);
        Assert.True(preFlight!.CanStart);
        Assert.Contains(vm.BatchPreFlightMessages, m => m.Contains("✅"));
        Assert.Same(ch1OptionRefBefore, vm.BatchTargetChapterOptions[0]);
        Assert.Equal(ch1.Id, vm.BatchTargetChapterId);

        var runState = await vm.StartBatchWritingAsync();
        Assert.NotNull(runState);
        Assert.Equal(BatchRunStatus.Completed, runState!.Status);
        Assert.Same(ch1OptionRefBefore, vm.BatchTargetChapterOptions[0]);
        Assert.Equal(ch1.Id, vm.BatchTargetChapterId);

        var savedEp = repo.LoadEpisodesForNovel(novel, loadBodies: true).Single(e => e.Id == epUnwritten.Id);
        Assert.Equal("バッチ画面で変更したタイトル", savedEp.Title);
        Assert.Equal("バッチ画面で直接入力したあらすじ", savedEp.OutlineMemo);
        Assert.Contains("バッチ画面で直接入力したあらすじ", savedEp.BodyText);

        // 4. Attempting to re-propose an ALREADY-WRITTEN row MUST be blocked without overwriting its outline!
        Assert.False(await vm.ReproposeBatchItemAsync(importedRow));
        Assert.Equal("バッチ画面で直接入力したあらすじ", importedRow.OutlineMemo);

        // 5. Proposing a fresh next batch automatically unchecks already-written committed rows!
        Assert.True(await vm.ProposeBatchOutlineAsync());
        var writtenRowAfterNextProposal = vm.BatchPlanItems.Single(i => i.ExistingEpisodeId == epUnwritten.Id);
        Assert.False(writtenRowAfterNextProposal.IsIncluded);
    }

    // --- Controlled Test Doubles (Deterministic Mock Responses, Separate from Live Ollama) ---

    private sealed class ControlledFakeOllamaClient : IOllamaClient
    {
        private readonly string _modelName;
        public ControlledFakeOllamaClient(string modelName) => _modelName = modelName;

        public Task<OllamaConnectionTestResult> TestConnectionAsync(AppSettings settings, CancellationToken ct = default) =>
            Task.FromResult(new OllamaConnectionTestResult(
                true,
                "0.6.0",
                [new OllamaModelInfo(_modelName, 8L * 1024 * 1024 * 1024, "14B", "Q4_K_M", "qwen2")],
                "Connected (mock)"));

        public Task<IReadOnlyList<OllamaModelInfo>> ListModelsAsync(AppSettings settings, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<OllamaModelInfo>>([new OllamaModelInfo(_modelName, 8L * 1024 * 1024 * 1024, "14B", "Q4_K_M", "qwen2")]);

        public Task<OllamaModelContextInfo?> GetModelContextInfoAsync(AppSettings settings, string modelName, CancellationToken ct = default) =>
            Task.FromResult<OllamaModelContextInfo?>(new OllamaModelContextInfo(32768, settings.OllamaContextLength));

        public Task<OllamaChatResult> GenerateChatAsync(AppSettings settings, OllamaChatRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException("Direct chat not used when fake INovelAiService is injected.");

        public Task UnloadModelAsync(AppSettings settings, CancellationToken ct = default) => Task.CompletedTask;
        public void InvalidateModelInfoCache() { }
    }

    private sealed class ControlledBatchFakeAiService : INovelAiService, IAiGenerationStatusReporter
    {
        public List<EpisodeDraftRequest> DraftCalls { get; } = [];
        public List<RedundancyCheckRequest> RedundancyCalls { get; } = [];
        public List<List<string>> ConsistencyPrecedingCounts { get; } = [];
        public List<string> CallOrder { get; } = [];
        public int AnalyzeCallCount { get; private set; }
        public string? OmitSummaryForEpisodeTitle { get; set; }
        public string? SimulateDoneReason { get; set; }
        public Func<CancellationToken, Task>? OnDraftAsync { get; set; }
        public Action? OnAnalyzeStarted { get; set; }

        public string? LastGenerationWarning => null;
        public string? LastDoneReason => SimulateDoneReason;
        public event EventHandler<string>? GenerationStatusUpdated { add { } remove { } }

        public Task<BatchOutlineProposalResult> ProposeBatchOutlineAsync(BatchOutlineProposalRequest request, AppSettings settings, CancellationToken ct = default)
        {
            var list = new List<BatchOutlineProposalEpisode>();
            for (var i = 1; i <= request.EpisodeCountToAdd; i++)
            {
                list.Add(new BatchOutlineProposalEpisode
                {
                    ChapterTitle = request.TargetChapter?.DisplayTitle ?? "新章",
                    Title = $"提案話{i}",
                    OutlineMemo = $"提案話{i}の具体的な展開・原因と結果・終わりの地点・まだ明かさないこと。",
                    TargetWordCount = request.DefaultTargetWordCount
                });
            }
            return Task.FromResult(new BatchOutlineProposalResult { Summary = "提案構成", Episodes = list });
        }

        public Task<BatchSingleEpisodeReproposalResult> ReproposeBatchEpisodeAsync(BatchSingleEpisodeReproposalRequest request, AppSettings settings, CancellationToken ct = default) =>
            Task.FromResult(new BatchSingleEpisodeReproposalResult
            {
                Title = $"再提案話{request.TargetItemIndex + 1}",
                OutlineMemo = "再提案された単話あらすじ。",
                TargetWordCount = 3200
            });

        public async Task<EpisodeDraftResult> DraftEpisodeAsync(EpisodeDraftRequest request, AppSettings settings, CancellationToken ct = default)
        {
            DraftCalls.Add(request);
            CallOrder.Add("Draft");
            if (OnDraftAsync is not null)
            {
                await OnDraftAsync(ct);
            }

            var omitSummary = string.Equals(request.EpisodeTitleHint, OmitSummaryForEpisodeTitle, StringComparison.Ordinal);
            return new EpisodeDraftResult
            {
                Title = "AIが勝手に考えたタイトル",
                BodyText = $"朝日が差し込んだ。{request.OutlineMemo}\nこれは冗長な重複表現のサンプル文です。\n物語は次の局面へ向かった。",
                Summary = omitSummary ? string.Empty : $"実測要約:{request.EpisodeTitleHint}",
                KeyEventsAndChanges = omitSummary ? string.Empty : $"実測変化:{request.EpisodeTitleHint}",
                NewSettingCandidates =
                [
                    new SettingCandidate { Kind = SettingCandidateKind.Lore, Name = $"新設定_{request.EpisodeTitleHint}", Summary = "抽出候補" }
                ]
            };
        }

        public Task<EpisodeAnalysisResult> AnalyzeEpisodeAndExtractSettingsAsync(NovelProject novel, NovelEpisode episode, AppSettings settings, CancellationToken ct = default)
        {
            AnalyzeCallCount++;
            CallOrder.Add("Analyze");
            OnAnalyzeStarted?.Invoke();
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(new EpisodeAnalysisResult
            {
                Summary = $"補完要約:{episode.DisplayTitle}",
                KeyEventsAndChanges = $"補完変化:{episode.DisplayTitle}",
                Candidates = []
            });
        }

        public Task<RedundancyCheckResult> CheckRedundancyAsync(RedundancyCheckRequest request, AppSettings settings, CancellationToken ct = default)
        {
            RedundancyCalls.Add(request);
            CallOrder.Add("Redundancy");
            return Task.FromResult(new RedundancyCheckResult
            {
                Summary = "1件検出",
                CheckedBodySnapshot = request.CurrentEpisode.BodyText,
                Suggestions =
                [
                    new RedundancySuggestion
                    {
                        Category = RedundancyCategory.ExcessiveModifier,
                        BeforeText = "これは冗長な重複表現のサンプル文です。",
                        AfterText = "洗練された描写の文です。",
                        Reason = "過剰な修飾",
                        ReferenceNote = "同話内"
                    }
                ]
            });
        }

        public Task<ConsistencyCheckResult> CheckConsistencyAsync(NovelProject novel, IReadOnlyList<NovelEpisode> targetEpisodes, AppSettings settings, CancellationToken ct = default)
            => CheckConsistencyAsync(novel, targetEpisodes, null, settings, ct);

        public Task<ConsistencyCheckResult> CheckConsistencyAsync(NovelProject novel, IReadOnlyList<NovelEpisode> targetEpisodes, IReadOnlyList<NovelEpisode>? precedingContextEpisodes, AppSettings settings, CancellationToken ct = default)
        {
            ConsistencyPrecedingCounts.Add((precedingContextEpisodes ?? []).Select(e => e.Id).ToList());
            CallOrder.Add("Consistency");
            var ep = targetEpisodes[0];
            return Task.FromResult(new ConsistencyCheckResult
            {
                Summary = "確認事項1件",
                Issues =
                [
                    new ConsistencyIssue
                    {
                        EpisodeId = ep.Id,
                        EpisodeLabel = ep.EpisodeLabel,
                        Category = "時系列",
                        Severity = ConsistencySeverity.Low,
                        Excerpt = "朝日が差し込んだ。",
                        Description = "時刻表現の確認",
                        Suggestion = "必要に応じて調整"
                    }
                ]
            });
        }

        public Task<IllustrationProposalResult> ProposeIllustrationsAsync(NovelProject novel, NovelEpisode episode, IReadOnlyList<ReferenceAsset> availableAssets, AppSettings settings, CancellationToken ct = default)
        {
            CallOrder.Add("Illustration");
            return Task.FromResult(new IllustrationProposalResult
            {
                Proposals =
                [
                    new IllustrationProposalItem
                    {
                        Title = $"挿絵案_{episode.DisplayTitle}",
                        PlacementDescription = "冒頭",
                        InsertAfterLine = "朝日が差し込んだ。",
                        Purpose = "朝の情景",
                        Prompt = "morning sunlight over quiet street, watercolor",
                        Caption = "朝の光",
                        AspectRatio = "16:9"
                    }
                ]
            });
        }

        public Task<EpisodeContinueResult> ContinueEpisodeAsync(EpisodeContinueRequest request, AppSettings settings, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<EpisodeRevisionResult> ReviseEpisodeAsync(EpisodeRevisionRequest request, AppSettings settings, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<ConsultationResult> ConsultStoryAsync(ConsultationRequest request, AppSettings settings, CancellationToken ct = default) => throw new NotImplementedException();
    }

    private sealed class StubManagedWindow : IManagedNovelWindow
    {
        public Guid WindowId => ViewModel.WindowId;
        public bool IsDetachedWindow => DetachedNovelId is not null;
        public string? DetachedNovelId { get; }
        public MainViewModel ViewModel { get; }

        public StubManagedWindow(MainViewModel viewModel, string? detachedNovelId = null)
        {
            ViewModel = viewModel;
            DetachedNovelId = detachedNovelId;
        }

        public void BringToFront() { }
        public bool RequestCloseWithSave() => ViewModel.TrySaveBeforeClose(out _);
    }
}
