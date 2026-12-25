using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AINovelGarden.Models;

namespace AINovelGarden.Services;

public sealed record OllamaModelInfo(
    string Name,
    long SizeBytes,
    string? ParameterSize,
    string? QuantizationLevel,
    string? Family)
{
    public string DisplaySummary
    {
        get
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(ParameterSize)) parts.Add(ParameterSize);
            if (!string.IsNullOrWhiteSpace(QuantizationLevel)) parts.Add(QuantizationLevel);
            if (SizeBytes > 0)
            {
                var gb = SizeBytes / (1024d * 1024d * 1024d);
                parts.Add(gb >= 1.0 ? $"{gb:0.0} GB" : $"{SizeBytes / (1024d * 1024d):0} MB");
            }
            return parts.Count > 0 ? $"{Name} ({string.Join(" / ", parts)})" : Name;
        }
    }
}

public sealed record OllamaModelContextInfo(
    int? NativeContextLength,
    int? ModelfileNumCtx);

public sealed record OllamaConnectionTestResult(
    bool Success,
    string? ServerVersion,
    IReadOnlyList<OllamaModelInfo> Models,
    string Message);

public sealed record OllamaGenerationProgress(
    string ModelName,
    int GeneratedChars,
    int ChunkCount);

public sealed class OllamaChatRequest
{
    public required string Prompt { get; init; }
    public string? JsonSchema { get; init; }
    public IProgress<OllamaGenerationProgress>? Progress { get; init; }
    public string? KeepAliveOverride { get; init; }
}

public sealed record OllamaChatResult(
    string Content,
    int? PromptEvalCount,
    int? EvalCount,
    string? DoneReason,
    int? EffectiveContextLength,
    string? ContextWarning);

public sealed class OllamaContextOverflowException : InvalidOperationException
{
    public int EstimatedPromptTokens { get; }
    public int EffectiveContextLength { get; }
    public int? NativeContextLength { get; }

    public OllamaContextOverflowException(
        string message,
        int estimatedPromptTokens,
        int effectiveContextLength,
        int? nativeContextLength)
        : base(message)
    {
        EstimatedPromptTokens = estimatedPromptTokens;
        EffectiveContextLength = effectiveContextLength;
        NativeContextLength = nativeContextLength;
    }
}

public readonly record struct TokenEstimationRates(
    double CjkTokensPerChar,
    double LatinTokensPerChar,
    double WhitespaceTokensPerChar);

public sealed record OllamaEffectiveContextResolution(
    int EffectiveContextLength,
    int? NativeContextLength,
    bool UsedFallbackDefault,
    string? Warning);

public interface IOllamaClient
{
    Task<OllamaConnectionTestResult> TestConnectionAsync(AppSettings settings, CancellationToken ct = default);
    Task<IReadOnlyList<OllamaModelInfo>> ListModelsAsync(AppSettings settings, CancellationToken ct = default);
    Task<OllamaModelContextInfo?> GetModelContextInfoAsync(AppSettings settings, string modelName, CancellationToken ct = default);
    Task<int?> GetRunningModelContextLengthAsync(AppSettings settings, string modelName, CancellationToken ct = default)
        => Task.FromResult<int?>(null);
    Task<OllamaChatResult> GenerateChatAsync(AppSettings settings, OllamaChatRequest request, CancellationToken ct = default);
    Task UnloadModelAsync(AppSettings settings, CancellationToken ct = default);
    void InvalidateModelInfoCache();
}

/// <summary>
/// Official Ollama HTTP API client (/api/version, /api/tags, /api/show, /api/chat).
/// Supports localhost and LAN Ollama instances, NDJSON streaming with responsive cancellation,
/// JSON Schema structured outputs, pre-flight context size validation without silent truncation,
/// and optional VRAM unloading (keep_alive=0) for future batch/ComfyUI workflows.
/// Never falls back to Antigravity CLI or external pay-as-you-go APIs.
/// </summary>
public sealed partial class OllamaClient : IOllamaClient
{
    private const int ConnectionProbeTimeoutSeconds = 15;
    private const int MinOutputHeadroomTokens = 128;

    private readonly HttpClient _httpClient;
    private readonly ConcurrentDictionary<string, OllamaModelContextInfo> _modelContextCache = new(StringComparer.OrdinalIgnoreCase);

    public OllamaClient(HttpClient? httpClient = null)
    {
        _httpClient = httpClient ?? new HttpClient
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
    }

