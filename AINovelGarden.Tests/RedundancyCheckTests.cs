using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using AINovelGarden.Models;
using AINovelGarden.Services;
using AINovelGarden.ViewModels;
using Xunit;

namespace AINovelGarden.Tests;

public sealed class RedundancyCheckTests : IDisposable
{
    private readonly string _root;

    public RedundancyCheckTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "AINovelGarden_RedundancyTests_" + Guid.NewGuid().ToString("N")[..8]);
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
    public void Applier_SingleAndBatch_ModifiesOnlyApprovedSpans_SupportsCrLfAndProtectsBodyAndIllustrations()
    {
        const string body =
            "　彼女は長く美しい銀色の髪を揺らしながら、ゆっくりと静かに歩いていた。\r\n" +
            "　昨日も説明した通り、白銀塔は王都の中央にある巨大な塔である。\r\n" +
            "　{{ILLUSTRATION:ill-001}}大事な場面だ。\r\n" +
            "　彼は深くため息をついた。";

        var s1 = new RedundancySuggestion
        {
            Category = RedundancyCategory.ExcessiveModifier,
            BeforeText = "長く美しい銀色の髪を揺らしながら、ゆっくりと静かに歩いていた。",
            AfterText = "銀髪を揺らして歩いていた。",
            Reason = "修飾語が過剰なため簡潔化"
        };
        var s2 = new RedundancySuggestion
        {
            Category = RedundancyCategory.Exposition,
            BeforeText = "　昨日も説明した通り、白銀塔は王都の中央にある巨大な塔である。",
            AfterText = string.Empty,
            Reason = "前話と重複する設定説明のため削除"
        };
        var unsafeIll = new RedundancySuggestion
        {
            Category = RedundancyCategory.Other,
            BeforeText = "　{{ILLUSTRATION:ill-001}}大事な場面だ。",
            AfterText = "　大事な場面だ。",
            Reason = "挿絵マーカーを誤って削除しようとする不正候補"
        };

        // 1. Rejects when body changed since check
        var staleRes = RedundancyCheckApplier.ApplySingle(body + "追記", body, s1);
        Assert.Equal(RedundancyApplyStatus.BodyModifiedSinceCheck, staleRes.Status);
        Assert.Equal(body + "追記", staleRes.UpdatedBody);

        // 2. Rejects suggestion that strips illustration marker
        var unsafeRes = RedundancyCheckApplier.ApplySingle(body, body, unsafeIll);
        Assert.Equal(RedundancyApplyStatus.UnsafeIllustrationChange, unsafeRes.Status);
        Assert.Equal(body, unsafeRes.UpdatedBody);

        // 3. Batch apply patches s1 & s2 cleanly while skipping unsafeIll and preserving exact unaffected lines
        var batchRes = RedundancyCheckApplier.ApplyBatch(body, body, [s1, s2, unsafeIll]);
        Assert.Equal(RedundancyApplyStatus.Applied, batchRes.Status);
        Assert.Equal(2, batchRes.AppliedCount);
        Assert.Equal(1, batchRes.SkippedCount);
        Assert.Contains(s1.Id, batchRes.AppliedIds);
        Assert.Contains(s2.Id, batchRes.AppliedIds);
        Assert.Contains(unsafeIll.Id, batchRes.SkippedIds);
        Assert.Contains("　彼女は銀髪を揺らして歩いていた。\r\n", batchRes.UpdatedBody);
        Assert.DoesNotContain("昨日も説明した通り", batchRes.UpdatedBody);
        Assert.DoesNotContain("\r\n\r\n", batchRes.UpdatedBody); // standalone deleted line leaves no double blank line
        Assert.Contains("　{{ILLUSTRATION:ill-001}}大事な場面だ。", batchRes.UpdatedBody);
        Assert.Contains("　彼は深くため息をついた。", batchRes.UpdatedBody);
    }

    [Fact]
    public void ParseRedundancyCheckResult_FiltersPreviousEpisodeOnlySnippetsAndValidatesStrictJson()
    {
        const string currentBody = "　アリスは青い瞳を細めた。\n　窓の外には赤い月が浮かんでいた。";
        const string json = """
        {
          "summary": "1件の容姿重複を検出しました。",
          "suggestions": [
            {
              "category": "Appearance",
              "beforeText": "アリスは青い瞳を細めた。",
              "afterText": "アリスは目を細めた。",
              "reason": "前話でも青い瞳を描写済み",
              "referenceNote": "第1話との重複"
            },
            {
              "category": "Scenery",
              "beforeText": "前話にしか存在しない文章である。",
              "afterText": "",
              "reason": "前話のテキストを誤って対象にした候補",
              "referenceNote": "第1話"
            }
          ]
        }
        """;

        var parsed = NovelAiService.ParseRedundancyCheckResult(json, currentBody, strictJson: true);
        Assert.Equal("1件の容姿重複を検出しました。", parsed.Summary);
        var only = Assert.Single(parsed.Suggestions);
        Assert.Equal(RedundancyCategory.Appearance, only.Category);
        Assert.Equal("アリスは青い瞳を細めた。", only.BeforeText);
        Assert.Equal("アリスは目を細めた。", only.AfterText);
        Assert.Equal("第1話との重複", only.ReferenceNote);

        // Strict JSON mode (Ollama) throws cleanly on malformed response
        Assert.Throws<InvalidOperationException>(() =>
            NovelAiService.ParseRedundancyCheckResult("これはJSONではない不正応答", currentBody, strictJson: true));
    }

    [Fact]
    public async Task NovelAiService_CheckRedundancyAsync_WorksWithOllamaAndIncludesRecentPreviousEpisodesAndForeshadowing()
    {
        var paths = new PortablePathService(_root);
        var novel = new NovelProject { Title = "冗長チェック試験" };
        novel.Bible.Foreshadowings.Add(new ForeshadowingEntry
        {
            Title = "割れた懐中時計",
            Description = "重要な伏線なので消さないこと",
            Status = ForeshadowingStatus.Unresolved
        });
        var prevEp = new NovelEpisode
        {
            NovelId = novel.Id,
            EpisodeNumber = 1,
            Title = "第1話",
            BodyText = "PREV_EP1_APPEARANCE_MARKER 銀髪をなびかせた。"
        };
        var currentEp = new NovelEpisode
        {
            NovelId = novel.Id,
            EpisodeNumber = 2,
            Title = "第2話",
            BodyText = "　アリスは長く美しい銀髪をなびかせた。\n　懐中時計は三時で止まっていた。"
        };

        string? capturedOllamaBody = null;
        using var http = new HttpClient(new StubHandler(async (req, ct) =>
        {
            if (req.RequestUri!.AbsolutePath == "/api/show")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"model_info":{"qwen2.context_length":32768}}""", Encoding.UTF8, "application/json")
                };
            }

            capturedOllamaBody = await req.Content!.ReadAsStringAsync(ct);
            const string innerJson = """{"summary":"容姿の重複を1件検出しました。","suggestions":[{"category":"Appearance","beforeText":"長く美しい銀髪をなびかせた。","afterText":"髪をなびかせた。","reason":"第1話と同じ銀髪描写の重複","referenceNote":"第1話"}]}""";
            var escaped = System.Text.Json.JsonSerializer.Serialize(innerJson);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($$"""{"model":"qwen2.5:14b","message":{"role":"assistant","content":{{escaped}}},"done":true,"done_reason":"stop"}""" + "\n", Encoding.UTF8, "application/x-ndjson")
            };
        }));

        var ai = new NovelAiService(
            new AntigravityCliRunner(paths),
            new DpapiSecretStore(paths.SecretsFilePath),
            ollamaClient: new OllamaClient(http));

        var ollamaSettings = new AppSettings
        {
            TextAiProvider = TextAiProviderKind.Ollama,
            OllamaModel = "qwen2.5:14b"
        };

        var result = await ai.CheckRedundancyAsync(new RedundancyCheckRequest
        {
            Novel = novel,
            CurrentEpisode = currentEp,
            RecentPreviousEpisodes = [prevEp]
        }, ollamaSettings);

        Assert.NotNull(capturedOllamaBody);
        Assert.Contains("\"format\"", capturedOllamaBody);
        using var ollamaDoc = System.Text.Json.JsonDocument.Parse(capturedOllamaBody!);
        var sentPrompt = ollamaDoc.RootElement.GetProperty("messages")[0].GetProperty("content").GetString() ?? string.Empty;
        Assert.Contains("PREV_EP1_APPEARANCE_MARKER", sentPrompt);
        Assert.Contains("割れた懐中時計", sentPrompt);
        Assert.Contains("懐中時計は三時で止まっていた。", sentPrompt);

        var s = Assert.Single(result.Suggestions);
        Assert.Equal(RedundancyCategory.Appearance, s.Category);
        Assert.Equal("長く美しい銀髪をなびかせた。", s.BeforeText);
        Assert.Equal("髪をなびかせた。", s.AfterText);
    }

    [Fact]
    public async Task MainViewModel_RedundancyCheck_PassesRecentEpisodesOnly_AllowsIndividualAndBulkApprove_AndBlocksAfterManualEdit()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);
        var ch = new NovelChapter { Order = 0, ChapterNumber = 1, Title = "第一章" };
        var novel = new NovelProject { Title = "連載作品", Chapters = [ch] };
        repo.SaveNovel(novel, []);

        // Create 5 episodes; checking episode 5 should pass episodes 2, 3, 4 (immediately preceding 3) with full bodies loaded
        var episodes = new List<NovelEpisode>();
        for (var i = 1; i <= 5; i++)
        {
            var body = i == 5
                ? "　冒頭の一文。\n　非常にとても赤い夕陽が沈んでいく。\n　前話とまったく同じ説明文である。\n　結びの一文。"
                : $"　第{i}話の本文マーカー_{i}。";
            var ep = new NovelEpisode
            {
                NovelId = novel.Id,
                ChapterId = ch.Id,
                EpisodeNumber = i,
                SortOrder = i - 1,
                Title = $"第{i}話",
                BodyText = body
            };
            repo.SaveEpisode(novel, ep);
            episodes.Add(ep);
        }

        var fakeAi = new FakeRedundancyAiService();
        var vm = new MainViewModel(paths, aiService: fakeAi);

        // Select Episode 5
        vm.SelectedEpisode = vm.CurrentEpisodes.First(e => e.Id == episodes[4].Id);

        await vm.CheckRedundancyAsync();

        // Verified: passed only recent 3 preceding episodes (2, 3, 4) with bodies loaded, and never included episode 5 as reference
        Assert.NotNull(fakeAi.LastRequest);
        Assert.Equal(3, fakeAi.LastRequest!.RecentPreviousEpisodes.Count);
        Assert.Equal([episodes[1].Id, episodes[2].Id, episodes[3].Id], fakeAi.LastRequest.RecentPreviousEpisodes.Select(e => e.Id).ToList());
        Assert.All(fakeAi.LastRequest.RecentPreviousEpisodes, e => Assert.False(string.IsNullOrWhiteSpace(e.BodyText)));

        Assert.True(vm.IsRedundancySideActive);
        Assert.False(vm.IsRedundancyCheckStale);
        Assert.Equal(2, vm.RedundancySuggestions.Count);

        // 1. Individual approval patches ONLY suggestion 1, no AI re-call, and keeps baseline synced so suggestion 2 remains applicable
        var callCountBeforeApply = fakeAi.RedundancyCallCount;
        var first = vm.RedundancySuggestions[0];
        Assert.True(vm.ApproveRedundancySuggestion(first));
        Assert.Equal(callCountBeforeApply, fakeAi.RedundancyCallCount);
        Assert.Single(vm.RedundancySuggestions);
        Assert.False(vm.IsRedundancyCheckStale);
        Assert.Contains("　赤い夕陽が沈んでいく。", vm.EpisodeBodyText);
        Assert.Contains("　冒頭の一文。", vm.EpisodeBodyText);
        Assert.Contains("　結びの一文。", vm.EpisodeBodyText);

        // 2. Manual edit makes check stale and blocks remaining approval without modifying body
        var manuallyEditedBody = vm.EpisodeBodyText + "\n　手動で追記した一文。";
        vm.EpisodeBodyText = manuallyEditedBody;
        Assert.True(vm.IsRedundancyCheckStale);
        Assert.False(vm.ApproveRedundancySuggestionCommand.CanExecute(vm.RedundancySuggestions[0]));
        Assert.False(vm.ApproveAllRedundancySuggestionsCommand.CanExecute(null));
        Assert.False(vm.ApproveRedundancySuggestion(vm.RedundancySuggestions[0]));
        Assert.Equal(0, vm.ApproveAllRedundancySuggestions());
        Assert.Equal(manuallyEditedBody, vm.EpisodeBodyText);

        // 3. Re-running check clears stale state and allows bulk approval
        await vm.CheckRedundancyAsync();
        Assert.False(vm.IsRedundancyCheckStale);
        var applied = vm.ApproveAllRedundancySuggestions();
        Assert.Equal(1, applied); // only suggestion 2 still matches
        Assert.DoesNotContain("前話とまったく同じ説明文である。", vm.EpisodeBodyText);
        Assert.Contains("　手動で追記した一文。", vm.EpisodeBodyText);
        Assert.Empty(vm.RedundancySuggestions);
    }

    [Fact]
    public async Task ProofreadingExtension_DetectsAndPatchesForeignCharGarbledTypoGrammarAndUnnatural_WhilePreservingProperNamesAndPromptRules()
    {
        var paths = new PortablePathService(_root);
        var novel = new NovelProject { Title = "文章校正試験" };
        var ep = new NovelEpisode
        {
            NovelId = novel.Id,
            EpisodeNumber = 1,
            Title = "第1話",
            BodyText =
                "　DeepSeekちゃんはぼうっйとした表情で窓の外を見ていた。\n" +
                "　黒板の文字が一部\uFFFDになっていた。\n" +
                "　彼女は静かに息を呑んた。\n" +
                "　雨が降るのに、傘をささず走るだった。"
        };

        // 1. Verify prompt explicitly instructs both redundancy AND proofreading while protecting foreign proper nouns & style
        var prompt = NovelAiService.BuildRedundancyCheckPrompt(new RedundancyCheckRequest
        {
            Novel = novel,
            CurrentEpisode = ep,
            RecentPreviousEpisodes = []
        });
        Assert.Contains("文章校正チェック", prompt);
        Assert.Contains("ForeignCharacter", prompt);
        Assert.Contains("GarbledText", prompt);
        Assert.Contains("Typo", prompt);
        Assert.Contains("Grammar", prompt);
        Assert.Contains("UnnaturalExpression", prompt);
        Assert.Contains("外国語の固有名詞", prompt);

        // 2. Verify category alias parsing and localized labels for all new proofreading categories
        Assert.Equal(RedundancyCategory.ForeignCharacter, NovelAiService.ParseRedundancyCategory("ForeignCharacter"));
        Assert.Equal(RedundancyCategory.ForeignCharacter, NovelAiService.ParseRedundancyCategory("キリル文字混入"));
        Assert.Equal(RedundancyCategory.GarbledText, NovelAiService.ParseRedundancyCategory("文字化け"));
        Assert.Equal(RedundancyCategory.Typo, NovelAiService.ParseRedundancyCategory("誤字・脱字"));
        Assert.Equal(RedundancyCategory.Grammar, NovelAiService.ParseRedundancyCategory("文法誤り"));
        Assert.Equal(RedundancyCategory.UnnaturalExpression, NovelAiService.ParseRedundancyCategory("不自然な表現"));

        // 3. Verify Ollama structured JSON end-to-end returns proofreading suggestions and safely patches ONLY approved spans
        const string innerJson = """
        {
          "summary": "異言語文字混入・文字化け・誤字・文法誤りを検出しました。",
          "suggestions": [
            {
              "category": "ForeignCharacter",
              "beforeText": "ぼうっйとした表情",
              "afterText": "ぼうっとした表情",
              "reason": "日本語の語中に意図しないキリル文字「й」が混入しています。",
              "referenceNote": "文章校正"
            },
            {
              "category": "GarbledText",
              "beforeText": "一部\uFFFDになっていた。",
              "afterText": "一部かすれていた。",
              "reason": "置換文字が含まれています。",
              "referenceNote": "文章校正"
            },
            {
              "category": "Typo",
              "beforeText": "静かに息を呑んた。",
              "afterText": "静かに息を呑んだ。",
              "reason": "「呑んた」の濁点抜け（誤字）。",
              "referenceNote": "文章校正"
            },
            {
              "category": "Grammar",
              "beforeText": "傘をささず走るだった。",
              "afterText": "傘をささず走っていた。",
              "reason": "動詞の接続が文法的に誤っています。",
              "referenceNote": "文章校正"
            }
          ]
        }
        """;

        using var http = new HttpClient(new StubHandler((req, ct) =>
        {
            if (req.RequestUri!.AbsolutePath == "/api/show")
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"model_info":{"qwen2.context_length":32768}}""", Encoding.UTF8, "application/json")
                });
            }

            var escaped = System.Text.Json.JsonSerializer.Serialize(innerJson);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($$"""{"model":"qwen2.5:14b","message":{"role":"assistant","content":{{escaped}}},"done":true,"done_reason":"stop"}""" + "\n", Encoding.UTF8, "application/x-ndjson")
            });
        }));

        var ai = new NovelAiService(
            new AntigravityCliRunner(paths),
            new DpapiSecretStore(paths.SecretsFilePath),
            ollamaClient: new OllamaClient(http));

        var res = await ai.CheckRedundancyAsync(
            new RedundancyCheckRequest { Novel = novel, CurrentEpisode = ep },
            new AppSettings { TextAiProvider = TextAiProviderKind.Ollama, OllamaModel = "qwen2.5:14b" });

        Assert.Equal(4, res.Suggestions.Count);
        Assert.Equal(RedundancyCategory.ForeignCharacter, res.Suggestions[0].Category);
        Assert.Equal("異言語・不自然な文字混入", res.Suggestions[0].CategoryDisplayName);
        Assert.Equal(RedundancyCategory.GarbledText, res.Suggestions[1].Category);
        Assert.Equal(RedundancyCategory.Typo, res.Suggestions[2].Category);
        Assert.Equal(RedundancyCategory.Grammar, res.Suggestions[3].Category);

        // Batch patch fixes all 4 issues cleanly while keeping foreign proper noun "DeepSeekちゃん" completely intact!
        var applied = RedundancyCheckApplier.ApplyBatch(ep.BodyText, ep.BodyText, res.Suggestions);
        Assert.Equal(RedundancyApplyStatus.Applied, applied.Status);
        Assert.Equal(4, applied.AppliedCount);
        Assert.Contains("DeepSeekちゃんはぼうっとした表情で窓の外を見ていた。", applied.UpdatedBody);
        Assert.DoesNotContain("й", applied.UpdatedBody);
        Assert.DoesNotContain("\uFFFD", applied.UpdatedBody);
        Assert.Contains("静かに息を呑んだ。", applied.UpdatedBody);
        Assert.Contains("傘をささず走っていた。", applied.UpdatedBody);
    }

    private sealed class FakeRedundancyAiService : INovelAiService
    {
        public int RedundancyCallCount { get; private set; }
        public RedundancyCheckRequest? LastRequest { get; private set; }

        public Task<RedundancyCheckResult> CheckRedundancyAsync(RedundancyCheckRequest request, AppSettings settings, CancellationToken ct = default)
        {
            RedundancyCallCount++;
            LastRequest = request;
            var body = request.CurrentEpisode.BodyText ?? string.Empty;
            var all = new List<RedundancySuggestion>
            {
                new()
                {
                    Category = RedundancyCategory.ExcessiveModifier,
                    BeforeText = "非常にとても赤い夕陽が沈んでいく。",
                    AfterText = "赤い夕陽が沈んでいく。",
                    Reason = "「非常に」「とても」が重複",
                    ReferenceNote = "同話内"
                },
                new()
                {
                    Category = RedundancyCategory.Exposition,
                    BeforeText = "　前話とまったく同じ説明文である。",
                    AfterText = string.Empty,
                    Reason = "直前話と重複する説明",
                    ReferenceNote = "第4話"
                }
            };
            var matched = all.Where(s => RedundancyCheckApplier.TryLocateSpan(body, s.BeforeText, out _, out _)).ToList();
            return Task.FromResult(new RedundancyCheckResult
            {
                Summary = $"{matched.Count}件の冗長表現を検出しました。",
                Suggestions = matched,
                CheckedBodySnapshot = body
            });
        }

        public Task<EpisodeDraftResult> DraftEpisodeAsync(EpisodeDraftRequest request, AppSettings settings, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<EpisodeContinueResult> ContinueEpisodeAsync(EpisodeContinueRequest request, AppSettings settings, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<EpisodeRevisionResult> ReviseEpisodeAsync(EpisodeRevisionRequest request, AppSettings settings, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<ConsultationResult> ConsultStoryAsync(ConsultationRequest request, AppSettings settings, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<EpisodeAnalysisResult> AnalyzeEpisodeAndExtractSettingsAsync(NovelProject novel, NovelEpisode episode, AppSettings settings, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<ConsistencyCheckResult> CheckConsistencyAsync(NovelProject novel, IReadOnlyList<NovelEpisode> targetEpisodes, AppSettings settings, CancellationToken ct = default) => throw new NotImplementedException();
        public Task<IllustrationProposalResult> ProposeIllustrationsAsync(NovelProject novel, NovelEpisode episode, IReadOnlyList<ReferenceAsset> availableAssets, AppSettings settings, CancellationToken ct = default) => throw new NotImplementedException();
    }

    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            handler(request, cancellationToken);
    }
}
