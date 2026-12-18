using System.IO;
using System.Text;
using AINovelGarden.Models;
using AINovelGarden.Services;
using AINovelGarden.ViewModels;
using Xunit;

namespace AINovelGarden.Tests;

public sealed class NovelDuplicationTests : IDisposable
{
    private readonly string _root;

    public NovelDuplicationTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "AINovelGarden_NovelDupTests_" + Guid.NewGuid().ToString("N")[..8]);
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
    public async Task DuplicateEmptyNovel_CreatesIndependentEmptyCopyAndReflectsInTree()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);

        var emptyNovel = new NovelProject
        {
            Title = "空の作品",
            Author = "著者A",
            Genre = "ファンタジー",
            Synopsis = "まだ何もない物語",
            Chapters = [new NovelChapter { Order = 0, ChapterNumber = 1, Title = "プロローグ" }]
        };
        repo.SaveNovel(emptyNovel, []);

        var vm = new MainViewModel(paths);
        await vm.LoadWorkspaceAsync();

        var sourceVm = vm.Novels.Single(n => n.Id == emptyNovel.Id);
        var duplicatedVm = await vm.DuplicateNovelAsync(sourceVm);

        Assert.NotNull(duplicatedVm);
        Assert.Equal("空の作品（コピー）", duplicatedVm!.Model.Title);
        Assert.NotEqual(sourceVm.Id, duplicatedVm.Id);
        Assert.NotEqual(sourceVm.Model.FolderName, duplicatedVm.Model.FolderName);
        Assert.Equal("著者A", duplicatedVm.Model.Author);
        Assert.Equal("ファンタジー", duplicatedVm.Model.Genre);
        Assert.Equal("まだ何もない物語", duplicatedVm.Model.Synopsis);
        Assert.Single(duplicatedVm.Model.Chapters);
        Assert.NotEqual(sourceVm.Model.Chapters[0].Id, duplicatedVm.Model.Chapters[0].Id);
        Assert.Equal("プロローグ", duplicatedVm.Model.Chapters[0].Title);

        // Immediately reflected in Novels and ExplorerTreeRoots
        Assert.Equal(2, vm.Novels.Count);
        Assert.Contains(vm.ExplorerTreeRoots, r => r.Kind == ExplorerNodeKind.Novel && r.Novel?.Id == duplicatedVm.Id);
        Assert.True(File.Exists(Path.Combine(paths.GetNovelDirectory(duplicatedVm.Model.FolderName), "novel.json")));
        Assert.Empty(repo.LoadEpisodesForNovel(duplicatedVm.Model, loadBodies: true));
    }

    [Fact]
    public async Task DuplicateRichNovel_CopiesAllPersistentDataImagesIllustrationsAndRemapsAllInternalIds()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);

        var ch1 = new NovelChapter { Order = 0, ChapterNumber = 1, Title = "始まりの章", Summary = "第一章あらすじ" };
        var ch2 = new NovelChapter { Order = 1, ChapterNumber = 5, Title = "激動の章", Summary = "第二章あらすじ" };

        var sourceNovel = new NovelProject
        {
            Title = "星海のクロニクル",
            Author = "星野",
            Genre = "SFファンタジー",
            Synopsis = "銀河を巡る長編",
            Chapters = [ch1, ch2],
            Bible = new StoryBible
            {
                WorldSetting = "星暦2400年の軌道都市",
                StyleGuide = "三人称一元視点、叙情的",
                ArtStyleHint = "水彩風の繊細なタッチ"
            }
        };
        repo.SaveNovel(sourceNovel, []);

        // Create novel-scoped reference images (1 checked ON, 1 checked OFF, 1 unindexed extra file)
        var srcRefDir = paths.GetNovelReferenceAssetsDirectory(sourceNovel.FolderName);
        Directory.CreateDirectory(srcRefDir);

        var checkedImgPath = Path.Combine(srcRefDir, "heroine.png");
        File.WriteAllBytes(checkedImgPath, [0x89, 0x50, 0x4E, 0x47, 0x01, 0x01]);
        var uncheckedImgPath = Path.Combine(srcRefDir, "unused_costume.png");
        File.WriteAllBytes(uncheckedImgPath, [0x89, 0x50, 0x4E, 0x47, 0x02, 0x02]);
        var unindexedImgPath = Path.Combine(srcRefDir, "extra_sketch.png");
        File.WriteAllBytes(unindexedImgPath, [0x89, 0x50, 0x4E, 0x47, 0x03, 0x03]);

        // Legacy reference image under data/assets/images/ referenced by source novel
        var legacyFile = Path.Combine(paths.AssetImagesDirectory, "legacy_emblem.png");
        File.WriteAllBytes(legacyFile, [0x89, 0x50, 0x4E, 0x47, 0x04, 0x04]);

        // Unrelated global asset (must NOT be duplicated)
        var globalFile = Path.Combine(paths.AssetImagesDirectory, "global_unrelated.png");
        File.WriteAllBytes(globalFile, [0x89, 0x50, 0x4E, 0x47, 0x05, 0x05]);

        var char1 = new CharacterProfile
        {
            Name = "ルナ",
            ManagementLabel = "初期衣装",
            IsEnabled = true,
            Reading = "るな",
            Role = "主人公",
            Appearance = "銀髪碧眼",
            Personality = "芯が強い",
            SpeechStyle = "丁寧語",
            Abilities = "星詠み",
            CurrentStatusAndChanges = "旅立ち直後"
        };
        var char2Disabled = new CharacterProfile
        {
            Name = "ルナ",
            ManagementLabel = "終盤覚醒後",
            IsEnabled = false,
            Role = "主人公（覚醒）"
        };

        var checkedAsset = new ReferenceAsset
        {
            Name = "ルナ立ち絵",
            Category = ReferenceAssetCategory.CharacterSheet,
            RelativeImagePath = paths.ToPortableRelativePath(paths.DataDirectory, checkedImgPath),
            Description = "正面立ち絵",
            PromptHint = "silver hair, blue eyes",
            Tags = ["heroine", "main"],
            NovelId = sourceNovel.Id,
            CharacterId = char1.Id
        };
        var uncheckedAsset = new ReferenceAsset
        {
            Name = "未使用衣装案",
            Category = ReferenceAssetCategory.Other,
            RelativeImagePath = paths.ToPortableRelativePath(paths.DataDirectory, uncheckedImgPath),
            NovelId = sourceNovel.Id,
            CharacterId = char1.Id
        };
        var legacyAsset = new ReferenceAsset
        {
            Name = "旧紋章画像",
            Category = ReferenceAssetCategory.Item,
            RelativeImagePath = paths.ToPortableRelativePath(paths.DataDirectory, legacyFile),
            NovelId = null // legacy global asset referenced by source novel
        };
        var unrelatedGlobalAsset = new ReferenceAsset
        {
            Name = "無関係グローバル画像",
            Category = ReferenceAssetCategory.Background,
            RelativeImagePath = paths.ToPortableRelativePath(paths.DataDirectory, globalFile),
            NovelId = null
        };
        repo.SaveReferenceAssets([checkedAsset, uncheckedAsset, legacyAsset, unrelatedGlobalAsset]);

        char1.ReferenceAssetIds = [checkedAsset.Id, legacyAsset.Id];
        sourceNovel.DefaultReferenceAssetIds = [checkedAsset.Id];
        sourceNovel.Bible.Characters.AddRange([char1, char2Disabled]);
        sourceNovel.Bible.Relationships.Add(new CharacterRelationship
        {
            IsEnabled = false,
            FromCharacterName = "ルナ",
            ToCharacterName = "カイン",
            RelationType = "師弟",
            Description = "かつての師"
        });
        sourceNovel.Bible.LoreEntries.Add(new LoreEntry
        {
            Name = "星環都市",
            ManagementLabel = "崩壊前",
            IsEnabled = false,
            Category = LoreCategory.Location,
            Summary = "軌道上の都",
            Details = "重力制御されている"
        });
        sourceNovel.Bible.TimelineEvents.Add(new TimelineEvent
        {
            IsEnabled = false,
            EpisodeLabel = "第1話",
            Title = "流星雨の夜",
            Description = "星鐘が鳴った",
            CharacterChanges = "ルナが旅立つ決意"
        });
        sourceNovel.Bible.Foreshadowings.Add(new ForeshadowingEntry
        {
            Title = "割れた星石",
            Description = "欠片が共鳴する",
            PlantedInEpisode = "第1話",
            Status = ForeshadowingStatus.Hinted,
            ResolutionNotes = "終盤で回収予定"
        });
        sourceNovel.ConsultationHistory.AddRange([
            new ConsultationMessage { Role = "user", Content = "第一話の引きを相談したい" },
            new ConsultationMessage { Role = "assistant", Content = "星鐘が鳴る瞬間で切ると効果的です。" }
        ]);

        // Episodes: chapter 1 ep, chapter 2 ep, and uncategorized ep
        var slot1 = new IllustrationSlot
        {
            Id = "ill-orig01",
            Order = 0,
            Title = "星鐘の塔",
            PlacementDescription = "冒頭",
            Purpose = "情景描写",
            Prompt = "starlight tower in watercolor",
            Caption = "夜空に聳える星鐘の塔",
            AspectRatio = "16:9",
            ReferenceAssetIds = [checkedAsset.Id, legacyAsset.Id],
            Status = IllustrationStatus.Generated,
            ApprovedAt = DateTimeOffset.Now.AddMinutes(-5)
        };
        var slot2Generating = new IllustrationSlot
        {
            Id = "ill-gen02",
            Order = 1,
            Title = "生成中だった挿絵",
            Prompt = "starship bridge",
            Status = IllustrationStatus.Generating,
            ApprovedAt = DateTimeOffset.Now.AddMinutes(-1)
        };

        var ep1 = new NovelEpisode
        {
            NovelId = sourceNovel.Id,
            ChapterId = ch1.Id,
            EpisodeNumber = 1,
            SortOrder = 0,
            Title = "星鐘の夜",
            OutlineMemo = "冒頭メモ",
            BodyText = "夜空に星鐘が鳴り響いた。\n{{ILLUSTRATION:ill-orig01}}\nルナは振り返った。\n{{ILLUSTRATION:ill-gen02}}",
            Summary = "第1話のあらすじ",
            KeyEventsAndChanges = "ルナが旅立つ",
            TargetWordCount = 3500,
            Status = EpisodeStatus.Completed,
            Illustrations = [slot1, slot2Generating],
            ExtractedCandidates =
            [
                new SettingCandidate
                {
                    Kind = SettingCandidateKind.Lore,
                    Name = "星鐘",
                    Summary = "百年に一度鳴る鐘",
                    IsAdopted = false,
                    IsDismissed = false
                }
            ]
        };
        repo.SaveEpisode(sourceNovel, ep1);

        // Write 2 illustration version files + regenerable preview.html & export file
        var ep1Dir = paths.GetEpisodeDirectory(sourceNovel.FolderName, ep1.FolderName);
        var ep1ImagesDir = paths.GetEpisodeImagesDirectory(sourceNovel.FolderName, ep1.FolderName);
        var v1Path = Path.Combine(ep1ImagesDir, "ill-orig01_v1.png");
        var v2Path = Path.Combine(ep1ImagesDir, "ill-orig01_v2.png");
        File.WriteAllBytes(v1Path, [0x11, 0x22, 0x33]);
        File.WriteAllBytes(v2Path, [0x44, 0x55, 0x66, 0x77]);

        slot1.Versions.Add(new IllustrationVersion
        {
            RelativeImagePath = "images/ill-orig01_v1.png",
            PromptUsed = "v1 prompt",
            Source = "Nano Banana"
        });
        slot1.Versions.Add(new IllustrationVersion
        {
            RelativeImagePath = "images/ill-orig01_v2.png",
            PromptUsed = "v2 prompt",
            Source = "ローカル差し替え"
        });
        slot1.SelectedImageRelativePath = "images/ill-orig01_v2.png";
        repo.SaveEpisode(sourceNovel, ep1);

        // Regenerable files that must NOT be copied
        File.WriteAllText(Path.Combine(ep1Dir, "preview.html"), "<html>cached</html>", Encoding.UTF8);
        var exportFile = Path.Combine(paths.GetNovelExportsDirectory(sourceNovel.FolderName), "old_export.txt");
        File.WriteAllText(exportFile, "old export", Encoding.UTF8);

        var ep2 = new NovelEpisode
        {
            NovelId = sourceNovel.Id,
            ChapterId = ch2.Id,
            EpisodeNumber = 2,
            SortOrder = 0,
            Title = "軌道エレベーター",
            BodyText = "第二話の本文。",
            Status = EpisodeStatus.Drafting
        };
        var epUncat = new NovelEpisode
        {
            NovelId = sourceNovel.Id,
            ChapterId = string.Empty,
            EpisodeNumber = 99,
            SortOrder = 0,
            Title = "番外メモ話",
            BodyText = "未分類の本文。",
            Status = EpisodeStatus.Idea
        };
        repo.SaveEpisode(sourceNovel, ep2);
        repo.SaveEpisode(sourceNovel, epUncat);
        repo.SaveNovel(sourceNovel, [ep1, ep2, epUncat]);

        var vm = new MainViewModel(paths);
        await vm.LoadWorkspaceAsync();

        var sourceVm = vm.Novels.Single(n => n.Id == sourceNovel.Id);
        var copyVm = await vm.DuplicateNovelAsync(sourceVm);
        Assert.NotNull(copyVm);

        var copyNovel = repo.LoadNovelByFolder(copyVm!.Model.FolderName);
        Assert.NotNull(copyNovel);
        var copyEpisodes = repo.LoadEpisodesForNovel(copyNovel!, loadBodies: true);
        var allAssets = repo.LoadReferenceAssets();

        // 1. Metadata & Writing style
        Assert.NotEqual(sourceNovel.Id, copyNovel!.Id);
        Assert.Equal("星海のクロニクル（コピー）", copyNovel.Title);
        Assert.Equal(sourceNovel.Author, copyNovel.Author);
        Assert.Equal(sourceNovel.Bible.WorldSetting, copyNovel.Bible.WorldSetting);
        Assert.Equal(sourceNovel.Bible.StyleGuide, copyNovel.Bible.StyleGuide);
        Assert.Equal(sourceNovel.Bible.ArtStyleHint, copyNovel.Bible.ArtStyleHint);

        // 2. Chapters preserved with new unique IDs & original numbers/orders
        Assert.Equal(2, copyNovel.Chapters.Count);
        Assert.All(copyNovel.Chapters, c => Assert.DoesNotContain(sourceNovel.Chapters, sc => sc.Id == c.Id));
        Assert.Equal(5, copyNovel.Chapters[1].ChapterNumber);
        Assert.Equal("激動の章", copyNovel.Chapters[1].Title);

        // 3. All 5 Story Bible card types + enabled state + management label + new IDs
        Assert.Equal(2, copyNovel.Bible.Characters.Count);
        var copyChar1 = copyNovel.Bible.Characters[0];
        var copyChar2 = copyNovel.Bible.Characters[1];
        Assert.NotEqual(char1.Id, copyChar1.Id);
        Assert.True(copyChar1.IsEnabled);
        Assert.Equal("初期衣装", copyChar1.ManagementLabel);
        Assert.False(copyChar2.IsEnabled);
        Assert.Equal("終盤覚醒後", copyChar2.ManagementLabel);

        Assert.Single(copyNovel.Bible.Relationships);
        Assert.NotEqual(sourceNovel.Bible.Relationships[0].Id, copyNovel.Bible.Relationships[0].Id);
        Assert.False(copyNovel.Bible.Relationships[0].IsEnabled);

        Assert.Single(copyNovel.Bible.LoreEntries);
        Assert.NotEqual(sourceNovel.Bible.LoreEntries[0].Id, copyNovel.Bible.LoreEntries[0].Id);
        Assert.False(copyNovel.Bible.LoreEntries[0].IsEnabled);
        Assert.Equal("崩壊前", copyNovel.Bible.LoreEntries[0].ManagementLabel);

        Assert.Single(copyNovel.Bible.TimelineEvents);
        Assert.NotEqual(sourceNovel.Bible.TimelineEvents[0].Id, copyNovel.Bible.TimelineEvents[0].Id);
        Assert.False(copyNovel.Bible.TimelineEvents[0].IsEnabled);

        Assert.Single(copyNovel.Bible.Foreshadowings);
        Assert.NotEqual(sourceNovel.Bible.Foreshadowings[0].Id, copyNovel.Bible.Foreshadowings[0].Id);
        Assert.Equal(ForeshadowingStatus.Hinted, copyNovel.Bible.Foreshadowings[0].Status);

        // 4. Consultation history preserved with new IDs
        Assert.Equal(2, copyNovel.ConsultationHistory.Count);
        Assert.NotEqual(sourceNovel.ConsultationHistory[0].Id, copyNovel.ConsultationHistory[0].Id);
        Assert.Equal("第一話の引きを相談したい", copyNovel.ConsultationHistory[0].Content);

        // 5. Reference images: checked ON, checked OFF, legacy referenced, AND unindexed file ALL copied to copyNovel's assets/ dir; unrelated global NOT copied
        var copyNovelAssets = allAssets.Where(a => a.NovelId == copyNovel.Id).ToList();
        Assert.Equal(3, copyNovelAssets.Count); // checkedAsset + uncheckedAsset + legacyAsset
        Assert.DoesNotContain(copyNovelAssets, a => a.Name == "無関係グローバル画像");
        Assert.All(copyNovelAssets, a =>
        {
            Assert.NotEqual(checkedAsset.Id, a.Id);
            Assert.NotEqual(uncheckedAsset.Id, a.Id);
            Assert.NotEqual(legacyAsset.Id, a.Id);
            Assert.StartsWith($"novels/{copyNovel.FolderName}/assets/", a.RelativeImagePath);
            Assert.True(File.Exists(paths.ResolveDataRelativePath(a.RelativeImagePath)));
        });

        var copyCheckedAsset = copyNovelAssets.Single(a => a.Name == "ルナ立ち絵");
        var copyUncheckedAsset = copyNovelAssets.Single(a => a.Name == "未使用衣装案");
        var copyLegacyAsset = copyNovelAssets.Single(a => a.Name == "旧紋章画像");
        Assert.Equal(copyChar1.Id, copyCheckedAsset.CharacterId);
        Assert.Equal(copyChar1.Id, copyUncheckedAsset.CharacterId);

        // Unindexed file in source novel assets dir was also copied
        var copiedUnindexedPath = Path.Combine(paths.GetNovelReferenceAssetsDirectory(copyNovel.FolderName), "extra_sketch.png");
        Assert.True(File.Exists(copiedUnindexedPath));
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x03, 0x03 }, File.ReadAllBytes(copiedUnindexedPath));

        // Exact reference check ON/OFF state preserved
        Assert.Equal([copyCheckedAsset.Id], copyNovel.DefaultReferenceAssetIds);
        Assert.Contains(copyCheckedAsset.Id, copyChar1.ReferenceAssetIds);
        Assert.Contains(copyLegacyAsset.Id, copyChar1.ReferenceAssetIds);
        Assert.DoesNotContain(copyUncheckedAsset.Id, copyChar1.ReferenceAssetIds); // remained OFF!

        // 6. Episodes, chapters, uncategorized, candidates, illustrations & body marker remapping
        Assert.Equal(3, copyEpisodes.Count);
        var copyEp1 = copyEpisodes.Single(e => e.Title == "星鐘の夜");
        var copyEp2 = copyEpisodes.Single(e => e.Title == "軌道エレベーター");
        var copyEpUncat = copyEpisodes.Single(e => e.Title == "番外メモ話");

        Assert.Equal(copyNovel.Chapters[0].Id, copyEp1.ChapterId);
        Assert.Equal(copyNovel.Chapters[1].Id, copyEp2.ChapterId);
        Assert.Equal(string.Empty, copyEpUncat.ChapterId);
        Assert.NotEqual(ep1.Id, copyEp1.Id);
        Assert.Equal("第1話のあらすじ", copyEp1.Summary);
        Assert.Equal("ルナが旅立つ", copyEp1.KeyEventsAndChanges);
        Assert.Single(copyEp1.ExtractedCandidates);
        Assert.NotEqual(ep1.ExtractedCandidates[0].Id, copyEp1.ExtractedCandidates[0].Id);
        Assert.Equal("星鐘", copyEp1.ExtractedCandidates[0].Name);

        // Illustrations: new slot IDs, remapped body markers, copied version files, transient Generating reset
        Assert.Equal(2, copyEp1.Illustrations.Count);
        var copySlot1 = copyEp1.Illustrations[0];
        var copySlot2 = copyEp1.Illustrations[1];
        Assert.NotEqual(slot1.Id, copySlot1.Id);
        Assert.NotEqual(slot2Generating.Id, copySlot2.Id);
        Assert.Contains($"{{{{ILLUSTRATION:{copySlot1.Id}}}}}", copyEp1.BodyText);
        Assert.Contains($"{{{{ILLUSTRATION:{copySlot2.Id}}}}}", copyEp1.BodyText);
        Assert.DoesNotContain("{{ILLUSTRATION:ill-orig01}}", copyEp1.BodyText);
        Assert.DoesNotContain("{{ILLUSTRATION:ill-gen02}}", copyEp1.BodyText);

        Assert.Equal(2, copySlot1.Versions.Count);
        Assert.NotEqual(slot1.Versions[0].VersionId, copySlot1.Versions[0].VersionId);
        Assert.Equal("images/ill-orig01_v2.png", copySlot1.SelectedImageRelativePath);
        Assert.Equal([copyCheckedAsset.Id, copyLegacyAsset.Id], copySlot1.ReferenceAssetIds);
        Assert.All(copySlot1.Versions, v =>
            Assert.True(File.Exists(paths.ResolveEpisodeRelativePath(copyNovel.FolderName, copyEp1.FolderName, v.RelativeImagePath))));

        // Transient Generating state was NOT copied
        Assert.Equal(IllustrationStatus.Approved, copySlot2.Status);

        // Regenerable preview.html & exports/ were NOT copied
        Assert.False(File.Exists(Path.Combine(paths.GetEpisodeDirectory(copyNovel.FolderName, copyEp1.FolderName), "preview.html")));
        Assert.Empty(Directory.GetFiles(paths.GetNovelExportsDirectory(copyNovel.FolderName)));
    }

    [Fact]
    public async Task DuplicateSameNovelRepeatedly_AppendsSequentialNumbers()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);

        var novel = new NovelProject { Title = "星降る夜" };
        repo.SaveNovel(novel, []);

        var vm = new MainViewModel(paths);
        await vm.LoadWorkspaceAsync();
        var srcVm = vm.Novels.Single(n => n.Id == novel.Id);

        var copy1 = await vm.DuplicateNovelAsync(srcVm);
        var copy2 = await vm.DuplicateNovelAsync(srcVm);
        var copy3 = await vm.DuplicateNovelAsync(srcVm);

        Assert.NotNull(copy1);
        Assert.NotNull(copy2);
        Assert.NotNull(copy3);
        Assert.Equal("星降る夜（コピー）", copy1!.Model.Title);
        Assert.Equal("星降る夜（コピー 2）", copy2!.Model.Title);
        Assert.Equal("星降る夜（コピー 3）", copy3!.Model.Title);
    }

    [Fact]
    public async Task DuplicatedNovel_IsFullyIndependent_AndRemainsUsableAfterSourceEditedOrDeleted()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);

        var sourceNovel = new NovelProject
        {
            Title = "独立性テスト",
            Chapters = [new NovelChapter { Order = 0, ChapterNumber = 1, Title = "第一章" }]
        };
        sourceNovel.Bible.Characters.Add(new CharacterProfile { Name = "セレス", Role = "騎士" });
        repo.SaveNovel(sourceNovel, []);

        var refDir = paths.GetNovelReferenceAssetsDirectory(sourceNovel.FolderName);
        Directory.CreateDirectory(refDir);
        var refPath = Path.Combine(refDir, "ceres.png");
        File.WriteAllBytes(refPath, [1, 2, 3, 4]);
        var refAsset = new ReferenceAsset
        {
            Name = "セレス立ち絵",
            RelativeImagePath = paths.ToPortableRelativePath(paths.DataDirectory, refPath),
            NovelId = sourceNovel.Id,
            CharacterId = sourceNovel.Bible.Characters[0].Id
        };
        repo.SaveReferenceAssets([refAsset]);
        sourceNovel.Bible.Characters[0].ReferenceAssetIds = [refAsset.Id];

        var ep = new NovelEpisode
        {
            NovelId = sourceNovel.Id,
            ChapterId = sourceNovel.Chapters[0].Id,
            EpisodeNumber = 1,
            Title = "第1話",
            BodyText = "元の本文です。"
        };
        repo.SaveEpisode(sourceNovel, ep);
        var illPath = Path.Combine(paths.GetEpisodeImagesDirectory(sourceNovel.FolderName, ep.FolderName), "scene1.png");
        File.WriteAllBytes(illPath, [9, 8, 7, 6]);
        ep.Illustrations.Add(new IllustrationSlot
        {
            Title = "シーン1",
            SelectedImageRelativePath = "images/scene1.png",
            Versions = [new IllustrationVersion { RelativeImagePath = "images/scene1.png" }],
            Status = IllustrationStatus.Generated
        });
        repo.SaveEpisode(sourceNovel, ep);
        repo.SaveNovel(sourceNovel, [ep]);

        var vm = new MainViewModel(paths);
        await vm.LoadWorkspaceAsync();

        var srcVm = vm.Novels.Single(n => n.Id == sourceNovel.Id);
        var copyVm = await vm.DuplicateNovelAsync(srcVm);
        Assert.NotNull(copyVm);

        // Mutate copy thoroughly -> source must remain untouched
        vm.SelectedNovel = copyVm;
        vm.NovelTitle = "改変後のコピー作品";
        vm.EnsureBibleCollectionsLoaded();
        vm.BibleCharacters[0].Name = "改名セレス";
        vm.EpisodeBodyText = "書き換えたコピー本文";
        vm.SaveCurrentEpisode(showStatus: false);
        vm.SaveCurrentNovel(showStatus: false);

        var reloadedSource = repo.LoadNovelByFolder(sourceNovel.FolderName)!;
        var reloadedSourceEp = repo.LoadEpisodesForNovel(reloadedSource, loadBodies: true).Single();
        Assert.Equal("独立性テスト", reloadedSource.Title);
        Assert.Equal("セレス", reloadedSource.Bible.Characters[0].Name);
        Assert.Equal("元の本文です。", reloadedSourceEp.BodyText);

        // Now delete the SOURCE novel -> copy and all its files must remain intact & functional!
        vm.DeleteNovel(srcVm, skipConfirmation: true);

        Assert.False(Directory.Exists(paths.GetNovelDirectory(sourceNovel.FolderName)));
        var reloadedCopy = repo.LoadNovelByFolder(copyVm!.Model.FolderName);
        Assert.NotNull(reloadedCopy);
        Assert.Equal("改変後のコピー作品", reloadedCopy!.Title);
        Assert.Equal("改名セレス", reloadedCopy.Bible.Characters[0].Name);

        var copyRefId = reloadedCopy.Bible.Characters[0].ReferenceAssetIds.Single();
        var copyRefAsset = repo.LoadReferenceAssets().Single(a => a.Id == copyRefId);
        Assert.True(File.Exists(paths.ResolveDataRelativePath(copyRefAsset.RelativeImagePath)));

        var reloadedCopyEp = repo.LoadEpisodesForNovel(reloadedCopy, loadBodies: true).Single();
        Assert.Equal("書き換えたコピー本文", reloadedCopyEp.BodyText);
        var copyIllFull = paths.ResolveEpisodeRelativePath(reloadedCopy.FolderName, reloadedCopyEp.FolderName, reloadedCopyEp.Illustrations[0].SelectedImageRelativePath!);
        Assert.True(File.Exists(copyIllFull));
    }

    [Fact]
    public async Task DuplicateNovel_FlushesUnsavedEdits_AbortsOnSaveFailure_AndBlocksWhenBusy()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);

        var novel = new NovelProject
        {
            Title = "未保存テスト",
            Chapters = [new NovelChapter { Order = 0, ChapterNumber = 1, Title = "第一章" }]
        };
        repo.SaveNovel(novel, []);
        var ep = new NovelEpisode
        {
            NovelId = novel.Id,
            ChapterId = novel.Chapters[0].Id,
            EpisodeNumber = 1,
            Title = "第1話",
            BodyText = "保存済み本文"
        };
        repo.SaveEpisode(novel, ep);
        repo.SaveNovel(novel, [ep]);

        var vm = new MainViewModel(paths);
        await vm.LoadWorkspaceAsync();
        var errors = new List<(string Title, string Body)>();
        vm.ShowErrorDialogHandler = (t, b) => errors.Add((t, b));

        var srcVm = vm.Novels.Single(n => n.Id == novel.Id);
        vm.SelectedNovel = srcVm;

        // 1. Busy state blocks duplication cleanly
        vm.IsBusy = true;
        var blockedResult = await vm.DuplicateNovelAsync(srcVm);
        vm.IsBusy = false;
        Assert.Null(blockedResult);
        Assert.Single(vm.Novels);
        Assert.Single(errors);

        // 2. Save-before-copy failure aborts duplication cleanly without creating new folder
        errors.Clear();
        vm.EpisodeBodyText = "未保存の新しい本文";
        vm.SaveBeforeDuplicateTestHook = () => throw new IOException("Disk full before copy");
        var foldersBefore = Directory.GetDirectories(paths.NovelsDirectory);

        var failedSaveResult = await vm.DuplicateNovelAsync(srcVm);
        vm.SaveBeforeDuplicateTestHook = null;

        Assert.Null(failedSaveResult);
        Assert.Single(vm.Novels);
        Assert.Equal(foldersBefore.Length, Directory.GetDirectories(paths.NovelsDirectory).Length);
        Assert.Single(errors);
        Assert.Contains("Disk full before copy", errors[0].Body);

        // 3. Normal duplication flushes dirty edits first so copy contains the unsaved edit!
        errors.Clear();
        vm.NovelSynopsis = "直前に編集したあらすじ";
        var copyVm = await vm.DuplicateNovelAsync(srcVm);
        Assert.NotNull(copyVm);
        Assert.Empty(errors);

        var copyLoaded = repo.LoadNovelByFolder(copyVm!.Model.FolderName)!;
        var copyEpLoaded = repo.LoadEpisodesForNovel(copyLoaded, loadBodies: true).Single();
        Assert.Equal("直前に編集したあらすじ", copyLoaded.Synopsis);
        Assert.Equal("未保存の新しい本文", copyEpLoaded.BodyText);
    }

    [Fact]
    public async Task DuplicateNovel_WhenFileCopyOrAssetsSaveFailsMidway_RollsBackOnlyNewData()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);

        var existingOther = new NovelProject { Title = "既存別作品" };
        repo.SaveNovel(existingOther, []);

        var sourceNovel = new NovelProject
        {
            Title = "ロールバック検証作品",
            Chapters = [new NovelChapter { Order = 0, ChapterNumber = 1, Title = "第一章" }]
        };
        repo.SaveNovel(sourceNovel, []);

        var refDir = paths.GetNovelReferenceAssetsDirectory(sourceNovel.FolderName);
        Directory.CreateDirectory(refDir);
        var img1 = Path.Combine(refDir, "img1.png");
        var img2 = Path.Combine(refDir, "img2.png");
        File.WriteAllBytes(img1, [1, 2, 3]);
        File.WriteAllBytes(img2, [4, 5, 6]);

        var asset1 = new ReferenceAsset
        {
            Name = "画像1",
            RelativeImagePath = paths.ToPortableRelativePath(paths.DataDirectory, img1),
            NovelId = sourceNovel.Id
        };
        var asset2 = new ReferenceAsset
        {
            Name = "画像2",
            RelativeImagePath = paths.ToPortableRelativePath(paths.DataDirectory, img2),
            NovelId = sourceNovel.Id
        };
        repo.SaveReferenceAssets([asset1, asset2]);

        var vm = new MainViewModel(paths);
        await vm.LoadWorkspaceAsync();
        var errors = new List<(string Title, string Body)>();
        vm.ShowErrorDialogHandler = (t, b) => errors.Add((t, b));

        var srcVm = vm.Novels.Single(n => n.Id == sourceNovel.Id);
        var foldersBefore = Directory.GetDirectories(paths.NovelsDirectory).OrderBy(x => x).ToList();

        // Case A: Fail on the 2nd image file copy
        var copyCount = 0;
        var failedCopy = await vm.DuplicateNovelAsync(
            srcVm,
            copyFileAction: (src, dst) =>
            {
                copyCount++;
                if (copyCount == 2) throw new IOException("Simulated copy failure on 2nd image");
                File.Copy(src, dst, overwrite: false);
            });

        Assert.Null(failedCopy);
        Assert.Single(errors);
        Assert.Contains("Simulated copy failure", errors[0].Body);
        Assert.Equal(2, vm.Novels.Count);
        Assert.Equal(foldersBefore, Directory.GetDirectories(paths.NovelsDirectory).OrderBy(x => x).ToList());
        Assert.Equal(2, repo.LoadReferenceAssets().Count);
        Assert.True(File.Exists(img1));
        Assert.True(File.Exists(img2));

        // Case B: Fail when saving assets.json after files & novel.json were written
        errors.Clear();
        var failedAssetsSave = await vm.DuplicateNovelAsync(
            srcVm,
            saveAssetsAction: _ => throw new IOException("Simulated assets.json write error"));

        Assert.Null(failedAssetsSave);
        Assert.Single(errors);
        Assert.Contains("Simulated assets.json write error", errors[0].Body);
        Assert.Equal(2, vm.Novels.Count);
        Assert.Equal(foldersBefore, Directory.GetDirectories(paths.NovelsDirectory).OrderBy(x => x).ToList());
        Assert.Equal(2, repo.LoadReferenceAssets().Count);
        Assert.True(Directory.Exists(paths.GetNovelDirectory(existingOther.FolderName)));
        Assert.True(Directory.Exists(paths.GetNovelDirectory(sourceNovel.FolderName)));
    }

    [Fact]
    public async Task DuplicateNovel_WorksInMultiWindowEnvironment_AndPersistsAcrossRestart()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);

        var novelA = new NovelProject
        {
            Title = "メイン作品A",
            Chapters = [new NovelChapter { Order = 0, ChapterNumber = 1, Title = "第一章" }]
        };
        novelA.Bible.Characters.Add(new CharacterProfile { Name = "アオイ", IsEnabled = false, ManagementLabel = "過去" });
        repo.SaveNovel(novelA, []);
        var epA = new NovelEpisode
        {
            NovelId = novelA.Id,
            ChapterId = novelA.Chapters[0].Id,
            EpisodeNumber = 1,
            Title = "A第1話",
            BodyText = "Aの本文"
        };
        repo.SaveEpisode(novelA, epA);
        repo.SaveNovel(novelA, [epA]);

        var novelB = new NovelProject { Title = "別ウィンドウ作品B" };
        repo.SaveNovel(novelB, []);

        var coordinator = new WindowWorkspaceCoordinator();
        var mainVm = new MainViewModel(paths, windowCoordinator: coordinator);
        await mainVm.LoadWorkspaceAsync();
        var mainHost = new StubManagedWindow(mainVm);
        coordinator.RegisterMainWindow(mainHost);

        // Detach Novel B into a second window
        StubManagedWindow? detachedHost = null;
        var detachedOk = coordinator.TryOpenNovelInNewWindow(
            novelB.Id,
            detachedId =>
            {
                var detachedVm = new MainViewModel(paths, detachedNovelId: detachedId, windowCoordinator: coordinator);
                detachedVm.LoadWorkspaceAsync().GetAwaiter().GetResult();
                detachedHost = new StubManagedWindow(detachedVm, detachedId);
                return detachedHost;
            },
            out var detachErr);
        Assert.True(detachedOk, detachErr);
        Assert.NotNull(detachedHost);

        // Duplicate Novel A while Novel B is open in a detached window
        var novelAVm = mainVm.Novels.Single(n => n.Id == novelA.Id);
        var duplicatedA = await mainVm.DuplicateNovelAsync(novelAVm);
        Assert.NotNull(duplicatedA);
        Assert.Equal("メイン作品A（コピー）", duplicatedA!.Model.Title);

        // Detached state of Novel B is preserved and copy is NOT detached
        Assert.True(coordinator.IsNovelDetached(novelB.Id));
        Assert.False(coordinator.IsNovelDetached(duplicatedA.Id));
        Assert.Contains(mainVm.ExplorerTreeRoots, r => r.Kind == ExplorerNodeKind.Novel && r.Novel?.Id == duplicatedA.Id);
        Assert.DoesNotContain(mainVm.ExplorerTreeRoots, r => r.Kind == ExplorerNodeKind.Novel && r.Novel?.Id == novelB.Id);

        // Close detached window & save main window
        Assert.True(coordinator.TryCloseAllDetachedWindows());
        Assert.True(mainVm.TrySaveBeforeClose(out var closeErr), closeErr);

        // Simulate full application restart
        var restartedVm = new MainViewModel(paths);
        await restartedVm.LoadWorkspaceAsync();

        Assert.Equal(3, restartedVm.Novels.Count);
        var loadedCopy = restartedVm.Novels.SingleOrDefault(n => n.Model.Title == "メイン作品A（コピー）");
        Assert.NotNull(loadedCopy);
        Assert.Single(loadedCopy!.Model.Bible.Characters);
        Assert.False(loadedCopy.Model.Bible.Characters[0].IsEnabled);
        Assert.Equal("過去", loadedCopy.Model.Bible.Characters[0].ManagementLabel);

        var loadedCopyEp = repo.LoadEpisodesForNovel(loadedCopy.Model, loadBodies: true).Single();
        Assert.Equal("Aの本文", loadedCopyEp.BodyText);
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

        public bool RequestCloseWithSave()
        {
            if (!ViewModel.TrySaveBeforeClose(out _))
            {
                return false;
            }
            if (IsDetachedWindow && DetachedNovelId is not null)
            {
                ViewModel.WindowCoordinator?.NotifyDetachedWindowClosed(
                    DetachedNovelId,
                    WindowId,
                    ViewModel.GetLastWorkedEpisodeIdForDetachedNovel());
            }
            return true;
        }
    }
}
