using System.IO;
using AINovelGarden.Models;
using AINovelGarden.Services;
using AINovelGarden.ViewModels;
using Xunit;

namespace AINovelGarden.Tests;

public sealed class ConsultationModeTests : IDisposable
{
    private readonly string _root;

    public ConsultationModeTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "AINovelGarden_ConsultTests_" + Guid.NewGuid().ToString("N")[..8]);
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

    private static NovelProject CreateNovel(WorkspaceRepository repo, string title = "テスト小説")
    {
        var novel = new NovelProject
        {
            Title = title,
            Genre = "ファンタジー",
            Synopsis = "既存あらすじ",
            Chapters = [new NovelChapter { Order = 0, ChapterNumber = 1, Title = "第一章" }]
        };
        repo.SaveNovel(novel, []);
        return novel;
    }

    [Fact]
    public async Task PersistenceAndRestartResume_RestoresConceptLocksHistoryProposalsAndDigest()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);
        var novel = CreateNovel(repo, "構想永続化テスト");

        var fakeAi = new ControlledConsultationFakeAiService();
        var vm = new MainViewModel(paths, aiService: fakeAi);
        await vm.LoadWorkspaceAsync();
        vm.SelectedNovel = vm.Novels.Single(n => n.Id == novel.Id);
        vm.ActiveTab = "Consultation";

        vm.ConsultationSeedPlot = "砂漠の時計職人が止まった太陽を直す物語";
        vm.ConceptTitle = "砂時計の太陽";
        vm.ConceptTitleConfirmed = true;
        vm.ConceptWorldSetting = "永遠の夕暮れに包まれた砂漠帝国";

        vm.ConceptChatInput = "主人公の相棒となる自動人形の案を出してください";
        await vm.SendConceptConsultationAsync();

        Assert.Equal(2, vm.ConceptConsultationTurns.Count);
        Assert.True(vm.PendingConceptProposalCount >= 1);
        Assert.True(File.Exists(paths.GetNovelConsultationSessionFilePath(novel.FolderName)));
        Assert.True(File.Exists(paths.GetNovelConsultationConceptMarkdownPath(novel.FolderName)));

        // Close & simulate fresh app restart
        Assert.True(vm.TrySaveBeforeClose(out var closeErr), closeErr);

        var restarted = new MainViewModel(paths, aiService: fakeAi);
        await restarted.LoadWorkspaceAsync();
        restarted.SelectedNovel = restarted.Novels.Single(n => n.Id == novel.Id);
        restarted.ActiveTab = "Consultation";

        Assert.Equal("砂漠の時計職人が止まった太陽を直す物語", restarted.ConsultationSeedPlot);
        Assert.Equal("砂時計の太陽", restarted.ConceptTitle);
        Assert.True(restarted.ConceptTitleConfirmed);
        Assert.Equal("永遠の夕暮れに包まれた砂漠帝国", restarted.ConceptWorldSetting);
        Assert.Equal(2, restarted.ConceptConsultationTurns.Count);
        Assert.Equal(vm.PendingConceptProposalCount, restarted.PendingConceptProposalCount);
    }

    [Fact]
    public void BackwardCompatibility_NovelWithoutConsultationSessionLoadsCleanly()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);
        var novel = CreateNovel(repo, "0.1.5互換作品");

        Assert.False(File.Exists(paths.GetNovelConsultationSessionFilePath(novel.FolderName)));
        Assert.Null(repo.LoadConsultationSession(novel));
    }

    [Fact]
    public void ConfirmedItemsProtection_BlocksAiOverwriteOnScalarAndCard_WhileAllowingUnlockedAndManualEdits()
    {
        var concept = new NovelConceptDocument();
        concept.EndingPlan.Value = "主人公は時計塔を再起動して旅立つ（確定結末）";
        concept.EndingPlan.IsConfirmed = true;

        concept.WorldSetting.Value = "初期の仮設定";
        concept.WorldSetting.IsConfirmed = false;

        var lockedChar = new ConceptCharacterCard
        {
            Name = "アリア",
            Role = "主人公",
            Personality = "冷静沈着（確定）",
            IsConfirmed = true
        };
        concept.Characters.Add(lockedChar);

        var pending = new List<ConceptUpdateProposal>();
        var incoming = new List<ConceptUpdateProposal>
        {
            // Attempt to overwrite LOCKED scalar EndingPlan
            new()
            {
                Section = ConceptSectionKind.EndingPlan,
                Operation = ConceptProposalOperation.SetField,
                TargetDisplayName = "結末",
                Reason = "AIが勝手に別結末を提案",
                Payload = new ConceptProposalPayload { FieldValue = "主人公が犠牲になる悲劇結末" }
            },
            // Attempt to update LOCKED character card
            new()
            {
                Section = ConceptSectionKind.Character,
                Operation = ConceptProposalOperation.UpdateItem,
                TargetItemId = lockedChar.Id,
                TargetDisplayName = "アリア",
                Reason = "性格変更案",
                Payload = new ConceptProposalPayload
                {
                    Character = new ConceptCharacterCard { Name = "アリア", Personality = "おっちょこちょい" }
                }
            },
            // Unlocked scalar WorldSetting -> SHOULD be allowed
            new()
            {
                Section = ConceptSectionKind.WorldSetting,
                Operation = ConceptProposalOperation.SetField,
                TargetDisplayName = "世界観",
                Reason = "詳細化",
                Payload = new ConceptProposalPayload { FieldValue = "歯車と砂が支配する永遠の黄昏世界" }
            },
            // Brand-new Character -> SHOULD be allowed
            new()
            {
                Section = ConceptSectionKind.Character,
                Operation = ConceptProposalOperation.AddItem,
                TargetDisplayName = "クロノ",
                Reason = "相棒追加",
                Payload = new ConceptProposalPayload
                {
                    Character = new ConceptCharacterCard { Name = "クロノ", Role = "相棒の自動人形" }
                }
            }
        };

        ConsultationConceptService.StageProposals(concept, incoming, pending);
        Assert.Equal(4, pending.Count);
        Assert.True(pending[0].TargetsConfirmedItem);
        Assert.True(pending[1].TargetsConfirmedItem);
        Assert.False(pending[2].TargetsConfirmedItem);
        Assert.False(pending[3].TargetsConfirmedItem);

        // Single apply on locked proposal must fail
        Assert.False(ConsultationConceptService.TryApplyProposal(concept, pending[0], out var blockReason));
        Assert.False(string.IsNullOrWhiteSpace(blockReason));
        Assert.Equal("主人公は時計塔を再起動して旅立つ（確定結末）", concept.EndingPlan.Value);

        // Bulk approve unlocked must apply ONLY the 2 unlocked proposals and skip the 2 locked ones
        var batch = ConsultationConceptService.ApplyAllUnlockedPending(concept, pending);
        Assert.Equal(2, batch.AppliedCount);
        Assert.Equal(2, batch.SkippedConfirmedCount);
        Assert.Equal("主人公は時計塔を再起動して旅立つ（確定結末）", concept.EndingPlan.Value);
        Assert.Equal("冷静沈着（確定）", lockedChar.Personality);
        Assert.Equal("歯車と砂が支配する永遠の黄昏世界", concept.WorldSetting.Value);
        Assert.Contains(concept.Characters, c => c.Name == "クロノ");

        // Manual unlock WITHOUT editing content must immediately allow applying the previously blocked proposal!
        concept.EndingPlan.IsConfirmed = false;
        lockedChar.IsConfirmed = false;
        ConsultationConceptService.ReevaluateProposalStates(concept, pending);
        Assert.False(pending[0].TargetsConfirmedItem);
        Assert.False(ConsultationConceptService.IsProposalStale(concept, pending[0]));
        Assert.True(ConsultationConceptService.TryApplyProposal(concept, pending[0], out var unlockErr), unlockErr);
        Assert.Equal("主人公が犠牲になる悲劇結末", concept.EndingPlan.Value);

        // Actual manual text edit AFTER proposal generation MUST still be detected as stale and blocked!
        lockedChar.Personality = "ユーザーが手動で書き換えた性格";
        Assert.True(ConsultationConceptService.IsProposalStale(concept, pending[1]));
        Assert.False(ConsultationConceptService.TryApplyProposal(concept, pending[1], out var staleReason));
        Assert.False(string.IsNullOrWhiteSpace(staleReason));
        Assert.Equal("ユーザーが手動で書き換えた性格", lockedChar.Personality);
    }

    [Fact]
    public void ContextBuilder_SeparatesConfirmedAndDraft_CompactsHistoryWithoutDeletingUiMessages_AndThrowsOnTier1Overflow()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);
        var novel = CreateNovel(repo, "長会話テスト");

        var session = new ConsultationSession
        {
            NovelId = novel.Id,
            SeedPlot = "起点プロット"
        };
        session.Concept.EndingPlan.Value = "絶対に守る結末";
        session.Concept.EndingPlan.IsConfirmed = true;
        session.Concept.WorldSetting.Value = "検討中の世界観";

        for (var i = 1; i <= 14; i++)
        {
            session.Messages.Add(new ConsultationTurn
            {
                Role = i % 2 == 1 ? "user" : "assistant",
                Content = $"ターン{i}の相談内容です。物語の展開や人物の動機を深く議論しています。"
            });
        }

        var built = ConsultationContextBuilder.BuildContext(novel, session, [], "次の案をください", effectiveContextLengthTokens: 4096);
        Assert.True(built.ShouldCompactHistory);
        Assert.Contains("確定済み構想", built.AssembledContext);
        Assert.Contains("絶対に守る結末", built.AssembledContext);
        Assert.Contains("検討中の世界観", built.AssembledContext);

        var eligible = ConsultationContextBuilder.GetTurnsEligibleForCompaction(session, keepRecentTurns: 6);
        Assert.Equal(8, eligible.Count);

        ConsultationContextBuilder.ApplyDigestCompaction(session, eligible, new ConsultationDigestResult
        {
            SummaryText = "序盤の8ターンで舞台と主人公の目的を固めた。",
            KeyDecisions = ["砂漠都市を舞台にする"],
            OpenQuestions = ["黒幕の正体"]
        });

        // UI history retains all 14 turns, with first 8 flagged as compacted
        Assert.Equal(14, session.Messages.Count);
        Assert.Equal(8, session.Messages.Count(m => m.IsCompactedIntoDigest));
        Assert.Equal(8, session.Digest.CompactedTurnCount);

        var afterCompact = ConsultationContextBuilder.BuildContext(novel, session, [], "次の案", effectiveContextLengthTokens: 4096);
        Assert.Contains("序盤の8ターンで舞台と主人公の目的を固めた。", afterCompact.AssembledContext);
        Assert.Equal(6, afterCompact.IncludedRecentTurnCount);

        // Tier 1 overflow MUST throw OllamaContextOverflowException instead of silently truncating confirmed concept
        session.Concept.WorldSetting.Value = new string('あ', 20000);
        Assert.Throws<OllamaContextOverflowException>(() =>
            ConsultationContextBuilder.BuildContext(novel, session, [], "質問", effectiveContextLengthTokens: 2048));
    }

    [Fact]
    public void Handoff_ToStoryBible_BatchDraft_AndNovelTree_IsIdempotentAndProtectsExistingProseAndDisabledCards()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);
        var novel = CreateNovel(repo, "引き渡しテスト作品");

        // Pre-existing disabled card and reference-linked enabled card
        var disabledChar = new CharacterProfile { Name = "アリア", ManagementLabel = "旧設定", IsEnabled = false, Personality = "旧版・触ってはいけない" };
        var activeChar = new CharacterProfile
        {
            Name = "アリア",
            ManagementLabel = "現行",
            IsEnabled = true,
            Personality = "初期性格",
            ReferenceAssetIds = ["asset-keep-01"]
        };
        novel.Bible.Characters.Add(disabledChar);
        novel.Bible.Characters.Add(activeChar);
        repo.SaveNovel(novel, []);

        // Pre-existing written episode (unloaded in memory to verify disk check!)
        var writtenEp = new NovelEpisode
        {
            NovelId = novel.Id,
            ChapterId = novel.Chapters[0].Id,
            EpisodeNumber = 1,
            Title = "既執筆の第1話",
            BodyText = "すでに執筆済みの大切な本文です。絶対に消してはいけません。",
            IsBodyLoaded = true
        };
        repo.SaveEpisode(novel, writtenEp);
        var unloadedEpisodes = repo.LoadEpisodesForNovel(novel, loadBodies: false);
        Assert.False(unloadedEpisodes[0].IsBodyLoaded);

        var session = new ConsultationSession
        {
            NovelId = novel.Id,
            SeedPlot = "種アイデア"
        };
        session.Concept.Synopsis.Value = "構想で育てた新しいあらすじ";
        session.Concept.EndingPlan.Value = "希望ある結末";
        session.Concept.Characters.Add(new ConceptCharacterCard
        {
            LinkedStoryBibleId = activeChar.Id,
            Name = "アリア",
            Personality = "更新後の性格",
            Role = "主人公"
        });
        session.Concept.Characters.Add(new ConceptCharacterCard
        {
            Name = "クロノ",
            Role = "相棒"
        });
        session.Concept.ChapterPlans.Add(new ConceptChapterPlan
        {
            Order = 0,
            LinkedChapterId = novel.Chapters[0].Id,
            Title = "第一章",
            Episodes =
            [
                new ConceptEpisodeOutline
                {
                    Order = 0,
                    LinkedEpisodeId = writtenEp.Id,
                    Title = "上書きしてはいけないタイトル",
                    OutlineMemo = "上書き禁止"
                },
                new ConceptEpisodeOutline
                {
                    Order = 1,
                    Title = "新設する第2話",
                    OutlineMemo = "第2話のあらすじ：時計塔へ向かう。",
                    TargetWordCount = 3500
                }
            ]
        });

        // 1) Handoff to StoryBible + BatchDraft
        var batchRes = ConsultationHandoffService.ApplyHandoff(
            repo,
            novel,
            unloadedEpisodes,
            session,
            new ConsultationHandoffOptions
            {
                SynopsisMergeMode = ConceptFieldMergeMode.Append,
                StructureTarget = ConceptStructureHandoffTarget.BatchDraft
            });

        Assert.Equal(1, batchRes.UpdatedCharacterCount);
        Assert.Equal(1, batchRes.AddedCharacterCount);
        Assert.Equal(1, batchRes.AddedBatchPlanItemCount);
        Assert.Equal(1, batchRes.SkippedWrittenEpisodeCount);

        // Disabled card untouched, reference asset preserved on active card
        Assert.Equal("旧版・触ってはいけない", disabledChar.Personality);
        Assert.False(disabledChar.IsEnabled);
        Assert.Equal("更新後の性格", activeChar.Personality);
        Assert.Contains("asset-keep-01", activeChar.ReferenceAssetIds);

        var savedDraft = repo.LoadBatchPlanDraft(novel);
        Assert.NotNull(savedDraft);
        Assert.Single(savedDraft!.Items);
        Assert.Equal("新設する第2話", savedDraft.Items[0].Title);

        // 2) Handoff to NovelTree (also verifies idempotency: no duplicate characters!)
        var treeRes = ConsultationHandoffService.ApplyHandoff(
            repo,
            novel,
            unloadedEpisodes,
            session,
            new ConsultationHandoffOptions
            {
                ApplyBasicFields = false,
                StructureTarget = ConceptStructureHandoffTarget.NovelTree
            });

        Assert.Equal(0, treeRes.AddedCharacterCount); // Already linked -> no duplicate!
        Assert.Equal(1, treeRes.AddedEpisodeCount);
        Assert.Equal(1, treeRes.SkippedWrittenEpisodeCount);

        // Written episode body on disk MUST remain completely intact!
        var reloadedEps = repo.LoadEpisodesForNovel(novel, loadBodies: true);
        Assert.Equal(2, reloadedEps.Count);
        var first = reloadedEps.Single(e => e.Id == writtenEp.Id);
        Assert.Equal("既執筆の第1話", first.Title);
        Assert.Equal("すでに執筆済みの大切な本文です。絶対に消してはいけません。", first.BodyText);
        var second = reloadedEps.Single(e => e.Title == "新設する第2話");
        Assert.Equal("第2話のあらすじ：時計塔へ向かう。", second.OutlineMemo);
    }

    [Fact]
    public async Task NovelDuplication_ClonesConsultationSessionWithNewIdsAndRemappedLinks()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);
        var novel = CreateNovel(repo, "複製元作品");
        var ch1 = novel.Chapters[0];
        var char1 = new CharacterProfile { Name = "アリア" };
        novel.Bible.Characters.Add(char1);
        repo.SaveNovel(novel, []);

        var ep1 = new NovelEpisode
        {
            NovelId = novel.Id,
            ChapterId = ch1.Id,
            EpisodeNumber = 1,
            Title = "第1話",
            BodyText = "本文"
        };
        repo.SaveEpisode(novel, ep1);

        var session = new ConsultationSession
        {
            NovelId = novel.Id,
            SeedPlot = "元作品の種プロット"
        };
        session.Concept.Title.Value = "元構想タイトル";
        session.Concept.Title.IsConfirmed = true;
        var cCard = new ConceptCharacterCard { Name = "アリア", LinkedStoryBibleId = char1.Id, IsConfirmed = true };
        session.Concept.Characters.Add(cCard);
        var chPlan = new ConceptChapterPlan
        {
            Title = "第一章",
            LinkedChapterId = ch1.Id,
            Episodes = [new ConceptEpisodeOutline { Title = "第1話", LinkedEpisodeId = ep1.Id }]
        };
        session.Concept.ChapterPlans.Add(chPlan);
        session.Messages.Add(new ConsultationTurn { Role = "user", Content = "テスト発言" });
        repo.SaveConsultationSession(novel, session, ConsultationConceptService.BuildStandaloneConceptMarkdown(novel, session));

        var dupResult = await NovelDuplicationService.DuplicateNovelAsync(
            paths,
            repo,
            novel,
            [ep1],
            [novel.Title]);

        Assert.True(dupResult.Success, dupResult.ErrorMessage);
        var dupNovel = dupResult.DuplicatedNovel!;
        var dupSession = repo.LoadConsultationSession(dupNovel);
        Assert.NotNull(dupSession);

        Assert.NotEqual(session.SessionId, dupSession!.SessionId);
        Assert.Equal(dupNovel.Id, dupSession.NovelId);
        Assert.Equal("元作品の種プロット", dupSession.SeedPlot);
        Assert.True(dupSession.Concept.Title.IsConfirmed);

        // Card IDs regenerated and Linked IDs remapped to duplicated novel's IDs!
        var dupCharCard = Assert.Single(dupSession.Concept.Characters);
        Assert.NotEqual(cCard.Id, dupCharCard.Id);
        Assert.Equal(dupNovel.Bible.Characters[0].Id, dupCharCard.LinkedStoryBibleId);
        Assert.NotEqual(char1.Id, dupCharCard.LinkedStoryBibleId);

        var dupChPlan = Assert.Single(dupSession.Concept.ChapterPlans);
        Assert.Equal(dupNovel.Chapters[0].Id, dupChPlan.LinkedChapterId);
        Assert.Equal(dupResult.DuplicatedEpisodes[0].Id, dupChPlan.Episodes[0].LinkedEpisodeId);

        // Editing duplicated consultation session does NOT affect source session
        dupSession.SeedPlot = "複製側で書き換え";
        repo.SaveConsultationSession(dupNovel, dupSession);
        var reloadedSource = repo.LoadConsultationSession(novel);
        Assert.Equal("元作品の種プロット", reloadedSource!.SeedPlot);
    }

    [Fact]
    public void ParseConceptConsultationResult_SalvagesPlainTextAndSkipsMalformedProposalItemsSafely()
    {
        var partialJson = """
        {
          "reply": "いいアイデアですね！",
          "followUpQuestions": ["舞台の時代背景は？"],
          "proposals": [
            { "section": "InvalidSection", "operation": "SetField", "targetName": "壊れた提案", "reason": "不正" },
            { "section": "Genre", "operation": "SetField", "targetName": "ジャンル", "reason": "確定", "fieldValue": "スチームパンク" }
          ]
        }
        """;

        var parsed = NovelAiService.ParseConceptConsultationResult(partialJson, strictJson: true);
        Assert.Equal("いいアイデアですね！", parsed.Reply);
        Assert.Single(parsed.FollowUpQuestions);
        Assert.Single(parsed.Proposals);
        Assert.Equal(ConceptSectionKind.Genre, parsed.Proposals[0].Section);
        Assert.False(string.IsNullOrWhiteSpace(parsed.ParseWarning));

        var plain = NovelAiService.ParseConceptConsultationResult("JSONではない通常の返答です。", strictJson: true);
        Assert.Equal("JSONではない通常の返答です。", plain.Reply);
        Assert.Empty(plain.Proposals);
        Assert.False(string.IsNullOrWhiteSpace(plain.ParseWarning));
    }

    [Fact]
    public void ParseConceptConsultationResult_RecoversLocalLlmMisplacedCardPayloadAndIdInTargetName()
    {
        // Reproduces exact gemma4:12b responses:
        // 1) section=Character with targetName=card ID and misplaced relationship.description
        // 2) section=Character with labeled fieldValue ("Personality: ... | Notes: ...")
        var ollamaRaw = """
        {
          "reply": "なるほど、面白い設定ですね！",
          "followUpQuestions": [],
          "proposals": [
            {
              "section": "Character",
              "operation": "UpdateItem",
              "targetName": "cchar-bb46b624",
              "reason": "コミュニケーションの特性を具体化",
              "relationship": {
                "description": "会話のリズムが独特で難解な語彙を使うため噛み合いにくい。"
              }
            },
            {
              "section": "Character",
              "operation": "UpdateItem",
              "targetName": "DeepSeekちゃん",
              "reason": "性格と補足メモを更新",
              "fieldValue": "Personality: 不思議ちゃんで内向的 | SpeechStyle: 難解な敬語 | Notes: 強制救済が発動する"
            }
          ]
        }
        """;

        var parsed = NovelAiService.ParseConceptConsultationResult(ollamaRaw, strictJson: true);
        Assert.Null(parsed.ParseWarning);
        Assert.Equal(2, parsed.Proposals.Count);

        var p1 = parsed.Proposals[0];
        Assert.Equal("cchar-bb46b624", p1.TargetItemId);
        Assert.NotNull(p1.Payload.Character);
        Assert.Contains("会話のリズムが独特", p1.Payload.Character!.Notes);

        var p2 = parsed.Proposals[1];
        Assert.NotNull(p2.Payload.Character);
        Assert.Equal("不思議ちゃんで内向的", p2.Payload.Character!.Personality);
        Assert.Equal("難解な敬語", p2.Payload.Character.SpeechStyle);
        Assert.Equal("強制救済が発動する", p2.Payload.Character.Notes);

        // Staging & applying p1 against existing card resolves human-readable TargetDisplayName and NEVER overwrites Name with ID!
        var concept = new NovelConceptDocument();
        concept.Characters.Add(new ConceptCharacterCard { Id = "cchar-bb46b624", Name = "DeepSeekちゃん", Personality = "旧性格" });
        var pending = new List<ConceptUpdateProposal>();
        ConsultationConceptService.StageProposals(concept, [p1, p2], pending);

        Assert.Equal("DeepSeekちゃん", pending[0].TargetDisplayName);
        Assert.True(ConsultationConceptService.TryApplyProposal(concept, pending[0], out var err1), err1);
        Assert.Equal("DeepSeekちゃん", concept.Characters[0].Name);
        Assert.Contains("会話のリズムが独特", concept.Characters[0].Notes);
    }

    [Fact]
    public async Task BatchLockAndManualExtractionAndResetHistory_WorkSafelyInViewModel()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);
        var novel = CreateNovel(repo, "ロックと手動抽出テスト");

        var coordinator = new WindowWorkspaceCoordinator();
        var fakeAi = new ControlledConsultationFakeAiService();
        var vm = new MainViewModel(paths, aiService: fakeAi, windowCoordinator: coordinator);
        await vm.LoadWorkspaceAsync();
        vm.SelectedNovel = vm.Novels.Single(n => n.Id == novel.Id);
        vm.ActiveTab = "Consultation";
        vm.ConfirmConsultationActionHandler = (_, _) => true;

        // Manual extraction stages proposal without auto-applying
        vm.ConsultationSeedPlot = "星を売る少年の物語";
        await vm.ExtractConceptUpdatesAsync();
        Assert.True(vm.PendingConceptProposalCount >= 1);
        Assert.True(string.IsNullOrWhiteSpace(vm.ConceptThemeAndHook));

        vm.ApproveAllUnlockedConceptProposalsCommand.Execute(null);
        Assert.False(string.IsNullOrWhiteSpace(vm.ConceptThemeAndHook));

        // Send a turn, then reset chat history only -> concept MUST remain intact
        vm.ConceptChatInput = "登場人物を相談したい";
        await vm.SendConceptConsultationAsync();
        Assert.Equal(2, vm.ConceptConsultationTurns.Count);
        vm.ResetConsultationHistoryOnlyCommand.Execute(null);
        Assert.Empty(vm.ConceptConsultationTurns);
        Assert.False(string.IsNullOrWhiteSpace(vm.ConceptThemeAndHook));

        // Batch lock blocks consultation editing/handoff for this novel
        Assert.True(coordinator.TryAcquireBatchLock(novel.Id, Guid.NewGuid(), out _));
        Assert.True(vm.IsSelectedNovelLockedByBatch);
        Assert.False(vm.CanEditConsultationMode);
    }

    private sealed class ControlledConsultationFakeAiService : INovelAiService
    {
        public Task<EpisodeDraftResult> DraftEpisodeAsync(EpisodeDraftRequest request, AppSettings settings, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<EpisodeContinueResult> ContinueEpisodeAsync(EpisodeContinueRequest request, AppSettings settings, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<EpisodeRevisionResult> ReviseEpisodeAsync(EpisodeRevisionRequest request, AppSettings settings, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<ConsultationResult> ConsultStoryAsync(ConsultationRequest request, AppSettings settings, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<EpisodeAnalysisResult> AnalyzeEpisodeAndExtractSettingsAsync(NovelProject novel, NovelEpisode episode, AppSettings settings, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<ConsistencyCheckResult> CheckConsistencyAsync(NovelProject novel, IReadOnlyList<NovelEpisode> targetEpisodes, AppSettings settings, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<RedundancyCheckResult> CheckRedundancyAsync(RedundancyCheckRequest request, AppSettings settings, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IllustrationProposalResult> ProposeIllustrationsAsync(NovelProject novel, NovelEpisode episode, IReadOnlyList<ReferenceAsset> availableAssets, AppSettings settings, CancellationToken ct = default) => throw new NotImplementedException();

        public Task<ConceptConsultationResult> ConsultConceptAsync(ConceptConsultationRequest request, AppSettings settings, CancellationToken ct = default)
        {
            return Task.FromResult(new ConceptConsultationResult
            {
                Reply = "自動人形の相棒『クロノ』はどうでしょう？記憶を秒針に刻む設定が魅力的です。",
                FollowUpQuestions = ["クロノの口調は敬語とタメ口どちらにしますか？"],
                Proposals =
                [
                    new ConceptUpdateProposal
                    {
                        Section = ConceptSectionKind.Character,
                        Operation = ConceptProposalOperation.AddItem,
                        TargetDisplayName = "クロノ",
                        Reason = "対話で提案した相棒キャラクター",
                        Payload = new ConceptProposalPayload
                        {
                            Character = new ConceptCharacterCard
                            {
                                Name = "クロノ",
                                Role = "相棒の自動人形",
                                Personality = "誠実で少し皮肉屋"
                            }
                        }
                    }
                ]
            });
        }

        public Task<ConceptExtractionResult> ExtractConceptUpdatesAsync(ConceptExtractionRequest request, AppSettings settings, CancellationToken ct = default)
        {
            return Task.FromResult(new ConceptExtractionResult
            {
                Summary = "テーマ案を抽出しました。",
                Proposals =
                [
                    new ConceptUpdateProposal
                    {
                        Section = ConceptSectionKind.ThemeAndHook,
                        Operation = ConceptProposalOperation.SetField,
                        TargetDisplayName = "テーマ・魅力・フック",
                        Reason = "起点プロットから整理",
                        Payload = new ConceptProposalPayload { FieldValue = "失われた光と記憶を取り戻す旅" }
                    }
                ]
            });
        }

        public Task<ConsultationDigestResult> SummarizeConsultationHistoryAsync(ConsultationDigestRequest request, AppSettings settings, CancellationToken ct = default)
        {
            return Task.FromResult(new ConsultationDigestResult
            {
                SummaryText = "圧縮された相談要約",
                KeyDecisions = ["主要方針を合意"],
                OpenQuestions = ["結末の細部"]
            });
        }
    }
}
