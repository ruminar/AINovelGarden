using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using AINovelGarden.Models;
using AINovelGarden.Services;
using AINovelGarden.Update;
using AINovelGarden.ViewModels;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace AINovelGarden.Tests;

public sealed partial class LocalizationTests : IDisposable
{
    private static readonly string[] ExpectedLanguages =
    [
        "ja", "en", "zh-CN", "zh-TW", "ko", "de", "fr", "es", "pt-BR", "ru"
    ];

    private readonly string _root;

    public LocalizationTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "AINovelGarden_LocTests_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(_root);
        LocalizationService.Instance.ApplyLanguage(LocalizationService.SystemSettingValue);
        UpdateLocalization.SetLanguage(UpdateLocalization.SystemSettingValue);
    }

    public void Dispose()
    {
        LocalizationService.Instance.ApplyLanguage(LocalizationService.SystemSettingValue);
        UpdateLocalization.SetLanguage(UpdateLocalization.SystemSettingValue);
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch
        {
            // Ignore temp cleanup errors
        }
    }

    [Fact]
    public void SupportedLanguages_MatchSpecification_AndHaveNativeDisplayNames()
    {
        var codes = LocalizationService.SupportedLanguages.Select(l => l.Code).ToArray();
        Assert.Equal(ExpectedLanguages, codes);

        Assert.Equal("日本語", LocalizationService.GetNativeName("ja"));
        Assert.Equal("English", LocalizationService.GetNativeName("en"));
        Assert.Equal("简体中文", LocalizationService.GetNativeName("zh-CN"));
        Assert.Equal("繁體中文", LocalizationService.GetNativeName("zh-TW"));
        Assert.Equal("한국어", LocalizationService.GetNativeName("ko"));
        Assert.Equal("Deutsch", LocalizationService.GetNativeName("de"));
        Assert.Equal("Français", LocalizationService.GetNativeName("fr"));
        Assert.Equal("Español", LocalizationService.GetNativeName("es"));
        Assert.Equal("Português (Brasil)", LocalizationService.GetNativeName("pt-BR"));
        Assert.Equal("Русский", LocalizationService.GetNativeName("ru"));
    }

    [Theory]
    [InlineData("AINovelGarden.Localization.ui.", true)]
    [InlineData("AINovelGarden.Localization.prompts.", false)]
    public void AppResources_AllTenLanguages_HaveZeroMissingKeys_ZeroEmptyValues_AndMatchingPlaceholders(
        string resourcePrefix, bool isStandardDotNetFormat)
    {
        var assembly = typeof(LocalizationService).Assembly;
        AssertResourceSetCompleteness(assembly, resourcePrefix, isStandardDotNetFormat);
    }

    [Fact]
    public void UpdateResources_AllTenLanguages_HaveZeroMissingKeys_ZeroEmptyValues_AndMatchingPlaceholders()
    {
        var assembly = typeof(UpdateLocalization).Assembly;
        AssertResourceSetCompleteness(assembly, "AINovelGarden.Update.Localization.", isStandardDotNetFormat: true);
    }

    [Theory]
    [InlineData("system", "ja-JP", "ja")]
    [InlineData("system", "en-US", "en")]
    [InlineData("system", "en-GB", "en")]
    [InlineData("system", "zh-CN", "zh-CN")]
    [InlineData("system", "zh-Hans-SG", "zh-CN")]
    [InlineData("system", "zh-TW", "zh-TW")]
    [InlineData("system", "zh-Hant-HK", "zh-TW")]
    [InlineData("system", "zh-MO", "zh-TW")]
    [InlineData("system", "ko-KR", "ko")]
    [InlineData("system", "de-DE", "de")]
    [InlineData("system", "fr-FR", "fr")]
    [InlineData("system", "fr-CA", "fr")]
    [InlineData("system", "es-ES", "es")]
    [InlineData("system", "es-MX", "es")]
    [InlineData("system", "pt-BR", "pt-BR")]
    [InlineData("system", "pt-PT", "pt-BR")]
    [InlineData("system", "ru-RU", "ru")]
    [InlineData("system", "it-IT", "en")]
    [InlineData("system", "ar-SA", "en")]
    [InlineData("system", "sv-SE", "en")]
    [InlineData("de", "ja-JP", "de")]
    [InlineData("zh-TW", "en-US", "zh-TW")]
    [InlineData("pt-BR", "ja-JP", "pt-BR")]
    [InlineData("unknown-lang", "ja-JP", "en")]
    [InlineData("", "ko-KR", "ko")]
    public void ResolveLanguageCode_HandlesSystemCulturesExplicitCodesAndEnglishFallback(
        string setting, string osCultureName, string expectedCode)
    {
        var culture = CultureInfo.GetCultureInfo(osCultureName);
        Assert.Equal(expectedCode, LocalizationService.ResolveLanguageCode(setting, culture));
        Assert.Equal(expectedCode, UpdateLocalization.ResolveLanguageCode(setting, culture));
    }

    [Fact]
    public void LazyLoading_LoadsOnlyActiveAndEnglishUi_AndDefersPromptsUntilFirstUse()
    {
        var loc = LocalizationService.Instance;
        loc.ResetCachesForTest("de");

        var loadedUi = loc.LoadedUiLanguageCodes.OrderBy(x => x, StringComparer.Ordinal).ToArray();
        Assert.Equal(["de", "en"], loadedUi);
        Assert.Empty(loc.LoadedPromptLanguageCodes);

        // First prompt lookup loads only en + active language ("de")
        var promptText = loc.GetPrompt("Continue.DefaultGuidance");
        Assert.False(string.IsNullOrWhiteSpace(promptText));

        var loadedPrompts = loc.LoadedPromptLanguageCodes.OrderBy(x => x, StringComparer.Ordinal).ToArray();
        Assert.Equal(["de", "en"], loadedPrompts);
    }

    [Fact]
    public void FormatPrompt_PreservesLiteralJsonBracesAndDoesNotDoubleSubstituteUserText()
    {
        LocalizationService.Instance.ApplyLanguage("en");
        var userInputWithBraces = "Hero says { \"key\": \"{0}\" } and keeps {{ILLUSTRATION:slot_1}} intact.";
        var formatted = LocalizationService.Instance.FormatPrompt("Revise.Partial", "Bible", "Full body", userInputWithBraces, "Fix pacing");

        Assert.Contains(userInputWithBraces, formatted);
        Assert.Contains("\"revisedText\"", formatted);
        Assert.Contains("{{ILLUSTRATION:...}}", formatted);
    }

    [Fact]
    public void SettingsPersistence_SavesAndRestoresUiLanguage_AndDefaultsLegacySettingsToSystem()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);

        // Fresh default is "system"
        var initial = repo.LoadSettings();
        Assert.Equal("system", initial.UiLanguage);

        // Save explicit language and reload
        initial.UiLanguage = "fr";
        repo.SaveSettings(initial);
        var reloaded = repo.LoadSettings();
        Assert.Equal("fr", reloaded.UiLanguage);

        // UpdateLocalization reads persisted UiLanguage from portable installation root
        UpdateLocalization.InitializeFromInstallationRoot(_root);
        Assert.Equal("fr", UpdateLocalization.CurrentLanguageCode);

        // Legacy settings.json without uiLanguage property still defaults cleanly to "system"
        File.WriteAllText(paths.SettingsFilePath, """{ "themeMode": "Dark", "editorFontSize": 15 }""");
        var legacy = repo.LoadSettings();
        Assert.Equal("system", legacy.UiLanguage);
        Assert.Equal(AppThemeMode.Dark, legacy.ThemeMode);
    }

    [Fact]
    public void MainViewModel_LiveLanguageSwitch_ConfirmCancelAndPreserveUserData()
    {
        LocalizationService.Instance.ApplyLanguage("ja");
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);
        var vm = new MainViewModel(paths);

        var originalNovelTitle = vm.SelectedNovel!.Model.Title;
        var originalBody = "これは日本語で書かれた既存の小説本文です。\n「絶対に翻訳・変更されないこと」";
        vm.EpisodeBodyText = originalBody;
        vm.SaveCurrentEpisode(showStatus: false);

        // 1. Confirmation returns false -> language stays unchanged
        var confirmCalls = 0;
        vm.ConfirmLanguageChangeHandler = (_, _) =>
        {
            confirmCalls++;
            return false;
        };

        vm.SelectedUiLanguage = "en";
        Assert.Equal(1, confirmCalls);
        Assert.Equal("system", vm.SelectedUiLanguage);
        Assert.Equal("ja", LocalizationService.Instance.CurrentLanguageCode);

        // 2. Confirmation returns true -> live switch without restart, options updated in-place, user data untouched
        string? languageChangedEventCode = null;
        LocalizationService.Instance.LanguageChanged += OnChanged;
        try
        {
            vm.ConfirmLanguageChangeHandler = (_, _) => true;
            vm.SelectedUiLanguage = "en";

            Assert.Equal("en", languageChangedEventCode);
            Assert.Equal("en", vm.SelectedUiLanguage);
            Assert.Equal("en", LocalizationService.Instance.CurrentLanguageCode);
            Assert.Equal("en", repo.LoadSettings().UiLanguage);

            // Option labels updated in-place
            Assert.Contains("Light", vm.ThemeModeOptions.First(o => o.Mode == AppThemeMode.Light).DisplayName);
            Assert.Contains("Drafting", vm.EpisodeStatusOptions.First(o => o.Value == EpisodeStatus.Drafting).DisplayName);

            // Existing user data is NOT modified or translated
            Assert.Equal(originalNovelTitle, vm.SelectedNovel.Model.Title);
            Assert.Equal(originalBody, vm.EpisodeBodyText);
            var diskBody = File.ReadAllText(Path.Combine(paths.GetEpisodeDirectory(vm.SelectedNovel.Model.FolderName, vm.SelectedEpisode!.Model.FolderName), "body.txt"));
            Assert.Equal(originalBody, diskBody);
        }
        finally
        {
            LocalizationService.Instance.LanguageChanged -= OnChanged;
        }

        void OnChanged(object? _, string code) => languageChangedEventCode = code;
    }

    [Fact]
    public void MainViewModel_BlocksLanguageChange_WhileAiIsBusy()
    {
        LocalizationService.Instance.ApplyLanguage("ja");
        var paths = new PortablePathService(_root);
        var vm = new MainViewModel(paths);
        vm.ConfirmLanguageChangeHandler = (_, _) => true;

        vm.IsBusy = true;
        Assert.False(vm.CanChangeUiLanguage);

        vm.SelectedUiLanguage = "en";
        Assert.Equal("system", vm.SelectedUiLanguage);
        Assert.Equal("ja", LocalizationService.Instance.CurrentLanguageCode);

        vm.IsBusy = false;
        Assert.True(vm.CanChangeUiLanguage);
    }

    [Fact]
    public void AiPrompts_SyncWithSelectedLanguage_WhileKeepingJsonKeysEnumsMarkersAndUserDataIntact()
    {
        var novel = new NovelProject
        {
            Title = "星降る時計塔",
            Author = "山田太郎",
            Genre = "ファンタジー",
            Bible = new StoryBible
            {
                WorldSetting = "歯車が空を回す蒸気都市。",
                Characters =
                [
                    new CharacterProfile { Name = "アオイ", Role = "見習い時計師", SpeechStyle = "丁寧語" }
                ]
            }
        };
        var chapter = new NovelChapter { Order = 0, ChapterNumber = 1, Title = "第一章" };
        novel.Chapters.Add(chapter);
        var episode = new NovelEpisode
        {
            EpisodeNumber = 1,
            Title = "歯車の朝",
            OutlineMemo = "アオイが壊れた懐中時計を見つける",
            BodyText = "霧の朝、アオイは古い時計を拾った。\n{{ILLUSTRATION:ill_1}}\n「これは誰のものだろう」"
        };

        // Switch to German and verify all AI prompts use German instructions while keeping Japanese data & English JSON keys intact
        LocalizationService.Instance.ApplyLanguage("de");

        var draftPrompt = NovelAiService.BuildDraftPrompt(new EpisodeDraftRequest
        {
            Novel = novel,
            Chapter = chapter,
            EpisodeNumber = 1,
            EpisodeTitleHint = episode.Title,
            OutlineMemo = episode.OutlineMemo,
            TargetWordCount = 2500
        });
        Assert.Contains("Deutsch", draftPrompt);
        Assert.Contains("星降る時計塔", draftPrompt);
        Assert.Contains("アオイが壊れた懐中時計を見つける", draftPrompt);
        Assert.Contains("\"bodyText\"", draftPrompt);
        Assert.Contains("\"newSettingCandidates\"", draftPrompt);
        Assert.Contains("TimelineEvent", draftPrompt);

        var continuePrompt = NovelAiService.BuildContinuePrompt(new EpisodeContinueRequest
        {
            Novel = novel,
            Episode = episode,
            AdditionalWordCount = 1200
        });
        Assert.Contains("Deutsch", continuePrompt);
        Assert.Contains("{{ILLUSTRATION:ill_1}}", continuePrompt);
        Assert.Contains("\"continuationText\"", continuePrompt);

        var revisePrompt = NovelAiService.BuildRevisionPrompt(new EpisodeRevisionRequest
        {
            Novel = novel,
            Episode = episode,
            RevisionInstruction = "情景を濃くする",
            SelectedExcerpt = null
        });
        Assert.Contains("Deutsch", revisePrompt);
        Assert.Contains("{{ILLUSTRATION:ill_1}}", revisePrompt);
        Assert.Contains("\"revisedText\"", revisePrompt);

        var consultPrompt = NovelAiService.BuildConsultationPrompt(new ConsultationRequest
        {
            Novel = novel,
            CurrentEpisode = episode,
            UserMessage = "次の展開を相談したい"
        });
        Assert.Contains("Deutsch", consultPrompt);
        Assert.Contains("次の展開を相談したい", consultPrompt);
        Assert.Contains("\"suggestedOutlineSnippet\"", consultPrompt);

        var analyzePrompt = NovelAiService.BuildAnalysisPrompt(novel, episode);
        Assert.Contains("Deutsch", analyzePrompt);
        Assert.Contains("\"candidates\"", analyzePrompt);
        Assert.Contains("Foreshadowing", analyzePrompt);

        var consistencyPrompt = NovelAiService.BuildConsistencyCheckPrompt(novel, [episode]);
        Assert.Contains("Deutsch", consistencyPrompt);
        Assert.Contains("\"issues\"", consistencyPrompt);
        Assert.Contains("High | Medium | Low", consistencyPrompt);

        var proposalPrompt = NovelAiService.BuildIllustrationProposalPrompt(novel, episode, []);
        Assert.Contains("Deutsch", proposalPrompt);
        Assert.Contains("\"proposals\"", proposalPrompt);
        Assert.Contains("\"insertAfterLine\"", proposalPrompt);

        var nanoPrompt = NanoBananaImageService.BuildNanoBananaPrompt(
            new IllustrationGenerationRequest
            {
                EpisodeFolderAbsolutePath = _root,
                Slot = new IllustrationSlot { Prompt = "Clocktower at dawn", AspectRatio = "16:9", Status = IllustrationStatus.Approved },
                ArtStyleHint = "Watercolor"
            },
            []);
        Assert.Contains("Clocktower at dawn", nanoPrompt);
        Assert.Contains("16:9", nanoPrompt);

        // Switch to English and verify prompt language actually changes
        LocalizationService.Instance.ApplyLanguage("en");
        var draftPromptEn = NovelAiService.BuildDraftPrompt(new EpisodeDraftRequest
        {
            Novel = novel,
            Chapter = chapter,
            EpisodeNumber = 1,
            EpisodeTitleHint = episode.Title,
            OutlineMemo = episode.OutlineMemo,
            TargetWordCount = 2500
        });
        Assert.Contains("Output language: English", draftPromptEn);
        Assert.NotEqual(draftPrompt, draftPromptEn);
    }

    [Fact]
    public void JapaneseFeatures_AozoraRubyAndIndent_RemainFullyFunctionalInNonJapaneseUiLanguages()
    {
        LocalizationService.Instance.ApplyLanguage("en");

        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);
        var exporter = new NovelExportService(paths);
        var ch = new NovelChapter { Order = 0, Title = "Chapter 1" };
        var novel = new NovelProject { Title = "Ruby Test", Author = "Author", Chapters = [ch] };
        repo.SaveNovel(novel, []);
        var ep = new NovelEpisode
        {
            NovelId = novel.Id,
            ChapterId = ch.Id,
            EpisodeNumber = 1,
            Title = "Episode 1",
            BodyText = "｜蒼穹《そうきゅう》の下を歩く。\n「おはよう」"
        };
        repo.SaveEpisode(novel, ep);

        var indentSettings = new ParagraphIndentSettings
        {
            VerticalIndentFirstChar = true,
            VerticalIndentDialogue = false
        };
        var res = exporter.Export(novel, [ep], ExportFormatKind.AozoraBunkoWithImages, false, indentSettings: indentSettings, exportIndentMode: ExportIndentMode.Vertical);
        var aozora = File.ReadAllText(res.MainFilePath);

        Assert.Contains("　｜蒼穹《そうきゅう》の下を歩く。", aozora);
        Assert.Contains("\n「おはよう」", aozora);
    }

    private static void AssertResourceSetCompleteness(Assembly assembly, string resourcePrefix, bool isStandardDotNetFormat)
    {
        var enDict = LoadEmbeddedDictionary(assembly, resourcePrefix + "en.json");
        Assert.NotEmpty(enDict);

        foreach (var lang in ExpectedLanguages)
        {
            var dict = LoadEmbeddedDictionary(assembly, resourcePrefix + lang + ".json");
            var missing = enDict.Keys.Where(k => !dict.ContainsKey(k)).ToList();
            var extra = dict.Keys.Where(k => !enDict.ContainsKey(k)).ToList();
            var empty = dict.Where(kv => string.IsNullOrWhiteSpace(kv.Value)).Select(kv => kv.Key).ToList();

            Assert.True(missing.Count == 0, $"[{resourcePrefix}{lang}.json] Missing keys: {string.Join(", ", missing)}");
            Assert.True(extra.Count == 0, $"[{resourcePrefix}{lang}.json] Extra keys: {string.Join(", ", extra)}");
            Assert.True(empty.Count == 0, $"[{resourcePrefix}{lang}.json] Empty values: {string.Join(", ", empty)}");

            foreach (var (key, enVal) in enDict)
            {
                var locVal = dict[key];
                var enPlaceholders = ExtractPlaceholders(enVal, isStandardDotNetFormat);
                var locPlaceholders = ExtractPlaceholders(locVal, isStandardDotNetFormat);
                Assert.True(
                    enPlaceholders.SequenceEqual(locPlaceholders),
                    $"[{resourcePrefix}{lang}.json] Placeholder mismatch on '{key}': expected [{string.Join(", ", enPlaceholders)}] but got [{string.Join(", ", locPlaceholders)}]");
            }
        }
    }

    private static Dictionary<string, string> LoadEmbeddedDictionary(Assembly assembly, string resourceName)
    {
        using var stream = assembly.GetManifestResourceStream(resourceName);
        Assert.True(stream is not null, $"Embedded resource not found: {resourceName}");
        var dict = JsonSerializer.Deserialize<Dictionary<string, string>>(stream!);
        Assert.NotNull(dict);
        return dict!;
    }

    private static string[] ExtractPlaceholders(string template, bool isStandardDotNetFormat)
    {
        var regex = isStandardDotNetFormat ? StandardPlaceholderRegex() : PromptPlaceholderRegex();
        return regex.Matches(template)
            .Select(m => m.Value)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToArray();
    }

    [GeneratedRegex(@"\{(\d+)(?::[^}]+)?\}")]
    private static partial Regex StandardPlaceholderRegex();

    [GeneratedRegex(@"(?<!\{)\{(\d+)\}(?!\})")]
    private static partial Regex PromptPlaceholderRegex();
}