    public void InvalidateModelInfoCache() => _modelContextCache.Clear();

    public static string NormalizeBaseUrl(string? rawUrl)
    {
        var trimmed = (rawUrl ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            trimmed = AppSettings.DefaultOllamaBaseUrl;
        }

        if (!trimmed.Contains("://", StringComparison.Ordinal))
        {
            trimmed = "http://" + trimmed;
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            string.IsNullOrWhiteSpace(uri.Host))
        {
            throw new InvalidOperationException(
                LocalizationService.Instance.Format("Service.OllamaInvalidUrl", rawUrl ?? string.Empty));
        }

        return uri.GetLeftPart(UriPartial.Authority) + uri.AbsolutePath.TrimEnd('/');
    }

    public const int ChatFramingOverheadTokens = 64;

    /// <summary>
    /// Returns conservative, model-family-aware token-per-character estimation rates
    /// (empirical tokenizer rates plus ~20-25% safety margin).
    /// Unknown or legacy models retain conservative 1.10 CJK tokens/char.
    /// </summary>
    public static TokenEstimationRates GetTokenRatesForModel(string? modelName)
    {
        if (string.IsNullOrWhiteSpace(modelName))
        {
            return new TokenEstimationRates(1.10, 0.30, 0.20);
        }

        var normalized = modelName.Trim().ToLowerInvariant();
        // Gemma 2/3/4 (256k SentencePiece vocab; live gemma4:12b measured ~0.64 CJK, ~0.17 Latin -> +25% safety margin)
        if (normalized.Contains("gemma4", StringComparison.Ordinal) ||
            normalized.Contains("gemma3", StringComparison.Ordinal) ||
            normalized.Contains("gemma2", StringComparison.Ordinal) ||
            normalized.StartsWith("gemma:", StringComparison.Ordinal))
        {
            return new TokenEstimationRates(0.80, 0.25, 0.20);
        }

        // Large-vocab multilingual families (Qwen 2.5/3, DeepSeek, Gemini, GPT-4o, Claude)
        if (normalized.Contains("qwen3", StringComparison.Ordinal) ||
            normalized.Contains("qwen2.5", StringComparison.Ordinal) ||
            normalized.Contains("qwen2", StringComparison.Ordinal) ||
            normalized.Contains("deepseek", StringComparison.Ordinal) ||
            normalized.Contains("gemini", StringComparison.Ordinal) ||
            normalized.Contains("gpt-4", StringComparison.Ordinal) ||
            normalized.Contains("claude", StringComparison.Ordinal))
        {
            return new TokenEstimationRates(0.85, 0.28, 0.22);
        }

        // Unknown / legacy / smaller-vocab models (e.g., Llama 3, Mistral): conservative fallback
        return new TokenEstimationRates(1.10, 0.30, 0.20);
    }

    public static int EstimateTokenCount(string? text) => EstimateTokenCount(text, modelName: null);

    public static int EstimateTokenCount(string? text, string? modelName)
    {
        if (string.IsNullOrEmpty(text))
            return 0;

        return ChatFramingOverheadTokens + EstimateRawTextTokenCount(text, modelName);
    }

    /// <summary>
    /// Estimates tokens for raw text WITHOUT adding per-call chat framing overhead (+64),
    /// safe for summing multiple prompt fragments without double-counting framing tokens.
    /// </summary>
    public static int EstimateRawTextTokenCount(string? text, string? modelName = null)
    {
        if (string.IsNullOrEmpty(text))
            return 0;

        var rates = GetTokenRatesForModel(modelName);
        double estimate = 0;
        foreach (var ch in text)
        {
            if (IsCjkOrFullWidth(ch))
            {
                estimate += rates.CjkTokensPerChar;
            }
            else if (char.IsWhiteSpace(ch))
            {
                estimate += rates.WhitespaceTokensPerChar;
            }
            else
            {
                estimate += rates.LatinTokensPerChar;
            }
        }

        return (int)Math.Ceiling(estimate);
    }

