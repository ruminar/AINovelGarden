using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AINovelGarden.Models;

namespace AINovelGarden.Services;

public interface INanoBananaImageService
{
    Task<IllustrationGenerationResult> GenerateAsync(
        IllustrationGenerationRequest request,
        AppSettings settings,
        CancellationToken ct = default);
}

/// <summary>
/// Generates novel illustrations with Nano Banana using:
/// 1) Antigravity CLI (`agy`) built-in Nano Banana (`image-generator` subagent / `generate_image`)
///    running strictly on the user's Google AI Pro subscription quota inside an isolated job folder under data/cli-workspace/.
///    NEVER silently falls back to pay-as-you-go APIs.
/// 2) Nano Banana REST API (explicit opt-in pay-as-you-go mode only).
/// 3) Offline local placeholder renderer — for offline preview & workflow verification.
/// </summary>
public sealed class NanoBananaImageService : INanoBananaImageService
{
    private static readonly string[] ImageExtensions = [".png", ".jpg", ".jpeg", ".webp"];

    private const string ImageResultSchema = """
{
  "type": "object",
  "properties": {
    "saved_path": { "type": "string" },
    "notes": { "type": "string" }
  },
  "required": ["saved_path"]
}
""";

    private readonly PortablePathService _paths;
    private readonly AntigravityCliRunner _cliRunner;
    private readonly ISecretStore _secretStore;
    private readonly HttpClient _httpClient;

    public NanoBananaImageService(
        PortablePathService paths,
        AntigravityCliRunner cliRunner,
        ISecretStore secretStore,
        HttpClient? httpClient = null)
    {
        _paths = paths;
        _cliRunner = cliRunner;
        _secretStore = secretStore;
        _httpClient = httpClient ?? new HttpClient();
    }

    public async Task<IllustrationGenerationResult> GenerateAsync(
        IllustrationGenerationRequest request,
        AppSettings settings,
        CancellationToken ct = default)
    {
        if (!request.Slot.IsApproved)
        {
            return new IllustrationGenerationResult
            {
                Success = false,
                ErrorDetail = LocalizationService.Instance.Get("Service.ImageNotApproved")
            };
        }

        if (string.IsNullOrWhiteSpace(request.Slot.Prompt))
        {
            return new IllustrationGenerationResult
            {
                Success = false,
                ErrorDetail = LocalizationService.Instance.Get("Service.ImagePromptEmpty")
            };
        }

        return settings.ImageAiProvider switch
        {
            ImageAiProviderKind.AntigravityCliNanoBanana => await GenerateViaAntigravityCliAsync(request, settings, ct),
            ImageAiProviderKind.GeminiApiNanobanana => await GenerateViaGeminiApiAsync(request, settings, ct),
            ImageAiProviderKind.OfflinePlaceholder => await GenerateOfflinePlaceholderAsync(request, ct),
            _ => await GenerateViaAntigravityCliAsync(request, settings, ct)
        };
    }

