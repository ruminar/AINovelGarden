using System.IO;
using AINovelGarden.Models;
using AINovelGarden.Services;
using AINovelGarden.ViewModels;
using Xunit;

namespace AINovelGarden.Tests;

public sealed class PlotGrowthTests : IDisposable
{
    private readonly string _root;

    public PlotGrowthTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "AINovelGarden_PlotGrowthTests_" + Guid.NewGuid().ToString("N")[..8]);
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

    private static NovelProject CreateNovel(WorkspaceRepository repo, string title = "プロット育成テスト")
    {
        var novel = new NovelProject
        {
            Title = title,
            Genre = "学園コメディ",
            Synopsis = "既存あらすじ",
            Chapters = [new NovelChapter { Order = 0, ChapterNumber = 1, Title = "第一章" }]
        };
        repo.SaveNovel(novel, []);
        return novel;
    }

    [Theory]
    [InlineData(4096, 1500, 3, 5)]
    [InlineData(8192, 2000, 6, 10)]
    [InlineData(16384, 3000, 8, 12)]
    [InlineData(32768, 3000, 10, 15)]
    [InlineData(65536, 3000, 12, 20)]
    public void NovelScaleEstimator_OllamaContextLengths_ProduceMonotonicRecommendations(
        int ctx, int expectedWords, int minRecEp, int maxRecEp)
    {
        var settings = new AppSettings
        {
            TextAiProvider = TextAiProviderKind.Ollama,
            OllamaModel = "gemma4:12b",
            OllamaContextLength = ctx
        };
        var novel = new NovelProject { Title = "規模算出テスト" };

        var est = NovelScaleEstimator.Estimate(settings, novel, languageCode: "ja");

        Assert.Equal(ctx, est.EffectiveContextLength);
        Assert.Equal(expectedWords, est.RecommendedWordsPerEpisode);
        Assert.InRange(est.RecommendedEpisodeCount, minRecEp, maxRecEp);
        Assert.True(est.MaxEpisodesCompressedSummaries >= est.MaxEpisodesAllSummaries);
        Assert.True(est.MaxEpisodesFullBodySingleCall >= 1);
    }

    [Fact]
    public void NovelScaleEstimator_EvaluatesFeasibilityLevels_MaxTokens_LanguageRatio_AndOfflineFallback()
    {
        var novel = new NovelProject { Title = "適合度テスト" };

        // 1. Comfortable vs Compact vs Overcrowded at 8192 ctx
        var settings8k = new AppSettings
        {
            TextAiProvider = TextAiProviderKind.Ollama,
            OllamaModel = "qwen3:8b",
            OllamaContextLength = 8192
        };
        var estComfy = NovelScaleEstimator.Estimate(settings8k, novel, requestedWordsPerEpisode: 2000, requestedEpisodeCount: 2, languageCode: "ja");
        Assert.Equal(ScaleFeasibilityLevel.Comfortable, estComfy.FeasibilityLevel);

        var estOver = NovelScaleEstimator.Estimate(settings8k, novel, requestedWordsPerEpisode: 5000, requestedEpisodeCount: 60, languageCode: "ja");
        Assert.Equal(ScaleFeasibilityLevel.Overcrowded, estOver.FeasibilityLevel);

        // 2. OllamaMaxTokens constraint limits output -> Overcrowded when uncapped RequiredOutputTokens exceeds num_predict
        var settingsSmallPredict = new AppSettings
        {
            TextAiProvider = TextAiProviderKind.Ollama,
            OllamaModel = "gemma4:12b",
            OllamaContextLength = 32768,
            OllamaMaxTokens = 2000
        };
        var estPredictFail = NovelScaleEstimator.Estimate(settingsSmallPredict, novel, requestedWordsPerEpisode: 3000, requestedEpisodeCount: 8, languageCode: "ja");
        Assert.Equal(ScaleFeasibilityLevel.Overcrowded, estPredictFail.FeasibilityLevel);
        Assert.True(estPredictFail.RequiredOutputTokens > 2000);
        Assert.True(estPredictFail.RecommendedWordsPerEpisode <= 1500);

        // 3. English (Latin ~0.25-0.30 tok/char) fits more episodes than Japanese (CJK ~0.80-1.10 tok/char) at same context
        var estJa = NovelScaleEstimator.Estimate(settings8k, novel, requestedWordsPerEpisode: 2000, requestedEpisodeCount: 8, languageCode: "ja");
        var estEn = NovelScaleEstimator.Estimate(settings8k, novel, requestedWordsPerEpisode: 2000, requestedEpisodeCount: 8, languageCode: "en");
        Assert.True(estEn.MaxEpisodesAllSummaries >= estJa.MaxEpisodesAllSummaries);
        Assert.True(estEn.EstimatedTokensAtFinalEpisode < estJa.EstimatedTokensAtFinalEpisode);

        // 4. Offline fallback uses DefaultOllamaFallbackContextLength safely
        var settingsAuto = new AppSettings
        {
            TextAiProvider = TextAiProviderKind.Ollama,
            OllamaModel = "gemma4:12b",
            OllamaContextLength = null
        };
        var estOffline = NovelScaleEstimator.Estimate(settingsAuto, novel, ollamaModelInfo: null, runningOllamaContextLength: null, isOfflineFallback: true, languageCode: "ja");
        Assert.True(estOffline.IsOfflineFallback);
        Assert.True(estOffline.UsedFallbackContext);
        Assert.Equal(AppSettings.DefaultOllamaFallbackContextLength, estOffline.EffectiveContextLength);
    }

    [Fact]
    public async Task ContextResolutionAndTokenRates_UnifyNativeVsEffectiveCtx_Allow60kGemma4Check_AndBlockTrueOverflow()
    {
        // 1. NEVER confuse model's native theoretical context_length (262144) with active Ollama num_ctx when unset!
        var unsetSettings = new AppSettings
        {
            TextAiProvider = TextAiProviderKind.Ollama,
            OllamaModel = "gemma4:12b",
            OllamaContextLength = null
        };
        var gemmaShowInfo = new OllamaModelContextInfo(NativeContextLength: 262144, ModelfileNumCtx: null);

        var resolvedFallback = OllamaClient.ResolveEffectiveContextLength(unsetSettings, gemmaShowInfo, runningContextLength: null);
        Assert.Equal(AppSettings.DefaultOllamaFallbackContextLength, resolvedFallback.EffectiveContextLength);
        Assert.True(resolvedFallback.UsedFallbackDefault);

        var estWithUnset = NovelScaleEstimator.Estimate(unsetSettings, new NovelProject { Title = "空欄テスト" }, ollamaModelInfo: gemmaShowInfo);
        Assert.Equal(resolvedFallback.EffectiveContextLength, estWithUnset.EffectiveContextLength);

        // When /api/ps reports a live running context_length, BOTH use it
        var resolvedRunning = OllamaClient.ResolveEffectiveContextLength(unsetSettings, gemmaShowInfo, runningContextLength: 32768);
        Assert.Equal(32768, resolvedRunning.EffectiveContextLength);
        var estWithRunning = NovelScaleEstimator.Estimate(unsetSettings, new NovelProject { Title = "実行中テスト" }, ollamaModelInfo: gemmaShowInfo, runningOllamaContextLength: 32768);
        Assert.Equal(32768, estWithRunning.EffectiveContextLength);

        // When configured num_ctx exceeds nativeMax, BOTH cap at nativeMax
        var hugeSettings = new AppSettings { TextAiProvider = TextAiProviderKind.Ollama, OllamaModel = "gemma4:12b", OllamaContextLength = 500000 };
        var resolvedCapped = OllamaClient.ResolveEffectiveContextLength(hugeSettings, gemmaShowInfo);
        Assert.Equal(262144, resolvedCapped.EffectiveContextLength);
        Assert.False(string.IsNullOrWhiteSpace(resolvedCapped.Warning));
        var estCapped = NovelScaleEstimator.Estimate(hugeSettings, new NovelProject { Title = "上限キャップテスト" }, ollamaModelInfo: gemmaShowInfo);
        Assert.Equal(262144, estCapped.EffectiveContextLength);

        // 2. Model-family token rates: gemma4 uses 0.80 CJK, qwen3 uses 0.85 CJK, unknown model stays conservative 1.10 CJK
        Assert.Equal(0.80, OllamaClient.GetTokenRatesForModel("gemma4:12b").CjkTokensPerChar);
        Assert.Equal(0.85, OllamaClient.GetTokenRatesForModel("qwen3:14b").CjkTokensPerChar);
        Assert.Equal(1.10, OllamaClient.GetTokenRatesForModel("custom-unknown-llm:7b").CjkTokensPerChar);

        // 3. Story Bible shared token count includes TimelineEvents & Hinted foreshadowings without +64 per-card inflation!
        var richNovel = new NovelProject { Title = "設定網羅テスト" };
        richNovel.Bible.TimelineEvents.Add(new TimelineEvent { IsEnabled = true, EpisodeLabel = "第1話", Title = "大事件", Description = new string('あ', 400), CharacterChanges = new string('い', 200) });
        richNovel.Bible.Foreshadowings.Add(new ForeshadowingEntry { Status = ForeshadowingStatus.Hinted, Title = "示唆済み伏線", Description = new string('う', 400), ResolutionNotes = new string('え', 200) });
        var coreText = StoryBibleService.BuildCoreBibleTextForTokenEstimate(richNovel);
        Assert.Contains("大事件", coreText);
        Assert.Contains("示唆済み伏線", coreText);
        Assert.Contains(new string('え', 20), coreText);

        // 4. 60,000-char Japanese All-Episodes Consistency Check MUST pass pre-flight on gemma4:12b @ num_ctx=65536!
        var settings64k = new AppSettings
        {
            TextAiProvider = TextAiProviderKind.Ollama,
            OllamaModel = "gemma4:12b",
            OllamaContextLength = 65536
        };
        var consistency60kPrompt = new string('あ', 60000);
        var est60k = OllamaClient.EstimateTokenCount(consistency60kPrompt, "gemma4:12b");
        Assert.InRange(est60k, 45000, 52000); // Comfortably below 65,536 while maintaining ~25% safety margin over ~39.8k actual!

        var est64kScale = NovelScaleEstimator.Estimate(settings64k, new NovelProject { Title = "64kテスト" }, ollamaModelInfo: gemmaShowInfo, requestedWordsPerEpisode: 3000, requestedEpisodeCount: 20, languageCode: "ja");
        Assert.Equal(ScaleFeasibilityLevel.Comfortable, est64kScale.FeasibilityLevel);
        Assert.True(est64kScale.MaxEpisodesFullBodySingleCall >= 18); // ~20-21 episodes full-body single call!
        Assert.True(est64kScale.MaxEpisodesAllSummaries > est64kScale.MaxEpisodesFullBodySingleCall);

        // 5. True overflow (95,000 chars @ num_ctx=65536) MUST throw OllamaContextOverflowException BEFORE sending!
        var chatCalledOnOverflow = false;
        using var httpOverflow = new System.Net.Http.HttpClient(new InlineStubHttpHandler(req =>
        {
            if (req.RequestUri!.AbsolutePath == "/api/show")
                return InlineStubHttpHandler.Json("""{"model_info":{"gemma4.context_length":262144}}""");
            chatCalledOnOverflow = true;
            return InlineStubHttpHandler.Json("""{"message":{"role":"assistant","content":"ok"},"done":true,"done_reason":"stop","prompt_eval_count":100}""");
        }));
        var clientOverflow = new OllamaClient(httpOverflow);
        await Assert.ThrowsAsync<OllamaContextOverflowException>(() =>
            clientOverflow.GenerateChatAsync(settings64k, new OllamaChatRequest { Prompt = new string('あ', 95000) }));
        Assert.False(chatCalledOnOverflow);

        // 6. Server-side silent truncation (prompt_eval_count >= effectiveContextLength) MUST throw OllamaContextOverflowException!
        using var httpServerTrunc = new System.Net.Http.HttpClient(new InlineStubHttpHandler(req =>
        {
            if (req.RequestUri!.AbsolutePath == "/api/show")
                return InlineStubHttpHandler.Json("""{"model_info":{"gemma4.context_length":262144}}""");
            return InlineStubHttpHandler.Json("""{"message":{"role":"assistant","content":"truncated"},"done":true,"done_reason":"stop","prompt_eval_count":65536,"eval_count":10}""");
        }));
        var clientServerTrunc = new OllamaClient(httpServerTrunc);
        await Assert.ThrowsAsync<OllamaContextOverflowException>(() =>
            clientServerTrunc.GenerateChatAsync(settings64k, new OllamaChatRequest { Prompt = consistency60kPrompt }));

        // 7. Normal 60k prompt where server reports actual ~39,814 tokens succeeds cleanly!
        using var http60kOk = new System.Net.Http.HttpClient(new InlineStubHttpHandler(req =>
        {
            if (req.RequestUri!.AbsolutePath == "/api/show")
                return InlineStubHttpHandler.Json("""{"model_info":{"gemma4.context_length":262144}}""");
            return InlineStubHttpHandler.Json("""{"message":{"role":"assistant","content":"{\"summary\":\"OK\",\"issues\":[]}"},"done":true,"done_reason":"stop","prompt_eval_count":39814,"eval_count":20}""");
        }));
        var client60kOk = new OllamaClient(http60kOk);
        var okRes = await client60kOk.GenerateChatAsync(settings64k, new OllamaChatRequest { Prompt = consistency60kPrompt });
        Assert.Equal(39814, okRes.PromptEvalCount);
    }

    [Fact]
    public void PlotGrowthService_ManagesBeatsRejectionMemoryProgressAndLockedCharacterProtection()
    {
        var session = new PlotGrowthSession
        {
            CoreSeedPlot = "DeepSeekちゃんが中学校の入学式にランドセルで登校し、猫を出して切り抜ける",
            ScaleTarget = new PlotScaleTarget { TargetWordsPerEpisode = 3000, TargetEpisodeCount = 10 }
        };

        PlotGrowthService.EnsureCoreSeedBeat(session);
        PlotGrowthService.EnsureCoreSeedBeat(session); // idempotent
        Assert.Single(session.Beats);
        Assert.True(session.Beats[0].IsCoreSeed);
        var coreId = session.Beats[0].Id;

        // Adopt proposal anchored BEFORE core seed
        var prequelProposal = new PlotBeatProposal
        {
            Title = "入学式前夜の準備ミス",
            Summary = "新品の通学カバンを買い忘れてランドセルを磨いてしまう",
            StoryValue = "ランドセル登校の自然な原因を作る",
            Angle = PlotExpansionAngle.EveOrPreparation,
            ArcStage = PlotArcStage.Opening,
            EstimatedEpisodes = 1.0,
            InsertAnchorBeatId = coreId,
            InsertPosition = PlotInsertPosition.Before
        };
        var adoptedBefore = PlotGrowthService.AdoptBeatProposal(session, prequelProposal);
        Assert.Equal(PlotProposalStatus.Adopted, prequelProposal.Status);
        Assert.Equal(2, session.Beats.Count);
        Assert.Equal(adoptedBefore.Id, session.Beats[0].Id);
        Assert.Equal(coreId, session.Beats[1].Id);

        // Reject a proposal -> recorded in rejection memory
        var rejectedProposal = new PlotBeatProposal
        {
            Title = "宇宙人が襲来する",
            Summary = "急にSF展開になる"
        };
        PlotGrowthService.RejectBeatProposal(session, rejectedProposal);
        Assert.Equal(PlotProposalStatus.Rejected, rejectedProposal.Status);
        Assert.Single(session.RejectedProposalNotes);
        Assert.Contains("宇宙人が襲来する", session.RejectedProposalNotes[0]);

        // Progress summary detects underfed volume (2 / 10)
        var progress = PlotGrowthService.ComputeProgress(session);
        Assert.Equal(2.0, progress.CurrentEpisodes);
        Assert.Equal(8.0, progress.MissingEpisodes);
        Assert.True(progress.IsUnderfed);
        Assert.Equal(5, progress.StageBalances.Count);

        // New character proposal adoption & Consultation Mode sync (protecting locked card!)
        var consult = new ConsultationSession();
        var lockedChar = new ConceptCharacterCard
        {
            Name = "風紀委員・黒鉄",
            Role = "既存確定ロール",
            Personality = "確定済みの厳格さ",
            IsConfirmed = true
        };
        consult.Concept.Characters.Add(lockedChar);

        var lockedCharProp = new PlotCharacterProposal
        {
            Name = "風紀委員・黒鉄",
            Role = "AIが書き換えようとしたロール",
            Personality = "別性格",
            StoryImpact = "対立軸"
        };
        PlotGrowthService.AdoptCharacterProposal(session, lockedCharProp, consult);
        // Locked card in Consultation Mode must remain untouched!
        Assert.Equal("既存確定ロール", lockedChar.Role);
        Assert.Equal("確定済みの厳格さ", lockedChar.Personality);

        // Brand-new character proposal creates an unlocked card in Consultation Mode and links ID
        var newCharProp = new PlotCharacterProposal
        {
            Name = "茶トラのタマ",
            Role = "ランドセルの住猫",
            Personality = "ふてぶてしいが空気を読む",
            StoryImpact = "窮地を毎回ひっくり返す"
        };
        var adoptedNewChar = PlotGrowthService.AdoptCharacterProposal(session, newCharProp, consult);
        Assert.False(string.IsNullOrWhiteSpace(adoptedNewChar.LinkedConceptCharacterId));
        var syncedCard = consult.Concept.Characters.Single(c => c.Id == adoptedNewChar.LinkedConceptCharacterId);
        Assert.False(syncedCard.IsConfirmed);
        Assert.Equal("茶トラのタマ", syncedCard.Name);
        Assert.Equal("ランドセルの住猫", syncedCard.Role);
    }

    [Fact]
    public void PlotGrowthService_ApplyHandoff_ExecutesAllThreeRoutesSafelyAndProtectsWrittenEpisodesAndLockedChapters()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);
        var novel = CreateNovel(repo, "三ルート引き渡しテスト");

        // Create an existing WRITTEN episode on disk, then unload its body (IsBodyLoaded == false)
        var existingCh = novel.Chapters[0];
        var writtenEp = new NovelEpisode
        {
            NovelId = novel.Id,
            ChapterId = existingCh.Id,
            EpisodeNumber = 1,
            SortOrder = 0,
            Title = "第1話 既存本文あり",
            BodyText = "これは既に執筆済みの大切な原稿本文です。"
        };
        repo.SaveEpisode(novel, writtenEp);
        var loadedMetadataOnly = repo.LoadEpisodesForNovel(novel, loadBodies: false);
        Assert.False(loadedMetadataOnly[0].IsBodyLoaded);

        // Consultation session with a LOCKED chapter of the same title
        var consult = new ConsultationSession { NovelId = novel.Id };
        consult.Concept.ChapterPlans.Add(new ConceptChapterPlan
        {
            Title = "第1章 確定済みの章",
            Summary = "変更してはいけない確定章",
            IsConfirmed = true,
            Episodes = [new ConceptEpisodeOutline { Title = "確定話", OutlineMemo = "変更不可", IsConfirmed = true }]
        });
        repo.SaveConsultationSession(novel, consult, "# concept");

        // Plot Growth session with organized structure + adopted character
        var plotSession = new PlotGrowthSession
        {
            NovelId = novel.Id,
            CoreSeedPlot = "ランドセルと猫の中学生活",
            ScaleTarget = new PlotScaleTarget { TargetWordsPerEpisode = 2500, TargetEpisodeCount = 4 },
            AdoptedCharacters =
            [
                new PlotGrowthCharacter
                {
                    Name = "隣の席のミカ",
                    Role = "クラスメイト",
                    Personality = "ツッコミ役",
                    StoryImpact = "最初の友人になる"
                }
            ],
            OrganizedStructure = new PlotChapterStructureDraft
            {
                Summary = "全2章構成",
                Chapters =
                [
                    new ConceptChapterPlan
                    {
                        Order = 0,
                        Title = "第1章 確定済みの章",
                        Summary = "上書き試行",
                        Episodes = [new ConceptEpisodeOutline { Order = 0, Title = "上書き案", OutlineMemo = "上書き試行", TargetWordCount = 2500 }]
                    },
                    new ConceptChapterPlan
                    {
                        Order = 1,
                        Title = "第2章 入学式と猫",
                        Summary = "ランドセル事件から新生活へ",
                        Episodes =
                        [
                            new ConceptEpisodeOutline { Order = 0, Title = "前夜の準備", OutlineMemo = "ランドセルを選ぶ", TargetWordCount = 2500 },
                            new ConceptEpisodeOutline { Order = 1, Title = "入学式の大騒動", OutlineMemo = "猫が出てきて場が和む", TargetWordCount = 2500 }
                        ]
                    }
                ]
            }
        };

        var result = PlotGrowthService.ApplyHandoff(
            repo,
            novel,
            loadedMetadataOnly,
            plotSession,
            consult,
            new PlotGrowthHandoffOptions
            {
                SendToConsultationMode = true,
                SendToBatchDraft = true,
                SendToNovelTree = true,
                SyncAdoptedCharactersToConsultation = true,
                SyncAdoptedCharactersToStoryBible = true
            });

        // 1. Consultation Mode: locked chapter skipped, unlocked chapter added, character synced
        var reloadedConsult = repo.LoadConsultationSession(novel)!;
        Assert.Equal(1, result.SkippedConfirmedConsultationChapters);
        Assert.Equal(1, result.AddedConsultationChapters);
        Assert.Equal(1, result.SyncedConsultationCharacters);
        Assert.Equal("変更してはいけない確定章", reloadedConsult.Concept.ChapterPlans[0].Summary);
        Assert.Contains(reloadedConsult.Concept.ChapterPlans, c => c.Title == "第2章 入学式と猫");
        Assert.Contains(reloadedConsult.Concept.Characters, c => c.Name == "隣の席のミカ");

        // 2. Story Bible character added
        Assert.Equal(1, result.AddedStoryBibleCharacters);
        Assert.Contains(novel.Bible.Characters, c => c.Name == "隣の席のミカ");

        // 3. Batch Writing draft created with DefaultTargetWordCount = 2500
        Assert.True(result.BatchDraftUpdated);
        var batchDraft = repo.LoadBatchPlanDraft(novel)!;
        Assert.Equal(2500, batchDraft.DefaultTargetWordCount);
        Assert.Equal(3, batchDraft.Items.Count);

        // 4. Novel Tree: new chapters & unwritten episodes created, existing written episode body intact!
        Assert.Equal(2, result.AddedTreeChapters);
        Assert.Equal(3, result.AddedTreeEpisodes);
        var existingBodyPath = Path.Combine(paths.GetEpisodeDirectory(novel.FolderName, writtenEp.FolderName), "body.txt");
        Assert.Equal("これは既に執筆済みの大切な原稿本文です。", File.ReadAllText(existingBodyPath));

        // 5. Idempotency: re-running NovelTree handoff does NOT duplicate already-linked chapters/episodes
        var secondResult = PlotGrowthService.ApplyHandoff(
            repo,
            novel,
            loadedMetadataOnly,
            plotSession,
            reloadedConsult,
            new PlotGrowthHandoffOptions
            {
                SendToConsultationMode = false,
                SendToBatchDraft = false,
                SendToNovelTree = true,
                SyncAdoptedCharactersToConsultation = false,
                SyncAdoptedCharactersToStoryBible = true
            });
        Assert.Equal(0, secondResult.AddedTreeChapters);
        Assert.Equal(0, secondResult.AddedTreeEpisodes);
        Assert.Equal(0, secondResult.AddedStoryBibleCharacters);
    }

    [Fact]
    public void PlotGrowthContextBuilder_PreservesTier1AndThrowsOverflowInsteadOfSilentTruncation()
    {
        var novel = new NovelProject { Title = "コンテキストテスト" };
        novel.Bible.WorldSetting = new string('世', 600);

        var consult = new ConsultationSession();
        consult.Concept.EndingPlan.Value = "最後はみんな笑顔で中学2年生へ進級する";
        consult.Concept.EndingPlan.IsConfirmed = true;

        var session = new PlotGrowthSession
        {
            CoreSeedPlot = "ランドセルで入学式に行く",
            IncludeExistingBibleAndConcept = true,
            RejectedProposalNotes = ["[Episode] 却下済みネタ: 宇宙人展開"]
        };
        PlotGrowthService.EnsureCoreSeedBeat(session);
        session.AdoptedCharacters.Add(new PlotGrowthCharacter { Name = "新キャラA", Role = "ライバル" });
        for (var i = 0; i < 8; i++)
        {
            session.Messages.Add(new ConsultationTurn { Role = i % 2 == 0 ? "user" : "assistant", Content = $"履歴ターン {i} " + new string('あ', 120) });
        }

        // Plenty of room -> includes Tier 1, confirmed consult, rejected notes, and recent turns
        var full = PlotGrowthContextBuilder.BuildContext(novel, session, consult, [], "中盤の対立を提案して", 16384);
        Assert.Contains("ランドセルで入学式に行く", full.AssembledContext);
        Assert.Contains("最後はみんな笑顔で中学2年生へ進級する", full.AssembledContext);
        Assert.Contains("却下済みネタ", full.AssembledContext);
        Assert.Contains("新キャラA", full.AssembledContext);
        Assert.True(full.IncludedRecentTurnCount > 0);

        // Very tight context where even Tier 1 cannot fit -> must throw OllamaContextOverflowException
        Assert.Throws<OllamaContextOverflowException>(() =>
            PlotGrowthContextBuilder.BuildContext(novel, session, consult, [], "テスト", 1000));
    }

    [Fact]
    public void StyleGuideOnlyNovelAndConfirmedConceptStyleGuide_PropagateToPlotGrowthAndConsultationContexts()
    {
        // Brand-new novel with ONLY Bible.StyleGuide filled (no synopsis, no world setting, no characters)
        var styleOnlyNovel = new NovelProject
        {
            Title = "叙述トリック検証作品",
            Bible = new StoryBible
            {
                StyleGuide = "あなたはミステリー小説家です。叙述トリックを多用し、読み手の意表を突く記述を意図的に織り交ぜます。"
            }
        };

        var plotSession = new PlotGrowthSession
        {
            NovelId = styleOnlyNovel.Id,
            CoreSeedPlot = "密室事件の謎",
            IncludeExistingBibleAndConcept = true
        };
        var plotCtx = PlotGrowthContextBuilder.BuildContext(styleOnlyNovel, plotSession, null, [], "新エピソードを提案して", 16384);
        Assert.Contains("叙述トリックを多用", plotCtx.AssembledContext);

        var consultSession = new ConsultationSession
        {
            NovelId = styleOnlyNovel.Id,
            SeedPlot = "密室事件の謎",
            IncludeExistingNovelContext = true
        };
        var consultCtx = ConsultationContextBuilder.BuildContext(styleOnlyNovel, consultSession, [], "トリックを相談したい", 16384);
        Assert.Contains("叙述トリックを多用", consultCtx.AssembledContext);

        // Confirmed Concept.StyleGuide in Consultation Mode also propagates to PlotGrowth even when Bible.StyleGuide is empty!
        var emptyBibleNovel = new NovelProject { Title = "空バイブル作品" };
        consultSession.Concept.StyleGuide.Value = "確定済みの夏目漱石調一人称プロンプト";
        consultSession.Concept.StyleGuide.IsConfirmed = true;
        var plotCtxFromConsult = PlotGrowthContextBuilder.BuildContext(emptyBibleNovel, plotSession, consultSession, [], "相談", 16384);
        Assert.Contains("確定済みの夏目漱石調一人称プロンプト", plotCtxFromConsult.AssembledContext);
    }

    [Fact]
    public void NovelAiService_Parsers_HandleValidPlotGrowthAndOrganizeJsonAndResilientErrors()
    {
        const string validConsultJson = """
            {
              "reply": "とても面白い核ですね！対立軸になる新キャラも1人提案します。",
              "diagnosisNote": "中盤とクライマックスが不足しています。",
              "creativeInvitations": [
                "主人公と対立する新キャラクターが欲しいです",
                "入学式前夜に起きた小さな事件を追加しませんか？"
              ],
              "proposals": [
                {
                  "title": "入学式前夜のランドセル磨き",
                  "summary": "通学カバンを買い忘れたことに気づかずランドセルをピカピカに磨く。",
                  "storyValue": "当日のハプニングに説得力と可愛げを与える",
                  "angle": "EveOrPreparation",
                  "arcStage": "Opening",
                  "estimatedEpisodes": 1.0,
                  "insertPosition": "Before",
                  "involvedCharacters": ["DeepSeekちゃん"]
                },
                {
                  "title": "",
                  "summary": ""
                }
              ],
              "characterProposals": [
                {
                  "name": "風紀委員・黒鉄",
                  "reading": "くろがね",
                  "role": "厳格な先輩",
                  "appearance": "黒縁メガネと腕章",
                  "personality": "校則第一だが猫に弱い",
                  "speechStyle": "「校則第3条違反だ！」",
                  "abilities": "校則暗記",
                  "storyImpact": "ランドセルを咎める対立役だが猫で陥落する"
                }
              ]
            }
            """;

        var parsed = NovelAiService.ParsePlotGrowthConsultationResult(validConsultJson, strictJson: true);
        Assert.Contains("面白い核", parsed.Reply);
        Assert.Equal(2, parsed.CreativeInvitations.Count);
        Assert.Single(parsed.Proposals);
        Assert.Equal("入学式前夜のランドセル磨き", parsed.Proposals[0].Title);
        Assert.Equal(PlotExpansionAngle.EveOrPreparation, parsed.Proposals[0].Angle);
        Assert.Single(parsed.CharacterProposals);
        Assert.Equal("風紀委員・黒鉄", parsed.CharacterProposals[0].Name);
        Assert.False(string.IsNullOrWhiteSpace(parsed.ParseWarning)); // 1 empty proposal skipped

        const string validOrganizeJson = """
            {
              "summary": "全2章・2話の構成案",
              "chapters": [
                {
                  "title": "第1章 ランドセルの朝",
                  "summary": "入学式までの騒動",
                  "episodes": [
                    { "title": "前夜の準備", "outlineMemo": "カバンを買い忘れる", "targetWordCount": 3000 },
                    { "title": "入学式と猫", "outlineMemo": "猫が出てきて解決", "targetWordCount": 3200 }
                  ]
                }
              ]
            }
            """;
        var organized = NovelAiService.ParsePlotOrganizeStructureResult(validOrganizeJson, 3000);
        Assert.Single(organized.Chapters);
        Assert.Equal(2, organized.Chapters[0].Episodes.Count);
        Assert.Equal(3200, organized.Chapters[0].Episodes[1].TargetWordCount);

        Assert.Throws<InvalidOperationException>(() =>
            NovelAiService.ParsePlotOrganizeStructureResult("{\"chapters\": []}", 3000));
    }

    [Fact]
    public async Task MainViewModel_EndToEnd_SubModeGrowthPersistRestartAndBatchLock()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);
        var novel = CreateNovel(repo, "ランドセル物語");

        // Pre-populate Consultation Mode seed so Plot Growth inherits it seamlessly
        var seedConsult = new ConsultationSession
        {
            NovelId = novel.Id,
            SeedPlot = "DeepSeekちゃんが中学校の入学式にランドセルで登校し、猫を取り出して切り抜ける"
        };
        repo.SaveConsultationSession(novel, seedConsult, "# seed");

        var fakeAi = new ControlledPlotGrowthFakeAiService();
        var coordinator = new WindowWorkspaceCoordinator();
        var vm = new MainViewModel(paths, aiService: fakeAi, windowCoordinator: coordinator);
        await vm.LoadWorkspaceAsync();
        vm.SelectedNovel = vm.Novels.Single(n => n.Id == novel.Id);
        vm.ActiveTab = "Consultation";
        vm.ActiveConsultationSubMode = "PlotGrowth";

        Assert.True(vm.IsPlotGrowthSubModeActive);
        Assert.Contains("ランドセル", vm.PlotCoreSeedPlot);
        Assert.Empty(vm.PlotBeats); // Editing/inheriting seed plot does NOT auto-create a beat

        // Customize scale
        vm.PlotTargetWordsPerEpisode = 3000;
        vm.PlotTargetEpisodeCount = 10;

        // Expand seed plot with AI first
        Assert.True(await vm.ExpandCoreSeedPlotAsync());
        Assert.Single(vm.PlotBeats);

        // Ask AI to grow plot -> receives episode proposals, new character proposal, and creative invitations
        vm.PlotGrowthChatInput = "10話に育てるための新展開や新キャラを自由に提案して";
        await vm.RunPlotGrowthAiAsync(null, null, vm.PlotGrowthChatInput);

        Assert.Equal(2, vm.PlotGrowthTurns.Count);
        Assert.Equal(2, vm.PlotCreativeInvitations.Count);
        Assert.Equal(2, vm.PlotPendingBeatProposals.Count);
        Assert.Single(vm.PlotPendingCharacterProposals);

        // Adopt first episode proposal and new character proposal
        vm.AdoptPlotBeatProposalCommand.Execute(vm.PlotPendingBeatProposals[0]);
        vm.AdoptPlotCharacterProposalCommand.Execute(vm.PlotPendingCharacterProposals[0]);

        Assert.Equal(2, vm.PlotBeats.Count);
        Assert.Single(vm.PlotAdoptedCharacters);
        Assert.True(vm.PlotAdoptedCharacters[0].IsSyncedToConsultation);

        // Verify character synced into Consultation Mode immediately!
        var consultAfterAdopt = repo.LoadConsultationSession(novel)!;
        Assert.Contains(consultAfterAdopt.Concept.Characters, c => c.Name == "風紀委員・黒鉄");

        // Organize with AI
        await vm.OrganizePlotWithAiAsync();
        Assert.True(vm.HasPlotOrganizedStructure);
        Assert.True(File.Exists(paths.GetNovelPlotGrowthFilePath(novel.FolderName)));
        Assert.True(File.Exists(paths.GetNovelPlotGrowthMarkdownPath(novel.FolderName)));

        // Verify batch lock disables Plot Growth editing
        var batchOwnerId = Guid.NewGuid();
        Assert.True(coordinator.TryAcquireBatchLock(novel.Id, batchOwnerId, out _));
        Assert.False(vm.CanEditPlotGrowth);
        coordinator.ReleaseBatchLock(novel.Id, batchOwnerId);
        Assert.True(vm.CanEditPlotGrowth);

        // Close & simulate restart
        Assert.True(vm.TrySaveBeforeClose(out var err), err);

        var restarted = new MainViewModel(paths, aiService: fakeAi);
        await restarted.LoadWorkspaceAsync();
        restarted.SelectedNovel = restarted.Novels.Single(n => n.Id == novel.Id);
        restarted.ActiveTab = "Consultation";
        restarted.ActiveConsultationSubMode = "PlotGrowth";

        Assert.Equal(3000, restarted.PlotTargetWordsPerEpisode);
        Assert.Equal(10, restarted.PlotTargetEpisodeCount);
        Assert.Equal(2, restarted.PlotBeats.Count);
        Assert.Single(restarted.PlotAdoptedCharacters);
        Assert.Equal(2, restarted.PlotGrowthTurns.Count);
        Assert.True(restarted.HasPlotOrganizedStructure);
    }

    [Fact]
    public async Task NovelDuplication_ClonesPlotGrowthSessionIndependentlyWithRemappedIds()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);
        var novel = CreateNovel(repo, "複製元プロット作品");
        var bibleChar = new CharacterProfile { Name = "新キャラX" };
        novel.Bible.Characters.Add(bibleChar);
        var ep = new NovelEpisode { NovelId = novel.Id, ChapterId = novel.Chapters[0].Id, EpisodeNumber = 1, Title = "第1話" };
        repo.SaveNovel(novel, [ep]);
        repo.SaveEpisode(novel, ep);

        var consult = new ConsultationSession { NovelId = novel.Id };
        var consultChar = new ConceptCharacterCard { Name = "新キャラX", LinkedStoryBibleId = bibleChar.Id };
        consult.Concept.Characters.Add(consultChar);
        repo.SaveConsultationSession(novel, consult, "# consult");

        var plotSession = new PlotGrowthSession
        {
            NovelId = novel.Id,
            CoreSeedPlot = "複製テストの核プロット",
            Beats = [new PlotBeat { IsCoreSeed = true, Title = "核ビート", Summary = "詳細" }],
            AdoptedCharacters =
            [
                new PlotGrowthCharacter
                {
                    Name = "新キャラX",
                    LinkedConceptCharacterId = consultChar.Id,
                    LinkedStoryBibleId = bibleChar.Id
                }
            ],
            OrganizedStructure = new PlotChapterStructureDraft
            {
                Summary = "構成案",
                Chapters =
                [
                    new ConceptChapterPlan
                    {
                        Title = "第1章",
                        LinkedChapterId = novel.Chapters[0].Id,
                        Episodes = [new ConceptEpisodeOutline { Title = "第1話", LinkedEpisodeId = ep.Id }]
                    }
                ]
            }
        };
        repo.SavePlotGrowthSession(novel, plotSession, "# plot growth");

        var dupResult = await NovelDuplicationService.DuplicateNovelAsync(paths, repo, novel, [ep], [novel.Title]);
        Assert.True(dupResult.Success, dupResult.ErrorMessage);
        var clonedNovel = dupResult.DuplicatedNovel!;

        var clonedPlot = repo.LoadPlotGrowthSession(clonedNovel);
        var clonedConsult = repo.LoadConsultationSession(clonedNovel)!;
        Assert.NotNull(clonedPlot);
        Assert.Equal(clonedNovel.Id, clonedPlot!.NovelId);
        Assert.NotEqual(plotSession.Beats[0].Id, clonedPlot.Beats[0].Id);
        Assert.NotEqual(plotSession.AdoptedCharacters[0].Id, clonedPlot.AdoptedCharacters[0].Id);
        Assert.Equal("複製テストの核プロット", clonedPlot.CoreSeedPlot);

        // Linked IDs must be remapped to the cloned novel's objects!
        Assert.Equal(clonedConsult.Concept.Characters[0].Id, clonedPlot.AdoptedCharacters[0].LinkedConceptCharacterId);
        Assert.Equal(clonedNovel.Bible.Characters[0].Id, clonedPlot.AdoptedCharacters[0].LinkedStoryBibleId);
        Assert.Equal(clonedNovel.Chapters[0].Id, clonedPlot.OrganizedStructure!.Chapters[0].LinkedChapterId);
        Assert.Equal(dupResult.DuplicatedEpisodes[0].Id, clonedPlot.OrganizedStructure.Chapters[0].Episodes[0].LinkedEpisodeId);

        // Editing clone does not affect source
        clonedPlot.CoreSeedPlot = "複製先だけ変更";
        repo.SavePlotGrowthSession(clonedNovel, clonedPlot, "# edited");
        Assert.Equal("複製テストの核プロット", repo.LoadPlotGrowthSession(novel)!.CoreSeedPlot);
        Assert.True(File.Exists(paths.GetNovelPlotGrowthMarkdownPath(clonedNovel.FolderName)));
    }

    [Fact]
    public async Task MultiEpisodeBeats_ExpandIntoMultipleEpisodes_InMechanicalOrganizeAndBatchHandoff_AndInvalidateStaleStructure()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);
        var novel = CreateNovel(repo, "複数話ビート展開テスト");

        var session = new PlotGrowthSession
        {
            NovelId = novel.Id,
            CoreSeedPlot = "入学式のランドセル騒動",
            ScaleTarget = new PlotScaleTarget { TargetWordsPerEpisode = 3000, TargetEpisodeCount = 8 },
            Beats =
            [
                new PlotBeat { Order = 0, IsCoreSeed = true, ArcStage = PlotArcStage.Opening, EstimatedEpisodes = 1.0, Title = "入学式と猫", Summary = "ランドセルから猫が出てくる" },
                new PlotBeat { Order = 1, ArcStage = PlotArcStage.Development, EstimatedEpisodes = 2.0, Title = "風紀委員との対決", Summary = "校則違反を巡る2話連続の騒動", StoryValue = "対立軸を確立する" },
                new PlotBeat { Order = 2, ArcStage = PlotArcStage.Climax, EstimatedEpisodes = 3.0, Title = "文化祭の大作戦", Summary = "3話かけた山場", StoryValue = "伏線回収" }
            ]
        };

        // 1. Mechanical structure expands 1.0 -> 1 ep, 2.0 -> 2 eps, 3.0 -> 3 eps (total = 6 episodes!)
        var draft = PlotGrowthService.BuildMechanicalStructureFromBeats(session);
        Assert.Equal(3, draft.Chapters.Count);
        Assert.Single(draft.Chapters[0].Episodes);
        Assert.Equal(2, draft.Chapters[1].Episodes.Count);
        Assert.Equal("風紀委員との対決 (1/2)", draft.Chapters[1].Episodes[0].Title);
        Assert.Equal("風紀委員との対決 (2/2)", draft.Chapters[1].Episodes[1].Title);
        Assert.Contains("[1/2", draft.Chapters[1].Episodes[0].OutlineMemo);
        Assert.Contains("[2/2", draft.Chapters[1].Episodes[1].OutlineMemo);
        Assert.Equal(3, draft.Chapters[2].Episodes.Count);
        Assert.Equal("文化祭の大作戦 (1/3)", draft.Chapters[2].Episodes[0].Title);
        Assert.Equal("文化祭の大作戦 (2/3)", draft.Chapters[2].Episodes[1].Title);
        Assert.Equal("文化祭の大作戦 (3/3)", draft.Chapters[2].Episodes[2].Title);

        // 2. Direct handoff to Batch Writing (without calling Organize first) expands into all 6 BatchPlanItems!
        var handoff = PlotGrowthService.ApplyHandoff(
            repo,
            novel,
            [],
            session,
            null,
            new PlotGrowthHandoffOptions
            {
                SendToConsultationMode = false,
                SendToBatchDraft = true,
                SendToNovelTree = false,
                SyncAdoptedCharactersToConsultation = false,
                SyncAdoptedCharactersToStoryBible = false
            });
        Assert.True(handoff.BatchDraftUpdated);
        Assert.Equal(6, handoff.AddedBatchPlanItems);
        var batchDraft = repo.LoadBatchPlanDraft(novel)!;
        Assert.Equal(6, batchDraft.Items.Count);
        Assert.Equal("風紀委員との対決 (1/2)", batchDraft.Items[1].Title);
        Assert.Equal("風紀委員との対決 (2/2)", batchDraft.Items[2].Title);

        // 3. ViewModel: adopting a new 2.0-episode beat invalidates any previously cached OrganizedStructure!
        var fakeAi = new ControlledPlotGrowthFakeAiService();
        var vm = new MainViewModel(paths, aiService: fakeAi);
        await vm.LoadWorkspaceAsync();
        vm.SelectedNovel = vm.Novels.Single(n => n.Id == novel.Id);
        vm.ActiveTab = "Consultation";
        vm.ActiveConsultationSubMode = "PlotGrowth";
        vm.PlotCoreSeedPlot = "ランドセルと猫";

        vm.OrganizePlotMechanically();
        Assert.True(vm.HasPlotOrganizedStructure);

        // Changing beat[0] from 1.0 to 2.0 invalidates stale OrganizedStructure so next handoff re-expands to 2+2+3 = 7 episodes!
        vm.PlotBeats[0].EstimatedEpisodes = 2.0;
        Assert.False(vm.HasPlotOrganizedStructure);

        var vmHandoff = vm.ApplyPlotGrowthHandoff(new PlotGrowthHandoffOptions
        {
            SendToConsultationMode = false,
            SendToBatchDraft = true,
            SendToNovelTree = false,
            SyncAdoptedCharactersToConsultation = false,
            SyncAdoptedCharactersToStoryBible = false
        });
        Assert.NotNull(vmHandoff);
        Assert.Equal(7, vmHandoff!.AddedBatchPlanItems);
    }

    [Fact]
    public async Task ScopeTabNavigation_RemembersNovelAndEpisodeTabs_AppliesUniformlyFromBatch_AndRestoresRecentEpisodeOnManualSwitch()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);
        var novelA = CreateNovel(repo, "作品A");
        var novelB = CreateNovel(repo, "作品B");

        var epA1 = new NovelEpisode { NovelId = novelA.Id, ChapterId = novelA.Chapters[0].Id, EpisodeNumber = 1, Title = "A第1話" };
        var epA2 = new NovelEpisode { NovelId = novelA.Id, ChapterId = novelA.Chapters[0].Id, EpisodeNumber = 2, Title = "A第2話" };
        var epB1 = new NovelEpisode { NovelId = novelB.Id, ChapterId = novelB.Chapters[0].Id, EpisodeNumber = 1, Title = "B第1話" };
        var epB2 = new NovelEpisode { NovelId = novelB.Id, ChapterId = novelB.Chapters[0].Id, EpisodeNumber = 2, Title = "B第2話" };
        repo.SaveNovel(novelA, [epA1, epA2]);
        repo.SaveEpisode(novelA, epA1);
        repo.SaveEpisode(novelA, epA2);
        repo.SaveNovel(novelB, [epB1, epB2]);
        repo.SaveEpisode(novelB, epB1);
        repo.SaveEpisode(novelB, epB2);

        var vm = new MainViewModel(paths);
        await vm.LoadWorkspaceAsync();

        var nodeA = vm.ExplorerTreeRoots.Single(n => n.Novel?.Id == novelA.Id);
        var nodeB = vm.ExplorerTreeRoots.Single(n => n.Novel?.Id == novelB.Id);
        var epA2Node = nodeA.Children.Single().Children.Single(e => e.Episode?.Id == epA2.Id);
        var epB1Node = nodeB.Children.Single().Children.Single(e => e.Episode?.Id == epB1.Id);
        var epB2Node = nodeB.Children.Single().Children.Single(e => e.Episode?.Id == epB2.Id);

        // Remember epA2 as Novel A's most recent episode, and set Episode-scope tab to Illustrations, Novel-scope tab to Consultation
        vm.ActivateTreeNode(epA2Node);
        vm.ActiveTab = "Illustrations";
        vm.ActiveTab = "Consultation";
        Assert.Equal("Consultation", vm.LastNovelScopeTab);
        Assert.Equal("Illustrations", vm.LastEpisodeScopeTab);

        // Table verification:
        // 作品A -> 作品Aの相談モード (no auto-episode)
        vm.ActivateTreeNode(nodeA);
        Assert.Equal(novelA.Id, vm.SelectedNovel?.Id);
        Assert.Null(vm.SelectedEpisode);
        Assert.Equal("Consultation", vm.ActiveTab);

        // 作品B -> 作品Bの相談モード (no auto-episode)
        vm.ActivateTreeNode(nodeB);
        Assert.Equal(novelB.Id, vm.SelectedNovel?.Id);
        Assert.Null(vm.SelectedEpisode);
        Assert.Equal("Consultation", vm.ActiveTab);

        // 作品Bの第1話 -> 第1話の挿絵管理
        vm.ActivateTreeNode(epB1Node);
        Assert.Equal(epB1.Id, vm.SelectedEpisode?.Id);
        Assert.Equal("Illustrations", vm.ActiveTab);

        // 作品Bの第2話 -> 第2話の挿絵管理
        vm.ActivateTreeNode(epB2Node);
        Assert.Equal(epB2.Id, vm.SelectedEpisode?.Id);
        Assert.Equal("Illustrations", vm.ActiveTab);

        // 0.1.10+: Batch tab IS part of Novel-scope tab memory; clicking a novel opens Batch -> Prepare for that novel
        vm.ActiveTab = "Batch";
        vm.ActiveBatchSubTab = "Execute";
        Assert.Equal("Batch", vm.ActiveTab);
        Assert.Equal("Batch", vm.LastNovelScopeTab);
        vm.ActivateTreeNode(nodeA);
        Assert.Equal(novelA.Id, vm.SelectedNovel?.Id);
        Assert.Null(vm.SelectedEpisode);
        Assert.Equal("Batch", vm.ActiveTab);
        Assert.True(vm.IsBatchPrepareActive);

        // Manually clicking Writing after selecting Novel A restores Novel A's remembered recent episode (epA2, NOT epA1!)
        vm.ActiveTab = "Writing";
        Assert.Equal(epA2.Id, vm.SelectedEpisode?.Id);
        Assert.Equal("Writing", vm.LastEpisodeScopeTab);

        // Persist & verify scope-tab memories survive restart
        vm.ActiveTab = "Bible";
        vm.SyncTreeStateToSettings();
        repo.SaveSettings(vm.Settings);

        var restarted = new MainViewModel(paths);
        await restarted.LoadWorkspaceAsync();
        Assert.Equal("Bible", restarted.LastNovelScopeTab);
        Assert.Equal("Writing", restarted.LastEpisodeScopeTab);
    }

    [Fact]
    public async Task SwitchingNovelsInExplorerTree_IsolatesConsultationAndPlotGrowthSessions_AndUpdatesHeaderBadge()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);
        var novelA = CreateNovel(repo, "作品A");
        var novelB = CreateNovel(repo, "作品B");

        var consultA = new ConsultationSession
        {
            NovelId = novelA.Id,
            SeedPlot = "作品Aだけの起点プロット"
        };
        consultA.Concept.Title.Value = "作品A構想タイトル";
        repo.SaveConsultationSession(novelA, consultA, "# A");

        var standaloneEp = new NovelEpisode { NovelId = string.Empty, Title = "未所属の話1", BodyText = "独立本文" };
        repo.SaveEpisode(null, standaloneEp);

        var fakeAi = new ControlledPlotGrowthFakeAiService();
        var vm = new MainViewModel(paths, aiService: fakeAi);
        await vm.LoadWorkspaceAsync();

        var nodeA = vm.ExplorerTreeRoots.Single(n => n.Novel?.Id == novelA.Id);
        var nodeB = vm.ExplorerTreeRoots.Single(n => n.Novel?.Id == novelB.Id);

        // 1. Open Novel A in Consultation (Concept), then switch to PlotGrowth
        vm.ActivateTreeNode(nodeA);
        vm.ActiveTab = "Consultation";
        Assert.Equal("作品A", vm.ConsultationTargetNovelTitle);
        Assert.Equal("作品Aだけの起点プロット", vm.ConsultationSeedPlot);

        vm.ActiveConsultationSubMode = "PlotGrowth";
        Assert.Equal("作品A", vm.ConsultationTargetNovelTitle);
        Assert.Equal("作品Aだけの起点プロット", vm.PlotCoreSeedPlot);
        Assert.Empty(vm.PlotBeats); // Inherited seed plot does NOT auto-create a beat
        vm.PlotGrowthChatInput = "作品Aの未送信チャット";

        // 2. Click Novel B in the left tree while staying in PlotGrowth!
        vm.ActivateTreeNode(nodeB);
        Assert.Equal(novelB.Id, vm.SelectedNovel?.Id);
        Assert.Equal("Consultation", vm.ActiveTab);
        Assert.True(vm.IsPlotGrowthSubModeActive);
        Assert.Equal("作品B", vm.ConsultationTargetNovelTitle);
        Assert.Equal(string.Empty, vm.PlotCoreSeedPlot);
        Assert.Empty(vm.PlotBeats);
        Assert.Equal(string.Empty, vm.PlotGrowthChatInput);

        // 3. Switch to Concept sub-mode on Novel B -> must also be clean (zero leakage from A!)
        vm.ActiveConsultationSubMode = "Concept";
        Assert.Equal("作品B", vm.ConsultationTargetNovelTitle);
        Assert.Equal(string.Empty, vm.ConsultationSeedPlot);
        Assert.Equal(string.Empty, vm.ConceptTitle);

        // 4. Switch back to Novel A via left tree -> Novel A's Consultation & PlotGrowth restore cleanly
        vm.ActivateTreeNode(nodeA);
        Assert.Equal("作品A", vm.ConsultationTargetNovelTitle);
        Assert.Equal("作品Aだけの起点プロット", vm.ConsultationSeedPlot);
        Assert.Equal("作品A構想タイトル", vm.ConceptTitle);

        vm.ActiveConsultationSubMode = "PlotGrowth";
        Assert.Equal("作品Aだけの起点プロット", vm.PlotCoreSeedPlot);

        // 5. Switch to Standalone episode -> no novel selected, PlotGrowth & Consultation cleared
        var standaloneRoot = vm.ExplorerTreeRoots.Single(n => n.Kind == ExplorerNodeKind.StandaloneRoot);
        vm.ActivateTreeNode(standaloneRoot);
        Assert.Null(vm.SelectedNovel);
        Assert.False(vm.HasConsultationTargetNovel);
        Assert.True(vm.HasNoConsultationTargetNovel);
        Assert.Equal(string.Empty, vm.PlotCoreSeedPlot);
        Assert.Empty(vm.PlotBeats);
    }

    [Fact]
    public async Task ClearUnlockedCommands_RemoveOnlyUnlockedItems_PreserveLockedAndCoreItems_AndAutoSaveToDisk()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);
        var novel = CreateNovel(repo, "未確定クリア検証");

        var consult = new ConsultationSession
        {
            NovelId = novel.Id,
            SeedPlot = "残すべき起点プロット"
        };
        consult.Concept.Title.Value = "確定タイトル";
        consult.Concept.Title.IsConfirmed = true;
        consult.Concept.Genre.Value = "未確定ジャンル";
        consult.Concept.Genre.IsConfirmed = false;
        consult.Concept.WorldSetting.Value = "確定世界観";
        consult.Concept.WorldSetting.IsConfirmed = true;
        consult.Concept.StyleGuide.Value = "未確定文体";
        consult.Concept.StyleGuide.IsConfirmed = false;
        consult.Concept.Characters.Add(new ConceptCharacterCard { Name = "確定キャラ", IsConfirmed = true });
        consult.Concept.Characters.Add(new ConceptCharacterCard { Name = "未確定キャラ", IsConfirmed = false });
        consult.Concept.ChapterPlans.Add(new ConceptChapterPlan
        {
            Title = "未確定章（中に確定話あり）",
            IsConfirmed = false,
            Episodes =
            [
                new ConceptEpisodeOutline { Title = "確定話", IsConfirmed = true },
                new ConceptEpisodeOutline { Title = "未確定話", IsConfirmed = false }
            ]
        });
        consult.Concept.ChapterPlans.Add(new ConceptChapterPlan { Title = "完全に未確定な章", IsConfirmed = false });
        consult.PendingProposals.Add(new ConceptUpdateProposal
        {
            Section = ConceptSectionKind.Synopsis,
            Operation = ConceptProposalOperation.SetField,
            Status = ConceptProposalStatus.Pending,
            Payload = new ConceptProposalPayload { FieldValue = "未承認案（基本タブ）" }
        });
        consult.PendingProposals.Add(new ConceptUpdateProposal
        {
            Section = ConceptSectionKind.StyleGuide,
            Operation = ConceptProposalOperation.SetField,
            Status = ConceptProposalStatus.Pending,
            Payload = new ConceptProposalPayload { FieldValue = "未承認案（世界観タブ）" }
        });
        repo.SaveConsultationSession(novel, consult, "# consult");

        var plot = new PlotGrowthSession
        {
            NovelId = novel.Id,
            CoreSeedPlot = "残すべき核プロット",
            Beats =
            [
                new PlotBeat { Order = 0, IsCoreSeed = true, IsConfirmed = false, Title = "核ビート" },
                new PlotBeat { Order = 1, IsCoreSeed = false, IsConfirmed = true, Title = "確定済みビート" },
                new PlotBeat { Order = 2, IsCoreSeed = false, IsConfirmed = false, Title = "未確定ビート" }
            ],
            PendingProposals = [new PlotBeatProposal { Title = "未採用エピソード案", Status = PlotProposalStatus.Pending }],
            PendingCharacterProposals = [new PlotCharacterProposal { Name = "未採用キャラ案", Status = PlotProposalStatus.Pending }],
            OrganizedStructure = new PlotChapterStructureDraft
            {
                Chapters = [new ConceptChapterPlan { Title = "一時章", Episodes = [new ConceptEpisodeOutline { Title = "一時話" }] }]
            }
        };
        repo.SavePlotGrowthSession(novel, plot, "# plot");

        var vm = new MainViewModel(paths);
        await vm.LoadWorkspaceAsync();
        vm.SelectedNovel = vm.Novels.Single(n => n.Id == novel.Id);
        vm.ActiveTab = "Consultation";
        vm.ConfirmConsultationActionHandler = (_, _) => true;

        // 1. Left-click Clear while on "World" tab -> clears ONLY unlocked World items & World proposal!
        vm.ActiveConceptSubTab = "World";
        vm.ClearUnlockedConceptCommand.Execute(null);
        Assert.Equal("確定世界観", vm.ConceptWorldSetting);
        Assert.Equal(string.Empty, vm.ConceptStyleGuide);
        // Other tabs' unlocked items & proposals MUST remain untouched!
        Assert.Equal("未確定ジャンル", vm.ConceptGenre);
        Assert.Equal(2, vm.ConceptCharacters.Count);
        Assert.Single(vm.ConceptPendingProposals); // Synopsis proposal kept, StyleGuide proposal cleared

        // 2. Right-click "Clear All Unlocked" -> clears unlocked across ALL tabs & proposals, preserves locked!
        vm.ClearAllUnlockedConceptCommand.Execute(null);
        Assert.Equal("確定タイトル", vm.ConceptTitle);
        Assert.Equal(string.Empty, vm.ConceptGenre);
        Assert.Single(vm.ConceptCharacters);
        Assert.Equal("確定キャラ", vm.ConceptCharacters[0].Name);
        Assert.Single(vm.ConceptChapterPlans);
        Assert.Single(vm.ConceptChapterPlans[0].Episodes);
        Assert.Equal("確定話", vm.ConceptChapterPlans[0].Episodes[0].Title);
        Assert.Empty(vm.ConceptPendingProposals);

        var diskConsult = repo.LoadConsultationSession(novel)!;
        Assert.Equal("確定タイトル", diskConsult.Concept.Title.Value);
        Assert.Equal(string.Empty, diskConsult.Concept.Genre.Value);
        Assert.Single(diskConsult.Concept.Characters);
        Assert.Empty(diskConsult.PendingProposals);

        // 3. Clear unlocked in PlotGrowth sub-mode -> preserves locked beats, clears unlocked & auto-saves!
        vm.ActiveConsultationSubMode = "PlotGrowth";
        vm.ClearUnlockedPlotGrowthCommand.Execute(null);
        Assert.Single(vm.PlotBeats);
        Assert.Equal("確定済みビート", vm.PlotBeats[0].Title);
        Assert.Empty(vm.PlotPendingBeatProposals);
        Assert.Empty(vm.PlotPendingCharacterProposals);
        Assert.False(vm.HasPlotOrganizedStructure);

        var diskPlot = repo.LoadPlotGrowthSession(novel)!;
        Assert.Single(diskPlot.Beats); // Only confirmed (locked) beat survives ClearUnlocked
        Assert.Equal("確定済みビート", diskPlot.Beats[0].Title);
        Assert.Empty(diskPlot.PendingProposals);
        Assert.Empty(diskPlot.PendingCharacterProposals);
        Assert.Null(diskPlot.OrganizedStructure);

        // 4. Individual chat turn deletion in BOTH Concept Consultation & Plot Growth (auto-saves & refreshes invitations!)
        vm.ActiveConsultationSubMode = "Concept";
        var u1 = new ConsultationTurn { Role = "user", Content = "残す質問" };
        var u2 = new ConsultationTurn { Role = "user", Content = "ミスリードしてしまった発言" };
        var consultForTurns = repo.LoadConsultationSession(novel)!;
        consultForTurns.Messages.AddRange([u1, u2]);
        repo.SaveConsultationSession(novel, consultForTurns, "# turns");
        vm.EnsureConsultationModeLoaded(forceReload: true);
        Assert.Equal(2, vm.ConceptConsultationTurns.Count);

        vm.DeleteConceptTurnCommand.Execute(vm.ConceptConsultationTurns[1]);
        Assert.Single(vm.ConceptConsultationTurns);
        Assert.Equal("残す質問", vm.ConceptConsultationTurns[0].Content);
        Assert.Single(repo.LoadConsultationSession(novel)!.Messages);

        vm.ActiveConsultationSubMode = "PlotGrowth";
        var p1 = new ConsultationTurn { Role = "assistant", Content = "良い返答", FollowUpQuestions = ["良い問いかけ"] };
        var p2 = new ConsultationTurn { Role = "assistant", Content = "ミスリード後の返答", FollowUpQuestions = ["不要な問いかけ"] };
        var plotForTurns = repo.LoadPlotGrowthSession(novel)!;
        plotForTurns.Messages.AddRange([p1, p2]);
        repo.SavePlotGrowthSession(novel, plotForTurns, "# pturns");
        vm.EnsurePlotGrowthLoaded(forceReload: true);
        Assert.Equal(2, vm.PlotGrowthTurns.Count);
        Assert.Single(vm.PlotCreativeInvitations);
        Assert.Equal("不要な問いかけ", vm.PlotCreativeInvitations[0]);

        vm.DeletePlotGrowthTurnCommand.Execute(vm.PlotGrowthTurns[1]);
        Assert.Single(vm.PlotGrowthTurns);
        Assert.Single(vm.PlotCreativeInvitations);
        Assert.Equal("良い問いかけ", vm.PlotCreativeInvitations[0]);
        Assert.Single(repo.LoadPlotGrowthSession(novel)!.Messages);

        // 5. Right-click "Full Reset" -> wipes BOTH Concept & PlotGrowth (including locked, seed, disk files) while protecting Novel Story Bible!
        vm.FullResetConsultationModeCommand.Execute(null);
        Assert.Equal(string.Empty, vm.ConsultationSeedPlot);
        Assert.Equal(string.Empty, vm.ConceptTitle);
        Assert.False(vm.ConceptTitleConfirmed);
        Assert.Empty(vm.ConceptCharacters);
        Assert.Empty(vm.ConceptChapterPlans);
        Assert.Equal(string.Empty, vm.PlotCoreSeedPlot);
        Assert.Empty(vm.PlotBeats);
        Assert.False(File.Exists(paths.GetNovelConsultationSessionFilePath(novel.FolderName)));
        Assert.False(File.Exists(paths.GetNovelPlotGrowthFilePath(novel.FolderName)));
        // Novel's own Story Bible / Synopsis stays untouched!
        Assert.Equal("既存あらすじ", vm.SelectedNovel!.Model.Synopsis);
    }

    [Fact]
    public async Task NovelDefaultsInSettings_PersistAcrossRestart_ApplyToNewNovels_AndBindCleanlyInTabbedSettingsView()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);
        var existingNovel = CreateNovel(repo, "既存作品（変更されない）");
        existingNovel.Author = "既存著者";
        repo.SaveNovel(existingNovel, []);

        var vm = new MainViewModel(paths);
        await vm.LoadWorkspaceAsync();

        vm.Settings.DefaultAuthor = "ペンネーム太郎";
        vm.Settings.DefaultGenre = "本格ミステリー（叙述トリック重視）";
        vm.Settings.DefaultSynopsis = "既定の構想テンプレート";
        vm.Settings.DefaultWorldSetting = "既定の現代日本・地方都市";
        vm.Settings.DefaultNovelStyle = "あなたはミステリー小説家です。叙述トリックを多用します。";
        vm.Settings.DefaultArtStyleHint = "重厚な水彩タッチ";
        vm.Settings.DefaultEpisodeWordCount = 4200;
        vm.SaveSettings();

        // Reload in fresh ViewModel and create a brand-new novel -> must inherit ALL defaults!
        var reloaded = new MainViewModel(paths);
        await reloaded.LoadWorkspaceAsync();
        Assert.Equal("ペンネーム太郎", reloaded.Settings.DefaultAuthor);
        Assert.Equal("本格ミステリー（叙述トリック重視）", reloaded.Settings.DefaultGenre);
        Assert.Equal("既定の構想テンプレート", reloaded.Settings.DefaultSynopsis);
        Assert.Equal("既定の現代日本・地方都市", reloaded.Settings.DefaultWorldSetting);
        Assert.Equal(4200, reloaded.Settings.DefaultEpisodeWordCount);

        reloaded.NewNovelCommand.Execute(null);
        var created = reloaded.SelectedNovel!.Model;
        Assert.Equal("ペンネーム太郎", created.Author);
        Assert.Equal("本格ミステリー（叙述トリック重視）", created.Genre);
        Assert.Equal("既定の構想テンプレート", created.Synopsis);
        Assert.Equal("既定の現代日本・地方都市", created.Bible.WorldSetting);
        Assert.Equal("あなたはミステリー小説家です。叙述トリックを多用します。", created.Bible.StyleGuide);
        Assert.Equal("重厚な水彩タッチ", created.Bible.ArtStyleHint);

        // Existing novel must remain untouched
        var existingReloaded = reloaded.Novels.Single(n => n.Id == existingNovel.Id).Model;
        Assert.Equal("既存著者", existingReloaded.Author);

        // WPF STA smoke test across all 5 SettingsView sub-tabs
        Exception? staEx = null;
        var thread = new Thread(() =>
        {
            try
            {
                if (System.Windows.Application.Current is null)
                {
                    var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
                    app.Resources.MergedDictionaries.Add(new System.Windows.ResourceDictionary { Source = new Uri("pack://application:,,,/AINovelGarden;component/Themes/LightColors.xaml", UriKind.Absolute) });
                    app.Resources.MergedDictionaries.Add(new System.Windows.ResourceDictionary { Source = new Uri("pack://application:,,,/AINovelGarden;component/Themes/NovelGardenTheme.xaml", UriKind.Absolute) });
                }

                var staVm = new MainViewModel(paths);
                var settingsView = new AINovelGarden.Views.SettingsView();
                try
                {
                    settingsView.DataContext = staVm;
                    foreach (var tab in new[] { "Appearance", "NovelDefaults", "TextAi", "ImageAndVault", "DataAndUpdate" })
                    {
                        staVm.ActiveSettingsTab = tab;
                        settingsView.Measure(new System.Windows.Size(1280, 800));
                        settingsView.Arrange(new System.Windows.Rect(0, 0, 1280, 800));
                        settingsView.UpdateLayout();
                    }
                    var frame = new System.Windows.Threading.DispatcherFrame();
                    System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
                        System.Windows.Threading.DispatcherPriority.Background,
                        new Action(() => frame.Continue = false));
                    System.Windows.Threading.Dispatcher.PushFrame(frame);
                }
                finally
                {
                    settingsView.DataContext = null;
                    staVm.ReleaseEventSubscriptions();
                }
            }
            catch (Exception ex)
            {
                staEx = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(10)), "SettingsView STA binding smoke test timed out.");
        Assert.Null(staEx);
    }

    [Fact]
    public async Task ExpandCoreSeedPlot_DoesNotAutoSyncOnEdit_DecomposesWithoutForcingAllFiveActs_AndPreservesConfirmedBeatsOnReExpand()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);
        var novel = CreateNovel(repo, "桃太郎テスト");
        novel.Bible.Characters.Add(new CharacterProfile { Name = "既存登録キャラ", Role = "設定資料に登録済み", IsEnabled = true });
        repo.SaveNovel(novel, []);

        var fakeAi = new ControlledPlotGrowthFakeAiService();
        var vm = new MainViewModel(paths, aiService: fakeAi);
        await vm.LoadWorkspaceAsync();
        vm.SelectedNovel = vm.Novels.Single(n => n.Id == novel.Id);
        vm.ActiveTab = "Consultation";
        vm.ActiveConsultationSubMode = "PlotGrowth";

        // 1. Typing into CoreSeedPlot MUST NOT auto-add beats
        vm.PlotCoreSeedPlot = "桃から生まれた桃太郎が、犬猿雉を仲間に入れて鬼を退治する";
        Assert.Empty(vm.PlotBeats);

        // 2. Explicit AI expansion decomposes into 3 beats (Opening / Development / Climax) AND proposes non-duplicate seed characters!
        Assert.True(await vm.ExpandCoreSeedPlotAsync());
        Assert.Equal(3, vm.PlotBeats.Count);
        Assert.Single(vm.PlotPendingCharacterProposals); // "桃太郎" proposed, "既存登録キャラ" deduplicated!
        Assert.Equal("桃太郎", vm.PlotPendingCharacterProposals[0].Name);

        // Adopt proposed seed character -> moves to PlotAdoptedCharacters
        vm.AdoptPlotCharacterProposalCommand.Execute(vm.PlotPendingCharacterProposals[0]);
        Assert.Empty(vm.PlotPendingCharacterProposals);
        Assert.Single(vm.PlotAdoptedCharacters);
        Assert.Equal("桃太郎", vm.PlotAdoptedCharacters[0].Name);
        Assert.Equal(PlotArcStage.Opening, vm.PlotBeats[0].ArcStage);
        Assert.Equal(PlotArcStage.Development, vm.PlotBeats[1].ArcStage);
        Assert.Equal(PlotArcStage.Climax, vm.PlotBeats[2].ArcStage);
        Assert.All(vm.PlotBeats, b => Assert.False(b.IsConfirmed));

        var progress = PlotGrowthService.ComputeProgress(repo.LoadPlotGrowthSession(novel)!);
        Assert.Equal(3.0, progress.CurrentEpisodes);
        Assert.Equal(1.0, progress.StageBalances.Single(s => s.Stage == PlotArcStage.Opening).CurrentEpisodes);
        Assert.Equal(1.0, progress.StageBalances.Single(s => s.Stage == PlotArcStage.Development).CurrentEpisodes);
        Assert.Equal(0.0, progress.StageBalances.Single(s => s.Stage == PlotArcStage.TurningPoint).CurrentEpisodes);
        Assert.Equal(1.0, progress.StageBalances.Single(s => s.Stage == PlotArcStage.Climax).CurrentEpisodes);
        Assert.Equal(0.0, progress.StageBalances.Single(s => s.Stage == PlotArcStage.Ending).CurrentEpisodes);

        // 3. Lock beat 0 ("桃太郎の誕生") and edit its summary -> re-expanding MUST preserve the locked beat!
        vm.PlotBeats[0].IsConfirmed = true;
        vm.PlotBeats[0].Summary = "川上から流れてきた大きな桃から生まれる（確定版）";

        vm.PlotCoreSeedPlot = "桃太郎の冒険（再展開）";
        Assert.True(await vm.ExpandCoreSeedPlotAsync());
        Assert.Contains(vm.PlotBeats, b => b.IsConfirmed && b.Summary.Contains("確定版"));
        // Re-expanding MUST NOT re-propose already-adopted "桃太郎"
        Assert.Empty(vm.PlotPendingCharacterProposals);

        // 4. Reorder beats via ApplyPlotBeatOrder (used by PlotBeatReorderWindow)
        var reversedIds = vm.PlotBeats.Select(b => b.Id).Reverse().ToList();
        Assert.True(vm.ApplyPlotBeatOrder(reversedIds));
        Assert.Equal(reversedIds, vm.PlotBeats.Select(b => b.Id).ToList());
    }

    [Fact]
    public void ConsultationAndPlotGrowthViews_BindToMainViewModel_WithoutBindingExceptions()
    {
        Exception? staException = null;
        var thread = new Thread(() =>
        {
            try
            {
                var paths = new PortablePathService(_root);
                var repo = new WorkspaceRepository(paths);
                var novel = CreateNovel(repo, "WPFバインド検証小説");
                var fakeAi = new ControlledPlotGrowthFakeAiService();
                var vm = new MainViewModel(paths, aiService: fakeAi);
                vm.LoadWorkspaceAsync().GetAwaiter().GetResult();
                vm.SelectedNovel = vm.Novels.Single(n => n.Id == novel.Id);
                vm.ActiveTab = "Consultation";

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

                var view = new AINovelGarden.Views.ConsultationModeView();
                try
                {
                    view.DataContext = vm;
                    view.Measure(new System.Windows.Size(1280, 800));
                    view.Arrange(new System.Windows.Rect(0, 0, 1280, 800));
                    view.UpdateLayout();

                    vm.ActiveConsultationSubMode = "PlotGrowth";
                    view.Measure(new System.Windows.Size(1280, 800));
                    view.Arrange(new System.Windows.Rect(0, 0, 1280, 800));
                    view.UpdateLayout();

                    // Pump dispatcher so deferred DataBindEngine tasks execute and throw if any TwoWay-on-ReadOnly error exists
                    var frame = new System.Windows.Threading.DispatcherFrame();
                    System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
                        System.Windows.Threading.DispatcherPriority.Background,
                        new Action(() => frame.Continue = false));
                    System.Windows.Threading.Dispatcher.PushFrame(frame);
                }
                finally
                {
                    view.DataContext = null;
                    vm.ReleaseEventSubscriptions();
                }
            }
            catch (Exception ex)
            {
                staException = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(10)), "WPF STA view binding smoke test timed out.");
        Assert.Null(staException);
    }

    private sealed class InlineStubHttpHandler : System.Net.Http.HttpMessageHandler
    {
        private readonly Func<System.Net.Http.HttpRequestMessage, System.Net.Http.HttpResponseMessage> _handler;
        public InlineStubHttpHandler(Func<System.Net.Http.HttpRequestMessage, System.Net.Http.HttpResponseMessage> handler) => _handler = handler;
        protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(_handler(request));
        public static System.Net.Http.HttpResponseMessage Json(string body) =>
            new(System.Net.HttpStatusCode.OK) { Content = new System.Net.Http.StringContent(body, System.Text.Encoding.UTF8, "application/json") };
    }

    private sealed class ControlledPlotGrowthFakeAiService : INovelAiService
    {
        public Task<EpisodeDraftResult> DraftEpisodeAsync(EpisodeDraftRequest request, AppSettings settings, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<EpisodeContinueResult> ContinueEpisodeAsync(EpisodeContinueRequest request, AppSettings settings, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<EpisodeRevisionResult> ReviseEpisodeAsync(EpisodeRevisionRequest request, AppSettings settings, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<ConsultationResult> ConsultStoryAsync(ConsultationRequest request, AppSettings settings, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<EpisodeAnalysisResult> AnalyzeEpisodeAndExtractSettingsAsync(NovelProject novel, NovelEpisode episode, AppSettings settings, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<ConsistencyCheckResult> CheckConsistencyAsync(NovelProject novel, IReadOnlyList<NovelEpisode> targetEpisodes, AppSettings settings, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<RedundancyCheckResult> CheckRedundancyAsync(RedundancyCheckRequest request, AppSettings settings, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IllustrationProposalResult> ProposeIllustrationsAsync(NovelProject novel, NovelEpisode episode, IReadOnlyList<ReferenceAsset> availableAssets, AppSettings settings, CancellationToken ct = default) => throw new NotImplementedException();

        public Task<PlotGrowthConsultationResult> GrowPlotAsync(
            PlotGrowthConsultationRequest request,
            AppSettings settings,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new PlotGrowthConsultationResult
            {
                Reply = "入学式前夜の伏線と、ランドセルを厳しく咎める風紀委員の対立軸を提案します。",
                DiagnosisNote = "序盤の動機づけと中盤の対立を足しましょう。",
                CreativeInvitations =
                [
                    "主人公と対立する新キャラクターが欲しいです",
                    "放課後にクラスメイトと仲良くなる日常回を入れませんか？"
                ],
                Proposals =
                [
                    new PlotBeatProposal
                    {
                        Title = "入学式前夜の準備ミス",
                        Summary = "新品の通学カバンを買い忘れ、愛用していたランドセルを磨く",
                        StoryValue = "ランドセル登校の説得力とキャラの可愛さを立てる",
                        Angle = PlotExpansionAngle.EveOrPreparation,
                        ArcStage = PlotArcStage.Opening,
                        EstimatedEpisodes = 1.0,
                        InsertPosition = PlotInsertPosition.Before
                    },
                    new PlotBeatProposal
                    {
                        Title = "風紀委員の指導と猫の逆転劇",
                        Summary = "校門で止められた瞬間にランドセルから猫が顔を出し、実は猫好きの風紀委員が陥落する",
                        StoryValue = "対立キャラとの化学反応でコメディを加速させる",
                        Angle = PlotExpansionAngle.NewCharacterArc,
                        ArcStage = PlotArcStage.Development,
                        EstimatedEpisodes = 1.5,
                        InsertPosition = PlotInsertPosition.After
                    }
                ],
                CharacterProposals =
                [
                    new PlotCharacterProposal
                    {
                        Name = "風紀委員・黒鉄",
                        Reading = "くろがね",
                        Role = "厳格だが猫に弱い先輩",
                        Appearance = "黒縁メガネに風紀委員の腕章",
                        Personality = "真面目一徹だが動物には甘い",
                        SpeechStyle = "「校則違反だ！」",
                        StoryImpact = "ランドセルを咎める最初の壁になる"
                    }
                ]
            });
        }

        public Task<PlotSeedExpandResult> ExpandSeedPlotAsync(
            PlotSeedExpandRequest request,
            AppSettings settings,
            CancellationToken ct = default)
        {
            if (request.SeedPlot.Contains("桃太郎", StringComparison.Ordinal))
            {
                return Task.FromResult(new PlotSeedExpandResult
                {
                    Summary = "桃太郎の核プロットを3つのビートへ分解しました。",
                    Beats =
                    [
                        new PlotBeat { ArcStage = PlotArcStage.Opening, EstimatedEpisodes = 1.0, Title = "桃太郎の誕生", Summary = "桃から桃太郎が生まれる。" },
                        new PlotBeat { ArcStage = PlotArcStage.Development, EstimatedEpisodes = 1.0, Title = "仲間との出会い", Summary = "犬・猿・雉を仲間に加える。" },
                        new PlotBeat { ArcStage = PlotArcStage.Climax, EstimatedEpisodes = 1.0, Title = "鬼退治", Summary = "仲間とともに鬼を退治する。" }
                    ],
                    CharacterProposals =
                    [
                        new PlotCharacterProposal { Name = "桃太郎", Reading = "ももたろう", Role = "主人公", StoryImpact = "桃から生まれ、鬼退治へ向かう主人公" },
                        new PlotCharacterProposal { Name = "既存登録キャラ", Role = "重複除外テスト" }
                    ]
                });
            }

            return Task.FromResult(new PlotSeedExpandResult
            {
                Summary = "核プロットを1件のビートへ構造化しました。",
                Beats =
                [
                    new PlotBeat
                    {
                        ArcStage = PlotArcStage.Opening,
                        EstimatedEpisodes = 1.0,
                        Title = "ランドセル登校と猫の切り抜け",
                        Summary = request.SeedPlot
                    }
                ]
            });
        }

        public Task<PlotOrganizeStructureResult> OrganizePlotIntoChaptersAsync(
            PlotOrganizeStructureRequest request,
            AppSettings settings,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new PlotOrganizeStructureResult
            {
                Summary = "全2章・2話構成に整理しました。",
                Chapters =
                [
                    new ConceptChapterPlan
                    {
                        Order = 0,
                        Title = "第1章 ランドセルと猫の入学式",
                        Summary = "前夜から入学式当日まで",
                        Episodes =
                        [
                            new ConceptEpisodeOutline { Order = 0, Title = "前夜の準備ミス", OutlineMemo = "ランドセルを磨く", TargetWordCount = request.TargetWordsPerEpisode },
                            new ConceptEpisodeOutline { Order = 1, Title = "ランドセルから猫", OutlineMemo = "入学式を切り抜ける", TargetWordCount = request.TargetWordsPerEpisode }
                        ]
                    }
                ]
            });
        }
    }
}
