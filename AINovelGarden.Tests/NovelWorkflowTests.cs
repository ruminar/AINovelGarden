using System.Buffers.Binary;
using System.IO;
using System.Text;
using AINovelGarden.Models;
using AINovelGarden.Services;
using Xunit;

namespace AINovelGarden.Tests;

public sealed class NovelWorkflowTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"AINovelGardenTests_{Guid.NewGuid():N}");

    public NovelWorkflowTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch
        {
            // Ignore cleanup issues
        }
    }

    [Fact]
    public void Repository_SavesOpenUtf8Files_AndReflectsExternalBodyEdits()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);

        var ch1 = new NovelChapter { Order = 0, Title = "第一章　霧の港" };
        var novel = new NovelProject
        {
            Title = "星降る時計塔",
            Author = "花園 紡",
            Genre = "ファンタジー",
            Synopsis = "止まった時計塔を巡る物語。",
            Chapters = [ch1],
            Bible = new StoryBible
            {
                WorldSetting = "蒸気が街を包む港町アルカディア。",
                StyleGuide = "三人称一元視点、情景描写を重視。"
            }
        };
        novel.Bible.Characters.Add(new CharacterProfile
        {
            Name = "ルナ",
            Reading = "るな",
            Role = "主人公・時計技師見習い",
            Appearance = "銀髪ショート、油の染みたエプロン",
            Personality = "好奇心旺盛で頑固",
            SpeechStyle = "一人称は『私』、丁寧だが芯が強い",
            Abilities = "歯車の音だけで故障箇所を聴き分ける"
        });

        repo.SaveNovel(novel, []);
        var ep1 = new NovelEpisode
        {
            NovelId = novel.Id,
            ChapterId = ch1.Id,
            EpisodeNumber = 1,
            Title = "最初の鐘",
            BodyText = "　朝の霧が石畳を濡らしていた。\n「今日も止まったままか」",
            Summary = "ルナが止まった時計塔を見上げる。"
        };
        repo.SaveEpisode(novel, ep1);
        repo.SaveNovel(novel, [ep1]);

        // Verify open, human-readable files on disk (no proprietary DB)
        var novelDir = paths.GetNovelDirectory(novel.FolderName);
        var bibleMdPath = Path.Combine(novelDir, "story-bible.md");
        var epDir = paths.GetEpisodeDirectory(novel.FolderName, ep1.FolderName);
        var bodyTxtPath = Path.Combine(epDir, "body.txt");

        Assert.True(File.Exists(bibleMdPath));
        Assert.True(File.Exists(bodyTxtPath));
        Assert.Contains("星降る時計塔", File.ReadAllText(bibleMdPath, Encoding.UTF8));
        Assert.Contains("歯車の音だけで故障箇所を聴き分ける", File.ReadAllText(bibleMdPath, Encoding.UTF8));
        Assert.Contains("朝の霧が石畳を濡らしていた。", File.ReadAllText(bodyTxtPath, Encoding.UTF8));

        // External plain-text edit to body.txt should load cleanly into the app
        File.WriteAllText(bodyTxtPath, "　外部エディタで追記した一文。", new UTF8Encoding(false));
        var reloadedNovels = repo.LoadAllNovels();
        Assert.Single(reloadedNovels);
        var reloadedEpisodes = repo.LoadEpisodesForNovel(reloadedNovels[0]);
        Assert.Single(reloadedEpisodes);
        Assert.Equal("　外部エディタで追記した一文。", reloadedEpisodes[0].BodyText);
    }

    [Fact]
    public void StoryBibleService_AdoptsCandidates_UpdatesExistingCharacters_AndBuildsPromptContext()
    {
        var novel = new NovelProject
        {
            Title = "蒼穹の図書館",
            Bible = new StoryBible
            {
                WorldSetting = "空に浮かぶ大図書館。",
                Characters =
                [
                    new CharacterProfile { Name = "アオイ", Role = "司書", Appearance = "黒髪" }
                ]
            }
        };

        // 1. Existing character update candidate
        var charUpdate = new SettingCandidate
        {
            Kind = SettingCandidateKind.Character,
            Name = "アオイ",
            ExtraField1 = "左手に古い銀の指輪",
            ExtraField3 = "落ち着いた敬語",
            Details = "第2話で禁書庫の鍵を受け取った"
        };
        StoryBibleService.AdoptCandidate(novel.Bible, charUpdate);
        Assert.Single(novel.Bible.Characters);
        Assert.Contains("銀の指輪", novel.Bible.Characters[0].Appearance);
        Assert.Contains("落ち着いた敬語", novel.Bible.Characters[0].SpeechStyle);
        Assert.True(charUpdate.IsAdopted);

        // 2. New lore candidate
        var loreCand = new SettingCandidate
        {
            Kind = SettingCandidateKind.Lore,
            Name = "星見の書庫",
            SubCategory = "施設",
            Summary = "最上階にある天体観測機能付き書庫",
            Details = "新月の夜のみ扉が開く"
        };
        StoryBibleService.AdoptCandidate(novel.Bible, loreCand);
        Assert.Single(novel.Bible.LoreEntries);
        Assert.Equal(LoreCategory.Facility, novel.Bible.LoreEntries[0].Category);

        // 3. New relationship & foreshadowing candidates
        StoryBibleService.AdoptCandidate(novel.Bible, new SettingCandidate
        {
            Kind = SettingCandidateKind.Relationship,
            Name = "アオイ",
            ExtraField1 = "レン",
            ExtraField2 = "幼馴染",
            Details = "かつて同じ村で育った"
        });
        StoryBibleService.AdoptCandidate(novel.Bible, new SettingCandidate
        {
            Kind = SettingCandidateKind.Foreshadowing,
            Name = "欠けた星座盤",
            Summary = "アオイの指輪と形が一致している",
            ExtraField1 = "第1話",
            Details = "終盤で王家の血筋につながる"
        });

        var context = StoryBibleService.BuildPromptContext(novel);
        Assert.Contains("星見の書庫", context);
        Assert.Contains("アオイ ⇔ レン（幼馴染）", context);
        Assert.Contains("欠けた星座盤", context);
        Assert.Contains("銀の指輪", context);
    }

    [Fact]
    public void ExportService_ExportsAllFourFormats_WithFormalAozoraAnnotationsAndImages()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);
        var exporter = new NovelExportService(paths);

        var ch1 = new NovelChapter { Order = 0, Title = "第一章　旅立ち" };
        var ch2 = new NovelChapter { Order = 1, Title = "第二章　蒼い森" };
        var novel = new NovelProject
        {
            Title = "風の記録者",
            Author = "テスト作者",
            Chapters = [ch1, ch2]
        };
        repo.SaveNovel(novel, []);

        var slot1 = new IllustrationSlot
        {
            Id = "ill-001",
            Order = 0,
            Title = "霧の桟橋",
            Caption = "朝霧の中に浮かぶ古い桟橋",
            Prompt = "foggy wooden pier at dawn",
            Status = IllustrationStatus.Generated
        };
        var ep1 = new NovelEpisode
        {
            NovelId = novel.Id,
            ChapterId = ch1.Id,
            EpisodeNumber = 1,
            Title = "出発の朝",
            BodyText = "　｜蒼穹《そうきゅう》の下、魔法《まほう》の灯が揺れた。\n　それは《《決して》》忘れない光景だった。\n\n{{ILLUSTRATION:ill-001}}\n\n---\n\n「行こう」と彼は言った。",
            Illustrations = [slot1]
        };
        repo.SaveEpisode(novel, ep1);

        // Create a real minimal valid PNG file (128x64) inside ep1/images/
        var ep1ImagesDir = paths.GetEpisodeImagesDirectory(novel.FolderName, ep1.FolderName);
        var pngPath = Path.Combine(ep1ImagesDir, "ill-001_v1.png");
        File.WriteAllBytes(pngPath, CreateMinimalPngHeaderBytes(128, 64));
        slot1.SelectedImageRelativePath = "images/ill-001_v1.png";
        repo.SaveEpisode(novel, ep1);

        var ep2 = new NovelEpisode
        {
            NovelId = novel.Id,
            ChapterId = ch2.Id,
            EpisodeNumber = 2,
            Title = "森の囁き",
            BodyText = "　深い森の奥から風が吹いた。"
        };
        repo.SaveEpisode(novel, ep2);

        var episodes = new List<NovelEpisode> { ep1, ep2 };

        // 1. Aozora Bunko + Images (Full Novel)
        var aozoraRes = exporter.Export(novel, episodes, ExportFormatKind.AozoraBunkoWithImages, isFullNovel: true);
        Assert.True(File.Exists(aozoraRes.MainFilePath));
        Assert.Equal(1, aozoraRes.CopiedImageCount);
        var aozoraText = File.ReadAllText(aozoraRes.MainFilePath, Encoding.UTF8);
        Assert.Contains("風の記録者", aozoraText);
        Assert.Contains("テスト作者", aozoraText);
        Assert.Contains("［＃大見出し］第一章　旅立ち［＃大見出し終わり］", aozoraText);
        Assert.Contains("［＃中見出し］第1話　出発の朝［＃中見出し終わり］", aozoraText);
        Assert.Contains("｜蒼穹《そうきゅう》", aozoraText);
        Assert.Contains("魔法《まほう》", aozoraText);
        Assert.Contains("［＃傍点］決して［＃傍点終わり］", aozoraText);
        Assert.Contains("［＃霧の桟橋（images/ep001_ill-001_v1.png、横128×縦64）入る］", aozoraText);
        Assert.Contains("［＃キャプション］朝霧の中に浮かぶ古い桟橋［＃キャプション終わり］", aozoraText);
        Assert.Contains("［＃区切り線］", aozoraText);
        Assert.Contains("［＃改ページ］", aozoraText);
        Assert.True(File.Exists(Path.Combine(aozoraRes.OutputDirectory, "images", "ep001_ill-001_v1.png")));

        // 2. HTML + Images
        var htmlRes = exporter.Export(novel, episodes, ExportFormatKind.HtmlWithImages, isFullNovel: true);
        var htmlText = File.ReadAllText(htmlRes.MainFilePath, Encoding.UTF8);
        Assert.Contains("<ruby>蒼穹<rp>（</rp><rt>そうきゅう</rt><rp>）</rp></ruby>", htmlText);
        Assert.Contains("<ruby>魔法<rp>（</rp><rt>まほう</rt><rp>）</rp></ruby>", htmlText);
        Assert.Contains("<em class=\"sesame\">決して</em>", htmlText);
        Assert.Contains("images/ep001_ill-001_v1.png", htmlText);
        Assert.Contains("<figcaption>朝霧の中に浮かぶ古い桟橋</figcaption>", htmlText);
        Assert.Contains("writing-mode: vertical-rl", htmlText);

        // 3. Markdown + Images
        var mdRes = exporter.Export(novel, episodes, ExportFormatKind.MarkdownWithImages, isFullNovel: true);
        var mdText = File.ReadAllText(mdRes.MainFilePath, Encoding.UTF8);
        Assert.Contains("# 風の記録者", mdText);
        Assert.Contains("## 第一章　旅立ち", mdText);
        Assert.Contains("![朝霧の中に浮かぶ古い桟橋](images/ep001_ill-001_v1.png)", mdText);

        // 4. Plain Text (UTF-8)
        var plainRes = exporter.Export(novel, episodes, ExportFormatKind.PlainTextUtf8, isFullNovel: true);
        var plainText = File.ReadAllText(plainRes.MainFilePath, Encoding.UTF8);
        Assert.Contains("蒼穹（そうきゅう）", plainText);
        Assert.DoesNotContain("{{ILLUSTRATION:", plainText);
        Assert.Equal(0, plainRes.CopiedImageCount);
    }

    [Fact]
    public async Task NanoBananaImageService_EnforcesApprovalGate_AndGeneratesOfflinePlaceholderWhenApproved()
    {
        var paths = new PortablePathService(_root);
        var cli = new AntigravityCliRunner(paths);
        var secrets = new DpapiSecretStore(paths.SecretsFilePath);
        var service = new NanoBananaImageService(paths, cli, secrets);
        var epDir = Path.Combine(_root, "ep_test");
        Directory.CreateDirectory(epDir);

        var slot = new IllustrationSlot
        {
            Id = "ill-gate",
            Title = "扉絵テスト",
            Prompt = "A quiet library garden at twilight",
            Status = IllustrationStatus.Proposed
        };

        var settings = new AppSettings { ImageAiProvider = ImageAiProviderKind.OfflinePlaceholder };
        var unapproved = await service.GenerateAsync(new IllustrationGenerationRequest
        {
            Slot = slot,
            EpisodeFolderAbsolutePath = epDir
        }, settings);

        Assert.False(unapproved.Success);
        Assert.Contains("承認", unapproved.ErrorDetail);

        slot.Status = IllustrationStatus.Approved;
        slot.ApprovedAt = DateTimeOffset.Now;

        var approved = await service.GenerateAsync(new IllustrationGenerationRequest
        {
            Slot = slot,
            EpisodeFolderAbsolutePath = epDir
        }, settings);

        Assert.True(approved.Success);
        Assert.NotNull(approved.AbsoluteImagePath);
        Assert.True(File.Exists(approved.AbsoluteImagePath));
        var dims = NovelExportService.TryReadImageDimensions(approved.AbsoluteImagePath!);
        Assert.Equal((1280, 720), dims);
    }

    [Fact]
    public void NovelAiService_ParsesAllStructuredResponses_AndCliProtectsSubscriptionQuota()
    {
        var draftRaw = """
        ```json
        {
          "title": "星屑の約束",
          "bodyText": "　夜空に銀の線が走った。\n「見たか、今の流れ星」",
          "summary": "二人が夜空の流れ星に約束を交わす。",
          "keyEventsAndChanges": "主人公が旅立つ決意を固めた。",
          "newSettingCandidates": [
            {
              "kind": "Lore",
              "name": "銀星祭",
              "subCategory": "文化",
              "summary": "十年に一度の流星群の祭り",
              "details": "願いを書いた紙を川に流す"
            }
          ]
        }
        ```
        """;
        var draft = NovelAiService.ParseDraftResult(draftRaw, "仮", 1);
        Assert.Equal("星屑の約束", draft.Title);
        Assert.Single(draft.NewSettingCandidates);
        Assert.Equal("銀星祭", draft.NewSettingCandidates[0].Name);

        var consistencyRaw = """
        {
          "summary": "1件の軽微な矛盾が見つかりました。",
          "issues": [
            {
              "episodeId": "ep1",
              "episodeLabel": "第1話『始まり』",
              "category": "人物容姿",
              "severity": "High",
              "excerpt": "黒髪のルナが振り返った",
              "description": "設定資料ではルナは銀髪です。",
              "suggestion": "「銀髪のルナが振り返った」へ修正してください。"
            }
          ]
        }
        """;
        var consistency = NovelAiService.ParseConsistencyResult(consistencyRaw);
        Assert.Single(consistency.Issues);
        Assert.Equal(ConsistencySeverity.High, consistency.Issues[0].Severity);

        // Verify friendly error message when quota is exhausted (never silent fallback)
        var cliErr = AntigravityCliRunner.ParseHeadlessOutput(
            """{"event":"result","result":{"status":"ERROR","error":"RESOURCE_EXHAUSTED: quota exceeded"}}""",
            string.Empty,
            1);
        Assert.False(cliErr.Success);
        Assert.Contains("無断で従量課金APIへは切り替えません", cliErr.ErrorMessage);
    }

    [Fact]
    public void DpapiSecretStore_RoundTripsSecretsEncryptedOnDisk()
    {
        var secretPath = Path.Combine(_root, "config", "secrets.dat");
        var store1 = new DpapiSecretStore(secretPath);
        store1.SetSecret(SecretKeys.GeminiApiKey, "test-novel-secret-123");

        Assert.True(File.Exists(secretPath));
        var rawText = Encoding.UTF8.GetString(File.ReadAllBytes(secretPath));
        Assert.DoesNotContain("test-novel-secret-123", rawText);

        var store2 = new DpapiSecretStore(secretPath);
        Assert.Equal("test-novel-secret-123", store2.GetSecret(SecretKeys.GeminiApiKey));

        store2.RemoveSecret(SecretKeys.GeminiApiKey);
        Assert.False(File.Exists(secretPath));
    }

    private static byte[] CreateMinimalPngHeaderBytes(int width, int height)
    {
        var bytes = new byte[24];
        bytes[0] = 0x89; bytes[1] = 0x50; bytes[2] = 0x4E; bytes[3] = 0x47;
        bytes[4] = 0x0D; bytes[5] = 0x0A; bytes[6] = 0x1A; bytes[7] = 0x0A;
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(8, 4), 13);
        bytes[12] = (byte)'I'; bytes[13] = (byte)'H'; bytes[14] = (byte)'D'; bytes[15] = (byte)'R';
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(16, 4), width);
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(20, 4), height);
        return bytes;
    }
}
