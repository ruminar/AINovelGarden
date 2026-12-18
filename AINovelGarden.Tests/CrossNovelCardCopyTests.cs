using System.IO;
using System.Text;
using AINovelGarden.Models;
using AINovelGarden.Services;
using AINovelGarden.ViewModels;
using Xunit;

namespace AINovelGarden.Tests;

public sealed class CrossNovelCardCopyTests : IDisposable
{
    private readonly string _root;

    public CrossNovelCardCopyTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "AINovelGarden_BibleCopyTests_" + Guid.NewGuid().ToString("N")[..8]);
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
    public void CopyAllFiveCardTypes_ToEmptyTargetLists_PreservesEnabledStateManagementLabelAndFields_RejectsMismatchedTabsAndKeepsSameNovelReorder()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);

        var sourceNovel = CreateNovel(repo, "コピー元作品");
        sourceNovel.Bible.Characters.Add(new CharacterProfile
        {
            Name = "アリス",
            ManagementLabel = "終盤フォーム",
            IsEnabled = false, // Disabled state MUST be preserved on cross-novel copy!
            Reading = "ありす",
            Role = "主人公",
            Appearance = "銀髪と星のマント",
            Personality = "冷静沈着",
            SpeechStyle = "丁寧語",
            Abilities = "星詠み",
            CurrentStatusAndChanges = "封印解除済み"
        });
        sourceNovel.Bible.Characters.Add(new CharacterProfile
        {
            Name = "レオン",
            IsEnabled = true,
            Role = "相棒"
        });
        sourceNovel.Bible.Relationships.Add(new CharacterRelationship
        {
            IsEnabled = false,
            FromCharacterName = "アリス",
            ToCharacterName = "レオン",
            RelationType = "共闘",
            Description = "背中を預ける関係"
        });
        sourceNovel.Bible.LoreEntries.Add(new LoreEntry
        {
            Name = "白銀塔",
            ManagementLabel = "再建後",
            IsEnabled = false,
            Category = LoreCategory.Facility,
            Summary = "王都中央の魔導塔",
            Details = "最上階に星時計がある"
        });
        sourceNovel.Bible.TimelineEvents.Add(new TimelineEvent
        {
            IsEnabled = false,
            EpisodeLabel = "第3話",
            Title = "星時計の起動",
            Description = "塔の鐘が鳴り響く",
            CharacterChanges = "アリスの魔力が覚醒"
        });
        sourceNovel.Bible.Foreshadowings.Add(new ForeshadowingEntry
        {
            Title = "割れた懐中時計",
            Description = "三時で止まったままの時計",
            PlantedInEpisode = "第1話",
            Status = ForeshadowingStatus.Hinted,
            ResolutionNotes = "最終章で回収予定"
        });
        repo.SaveNovel(sourceNovel, []);

        // Target novel starts completely EMPTY in all 5 lists
        var targetNovel = CreateNovel(repo, "コピー先作品");
        repo.SaveNovel(targetNovel, []);

        var coordinator = new WindowWorkspaceCoordinator();
        var srcVm = new MainViewModel(paths, windowCoordinator: coordinator);
        srcVm.SelectedNovel = srcVm.Novels.First(n => n.Id == sourceNovel.Id);
        srcVm.ActiveTab = "Bible";

        var dstVm = new MainViewModel(paths, windowCoordinator: coordinator, detachedNovelId: targetNovel.Id);
        dstVm.ActiveTab = "Bible";

        Assert.Empty(dstVm.BibleCharacters);
        Assert.Empty(dstVm.BibleRelationships);
        Assert.Empty(dstVm.BibleLoreEntries);
        Assert.Empty(dstVm.BibleTimelineEvents);
        Assert.Empty(dstVm.BibleForeshadowings);

        // 1. Cross-tab mismatch MUST be rejected cleanly
        var charPayload = MakePayload(srcVm, srcVm.BibleCharacters[0]);
        Assert.False(dstVm.CanAcceptCrossNovelBibleDrop(charPayload, StoryBibleCardKind.Lore));
        Assert.False(dstVm.CanAcceptCrossNovelBibleDrop(charPayload, StoryBibleCardKind.Relationship));
        Assert.False(dstVm.CanAcceptCrossNovelBibleDrop(charPayload, StoryBibleCardKind.TimelineEvent));
        Assert.False(dstVm.CanAcceptCrossNovelBibleDrop(charPayload, StoryBibleCardKind.Foreshadowing));
        var rejected = dstVm.CopyStoryBibleCardFromPayload(charPayload, StoryBibleCardKind.Lore);
        Assert.False(rejected.Success);
        Assert.Empty(dstVm.BibleLoreEntries);

        // 2. Same-novel drop MUST NOT trigger copy (preserves existing Move/Reorder behavior)
        Assert.False(srcVm.CanAcceptCrossNovelBibleDrop(charPayload, StoryBibleCardKind.Character));
        Assert.True(srcVm.ReorderBibleCharacter(srcVm.BibleCharacters[1], srcVm.BibleCharacters[0], insertAfter: false));
        Assert.Equal("レオン", srcVm.BibleCharacters[0].Name);
        Assert.Equal("アリス", srcVm.BibleCharacters[1].Name);

        // 3. Copy all 5 card types into empty target lists (insertIndex: null)
        var resChar = dstVm.CopyStoryBibleCardFromPayload(MakePayload(srcVm, srcVm.BibleCharacters[1]), StoryBibleCardKind.Character);
        var resRel = dstVm.CopyStoryBibleCardFromPayload(MakePayload(srcVm, srcVm.BibleRelationships[0]), StoryBibleCardKind.Relationship);
        var resLore = dstVm.CopyStoryBibleCardFromPayload(MakePayload(srcVm, srcVm.BibleLoreEntries[0]), StoryBibleCardKind.Lore);
        var resEv = dstVm.CopyStoryBibleCardFromPayload(MakePayload(srcVm, srcVm.BibleTimelineEvents[0]), StoryBibleCardKind.TimelineEvent);
        var resFsh = dstVm.CopyStoryBibleCardFromPayload(MakePayload(srcVm, srcVm.BibleForeshadowings[0]), StoryBibleCardKind.Foreshadowing);

        Assert.True(resChar.Success);
        Assert.True(resRel.Success);
        Assert.True(resLore.Success);
        Assert.True(resEv.Success);
        Assert.True(resFsh.Success);

        // Verify exact field preservation, IsEnabled preservation, and brand-new IDs
        var dstChar = Assert.Single(dstVm.BibleCharacters);
        Assert.NotEqual(srcVm.BibleCharacters[1].Id, dstChar.Id);
        Assert.Equal("アリス", dstChar.Name);
        Assert.Equal("終盤フォーム", dstChar.ManagementLabel);
        Assert.False(dstChar.IsEnabled);
        Assert.Equal("ありす", dstChar.Reading);
        Assert.Equal("主人公", dstChar.Role);
        Assert.Equal("銀髪と星のマント", dstChar.Appearance);
        Assert.Equal("冷静沈着", dstChar.Personality);
        Assert.Equal("丁寧語", dstChar.SpeechStyle);
        Assert.Equal("星詠み", dstChar.Abilities);
        Assert.Equal("封印解除済み", dstChar.CurrentStatusAndChanges);

        var dstRel = Assert.Single(dstVm.BibleRelationships);
        Assert.NotEqual(srcVm.BibleRelationships[0].Id, dstRel.Id);
        Assert.False(dstRel.IsEnabled);
        Assert.Equal("アリス", dstRel.FromCharacterName);
        Assert.Equal("レオン", dstRel.ToCharacterName);
        Assert.Equal("共闘", dstRel.RelationType);
        Assert.Equal("背中を預ける関係", dstRel.Description);

        var dstLore = Assert.Single(dstVm.BibleLoreEntries);
        Assert.NotEqual(srcVm.BibleLoreEntries[0].Id, dstLore.Id);
        Assert.False(dstLore.IsEnabled);
        Assert.Equal("白銀塔", dstLore.Name);
        Assert.Equal("再建後", dstLore.ManagementLabel);
        Assert.Equal(LoreCategory.Facility, dstLore.Category);
        Assert.Equal("王都中央の魔導塔", dstLore.Summary);
        Assert.Equal("最上階に星時計がある", dstLore.Details);

        var dstEv = Assert.Single(dstVm.BibleTimelineEvents);
        Assert.NotEqual(srcVm.BibleTimelineEvents[0].Id, dstEv.Id);
        Assert.False(dstEv.IsEnabled);
        Assert.Equal("第3話", dstEv.EpisodeLabel);
        Assert.Equal("星時計の起動", dstEv.Title);
        Assert.Equal("塔の鐘が鳴り響く", dstEv.Description);
        Assert.Equal("アリスの魔力が覚醒", dstEv.CharacterChanges);

        var dstFsh = Assert.Single(dstVm.BibleForeshadowings);
        Assert.NotEqual(srcVm.BibleForeshadowings[0].Model.Id, dstFsh.Model.Id);
        Assert.Equal("割れた懐中時計", dstFsh.Title);
        Assert.Equal("三時で止まったままの時計", dstFsh.Description);
        Assert.Equal("第1話", dstFsh.PlantedInEpisode);
        Assert.Equal(ForeshadowingStatus.Hinted, dstFsh.Status);
        Assert.Equal("最終章で回収予定", dstFsh.ResolutionNotes);

        // 4. Same-name card already exists -> appends as a brand-new card without overwriting or merging
        var resChar2 = dstVm.CopyStoryBibleCardFromPayload(MakePayload(srcVm, srcVm.BibleCharacters[1]), StoryBibleCardKind.Character);
        Assert.True(resChar2.Success);
        Assert.Equal(2, dstVm.BibleCharacters.Count);
        Assert.NotEqual(dstVm.BibleCharacters[0].Id, dstVm.BibleCharacters[1].Id);

        // 5. Independence: editing & deleting copied cards in target never affects source
        dstVm.BibleCharacters[0].Appearance = "ターゲット側で変更した容姿";
        dstVm.DeleteCharacter(dstVm.BibleCharacters[1]);
        Assert.Equal("銀髪と星のマント", srcVm.BibleCharacters[1].Appearance);
        Assert.Equal(2, srcVm.BibleCharacters.Count);
    }

    [Fact]
    public void CopyCharacter_ReferenceImageTruthTable_SelectiveCopyNoOverwriteAndIndependence()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);

        var sourceNovel = CreateNovel(repo, "画像コピー元作品");
        var targetNovel = CreateNovel(repo, "画像コピー先作品");

        // Create 4 image files representing all 4 rows of the specification table:
        // Row 1: Source ON,  Target no same-name -> COPY & target check ON
        // Row 2: Source ON,  Target has same-name -> DO NOT COPY, DO NOT OVERWRITE, target existing image check ON!
        // Row 3: Source OFF, Target no same-name -> DO NOT COPY, not in target
        // Row 4: Source OFF, Target has same-name -> DO NOT COPY, DO NOT OVERWRITE, target check OFF
        var srcRefDir = paths.GetNovelReferenceAssetsDirectory(sourceNovel.FolderName);
        var dstRefDir = paths.GetNovelReferenceAssetsDirectory(targetNovel.FolderName);
        Directory.CreateDirectory(srcRefDir);
        Directory.CreateDirectory(dstRefDir);

        var srcImg1 = Path.Combine(srcRefDir, "alice_new.png");
        var srcImg2 = Path.Combine(srcRefDir, "alice_dup.png");
        var srcImg3 = Path.Combine(srcRefDir, "alice_unchecked.png");
        var srcImg4 = Path.Combine(srcRefDir, "alice_unchecked_dup.png");
        File.WriteAllBytes(srcImg1, Encoding.UTF8.GetBytes("SRC_IMAGE_1"));
        File.WriteAllBytes(srcImg2, Encoding.UTF8.GetBytes("SRC_IMAGE_2_NEW_VERSION"));
        File.WriteAllBytes(srcImg3, Encoding.UTF8.GetBytes("SRC_IMAGE_3"));
        File.WriteAllBytes(srcImg4, Encoding.UTF8.GetBytes("SRC_IMAGE_4"));

        // Pre-existing same-name files in target novel directory
        var existingDstImg2 = Path.Combine(dstRefDir, "alice_dup.png");
        var existingDstImg4 = Path.Combine(dstRefDir, "alice_unchecked_dup.png");
        File.WriteAllBytes(existingDstImg2, Encoding.UTF8.GetBytes("TARGET_EXISTING_IMAGE_2"));
        File.WriteAllBytes(existingDstImg4, Encoding.UTF8.GetBytes("TARGET_EXISTING_IMAGE_4"));

        var asset1 = new ReferenceAsset { Id = "src-a1", Name = "アリス新規", RelativeImagePath = paths.ToPortableRelativePath(paths.DataDirectory, srcImg1), NovelId = sourceNovel.Id };
        var asset2 = new ReferenceAsset { Id = "src-a2", Name = "アリス重複", RelativeImagePath = paths.ToPortableRelativePath(paths.DataDirectory, srcImg2), NovelId = sourceNovel.Id };
        var asset3 = new ReferenceAsset { Id = "src-a3", Name = "アリス未チェック", RelativeImagePath = paths.ToPortableRelativePath(paths.DataDirectory, srcImg3), NovelId = sourceNovel.Id };
        var asset4 = new ReferenceAsset { Id = "src-a4", Name = "アリス未チェック重複", RelativeImagePath = paths.ToPortableRelativePath(paths.DataDirectory, srcImg4), NovelId = sourceNovel.Id };
        var existingDstAsset2 = new ReferenceAsset { Id = "dst-e2", Name = "既存重複2", RelativeImagePath = paths.ToPortableRelativePath(paths.DataDirectory, existingDstImg2), NovelId = targetNovel.Id };
        var existingDstAsset4 = new ReferenceAsset { Id = "dst-e4", Name = "既存重複4", RelativeImagePath = paths.ToPortableRelativePath(paths.DataDirectory, existingDstImg4), NovelId = targetNovel.Id };
        repo.SaveReferenceAssets([asset1, asset2, asset3, asset4, existingDstAsset2, existingDstAsset4]);

        var srcChar = new CharacterProfile
        {
            Name = "アリス",
            IsEnabled = true,
            ReferenceAssetIds = [asset1.Id, asset2.Id] // Row 1 & 2 ON; Row 3 & 4 OFF
        };
        sourceNovel.Bible.Characters.Add(srcChar);
        repo.SaveNovel(sourceNovel, []);
        repo.SaveNovel(targetNovel, []);

        var coordinator = new WindowWorkspaceCoordinator();
        var mainVm = new MainViewModel(paths, windowCoordinator: coordinator);
        var mainHost = new TestWindowHost(mainVm, coordinator);
        coordinator.RegisterMainWindow(mainHost);

        // Open target novel in a detached window, keep source novel in main window
        mainVm.SelectedNovel = mainVm.Novels.First(n => n.Id == sourceNovel.Id);
        mainVm.ActiveTab = "Bible";

        TestWindowHost? detachedHost = null;
        Assert.True(coordinator.TryOpenNovelInNewWindow(targetNovel.Id, id =>
        {
            var dvm = new MainViewModel(paths, windowCoordinator: coordinator, detachedNovelId: id);
            dvm.ActiveTab = "Bible";
            detachedHost = new TestWindowHost(dvm, coordinator);
            return detachedHost;
        }, out _));

        var dstVm = detachedHost!.ViewModel;

        // Perform cross-window copy
        var result = dstVm.CopyStoryBibleCardFromPayload(MakePayload(mainVm, mainVm.BibleCharacters[0]), StoryBibleCardKind.Character);

        Assert.True(result.Success);
        Assert.Equal(1, result.CopiedImageCount);
        Assert.Equal(1, result.SkippedExistingImageCount);

        // Row 1: alice_new.png copied into target novel directory & checked ON with brand-new asset ID
        var copiedImg1Path = Path.Combine(dstRefDir, "alice_new.png");
        Assert.True(File.Exists(copiedImg1Path));
        Assert.Equal("SRC_IMAGE_1", File.ReadAllText(copiedImg1Path, Encoding.UTF8));

        var copiedChar = Assert.Single(dstVm.BibleCharacters);
        var copiedAsset = Assert.Single(result.CopiedAssets);
        Assert.NotEqual(asset1.Id, copiedAsset.Id); // independent asset, NEVER referencing source asset directly!
        Assert.Equal(targetNovel.Id, copiedAsset.NovelId);
        Assert.Equal(copiedChar.Id, copiedAsset.CharacterId);

        // Row 1 (newly copied asset) AND Row 2 (target novel's pre-existing same-name asset) are BOTH checked ON!
        Assert.Equal([copiedAsset.Id, existingDstAsset2.Id], copiedChar.Model.ReferenceAssetIds);
        Assert.DoesNotContain(asset1.Id, copiedChar.Model.ReferenceAssetIds);
        Assert.DoesNotContain(asset2.Id, copiedChar.Model.ReferenceAssetIds);
        Assert.DoesNotContain(existingDstAsset4.Id, copiedChar.Model.ReferenceAssetIds);

        // Verify checkbox UI options in target window immediately reflect:
        // Row 1 copied asset ON, Row 2 existing target asset ON, Row 4 unchecked duplicate asset OFF!
        Assert.Contains(dstVm.SelectedCharacterReferenceOptions, o => o.Asset.Id == copiedAsset.Id && o.IsSelected);
        Assert.Contains(dstVm.SelectedCharacterReferenceOptions, o => o.Asset.Id == existingDstAsset2.Id && o.IsSelected);
        Assert.Contains(dstVm.SelectedCharacterReferenceOptions, o => o.Asset.Id == existingDstAsset4.Id && !o.IsSelected);

        // Row 2 & 4: Pre-existing target files were NOT overwritten!
        Assert.Equal("TARGET_EXISTING_IMAGE_2", File.ReadAllText(existingDstImg2, Encoding.UTF8));
        Assert.Equal("TARGET_EXISTING_IMAGE_4", File.ReadAllText(existingDstImg4, Encoding.UTF8));

        // Row 3: Unchecked image was NOT copied!
        Assert.False(File.Exists(Path.Combine(dstRefDir, "alice_unchecked.png")));

        // Source card & source files are completely untouched
        Assert.Equal([asset1.Id, asset2.Id], mainVm.BibleCharacters[0].Model.ReferenceAssetIds);
        Assert.Equal("SRC_IMAGE_1", File.ReadAllText(srcImg1, Encoding.UTF8));
        Assert.Equal("SRC_IMAGE_2_NEW_VERSION", File.ReadAllText(srcImg2, Encoding.UTF8));

        // Close detached window -> target novel returns to main window preserving copied card & image links!
        Assert.True(detachedHost.RequestCloseWithSave());
        Assert.Equal(0, coordinator.DetachedWindowCount);

        mainVm.SelectedNovel = mainVm.Novels.First(n => n.Id == targetNovel.Id);
        mainVm.ActiveTab = "Bible";
        var returnedChar = Assert.Single(mainVm.BibleCharacters);
        Assert.Equal(copiedChar.Id, returnedChar.Id);
        Assert.Equal([copiedAsset.Id, existingDstAsset2.Id], returnedChar.Model.ReferenceAssetIds);

        // Simulate full application restart -> both novels retain independent data & images cleanly!
        var restartedVm = new MainViewModel(paths);
        restartedVm.ActiveTab = "Bible";
        restartedVm.SelectedNovel = restartedVm.Novels.First(n => n.Id == targetNovel.Id);
        var restartedTargetChar = Assert.Single(restartedVm.BibleCharacters);
        Assert.Equal("アリス", restartedTargetChar.Name);
        Assert.Equal([copiedAsset.Id, existingDstAsset2.Id], restartedTargetChar.Model.ReferenceAssetIds);
        Assert.Contains(restartedVm.ReferenceAssets, a => a.Id == copiedAsset.Id && a.NovelId == targetNovel.Id);

        restartedVm.SelectedNovel = restartedVm.Novels.First(n => n.Id == sourceNovel.Id);
        var restartedSourceChar = Assert.Single(restartedVm.BibleCharacters);
        Assert.Equal([asset1.Id, asset2.Id], restartedSourceChar.Model.ReferenceAssetIds);
    }

    [Fact]
    public void CopyCharacter_FileCopyFailureAndSaveFailure_RollBackOnlyNewlyCreatedDataAndPreserveExistingFiles()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);

        var sourceNovel = CreateNovel(repo, "失敗ロールバック元");
        var targetNovel = CreateNovel(repo, "失敗ロールバック先");

        var srcRefDir = paths.GetNovelReferenceAssetsDirectory(sourceNovel.FolderName);
        var dstRefDir = paths.GetNovelReferenceAssetsDirectory(targetNovel.FolderName);
        Directory.CreateDirectory(srcRefDir);
        Directory.CreateDirectory(dstRefDir);

        var srcImg1 = Path.Combine(srcRefDir, "img1.png");
        var srcImg2 = Path.Combine(srcRefDir, "img2.png");
        File.WriteAllBytes(srcImg1, Encoding.UTF8.GetBytes("IMG1"));
        File.WriteAllBytes(srcImg2, Encoding.UTF8.GetBytes("IMG2"));

        var preExistingTargetFile = Path.Combine(dstRefDir, "existing.png");
        File.WriteAllBytes(preExistingTargetFile, Encoding.UTF8.GetBytes("KEEP_ME"));

        var asset1 = new ReferenceAsset { Id = "f-a1", Name = "画像1", RelativeImagePath = paths.ToPortableRelativePath(paths.DataDirectory, srcImg1), NovelId = sourceNovel.Id };
        var asset2 = new ReferenceAsset { Id = "f-a2", Name = "画像2", RelativeImagePath = paths.ToPortableRelativePath(paths.DataDirectory, srcImg2), NovelId = sourceNovel.Id };
        var preExistingAsset = new ReferenceAsset { Id = "t-ex", Name = "既存画像", RelativeImagePath = paths.ToPortableRelativePath(paths.DataDirectory, preExistingTargetFile), NovelId = targetNovel.Id };
        repo.SaveReferenceAssets([asset1, asset2, preExistingAsset]);

        sourceNovel.Bible.Characters.Add(new CharacterProfile
        {
            Name = "ロールバック試験キャラ",
            IsEnabled = true,
            ReferenceAssetIds = [asset1.Id, asset2.Id]
        });
        repo.SaveNovel(sourceNovel, []);
        repo.SaveNovel(targetNovel, []);

        var coordinator = new WindowWorkspaceCoordinator();
        var srcVm = new MainViewModel(paths, windowCoordinator: coordinator);
        srcVm.SelectedNovel = srcVm.Novels.First(n => n.Id == sourceNovel.Id);
        srcVm.ActiveTab = "Bible";

        var dstVm = new MainViewModel(paths, windowCoordinator: coordinator, detachedNovelId: targetNovel.Id);
        dstVm.ActiveTab = "Bible";
        var errorNotifications = new List<string>();
        dstVm.ShowErrorDialogHandler = (title, body) => errorNotifications.Add($"{title}:{body}");

        // 1. Simulate IO failure while copying the 2nd image -> 1st newly copied image MUST be deleted, pre-existing file MUST stay!
        var copyCount = 0;
        var failCopyRes = dstVm.CopyStoryBibleCardFromPayload(
            MakePayload(srcVm, srcVm.BibleCharacters[0]),
            StoryBibleCardKind.Character,
            copyFileAction: (s, d) =>
            {
                copyCount++;
                if (copyCount == 2) throw new IOException("Simulated copy failure on 2nd image");
                File.Copy(s, d, overwrite: false);
            });

        Assert.False(failCopyRes.Success);
        Assert.Single(errorNotifications);
        Assert.Empty(dstVm.BibleCharacters);
        Assert.Empty(dstVm.SelectedNovel!.Model.Bible.Characters);
        Assert.False(File.Exists(Path.Combine(dstRefDir, "img1.png"))); // newly created file rolled back!
        Assert.False(File.Exists(Path.Combine(dstRefDir, "img2.png")));
        Assert.True(File.Exists(preExistingTargetFile)); // pre-existing file untouched!
        Assert.Equal("KEEP_ME", File.ReadAllText(preExistingTargetFile, Encoding.UTF8));
        Assert.Equal(3, repo.LoadReferenceAssets().Count); // assets.json unchanged!

        // 2. Simulate SaveNovel failure AFTER both images & assets.json succeeded -> ALL new files & assets.json & card rolled back!
        var failSaveRes = dstVm.CopyStoryBibleCardFromPayload(
            MakePayload(srcVm, srcVm.BibleCharacters[0]),
            StoryBibleCardKind.Character,
            saveNovelAction: (_, _) => throw new IOException("Simulated save failure"));

        Assert.False(failSaveRes.Success);
        Assert.Equal(2, errorNotifications.Count);
        Assert.Empty(dstVm.BibleCharacters);
        Assert.Empty(dstVm.SelectedNovel!.Model.Bible.Characters);
        Assert.False(File.Exists(Path.Combine(dstRefDir, "img1.png")));
        Assert.False(File.Exists(Path.Combine(dstRefDir, "img2.png")));
        Assert.True(File.Exists(preExistingTargetFile));
        Assert.Equal("KEEP_ME", File.ReadAllText(preExistingTargetFile, Encoding.UTF8));
        Assert.Equal(3, repo.LoadReferenceAssets().Count); // assets.json cleanly restored!
    }

    private static NovelProject CreateNovel(WorkspaceRepository repo, string title)
    {
        var ch = new NovelChapter { Order = 0, ChapterNumber = 1, Title = "第一章" };
        var novel = new NovelProject { Title = title, Chapters = [ch] };
        repo.SaveNovel(novel, []);
        var ep = new NovelEpisode { NovelId = novel.Id, ChapterId = ch.Id, EpisodeNumber = 1, Title = "第1話", BodyText = "本文" };
        repo.SaveEpisode(novel, ep);
        return novel;
    }

    private static StoryBibleDragPayload MakePayload(MainViewModel srcVm, ReorderableBibleItemViewModel item) => new()
    {
        SourceWindowId = srcVm.WindowId,
        SourceNovelId = srcVm.SelectedNovel!.Id,
        Kind = StoryBibleCardCopyService.ResolveKind(item),
        ItemViewModel = item
    };

    private sealed class TestWindowHost : IManagedNovelWindow
    {
        private readonly WindowWorkspaceCoordinator _coordinator;
        public TestWindowHost(MainViewModel vm, WindowWorkspaceCoordinator coordinator)
        {
            ViewModel = vm;
            _coordinator = coordinator;
        }

        public Guid WindowId => ViewModel.WindowId;
        public bool IsDetachedWindow => ViewModel.IsDetachedNovelWindow;
        public string? DetachedNovelId => ViewModel.DetachedNovelId;
        public MainViewModel ViewModel { get; }
        public void BringToFront() { }
        public bool RequestCloseWithSave()
        {
            if (!ViewModel.TrySaveBeforeClose(out _)) return false;
            if (IsDetachedWindow && !string.IsNullOrWhiteSpace(DetachedNovelId))
            {
                _coordinator.NotifyDetachedWindowClosed(DetachedNovelId, WindowId, ViewModel.GetLastWorkedEpisodeIdForDetachedNovel());
            }
            return true;
        }
    }
}
