using System.IO;
using System.Text;
using AINovelGarden.Models;
using AINovelGarden.Services;
using AINovelGarden.ViewModels;
using Xunit;

namespace AINovelGarden.Tests;

public sealed class ParagraphIndentTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"AINovelGardenIndentTests_{Guid.NewGuid():N}");

    public ParagraphIndentTests()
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

    [Theory]
    [InlineData("朝の霧が晴れた。", true, false, "　朝の霧が晴れた。")]
    [InlineData("　朝の霧が晴れた。", true, false, "　朝の霧が晴れた。")] // No double indent
    [InlineData("「おはよう」", true, false, "「おはよう」")]
    [InlineData("　「おはよう」", true, false, "「おはよう」")]
    [InlineData("「おはよう」", true, true, "　「おはよう」")]
    [InlineData("　「おはよう」", true, true, "　「おはよう」")] // No double indent
    [InlineData("　朝の霧が晴れた。", false, false, "朝の霧が晴れた。")]
    [InlineData("「おはよう」", false, true, "「おはよう」")] // Dialogue indent off when paragraph indent is off
    [InlineData("　　特別な字下げ", true, false, "　　特別な字下げ")] // Intentional deep indent preserved
    [InlineData("", true, true, "")] // Blank line excluded
    [InlineData("   ", true, true, "")] // Whitespace line excluded
    [InlineData("＊　＊　＊", true, true, "＊　＊　＊")] // Scene break excluded
    [InlineData("［＃中見出し］見出し［＃中見出し終わり］", true, true, "［＃中見出し］見出し［＃中見出し終わり］")] // Heading excluded
    [InlineData("［＃挿絵（images/a.png）入る］", true, true, "［＃挿絵（images/a.png）入る］")] // Illustration excluded
    [InlineData("［＃キャプション］説明［＃キャプション終わり］", true, true, "［＃キャプション］説明［＃キャプション終わり］")] // Caption excluded
    [InlineData("［挿絵：説明文］", true, true, "［挿絵：説明文］")] // Plain text illustration note excluded
    public void FormatParagraphForTextOutput_HandlesAllCasesWithoutDoubleIndent(
        string rawLine,
        bool indentFirstChar,
        bool indentDialogue,
        string expected)
    {
        var actual = NovelExportService.FormatParagraphForTextOutput(rawLine, indentFirstChar, indentDialogue);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void HorizontalAndVerticalIndentSettings_PersistIndependently_FireLivePreview_AndNeverModifyManuscript()
    {
        var paths = new PortablePathService(_root);
        var vm = new MainViewModel(paths);

        const string originalManuscript = "朝の霧が石畳を濡らしていた。\n　既に字下げされた地の文。\n「こんにちは」\n　「字下げ済みの会話」";
        vm.EpisodeBodyText = originalManuscript;
        vm.SaveCurrentEpisode(showStatus: false);

        var bodyFilePath = Path.Combine(
            paths.GetEpisodeDirectory(vm.SelectedNovel!.Model.FolderName, vm.SelectedEpisode!.Model.FolderName),
            "body.txt");
        Assert.Equal(originalManuscript, File.ReadAllText(bodyFilePath, Encoding.UTF8));

        PreviewAppearanceState? lastAppearance = null;
        vm.PreviewAppearanceChanged += (_, state) => lastAppearance = state;

        // Configure Horizontal (no indent) independently from Vertical (indent both prose & dialogue)
        vm.HorizontalIndentFirstChar = false;
        vm.HorizontalIndentDialogue = false;
        vm.VerticalIndentFirstChar = true;
        vm.VerticalIndentDialogue = true;

        Assert.NotNull(lastAppearance);
        Assert.False(lastAppearance!.HorizontalIndentFirstChar);
        Assert.False(lastAppearance.HorizontalIndentDialogue);
        Assert.True(lastAppearance.VerticalIndentFirstChar);
        Assert.True(lastAppearance.VerticalIndentDialogue);

        // Manuscript in memory AND on disk must remain 100% unmodified
        Assert.Equal(originalManuscript, vm.EpisodeBodyText);
        Assert.Equal(originalManuscript, File.ReadAllText(bodyFilePath, Encoding.UTF8));

        // Preview HTML reflects both horizontal & vertical flags and strips single leading full-width space for clean CSS text-indent
        vm.RefreshPreview();
        var previewHtml = File.ReadAllText(vm.CurrentPreviewTarget!.PreviewHtmlPath, Encoding.UTF8);
        Assert.Contains("""data-h-indent="0" data-h-dialogue="0" data-v-indent="1" data-v-dialogue="1""", previewHtml);
        Assert.Contains("""<p class="prose">朝の霧が石畳を濡らしていた。</p>""", previewHtml);
        Assert.Contains("""<p class="prose">既に字下げされた地の文。</p>""", previewHtml);
        Assert.Contains("""<p class="dialogue">「こんにちは」</p>""", previewHtml);
        Assert.Contains("""<p class="dialogue">「字下げ済みの会話」</p>""", previewHtml);

        // Reload settings from disk to verify persistence across restarts
        var reloaded = new WorkspaceRepository(paths).LoadSettings();
        Assert.False(reloaded.ParagraphIndent.HorizontalIndentFirstChar);
        Assert.False(reloaded.ParagraphIndent.HorizontalIndentDialogue);
        Assert.True(reloaded.ParagraphIndent.VerticalIndentFirstChar);
        Assert.True(reloaded.ParagraphIndent.VerticalIndentDialogue);
    }

    [Fact]
    public void Export_AppliesIndependentIndentSettingsToAozoraAndPlainText_AndExcludesSpecialBlocks()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);
        var exporter = new NovelExportService(paths);

        var ch = new NovelChapter { Order = 0, Title = "第一章" };
        var novel = new NovelProject { Title = "字下げ試験", Author = "試験著者", Chapters = [ch] };
        repo.SaveNovel(novel, []);

        var slot = new IllustrationSlot
        {
            Id = "ill-ind",
            Title = "夕暮れの窓",
            Caption = "茜色の窓辺",
            Status = IllustrationStatus.Generated,
            SelectedImageRelativePath = "images/ill-ind_v1.png"
        };
        var ep = new NovelEpisode
        {
            NovelId = novel.Id,
            ChapterId = ch.Id,
            EpisodeNumber = 1,
            Title = "窓辺",
            BodyText = "## 小節見出し\n\n未字下げの地の文。\n　既字下げの地の文。\n「会話文です」\n\n{{ILLUSTRATION:ill-ind}}\n\n---",
            Illustrations = [slot]
        };
        repo.SaveEpisode(novel, ep);
        var imgDir = paths.GetEpisodeImagesDirectory(novel.FolderName, ep.FolderName);
        File.WriteAllBytes(Path.Combine(imgDir, "ill-ind_v1.png"), [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R', 0, 0, 0, 100, 0, 0, 0, 50]);

        var indentSettings = new ParagraphIndentSettings
        {
            HorizontalIndentFirstChar = false,
            HorizontalIndentDialogue = false,
            VerticalIndentFirstChar = true,
            VerticalIndentDialogue = true
        };

        // AutoByFormat: Aozora uses Vertical (indent=true, dialogue=true); PlainText uses Horizontal (indent=false)
        var aozoraRes = exporter.Export(novel, [ep], ExportFormatKind.AozoraBunkoWithImages, false, indentSettings: indentSettings, exportIndentMode: ExportIndentMode.AutoByFormat);
        var aozoraText = File.ReadAllText(aozoraRes.MainFilePath, Encoding.UTF8);
        Assert.Contains("［＃中見出し］小節見出し［＃中見出し終わり］", aozoraText);
        Assert.Contains("\r\n　未字下げの地の文。\r\n", aozoraText);
        Assert.Contains("\r\n　既字下げの地の文。\r\n", aozoraText);
        Assert.DoesNotContain("　　既字下げの地の文。", aozoraText);
        Assert.Contains("\r\n　「会話文です」\r\n", aozoraText);
        Assert.Contains("\r\n［＃夕暮れの窓（images/ill-ind_v1.png、横100×縦50）入る］\r\n", aozoraText);
        Assert.Contains("\r\n［＃キャプション］茜色の窓辺［＃キャプション終わり］\r\n", aozoraText);
        Assert.Contains("\r\n［＃区切り線］\r\n", aozoraText);

        var plainRes = exporter.Export(novel, [ep], ExportFormatKind.PlainTextUtf8, false, indentSettings: indentSettings, exportIndentMode: ExportIndentMode.AutoByFormat);
        var plainText = File.ReadAllText(plainRes.MainFilePath, Encoding.UTF8);
        Assert.Contains("\r\n小節見出し\r\n", plainText);
        Assert.Contains("\r\n未字下げの地の文。\r\n", plainText);
        Assert.Contains("\r\n既字下げの地の文。\r\n", plainText);
        Assert.DoesNotContain("\r\n　既字下げの地の文。\r\n", plainText);
        Assert.Contains("\r\n「会話文です」\r\n", plainText);
        Assert.Contains("\r\n［挿絵：茜色の窓辺］\r\n", plainText);

        // PreserveOriginal keeps exact original spacing
        var preserveRes = exporter.Export(novel, [ep], ExportFormatKind.PlainTextUtf8, false, indentSettings: indentSettings, exportIndentMode: ExportIndentMode.PreserveOriginal);
        var preserveText = File.ReadAllText(preserveRes.MainFilePath, Encoding.UTF8);
        Assert.Contains("\r\n未字下げの地の文。\r\n", preserveText);
        Assert.Contains("\r\n　既字下げの地の文。\r\n", preserveText);
    }
}