    /// <summary>
    /// Single canonical effective context length resolver shared by runtime Ollama pre-flight checks,
    /// BatchContextBuilder, Consultation Mode, and Plot Growth scale estimation.
    /// NEVER treats a model's native theoretical context_length as Ollama's active num_ctx when unset.
    /// </summary>
    public static OllamaEffectiveContextResolution ResolveEffectiveContextLength(
        AppSettings settings,
        OllamaModelContextInfo? modelInfo,
        int? runningContextLength = null)
    {
        var loc = LocalizationService.Instance;
        var configured = settings.OllamaContextLength is > 0 ? settings.OllamaContextLength : null;
        var nativeMax = modelInfo?.NativeContextLength is > 0 ? modelInfo.NativeContextLength : null;
        var modelfileNumCtx = modelInfo?.ModelfileNumCtx is > 0 ? modelInfo.ModelfileNumCtx : null;
        var runningCtx = runningContextLength is > 0 ? runningContextLength : null;

        if (configured.HasValue)
        {
            if (nativeMax.HasValue && configured.Value > nativeMax.Value)
            {
                return new OllamaEffectiveContextResolution(
                    EffectiveContextLength: nativeMax.Value,
                    NativeContextLength: nativeMax,
                    UsedFallbackDefault: false,
                    Warning: loc.Format("Service.OllamaContextAboveNative", configured.Value, nativeMax.Value));
            }

            return new OllamaEffectiveContextResolution(
                EffectiveContextLength: configured.Value,
                NativeContextLength: nativeMax,
                UsedFallbackDefault: false,
                Warning: null);
        }

        if (runningCtx.HasValue)
        {
            var effective = nativeMax.HasValue ? Math.Min(runningCtx.Value, nativeMax.Value) : runningCtx.Value;
            return new OllamaEffectiveContextResolution(effective, nativeMax, UsedFallbackDefault: false, Warning: null);
        }

        if (modelfileNumCtx.HasValue)
        {
            var effective = nativeMax.HasValue ? Math.Min(modelfileNumCtx.Value, nativeMax.Value) : modelfileNumCtx.Value;
            return new OllamaEffectiveContextResolution(effective, nativeMax, UsedFallbackDefault: false, Warning: null);
        }

        var fallback = nativeMax.HasValue
            ? Math.Min(AppSettings.DefaultOllamaFallbackContextLength, nativeMax.Value)
            : AppSettings.DefaultOllamaFallbackContextLength;
        return new OllamaEffectiveContextResolution(fallback, nativeMax, UsedFallbackDefault: true, Warning: null);
    }

    private static bool IsCjkOrFullWidth(char ch) =>
        (ch >= '\u3000' && ch <= '\u30FF') || // CJK punctuation, Hiragana, Katakana
        (ch >= '\u4E00' && ch <= '\u9FFF') || // CJK Unified Ideographs
        (ch >= '\uAC00' && ch <= '\uD7AF') || // Hangul Syllables
        (ch >= '\uFF00' && ch <= '\uFFEF');   // Full-width forms

    public static string StripThinkBlocks(string content)
    {
        if (string.IsNullOrEmpty(content))
            return string.Empty;

        return ThinkBlockRegex().Replace(content, string.Empty).Trim();
    }

    public async Task<OllamaConnectionTestResult> TestConnectionAsync(AppSettings settings, CancellationToken ct = default)
    {
        var loc = LocalizationService.Instance;
        string baseUrl;
        try
        {
            baseUrl = NormalizeBaseUrl(settings.OllamaBaseUrl);
        }
        catch (Exception ex)
        {
            return new OllamaConnectionTestResult(false, null, [], ex.Message);
        }

        InvalidateModelInfoCache();

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(ConnectionProbeTimeoutSeconds));

        try
        {
            string? version = null;
            try
            {
                using var verResp = await _httpClient.GetAsync($"{baseUrl}/api/version", timeoutCts.Token);
                if (verResp.IsSuccessStatusCode)
                {
                    var verBody = await verResp.Content.ReadAsStringAsync(timeoutCts.Token);
                    using var doc = JsonDocument.Parse(verBody);
                    if (doc.RootElement.TryGetProperty("version", out var vProp) && vProp.ValueKind == JsonValueKind.String)
                    {
                        version = vProp.GetString();
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // Older Ollama servers may not expose /api/version; fall through to /api/tags
            }

            var models = await FetchModelsCoreAsync(baseUrl, timeoutCts.Token);
            var versionLabel = string.IsNullOrWhiteSpace(version) ? "?" : version;
            var msg = models.Count > 0
                ? loc.Format("Service.OllamaConnOkWithModels", baseUrl, versionLabel, models.Count)
                : loc.Format("Service.OllamaConnOkNoModels", baseUrl, versionLabel);

            return new OllamaConnectionTestResult(true, version, models, msg);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            var friendly = MapConnectionException(ex, baseUrl, ConnectionProbeTimeoutSeconds);
            return new OllamaConnectionTestResult(false, null, [], friendly);
        }
    }

    public async Task<IReadOnlyList<OllamaModelInfo>> ListModelsAsync(AppSettings settings, CancellationToken ct = default)
    {
        var baseUrl = NormalizeBaseUrl(settings.OllamaBaseUrl);
        InvalidateModelInfoCache();

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(ConnectionProbeTimeoutSeconds));

        try
        {
            return await FetchModelsCoreAsync(baseUrl, timeoutCts.Token);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(MapConnectionException(ex, baseUrl, ConnectionProbeTimeoutSeconds), ex);
        }
    }

