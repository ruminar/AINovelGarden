using System.IO;
using System.Net.Http;
using System.Threading;
using AINovelGarden.Models;
using AINovelGarden.Services;
using AINovelGarden.ViewModels;
using AINovelGarden.Views;
using Xunit;

namespace AINovelGarden.Tests;

public sealed class MultiNovelBatchTests : IDisposable
{
    private readonly string _root;

    public MultiNovelBatchTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "AINovelGarden_MultiBatch_" + Guid.NewGuid().ToString("N")[..8]);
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

    private static AppSettings CreateOllamaSettings(string? comfyDir = null) => new()
    {
        TextAiProvider = TextAiProviderKind.Ollama,
        OllamaBaseUrl = "http://localhost:11434",
        OllamaModel = "gemma4:12b",
        OllamaContextLength = 16384,
        OllamaTimeoutSeconds = 120,
        ComfyUiDispatcherDataDirectory = comfyDir ?? string.Empty
    };

    private static NovelProject CreateNovelWithUnwrittenEpisodes(
        WorkspaceRepository repo,
        string title,
        int episodeCount,
        out List<NovelEpisode> episodes)
    {
        var chapter = new NovelChapter { Order = 0, ChapterNumber = 1, Title = "第一章" };
        var novel = new NovelProject
        {
            Title = title,
            Synopsis = $"{title}の概要",
            Chapters = [chapter]
        };

        episodes = [];
        for (var i = 1; i <= episodeCount; i++)
        {
            episodes.Add(new NovelEpisode
            {
                NovelId = novel.Id,
                ChapterId = chapter.Id,
                EpisodeNumber = i,
                Title = $"第{i}話タイトル",
                OutlineMemo = $"{title}の第{i}話あらすじ。具体的な出来事と結末。",
                TargetWordCount = 2000,
                BodyText = string.Empty,
                IsBodyLoaded = true
            });
        }

        repo.SaveNovel(novel, episodes);
        return novel;
    }

    [Fact]
    public async Task QueueRegistration_RejectsUncommittedRows_UpsertsReordersRemoves_AndNormalizesOnRestartWithoutAutoRun()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);
        repo.SaveSettings(CreateOllamaSettings());

        var novelA = CreateNovelWithUnwrittenEpisodes(repo, "作品A", 0, out _);
        var novelB = CreateNovelWithUnwrittenEpisodes(repo, "作品B", 0, out _);

        var fakeOllama = new FakeOllamaClient();
        var fakeAi = new FakeMultiBatchAiService();

        var vm = new MainViewModel(paths, aiService: fakeAi, ollamaClient: fakeOllama);
        await vm.LoadWorkspaceAsync();

        // Select Novel A, propose 2 uncommitted rows -> Register MUST refuse without auto-committing
        vm.SelectedNovel = vm.Novels.Single(n => n.Id == novelA.Id);
        vm.ActiveTab = "Batch";
        vm.BatchOverallConcept = "作品Aの全体構想と結末";
        vm.BatchEpisodeCountToAdd = 2;
        Assert.True(await vm.ProposeBatchOutlineAsync());

        Assert.False(vm.RegisterCurrentNovelToBatchQueue());
        Assert.True(vm.HasBatchErrorBanner);
        Assert.Empty(vm.BatchQueueItems);
        Assert.Empty(repo.LoadEpisodesForNovel(novelA, loadBodies: false)); // strictly NOT auto-committed!

        // Commit Novel A -> Register succeeds
        Assert.NotNull(vm.CommitBatchPlan());
        Assert.True(vm.RegisterCurrentNovelToBatchQueue());
        Assert.Single(vm.BatchQueueItems);
        Assert.Equal(novelA.Id, vm.BatchQueueItems[0].NovelId);
        Assert.Equal(2, vm.BatchQueueItems[0].TotalEpisodeCount);

        // Prepare & Register Novel B
        vm.SelectedNovel = vm.Novels.Single(n => n.Id == novelB.Id);
        vm.BatchOverallConcept = "作品Bの全体構想と結末";
        vm.BatchEpisodeCountToAdd = 3;
        Assert.True(await vm.ProposeBatchOutlineAsync());
        Assert.NotNull(vm.CommitBatchPlan());
        Assert.True(vm.RegisterCurrentNovelToBatchQueue());
        Assert.Equal(2, vm.BatchQueueItems.Count);

        // Re-register Novel A -> updates existing entry in place (no duplicate!)
        vm.SelectedNovel = vm.Novels.Single(n => n.Id == novelA.Id);
        Assert.True(vm.RegisterCurrentNovelToBatchQueue());
        Assert.Equal(2, vm.BatchQueueItems.Count);
        Assert.Equal(novelA.Id, vm.BatchQueueItems[0].NovelId);

        // Reorder: move Novel B (index 1) -> index 0
        Assert.True(vm.MoveBatchQueueItem(1, 0));
        Assert.Equal(novelB.Id, vm.BatchQueueItems[0].NovelId);
        Assert.Equal(novelA.Id, vm.BatchQueueItems[1].NovelId);

        // Persist execution options
        vm.BatchQueueAutoApplyRedundancy = true;
        vm.BatchQueueAutoApproveIllustrations = true;
        vm.BatchQueueDispatchToComfyUi = true;
        vm.BatchQueueComfyUiDispatchCount = 3;

        // Simulate abrupt shutdown while Novel B was Running
        var savedQueue = repo.LoadBatchQueue();
        savedQueue.RunStatus = BatchRunStatus.Running;
        savedQueue.Items[0].Status = BatchQueueItemStatus.Running;
        repo.SaveBatchQueue(savedQueue);

        // Simulate app restart -> queue restores order & options, normalizes Running -> Paused, NEVER auto-runs AI!
        var restarted = new MainViewModel(paths, aiService: fakeAi, ollamaClient: fakeOllama);
        await restarted.LoadWorkspaceAsync();
        restarted.ActiveTab = "Batch";
        restarted.ActiveBatchSubTab = "Execute";

        Assert.Equal(2, restarted.BatchQueueItems.Count);
        Assert.Equal(novelB.Id, restarted.BatchQueueItems[0].NovelId);
        Assert.Equal(BatchQueueItemStatus.Paused, restarted.BatchQueueItems[0].Status);
        Assert.Equal(BatchRunStatus.Paused, restarted.CurrentBatchQueueState.RunStatus);
        Assert.True(restarted.BatchQueueAutoApplyRedundancy);
        Assert.True(restarted.BatchQueueAutoApproveIllustrations);
        Assert.True(restarted.BatchQueueDispatchToComfyUi);
        Assert.Equal(3, restarted.BatchQueueComfyUiDispatchCount);
        Assert.Empty(fakeAi.DraftCalls); // NEVER auto-ran on startup!

        // Remove Novel B from queue -> Novel B and its episodes stay intact on disk!
        Assert.True(restarted.RemoveBatchQueueItem(restarted.BatchQueueItems[0]));
        Assert.Single(restarted.BatchQueueItems);
        Assert.Equal(novelA.Id, restarted.BatchQueueItems[0].NovelId);
        Assert.Equal(3, repo.LoadEpisodesForNovel(novelB, loadBodies: false).Count);
    }

    [Fact]
    public async Task MultiNovelOrchestrator_NovelSpecificErrorAdvancesToNextNovel_WhileGlobalErrorHaltsEntireQueue()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);
        var settings = CreateOllamaSettings();
        repo.SaveSettings(settings);

        var novelA = CreateNovelWithUnwrittenEpisodes(repo, "失敗する作品A", 1, out var epsA);
        var novelB = CreateNovelWithUnwrittenEpisodes(repo, "成功する作品B", 1, out var epsB);
        var novelC = CreateNovelWithUnwrittenEpisodes(repo, "未実行の作品C", 1, out var epsC);

        var novelMap = new Dictionary<string, NovelProject>
        {
            [novelA.Id] = novelA,
            [novelB.Id] = novelB,
            [novelC.Id] = novelC
        };
        var epMap = new Dictionary<string, List<NovelEpisode>>
        {
            [novelA.Id] = epsA,
            [novelB.Id] = epsB,
            [novelC.Id] = epsC
        };

        // 1) Novel-specific error on Novel A -> advances and completes Novel B!
        var fakeAi1 = new FakeMultiBatchAiService
        {
            ThrowOnNovelTitle = "失敗する作品A",
            ExceptionFactory = () => new InvalidOperationException("JSONの解析に失敗しました")
        };
        var runner1 = new BatchWritingRunner(paths, repo, fakeAi1, new FakeOllamaClient());
        var orchestrator1 = new MultiNovelBatchOrchestrator(paths, repo, runner1, new FakeOllamaClient());

        var queue1 = new BatchQueueState
        {
            Options = new BatchExecutionOptions
            {
                RunRedundancyCheck = false,
                RunConsistencyCheck = false,
                RunIllustrationProposal = false
            },
            Items =
            [
                new BatchQueueItem { NovelId = novelA.Id, NovelTitleSnapshot = novelA.Title, EpisodeIds = [epsA[0].Id], OrderIndex = 0, TotalEpisodeCount = 1 },
                new BatchQueueItem { NovelId = novelB.Id, NovelTitleSnapshot = novelB.Title, EpisodeIds = [epsB[0].Id], OrderIndex = 1, TotalEpisodeCount = 1 }
            ]
        };

        var result1 = await orchestrator1.RunQueueAsync(
            queue1,
            id => novelMap.GetValueOrDefault(id),
            n => epMap[n.Id],
            settings,
            isPauseRequested: () => false);

        Assert.Equal(BatchQueueItemStatus.Failed, result1.Items[0].Status);
        Assert.Equal(BatchQueueItemStatus.Completed, result1.Items[1].Status);
        Assert.Equal(BatchRunStatus.CompletedWithWarnings, result1.RunStatus);

        // 2) Global error (connection refused) on Novel A2 -> halts entire queue, Novel C stays Pending!
        var novelA2 = CreateNovelWithUnwrittenEpisodes(repo, "接続断作品A2", 1, out var epsA2);
        novelMap[novelA2.Id] = novelA2;
        epMap[novelA2.Id] = epsA2;

        var fakeAi2 = new FakeMultiBatchAiService
        {
            ThrowOnNovelTitle = "接続断作品A2",
            ExceptionFactory = () => new HttpRequestException("Connection refused to localhost:11434")
        };
        var runner2 = new BatchWritingRunner(paths, repo, fakeAi2, new FakeOllamaClient());
        var orchestrator2 = new MultiNovelBatchOrchestrator(paths, repo, runner2, new FakeOllamaClient());

        var queue2 = new BatchQueueState
        {
            Options = new BatchExecutionOptions
            {
                RunRedundancyCheck = false,
                RunConsistencyCheck = false,
                RunIllustrationProposal = false
            },
            Items =
            [
                new BatchQueueItem { NovelId = novelA2.Id, NovelTitleSnapshot = novelA2.Title, EpisodeIds = [epsA2[0].Id], OrderIndex = 0, TotalEpisodeCount = 1 },
                new BatchQueueItem { NovelId = novelC.Id, NovelTitleSnapshot = novelC.Title, EpisodeIds = [epsC[0].Id], OrderIndex = 1, TotalEpisodeCount = 1 }
            ]
        };

        var result2 = await orchestrator2.RunQueueAsync(
            queue2,
            id => novelMap.GetValueOrDefault(id),
            n => epMap[n.Id],
            settings,
            isPauseRequested: () => false);

        Assert.Equal(BatchQueueItemStatus.Failed, result2.Items[0].Status);
        Assert.Equal(BatchQueueItemStatus.Pending, result2.Items[1].Status); // Halted before Novel C!
        Assert.Equal(BatchRunStatus.Failed, result2.RunStatus);
        Assert.False(string.IsNullOrWhiteSpace(result2.LastGlobalError));
    }

    [Fact]
    public void RedundancyAutoApply_ProtectsRevisionLockedParagraphs_AndPreservesIllustrationMarkers()
    {
        var body =
            "ロックされた段落の冗長な表現です。\n" +
            "未ロック段落の重複した描写です。\n" +
            "{{ILLUSTRATION:ill-001}}\n" +
            "結びの段落です。";

        var revisionState = new EpisodeRevisionState
        {
            SyncedBodyHash = ParagraphLockDocument.ComputeBodyHash(body),
            LockedParagraphs =
            [
                new LockedParagraphAnchor
                {
                    LineIndex = 0,
                    Text = "ロックされた段落の冗長な表現です。"
                }
            ]
        };

        var suggestions = new List<RedundancySuggestion>
        {
            new()
            {
                BeforeText = "ロックされた段落の冗長な表現です。",
                AfterText = "ロック段落を書き換えた文。",
                Reason = "ロック段落テスト"
            },
            new()
            {
                BeforeText = "未ロック段落の重複した描写です。",
                AfterText = "未ロック段落の簡潔な描写です。",
                Reason = "未ロック段落テスト"
            },
            new()
            {
                BeforeText = "{{ILLUSTRATION:ill-001}}",
                AfterText = "マーカーを消そうとする不正提案",
                Reason = "マーカー改変テスト"
            }
        };

        var result = RedundancyAutoApplyService.ApplySafeSuggestions(body, suggestions, revisionState);

        Assert.Equal(1, result.AppliedCount);
        Assert.Equal(1, result.SkippedLockedCount);
        Assert.Contains("ロックされた段落の冗長な表現です。", result.UpdatedBodyText);
        Assert.Contains("未ロック段落の簡潔な描写です。", result.UpdatedBodyText);
        Assert.Contains("{{ILLUSTRATION:ill-001}}", result.UpdatedBodyText);
        Assert.Equal(2, result.RemainingSuggestions.Count);
    }

    [Fact]
    public async Task PerEpisodeComfyUiDispatch_DispatchesPreviouslyApprovedAndNewSlots_AndPreventsDuplicateOnCrashResume()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);
        var comfyDir = Path.Combine(_root, "comfy-dispatcher-data");
        Directory.CreateDirectory(comfyDir);

        var settings = CreateOllamaSettings(comfyDir);
        repo.SaveSettings(settings);

        var novel = CreateNovelWithUnwrittenEpisodes(repo, "ComfyUI連携作品", 1, out var episodes);
        var ep = episodes[0];

        // Pre-existing approved ungenerated illustration slot WITHOUT ComfyUiPrompt
        var preApprovedSlot = new IllustrationSlot
        {
            Id = "ill-prev01",
            Title = "事前承認シーン",
            Prompt = "夕暮れの校舎",
            ComfyUiPrompt = string.Empty,
            Status = IllustrationStatus.Approved
        };
        ep.Illustrations.Add(preApprovedSlot);
        repo.SaveEpisode(novel, ep);

        var fakeAi = new FakeMultiBatchAiService();
        var runner = new BatchWritingRunner(paths, repo, fakeAi, new FakeOllamaClient());

        var options = new BatchExecutionOptions
        {
            RunRedundancyCheck = false,
            RunConsistencyCheck = false,
            RunIllustrationProposal = true,
            GenerateComfyUiPrompt = true,
            AutoApproveIllustrations = true,
            DispatchToComfyUi = true,
            ComfyUiDispatchCount = 1
        };

        var preFlight = await runner.ValidatePreFlightAsync(novel, episodes, [ep.Id], settings);
        Assert.True(preFlight.CanStart);
        var state = runner.CreateInitialRunState(novel, episodes, preFlight, options);

        // Simulate abrupt stop right AFTER the 1st ComfyUI slot is persisted to batch-state.json!
        using var stopAfterSlot1Cts = new CancellationTokenSource();
        var comfySlotSaves = 0;
        Action<NovelProject, BatchRunState> stopOnFirstComfySlot = (n, st) =>
        {
            repo.SaveBatchRunState(n, st);
            var prog = st.Episodes.Single();
            if (comfySlotSaves == 0 && prog.ComfyUiDispatchedSlotIds.Count == 1)
            {
                comfySlotSaves++;
                stopAfterSlot1Cts.Cancel();
            }
        };

        var interruptedState = await runner.RunAsync(
            novel,
            episodes,
            state,
            settings,
            isPauseRequested: () => false,
            saveStateAction: stopOnFirstComfySlot,
            ct: stopAfterSlot1Cts.Token);

        Assert.Equal(1, comfySlotSaves);
        Assert.Equal(BatchRunStatus.Canceled, interruptedState.Status);

        // Exactly 1 instruction JSON was published before crash
        var publishedBeforeResume = Directory.GetFiles(comfyDir, "*.json");
        Assert.Single(publishedBeforeResume);

        // Reload saved state & resume -> MUST dispatch ONLY the 2nd slot (zero duplicate for slot 1!)
        var reloadedState = repo.LoadBatchRunState(novel);
        Assert.NotNull(reloadedState);
        Assert.Single(reloadedState!.Episodes[0].ComfyUiDispatchedSlotIds);
        Assert.False(reloadedState.Episodes[0].ComfyUiDispatchDone);

        var inspect = runner.InspectResumeState(novel, episodes, reloadedState);
        Assert.True(inspect.CanResume);
        Assert.Equal(BatchStage.DispatchingComfyUi, inspect.NextStage);

        var resumedState = await runner.RunAsync(
            novel,
            episodes,
            reloadedState,
            settings,
            isPauseRequested: () => false);

        Assert.Equal(BatchRunStatus.Completed, resumedState.Status);
        Assert.True(resumedState.Episodes[0].ComfyUiDispatchDone);
        Assert.Equal(2, resumedState.Episodes[0].ComfyUiDispatchedSlotIds.Count);

        // Exactly 2 instruction JSON files total (1 previously approved + 1 newly auto-approved, ZERO duplicates!)
        var publishedAfterResume = Directory.GetFiles(comfyDir, "*.json");
        Assert.Equal(2, publishedAfterResume.Length);

        // Both slots are now Queued and have non-empty ComfyUiPrompt
        Assert.Equal(2, ep.Illustrations.Count);
        Assert.All(ep.Illustrations, slot =>
        {
            Assert.Equal(IllustrationStatus.Queued, slot.Status);
            Assert.False(string.IsNullOrWhiteSpace(slot.ComfyUiPrompt));
        });

        // Verify per-stage timing telemetry was automatically persisted to batch-timing-history.json
        var timingHistory = repo.LoadBatchTimingHistory();
        Assert.Contains(timingHistory.Samples, s => s.Stage == BatchStage.DraftingBody && s.ModelName == settings.OllamaModel);
        Assert.Contains(timingHistory.Samples, s => s.Stage == BatchStage.ExtractingHandover && s.ModelName == settings.OllamaModel);
        Assert.Contains(timingHistory.Samples, s => s.Stage == BatchStage.ProposingIllustrations && s.ModelName == settings.OllamaModel);
        Assert.Contains(timingHistory.Samples, s => s.Stage == BatchStage.DispatchingComfyUi && s.ModelName == settings.OllamaModel);
    }

    [Fact]
    public async Task ExplorerNavigation_IncludesBatchInLastNovelScopeTab_OpensPrepareOnNovelOrChapter_AndPreservesSubTabOnTopTabClick()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);
        repo.SaveSettings(CreateOllamaSettings());

        var novelA = CreateNovelWithUnwrittenEpisodes(repo, "ナビ作品A", 1, out var epsA);
        repo.SaveEpisode(novelA, epsA[0]);
        var novelB = CreateNovelWithUnwrittenEpisodes(repo, "ナビ作品B", 1, out var epsB);
        repo.SaveEpisode(novelB, epsB[0]);

        var vm = new MainViewModel(paths, aiService: new FakeMultiBatchAiService(), ollamaClient: new FakeOllamaClient());
        await vm.LoadWorkspaceAsync();

        var nodeA = vm.ExplorerTreeRoots.Single(n => n.Novel?.Id == novelA.Id);
        var nodeB = vm.ExplorerTreeRoots.Single(n => n.Novel?.Id == novelB.Id);
        var chBNode = nodeB.Children.Single(c => c.Kind == ExplorerNodeKind.Chapter);
        var epBNode = chBNode.Children.Single(e => e.Episode?.Id == epsB[0].Id);

        // Enter Batch -> Execute
        vm.ActiveTab = "Batch";
        vm.ActiveBatchSubTab = "Execute";
        Assert.Equal("Batch", vm.LastNovelScopeTab);

        // Clicking Novel A in tree -> opens Batch -> Prepare for Novel A
        vm.ActivateTreeNode(nodeA);
        Assert.Equal(novelA.Id, vm.SelectedNovel?.Id);
        Assert.Equal("Batch", vm.ActiveTab);
        Assert.True(vm.IsBatchPrepareActive);
        Assert.Equal(novelA.Id, vm.CurrentBatchPlanDraft?.NovelId);

        // Clicking an episode -> opens LastEpisodeScopeTab (Revision)
        vm.ActiveTab = "Revision";
        vm.ActivateTreeNode(epBNode);
        Assert.Equal(epsB[0].Id, vm.SelectedEpisode?.Id);
        Assert.Equal("Revision", vm.ActiveTab);

        // Clicking Chapter of Novel B -> returns to Batch -> Prepare for Novel B
        vm.ActivateTreeNode(chBNode);
        Assert.Equal(novelB.Id, vm.SelectedNovel?.Id);
        Assert.Equal("Batch", vm.ActiveTab);
        Assert.True(vm.IsBatchPrepareActive);
        Assert.Equal(novelB.Id, vm.CurrentBatchPlanDraft?.NovelId);

        // Switch to Execute, view an episode, then click top Batch tab -> preserves Execute!
        vm.ActiveBatchSubTab = "Execute";
        vm.ActivateTreeNode(epBNode);
        Assert.Equal("Revision", vm.ActiveTab);
        vm.ActiveTab = "Batch";
        Assert.True(vm.IsBatchExecuteActive);
    }

    [Fact]
    public void BatchErrorClassifier_DistinguishesGlobalVsNovelSpecificErrors()
    {
        Assert.Equal(BatchErrorSeverity.GlobalHalt, BatchErrorClassifier.Classify(new HttpRequestException("Connection refused")));
        Assert.Equal(BatchErrorSeverity.GlobalHalt, BatchErrorClassifier.Classify(null, "HTTP 429 rate limit exceeded"));
        Assert.Equal(BatchErrorSeverity.GlobalHalt, BatchErrorClassifier.Classify(new IOException("There is not enough space on the disk.") { HResult = unchecked((int)0x80070070) }));
        Assert.Equal(BatchErrorSeverity.NovelSpecific, BatchErrorClassifier.Classify(new InvalidOperationException("JSONの解析に失敗しました")));
    }

    [Fact]
    public void BatchWritingView_SubTabSwitching_SmokeTestOnStaThread()
    {
        Exception? captured = null;
        var thread = new Thread(() =>
        {
            try
            {
                if (System.Windows.Application.Current is null)
                {
                    var app = new System.Windows.Application
                    {
                        ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown
                    };
                    app.Resources.MergedDictionaries.Add(new System.Windows.ResourceDictionary
                    {
                        Source = new Uri("pack://application:,,,/AINovelGarden;component/Themes/LightColors.xaml", UriKind.Absolute)
                    });
                    app.Resources.MergedDictionaries.Add(new System.Windows.ResourceDictionary
                    {
                        Source = new Uri("pack://application:,,,/AINovelGarden;component/Themes/NovelGardenTheme.xaml", UriKind.Absolute)
                    });
                }

                var paths = new PortablePathService(_root);
                var vm = new MainViewModel(paths, aiService: new FakeMultiBatchAiService(), ollamaClient: new FakeOllamaClient());
                var view = new BatchWritingView { DataContext = vm };
                view.Measure(new System.Windows.Size(1280, 800));

                Assert.True(vm.IsBatchPrepareActive);
                Assert.False(vm.IsBatchExecuteActive);

                vm.SwitchBatchSubTabCommand.Execute("Execute");
                Assert.False(vm.IsBatchPrepareActive);
                Assert.True(vm.IsBatchExecuteActive);

                vm.SwitchBatchSubTabCommand.Execute("Prepare");
                Assert.True(vm.IsBatchPrepareActive);
                Assert.NotNull(view);
            }
            catch (Exception ex)
            {
                captured = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        Assert.Null(captured);
    }

    private sealed class FakeOllamaClient : IOllamaClient
    {
        public Task<OllamaConnectionTestResult> TestConnectionAsync(AppSettings settings, CancellationToken ct = default) =>
            Task.FromResult(new OllamaConnectionTestResult(
                true,
                "0.6.0",
                [new OllamaModelInfo("gemma4:12b", 8L * 1024 * 1024 * 1024, "12B", "Q4_K_M", "gemma4")],
                "Connected"));

        public Task<IReadOnlyList<OllamaModelInfo>> ListModelsAsync(AppSettings settings, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<OllamaModelInfo>>([new OllamaModelInfo("gemma4:12b", 8L * 1024 * 1024 * 1024, "12B", "Q4_K_M", "gemma4")]);

        public Task<OllamaModelContextInfo?> GetModelContextInfoAsync(AppSettings settings, string modelName, CancellationToken ct = default) =>
            Task.FromResult<OllamaModelContextInfo?>(new OllamaModelContextInfo(65536, settings.OllamaContextLength));

        public Task<OllamaChatResult> GenerateChatAsync(AppSettings settings, OllamaChatRequest request, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task UnloadModelAsync(AppSettings settings, CancellationToken ct = default) => Task.CompletedTask;
        public void InvalidateModelInfoCache() { }
    }

    private sealed class FakeMultiBatchAiService : INovelAiService
    {
        public List<EpisodeDraftRequest> DraftCalls { get; } = [];
        public string? ThrowOnNovelTitle { get; set; }
        public Func<Exception>? ExceptionFactory { get; set; }

        public Task<BatchOutlineProposalResult> ProposeBatchOutlineAsync(BatchOutlineProposalRequest request, AppSettings settings, CancellationToken ct = default)
        {
            var eps = new List<BatchOutlineProposalEpisode>();
            for (var i = 1; i <= request.EpisodeCountToAdd; i++)
            {
                eps.Add(new BatchOutlineProposalEpisode
                {
                    ChapterTitle = request.TargetChapter?.DisplayTitle ?? "第一章",
                    Title = $"提案話{i}",
                    OutlineMemo = $"提案話{i}の具体的な展開と結末。",
                    TargetWordCount = request.DefaultTargetWordCount
                });
            }
            return Task.FromResult(new BatchOutlineProposalResult { Summary = "構成案", Episodes = eps });
        }

        public Task<BatchSingleEpisodeReproposalResult> ReproposeBatchEpisodeAsync(BatchSingleEpisodeReproposalRequest request, AppSettings settings, CancellationToken ct = default) =>
            Task.FromResult(new BatchSingleEpisodeReproposalResult { Title = "再提案", OutlineMemo = "再提案あらすじ", TargetWordCount = 2000 });

        public Task<EpisodeDraftResult> DraftEpisodeAsync(EpisodeDraftRequest request, AppSettings settings, CancellationToken ct = default)
        {
            DraftCalls.Add(request);
            if (!string.IsNullOrWhiteSpace(ThrowOnNovelTitle) &&
                string.Equals(request.Novel.Title, ThrowOnNovelTitle, StringComparison.Ordinal) &&
                ExceptionFactory is not null)
            {
                throw ExceptionFactory();
            }

            return Task.FromResult(new EpisodeDraftResult
            {
                Title = request.EpisodeTitleHint,
                BodyText = "朝の光が窓から差し込んだ。\n主人公は静かに扉を開けた。",
                Summary = $"要約:{request.EpisodeTitleHint}",
                KeyEventsAndChanges = $"変化:{request.EpisodeTitleHint}",
                NewSettingCandidates = []
            });
        }

        public Task<EpisodeAnalysisResult> AnalyzeEpisodeAndExtractSettingsAsync(NovelProject novel, NovelEpisode episode, AppSettings settings, CancellationToken ct = default) =>
            Task.FromResult(new EpisodeAnalysisResult { Summary = "要約", KeyEventsAndChanges = "変化", Candidates = [] });

        public Task<RedundancyCheckResult> CheckRedundancyAsync(RedundancyCheckRequest request, AppSettings settings, CancellationToken ct = default) =>
            Task.FromResult(new RedundancyCheckResult { Summary = "OK", CheckedBodySnapshot = request.CurrentEpisode.BodyText, Suggestions = [] });

        public Task<ConsistencyCheckResult> CheckConsistencyAsync(NovelProject novel, IReadOnlyList<NovelEpisode> targetEpisodes, AppSettings settings, CancellationToken ct = default) =>
            Task.FromResult(new ConsistencyCheckResult { Summary = "OK", Issues = [] });

        public Task<ConsistencyCheckResult> CheckConsistencyAsync(NovelProject novel, IReadOnlyList<NovelEpisode> targetEpisodes, IReadOnlyList<NovelEpisode>? precedingContextEpisodes, AppSettings settings, CancellationToken ct = default) =>
            Task.FromResult(new ConsistencyCheckResult { Summary = "OK", Issues = [] });

        public Task<IllustrationProposalResult> ProposeIllustrationsAsync(NovelProject novel, NovelEpisode episode, IReadOnlyList<ReferenceAsset> availableAssets, AppSettings settings, CancellationToken ct = default) =>
            Task.FromResult(new IllustrationProposalResult
            {
                Proposals =
                [
                    new IllustrationProposalItem
                    {
                        Title = "扉を開く朝",
                        PlacementDescription = "冒頭",
                        InsertAfterLine = "朝の光が窓から差し込んだ。",
                        Purpose = "朝の雰囲気",
                        Prompt = "朝の光の中で扉を開く少女",
                        ComfyUiPrompt = "1girl, opening wooden door, morning sunlight, warm indoor light",
                        Caption = "新しい朝の始まり",
                        AspectRatio = "16:9"
                    }
                ]
            });

        public Task<string> GenerateComfyUiPromptAsync(NovelProject novel, NovelEpisode episode, IllustrationSlot slot, AppSettings settings, CancellationToken ct = default) =>
            Task.FromResult("1girl, sunset school building, orange sky, anime illustration");

        public Task<EpisodeContinueResult> ContinueEpisodeAsync(EpisodeContinueRequest request, AppSettings settings, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<EpisodeRevisionResult> ReviseEpisodeAsync(EpisodeRevisionRequest request, AppSettings settings, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<ConsultationResult> ConsultStoryAsync(ConsultationRequest request, AppSettings settings, CancellationToken ct = default) => throw new NotImplementedException();
    }
}
