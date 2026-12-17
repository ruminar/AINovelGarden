using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using AINovelGarden.Models;
using AINovelGarden.Services;
using AINovelGarden.ViewModels;
using Xunit;

namespace AINovelGarden.Tests;

public sealed class OllamaTests : IDisposable
{
    private readonly string _root;

    public OllamaTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "AINovelGarden_OllamaTests_" + Guid.NewGuid().ToString("N")[..8]);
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
            // Ignore temp cleanup issues
        }
    }

    [Theory]
    [InlineData("http://localhost:11434", "http://localhost:11434")]
    [InlineData("http://localhost:11434/", "http://localhost:11434")]
    [InlineData("http://192.168.1.50:11434/", "http://192.168.1.50:11434")]
    [InlineData("192.168.1.50:11434", "http://192.168.1.50:11434")]
    [InlineData("https://ollama.home.lan:11434", "https://ollama.home.lan:11434")]
    [InlineData("", "http://localhost:11434")]
    public void NormalizeBaseUrl_SupportsLocalhostAndLanHosts(string raw, string expected)
    {
        Assert.Equal(expected, OllamaClient.NormalizeBaseUrl(raw));
    }

    [Fact]
    public void NormalizeBaseUrl_RejectsNonHttpScheme()
    {
        Assert.Throws<InvalidOperationException>(() => OllamaClient.NormalizeBaseUrl("ftp://192.168.1.50:11434"));
    }

    [Fact]
    public async Task TestConnectionAndListModels_SupportsLanHostAndParsesVersionAndModels()
    {
        var requests = new List<string>();
        var handler = new StubHttpMessageHandler((req, _) =>
        {
            requests.Add($"{req.Method} {req.RequestUri}");
            if (req.RequestUri!.AbsolutePath == "/api/version")
            {
                return Task.FromResult(JsonResponse("""{"version":"0.12.6"}"""));
            }
            if (req.RequestUri.AbsolutePath == "/api/tags")
            {
                return Task.FromResult(JsonResponse("""
                {
                  "models": [
                    {
                      "name": "qwen2.5:14b",
                      "size": 9000000000,
                      "details": { "parameter_size": "14.8B", "quantization_level": "Q4_K_M", "family": "qwen2" }
                    },
                    {
                      "name": "gemma3:12b",
                      "size": 8100000000,
                      "details": { "parameter_size": "12B", "quantization_level": "Q4_K_M", "family": "gemma3" }
                    }
                  ]
                }
                """));
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });

        using var http = new HttpClient(handler);
        var client = new OllamaClient(http);
        var settings = new AppSettings { OllamaBaseUrl = "http://192.168.1.50:11434" };

        var conn = await client.TestConnectionAsync(settings);
        Assert.True(conn.Success);
        Assert.Equal("0.12.6", conn.ServerVersion);
        Assert.Equal(2, conn.Models.Count);
        Assert.Equal("gemma3:12b", conn.Models[0].Name); // Sorted alphabetically
        Assert.Equal("qwen2.5:14b", conn.Models[1].Name);
        Assert.Contains("14.8B", conn.Models[1].DisplaySummary);
        Assert.Contains("GET http://192.168.1.50:11434/api/version", requests);
        Assert.Contains("GET http://192.168.1.50:11434/api/tags", requests);
    }

    [Fact]
    public async Task GenerateChat_UsesModelDefaultsWhenOptionsNull_AndSendsExplicitOptionsWhenConfigured()
    {
        var capturedBodies = new List<string>();
        var handler = new StubHttpMessageHandler(async (req, ct) =>
        {
            var body = req.Content is not null ? await req.Content.ReadAsStringAsync(ct) : string.Empty;
            if (req.RequestUri!.AbsolutePath == "/api/show")
            {
                return JsonResponse("""{"model_info":{"qwen2.context_length":32768},"parameters":"num_ctx 16384"}""");
            }
            if (req.RequestUri.AbsolutePath == "/api/chat")
            {
                capturedBodies.Add(body);
                return NdjsonResponse(
                    """{"model":"qwen2.5:14b","message":{"role":"assistant","content":"{\"reply\":\"ok\","},"done":false}""",
                    """{"model":"qwen2.5:14b","message":{"role":"assistant","content":"\"suggestedOutlineSnippet\":\"\"}"},"done":true,"done_reason":"stop","prompt_eval_count":120,"eval_count":12}""");
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var http = new HttpClient(handler);
        var client = new OllamaClient(http);

        // 1. All optional parameters null -> "options" omitted so model defaults apply
        var defaultSettings = new AppSettings
        {
            TextAiProvider = TextAiProviderKind.Ollama,
            OllamaModel = "qwen2.5:14b"
        };
        var res1 = await client.GenerateChatAsync(defaultSettings, new OllamaChatRequest
        {
            Prompt = "Hello",
            JsonSchema = """{"type":"object","properties":{"reply":{"type":"string"}},"required":["reply"]}"""
        });
        Assert.Contains("\"reply\":\"ok\"", res1.Content);
        Assert.Equal(120, res1.PromptEvalCount);
        Assert.Equal(12, res1.EvalCount);
        Assert.Null(res1.ContextWarning);

        using (var doc1 = JsonDocument.Parse(capturedBodies[0]))
        {
            Assert.False(doc1.RootElement.TryGetProperty("options", out _));
            Assert.Equal(JsonValueKind.Object, doc1.RootElement.GetProperty("format").ValueKind);
            Assert.True(doc1.RootElement.GetProperty("stream").GetBoolean());
        }

        // 2. Explicit parameters configured -> sent inside "options"
        var customSettings = new AppSettings
        {
            TextAiProvider = TextAiProviderKind.Ollama,
            OllamaModel = "qwen2.5:14b",
            OllamaContextLength = 16384,
            OllamaTemperature = 0.75,
            OllamaTopP = 0.92,
            OllamaMaxTokens = 2048,
            OllamaKeepAlive = "0"
        };
        await client.GenerateChatAsync(customSettings, new OllamaChatRequest { Prompt = "Hello again" });

        using (var doc2 = JsonDocument.Parse(capturedBodies[1]))
        {
            var opts = doc2.RootElement.GetProperty("options");
            Assert.Equal(16384, opts.GetProperty("num_ctx").GetInt32());
            Assert.Equal(0.75, opts.GetProperty("temperature").GetDouble(), 3);
            Assert.Equal(0.92, opts.GetProperty("top_p").GetDouble(), 3);
            Assert.Equal(2048, opts.GetProperty("num_predict").GetInt32());
            Assert.Equal(0, doc2.RootElement.GetProperty("keep_alive").GetInt32());
        }
    }

    [Fact]
    public async Task NovelAiService_AllTextFeatures_WorkEndToEndViaOllama_WithLanguageSyncAndNoCliRequired()
    {
        var chatPayloads = new List<string>();
        var handler = new StubHttpMessageHandler(async (req, ct) =>
        {
            if (req.RequestUri!.AbsolutePath == "/api/show")
            {
                return JsonResponse("""{"model_info":{"qwen2.context_length":32768},"parameters":"num_ctx 16384"}""");
            }
            if (req.RequestUri.AbsolutePath == "/api/chat")
            {
                var body = await req.Content!.ReadAsStringAsync(ct);
                chatPayloads.Add(body);

                string jsonContent;
                if (body.Contains("newSettingCandidates"))
                {
                    jsonContent = """{"title":"霧の駅","bodyText":"朝の霧がホームを包んでいた。","summary":"主人公が駅に着く。","keyEventsAndChanges":"謎の切符を拾う","newSettingCandidates":[{"kind":"Lore","name":"銀霧駅","subCategory":"Location","summary":"霧に包まれた終着駅","details":"夜だけ列車が来る"}]}""";
                }
                else if (body.Contains("continuationText"))
                {
                    jsonContent = """{"continuationText":"汽笛が遠くで響いた。","notes":"場面を継続"}""";
                }
                else if (body.Contains("revisedText"))
                {
                    jsonContent = """{"title":"霧の駅・改","revisedText":"濃い霧が古いホームを包んでいた。","changeNotes":"情景を強調"}""";
                }
                else if (body.Contains("suggestedOutlineSnippet"))
                {
                    jsonContent = """{"reply":"切符の持ち主を登場させると面白いです。","suggestedOutlineSnippet":"・車掌が切符に気づく"}""";
                }
                else if (body.Contains("\"candidates\""))
                {
                    jsonContent = """{"summary":"駅での出会い","keyEventsAndChanges":"切符の謎","candidates":[{"kind":"Foreshadowing","name":"古い切符","subCategory":"","summary":"日付が百年後","details":"終盤で回収"}]}""";
                }
                else if (body.Contains("\"issues\""))
                {
                    jsonContent = """{"summary":"1件の確認点","issues":[{"episodeId":"ep1","episodeLabel":"第1話","category":"容姿","severity":"Medium","excerpt":"黒髪","description":"設定資料では銀髪","suggestion":"銀髪に統一"}]}""";
                }
                else
                {
                    jsonContent = """{"proposals":[{"title":"霧のホーム","isCoverOrFrontispiece":false,"placementDescription":"冒頭","insertAfterLine":"朝の霧","purpose":"情景提示","prompt":"Misty train station at dawn","caption":"霧の朝の駅","aspectRatio":"16:9","suggestedReferenceAssetNames":[]}]}""";
                }

                // Also test <think>...</think> stripping
                var wrapped = "<think>planning...</think>\n" + jsonContent;
                var line = JsonSerializer.Serialize(new
                {
                    model = "qwen2.5:14b",
                    message = new { role = "assistant", content = wrapped },
                    done = true,
                    done_reason = "stop",
                    prompt_eval_count = 300,
                    eval_count = 120
                });
                return NdjsonResponse(line);
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var http = new HttpClient(handler);
        var ollama = new OllamaClient(http);
        var paths = new PortablePathService(_root);
        // Point AntigravityCliExecutable to a non-existent binary to prove CLI is NEVER invoked when Ollama is selected!
        var settings = new AppSettings
        {
            TextAiProvider = TextAiProviderKind.Ollama,
            AntigravityCliExecutable = "nonexistent-agy-binary-must-not-be-called",
            OllamaBaseUrl = "http://localhost:11434",
            OllamaModel = "qwen2.5:14b"
        };

        var ai = new NovelAiService(new AntigravityCliRunner(paths), new DpapiSecretStore(paths.SecretsFilePath), ollamaClient: ollama);

        var novel = new NovelProject { Title = "銀霧鉄道", Bible = new StoryBible { WorldSetting = "霧の世界" } };
        var ch = new NovelChapter { Order = 0, ChapterNumber = 1, Title = "第一章" };
        novel.Chapters.Add(ch);
        var ep = new NovelEpisode { Id = "ep1", EpisodeNumber = 1, Title = "霧の駅", BodyText = "朝の霧がホームを包んでいた。" };

        // 1. Draft
        var draft = await ai.DraftEpisodeAsync(new EpisodeDraftRequest { Novel = novel, Chapter = ch, EpisodeNumber = 1, OutlineMemo = "駅の朝" }, settings);
        Assert.Equal("霧の駅", draft.Title);
        Assert.Contains("朝の霧", draft.BodyText);
        Assert.Single(draft.NewSettingCandidates);

        // 2. Continue
        var cont = await ai.ContinueEpisodeAsync(new EpisodeContinueRequest { Novel = novel, Episode = ep }, settings);
        Assert.Contains("汽笛", cont.ContinuationText);

        // 3. Revise
        var rev = await ai.ReviseEpisodeAsync(new EpisodeRevisionRequest { Novel = novel, Episode = ep, RevisionInstruction = "濃く" }, settings);
        Assert.Contains("濃い霧", rev.RevisedText);

        // 4. Consult
        var consult = await ai.ConsultStoryAsync(new ConsultationRequest { Novel = novel, CurrentEpisode = ep, UserMessage = "次の展開は？" }, settings);
        Assert.Contains("切符", consult.Reply);
        Assert.Contains("車掌", consult.SuggestedOutlineSnippet);

        // 5. Analyze & Extract (summary, events, foreshadowing candidate)
        var analysis = await ai.AnalyzeEpisodeAndExtractSettingsAsync(novel, ep, settings);
        Assert.Equal("駅での出会い", analysis.Summary);
        Assert.Single(analysis.Candidates);
        Assert.Equal(SettingCandidateKind.Foreshadowing, analysis.Candidates[0].Kind);

        // 6. Consistency check
        var cons = await ai.CheckConsistencyAsync(novel, [ep], settings);
        Assert.Single(cons.Issues);
        Assert.Equal(ConsistencySeverity.Medium, cons.Issues[0].Severity);

        // 7. Illustration proposal & caption
        var props = await ai.ProposeIllustrationsAsync(novel, ep, [], settings);
        Assert.Single(props.Proposals);
        Assert.Equal("霧の朝の駅", props.Proposals[0].Caption);

        // Verify language sync: switch UI language to English and confirm Ollama prompt switches to English
        LocalizationService.Instance.ApplyLanguage("en");
        await ai.ConsultStoryAsync(new ConsultationRequest { Novel = novel, CurrentEpisode = ep, UserMessage = "Any twist ideas?" }, settings);
        Assert.Contains("Output language: English", chatPayloads.Last());
    }

    [Fact]
    public async Task ContextOverflow_ThrowsClearWarningWithoutSilentTruncation()
    {
        var chatCalled = false;
        var handler = new StubHttpMessageHandler((req, _) =>
        {
            if (req.RequestUri!.AbsolutePath == "/api/show")
            {
                return Task.FromResult(JsonResponse("""{"model_info":{"llama.context_length":8192},"parameters":"num_ctx 2048"}"""));
            }
            if (req.RequestUri.AbsolutePath == "/api/chat")
            {
                chatCalled = true;
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
        });

        using var http = new HttpClient(handler);
        var client = new OllamaClient(http);
        var settings = new AppSettings
        {
            TextAiProvider = TextAiProviderKind.Ollama,
            OllamaModel = "llama3.1:8b",
            OllamaContextLength = 1024
        };

        // Long Japanese Story Bible prompt (> 1500 tokens estimated)
        var longPrompt = new string('あ', 1500);
        var ex = await Assert.ThrowsAsync<OllamaContextOverflowException>(() =>
            client.GenerateChatAsync(settings, new OllamaChatRequest { Prompt = longPrompt }));

        Assert.False(chatCalled); // Stopped BEFORE sending truncated data
        Assert.True(ex.EstimatedPromptTokens > ex.EffectiveContextLength);
        Assert.Equal(1024, ex.EffectiveContextLength);
        Assert.Contains("num_ctx", ex.Message);
    }

    [Fact]
    public async Task ErrorHandling_MapsNotFound_OutOfMemory_ConnectionFailure_Timeout_AndCancellation()
    {
        var settings = new AppSettings
        {
            TextAiProvider = TextAiProviderKind.Ollama,
            OllamaBaseUrl = "http://localhost:11434",
            OllamaModel = "missing-model:latest",
            OllamaTimeoutSeconds = 10
        };

        // 1. Model not found (404)
        using (var http404 = new HttpClient(new StubHttpMessageHandler((_, _) =>
                   Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)
                   {
                       Content = new StringContent("""{"error":"model 'missing-model:latest' not found"}""", Encoding.UTF8, "application/json")
                   }))))
        {
            var client = new OllamaClient(http404);
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                client.GenerateChatAsync(settings, new OllamaChatRequest { Prompt = "test" }));
            Assert.Contains("missing-model:latest", ex.Message);
        }

        // 2. Out of Memory / VRAM
        using (var httpOom = new HttpClient(new StubHttpMessageHandler((req, _) =>
        {
            if (req.RequestUri!.AbsolutePath == "/api/show")
                return Task.FromResult(JsonResponse("""{"model_info":{"qwen2.context_length":8192}}"""));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError)
            {
                Content = new StringContent("""{"error":"model requires more system memory (16.2 GiB) than is available (8.0 GiB)"}""", Encoding.UTF8, "application/json")
            });
        })))
        {
            var client = new OllamaClient(httpOom);
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                client.GenerateChatAsync(settings, new OllamaChatRequest { Prompt = "test" }));
            Assert.Contains("VRAM", ex.Message);
        }

        // 3. Connection refused / unreachable -> no silent fallback
        using (var httpDown = new HttpClient(new StubHttpMessageHandler((_, _) =>
                   throw new HttpRequestException("Connection refused"))))
        {
            var client = new OllamaClient(httpDown);
            var conn = await client.TestConnectionAsync(settings);
            Assert.False(conn.Success);
            Assert.Contains("http://localhost:11434", conn.Message);

            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                client.GenerateChatAsync(settings, new OllamaChatRequest { Prompt = "test" }));
            Assert.Contains("http://localhost:11434", ex.Message);
        }

        // 4. Cancellation while streaming
        using (var httpSlow = new HttpClient(new StubHttpMessageHandler(async (req, ct) =>
        {
            if (req.RequestUri!.AbsolutePath == "/api/show")
                return JsonResponse("""{"model_info":{"qwen2.context_length":8192}}""");
            await Task.Delay(TimeSpan.FromSeconds(10), ct);
            return NdjsonResponse("""{"done":true}""");
        })))
        {
            var client = new OllamaClient(httpSlow);
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(80));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                client.GenerateChatAsync(settings, new OllamaChatRequest { Prompt = "test" }, cts.Token));
        }
    }

    [Fact]
    public async Task MalformedJsonFromOllama_RejectsResponseAndPreservesExistingManuscript()
    {
        var handler = new StubHttpMessageHandler((req, _) =>
        {
            if (req.RequestUri!.AbsolutePath == "/api/show")
                return Task.FromResult(JsonResponse("""{"model_info":{"qwen2.context_length":8192}}"""));
            // Truncated malformed JSON
            return Task.FromResult(NdjsonResponse("""{"model":"qwen2.5:14b","message":{"role":"assistant","content":"{\"title\":\"broken\",\"bodyText\":\"途中まで..."},"done":true,"done_reason":"length"}"""));
        });

        using var http = new HttpClient(handler);
        var ollama = new OllamaClient(http);
        var paths = new PortablePathService(_root);
        var settings = new AppSettings
        {
            TextAiProvider = TextAiProviderKind.Ollama,
            OllamaModel = "qwen2.5:14b"
        };
        var ai = new NovelAiService(new AntigravityCliRunner(paths), new DpapiSecretStore(paths.SecretsFilePath), ollamaClient: ollama);

        var novel = new NovelProject { Title = "既存作品" };
        var ep = new NovelEpisode { EpisodeNumber = 1, Title = "既存話", BodyText = "大切な既存の原稿本文です。" };

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ai.ReviseEpisodeAsync(new EpisodeRevisionRequest { Novel = novel, Episode = ep, RevisionInstruction = "修正" }, settings));

        // Existing episode body is completely untouched!
        Assert.Equal("大切な既存の原稿本文です。", ep.BodyText);
        Assert.NotNull(ai.LastGenerationWarning); // length truncation warning captured
    }

    [Fact]
    public async Task SchemaFallback_RetriesWithFormatJson_WhenOlderServerRejectsSchemaObject()
    {
        var chatCalls = 0;
        var formatsSeen = new List<string>();
        var handler = new StubHttpMessageHandler(async (req, ct) =>
        {
            if (req.RequestUri!.AbsolutePath == "/api/show")
                return JsonResponse("""{"model_info":{"llama.context_length":8192}}""");
            if (req.RequestUri.AbsolutePath == "/api/chat")
            {
                chatCalls++;
                var body = await req.Content!.ReadAsStringAsync(ct);
                using var doc = JsonDocument.Parse(body);
                formatsSeen.Add(doc.RootElement.GetProperty("format").ValueKind.ToString());

                if (chatCalls == 1)
                {
                    return new HttpResponseMessage(HttpStatusCode.BadRequest)
                    {
                        Content = new StringContent("""{"error":"json: cannot unmarshal object into Go struct field ChatRequest.format of type string"}""", Encoding.UTF8, "application/json")
                    };
                }

                return NdjsonResponse("""{"model":"llama3","message":{"role":"assistant","content":"{\"reply\":\"ok\",\"suggestedOutlineSnippet\":\"\"}"},"done":true,"done_reason":"stop"}""");
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var http = new HttpClient(handler);
        var client = new OllamaClient(http);
        var settings = new AppSettings { OllamaModel = "llama3" };

        var res = await client.GenerateChatAsync(settings, new OllamaChatRequest
        {
            Prompt = "Hello",
            JsonSchema = """{"type":"object","properties":{"reply":{"type":"string"}}}"""
        });

        Assert.Equal(2, chatCalls);
        Assert.Equal(["Object", "String"], formatsSeen);
        Assert.Contains("ok", res.Content);
    }

    [Fact]
    public void SettingsPersistence_EngineSwitching_AndOfflineStartup_WorkWithoutTouchingOllamaAtLaunch()
    {
        var paths = new PortablePathService(_root);
        var repo = new WorkspaceRepository(paths);

        // 1. Legacy 0.1.2 settings without Ollama keys load safely with defaults
        File.WriteAllText(paths.SettingsFilePath, """{"SchemaVersion":1,"TextAiProvider":"AntigravityCli","ImageAiProvider":"OfflinePlaceholder"}""");
        var legacy = repo.LoadSettings();
        Assert.Equal(TextAiProviderKind.AntigravityCli, legacy.TextAiProvider);
        Assert.Equal(AppSettings.DefaultOllamaBaseUrl, legacy.OllamaBaseUrl);
        Assert.Equal(string.Empty, legacy.OllamaModel);
        Assert.Null(legacy.OllamaContextLength);
        Assert.Null(legacy.OllamaTemperature);
        Assert.Null(legacy.OllamaTopP);
        Assert.Null(legacy.OllamaMaxTokens);
        Assert.Null(legacy.OllamaTimeoutSeconds);

        // 2. Startup with Ollama selected & unreachable server MUST NOT make any network call on startup!
        var networkCalledAtStartup = false;
        using var failingHttp = new HttpClient(new StubHttpMessageHandler((_, _) =>
        {
            networkCalledAtStartup = true;
            throw new HttpRequestException("Ollama is not running");
        }));
        var ollama = new OllamaClient(failingHttp);

        legacy.TextAiProvider = TextAiProviderKind.Ollama;
        legacy.OllamaBaseUrl = "http://192.168.1.99:11434";
        legacy.OllamaModel = "qwen2.5:14b";
        legacy.OllamaContextLength = 16384;
        legacy.OllamaTemperature = 0.8;
        legacy.OllamaTopP = 0.9;
        legacy.OllamaMaxTokens = 4096;
        legacy.OllamaTimeoutSeconds = 600;
        repo.SaveSettings(legacy);

        var vm = new MainViewModel(paths, ollamaClient: ollama);
        Assert.False(networkCalledAtStartup);
        Assert.True(vm.IsOllamaSelected);
        Assert.Equal("http://192.168.1.99:11434", vm.OllamaBaseUrl);
        Assert.Equal("qwen2.5:14b", vm.OllamaModel);
        Assert.Contains("qwen2.5:14b", vm.OllamaModelNames);
        Assert.Equal("16384", vm.OllamaContextLengthText);
        Assert.Equal("0.8", vm.OllamaTemperatureText);
        Assert.Equal("0.9", vm.OllamaTopPText);
        Assert.Equal("4096", vm.OllamaMaxTokensText);
        Assert.Equal("600", vm.OllamaTimeoutSecondsText);

        // Image provider remains completely independent
        Assert.Equal(ImageAiProviderKind.OfflinePlaceholder, vm.Settings.ImageAiProvider);

        // Reset optional params -> all return to null (model defaults)
        vm.ResetOllamaParamsToDefaultCommand.Execute(null);
        Assert.Null(vm.Settings.OllamaContextLength);
        Assert.Null(vm.Settings.OllamaTemperature);
        Assert.Null(vm.Settings.OllamaTopP);
        Assert.Null(vm.Settings.OllamaMaxTokens);
        Assert.Null(vm.Settings.OllamaTimeoutSeconds);

        // Switch back to Antigravity CLI and verify persistence
        vm.TextAiProvider = TextAiProviderKind.AntigravityCli;
        Assert.True(vm.IsAntigravityCliSelected);
        Assert.False(vm.IsOllamaSelected);
        vm.SaveSettings();

        var reloaded = repo.LoadSettings();
        Assert.Equal(TextAiProviderKind.AntigravityCli, reloaded.TextAiProvider);
        Assert.Equal("http://192.168.1.99:11434", reloaded.OllamaBaseUrl);
        Assert.Equal("qwen2.5:14b", reloaded.OllamaModel);
        Assert.Null(reloaded.OllamaContextLength);
        Assert.Equal(ImageAiProviderKind.OfflinePlaceholder, reloaded.ImageAiProvider);
    }

    [Fact]
    public async Task UnloadModelAsync_SendsKeepAliveZeroForVramRelease()
    {
        string? capturedBody = null;
        using var http = new HttpClient(new StubHttpMessageHandler(async (req, ct) =>
        {
            capturedBody = await req.Content!.ReadAsStringAsync(ct);
            return JsonResponse("""{"done":true}""");
        }));

        var client = new OllamaClient(http);
        await client.UnloadModelAsync(new AppSettings { OllamaModel = "qwen2.5:14b" });

        Assert.NotNull(capturedBody);
        using var doc = JsonDocument.Parse(capturedBody!);
        Assert.Equal("qwen2.5:14b", doc.RootElement.GetProperty("model").GetString());
        Assert.Equal(0, doc.RootElement.GetProperty("keep_alive").GetInt32());
    }

    private static HttpResponseMessage JsonResponse(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage NdjsonResponse(params string[] lines) =>
        new(HttpStatusCode.OK) { Content = new StringContent(string.Join("\n", lines) + "\n", Encoding.UTF8, "application/x-ndjson") };

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            handler(request, cancellationToken);
    }
}