    public async Task<OllamaModelContextInfo?> GetModelContextInfoAsync(
        AppSettings settings,
        string modelName,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(modelName))
            return null;

        var baseUrl = NormalizeBaseUrl(settings.OllamaBaseUrl);
        var cacheKey = $"{baseUrl}|{modelName.Trim()}";
        if (_modelContextCache.TryGetValue(cacheKey, out var cached))
        {
            return cached;
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(ConnectionProbeTimeoutSeconds));

        try
        {
            var payload = new JsonObject
            {
                ["model"] = modelName.Trim()
            };
            using var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/api/show")
            {
                Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json")
            };
            using var resp = await _httpClient.SendAsync(req, timeoutCts.Token);
            if (resp.StatusCode == HttpStatusCode.NotFound)
            {
                throw new InvalidOperationException(
                    LocalizationService.Instance.Format("Service.OllamaModelNotFound", modelName.Trim()));
            }
            if (!resp.IsSuccessStatusCode)
            {
                return null;
            }

            var body = await resp.Content.ReadAsStringAsync(timeoutCts.Token);
            var info = ParseModelContextInfo(body);
            _modelContextCache[cacheKey] = info;
            return info;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (InvalidOperationException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    public async Task<int?> GetRunningModelContextLengthAsync(
        AppSettings settings,
        string modelName,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(modelName))
            return null;

        var baseUrl = NormalizeBaseUrl(settings.OllamaBaseUrl);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(3));

        try
        {
            using var resp = await _httpClient.GetAsync($"{baseUrl}/api/ps", timeoutCts.Token);
            if (!resp.IsSuccessStatusCode)
            {
                return null;
            }

            var body = await resp.Content.ReadAsStringAsync(timeoutCts.Token);
            return ParseRunningModelContextLength(body, modelName.Trim());
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    internal static int? ParseRunningModelContextLength(string json, string modelName)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("models", out var models) || models.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            foreach (var item in models.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var name = item.TryGetProperty("name", out var np) && np.ValueKind == JsonValueKind.String ? np.GetString() : null;
                var model = item.TryGetProperty("model", out var mp) && mp.ValueKind == JsonValueKind.String ? mp.GetString() : null;
                var matched = string.Equals(name, modelName, StringComparison.OrdinalIgnoreCase)
                              || string.Equals(model, modelName, StringComparison.OrdinalIgnoreCase)
                              || (!modelName.Contains(':') && string.Equals(name, $"{modelName}:latest", StringComparison.OrdinalIgnoreCase));
                if (!matched) continue;

                if (item.TryGetProperty("context_length", out var ctxProp) &&
                    ctxProp.ValueKind == JsonValueKind.Number &&
                    ctxProp.TryGetInt32(out var ctxVal) &&
                    ctxVal > 0)
                {
                    return ctxVal;
                }
            }
        }
        catch
        {
            // Ignore malformed /api/ps payload
        }

        return null;
    }

    public async Task UnloadModelAsync(AppSettings settings, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(settings.OllamaModel))
            return;

