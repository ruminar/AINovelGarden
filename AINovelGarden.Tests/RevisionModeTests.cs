using System.IO;
using System.Windows;
using System.Windows.Documents;
using AINovelGarden.Models;
using AINovelGarden.Services;
using AINovelGarden.ViewModels;
using AINovelGarden.Views;
using Xunit;

namespace AINovelGarden.Tests;

public sealed class RevisionModeTests : IDisposable
{
    private readonly string _tempDir;
    private readonly PortablePathService _paths;
    private readonly WorkspaceRepository _repo;

    public RevisionModeTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"AINovelGarden_RevTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _paths = new PortablePathService(_tempDir);
        _repo = new WorkspaceRepository(_paths);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
            // Ignore cleanup errors
        }
    }

    [Fact]
    public void FromPlainText_WithoutSavedState_InitializesAllParagraphsUnlocked()
    {
        var text = "朝の光が差した。\n「おはよう」\nクラスが静まり返る。";
        var res = ParagraphLockDocument.FromPlainText(text);

        Assert.False(res.WasExternalEdit);
        Assert.Equal(3, res.Document.LineCount);
        Assert.Equal(0, res.Document.LockedParagraphCount);
        Assert.All(res.Document.Paragraphs, p => Assert.False(p.IsLocked));
    }

    [Fact]
    public void ApplyUserTextEdit_AutoLocksNewAndModifiedNonEmptyLines_AndKeepsEmptyLinesUnlocked()
    {
        var doc = ParagraphLockDocument.FromPlainText("一段落目\n「二段落目」\n三段落目").Document;
        Assert.Equal(0, doc.LockedParagraphCount);

        // User edits only line 1 (standalone dialogue without blank lines) and adds an empty line + new line 4
        var changed = doc.ApplyUserTextEdit("一段落目\n「二段落目を修正」\n三段落目\n\n新しく書いた段落");
        Assert.True(changed);
        Assert.Equal(5, doc.LineCount);
        Assert.False(doc.Paragraphs[0].IsLocked);
        Assert.True(doc.Paragraphs[1].IsLocked);
        Assert.False(doc.Paragraphs[2].IsLocked);
        Assert.False(doc.Paragraphs[3].IsLocked); // empty line never locked
        Assert.True(doc.Paragraphs[4].IsLocked);  // newly typed non-empty line auto-locked
    }

    [Fact]
    public void SingleDialogueLine_WithoutBlankLines_CanBeIndependentlyLockedAndUnlocked()
    {
        var doc = ParagraphLockDocument.FromPlainText("地の文A\n「台詞B」\n地の文C").Document;
        Assert.True(doc.SetLockForRange(1, 1, isLocked: true));

        Assert.False(doc.Paragraphs[0].IsLocked);
        Assert.True(doc.Paragraphs[1].IsLocked);
        Assert.False(doc.Paragraphs[2].IsLocked);

        Assert.True(doc.ToggleLockForRange(1, 1));
        Assert.False(doc.Paragraphs[1].IsLocked);
    }

    [Fact]
    public void ExternalEditRealignment_PreservesLocksAndDisambiguatesDuplicateDialogueLines()
    {
        var original = "導入。\n「はい」\n中盤の会話。\n「はい」\n結末。";
        var doc = ParagraphLockDocument.FromPlainText(original).Document;
        // Lock only the SECOND "「はい」" (line 3) and "結末。" (line 4)
        doc.SetLockForRange(3, 4, isLocked: true);

        var anchors = doc.ExportAnchors();
        var oldHash = doc.ComputeCurrentBodyHash();

        // Externally insert a new paragraph at the top and edit "中盤の会話。"
        var editedExternally = "追加した冒頭。\n導入。\n「はい」\n中盤の会話を書き換えた。\n「はい」\n結末。";
        var realign = ParagraphLockDocument.FromPlainText(editedExternally, anchors, oldHash);

        Assert.True(realign.WasExternalEdit);
        Assert.Equal(2, realign.RealignedLockCount);
        Assert.Equal(0, realign.LostLockCount);
        Assert.False(realign.Document.Paragraphs[2].IsLocked); // first "「はい」" stays unlocked
        Assert.True(realign.Document.Paragraphs[4].IsLocked);  // second "「はい」" realigned cleanly!
        Assert.True(realign.Document.Paragraphs[5].IsLocked);  // "結末。" realigned cleanly!
    }

    [Fact]
    public void SlotPartition_MergesAdjacentLockedParagraphs_AndSplitsOnBlankLineOrUnlockedLine()
    {
        // Lines 0 & 1 locked consecutively (should merge into L1);
        // Line 2 is empty (unlocked -> creates G1 between L1 and L2);
        // Line 3 locked (L2); Line 4 unlocked dialogue (G2); Line 5 locked (L3).
        var doc = new ParagraphLockDocument(
        [
            new RevisionParagraph("メロスは激怒した。", true),
            new RevisionParagraph("「必ず王を除かなければならぬ」", true),
            new RevisionParagraph("", false),
            new RevisionParagraph("彼は走り出した。", true),
            new RevisionParagraph("「待ってくれ！」", false),
            new RevisionParagraph("振り返る余裕はなかった。", true)
        ]);

        var partition = RevisionSlotEngine.Partition(doc);

        Assert.Equal(3, partition.Anchors.Count);
        Assert.Equal(4, partition.Slots.Count);
        Assert.Equal("メロスは激怒した。\n「必ず王を除かなければならぬ」", partition.Anchors[0].JoinedText);
        Assert.Equal("彼は走り出した。", partition.Anchors[1].JoinedText);
        Assert.Equal("振り返る余裕はなかった。", partition.Anchors[2].JoinedText);
        Assert.Equal("「待ってくれ！」", partition.Slots[2].OriginalText);
    }

    [Fact]
    public void AssembleProposal_GuaranteesLockedVerbatimAndOrder_StripsTagsAndBoundaryEchoes()
    {
        var doc = new ParagraphLockDocument(
        [
            new RevisionParagraph("元の冒頭。", false),
            new RevisionParagraph("「ランドセルから猫が出てきたんです」", true),
            new RevisionParagraph("", false),
            new RevisionParagraph("クラス中が一斉に息をのんだ。", false),
            new RevisionParagraph("「えっ、なんで猫がそこに！？」", true)
        ]);

        var partition = RevisionSlotEngine.Partition(doc);
        var aiResponse = new RevisionAiResponse
        {
            Summary = "冒頭と間を強化しました。",
            Slots =
            [
                new RevisionAiSlotOutput
                {
                    SlotId = "G0",
                    // Includes leaked tag AND boundary echo of L1!
                    Text = "[[SLOT:G0]]\n冷たい朝の空気が教室に満ちていた。\n「ランドセルから猫が出てきたんです」",
                    Note = "冒頭加筆"
                },
                new RevisionAiSlotOutput
                {
                    SlotId = "G1",
                    // Echoes L1 at start and L2 at end!
                    Text = "「ランドセルから猫が出てきたんです」\n誰もが自分の目を疑い、黒板のチョークが床に転がった。\n「えっ、なんで猫がそこに！？」",
                    Note = "反応を具体化"
                },
                new RevisionAiSlotOutput
                {
                    SlotId = "G99", // unknown slot should be ignored safely
                    Text = "無視されるべきテキスト"
                }
            ]
        };

        var proposal = RevisionSlotEngine.AssembleProposal(
            doc,
            partition,
            aiResponse,
            "緊張感を高めて",
            nameof(RevisionPresetKind.BridgeAndExpand),
            "Ollama (test)");

        Assert.Equal(1, proposal.IgnoredUnknownSlotCount);
        Assert.Equal(3, proposal.SanitizedBoundaryCount); // 1 in G0 + 2 in G1
        Assert.DoesNotContain("[[SLOT:", proposal.AssembledText);
        Assert.DoesNotContain("無視されるべきテキスト", proposal.AssembledText);

        var assembledLines = proposal.AssembledText.Split('\n');
        Assert.Equal(
            [
                "冷たい朝の空気が教室に満ちていた。",
                "「ランドセルから猫が出てきたんです」",
                "誰もが自分の目を疑い、黒板のチョークが床に転がった。",
                "「えっ、なんで猫がそこに！？」"
            ],
            assembledLines);

        // Verify locked line indices point to the exact original locked paragraphs in order
        Assert.Equal([1, 3], proposal.AssembledLockedLineIndices);
    }

    [Fact]
    public void IllustrationMarker_IsImplicitlyProtectedEvenWhenUnlocked()
    {
        var doc = new ParagraphLockDocument(
        [
            new RevisionParagraph("導入文。", false),
            new RevisionParagraph("{{ILLUSTRATION:ill-001}}", false),
            new RevisionParagraph("結びの文。", false)
        ]);

        var partition = RevisionSlotEngine.Partition(doc);
        Assert.Single(partition.Anchors);
        Assert.Equal("{{ILLUSTRATION:ill-001}}", partition.Anchors[0].JoinedText);
        Assert.False(partition.Anchors[0].HasUserLockedLines);

        var aiResponse = new RevisionAiResponse
        {
            Summary = "前後を書き直し",
            Slots =
            [
                new RevisionAiSlotOutput { SlotId = "G0", Text = "新しい導入文。" },
                new RevisionAiSlotOutput { SlotId = "G1", Text = "新しい結びの文。" }
            ]
        };

        var proposal = RevisionSlotEngine.AssembleProposal(doc, partition, aiResponse, "", "RewriteUnlocked", "Test");
        Assert.Contains("{{ILLUSTRATION:ill-001}}", proposal.AssembledText);
        Assert.Empty(proposal.AssembledLockedLineIndices); // implicit anchor does NOT turn into a user lock
    }

    [Fact]
    public void ApplyProposalSlot_SequentialAndStaleGuard_WorkCorrectly()
    {
        var doc = new ParagraphLockDocument(
        [
            new RevisionParagraph("冒頭A", false),
            new RevisionParagraph("固定文L1", true),
            new RevisionParagraph("末尾B", false)
        ]);

        var partition = RevisionSlotEngine.Partition(doc);
        var proposal = RevisionSlotEngine.AssembleProposal(
            doc,
            partition,
            new RevisionAiResponse
            {
                Summary = "両側を改善",
                Slots =
                [
                    new RevisionAiSlotOutput { SlotId = "G0", Text = "新冒頭A1\n新冒頭A2" },
                    new RevisionAiSlotOutput { SlotId = "G1", Text = "新末尾B1" }
                ]
            },
            "",
            "RewriteUnlocked",
            "Test");

        // 1. Apply only G0 first
        var r1 = RevisionSlotEngine.ApplyProposalSlot(doc, proposal, "G0");
        Assert.Equal(RevisionApplyStatus.Applied, r1.Status);
        Assert.Equal("新冒頭A1\n新冒頭A2\n固定文L1\n末尾B", doc.ToNormalizedText());
        Assert.False(doc.Paragraphs[0].IsLocked); // AI text unlocked
        Assert.False(doc.Paragraphs[1].IsLocked); // AI text unlocked
        Assert.True(doc.Paragraphs[2].IsLocked);  // L1 remains locked!
        Assert.False(doc.Paragraphs[3].IsLocked);

        // 2. Apply G1 sequentially right after -> baseline updated cleanly so this succeeds!
        var r2 = RevisionSlotEngine.ApplyProposalSlot(doc, proposal, "G1");
        Assert.Equal(RevisionApplyStatus.Applied, r2.Status);
        Assert.Equal("新冒頭A1\n新冒頭A2\n固定文L1\n新末尾B1", doc.ToNormalizedText());
        Assert.True(proposal.IsFullyApplied);

        // 3. Stale guard: generate a new proposal, then edit doc manually -> apply must be blocked
        var part2 = RevisionSlotEngine.Partition(doc);
        var prop2 = RevisionSlotEngine.AssembleProposal(
            doc,
            part2,
            new RevisionAiResponse
            {
                Summary = "テスト",
                Slots = [new RevisionAiSlotOutput { SlotId = "G0", Text = "別案" }]
            },
            "",
            "RewriteUnlocked",
            "Test");

        doc.ApplyUserTextEdit("手動変更した冒頭\n新冒頭A2\n固定文L1\n新末尾B1");
        var staleResult = RevisionSlotEngine.ApplyProposalAll(doc, prop2);
        Assert.Equal(RevisionApplyStatus.BodyModifiedSinceGeneration, staleResult.Status);
    }

    [Fact]
    public void AroundSelectionScope_FreezesDistantUnlockedLinesWithoutLockingThem()
    {
        var doc = new ParagraphLockDocument(
        [
            new RevisionParagraph("遠い冒頭（未ロック）", false),
            new RevisionParagraph("固定見出し", true),
            new RevisionParagraph("ここだけ推敲したい", false),
            new RevisionParagraph("固定結び", true),
            new RevisionParagraph("遠い末尾（未ロック）", false)
        ]);

        var partition = RevisionSlotEngine.Partition(doc, RevisionTargetScope.AroundSelection, 2, 2);
        var proposal = RevisionSlotEngine.AssembleProposal(
            doc,
            partition,
            new RevisionAiResponse
            {
                Summary = "中央だけ推敲",
                Slots =
                [
                    new RevisionAiSlotOutput { SlotId = "G1", Text = "推敲後の中央段落" }
                ]
            },
            "",
            "RewriteUnlocked",
            "Test");

        var apply = RevisionSlotEngine.ApplyProposalAll(doc, proposal);
        Assert.Equal(RevisionApplyStatus.Applied, apply.Status);
        Assert.Equal("遠い冒頭（未ロック）\n固定見出し\n推敲後の中央段落\n固定結び\n遠い末尾（未ロック）", doc.ToNormalizedText());
        Assert.False(doc.Paragraphs[0].IsLocked); // distant unlocked stayed unlocked
        Assert.True(doc.Paragraphs[1].IsLocked);
        Assert.False(doc.Paragraphs[2].IsLocked);
        Assert.True(doc.Paragraphs[3].IsLocked);
        Assert.False(doc.Paragraphs[4].IsLocked); // distant unlocked stayed unlocked
    }

    [Fact]
    public void RevisionHistoryStack_UndoAndRedoRestoreTextAndLocksAtomically()
    {
        var doc = ParagraphLockDocument.FromPlainText("段落A\n段落B").Document;
        var history = new RevisionHistoryStack();

        history.PushUndoCheckpoint(doc.Paragraphs, caretLine: 0);
        doc.SetLockForRange(0, 0, true);

        history.PushUndoCheckpoint(doc.Paragraphs, caretLine: 1);
        doc.ApplyUserTextEdit("段落A\n段落Bを改変");

        Assert.True(doc.Paragraphs[0].IsLocked);
        Assert.True(doc.Paragraphs[1].IsLocked);

        var undo1 = history.Undo(doc.Paragraphs, 1);
        Assert.NotNull(undo1);
        doc.ReplaceAll(undo1!.Paragraphs);
        Assert.Equal("段落A\n段落B", doc.ToNormalizedText());
        Assert.True(doc.Paragraphs[0].IsLocked);
        Assert.False(doc.Paragraphs[1].IsLocked);

        var undo2 = history.Undo(doc.Paragraphs, 0);
        Assert.NotNull(undo2);
        doc.ReplaceAll(undo2!.Paragraphs);
        Assert.False(doc.Paragraphs[0].IsLocked);

        var redo1 = history.Redo(doc.Paragraphs, 0);
        Assert.NotNull(redo1);
        doc.ReplaceAll(redo1!.Paragraphs);
        Assert.True(doc.Paragraphs[0].IsLocked);
    }

    [Fact]
    public async Task PersistenceAndNovelDuplication_CloneRevisionStateIndependently()
    {
        var novel = new NovelProject
        {
            Title = "推敲テスト小説",
            Chapters = [new NovelChapter { Order = 0, ChapterNumber = 1, Title = "第一章" }]
        };
        _repo.SaveNovel(novel, []);

        var ep = new NovelEpisode
        {
            NovelId = novel.Id,
            ChapterId = novel.Chapters[0].Id,
            EpisodeNumber = 1,
            Title = "第1話",
            BodyText = "冒頭\n「絶対に残す台詞」\n結び"
        };
        _repo.SaveEpisode(novel, ep);

        var state = new EpisodeRevisionState
        {
            EpisodeId = ep.Id,
            SyncedBodyHash = ParagraphLockDocument.ComputeBodyHash(ep.BodyText),
            LockedParagraphs = [new LockedParagraphAnchor { LineIndex = 1, Text = "「絶対に残す台詞」" }],
            LastInstruction = "情景を足す"
        };
        _repo.SaveEpisodeRevisionState(novel, ep, state);

        // Verify body.txt stays pure UTF-8 without any lock markup
        var bodyPath = Path.Combine(_paths.GetEpisodeDirectory(novel.FolderName, ep.FolderName), "body.txt");
        var bodyDisk = File.ReadAllText(bodyPath);
        Assert.DoesNotContain("[[LOCKED", bodyDisk);
        Assert.Equal(ep.BodyText, bodyDisk);

        // Duplicate entire novel and verify revision-state.json is cloned with remapped EpisodeId
        var dup = await NovelDuplicationService.DuplicateNovelAsync(_paths, _repo, novel, [ep], [novel.Title]);
        Assert.True(dup.Success);
        Assert.NotNull(dup.DuplicatedNovel);
        Assert.Single(dup.DuplicatedEpisodes);

        var dupEp = dup.DuplicatedEpisodes[0];
        var dupState = _repo.LoadEpisodeRevisionState(dup.DuplicatedNovel, dupEp);
        Assert.NotNull(dupState);
        Assert.Equal(dupEp.Id, dupState!.EpisodeId);
        Assert.NotEqual(ep.Id, dupState.EpisodeId);
        Assert.Single(dupState.LockedParagraphs);
        Assert.Equal("「絶対に残す台詞」", dupState.LockedParagraphs[0].Text);
        Assert.Equal("情景を足す", dupState.LastInstruction);
    }

    [Fact]
    public void ParseRevisionSlotsResponse_SupportsTextAndParagraphsArray_RejectsMalformedJson()
    {
        var validJson = """
            ```json
            {
              "summary": "要点整理",
              "slots": [
                { "slotId": "G0", "text": "一行目\n二行目", "note": "加筆" },
                { "slotId": "G1", "paragraphs": ["三行目", "四行目"], "note": "配列形式" }
              ]
            }
            ```
            """;

        var parsed = NovelAiService.ParseRevisionSlotsResponse(validJson);
        Assert.Equal("要点整理", parsed.Summary);
        Assert.Equal(2, parsed.Slots.Count);
        Assert.Equal("一行目\n二行目", parsed.Slots[0].Text);
        Assert.Equal("三行目\n四行目", parsed.Slots[1].Text);

        Assert.Throws<InvalidOperationException>(() => NovelAiService.ParseRevisionSlotsResponse("これはJSONではありません"));
    }

    [Fact]
    public async Task MainViewModel_RevisionWorkflow_IsNonDestructiveOnGenerate_AndAppliesCleanly()
    {
        var fakeAi = new FakeRevisionAiService(new RevisionAiResponse
        {
            Summary = "前後を加筆しました",
            Slots =
            [
                new RevisionAiSlotOutput { SlotId = "G0", Text = "静かな放課後の教室。", Note = "導入" },
                new RevisionAiSlotOutput { SlotId = "G1", Text = "誰もが息を呑んだ。", Note = "余韻" }
            ]
        });

        var vm = new MainViewModel(_paths, aiService: fakeAi);
        Assert.True(MainViewModel.IsEpisodeScopeTab("Revision"));

        // Seed manuscript with 1 locked dialogue line
        vm.ActiveTab = "Revision";
        vm.OnRevisionEditorUserTextChanged("「ランドセルから猫が出てきたんです」", caretLine: 0);
        Assert.Single(vm.CurrentRevisionParagraphs);
        Assert.True(vm.CurrentRevisionParagraphs[0].IsLocked);

        var bodyBeforeGenerate = vm.EpisodeBodyText;

        // Generate AI proposal -> left manuscript & body.txt must NOT change!
        vm.RevisionModeInstruction = "前後に情景を足してください";
        await vm.GenerateRevisionProposalAsync();

        Assert.Equal(bodyBeforeGenerate, vm.EpisodeBodyText);
        Assert.True(vm.HasSelectedRevisionProposal);
        Assert.Single(vm.RevisionProposalHistory);
        Assert.True(vm.CanApplySelectedRevisionProposalAll);

        // Apply all -> left manuscript updates, locked line stays locked, AI lines are unlocked
        vm.ApplySelectedRevisionProposalAll();
        Assert.Equal("静かな放課後の教室。\n「ランドセルから猫が出てきたんです」\n誰もが息を呑んだ。", ParagraphLockDocument.NormalizeLineEndings(vm.EpisodeBodyText));
        Assert.False(vm.CurrentRevisionParagraphs[0].IsLocked);
        Assert.True(vm.CurrentRevisionParagraphs[1].IsLocked);
        Assert.False(vm.CurrentRevisionParagraphs[2].IsLocked);

        // Undo restores exact pre-apply manuscript and lock state
        Assert.True(vm.CanRevisionUndo);
        vm.ExecuteRevisionUndo();
        Assert.Equal("「ランドセルから猫が出てきたんです」", ParagraphLockDocument.NormalizeLineEndings(vm.EpisodeBodyText));
        Assert.True(vm.CurrentRevisionParagraphs[0].IsLocked);
        // Cleanup event subscriptions
        vm.ReleaseEventSubscriptions();
    }

    [Fact]
    public void ContinuousLockAndUnlockModes_PersistAcrossClicks_RespectUndoRedo_AndReturnToNormalEdit()
    {
        var vm = new MainViewModel(_paths);
        try
        {
            vm.ActiveTab = "Revision";
            vm.OnRevisionEditorUserTextChanged("一段落目\n「台詞二段落目」\n\n三段落目\n四段落目", caretLine: 0);
            vm.ApplyLockAllOperation(isLocked: false); // start all unlocked

            // Enter Continuous Lock mode
            vm.SetRevisionPointerModeCommand.Execute("ContinuousLock");
            Assert.Equal(RevisionPointerMode.ContinuousLock, vm.RevisionPointerMode);
            Assert.True(vm.IsRevisionContinuousLockMode);
            Assert.True(vm.IsRevisionLeftEditorReadOnly);

            // Click multiple paragraphs sequentially — mode must stay active after each click
            Assert.True(vm.ApplyRevisionPointerActionToLine(0, pushUndoCheckpoint: true));
            Assert.Equal(RevisionPointerMode.ContinuousLock, vm.RevisionPointerMode);
            Assert.True(vm.CurrentRevisionParagraphs[0].IsLocked);

            Assert.True(vm.ApplyRevisionPointerActionToLine(1, pushUndoCheckpoint: true));
            Assert.Equal(RevisionPointerMode.ContinuousLock, vm.RevisionPointerMode);
            Assert.True(vm.CurrentRevisionParagraphs[1].IsLocked);

            // Clicking empty line (2) or already-locked line (1) is a safe no-op (does not push junk Undo)
            Assert.False(vm.ApplyRevisionPointerActionToLine(2, pushUndoCheckpoint: true));
            Assert.False(vm.ApplyRevisionPointerActionToLine(1, pushUndoCheckpoint: true));

            // Undo reverses line 1 lock while staying in ContinuousLock mode
            vm.ExecuteRevisionUndo();
            Assert.True(vm.CurrentRevisionParagraphs[0].IsLocked);
            Assert.False(vm.CurrentRevisionParagraphs[1].IsLocked);
            Assert.Equal(RevisionPointerMode.ContinuousLock, vm.RevisionPointerMode);

            // Redo restores line 1 lock cleanly
            vm.ExecuteRevisionRedo();
            Assert.True(vm.CurrentRevisionParagraphs[1].IsLocked);

            // Drag-paint batching: lock line 3 (push undo) then line 4 (same drag, no extra undo) -> single Undo reverts both!
            Assert.True(vm.ApplyRevisionPointerActionToLine(3, pushUndoCheckpoint: true));
            Assert.True(vm.ApplyRevisionPointerActionToLine(4, pushUndoCheckpoint: false));
            Assert.True(vm.CurrentRevisionParagraphs[3].IsLocked);
            Assert.True(vm.CurrentRevisionParagraphs[4].IsLocked);
            vm.ExecuteRevisionUndo();
            Assert.False(vm.CurrentRevisionParagraphs[3].IsLocked);
            Assert.False(vm.CurrentRevisionParagraphs[4].IsLocked);

            // Switch to Continuous Unlock mode and unlock line 0 & line 1 sequentially
            vm.SetRevisionPointerModeCommand.Execute("ContinuousUnlock");
            Assert.True(vm.IsRevisionContinuousUnlockMode);
            Assert.True(vm.ApplyRevisionPointerActionToLine(0, pushUndoCheckpoint: true));
            Assert.True(vm.ApplyRevisionPointerActionToLine(1, pushUndoCheckpoint: true));
            Assert.False(vm.CurrentRevisionParagraphs[0].IsLocked);
            Assert.False(vm.CurrentRevisionParagraphs[1].IsLocked);
            Assert.True(vm.IsRevisionContinuousUnlockMode);

            // Clicking active mode button again toggles back to NormalEdit
            vm.SetRevisionPointerModeCommand.Execute("ContinuousUnlock");
            Assert.Equal(RevisionPointerMode.NormalEdit, vm.RevisionPointerMode);
            Assert.True(vm.IsRevisionNormalEditMode);
            Assert.False(vm.IsRevisionLeftEditorReadOnly);

            // Leaving Revision tab also safely resets to NormalEdit
            vm.SetRevisionPointerModeCommand.Execute("ContinuousLock");
            Assert.True(vm.IsRevisionContinuousLockMode);
            vm.ActiveTab = "Writing";
            Assert.Equal(RevisionPointerMode.NormalEdit, vm.RevisionPointerMode);
        }
        finally
        {
            vm.ReleaseEventSubscriptions();
        }
    }

    [Fact]
    public void RevisionModeView_StaBindingAndFlowDocumentExtraction_SmokeTest()
    {
        Exception? staException = null;
        var thread = new Thread(() =>
        {
            MainViewModel? vm = null;
            RevisionModeView? view = null;
            try
            {
                if (Application.Current is null)
                {
                    var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                    app.Resources.MergedDictionaries.Add(new ResourceDictionary
                    {
                        Source = new Uri("pack://application:,,,/AINovelGarden;component/Themes/LightColors.xaml", UriKind.Absolute)
                    });
                    app.Resources.MergedDictionaries.Add(new ResourceDictionary
                    {
                        Source = new Uri("pack://application:,,,/AINovelGarden;component/Themes/NovelGardenTheme.xaml", UriKind.Absolute)
                    });
                }

                vm = new MainViewModel(_paths);
                vm.ActiveTab = "Revision";
                view = new RevisionModeView { DataContext = vm };
                view.Measure(new Size(1100, 760));
                view.Arrange(new Rect(0, 0, 1100, 760));
                view.UpdateLayout();

                // Verify FlowDocument plain text extraction handles multi-paragraph + inline LineBreak cleanly
                var flow = new FlowDocument();
                var p1 = new Paragraph(new Run("第一段落"));
                var p2 = new Paragraph();
                p2.Inlines.Add(new Run("台詞A"));
                p2.Inlines.Add(new LineBreak());
                p2.Inlines.Add(new Run("台詞B"));
                flow.Blocks.Add(p1);
                flow.Blocks.Add(p2);

                var (extracted, hadLineBreaks) = RevisionModeView.ExtractPlainTextFromDocument(flow);
                Assert.True(hadLineBreaks);
                Assert.Equal("第一段落\n台詞A\n台詞B", extracted);
            }
            catch (Exception ex)
            {
                staException = ex;
            }
            finally
            {
                if (view is not null) view.DataContext = null;
                vm?.ReleaseEventSubscriptions();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(15)), "WPF STA smoke test timed out.");
        Assert.Null(staException);
    }

    private sealed class FakeRevisionAiService(RevisionAiResponse response) : INovelAiService
    {
        public Task<RevisionAiResponse> GenerateRevisionSlotsAsync(RevisionModeRequest request, AppSettings settings, CancellationToken ct = default)
            => Task.FromResult(response);

        public Task<EpisodeDraftResult> DraftEpisodeAsync(EpisodeDraftRequest request, AppSettings settings, CancellationToken ct = default)
            => throw new NotImplementedException();
        public Task<EpisodeContinueResult> ContinueEpisodeAsync(EpisodeContinueRequest request, AppSettings settings, CancellationToken ct = default)
            => throw new NotImplementedException();
        public Task<EpisodeRevisionResult> ReviseEpisodeAsync(EpisodeRevisionRequest request, AppSettings settings, CancellationToken ct = default)
            => throw new NotImplementedException();
        public Task<ConsultationResult> ConsultStoryAsync(ConsultationRequest request, AppSettings settings, CancellationToken ct = default)
            => throw new NotImplementedException();
        public Task<EpisodeAnalysisResult> AnalyzeEpisodeAndExtractSettingsAsync(NovelProject novel, NovelEpisode episode, AppSettings settings, CancellationToken ct = default)
            => throw new NotImplementedException();
        public Task<ConsistencyCheckResult> CheckConsistencyAsync(NovelProject novel, IReadOnlyList<NovelEpisode> targetEpisodes, AppSettings settings, CancellationToken ct = default)
            => throw new NotImplementedException();
        public Task<RedundancyCheckResult> CheckRedundancyAsync(RedundancyCheckRequest request, AppSettings settings, CancellationToken ct = default)
            => throw new NotImplementedException();
        public Task<IllustrationProposalResult> ProposeIllustrationsAsync(NovelProject novel, NovelEpisode episode, IReadOnlyList<ReferenceAsset> availableAssets, AppSettings settings, CancellationToken ct = default)
            => throw new NotImplementedException();
    }
}
