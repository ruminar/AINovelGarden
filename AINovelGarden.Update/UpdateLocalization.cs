using System.Globalization;
using System.Reflection;
using System.Text.Json;

namespace AINovelGarden.Update;

/// <summary>
/// Lightweight, zero-reflection embedded JSON localization for AINovelGarden.Update and AINovelGarden.Launcher.
/// Loads only English fallback and the active language dictionary.
/// </summary>
public static class UpdateLocalization
{
    public const string SystemSettingValue = "system";
    public const string FallbackLanguageCode = "en";

    public static readonly IReadOnlyList<string> SupportedLanguageCodes =
    [
        "ja",
        "en",
        "zh-CN",
        "zh-TW",
        "ko",
        "de",
        "fr",
        "es",
        "pt-BR",
        "ru"
    ];

    private static readonly HashSet<string> SupportedSet = new(SupportedLanguageCodes, StringComparer.OrdinalIgnoreCase);
    private static readonly object Sync = new();

    private static Dictionary<string, string>? _fallbackDict;
    private static Dictionary<string, string>? _activeDict;
    private static string _currentLanguageCode = FallbackLanguageCode;
    private static bool _initialized;

    public static string CurrentLanguageCode
    {
        get
        {
            EnsureInitialized();
            return _currentLanguageCode;
        }
    }

    public static string ResolveLanguageCode(string? configuredSetting, CultureInfo? osCulture = null)
    {
        if (!string.IsNullOrWhiteSpace(configuredSetting) &&
            !string.Equals(configuredSetting.Trim(), SystemSettingValue, StringComparison.OrdinalIgnoreCase))
        {
            var normalized = NormalizeToSupported(configuredSetting.Trim());
            if (normalized is not null)
            {
                return normalized;
            }
            return FallbackLanguageCode;
        }

        var culture = osCulture ?? CultureInfo.CurrentUICulture;
        return ResolveCultureToSupported(culture);
    }

    private static string ResolveCultureToSupported(CultureInfo? culture)
    {
        if (culture is null || string.IsNullOrWhiteSpace(culture.Name))
        {
            return FallbackLanguageCode;
        }

        // Exact match first (e.g., zh-CN, zh-TW, pt-BR)
        var exact = NormalizeToSupported(culture.Name);
        if (exact is not null)
        {
            return exact;
        }

        var name = culture.Name;
        var iso = culture.TwoLetterISOLanguageName;

        // Chinese script and regional mapping
        if (string.Equals(iso, "zh", StringComparison.OrdinalIgnoreCase))
        {
            if (name.Contains("Hant", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith("-TW", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith("-HK", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith("-MO", StringComparison.OrdinalIgnoreCase))
            {
                return "zh-TW";
            }
            return "zh-CN";
        }

        // Portuguese mapping
        if (string.Equals(iso, "pt", StringComparison.OrdinalIgnoreCase))
        {
            return "pt-BR";
        }

        // Two-letter ISO language match (ja, en, ko, de, fr, es, ru)
        var byIso = NormalizeToSupported(iso);
        if (byIso is not null)
        {
            return byIso;
        }

        return FallbackLanguageCode;
    }

    private static string? NormalizeToSupported(string candidate)
    {
        if (!SupportedSet.Contains(candidate))
        {
            return null;
        }

        foreach (var code in SupportedLanguageCodes)
        {
            if (string.Equals(code, candidate, StringComparison.OrdinalIgnoreCase))
            {
                return code;
            }
        }

        return null;
    }

    public static void SetLanguage(string? configuredSetting, CultureInfo? osCulture = null)
    {
        var resolved = ResolveLanguageCode(configuredSetting, osCulture);
        lock (Sync)
        {
            _fallbackDict ??= LoadDictionary(FallbackLanguageCode);
            if (_initialized && string.Equals(_currentLanguageCode, resolved, StringComparison.Ordinal))
            {
                return;
            }

            _currentLanguageCode = resolved;
            _activeDict = string.Equals(resolved, FallbackLanguageCode, StringComparison.Ordinal)
                ? _fallbackDict
                : LoadDictionary(resolved);
            _initialized = true;
        }
    }

    /// <summary>
    /// Reads optional "UiLanguage" from <root>/data/config/settings.json if available, otherwise falls back to OS language.
    /// </summary>
    public static void InitializeFromInstallationRoot(string? rootDirectory, CultureInfo? osCulture = null)
    {
        string? configured = null;
        if (!string.IsNullOrWhiteSpace(rootDirectory))
        {
            try
            {
                var settingsPath = Path.Combine(rootDirectory, "data", "config", "settings.json");
                if (File.Exists(settingsPath))
                {
                    var info = new FileInfo(settingsPath);
                    if (info.Length > 0 && info.Length <= 2 * 1024 * 1024)
                    {
                        using var stream = File.OpenRead(settingsPath);
                        using var doc = JsonDocument.Parse(stream);
                        if (doc.RootElement.ValueKind == JsonValueKind.Object)
                        {
                            foreach (var prop in doc.RootElement.EnumerateObject())
                            {
                                if (string.Equals(prop.Name, "UiLanguage", StringComparison.OrdinalIgnoreCase) &&
                                    prop.Value.ValueKind == JsonValueKind.String)
                                {
                                    configured = prop.Value.GetString();
                                    break;
                                }
                            }
                        }
                    }
                }
            }
            catch
            {
                // Best-effort settings read for launcher/updater; fall back to OS UI language
            }
        }

        SetLanguage(configured, osCulture);
    }

    public static string Get(string key)
    {
        EnsureInitialized();
        if (_activeDict is not null && _activeDict.TryGetValue(key, out var val) && !string.IsNullOrEmpty(val))
        {
            return val;
        }

        if (_fallbackDict is not null && _fallbackDict.TryGetValue(key, out var fallback) && !string.IsNullOrEmpty(fallback))
        {
            return fallback;
        }

        return key;
    }

    public static string Format(string key, params object[] args)
    {
        var template = Get(key);
        if (args.Length == 0)
        {
            return template;
        }

        try
        {
            return string.Format(CultureInfo.CurrentCulture, template, args);
        }
        catch (FormatException)
        {
            var fallback = _fallbackDict is not null && _fallbackDict.TryGetValue(key, out var fb) ? fb : template;
            try
            {
                return string.Format(CultureInfo.InvariantCulture, fallback, args);
            }
            catch
            {
                return template;
            }
        }
    }

    private static void EnsureInitialized()
    {
        if (_initialized) return;
        SetLanguage(SystemSettingValue);
    }

    internal static Dictionary<string, string> LoadDictionary(string languageCode)
    {
        var assembly = typeof(UpdateLocalization).Assembly;
        var resourceName = $"AINovelGarden.Update.Localization.{languageCode}.json";
        using var stream = assembly.GetManifestResourceStream(resourceName);
        if (stream is null)
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }

        return JsonSerializer.Deserialize(stream, UpdateJsonContext.Web.DictionaryStringString)
               ?? new Dictionary<string, string>(StringComparer.Ordinal);
    }
}