    private async Task<IllustrationGenerationResult> GenerateViaAntigravityCliAsync(
        IllustrationGenerationRequest request,
        AppSettings settings,
        CancellationToken ct)
    {
        var jobDir = _paths.CreateIsolatedCliJobDirectory("nanobanana");
        var refsDir = Path.Combine(jobDir, "refs");
        var outputDir = Path.Combine(jobDir, "output");
        Directory.CreateDirectory(refsDir);
        Directory.CreateDirectory(outputDir);

        try
        {
            var stagedRefs = new List<(string RelativeRefPath, string AbsoluteRefPath, ResolvedReferenceAsset Ref)>();
            for (var i = 0; i < request.ReferenceAssets.Count; i++)
            {
                var r = request.ReferenceAssets[i];
                if (!File.Exists(r.AbsoluteImagePath))
                {
                    continue;
                }

                var ext = Path.GetExtension(r.AbsoluteImagePath);
                if (string.IsNullOrWhiteSpace(ext))
                {
                    ext = ".png";
                }

                var stagedName = $"ref_{i + 1}{ext.ToLowerInvariant()}";
                var dest = Path.Combine(refsDir, stagedName);
                File.Copy(r.AbsoluteImagePath, dest, overwrite: true);
                stagedRefs.Add(($"refs/{stagedName}", dest, r));
            }

            var expectedOutputFile = Path.Combine(outputDir, "generated.png");
            var composedPrompt = BuildNanoBananaPrompt(
                request,
                stagedRefs.Select(s => (s.RelativeRefPath, s.Ref.Asset)).ToList());

            var promptFile = Path.Combine(jobDir, "prompt.txt");
            await File.WriteAllTextAsync(promptFile, composedPrompt, new UTF8Encoding(false), ct);

            var startTime = DateTime.UtcNow.AddSeconds(-1);

            if (!string.IsNullOrWhiteSpace(settings.NanoBananaCustomCommandTemplate))
            {
                var refArgs = string.Join(" ", stagedRefs.Select(r => $"\"{r.AbsoluteRefPath}\""));
                var cmd = settings.NanoBananaCustomCommandTemplate
                    .Replace("{promptFile}", promptFile, StringComparison.OrdinalIgnoreCase)
                    .Replace("{outputDir}", outputDir, StringComparison.OrdinalIgnoreCase)
                    .Replace("{outputFile}", expectedOutputFile, StringComparison.OrdinalIgnoreCase)
                    .Replace("{aspectRatio}", request.Slot.AspectRatio, StringComparison.OrdinalIgnoreCase)
                    .Replace("{refArgs}", refArgs, StringComparison.OrdinalIgnoreCase);

                var shell = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe";
                var customRes = await _cliRunner.RunRawProcessAsync(
                    shell,
                    ["/d", "/s", "/c", cmd],
                    stdinText: null,
                    workingDirectory: jobDir,
                    timeoutSeconds: Math.Max(60, settings.AiTimeoutSeconds),
                    stripApiKeys: true,
                    ct: ct);

                var foundCustom = FindNewlyGeneratedImageInJobDir(jobDir, refsDir, startTime);
                if (foundCustom is not null)
                {
                    return SaveGeneratedImageToEpisode(request, foundCustom, "Nano Banana (カスタムCLI)");
                }

                return new IllustrationGenerationResult
                {
                    Success = false,
                    ErrorDetail = LocalizationService.Instance.Format("Service.ImageCustomCmdFailed", customRes.ExitCode, $"{customRes.RawStdErr}\n{customRes.RawStdOut}".Trim())
                };
            }

            var agyInstruction = BuildAntigravityImageAgentPrompt(request, composedPrompt, stagedRefs, expectedOutputFile);

            var cliRes = await _cliRunner.RunPromptAsync(
                settings,
                agyInstruction,
                new AntigravityRunOptions
                {
                    ModelOverride = settings.AntigravityImageCliModel,
                    IsolatedWorkingDirectory = jobDir,
                    TextOnlyStrictMode = false,
                    AllowImageGenerationTools = true,
                    JsonSchemaContent = ImageResultSchema,
                    TimeoutSecondsOverride = Math.Max(180, settings.AiTimeoutSeconds)
                },
                ct);

            if (!cliRes.Success)
            {
                return new IllustrationGenerationResult
                {
                    Success = false,
                    ErrorDetail = cliRes.ErrorMessage
                                  ?? LocalizationService.Instance.Format("Service.ImageCliFailed", LocalizationService.Instance.Get("Service.CliNoResponse"))
                };
            }

            var generatedPath = File.Exists(expectedOutputFile)
                ? expectedOutputFile
                : FindNewlyGeneratedImageInJobDir(jobDir, refsDir, startTime);

            if (generatedPath is null)
            {
                generatedPath = TryExtractReportedImagePath(cliRes.StructuredOutputJson)
                                ?? TryExtractReportedImagePath(cliRes.ResponseText);
            }

            if (generatedPath is not null && File.Exists(generatedPath))
            {
                return SaveGeneratedImageToEpisode(request, generatedPath, "Nano Banana (Antigravity CLI サブスク枠)");
            }

            return new IllustrationGenerationResult
            {
                Success = false,
                ErrorDetail = $"{LocalizationService.Instance.Get("Service.ImageCliNoFile")}\n{Truncate(cliRes.ResponseText + " " + cliRes.RawStdErr, 350)}".Trim()
            };
        }
        finally
        {
            try
            {
                if (Directory.Exists(jobDir))
                {
                    Directory.Delete(jobDir, recursive: true);
                }
            }
            catch
            {
                // Best-effort cleanup
            }
        }
    }

