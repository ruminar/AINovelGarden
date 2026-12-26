using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Windows;
using System.Windows.Media;
using AINovelGarden.Models;
using AINovelGarden.Services;
using AINovelGarden.ViewModels;
using AINovelGarden.Views;
using Xunit;

namespace AINovelGarden.Tests;

public sealed class NovelImportTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _sourceDir;
    private readonly PortablePathService _paths;
    private readonly WorkspaceRepository _repo;

    public NovelImportTests()
    {
        NovelImportService.EnsureCodePagesRegistered();
        _tempDir = Path.Combine(Path.GetTempPath(), $"AINovelGarden_ImportTests_{Guid.NewGuid():N}");
        _sourceDir = Path.Combine(_tempDir, "external_sources");
        Directory.CreateDirectory(_tempDir);
        Directory.CreateDirectory(_sourceDir);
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
    public void EncodingDetection_DecodesUtf8AndShiftJisCleanly_AndNeverModifiesSourceFile()
    {
        var sample = "走れメロス\n太宰治\n\nメロスは｜激怒《げきど》した。";

        var utf8Path = Path.Combine(_sourceDir, "utf8.txt");
        File.WriteAllText(utf8Path, sample, new UTF8Encoding(false));

        var sjisPath = Path.Combine(_sourceDir, "sjis.txt");
        var sjisBytes = Encoding.GetEncoding(932).GetBytes(sample);
        File.WriteAllBytes(sjisPath, sjisBytes);

        var origLastWrite = File.GetLastWriteTimeUtc(sjisPath);
        var origBytesCopy = File.ReadAllBytes(sjisPath);

        var (decodedUtf8, encUtf8) = NovelImportService.ReadFileReadOnly(utf8Path, ImportEncodingOption.Auto);
        var (decodedSjis, encSjis) = NovelImportService.ReadFileReadOnly(sjisPath, ImportEncodingOption.Auto);

        Assert.Equal("UTF-8", encUtf8);
        Assert.Equal(sample, decodedUtf8);

        Assert.Contains("Shift_JIS", encSjis);
        Assert.Equal(sample, decodedSjis);

        // Source file must remain completely untouched
        Assert.Equal(origLastWrite, File.GetLastWriteTimeUtc(sjisPath));
        Assert.Equal(origBytesCopy, File.ReadAllBytes(sjisPath));
    }

    [Fact]
    public void AozoraBunkoParser_ExtractsTitleAuthor_SplitsHeadings_StripsFooter_AndPreservesRuby()
    {
        var aozora = """
            銀河鉄道の夜
            宮沢賢治

            -------------------------------------------------------
            【テキスト中に現れる記号について】
            《》：ルビ
            -------------------------------------------------------

            一　午後の授業［＃「一　午後の授業」は大見出し］

            「ではみなさんは、そういうふうに川だと云われたり、乳の流れたあとだと云われたりしていたこのぼんやりと白いものがほんとうは何かご承知ですか。」
            ［＃ここから２字下げ］
            先生は、黒板に吊るした大きな黒い｜星座図《せいざず》を指さしました。
            ［＃ここで字下げ終わり］

            二　活版所［＃「二　活版所」は大見出し］

            ジョバンニが学校の門を出るとき、同じ組の七八人は家へ帰らず桜の木の下に集まっていました。

            底本：「新編銀河鉄道の夜」新潮文庫
            入力：テスト入力者
            """;

        var preview = NovelImportService.ParseSingleText(
            aozora,
            "ginga.txt",
            "Shift_JIS (CP932)",
            new NovelImportOptions
            {
                FormatOption = ImportSourceFormat.Auto,
                SplitMode = ImportSplitMode.AutoChaptersAndEpisodes,
                StripAozoraHeaderAndFooter = true,
                CleanAozoraLayoutNotes = true
            });

        Assert.Equal(ImportSourceFormat.AozoraBunko, preview.DetectedFormat);
        Assert.Equal("銀河鉄道の夜", preview.ExtractedTitle);
        Assert.Equal("宮沢賢治", preview.ExtractedAuthor);
        Assert.Equal(2, preview.Episodes.Count);

        Assert.Equal("一　午後の授業", preview.Episodes[0].ChapterTitle);
        Assert.Contains("｜星座図《せいざず》", preview.Episodes[0].BodyText);
        Assert.DoesNotContain("［＃ここから２字下げ］", preview.Episodes[0].BodyText);
        Assert.DoesNotContain("テキスト中に現れる記号について", preview.Episodes[0].BodyText);
        Assert.Equal(1, preview.Episodes[0].RubyCount);

        Assert.Equal("二　活版所", preview.Episodes[1].ChapterTitle);
        Assert.DoesNotContain("底本：", preview.Episodes[1].BodyText);
    }

    [Fact]
    public void MarkdownParser_ExtractsYamlFrontMatter_SplitsChaptersAndEpisodes_AndConvertsHtmlRuby()
    {
        var md = """
            ---
            title: 星降る図書館
            author: テスト作家
            ---

            ## 第一章 出会い

            ### 第1話 夜の扉
            少年は<ruby>古書<rp>(</rp><rt>こしょ</rt><rp>)</rp></ruby>を開いた。

            ### 第2話 銀の栞
            栞が｜淡《あわ》く光る。

            ## 第二章 旅立ち

            ### 第3話 黎明
            新しい朝が始まった。
            """;

        var preview = NovelImportService.ParseSingleText(md, "library.md", "UTF-8", new NovelImportOptions());

        Assert.Equal(ImportSourceFormat.Markdown, preview.DetectedFormat);
        Assert.Equal("星降る図書館", preview.ExtractedTitle);
        Assert.Equal("テスト作家", preview.ExtractedAuthor);
        Assert.Equal(3, preview.Episodes.Count);

        Assert.Equal("第一章 出会い", preview.Episodes[0].ChapterTitle);
        Assert.Equal("第1話 夜の扉", preview.Episodes[0].EpisodeTitle);
        Assert.Contains("｜古書《こしょ》", preview.Episodes[0].BodyText);

        Assert.Equal("第一章 出会い", preview.Episodes[1].ChapterTitle);
        Assert.Equal("第2話 銀の栞", preview.Episodes[1].EpisodeTitle);
        Assert.Contains("｜淡《あわ》く", preview.Episodes[1].BodyText);

        Assert.Equal("第二章 旅立ち", preview.Episodes[2].ChapterTitle);
        Assert.Equal("第3話 黎明", preview.Episodes[2].EpisodeTitle);
    }

    [Fact]
    public void CustomDelimiterAndManualSplitMerge_WorkCleanly()
    {
        var text = "第一の場面。\n***\n第二の場面。\n二行目。\n三行目。";
        var preview = NovelImportService.ParseSingleText(
            text,
            "draft.txt",
            "UTF-8",
            new NovelImportOptions
            {
                SplitMode = ImportSplitMode.CustomDelimiter,
                CustomDelimiter = "***"
            });

        Assert.Equal(2, preview.Episodes.Count);
        Assert.Equal("第一の場面。", preview.Episodes[0].BodyText);

        // Manual split episode 2 at line index 1 ("二行目。")
        Assert.True(NovelImportService.SplitEpisodeDraftAtLine(preview.Episodes, 1, 1));
        Assert.Equal(3, preview.Episodes.Count);
        Assert.Equal("第二の場面。", preview.Episodes[1].BodyText);
        Assert.Equal("二行目。\n三行目。", preview.Episodes[2].BodyText);

        // Merge episode 3 back into episode 2
        Assert.True(NovelImportService.MergeEpisodeDraftWithPrevious(preview.Episodes, 2));
        Assert.Equal(2, preview.Episodes.Count);
        Assert.Contains("第二の場面。", preview.Episodes[1].BodyText);
        Assert.Contains("三行目。", preview.Episodes[1].BodyText);
    }

    [Fact]
    public void MultiFileImport_SortsNaturally_AndReadsEachFileAsOneEpisode()
    {
        var f10 = Path.Combine(_sourceDir, "ep10.txt");
        var f2 = Path.Combine(_sourceDir, "ep2.txt");
        var f1 = Path.Combine(_sourceDir, "ep1.txt");
        File.WriteAllText(f1, "第一話の本文。", Encoding.UTF8);
        File.WriteAllText(f2, "第二話の本文。", Encoding.GetEncoding(932)); // Shift_JIS!
        File.WriteAllText(f10, "第十話の本文。", Encoding.UTF8);

        var preview = NovelImportService.BuildPreview([f10, f2, f1], new NovelImportOptions());

        Assert.True(preview.IsMultiFileMode);
        Assert.Equal(3, preview.Episodes.Count);
        Assert.Equal("ep1.txt", preview.Episodes[0].SourceFileName);
        Assert.Equal("ep2.txt", preview.Episodes[1].SourceFileName);
        Assert.Equal("ep10.txt", preview.Episodes[2].SourceFileName);
        Assert.Equal("第二話の本文。", preview.Episodes[1].BodyText);
    }

    [Fact]
    public void ContextMenuDestinationResolution_DependsStrictlyOnClickedNode_NotCurrentSelection()
    {
        var novelModel = new NovelProject { Id = "novel-abc", Title = "対象作品" };
        var chapterModel = new NovelChapter { Id = "ch-123", ChapterNumber = 2, Title = "第二章" };
        var novelVm = new NovelItemViewModel(novelModel);
        var chapterVm = new ChapterItemViewModel(chapterModel);

        // Blank space -> NewNovel
        var blankDest = MainViewModel.ResolveImportDestinationFromContextNode(null);
        Assert.Equal(ImportDestinationKind.NewNovel, blankDest.Kind);

        // Novel node -> ExistingNovel
        var novelNode = new ExplorerTreeNodeViewModel("novel:novel-abc", ExplorerNodeKind.Novel, novel: novelVm);
        var novelDest = MainViewModel.ResolveImportDestinationFromContextNode(novelNode);
        Assert.Equal(ImportDestinationKind.ExistingNovel, novelDest.Kind);
        Assert.Equal("novel-abc", novelDest.TargetNovelId);

        // Chapter node -> ExistingChapter
        var chapterNode = new ExplorerTreeNodeViewModel("chapter:novel-abc:ch-123", ExplorerNodeKind.Chapter, novel: novelVm, chapter: chapterVm);
        var chapterDest = MainViewModel.ResolveImportDestinationFromContextNode(chapterNode);
        Assert.Equal(ImportDestinationKind.ExistingChapter, chapterDest.Kind);
        Assert.Equal("novel-abc", chapterDest.TargetNovelId);
        Assert.Equal("ch-123", chapterDest.TargetChapterId);

        // Uncategorized group -> ExistingNovelUncategorized
        var uncatNode = new ExplorerTreeNodeViewModel("uncat:novel-abc", ExplorerNodeKind.UncategorizedGroup, novel: novelVm);
        var uncatDest = MainViewModel.ResolveImportDestinationFromContextNode(uncatNode);
        Assert.Equal(ImportDestinationKind.ExistingNovelUncategorized, uncatDest.Kind);
        Assert.Equal("novel-abc", uncatDest.TargetNovelId);

        // Standalone root -> StandaloneEpisodes
        var standaloneNode = new ExplorerTreeNodeViewModel(ExplorerTreeNodeViewModel.StandaloneRootKey, ExplorerNodeKind.StandaloneRoot);
        var standaloneDest = MainViewModel.ResolveImportDestinationFromContextNode(standaloneNode);
        Assert.Equal(ImportDestinationKind.StandaloneEpisodes, standaloneDest.Kind);
    }

    [Fact]
    public void ExecuteImport_AllDestinationsAndInitialRevisionLockOption_WorkCorrectly()
    {
        var settings = new AppSettings();
        var drafts = new List<ImportedEpisodeDraft>
        {
            new() { IsIncluded = true, ChapterTitle = "第一章", EpisodeTitle = "第1話", BodyText = "一段落目。\n「台詞」", ReadableCharCount = 10 },
            new() { IsIncluded = false, ChapterTitle = "第一章", EpisodeTitle = "除外話", BodyText = "除外", ReadableCharCount = 2 }
        };

        // 1. New novel with InitialLockAllParagraphs = true (default)
        var newRes = NovelImportService.ExecuteImport(
            _paths, _repo, settings,
            ImportDestinationKind.NewNovel, null, null,
            "インポート作品", "著者A", drafts, initialLockAllParagraphs: true);

        Assert.True(newRes.Success);
        Assert.True(newRes.CreatedNewNovel);
        Assert.NotNull(newRes.TargetNovel);
        Assert.Equal("インポート作品", newRes.TargetNovel!.Title);
        Assert.Equal("著者A", newRes.TargetNovel.Author);
        Assert.Single(newRes.ImportedEpisodes); // excluded draft skipped

        var revStateLocked = _repo.LoadEpisodeRevisionState(newRes.TargetNovel, newRes.ImportedEpisodes[0]);
        Assert.NotNull(revStateLocked);
        Assert.Equal(2, revStateLocked!.LockedParagraphs.Count);

        // 2. Existing chapter with InitialLockAllParagraphs = false
        var chId = newRes.TargetNovel.Chapters[0].Id;
        var chDrafts = new List<ImportedEpisodeDraft>
        {
            new() { IsIncluded = true, ChapterTitle = "無視される章", EpisodeTitle = "第2話", BodyText = "二話本文。", ReadableCharCount = 5 }
        };
        var chRes = NovelImportService.ExecuteImport(
            _paths, _repo, settings,
            ImportDestinationKind.ExistingChapter, newRes.TargetNovel, chId,
            "", "", chDrafts, initialLockAllParagraphs: false);

        Assert.True(chRes.Success);
        Assert.Single(chRes.ImportedEpisodes);
        Assert.Equal(chId, chRes.ImportedEpisodes[0].ChapterId);
        Assert.Null(_repo.LoadEpisodeRevisionState(newRes.TargetNovel, chRes.ImportedEpisodes[0]));

        // 3. Standalone episodes with InitialLockAllParagraphs = true
        var standRes = NovelImportService.ExecuteImport(
            _paths, _repo, settings,
            ImportDestinationKind.StandaloneEpisodes, null, null,
            "", "", chDrafts, initialLockAllParagraphs: true);

        Assert.True(standRes.Success);
        Assert.Single(standRes.ImportedEpisodes);
        Assert.True(standRes.ImportedEpisodes[0].IsStandalone);
        Assert.NotNull(_repo.LoadEpisodeRevisionState(null, standRes.ImportedEpisodes[0]));
    }

    [Fact]
    public void NovelImportWindow_StaBindingAndInitialContext_SmokeTest()
    {
        var samplePath = Path.Combine(_sourceDir, "sample.txt");
        File.WriteAllText(samplePath, "テスト小説\n著者名\n\n第一話\n\nテスト本文です。", Encoding.UTF8);

        Exception? staException = null;
        var thread = new Thread(() =>
        {
            NovelImportWindow? win = null;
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

                var novel = new NovelProject
                {
                    Title = "既存小説",
                    Chapters = [new NovelChapter { Order = 0, ChapterNumber = 1, Title = "第一章" }]
                };
                var destCtx = new ImportDestinationContext
                {
                    Kind = ImportDestinationKind.ExistingChapter,
                    TargetNovelId = novel.Id,
                    TargetChapterId = novel.Chapters[0].Id,
                    TargetDisplayLabel = "第一章"
                };

                win = new NovelImportWindow([samplePath], destCtx, [novel], new FontFamily("Yu Mincho"));
                Assert.True(win.InitialLockAllParagraphsCheckBox.IsChecked == true);
                Assert.Equal(ImportDestinationKind.ExistingNovel, win.DestinationKindComboBox.SelectedValue);
                Assert.Equal(novel, win.TargetNovelComboBox.SelectedItem);
                Assert.NotNull(win.SourceUrlTextBox);
                Assert.NotNull(win.FetchUrlButton);
                win.Close();

                // Verify empty initial files (for URL-first workflow) opens cleanly
                win = new NovelImportWindow(Array.Empty<string>(), destCtx, [novel], new FontFamily("Yu Mincho"));
                Assert.False(win.ExecuteImportButton.IsEnabled);
                Assert.True(win.FetchUrlButton.IsEnabled);
                Assert.NotNull(win.SourceDropZone);
                Assert.True(win.SourceDropZone.AllowDrop);
            }
            catch (Exception ex)
            {
                staException = ex;
            }
            finally
            {
                win?.Close();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(15)), "NovelImportWindow STA smoke test timed out.");
        Assert.Null(staException);
    }

    [Fact]
    public void ParseHtml_AozoraBunkoXhtmlShiftJis_ExtractsMetadataSectionsRubyAndExcludesColophon()
    {
        const string aozoraXhtml =
"""
<?xml version="1.0" encoding="Shift_JIS"?>
<!DOCTYPE html PUBLIC "-//W3C//DTD XHTML 1.1//EN" "http://www.w3.org/TR/xhtml11/DTD/xhtml11.dtd">
<html xmlns="http://www.w3.org/1999/xhtml" xml:lang="ja">
<head>
  <meta http-equiv="Content-Type" content="text/html;charset=Shift_JIS" />
  <title>芥川龍之介 杜子春</title>
  <script type="text/javascript" src="../../jquery-1.4.2.min.js"></script>
  <meta name="DC.Title" content="杜子春" />
  <meta name="DC.Creator" content="芥川龍之介" />
</head>
<body>
<div class="metadata">
<h1 class="title">杜子春</h1>
<h2 class="author">芥川龍之介</h2>
<br />
</div>
<div id="contents" style="display:none"></div><div class="main_text"><br />
<div class="jisage_5" style="margin-left: 5em"><h4 class="naka-midashi"><a class="midashi_anchor" id="midashi10">一</a></h4></div>
<br />
　<ruby><rb>或</rb><rp>（</rp><rt>ある</rt><rp>）</rp></ruby>春の日暮です。<br />
　<ruby><rb>唐</rb><rp>（</rp><rt>とう</rt><rp>）</rp></ruby>の都<ruby><rb>洛陽</rb><rp>（</rp><rt>らくよう</rt><rp>）</rp></ruby>の西の門の下に、若者がありました。<br />
<br />
<div class="jisage_5" style="margin-left: 5em"><h4 class="naka-midashi"><a class="midashi_anchor" id="midashi20">二</a></h4></div>
<br />
　翌朝、<ruby><rb>杜子春</rb><rp>（</rp><rt>とししゅん</rt><rp>）</rp></ruby>は目を覚ましました。<br />
</div>
<div class="bibliographical_information">
<hr />
底本：「蜘蛛の糸・杜子春」新潮文庫、新潮社<br />
入力：ボランティア<br />
</div>
<div class="notation_notes">
<hr />
●表記について<br />
</div>
<div id="card">
<a href="JavaScript:goLibCard();">●図書カード</a>
<script type="text/javascript">alert('must not execute');</script>
</div>
</body>
</html>
""";
        var sjisBytes = Encoding.GetEncoding(932).GetBytes(aozoraXhtml);
        var htmlPath = Path.Combine(_sourceDir, "43015_17432.html");
        File.WriteAllBytes(htmlPath, sjisBytes);

        var preview = NovelImportService.BuildPreview([htmlPath], new NovelImportOptions());

        Assert.Equal("Shift_JIS (CP932)", preview.DetectedEncodingName);
        Assert.Equal(ImportSourceFormat.Html, preview.DetectedFormat);
        Assert.Equal("杜子春", preview.ExtractedTitle);
        Assert.Equal("芥川龍之介", preview.ExtractedAuthor);
        Assert.Equal(2, preview.Episodes.Count);

        Assert.Equal("一", preview.Episodes[0].EpisodeTitle);
        Assert.Contains("｜或《ある》春の日暮です。", preview.Episodes[0].BodyText);
        Assert.Contains("｜唐《とう》の都｜洛陽《らくよう》の西の門の下に、若者がありました。", preview.Episodes[0].BodyText);
        // Verify <br />\n does NOT create spurious blank lines between consecutive paragraphs
        Assert.Contains("｜或《ある》春の日暮です。\n　｜唐《とう》", preview.Episodes[0].BodyText);

        Assert.Equal("二", preview.Episodes[1].EpisodeTitle);
        Assert.Contains("｜杜子春《とししゅん》は目を覚ましました。", preview.Episodes[1].BodyText);

        // Verify colophon, notation notes, card, and script never leak into prose
        foreach (var ep in preview.Episodes)
        {
            Assert.DoesNotContain("底本", ep.BodyText);
            Assert.DoesNotContain("新潮文庫", ep.BodyText);
            Assert.DoesNotContain("表記について", ep.BodyText);
            Assert.DoesNotContain("図書カード", ep.BodyText);
            Assert.DoesNotContain("must not execute", ep.BodyText);
            Assert.DoesNotContain(NovelHtmlImportParser.ChapterSentinelPrefix, ep.BodyText);
            Assert.DoesNotContain(NovelHtmlImportParser.EpisodeSentinelPrefix, ep.BodyText);
        }
    }

    [Fact]
    public void ParseHtml_AozoraChaptersAndGaijiAndGenericHtml5_AndNoSentinelLeakOnSingleEpisode()
    {
        const string htmlWithChapters =
"""
<!DOCTYPE html>
<html lang="ja">
<head>
  <meta charset="utf-8" />
  <meta name="author" content="テスト著者" />
  <title>多層構造テスト</title>
  <style>.hidden { display: none; }</style>
</head>
<body>
  <header><nav>サイトメニュー</nav></header>
  <main>
    <h1>多層構造テスト</h1>
    <h3 class="o-midashi">第一章　旅立ち</h3>
    <h4 class="naka-midashi">第一節　朝の広場</h4>
    <p>少年は<ruby>空<rt>そら</rt></ruby>を見上げ、<img class="gaiji" alt="※(「門＋月」、第3水準1-93-40)" src="gaiji.png" />をくぐった。</p>
    <p>旅の始まりである。</p>
    <h3 class="o-midashi">第二章　迷宮</h3>
    <h4 class="naka-midashi">第一節　地下回廊</h4>
    <p>暗い廊下が続いていた。</p>
  </main>
  <footer>著作権表示フッタ</footer>
</body>
</html>
""";
        var utf8Bytes = Encoding.UTF8.GetBytes(htmlWithChapters);

        // 1. Auto chapter + episode splitting
        var preview = NovelImportService.ParseBytes(utf8Bytes, "multi.html", new NovelImportOptions());
        Assert.Equal(ImportSourceFormat.Html, preview.DetectedFormat);
        Assert.Equal("多層構造テスト", preview.ExtractedTitle);
        Assert.Equal("テスト著者", preview.ExtractedAuthor);
        Assert.Equal(2, preview.Episodes.Count);

        Assert.Equal("第一章　旅立ち", preview.Episodes[0].ChapterTitle);
        Assert.Equal("第一節　朝の広場", preview.Episodes[0].EpisodeTitle);
        Assert.Contains("｜空《そら》", preview.Episodes[0].BodyText);
        Assert.Contains("※(「門＋月」、第3水準1-93-40)", preview.Episodes[0].BodyText);
        Assert.DoesNotContain("サイトメニュー", preview.Episodes[0].BodyText);
        Assert.DoesNotContain("著作権表示フッタ", preview.Episodes[0].BodyText);

        Assert.Equal("第二章　迷宮", preview.Episodes[1].ChapterTitle);
        Assert.Equal("第一節　地下回廊", preview.Episodes[1].EpisodeTitle);

        // 2. SingleEpisodeNoSplit must NEVER leak internal sentinel prefixes
        var single = NovelImportService.ParseBytes(
            utf8Bytes,
            "multi.html",
            new NovelImportOptions { SplitMode = ImportSplitMode.SingleEpisodeNoSplit });
        Assert.Single(single.Episodes);
        Assert.DoesNotContain(NovelHtmlImportParser.ChapterSentinelPrefix, single.Episodes[0].BodyText);
        Assert.DoesNotContain(NovelHtmlImportParser.EpisodeSentinelPrefix, single.Episodes[0].BodyText);
        Assert.Contains("第一章　旅立ち", single.Episodes[0].BodyText);
    }

    [Fact]
    public async Task FetchUrlStaticAsync_ValidatesSchemesAndParsesShiftJisHtmlStatically()
    {
        // Reject non-HTTP(S) schemes strictly
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => NovelHtmlImportParser.FetchUrlStaticAsync("file:///C:/Windows/win.ini"));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => NovelHtmlImportParser.FetchUrlStaticAsync("javascript:alert(1)"));
        await Assert.ThrowsAsync<ArgumentException>(
            () => NovelHtmlImportParser.FetchUrlStaticAsync("   "));

        const string remoteHtml =