        var baseUrl = NormalizeBaseUrl(settings.OllamaBaseUrl);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(ConnectionProbeTimeoutSeconds));

        var payload = new JsonObject
        {
            ["model"] = settings.OllamaModel.Trim(),
            ["messages"] = new JsonArray(),
            ["stream"] = false,
            ["keep_alive"] = 0
        };

        using var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/api/chat")
        {
            Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json")
        };
        using var resp = await _httpClient.SendAsync(req, timeoutCts.Token);
        resp.EnsureSuccessStatusCode();
    }

    public async Task<OllamaChatResult> GenerateChatAsync(
        AppSettings settings,
        OllamaChatRequest request,
        CancellationToken ct = default)
    {
        var loc = LocalizationService.Instance;
        var baseUrl = NormalizeBaseUrl(settings.OllamaBaseUrl);
        var model = (settings.OllamaModel ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(model))
        {
            throw new InvalidOperationException(loc.Get("Service.OllamaModelNotSelected"));
        }

        var timeoutSeconds = Math.Max(10, settings.OllamaTimeoutSeconds ?? AppSettings.DefaultOllamaTimeoutSeconds);

        // Pre-flight model context check: never silently truncate Story Bible or user instructions.
        var modelInfo = await GetModelContextInfoAsync(settings, model, ct);
        int? runningCtx = settings.OllamaContextLength is > 0
            ? null
            : await GetRunningModelContextLengthAsync(settings, model, ct);
        var estimatedPromptTokens = EstimateTokenCount(request.Prompt, model);

        var (effectiveContextLength, preflightWarning) = EvaluateContextBudget(
            settings,
            modelInfo,
            estimatedPromptTokens,
            runningCtx);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

        var result = await SendChatWithSchemaFallbackAsync(
            baseUrl,
            model,
            settings,
            request,
            effectiveContextLength,
            timeoutSeconds,
            ct,
            timeoutCts.Token);

        // Post-flight safety guard: if Ollama reports prompt_eval_count >= effectiveContextLength,
        // the server saturated or truncated input tokens -> never treat as a clean success!
        if (result.PromptEvalCount.HasValue &&
            effectiveContextLength > 0 &&
            result.PromptEvalCount.Value >= effectiveContextLength)
        {
            var nativeHint = modelInfo?.NativeContextLength is > 0
                ? loc.Format("Service.OllamaContextNativeHint", modelInfo.NativeContextLength.Value)
                : string.Empty;
            var msg = loc.Format(
                "Service.OllamaContextExceeded",
                result.PromptEvalCount.Value,
                effectiveContextLength,
                nativeHint);
            throw new OllamaContextOverflowException(msg, result.PromptEvalCount.Value, effectiveContextLength, modelInfo?.NativeContextLength);
        }

        var warnings = new List<string>();
        if (!string.IsNullOrWhiteSpace(preflightWarning))
        {
            warnings.Add(preflightWarning);
        }

        if (result.PromptEvalCount.HasValue &&
            effectiveContextLength > 0 &&
            result.PromptEvalCount.Value >= (int)(effectiveContextLength * 0.85) &&
            warnings.Count == 0)
        {
            warnings.Add(loc.Format(
                "Service.OllamaContextNearLimit",
                result.PromptEvalCount.Value,
                effectiveContextLength));
        }

        if (string.Equals(result.DoneReason, "length", StringComparison.OrdinalIgnoreCase))
        {
            warnings.Add(loc.Get("Service.OllamaOutputTruncatedLength"));
        }

        var combinedWarning = warnings.Count > 0 ? string.Join(" ", warnings) : null;
        return result with
        {
            EffectiveContextLength = effectiveContextLength,
            ContextWarning = combinedWarning
        };
    }

    private static (int EffectiveContextLength, string? Warning) EvaluateContextBudget(
        AppSettings settings,
        OllamaModelContextInfo? modelInfo,
        int estimatedPromptTokens,
        int? runningContextLength = null)
    {
        var loc = LocalizationService.Instance;
        var resolved = ResolveEffectiveContextLength(settings, modelInfo, runningContextLength);
        var effectiveCtx = resolved.EffectiveContextLength;
        var nativeMax = resolved.NativeContextLength;
        var warning = resolved.Warning;

        if (estimatedPromptTokens + MinOutputHeadroomTokens > effectiveCtx)
        {
            var nativeHint = nativeMax.HasValue
                ? loc.Format("Service.OllamaContextNativeHint", nativeMax.Value)
                : string.Empty;
            var msg = loc.Format(
                "Service.OllamaContextExceeded",
                estimatedPromptTokens,
                effectiveCtx,
                nativeHint);
            throw new OllamaContextOverflowException(msg, estimatedPromptTokens, effectiveCtx, nativeMax);
        }

        if (estimatedPromptTokens >= (int)(effectiveCtx * 0.80) && string.IsNullOrWhiteSpace(warning))
        {
            warning = loc.Format("Service.OllamaContextNearLimit", estimatedPromptTokens, effectiveCtx);
        }

        return (effectiveCtx, warning);
    }

    private async Task<OllamaChatResult> SendChatWithSchemaFallbackAsync(
        string baseUrl,
        string model,
        AppSettings settings,
        OllamaChatRequest request,
        int effectiveContextLength,
        int timeoutSeconds,
        CancellationToken callerCt,
        CancellationToken linkedCt)
    {
        var payload = BuildChatPayload(model, settings, request, useStrictSchema: !string.IsNullOrWhiteSpace(request.JsonSchema));

        try
        {
            return await SendChatCoreAsync(baseUrl, model, payload, request.Progress, effectiveContextLength, timeoutSeconds, callerCt, linkedCt);
        }
        catch (OllamaSchemaRejectedException) when (!string.IsNullOrWhiteSpace(request.JsonSchema))
        {
            // Fallback for older Ollama servers (<0.5) that support format="json" but not JSON Schema objects.
            var fallbackPayload = BuildChatPayload(model, settings, request, useStrictSchema: false);
            return await SendChatCoreAsync(baseUrl, model, fallbackPayload, request.Progress, effectiveContextLength, timeoutSeconds, callerCt, linkedCt);
        }
    }

    internal static JsonObject BuildChatPayload(
        string model,
        AppSettings settings,
        OllamaChatRequest request,
        bool useStrictSchema)
    {
        var payload = new JsonObject
        {
            ["model"] = model,
            ["messages"] = new JsonArray
            {
                new JsonObject
                {
                    ["role"] = "user",
                    ["content"] = request.Prompt
                }
            },
            ["stream"] = true
        };

        if (!string.IsNullOrWhiteSpace(request.JsonSchema))
        {
            if (useStrictSchema)
            {
                try
                {
                    var schemaNode = JsonNode.Parse(request.JsonSchema);
                    if (schemaNode is not null)
                    {
                        payload["format"] = schemaNode;
                    }
                    else
                    {
                        payload["format"] = "json";
                    }
                }
                catch
                {
                    payload["format"] = "json";
                }
            }
            else
            {
                payload["format"] = "json";
            }
        }

        var options = new JsonObject();
        if (settings.OllamaContextLength is > 0)
            options["num_ctx"] = settings.OllamaContextLength.Value;
        if (settings.OllamaTemperature.HasValue && double.IsFinite(settings.OllamaTemperature.Value))
            options["temperature"] = settings.OllamaTemperature.Value;
        if (settings.OllamaTopP.HasValue && double.IsFinite(settings.OllamaTopP.Value))
            options["top_p"] = settings.OllamaTopP.Value;
        if (settings.OllamaMaxTokens is > 0 or -1 or -2)
            options["num_predict"] = settings.OllamaMaxTokens.Value;

        if (options.Count > 0)
        {
            payload["options"] = options;
        }

        var keepAlive = !string.IsNullOrWhiteSpace(request.KeepAliveOverride)
            ? request.KeepAliveOverride.Trim()
            : settings.OllamaKeepAlive?.Trim();
        if (!string.IsNullOrWhiteSpace(keepAlive))
        {
            if (int.TryParse(keepAlive, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numericKeepAlive))
            {
                payload["keep_alive"] = numericKeepAlive;
            }
            else
            {
                payload["keep_alive"] = keepAlive;
            }
        }

        return payload;
    }

    private async Task<OllamaChatResult> SendChatCoreAsync(
        string baseUrl,
        string model,
        JsonObject payload,
        IProgress<OllamaGenerationProgress>? progress,
        int effectiveContextLength,
        int timeoutSeconds,
        CancellationToken callerCt,
        CancellationToken linkedCt)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/api/chat")
            {
                Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json")
            };

            using var resp = await _httpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, linkedCt);
            if (!resp.IsSuccessStatusCode)
            {
                var errBody = await resp.Content.ReadAsStringAsync(linkedCt);
                var extractedError = ExtractOllamaErrorMessage(errBody);

                if (resp.StatusCode == HttpStatusCode.BadRequest &&
                    payload.ContainsKey("format") &&
                    payload["format"] is JsonObject &&
                    (extractedError.Contains("format", StringComparison.OrdinalIgnoreCase) ||
                     extractedError.Contains("schema", StringComparison.OrdinalIgnoreCase) ||
                     extractedError.Contains("cannot unmarshal", StringComparison.OrdinalIgnoreCase)))
                {
                    throw new OllamaSchemaRejectedException(extractedError);
                }

                throw MapHttpError(resp.StatusCode, extractedError, model);
            }

            await using var stream = await resp.Content.ReadAsStreamAsync(linkedCt);
            using var reader = new StreamReader(stream, Encoding.UTF8);

            var contentBuilder = new StringBuilder();
            int chunkCount = 0;
            int? promptEvalCount = null;
            int? evalCount = null;
            string? doneReason = null;
            var lastProgressReport = Environment.TickCount64;

            while (true)
            {
                var line = await reader.ReadLineAsync(linkedCt);
                if (line is null)
                    break;

                if (string.IsNullOrWhiteSpace(line))
                    continue;

                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;

                if (root.TryGetProperty("error", out var errProp) && errProp.ValueKind == JsonValueKind.String)
                {
                    var errMsg = errProp.GetString() ?? string.Empty;
                    if (!string.IsNullOrWhiteSpace(errMsg))
                    {
                        throw MapHttpError(HttpStatusCode.InternalServerError, errMsg, model);
                    }
                }

                if (root.TryGetProperty("message", out var msgProp) &&
                    msgProp.ValueKind == JsonValueKind.Object &&
                    msgProp.TryGetProperty("content", out var contentProp) &&
                    contentProp.ValueKind == JsonValueKind.String)
                {
                    var piece = contentProp.GetString();
                    if (!string.IsNullOrEmpty(piece))
                    {
                        contentBuilder.Append(piece);
                        chunkCount++;
                        var now = Environment.TickCount64;
                        if (progress is not null && (chunkCount == 1 || now - lastProgressReport >= 150))
                        {
                            lastProgressReport = now;
                            progress.Report(new OllamaGenerationProgress(model, contentBuilder.Length, chunkCount));
                        }
                    }
                }

                if (root.TryGetProperty("prompt_eval_count", out var pec) && pec.TryGetInt32(out var pecVal))
                    promptEvalCount = pecVal;
                if (root.TryGetProperty("eval_count", out var ec) && ec.TryGetInt32(out var ecVal))
                    evalCount = ecVal;
                if (root.TryGetProperty("done_reason", out var dr) && dr.ValueKind == JsonValueKind.String)
                    doneReason = dr.GetString();

                if (root.TryGetProperty("done", out var doneProp) && doneProp.ValueKind == JsonValueKind.True)
                {
                    break;
                }
            }

            var finalContent = StripThinkBlocks(contentBuilder.ToString());
            if (string.IsNullOrWhiteSpace(finalContent))
            {
                throw new InvalidOperationException(LocalizationService.Instance.Get("Service.AiEmptyResponse"));
            }

            progress?.Report(new OllamaGenerationProgress(model, finalContent.Length, chunkCount));

            return new OllamaChatResult(
                finalContent,
                promptEvalCount,
                evalCount,
                doneReason,
                effectiveContextLength,
                ContextWarning: null);
        }
        catch (OllamaSchemaRejectedException)
        {
            throw;
        }
        catch (OperationCanceledException) when (callerCt.IsCancellationRequested)
        {
            throw new OperationCanceledException(LocalizationService.Instance.Get("Service.CliCanceled"), callerCt);
        }
        catch (OperationCanceledException ex)
        {
            throw new TimeoutException(
                LocalizationService.Instance.Format("Service.OllamaTimeout", timeoutSeconds), ex);
        }
        catch (InvalidOperationException)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            throw new InvalidOperationException(
                MapConnectionException(ex, baseUrl, timeoutSeconds), ex);
        }
    }

    private async Task<IReadOnlyList<OllamaModelInfo>> FetchModelsCoreAsync(string baseUrl, CancellationToken ct)
    {
        using var resp = await _httpClient.GetAsync($"{baseUrl}/api/tags", ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
        {
            var errMsg = ExtractOllamaErrorMessage(body);
            throw new InvalidOperationException(
                LocalizationService.Instance.Format("Service.OllamaApiError", (int)resp.StatusCode, errMsg));
        }

        var list = new List<OllamaModelInfo>();
        using var doc = JsonDocument.Parse(body);
        if (doc.RootElement.TryGetProperty("models", out var modelsProp) && modelsProp.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in modelsProp.EnumerateArray())
            {
                var name = item.TryGetProperty("name", out var nProp) && nProp.ValueKind == JsonValueKind.String
                    ? nProp.GetString()
                    : null;
                if (string.IsNullOrWhiteSpace(name))
                    continue;

                long size = item.TryGetProperty("size", out var sProp) && sProp.TryGetInt64(out var sVal) ? sVal : 0;
                string? paramSize = null;
                string? quant = null;
                string? family = null;
                if (item.TryGetProperty("details", out var details) && details.ValueKind == JsonValueKind.Object)
                {
                    if (details.TryGetProperty("parameter_size", out var ps) && ps.ValueKind == JsonValueKind.String)
                        paramSize = ps.GetString();
                    if (details.TryGetProperty("quantization_level", out var ql) && ql.ValueKind == JsonValueKind.String)
                        quant = ql.GetString();
                    if (details.TryGetProperty("family", out var fm) && fm.ValueKind == JsonValueKind.String)
                        family = fm.GetString();
                }

                list.Add(new OllamaModelInfo(name, size, paramSize, quant, family));
            }
        }

        return list.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    internal static OllamaModelContextInfo ParseModelContextInfo(string json)
    {
        int? nativeCtx = null;
        int? modelfileNumCtx = null;

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            if (root.TryGetProperty("model_info", out var modelInfo) && modelInfo.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in modelInfo.EnumerateObject())
                {
                    if (prop.Name.EndsWith(".context_length", StringComparison.OrdinalIgnoreCase) &&
                        prop.Value.ValueKind == JsonValueKind.Number &&
                        prop.Value.TryGetInt32(out var ctxVal) &&
                        ctxVal > 0)
                    {
                        nativeCtx = ctxVal;
                        break;
                    }
                }
            }

            if (root.TryGetProperty("parameters", out var paramsProp) && paramsProp.ValueKind == JsonValueKind.String)
            {
                var paramText = paramsProp.GetString();
                if (!string.IsNullOrWhiteSpace(paramText))
                {
                    var match = NumCtxParamRegex().Match(paramText);
                    if (match.Success && int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numCtxVal) && numCtxVal > 0)
                    {
                        modelfileNumCtx = numCtxVal;
                    }
                }
            }
        }
        catch
        {
            // Ignore malformed /api/show metadata
        }

        return new OllamaModelContextInfo(nativeCtx, modelfileNumCtx);
    }

    private static string ExtractOllamaErrorMessage(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
            return string.Empty;

        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var errProp) && errProp.ValueKind == JsonValueKind.String)
            {
                return errProp.GetString() ?? body.Trim();
            }
        }
        catch
        {
            // Non-JSON body
        }

        var trimmed = body.Trim();
        return trimmed.Length > 400 ? trimmed[..400] + "..." : trimmed;
    }

    private static InvalidOperationException MapHttpError(HttpStatusCode statusCode, string errorText, string model)
    {
        var loc = LocalizationService.Instance;
        var lower = errorText.ToLowerInvariant();

        if (statusCode == HttpStatusCode.NotFound ||
            (lower.Contains("model") && lower.Contains("not found")))
        {
            return new InvalidOperationException(loc.Format("Service.OllamaModelNotFound", model));
        }

        if (lower.Contains("out of memory") ||
            lower.Contains("requires more system memory") ||
            lower.Contains("unable to allocate") ||
            lower.Contains("cuda error") ||
            lower.Contains("vram") ||
            lower.Contains("not enough memory"))
        {
            return new InvalidOperationException(loc.Format("Service.OllamaOutOfMemory", errorText));
        }

        return new InvalidOperationException(loc.Format("Service.OllamaApiError", (int)statusCode, errorText));
    }

    private static string MapConnectionException(Exception ex, string baseUrl, int timeoutSeconds)
    {
        var loc = LocalizationService.Instance;
        if (ex is OperationCanceledException or TimeoutException)
        {
            return loc.Format("Service.OllamaTimeout", timeoutSeconds);
        }

        return loc.Format("Service.OllamaConnectionFailed", baseUrl, ex.Message);
    }

    private sealed class OllamaSchemaRejectedException(string message) : Exception(message);

    [GeneratedRegex(@"<think>[\s\S]*?</think>", RegexOptions.IgnoreCase)]
    private static partial Regex ThinkBlockRegex();

    [GeneratedRegex(@"(?im)^\s*num_ctx\s+(\d+)\b")]
    private static partial Regex NumCtxParamRegex();
}
