using System.IO;
using System.Threading;
using AINovelGarden.Models;
using AINovelGarden.Services;
using AINovelGarden.ViewModels;
using AINovelGarden.Views;
using Xunit;

namespace AINovelGarden.Tests;

public sealed class CharacterEnhancementAndClipboardTests : IDisposable
{
    private readonly string _root;

    // Valid minimal 1x1 transparent PNG
    private static readonly byte[] SamplePngBytes = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    public CharacterEnhancementAndClipboardTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "AINovelGarden_CharClipTests_" + Guid.NewGuid().ToString("N")[..8]);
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
    public void CharacterProfile_AgeGenderSpecies_PersistsClonesAndFlowsIntoPromptAndMarkdown()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);

        var novel = new NovelProject { Title = "属性テスト作品" };
        var ch = new CharacterProfile
        {
            Name = "ノア",
            Role = "相棒",
            AgeOrGeneration = "外見は幼いが実年齢300歳",
            Gender = "性別なし",
            Species = "人工知能",
            Appearance = "淡い光の粒子を纏った少年姿"
        };
        novel.Bible.Characters.Add(ch);
        repo.SaveNovel(novel, []);

        // Reload from disk -> all 3 fields survive
        var reloaded = repo.LoadAllNovels().Single(n => n.Id == novel.Id);
        var loadedChar = reloaded.Bible.Characters.Single();
        Assert.Equal("外見は幼いが実年齢300歳", loadedChar.AgeOrGeneration);
        Assert.Equal("性別なし", loadedChar.Gender);
        Assert.Equal("人工知能", loadedChar.Species);

        // Clone preserves all 3 fields
        var cloned = StoryBibleCardCopyService.CloneCharacter(loadedChar);
        Assert.Equal(loadedChar.AgeOrGeneration, cloned.AgeOrGeneration);
        Assert.Equal(loadedChar.Gender, cloned.Gender);
        Assert.Equal(loadedChar.Species, cloned.Species);

        // Prompt context and Markdown export include all 3 fields
        var promptCtx = StoryBibleService.BuildPromptContext(reloaded, includeResolvedForeshadowing: false);
        Assert.Contains("外見は幼いが実年齢300歳", promptCtx);
        Assert.Contains("性別なし", promptCtx);
        Assert.Contains("人工知能", promptCtx);

        var md = StoryBibleService.BuildStandaloneBibleMarkdown(reloaded, []);
        Assert.Contains("外見は幼いが実年齢300歳", md);
        Assert.Contains("性別なし", md);
        Assert.Contains("人工知能", md);
    }

    [Fact]
    public async Task CompleteSelectedCharacterWithAiAsync_FillsOnlyBlankFields_AndPreservesExistingUserInputs()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);

        var novel = new NovelProject
        {
            Title = "かぐや姫異聞",
            Synopsis = "月から来た少女と宮廷の物語"
        };
        novel.Bible.Characters.Add(new CharacterProfile
        {
            Name = "月影",
            Role = "月の使い・監視者",
            Species = "月の民",
            AgeOrGeneration = string.Empty,
            Gender = string.Empty,
            Appearance = string.Empty,
            Personality = string.Empty,
            SpeechStyle = string.Empty,
            Abilities = string.Empty,
            CurrentStatusAndChanges = string.Empty
        });
        repo.SaveNovel(novel, []);

        var fakeAi = new FakeCharacterCompletionAiService();
        var vm = new MainViewModel(paths, aiService: fakeAi);
        await vm.LoadWorkspaceAsync();
        vm.SelectedNovel = vm.Novels.Single(n => n.Id == novel.Id);
        vm.ActiveTab = "Bible";
        vm.SelectedCharacter = vm.BibleCharacters.Single();

        var filled = await vm.CompleteSelectedCharacterWithAiAsync();

        // Reading, AgeOrGeneration, Gender, Appearance, Personality, SpeechStyle, Abilities, CurrentStatusAndChanges = 8 blank fields filled
        Assert.Equal(8, filled);
        // Existing user-entered fields MUST NOT be overwritten even though AI returned different values!
        Assert.Equal("月の使い・監視者", vm.SelectedCharacter.Role);
        Assert.Equal("月の民", vm.SelectedCharacter.Species);
        // Blank fields ARE populated
        Assert.Equal("つきかげ", vm.SelectedCharacter.Reading);
        Assert.Equal("青年（不老）", vm.SelectedCharacter.AgeOrGeneration);
        Assert.Equal("不明", vm.SelectedCharacter.Gender);
        Assert.Contains("白い装束", vm.SelectedCharacter.Appearance);

        // Persisted to disk
        var reloaded = repo.LoadAllNovels().Single(n => n.Id == novel.Id).Bible.Characters.Single();
        Assert.Equal("月の使い・監視者", reloaded.Role);
        Assert.Equal("青年（不老）", reloaded.AgeOrGeneration);
        Assert.Equal("不明", reloaded.Gender);
    }

    [Fact]
    public async Task GenerateCharacterSheetForSelectedCharacterAsync_RegistersCheckedReferenceAsset_AndOptionallyAppendsAppearance()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);

        var novel = new NovelProject { Title = "キャラシートテスト" };
        novel.Bible.ArtStyleHint = "繊細な水彩ライトノベル挿絵調";
        novel.Bible.Characters.Add(new CharacterProfile
        {
            Name = "大河内",
            Role = "宮廷の重鎮",
            AgeOrGeneration = "中年",
            Gender = "男性",
            Species = "人間",
            Appearance = "整った容姿だが冷たく鋭い目を持つ"
        });
        repo.SaveNovel(novel, []);

        var fakeImageService = new FakeCharacterSheetImageService();
        var vm = new MainViewModel(paths, imageService: fakeImageService);
        await vm.LoadWorkspaceAsync();
        vm.SelectedNovel = vm.Novels.Single(n => n.Id == novel.Id);
        vm.ActiveTab = "Bible";
        vm.SelectedCharacter = vm.BibleCharacters.Single();

        // Verify default prompt builder incorporates character traits + art style
        var defaultPrompt = StoryBibleService.BuildCharacterSheetDefaultPrompt(novel, vm.SelectedCharacter.Model);
        Assert.Contains("整った容姿だが冷たく鋭い目を持つ", defaultPrompt);
        Assert.Contains("中年", defaultPrompt);
        Assert.Contains("繊細な水彩ライトノベル挿絵調", defaultPrompt);

        // 1. Generate WITHOUT appending extra instruction to Appearance
        var ok1 = await vm.GenerateCharacterSheetForSelectedCharacterAsync(new CharacterSheetGenerationOptions
        {
            Prompt = defaultPrompt,
            AdditionalInstruction = "黒髪、金色の瞳",
            AppendAdditionalToAppearance = false,
            UseLinkedReferenceAssets = false,
            AspectRatio = "16:9"
        });

        Assert.True(ok1);
        Assert.Single(vm.ReferenceAssets);
        Assert.Single(vm.SelectedCharacter.Model.ReferenceAssetIds);
        Assert.Equal(vm.ReferenceAssets[0].Id, vm.SelectedCharacter.Model.ReferenceAssetIds[0]);
        Assert.Equal(ReferenceAssetCategory.CharacterSheet, vm.ReferenceAssets[0].Model.Category);
        Assert.True(File.Exists(vm.ReferenceAssets[0].AbsoluteImagePath));
        Assert.DoesNotContain("黒髪、金色の瞳", vm.SelectedCharacter.Appearance);

        // 2. Generate WITH AppendAdditionalToAppearance = true and UseLinkedReferenceAssets = true
        var ok2 = await vm.GenerateCharacterSheetForSelectedCharacterAsync(new CharacterSheetGenerationOptions
        {
            Prompt = defaultPrompt,
            AdditionalInstruction = "銀の飾り紐と紫の狩衣",
            AppendAdditionalToAppearance = true,
            UseLinkedReferenceAssets = true,
            AspectRatio = "16:9"
        });

        Assert.True(ok2);
        Assert.Equal(2, vm.ReferenceAssets.Count);
        Assert.Equal(2, vm.SelectedCharacter.Model.ReferenceAssetIds.Count);
        Assert.Single(fakeImageService.LastRequest!.ReferenceAssets); // Passed the 1st generated sheet as reference!
        Assert.Contains("銀の飾り紐と紫の狩衣", vm.SelectedCharacter.Appearance);
    }

    [Fact]
    public async Task ClipboardImagePaste_ImportsToCharacter_ReferenceAssets_AndIllustrationSlot()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);

        var chapter = new NovelChapter { Order = 0, ChapterNumber = 1, Title = "第一章" };
        var novel = new NovelProject { Title = "貼付テスト作品", Chapters = [chapter] };
        novel.Bible.Characters.Add(new CharacterProfile { Name = "かぐや姫", Role = "主人公" });
        var episode = new NovelEpisode
        {
            NovelId = novel.Id,
            ChapterId = chapter.Id,
            EpisodeNumber = 1,
            Title = "第1話",
            BodyText = "夜空の月を見上げた。",
            IsBodyLoaded = true,
            Illustrations = [new IllustrationSlot { Title = "月下の情景", Status = IllustrationStatus.Proposed }]
        };
        repo.SaveNovel(novel, [episode]);
        repo.SaveEpisode(novel, episode);

        var vm = new MainViewModel(paths);
        await vm.LoadWorkspaceAsync();
        vm.SelectedNovel = vm.Novels.Single(n => n.Id == novel.Id);
        vm.ActiveTab = "Bible";
        vm.SelectedCharacter = vm.BibleCharacters.Single();
        vm.SelectedEpisode = vm.CurrentEpisodes.Single();
        vm.SelectedIllustration = vm.CurrentIllustrations.Single();

        // 1. Paste PNG bytes to selected character -> auto-linked & checked ON!
        var charAdded = vm.ImportClipboardPayloadToSelectedCharacter(new ClipboardImagePayload { PngBytes = SamplePngBytes });
        Assert.Equal(1, charAdded);
        Assert.Single(vm.SelectedCharacter.Model.ReferenceAssetIds);
        Assert.Single(vm.ReferenceAssets);
        Assert.True(File.Exists(vm.ReferenceAssets[0].AbsoluteImagePath));

        // 2. Paste file path to Reference Assets gallery
        var extImg = Path.Combine(_root, "external_ai_sheet.png");
        File.WriteAllBytes(extImg, SamplePngBytes);
        var assetAdded = vm.ImportClipboardPayloadToReferenceAssets(new ClipboardImagePayload { FilePaths = [extImg] });
        Assert.Equal(1, assetAdded);
        Assert.Equal(2, vm.ReferenceAssets.Count);
        Assert.Equal(vm.ReferenceAssets[1].Id, vm.SelectedReferenceAsset?.Id);

        // 3. Paste PNG bytes to selected Illustration slot -> creates version & marks Generated
        var illReplaced = vm.ImportClipboardPayloadToSelectedIllustration(new ClipboardImagePayload { PngBytes = SamplePngBytes });
        Assert.True(illReplaced);
        Assert.True(vm.SelectedIllustration.HasImage);
        Assert.Equal(IllustrationStatus.Generated, vm.SelectedIllustration.Model.Status);
        Assert.Single(vm.SelectedIllustration.Model.Versions);

        // 4. Deleting a referenced asset triggers warning confirmation:
        //    - Also link it to the illustration slot to verify multi-location detection!
        var charAssetId = vm.ReferenceAssets[0].Id;
        var charAssetPath = vm.ReferenceAssets[0].AbsoluteImagePath;
        vm.SelectedIllustration.Model.ReferenceAssetIds.Add(charAssetId);
        var selOpt = vm.SelectedCharacterReferenceOptions.First(o => o.Asset.Id == charAssetId);

        string? capturedWarningBody = null;
        vm.ConfirmReferenceAssetDeleteHandler = (_, body) => { capturedWarningBody = body; return false; };
        // Declining (No) MUST preserve file, asset, and all references!
        Assert.False(vm.DeleteReferenceAssetByParameter(selOpt));
        Assert.NotNull(capturedWarningBody);
        Assert.Contains("かぐや姫", capturedWarningBody);
        Assert.Contains("月下の情景", capturedWarningBody);
        Assert.True(File.Exists(charAssetPath));
        Assert.Single(vm.SelectedCharacter.Model.ReferenceAssetIds);
        Assert.Single(vm.SelectedIllustration.Model.ReferenceAssetIds);

        // Confirming (Yes) removes file, asset, AND references on both character and illustration slot!
        vm.ConfirmReferenceAssetDeleteHandler = (_, _) => true;
        Assert.True(vm.DeleteReferenceAssetByParameter(selOpt));
        Assert.Empty(vm.SelectedCharacter.Model.ReferenceAssetIds);
        Assert.Empty(vm.SelectedIllustration.Model.ReferenceAssetIds);
        Assert.Single(vm.ReferenceAssets);
        Assert.False(File.Exists(charAssetPath));

        // Deleting an UNREFERENCED asset does NOT prompt for confirmation
        var promptCalledForUnreferenced = false;
        vm.ConfirmReferenceAssetDeleteHandler = (_, _) => { promptCalledForUnreferenced = true; return true; };
        Assert.True(vm.DeleteReferenceAssetByParameter(vm.ReferenceAssets[0]));
        Assert.False(promptCalledForUnreferenced);
        Assert.Empty(vm.ReferenceAssets);

        // 5. Drag & Drop image files to Character, Reference Assets, and Illustration slot (ignoring non-image files)
        var nonImage = Path.Combine(_root, "readme.txt");
        File.WriteAllText(nonImage, "not an image");
        Assert.Equal(1, vm.ImportDroppedImageFilesToSelectedCharacter([nonImage, extImg]));
        Assert.Single(vm.SelectedCharacter.Model.ReferenceAssetIds);
        Assert.Equal(1, vm.ImportDroppedImageFilesToReferenceAssets([nonImage, extImg]));
        Assert.True(vm.ImportDroppedImageFileToSelectedIllustration([nonImage, extImg]));
    }

    [Fact]
    public void ClipboardImageService_RepairsWpfZeroAlphaDibBug_ToOpaquePng()
    {
        // Simulate WPF's infamous CF_DIB BGRX bug: non-zero RGB (blue=200, green=100, red=50) with alpha=0 everywhere
        byte[] buggedPixels =
        [
            200, 100, 50, 0,   120, 80, 40, 0,
            60,  180, 90, 0,   255, 255, 255, 0
        ];
        var buggedBitmap = System.Windows.Media.Imaging.BitmapSource.Create(
            2, 2, 96, 96,
            System.Windows.Media.PixelFormats.Bgra32,
            null,
            buggedPixels,
            8);

        var pngBytes = ClipboardImageService.EncodeBitmapToPngSafely(buggedBitmap);
        Assert.NotEmpty(pngBytes);

        // Decode resulting PNG back and verify every pixel is now opaque (alpha == 255) with RGB preserved!
        using var ms = new MemoryStream(pngBytes);
        var decoder = new System.Windows.Media.Imaging.PngBitmapDecoder(
            ms,
            System.Windows.Media.Imaging.BitmapCreateOptions.PreservePixelFormat,
            System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
        var frame = decoder.Frames[0];
        var bgra = new System.Windows.Media.Imaging.FormatConvertedBitmap(
            frame, System.Windows.Media.PixelFormats.Bgra32, null, 0);
        var decoded = new byte[16];
        bgra.CopyPixels(decoded, 8, 0);

        Assert.Equal(200, decoded[0]);
        Assert.Equal(100, decoded[1]);
        Assert.Equal(50, decoded[2]);
        Assert.Equal(255, decoded[3]); // Repaired to fully opaque!
        Assert.Equal(255, decoded[15]);
    }

    [Fact]
    public void AppIconService_SeedsDefaultOnce_NeverOverwritesUserIcon_DoesNotLockFile_AndFallsBackWhenCorrupt()
    {
        var portableRoot = Path.Combine(_root, "icon-portable-root");
        Directory.CreateDirectory(portableRoot);
        var iconPath = AppIconService.GetPortableIconPath(portableRoot);

        // 1. Read-only probe mode MUST NOT write app.ico
        Assert.False(AppIconService.EnsureDefaultAppIconFile(portableRoot, readOnly: true));
        Assert.False(File.Exists(iconPath));

        // 2. First normal startup seeds default app.ico from embedded resource
        Assert.True(AppIconService.EnsureDefaultAppIconFile(portableRoot, readOnly: false));
        Assert.True(File.Exists(iconPath));
        var defaultBytes = File.ReadAllBytes(iconPath);
        Assert.True(defaultBytes.Length > 100);

        // 3. Load effective icon -> succeeds and does NOT lock app.ico on disk!
        var loadedDefault = AppIconService.LoadEffectiveIcon(portableRoot);
        Assert.NotNull(loadedDefault);

        // 4. User replaces app.ico with custom icon (even PNG bytes work or custom ICO) -> NEVER overwritten!
        File.WriteAllBytes(iconPath, SamplePngBytes);
        Assert.False(AppIconService.EnsureDefaultAppIconFile(portableRoot, readOnly: false));
        Assert.Equal(SamplePngBytes, File.ReadAllBytes(iconPath));

        var loadedCustom = AppIconService.LoadEffectiveIcon(portableRoot);
        Assert.NotNull(loadedCustom);

        // 5. Corrupt app.ico -> gracefully falls back to embedded default icon without throwing
        File.WriteAllText(iconPath, "corrupted-icon-data");
        var fallback = AppIconService.LoadEffectiveIcon(portableRoot);
        Assert.NotNull(fallback);
    }

    [Fact]
    public void ViewsAndCharacterSheetDialog_StaSmokeTest()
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
                var vm = new MainViewModel(paths);

                var bibleView = new StoryBibleView { DataContext = vm };
                bibleView.Measure(new System.Windows.Size(1280, 800));

                var assetsView = new ReferenceAssetsView { DataContext = vm };
                assetsView.Measure(new System.Windows.Size(1280, 800));

                var illView = new IllustrationsView { DataContext = vm };
                illView.Measure(new System.Windows.Size(1280, 800));

                var sheetDlg = new CharacterSheetGenerateWindow("月影", "白い装束のキャラクターシート", hasLinkedReferenceAssets: true);
                Assert.NotNull(sheetDlg);

                var sampleImg = Path.Combine(_root, "preview_smoke.png");
                File.WriteAllBytes(sampleImg, SamplePngBytes);
                var previewWin = new ImagePreviewWindow(sampleImg, "月影 キャラシート");
                Assert.NotNull(previewWin);
            }
            catch (Exception ex)
            {
                captured = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(15)), "0.1.11 STA smoke test timed out.");
        Assert.Null(captured);
    }

    private sealed class FakeCharacterCompletionAiService : INovelAiService
    {
        public Task<CharacterProfileCompletionResult> CompleteCharacterProfileAsync(
            CharacterProfileCompletionRequest request,
            AppSettings settings,
            CancellationToken ct = default) =>
            Task.FromResult(new CharacterProfileCompletionResult
            {
                Reading = "つきかげ",
                Role = "上書きされてはいけない別の役割",
                AgeOrGeneration = "青年（不老）",
                Gender = "不明",
                Species = "上書きされてはいけない別の種族",
                Appearance = "透き通るような肌と白い装束を纏う長身の青年。",
                Personality = "無機質で冷淡だが観察眼が鋭い。",
                SpeechStyle = "静かで淡々とした敬語。",
                Abilities = "幻影の操作、空間跳躍。",
                CurrentStatusAndChanges = "かぐや姫の監視任務に就いている。"
            });

        public Task<EpisodeDraftResult> DraftEpisodeAsync(EpisodeDraftRequest request, AppSettings settings, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<EpisodeContinueResult> ContinueEpisodeAsync(EpisodeContinueRequest request, AppSettings settings, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<EpisodeRevisionResult> ReviseEpisodeAsync(EpisodeRevisionRequest request, AppSettings settings, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<ConsultationResult> ConsultStoryAsync(ConsultationRequest request, AppSettings settings, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<EpisodeAnalysisResult> AnalyzeEpisodeAndExtractSettingsAsync(NovelProject novel, NovelEpisode episode, AppSettings settings, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<ConsistencyCheckResult> CheckConsistencyAsync(NovelProject novel, IReadOnlyList<NovelEpisode> targetEpisodes, AppSettings settings, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<RedundancyCheckResult> CheckRedundancyAsync(RedundancyCheckRequest request, AppSettings settings, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IllustrationProposalResult> ProposeIllustrationsAsync(NovelProject novel, NovelEpisode episode, IReadOnlyList<ReferenceAsset> availableAssets, AppSettings settings, CancellationToken ct = default) => throw new NotImplementedException();
    }

    private sealed class FakeCharacterSheetImageService : INanoBananaImageService
    {
        public IllustrationGenerationRequest? LastRequest { get; private set; }

        public Task<IllustrationGenerationResult> GenerateAsync(
            IllustrationGenerationRequest request,
            AppSettings settings,
            CancellationToken ct = default)
        {
            LastRequest = request;
            var imgDir = Path.Combine(request.EpisodeFolderAbsolutePath, "images");
            Directory.CreateDirectory(imgDir);
            var relPath = "images/sheet.png";
            File.WriteAllBytes(Path.Combine(imgDir, "sheet.png"), SamplePngBytes);
            return Task.FromResult(new IllustrationGenerationResult
            {
                Success = true,
                RelativeImagePath = relPath,
                SourceLabel = "Nano Banana (Test)"
            });
        }
    }
}