    private static string BuildAntigravityImageAgentPrompt(
        IllustrationGenerationRequest request,
        string composedPrompt,
        IReadOnlyList<(string RelativeRefPath, string AbsoluteRefPath, ResolvedReferenceAsset Ref)> stagedRefs,
        string expectedOutputFile)
    {
        var loc = LocalizationService.Instance;
        var refsSection = string.Empty;
        if (stagedRefs.Count > 0)
        {
            var sb = new StringBuilder();
            foreach (var (relPath, absPath, r) in stagedRefs)
            {
                var hint = $"{r.Asset.PromptHint} {r.Asset.Description}".Trim();
                sb.AppendLine(loc.FormatPrompt("Image.AgentRefLine", absPath, relPath, r.Asset.Name, r.Asset.CategoryDisplayName, hint));
            }
            refsSection = loc.FormatPrompt("Image.AgentRefsSection", sb.ToString().TrimEnd());
        }

        return loc.FormatPrompt(
            "Image.AgentWrapper",
            expectedOutputFile,
            NormalizeAspectRatio(request.Slot.AspectRatio),
            refsSection,
            composedPrompt,
            expectedOutputFile.Replace("\\", "\\\\"));
    }

    public static string? TryExtractReportedImagePath(string? jsonOrText)
    {
        if (string.IsNullOrWhiteSpace(jsonOrText))
            return null;

        var json = NovelAiService.ExtractJsonBlock(jsonOrText);
        if (!string.IsNullOrWhiteSpace(json))
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                    doc.RootElement.TryGetProperty("saved_path", out var pathProp) &&
                    pathProp.ValueKind == JsonValueKind.String)
                {
                    var candidate = pathProp.GetString()?.Trim();
                    if (!string.IsNullOrWhiteSpace(candidate) &&
                        File.Exists(candidate) &&
                        ImageExtensions.Contains(Path.GetExtension(candidate), StringComparer.OrdinalIgnoreCase))
                    {
                        return candidate;
                    }
                }
            }
            catch
            {
                // Ignore invalid JSON
            }
        }

        return null;
    }

    private async Task<IllustrationGenerationResult> GenerateViaGeminiApiAsync(
        IllustrationGenerationRequest request,
        AppSettings settings,
        CancellationToken ct)
    {
        var apiKey = _secretStore.GetSecret(SecretKeys.NanoBananaApiKey)
                     ?? _secretStore.GetSecret(SecretKeys.GeminiApiKey)
                     ?? Environment.GetEnvironmentVariable("NANOBANANA_API_KEY")
                     ?? Environment.GetEnvironmentVariable("GEMINI_API_KEY");

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return new IllustrationGenerationResult
            {
                Success = false,
                ErrorDetail = LocalizationService.Instance.Get("Service.ImageApiNoKey")
            };
        }

        var model = string.IsNullOrWhiteSpace(settings.NanoBananaApiModel)
            ? "gemini-3.1-flash-image-preview"
            : settings.NanoBananaApiModel.Trim();

        var refLabels = new List<(string Label, ReferenceAsset Asset)>();
        var parts = new List<object>();

        for (var i = 0; i < request.ReferenceAssets.Count; i++)
        {
            var r = request.ReferenceAssets[i];
            if (!File.Exists(r.AbsoluteImagePath))
                continue;

            var bytes = await File.ReadAllBytesAsync(r.AbsoluteImagePath, ct);
            var mime = GetMimeType(r.AbsoluteImagePath);
            refLabels.Add((LocalizationService.Instance.FormatPrompt("Image.AttachmentLabel", i + 1), r.Asset));
            parts.Add(new
            {
                inlineData = new
                {
                    mimeType = mime,
                    data = Convert.ToBase64String(bytes)
                }
            });
        }

        var promptText = BuildNanoBananaPrompt(request, refLabels);
        parts.Insert(0, new { text = promptText });

        var payload = new
        {
            contents = new[]
            {
                new
                {
                    role = "user",
                    parts
                }
            },
            generationConfig = new
            {
                responseModalities = new[] { "TEXT", "IMAGE" },
                imageConfig = new
                {
                    aspectRatio = NormalizeAspectRatio(request.Slot.AspectRatio)
                }
            }
        };

        var url = $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(model)}:generateContent";
        using var httpReq = new HttpRequestMessage(HttpMethod.Post, url);
        httpReq.Headers.Add("x-goog-api-key", apiKey);
        httpReq.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(Math.Max(60, settings.AiTimeoutSeconds)));

        using var resp = await _httpClient.SendAsync(httpReq, cts.Token);
        var body = await resp.Content.ReadAsStringAsync(cts.Token);
        if (!resp.IsSuccessStatusCode)
        {
            return new IllustrationGenerationResult
            {
                Success = false,
                ErrorDetail = LocalizationService.Instance.Format("Service.ImageApiHttpError", (int)resp.StatusCode, Truncate(body, 400))
            };
        }

        using var doc = JsonDocument.Parse(body);
        if (doc.RootElement.TryGetProperty("candidates", out var candidates) && candidates.GetArrayLength() > 0)
        {
            var contentParts = candidates[0].GetProperty("content").GetProperty("parts");
            foreach (var part in contentParts.EnumerateArray())
            {
                if (part.TryGetProperty("inlineData", out var inlineData) &&
                    inlineData.TryGetProperty("data", out var dataProp))
                {
                    var b64 = dataProp.GetString();
                    var mime = inlineData.TryGetProperty("mimeType", out var mimeProp)
                        ? mimeProp.GetString() ?? "image/png"
                        : "image/png";

                    if (!string.IsNullOrWhiteSpace(b64))
                    {
                        var imgBytes = Convert.FromBase64String(b64);
                        var ext = mime switch
                        {
                            "image/jpeg" => ".jpg",
                            "image/webp" => ".webp",
                            _ => ".png"
                        };

                        return SaveGeneratedBytesToEpisode(request, imgBytes, ext, $"Nano Banana API ({model})");
                    }
                }
            }
        }

        return new IllustrationGenerationResult
        {
            Success = false,
            ErrorDetail = LocalizationService.Instance.Get("Service.ImageApiNoImage")
        };
    }

    private Task<IllustrationGenerationResult> GenerateOfflinePlaceholderAsync(
        IllustrationGenerationRequest request,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        var (width, height) = GetDimensionsForAspectRatio(request.Slot.AspectRatio);
        byte[] pngBytes;

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is not null &&
            !dispatcher.HasShutdownStarted &&
            !dispatcher.HasShutdownFinished &&
            dispatcher.Thread.IsAlive &&
            !dispatcher.CheckAccess())
        {
            pngBytes = dispatcher.Invoke(() => RenderPlaceholderPng(request, width, height));
        }
        else
        {
            pngBytes = RenderPlaceholderPng(request, width, height);
        }

        var result = SaveGeneratedBytesToEpisode(request, pngBytes, ".png", LocalizationService.Instance.Get("Service.ImagePlaceholderSource"));
        return Task.FromResult(result);
    }

    private static byte[] RenderPlaceholderPng(IllustrationGenerationRequest request, int width, int height)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var bgBrush = new LinearGradientBrush(
                Color.FromRgb(245, 242, 235),
                Color.FromRgb(235, 244, 240),
                45);
            dc.DrawRectangle(bgBrush, null, new Rect(0, 0, width, height));

            var borderPen = new Pen(new SolidColorBrush(Color.FromRgb(45, 106, 91)), 6);
            dc.DrawRoundedRectangle(Brushes.White, borderPen, new Rect(32, 32, width - 64, height - 64), 20, 20);

            var typefaceBold = new Typeface(new FontFamily("Yu Gothic UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
            var typefaceReg = new Typeface(new FontFamily("Yu Gothic UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

            var badgeText = new FormattedText(
                $"📖 {LocalizationService.Instance.Format("Service.ImagePlaceholderHeader", request.Slot.AspectRatio)}",
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                typefaceBold,
                22,
                new SolidColorBrush(Color.FromRgb(45, 106, 91)),
                1.0);
            dc.DrawText(badgeText, new Point(64, 68));

            var titleText = new FormattedText(
                string.IsNullOrWhiteSpace(request.Slot.Title) ? request.Slot.Id : request.Slot.Title,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                typefaceBold,
                34,
                new SolidColorBrush(Color.FromRgb(30, 36, 43)),
                1.0)
            {
                MaxTextWidth = width - 128,
                MaxTextHeight = 100
            };
            dc.DrawText(titleText, new Point(64, 114));

            var promptText = new FormattedText(
                LocalizationService.Instance.Format("Service.ImagePlaceholderPrompt", request.Slot.Prompt),
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                typefaceReg,
                20,
                new SolidColorBrush(Color.FromRgb(71, 85, 105)),
                1.0)
            {
                MaxTextWidth = width - 128,
                MaxTextHeight = height - 300
            };
            dc.DrawText(promptText, new Point(64, 195));

            var refsSummary = request.ReferenceAssets.Count == 0
                ? LocalizationService.Instance.Get("Service.ImagePlaceholderRefsNone")
                : LocalizationService.Instance.Format("Service.ImagePlaceholderRefs", string.Join(" / ", request.ReferenceAssets.Select(r => r.Asset.Name)));

            var footerText = new FormattedText(
                refsSummary,
                CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight,
                typefaceReg,
                18,
                new SolidColorBrush(Color.FromRgb(100, 116, 139)),
                1.0)
            {
                MaxTextWidth = width - 128
            };
            dc.DrawText(footerText, new Point(64, height - 92));
        }

        var rtb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    private IllustrationGenerationResult SaveGeneratedImageToEpisode(
        IllustrationGenerationRequest request,
        string sourceFilePath,
        string sourceLabel)
    {
        var ext = Path.GetExtension(sourceFilePath);
        if (string.IsNullOrWhiteSpace(ext))
            ext = ".png";
        var bytes = File.ReadAllBytes(sourceFilePath);
        return SaveGeneratedBytesToEpisode(request, bytes, ext.ToLowerInvariant(), sourceLabel);
    }

    private IllustrationGenerationResult SaveGeneratedBytesToEpisode(
        IllustrationGenerationRequest request,
        byte[] imageBytes,
        string extension,
        string sourceLabel)
    {
        var imagesDir = Path.Combine(request.EpisodeFolderAbsolutePath, "images");
        Directory.CreateDirectory(imagesDir);

        var versionNum = request.Slot.Versions.Count + 1;
        var safeSlotId = PortablePathService.SanitizePathSegment(request.Slot.Id, "ill");
        var fileName = $"{safeSlotId}_v{versionNum}{extension}";
        var fullPath = Path.Combine(imagesDir, fileName);
        File.WriteAllBytes(fullPath, imageBytes);

        var relPath = _paths.ToPortableRelativePath(request.EpisodeFolderAbsolutePath, fullPath);
        return new IllustrationGenerationResult
        {
            Success = true,
            RelativeImagePath = relPath,
            AbsoluteImagePath = fullPath,
            SourceLabel = sourceLabel,
            Message = LocalizationService.Instance.Format("Service.ImageGeneratedMsg", fileName)
        };
    }

    public static string BuildNanoBananaPrompt(
        IllustrationGenerationRequest request,
        IReadOnlyList<(string Label, ReferenceAsset Asset)> references)
    {
        var loc = LocalizationService.Instance;
        var artStyleLine = !string.IsNullOrWhiteSpace(request.ArtStyleHint)
            ? loc.FormatPrompt("Image.ArtStyleLine", request.ArtStyleHint)
            : string.Empty;

        var refsSection = string.Empty;
        if (references.Count > 0)
        {
            var sb = new StringBuilder();
            foreach (var (label, asset) in references)
            {
                var details = $"{asset.PromptHint} {asset.Description}".Trim();
                sb.AppendLine(loc.FormatPrompt("Image.ReferenceLine", label, asset.Name, asset.CategoryDisplayName, details));
            }
            refsSection = loc.FormatPrompt("Image.ReferencesSection", sb.ToString().TrimEnd());
        }

        return loc.FormatPrompt(
            "Image.NanoBananaPrompt",
            artStyleLine,
            NormalizeAspectRatio(request.Slot.AspectRatio),
            refsSection,
            request.Slot.Prompt.Trim());
    }

    private static string? FindNewlyGeneratedImageInJobDir(string jobDir, string refsDir, DateTime startedUtc)
    {
        var refsPrefix = Path.GetFullPath(refsDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return Directory.EnumerateFiles(jobDir, "*.*", SearchOption.AllDirectories)
            .Where(f => !Path.GetFullPath(f).StartsWith(refsPrefix, StringComparison.OrdinalIgnoreCase))
            .Where(f => ImageExtensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
            .Where(f => File.GetLastWriteTimeUtc(f) >= startedUtc)
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault();
    }

    public static string GetMimeType(string filePath) => Path.GetExtension(filePath).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" => "image/jpeg",
        ".webp" => "image/webp",
        ".gif" => "image/gif",
        _ => "image/png"
    };

    private static string NormalizeAspectRatio(string? ratio) => ratio?.Trim() switch
    {
        "1:1" or "16:9" or "9:16" or "4:3" or "3:4" or "3:2" or "2:3" => ratio.Trim(),
        _ => "16:9"
    };

    private static (int Width, int Height) GetDimensionsForAspectRatio(string? ratio) => ratio?.Trim() switch
    {
        "1:1" => (1024, 1024),
        "4:3" => (1200, 900),
        "3:4" => (900, 1200),
        "9:16" => (720, 1280),
        "3:2" => (1200, 800),
        "2:3" => (800, 1200),
        _ => (1280, 720)
    };

    private static string Truncate(string s, int max) =>
        string.IsNullOrEmpty(s) || s.Length <= max ? s : s[..max] + "...";
}
