using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using AINovelGarden.Models;
using AINovelGarden.Services;
using AINovelGarden.ViewModels;
using AINovelGarden.Views;
using Xunit;

namespace AINovelGarden.Tests;

public sealed class StartupOptimizationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"AINovelGardenStartupOptTests_{Guid.NewGuid():N}");

    public StartupOptimizationTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch
        {
            // Ignore cleanup errors
        }
    }

    [Fact]
    public void LazyBodyLoading_SkipsReadingBodyTxt_PreservesCachedWordCount_AndNeverClobbersUnloadedBody()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);

        var ch = new NovelChapter { Order = 0, Title = "第一章" };
        var novel = new NovelProject { Title = "遅延読込テスト作品", Chapters = [ch] };
        repo.SaveNovel(novel, []);

        var ep1 = new NovelEpisode
        {
            NovelId = novel.Id,
            ChapterId = ch.Id,
            EpisodeNumber = 1,
            Title = "第1話",
            BodyText = "　これは第一話の本文です。"
        };
        var ep2 = new NovelEpisode
        {
            NovelId = novel.Id,
            ChapterId = ch.Id,
            EpisodeNumber = 2,
            Title = "第2話",
            BodyText = "　これは第二話のとても大切な原稿本文です。絶対に消えてはいけません。"
        };
        repo.SaveEpisode(novel, ep1);
        repo.SaveEpisode(novel, ep2);

        // Verify CachedWordCount was written into episode.json
        Assert.Equal(NovelExportService.CountReadableChars(ep1.BodyText), ep1.CachedWordCount);
        Assert.Equal(NovelExportService.CountReadableChars(ep2.BodyText), ep2.CachedWordCount);

        // Load in lazy mode (loadBodies: false)
        var lazyEpisodes = repo.LoadEpisodesForNovel(novel, readOnly: false, loadBodies: false);
        Assert.Equal(2, lazyEpisodes.Count);
        Assert.All(lazyEpisodes, ep =>
        {
            Assert.False(ep.IsBodyLoaded);
            Assert.Equal(string.Empty, ep.BodyText);
            Assert.True(ep.CachedWordCount > 0);
        });

        // ViewModel displays cached word count without loading body.txt
        var ep2Vm = new EpisodeItemViewModel(lazyEpisodes[1], ch.DisplayTitle);
        Assert.Equal(NovelExportService.CountReadableChars(ep2.BodyText), ep2Vm.WordCount);
        Assert.EndsWith("字", ep2Vm.WordCountText);

        // Saving metadata of an unloaded episode must NOT overwrite body.txt with empty string
        lazyEpisodes[1].Title = "第2話（改題）";
        repo.SaveEpisode(novel, lazyEpisodes[1]);
        var rawBodyOnDisk = File.ReadAllText(
            Path.Combine(paths.GetEpisodeDirectory(novel.FolderName, lazyEpisodes[1].FolderName), "body.txt"),
            Encoding.UTF8);
        Assert.Equal(ep2.BodyText, rawBodyOnDisk);

        // On-demand load populates BodyText and sets IsBodyLoaded = true
        repo.EnsureEpisodeBodyLoaded(novel, lazyEpisodes[1]);
        Assert.True(lazyEpisodes[1].IsBodyLoaded);
        Assert.Equal(ep2.BodyText, lazyEpisodes[1].BodyText);
    }

    [Fact]
    public void LazyBodyLoading_Legacy010EpisodeJsonWithoutCachedWordCount_LoadsCleanly()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);

        var ch = new NovelChapter { Order = 0, Title = "第一章" };
        var novel = new NovelProject { Title = "旧データ互換テスト", Chapters = [ch] };
        repo.SaveNovel(novel, []);

        var ep = new NovelEpisode
        {
            NovelId = novel.Id,
            ChapterId = ch.Id,
            EpisodeNumber = 1,
            Title = "旧形式エピソード",
            BodyText = "　0.1.0で書かれた本文データ。"
        };
        repo.SaveEpisode(novel, ep);

        // Strip CachedWordCount from episode.json to simulate a 0.1.0 file
        var epDir = paths.GetEpisodeDirectory(novel.FolderName, ep.FolderName);
        var metaPath = Path.Combine(epDir, "episode.json");
        var legacyJson = File.ReadAllText(metaPath, Encoding.UTF8);
        using var doc = JsonDocument.Parse(legacyJson);
        var stripped = new Dictionary<string, JsonElement>();
        foreach (var prop in doc.RootElement.EnumerateObject())
        {
            if (!string.Equals(prop.Name, nameof(NovelEpisode.CachedWordCount), StringComparison.OrdinalIgnoreCase))
            {
                stripped[prop.Name] = prop.Value;
            }
        }
        File.WriteAllText(metaPath, JsonSerializer.Serialize(stripped), Encoding.UTF8);

        var loaded = repo.LoadEpisodesForNovel(novel, readOnly: false, loadBodies: false);
        Assert.Single(loaded);
        Assert.False(loaded[0].IsBodyLoaded);
        Assert.Null(loaded[0].CachedWordCount);

        var vm = new EpisodeItemViewModel(loaded[0], ch.DisplayTitle);
        Assert.Equal("—", vm.WordCountText);

        // Opening the episode loads body.txt and computes CachedWordCount
        repo.EnsureEpisodeBodyLoaded(novel, loaded[0]);
        vm.NotifyChanged();
        Assert.True(loaded[0].IsBodyLoaded);
        Assert.Equal("　0.1.0で書かれた本文データ。", loaded[0].BodyText);
        Assert.Equal(NovelExportService.CountReadableChars("　0.1.0で書かれた本文データ。"), vm.WordCount);
        Assert.EndsWith("字", vm.WordCountText);
    }

    [Fact]
    public async Task MainViewModel_DeferWorkspaceLoad_LoadsAsynchronouslyWithLazyEpisodeBodies()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);

        var ch = new NovelChapter { Order = 0, Title = "第一章" };
        var novel = new NovelProject { Title = "非同期ロード作品", Chapters = [ch] };
        repo.SaveNovel(novel, []);

        var ep1 = new NovelEpisode { NovelId = novel.Id, ChapterId = ch.Id, EpisodeNumber = 1, Title = "第一話", BodyText = "　第一話の本文。" };
        var ep2 = new NovelEpisode { NovelId = novel.Id, ChapterId = ch.Id, EpisodeNumber = 2, Title = "第二話", BodyText = "　第二話の本文。" };
        repo.SaveEpisode(novel, ep1);
        repo.SaveEpisode(novel, ep2);

        var settings = repo.LoadSettings();
        var vm = new MainViewModel(paths, preloadedSettings: settings, deferWorkspaceLoad: true);

        // Before LoadWorkspaceAsync: no disk scan of novels/episodes has occurred
        Assert.False(vm.IsWorkspaceLoaded);
        Assert.Empty(vm.Novels);
        Assert.Null(vm.SelectedNovel);

        await vm.LoadWorkspaceAsync();

        Assert.True(vm.IsWorkspaceLoaded);
        Assert.Single(vm.Novels);
        Assert.Equal("非同期ロード作品", vm.SelectedNovel?.DisplayTitle);
        Assert.Equal(2, vm.CurrentEpisodes.Count);

        // First episode is selected and body loaded; second episode stays unloaded until selected
        Assert.True(vm.CurrentEpisodes[0].Model.IsBodyLoaded);
        Assert.Equal("　第一話の本文。", vm.EpisodeBodyText);
        Assert.False(vm.CurrentEpisodes[1].Model.IsBodyLoaded);
        Assert.Equal(NovelExportService.CountReadableChars("　第二話の本文。"), vm.CurrentEpisodes[1].WordCount);

        // Selecting episode 2 lazily loads its body.txt on demand
        vm.SelectedEpisode = vm.CurrentEpisodes[1];
        Assert.True(vm.CurrentEpisodes[1].Model.IsBodyLoaded);
        Assert.Equal("　第二話の本文。", vm.EpisodeBodyText);
    }

    [Fact]
    public async Task MainViewModel_FullNovelExport_LoadsUnloadedEpisodeBodiesAutomatically()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);

        var ch = new NovelChapter { Order = 0, Title = "第一章" };
        var novel = new NovelProject { Title = "全話出力テスト", Chapters = [ch] };
        repo.SaveNovel(novel, []);

        var ep1 = new NovelEpisode { NovelId = novel.Id, ChapterId = ch.Id, EpisodeNumber = 1, Title = "第一話", BodyText = "　一話のテキスト。" };
        var ep2 = new NovelEpisode { NovelId = novel.Id, ChapterId = ch.Id, EpisodeNumber = 2, Title = "第二話", BodyText = "　二話のユニークな文章。" };
        repo.SaveEpisode(novel, ep1);
        repo.SaveEpisode(novel, ep2);

        var vm = new MainViewModel(paths, deferWorkspaceLoad: true);
        await vm.LoadWorkspaceAsync();

        // Confirm ep2 is still unloaded before export
        Assert.False(vm.CurrentEpisodes[1].Model.IsBodyLoaded);

        vm.ExportFullNovel = true;
        vm.ExportPlainTextCommand.Execute(null);

        Assert.True(vm.CurrentEpisodes[1].Model.IsBodyLoaded);
        Assert.False(string.IsNullOrWhiteSpace(vm.LastExportDirectory));
        var exportedFiles = Directory.GetFiles(vm.LastExportDirectory, "*.txt");
        Assert.Single(exportedFiles);
        var content = File.ReadAllText(exportedFiles[0], Encoding.UTF8);
        Assert.Contains("一話のテキスト。", content);
        Assert.Contains("二話のユニークな文章。", content);
    }

    [Fact]
    public void AppJsonContext_RoundTripsAllStartupCriticalTypes()
    {
        var settings = new AppSettings
        {
            ThemeMode = AppThemeMode.Dark,
            BodyFontFamily = NovelFontFamilyKind.Gothic,
            EditorFontSize = 18.5,
            ExportIndentMode = ExportIndentMode.Vertical
        };
        var settingsJson = JsonSerializer.Serialize(settings, AppJsonContext.Pretty.AppSettings);
        var settingsBack = JsonSerializer.Deserialize(settingsJson, AppJsonContext.Pretty.AppSettings);
        Assert.NotNull(settingsBack);
        Assert.Equal(AppThemeMode.Dark, settingsBack!.ThemeMode);
        Assert.Equal(NovelFontFamilyKind.Gothic, settingsBack.BodyFontFamily);
        Assert.Equal(18.5, settingsBack.EditorFontSize);
        Assert.Equal(ExportIndentMode.Vertical, settingsBack.ExportIndentMode);

        var secrets = new Dictionary<string, string> { ["k1"] = "v1", ["k2"] = "日本語値" };
        var secretsJson = JsonSerializer.Serialize(secrets, AppJsonContext.Compact.DictionaryStringString);
        var secretsBack = JsonSerializer.Deserialize(secretsJson, AppJsonContext.Compact.DictionaryStringString);
        Assert.Equal(secrets, secretsBack);
    }

    [Fact]
    public void MainWindow_LazyViews_DefersHiddenTabCreationAndCachesInstances()
    {
        Exception? threadError = null;
        var thread = new Thread(() =>
        {
            try
            {
                if (Application.Current is null)
                {
                    var app = new App();
                    app.InitializeComponent();
                }

                var paths = new PortablePathService(_root);
                var settings = new WorkspaceRepository(paths).LoadSettings();
                ThemeService.ApplyTheme(settings.ThemeMode);

                // Calling ApplyTheme again with same mode should skip replacing the active dictionary
                var beforeDict = Application.Current!.Resources.MergedDictionaries
                    .FirstOrDefault(d => d.Source?.OriginalString.EndsWith("Colors.xaml", StringComparison.OrdinalIgnoreCase) == true);
                ThemeService.ApplyTheme(settings.ThemeMode);
                var afterDict = Application.Current.Resources.MergedDictionaries
                    .FirstOrDefault(d => d.Source?.OriginalString.EndsWith("Colors.xaml", StringComparison.OrdinalIgnoreCase) == true);
                Assert.Same(beforeDict, afterDict);

                var window = new MainWindow(paths, settings);
                try
                {
                    // On startup, all 5 non-initial tabs must remain uninstantiated
                    Assert.Null(window.BibleHost.Content);
                    Assert.Null(window.IllustrationsHost.Content);
                    Assert.Null(window.PreviewHost.Content);
                    Assert.Null(window.AssetsHost.Content);
                    Assert.Null(window.SettingsHost.Content);

                    var vm = (MainViewModel)window.DataContext;

                    // Visit Bible tab -> lazily creates StoryBibleView and caches it
                    vm.ActiveTab = "Bible";
                    var bibleView = Assert.IsType<StoryBibleView>(window.BibleHost.Content);
                    Assert.Null(window.PreviewHost.Content);

                    vm.ActiveTab = "Writing";
                    vm.ActiveTab = "Bible";
                    Assert.Same(bibleView, window.BibleHost.Content);

                    // Visit remaining tabs
                    vm.ActiveTab = "Illustrations";
                    var illView = Assert.IsType<IllustrationsView>(window.IllustrationsHost.Content);
                    Assert.NotNull(illView);

                    vm.ActiveTab = "Assets";
                    var assetsView = Assert.IsType<ReferenceAssetsView>(window.AssetsHost.Content);
                    Assert.NotNull(assetsView);

                    vm.ActiveTab = "Settings";
                    var settingsView = Assert.IsType<SettingsView>(window.SettingsHost.Content);
                    Assert.NotNull(settingsView);

                    vm.ActiveTab = "Preview";
                    var previewView = Assert.IsType<PreviewExportView>(window.PreviewHost.Content);
                    vm.ActiveTab = "Writing";
                    vm.ActiveTab = "Preview";
                    Assert.Same(previewView, window.PreviewHost.Content);
                }
                finally
                {
                    window.Close();
                }
            }
            catch (Exception ex)
            {
                threadError = ex;
            }
            finally
            {
                System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "STA UI test timed out.");
        if (threadError is not null)
        {
            throw threadError;
        }
    }
}