"""
<?xml version="1.0" encoding="Shift_JIS"?>
<html xmlns="http://www.w3.org/1999/xhtml">
<head><meta http-equiv="Content-Type" content="text/html;charset=Shift_JIS" /></head>
<body>
<div class="metadata"><h1 class="title">銀河鉄道の夜</h1><h2 class="author">宮沢賢治</h2></div>
<div class="main_text">
<h4 class="naka-midashi">一、午後の授業</h4>
　<ruby><rb>銀河</rb><rp>（</rp><rt>ぎんが</rt><rp>）</rp></ruby>のお祭りです。<br />
</div>
<div class="bibliographical_information">底本：テスト底本</div>
</body>
</html>
""";
        var payload = Encoding.GetEncoding(932).GetBytes(remoteHtml);
        using var stubClient = new HttpClient(new StubHttpMessageHandler(_ =>
        {
            var resp = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(payload)
            };
            resp.Content.Headers.ContentType = new MediaTypeHeaderValue("text/html") { CharSet = "Shift_JIS" };
            return resp;
        }));

        var fetched = await NovelHtmlImportParser.FetchUrlStaticAsync(
            "https://example.test/cards/000081/files/456_15050.html",
            httpClientOverride: stubClient);

        Assert.Equal("456_15050.html", fetched.SuggestedFileName);
        Assert.Equal("Shift_JIS", fetched.HttpCharset);

        var preview = NovelImportService.ParseBytes(
            fetched.RawBytes,
            fetched.SuggestedFileName,
            new NovelImportOptions(),
            fetched.HttpCharset,
            fetched.FinalUrl);

        Assert.Equal("Shift_JIS (CP932)", preview.DetectedEncodingName);
        Assert.Equal(ImportSourceFormat.Html, preview.DetectedFormat);
        Assert.Equal("銀河鉄道の夜", preview.ExtractedTitle);
        Assert.Equal("宮沢賢治", preview.ExtractedAuthor);
        Assert.Single(preview.Episodes);
        Assert.Equal("一、午後の授業", preview.Episodes[0].EpisodeTitle);
        Assert.Equal("　｜銀河《ぎんが》のお祭りです。", preview.Episodes[0].BodyText);
        Assert.DoesNotContain("底本", preview.Episodes[0].BodyText);
    }

    [Fact]
    public void TryExtractDroppedSource_SupportsMultiFilesBrowserUrlsAndInternetShortcuts()
    {
        // 1. Multi-file drop
        var f1 = Path.Combine(_sourceDir, "ep1.txt");
        var f2 = Path.Combine(_sourceDir, "ep2.html");
        File.WriteAllText(f1, "第一話本文", Encoding.UTF8);
        File.WriteAllText(f2, "<html><body><p>第二話本文</p></body></html>", Encoding.UTF8);

        var fileDropObj = new DataObject();
        fileDropObj.SetData(DataFormats.FileDrop, new[] { f1, f2 });
        Assert.True(NovelImportWindow.TryExtractDroppedSource(fileDropObj, out var files, out var droppedUrl));
        Assert.Null(droppedUrl);
        Assert.Equal(2, files.Count);
        Assert.Equal(f1, files[0]);
        Assert.Equal(f2, files[1]);

        // 2. Windows .url Internet Shortcut file drop
        var shortcutPath = Path.Combine(_sourceDir, "toshishun.url");
        File.WriteAllText(shortcutPath, "[InternetShortcut]\r\nURL=https://www.aozora.gr.jp/cards/000879/files/43015_17432.html\r\n", Encoding.UTF8);
        var shortcutObj = new DataObject();
        shortcutObj.SetData(DataFormats.FileDrop, new[] { shortcutPath });
        Assert.True(NovelImportWindow.TryExtractDroppedSource(shortcutObj, out var scFiles, out var scUrl));
        Assert.Empty(scFiles);
        Assert.Equal("https://www.aozora.gr.jp/cards/000879/files/43015_17432.html", scUrl);

        // 3. Browser UniformResourceLocatorW (UTF-16LE MemoryStream)
        var wideBytes = Encoding.Unicode.GetBytes("https://www.aozora.gr.jp/cards/000879/files/43015_17432.html\0");
        var browserWideObj = new DataObject();
        browserWideObj.SetData("UniformResourceLocatorW", new MemoryStream(wideBytes));
        Assert.True(NovelImportWindow.TryExtractDroppedSource(browserWideObj, out var wFiles, out var wUrl));
        Assert.Empty(wFiles);
        Assert.Equal("https://www.aozora.gr.jp/cards/000879/files/43015_17432.html", wUrl);

        // 4. Browser multi-line UnicodeText (e.g. Firefox URL + Title)
        var firefoxObj = new DataObject();
        firefoxObj.SetData(DataFormats.UnicodeText, "https://www.aozora.gr.jp/cards/000879/files/43015_17432.html\n芥川龍之介 杜子春");
        Assert.True(NovelImportWindow.TryExtractDroppedSource(firefoxObj, out var ffFiles, out var ffUrl));
        Assert.Empty(ffFiles);
        Assert.Equal("https://www.aozora.gr.jp/cards/000879/files/43015_17432.html", ffUrl);

        // 5. Reject non-HTTP schemes and non-URL plain text
        var badSchemeObj = new DataObject();
        badSchemeObj.SetData(DataFormats.UnicodeText, "javascript:alert(1)");
        Assert.False(NovelImportWindow.TryExtractDroppedSource(badSchemeObj, out _, out _));

        var plainTextObj = new DataObject();
        plainTextObj.SetData(DataFormats.UnicodeText, "ただのテキストです");
        Assert.False(NovelImportWindow.TryExtractDroppedSource(plainTextObj, out _, out _));
    }

    [Fact]
    public async Task ZipImport_SupportsLocalAozoraZipMultiEntryZipUrlZipAndRejectsEmptyZip()
    {
        // 1. Single-entry Aozora Bunko Shift_JIS ZIP (like 43015_ruby_17393.zip)
        const string aozoraTxt =
"""
杜子春
芥川龍之介

-------------------------------------------------------
【テキスト中に現れる記号について】
《》：ルビ
-------------------------------------------------------

［＃５字下げ］一［＃「一」は中見出し］

　或《ある》春の日暮です。
　唐《とう》の都洛陽《らくよう》の西の門の下に、若者がありました。

［＃５字下げ］二［＃「二」は中見出し］

　翌朝、杜子春《とししゅん》は目を覚ましました。

底本：「蜘蛛の糸・杜子春」新潮文庫、新潮社
""";
        var aozoraZipPath = Path.Combine(_sourceDir, "43015_ruby_17393.zip");
        using (var zip = ZipFile.Open(aozoraZipPath, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("toshishun.txt");
            using var stream = entry.Open();
            var sjis = Encoding.GetEncoding(932).GetBytes(aozoraTxt);
            stream.Write(sjis, 0, sjis.Length);
        }

        var zipBytesBefore = File.ReadAllBytes(aozoraZipPath);
        var singlePreview = NovelImportService.BuildPreview([aozoraZipPath], new NovelImportOptions());

        Assert.False(singlePreview.IsMultiFileMode);
        Assert.Equal("Shift_JIS (CP932)", singlePreview.DetectedEncodingName);
        Assert.Equal(ImportSourceFormat.AozoraBunko, singlePreview.DetectedFormat);
        Assert.Equal("杜子春", singlePreview.ExtractedTitle);
        Assert.Equal("芥川龍之介", singlePreview.ExtractedAuthor);
        Assert.Equal(2, singlePreview.Episodes.Count);
        Assert.Equal("一", singlePreview.Episodes[0].EpisodeTitle);
        Assert.Contains("或《ある》春の日暮です。", singlePreview.Episodes[0].BodyText);
        Assert.DoesNotContain("底本", singlePreview.Episodes[1].BodyText);
        // Source ZIP must remain completely untouched
        Assert.Equal(zipBytesBefore, File.ReadAllBytes(aozoraZipPath));

        // 2. Direct ZIP URL fetch via FetchUrlStaticAsync + ParseBytes
        using var stubClient = new HttpClient(new StubHttpMessageHandler(_ =>
        {
            var resp = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(zipBytesBefore)
            };
            resp.Content.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
            return resp;
        }));
        var fetchedZip = await NovelHtmlImportParser.FetchUrlStaticAsync(
            "https://www.aozora.gr.jp/cards/000879/files/43015_ruby_17393.zip",
            httpClientOverride: stubClient);
        var urlZipPreview = NovelImportService.ParseBytes(
            fetchedZip.RawBytes,
            fetchedZip.SuggestedFileName,
            new NovelImportOptions(),
            fetchedZip.HttpCharset,
            fetchedZip.FinalUrl);
        Assert.Equal("杜子春", urlZipPreview.ExtractedTitle);
        Assert.Equal("芥川龍之介", urlZipPreview.ExtractedAuthor);
        Assert.Equal(2, urlZipPreview.Episodes.Count);

        // 3. Multi-entry ZIP (natural order + ignores non-text & __MACOSX metadata)
        var multiZipPath = Path.Combine(_sourceDir, "長編アーカイブ.zip");
        using (var zip = ZipFile.Open(multiZipPath, ZipArchiveMode.Create))
        {
            void AddText(string name, string content)
            {
                var e = zip.CreateEntry(name);
                using var s = e.Open();
                var b = Encoding.UTF8.GetBytes(content);
                s.Write(b, 0, b.Length);
            }
            AddText("ep10.txt", "十話目の本文。");
            AddText("ep2.txt", "二話目の本文。");
            AddText("ep1.txt", "一話目の本文。");
            AddText("__MACOSX/._ep1.txt", "macOS junk");
            AddText("cover.png", "not-text");
        }

        var multiPreview = NovelImportService.BuildPreview([multiZipPath], new NovelImportOptions());
        Assert.True(multiPreview.IsMultiFileMode);
        Assert.Equal("長編アーカイブ", multiPreview.ExtractedTitle);
        Assert.Equal(3, multiPreview.Episodes.Count);
        Assert.Equal("ep1.txt", multiPreview.Episodes[0].SourceFileName);
        Assert.Equal("ep2.txt", multiPreview.Episodes[1].SourceFileName);
        Assert.Equal("ep10.txt", multiPreview.Episodes[2].SourceFileName);

        // 4. ZIP with no supported files throws localized error
        var emptyZipPath = Path.Combine(_sourceDir, "images_only.zip");
        using (var zip = ZipFile.Open(emptyZipPath, ZipArchiveMode.Create))
        {
            var e = zip.CreateEntry("photo.jpg");
            using var s = e.Open();
            s.Write([1, 2, 3], 0, 3);
        }
        Assert.Throws<InvalidOperationException>(() =>
            NovelImportService.BuildPreview([emptyZipPath], new NovelImportOptions()));
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var resp = responder(request);
            resp.RequestMessage = request;
            return Task.FromResult(resp);
        }
    }
}
