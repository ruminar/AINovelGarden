using System.IO;
using System.Text;
using System.Windows.Input;
using AINovelGarden.Infrastructure;
using AINovelGarden.Models;
using AINovelGarden.Services;
using AINovelGarden.ViewModels;
using Xunit;

namespace AINovelGarden.Tests;

public sealed class UxImprovementsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"AINovelGardenUxTests_{Guid.NewGuid():N}");

    public UxImprovementsTests()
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
    public void BodyFontAndThemeAndFontSizes_PersistAndClampAndKeepExportsUnaffected()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);

        // Older settings without appearance keys should load safe defaults
        File.WriteAllText(paths.SettingsFilePath, """{"SchemaVersion":1,"CheckUpdatesOnStartup":true}""", Encoding.UTF8);
        var defaults = repo.LoadSettings();
        Assert.Equal(NovelFontFamilyKind.Mincho, defaults.BodyFontFamily);
        Assert.Equal(AppThemeMode.System, defaults.ThemeMode);
        Assert.Equal(AppSettings.DefaultEditorFontSize, defaults.EditorFontSize);
        Assert.Equal(AppSettings.DefaultPreviewFontSize, defaults.PreviewFontSize);
        Assert.Equal(AppSettings.DefaultConsultationFontSize, defaults.ConsultationFontSize);

        // Clamp upper and lower bounds
        defaults.EditorFontSize = 999;
        Assert.Equal(AppSettings.MaxEditorFontSize, defaults.EditorFontSize);
        defaults.EditorFontSize = 2;
        Assert.Equal(AppSettings.MinEditorFontSize, defaults.EditorFontSize);

        defaults.PreviewFontSize = 500;
        Assert.Equal(AppSettings.MaxPreviewFontSize, defaults.PreviewFontSize);
        defaults.PreviewFontSize = 1;
        Assert.Equal(AppSettings.MinPreviewFontSize, defaults.PreviewFontSize);

        defaults.ConsultationFontSize = 100;
        Assert.Equal(AppSettings.MaxConsultationFontSize, defaults.ConsultationFontSize);
        defaults.ConsultationFontSize = 3;
        Assert.Equal(AppSettings.MinConsultationFontSize, defaults.ConsultationFontSize);

        // Set explicit values and verify persistence round-trip
        defaults.BodyFontFamily = NovelFontFamilyKind.Gothic;
        defaults.ThemeMode = AppThemeMode.Dark;
        defaults.EditorFontSize = 21;
        defaults.PreviewFontSize = 23;
        defaults.ConsultationFontSize = 16;
        repo.SaveSettings(defaults);

        var reloaded = repo.LoadSettings();
        Assert.Equal(NovelFontFamilyKind.Gothic, reloaded.BodyFontFamily);
        Assert.Equal(AppThemeMode.Dark, reloaded.ThemeMode);
        Assert.Equal(21d, reloaded.EditorFontSize);
        Assert.Equal(23d, reloaded.PreviewFontSize);
        Assert.Equal(16d, reloaded.ConsultationFontSize);

        // Verify preview.html reflects Gothic + Dark + 23px while Export(Html) stays unaffected (neutral Mincho + Light + 17px)
        var ch = new NovelChapter { Order = 0, Title = "第一章" };
        var novel = new NovelProject { Title = "表示テスト作品", Chapters = [ch] };
        repo.SaveNovel(novel, []);
        var ep = new NovelEpisode
        {
            NovelId = novel.Id,
            ChapterId = ch.Id,
            EpisodeNumber = 1,
            Title = "第1話",
            BodyText = "　これはテスト本文です。"
        };
        repo.SaveEpisode(novel, ep);

        var exporter = new NovelExportService(paths);
        var previewPath = exporter.WriteEpisodePreviewHtml(
            novel, ep,
            verticalWriting: false,
            bodyFont: NovelFontFamilyKind.Gothic,
            previewFontSize: 23,
            isDarkTheme: true);
        var previewHtml = File.ReadAllText(previewPath, Encoding.UTF8);
        Assert.Contains("""data-theme="dark""", previewHtml);
        Assert.Contains("Yu Gothic UI", previewHtml);
        Assert.Contains("--font-size: 23px;", previewHtml);
        Assert.Contains("HOST_SYNC = true;", previewHtml);

        var exportedHtmlRes = exporter.Export(novel, [ep], ExportFormatKind.HtmlWithImages, isFullNovel: false);
        var exportedHtml = File.ReadAllText(exportedHtmlRes.MainFilePath, Encoding.UTF8);
        Assert.Contains("""data-theme="light""", exportedHtml);
        Assert.Contains("Yu Mincho", exportedHtml);
        Assert.Contains("--font-size: 17px;", exportedHtml);
        Assert.Contains("HOST_SYNC = false;", exportedHtml);
    }

    [Theory]
    [InlineData(AppThemeMode.Light, true, false)]
    [InlineData(AppThemeMode.Light, false, false)]
    [InlineData(AppThemeMode.Dark, true, true)]
    [InlineData(AppThemeMode.Dark, false, true)]
    [InlineData(AppThemeMode.System, true, true)]
    [InlineData(AppThemeMode.System, false, false)]
    public void ThemeService_ResolvesEffectiveThemeAccurately(AppThemeMode mode, bool systemPrefersDark, bool expectedDark)
    {
        var resolved = ThemeService.ResolveIsDark(mode, () => systemPrefersDark);
        Assert.Equal(expectedDark, resolved);
    }

    [Theory]
    [InlineData(Key.Return, ModifierKeys.Control, false, false, "次の展開を相談したい", true)]
    [InlineData(Key.Return, ModifierKeys.None, false, false, "改行だけしたい", false)]
    [InlineData(Key.Return, ModifierKeys.Shift, false, false, "シフト改行", false)]
    [InlineData(Key.Return, ModifierKeys.Control, true, false, "IME変換中", false)]
    [InlineData(Key.ImeProcessed, ModifierKeys.Control, false, false, "IME処理キー", false)]
    [InlineData(Key.Return, ModifierKeys.Control, false, true, "応答待ち中の重複送信", false)]
    [InlineData(Key.Return, ModifierKeys.Control, false, false, "   ", false)]
    public void ConsultationInputHelper_HandlesCtrlEnterImeAndBusyGuards(
        Key key,
        ModifierKeys modifiers,
        bool isImeComposing,
        bool isBusy,
        string inputText,
        bool expectedShouldSend)
    {
        var actual = ConsultationInputHelper.ShouldSendOnPreviewKeyDown(key, modifiers, isImeComposing, isBusy, inputText);
        Assert.Equal(expectedShouldSend, actual);
    }

    [Fact]
    public void ConsultationInputHelper_SupportsEmptyContinueAndRevisionCommandSelection()
    {
        // Continuation panel allows Ctrl+Enter even with empty guidance (while still blocking IME / busy / standalone Enter)
        Assert.True(ConsultationInputHelper.ShouldSendOnPreviewKeyDown(Key.Return, ModifierKeys.Control, false, false, "", allowEmptyInput: true));
        Assert.False(ConsultationInputHelper.ShouldSendOnPreviewKeyDown(Key.Return, ModifierKeys.None, false, false, "", allowEmptyInput: true));
        Assert.False(ConsultationInputHelper.ShouldSendOnPreviewKeyDown(Key.Return, ModifierKeys.Control, true, false, "", allowEmptyInput: true));
        Assert.False(ConsultationInputHelper.ShouldSendOnPreviewKeyDown(Key.Return, ModifierKeys.Control, false, true, "", allowEmptyInput: true));

        // Revision panel chooses selected-excerpt command when editor selection exists, otherwise whole-episode command
        var selectedCmd = new RelayCommand(() => { }, () => true);
        var wholeCmd = new RelayCommand(() => { }, () => true);
        Assert.Same(selectedCmd, ConsultationInputHelper.ResolveRevisionCommand(true, selectedCmd, wholeCmd));
        Assert.Same(wholeCmd, ConsultationInputHelper.ResolveRevisionCommand(false, selectedCmd, wholeCmd));

        var disabledSelectedCmd = new RelayCommand(() => { }, () => false);
        Assert.Same(wholeCmd, ConsultationInputHelper.ResolveRevisionCommand(true, disabledSelectedCmd, wholeCmd));
    }

    [Fact]
    public async Task MainViewModel_PreventsDuplicateConsultationSendsWhileWaitingForAi()
    {
        var paths = new PortablePathService(_root);
        var fakeAi = new SlowFakeNovelAiService();
        var vm = new MainViewModel(paths, aiService: fakeAi);

        vm.ConsultationInput = "主人公の過去を掘り下げたい";
        var firstSend = vm.SendConsultationAsync();
        await fakeAi.FirstCallStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(vm.IsSendingConsultation);
        Assert.False(vm.CanSendConsultation);
        Assert.False(vm.SendConsultationCommand.CanExecute(null));

        // Attempt a duplicate send while AI is still responding
        vm.ConsultationInput = "重複送信テスト";
        await vm.SendConsultationAsync();

        fakeAi.ReleaseResponse.TrySetResult(true);
        await firstSend;

        Assert.Equal(1, fakeAi.ConsultCallCount);
        Assert.False(vm.IsSendingConsultation);
        Assert.True(vm.CanSendConsultation);
        Assert.Equal(2, vm.ConsultationMessages.Count); // 1 user + 1 assistant
    }

    [Fact]
    public void MainViewModel_FontAndZoomChangesPersistImmediately()
    {
        var paths = new PortablePathService(_root);
        var vm = new MainViewModel(paths);

        vm.BodyFontFamilyKind = NovelFontFamilyKind.Gothic;
        vm.AdjustEditorFontSize(2);
        vm.AdjustConsultationFontSize(3);
        vm.SetPreviewFontSizeFromWebView(22);

        Assert.Contains("Yu Gothic UI", vm.BodyFontFamily.Source);
        Assert.Equal(AppSettings.DefaultEditorFontSize + 2, vm.EditorFontSize);
        Assert.Equal(AppSettings.DefaultConsultationFontSize + 3, vm.ConsultationFontSize);
        Assert.Equal(22d, vm.PreviewFontSize);

        // Reload in fresh repository to confirm persisted values restore on next launch
        var reloaded = new WorkspaceRepository(paths).LoadSettings();
        Assert.Equal(NovelFontFamilyKind.Gothic, reloaded.BodyFontFamily);
        Assert.Equal(AppSettings.DefaultEditorFontSize + 2, reloaded.EditorFontSize);
        Assert.Equal(AppSettings.DefaultConsultationFontSize + 3, reloaded.ConsultationFontSize);
        Assert.Equal(22d, reloaded.PreviewFontSize);
    }

    private sealed class SlowFakeNovelAiService : INovelAiService
    {
        public int ConsultCallCount { get; private set; }
        public TaskCompletionSource<bool> FirstCallStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> ReleaseResponse { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<ConsultationResult> ConsultStoryAsync(ConsultationRequest request, AppSettings settings, CancellationToken ct = default)
        {
            ConsultCallCount++;
            FirstCallStarted.TrySetResult(true);
            await ReleaseResponse.Task.WaitAsync(ct);
            return new ConsultationResult { Reply = "素晴らしい展開案ですね！", SuggestedOutlineSnippet = "・過去の秘密を明かす" };
        }

        public Task<EpisodeDraftResult> DraftEpisodeAsync(EpisodeDraftRequest request, AppSettings settings, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<EpisodeContinueResult> ContinueEpisodeAsync(EpisodeContinueRequest request, AppSettings settings, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<EpisodeRevisionResult> ReviseEpisodeAsync(EpisodeRevisionRequest request, AppSettings settings, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<EpisodeAnalysisResult> AnalyzeEpisodeAndExtractSettingsAsync(NovelProject novel, NovelEpisode episode, AppSettings settings, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<ConsistencyCheckResult> CheckConsistencyAsync(NovelProject novel, IReadOnlyList<NovelEpisode> targetEpisodes, AppSettings settings, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<RedundancyCheckResult> CheckRedundancyAsync(RedundancyCheckRequest request, AppSettings settings, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IllustrationProposalResult> ProposeIllustrationsAsync(NovelProject novel, NovelEpisode episode, IReadOnlyList<ReferenceAsset> availableAssets, AppSettings settings, CancellationToken ct = default) => throw new NotImplementedException();
    }
}
