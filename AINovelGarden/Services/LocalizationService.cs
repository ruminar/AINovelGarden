using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using AINovelGarden.Models;
using AINovelGarden.Update;

namespace AINovelGarden.Services;

public sealed record SupportedLanguageInfo(string Code, string NativeName);

/// <summary>
/// Central localization manager for AINovelGarden UI strings and AI prompt templates.
/// - Loads ONLY English fallback + active UI language at startup (zero reflection via AppJsonContext).
/// - Lazy-loads AI prompt templates on first AI call only.
/// - Supports live in-app switching without restarting via INotifyPropertyChanged ("Item[]") and LanguageChanged.
/// </summary>
public sealed partial class LocalizationService : INotifyPropertyChanged
{
    public const string SystemSettingValue = UpdateLocalization.SystemSettingValue;
    public const string FallbackLanguageCode = UpdateLocalization.FallbackLanguageCode;

    public static readonly IReadOnlyList<SupportedLanguageInfo> SupportedLanguages =
    [
        new("ja", "日本語"),
        new("en", "English"),
        new("zh-CN", "简体中文"),
        new("zh-TW", "繁體中文"),
        new("ko", "한국어"),
        new("de", "Deutsch"),
        new("fr", "Français"),
        new("es", "Español"),
        new("pt-BR", "Português (Brasil)"),
        new("ru", "Русский")
    ];

    public static LocalizationService Instance { get; } = new();

    private readonly object _sync = new();
    private readonly Assembly _assembly = typeof(LocalizationService).Assembly;

    private Dictionary<string, string> _uiFallback = new(StringComparer.Ordinal);
    private Dictionary<string, string> _uiActive = new(StringComparer.Ordinal);
    private Dictionary<string, string>? _promptFallback;
    private Dictionary<string, string>? _promptActive;
    private string? _loadedPromptActiveCode;

    private readonly HashSet<string> _loadedUiLanguageCodes = new(StringComparer.Ordinal);
    private readonly HashSet<string> _loadedPromptLanguageCodes = new(StringComparer.Ordinal);

    private string _configuredLanguage = SystemSettingValue;
    private string _currentLanguageCode = FallbackLanguageCode;

    public event PropertyChangedEventHandler? PropertyChanged;
    public event EventHandler<string>? LanguageChanged;

    private LocalizationService()
    {
        ApplyLanguage(SystemSettingValue, notify: false);
    }

    public string ConfiguredLanguage => _configuredLanguage;
    public string CurrentLanguageCode => _currentLanguageCode;

    /// <summary>
    /// Diagnostic helper (used by tests) to verify only active + English fallback dictionaries were loaded.
    /// </summary>
    internal IReadOnlyCollection<string> LoadedUiLanguageCodes
    {
        get { lock (_sync) return _loadedUiLanguageCodes.ToArray(); }
    }

    internal IReadOnlyCollection<string> LoadedPromptLanguageCodes
    {
        get { lock (_sync) return _loadedPromptLanguageCodes.ToArray(); }
    }

    public string this[string key] => Get(key);

    public static string ResolveLanguageCode(string? configuredSetting, CultureInfo? osCulture = null) =>
        UpdateLocalization.ResolveLanguageCode(configuredSetting, osCulture);

    public static string GetNativeName(string languageCode)
    {
        foreach (var info in SupportedLanguages)
        {
            if (string.Equals(info.Code, languageCode, StringComparison.OrdinalIgnoreCase))
            {
                return info.NativeName;
            }
        }
        return languageCode;
    }

    public void ApplyLanguage(string? configuredSetting, CultureInfo? osCulture = null) =>
        ApplyLanguage(configuredSetting, osCulture, notify: true);

    private void ApplyLanguage(string? configuredSetting, CultureInfo? osCulture = null, bool notify = true)
    {
        var normalizedConfigured = string.IsNullOrWhiteSpace(configuredSetting)
            ? SystemSettingValue
            : configuredSetting.Trim();
        var resolved = ResolveLanguageCode(normalizedConfigured, osCulture);

        bool changed;
        lock (_sync)
        {
            if (_uiFallback.Count == 0)
            {
                _uiFallback = LoadEmbeddedDictionary("ui", FallbackLanguageCode);
                _loadedUiLanguageCodes.Add(FallbackLanguageCode);
            }

            changed = !string.Equals(_currentLanguageCode, resolved, StringComparison.Ordinal) ||
                      !string.Equals(_configuredLanguage, normalizedConfigured, StringComparison.Ordinal);

            _configuredLanguage = normalizedConfigured;

            if (!string.Equals(_currentLanguageCode, resolved, StringComparison.Ordinal) || _uiActive.Count == 0)
            {
                _currentLanguageCode = resolved;
                if (string.Equals(resolved, FallbackLanguageCode, StringComparison.Ordinal))
                {
                    _uiActive = _uiFallback;
                }
                else
                {
                    _uiActive = LoadEmbeddedDictionary("ui", resolved);
                    _loadedUiLanguageCodes.Add(resolved);
                }

                // Clear active prompt cache so next AI call lazy-loads the newly selected language
                _promptActive = null;
                _loadedPromptActiveCode = null;
            }
        }

        UpdateLocalization.SetLanguage(resolved, osCulture);

        if (notify && changed)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CurrentLanguageCode)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ConfiguredLanguage)));
            LanguageChanged?.Invoke(this, resolved);
        }
    }

    public string Get(string key)
    {
        if (string.IsNullOrEmpty(key)) return string.Empty;

        lock (_sync)
        {
            if (_uiActive.TryGetValue(key, out var val) && !string.IsNullOrEmpty(val))
            {
                return val;
            }

            if (_uiFallback.TryGetValue(key, out var fallback) && !string.IsNullOrEmpty(fallback))
            {
                return fallback;
            }
        }

        return key;
    }

    public string Format(string key, params object[] args)
    {
        var template = Get(key);
        if (args.Length == 0)
        {
            return template;
        }

        try
        {
            return string.Format(GetCultureForActiveLanguage(), template, args);
        }
        catch (FormatException)
        {
            string fallback;
            lock (_sync)
            {
                fallback = _uiFallback.TryGetValue(key, out var fb) ? fb : template;
            }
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

    /// <summary>
    /// Lazy-loads AI prompt templates on first use, loading only English fallback and the active language.
    /// </summary>
    public string GetPrompt(string key)
    {
        if (string.IsNullOrEmpty(key)) return string.Empty;

        lock (_sync)
        {
            EnsurePromptsLoadedLocked();

            if (_promptActive is not null && _promptActive.TryGetValue(key, out var val) && !string.IsNullOrEmpty(val))
            {
                return val;
            }

            if (_promptFallback is not null && _promptFallback.TryGetValue(key, out var fallback) && !string.IsNullOrEmpty(fallback))
            {
                return fallback;
            }
        }

        return key;
    }

    public string FormatPrompt(string key, params object[] args)
    {
        var template = GetPrompt(key);
        if (args.Length == 0)
        {
            return template;
        }

        // Replace only indexed placeholders {0}, {1}, ... so literal JSON braces and {{ILLUSTRATION:...}}
        // inside prompt templates never collide with string.Format syntax, and user content is never re-parsed.
        return PromptPlaceholderRegex().Replace(template, m =>
        {
            var idx = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            return idx >= 0 && idx < args.Length
                ? Convert.ToString(args[idx], GetCultureForActiveLanguage()) ?? string.Empty
                : m.Value;
        });
    }

    [GeneratedRegex(@"(?<!\{)\{(\d+)\}(?!\})")]
    private static partial Regex PromptPlaceholderRegex();

    public CultureInfo GetCultureForActiveLanguage()
    {
        try
        {
            return CultureInfo.GetCultureInfo(_currentLanguageCode);
        }
        catch
        {
            return CultureInfo.InvariantCulture;
        }
    }

    private void EnsurePromptsLoadedLocked()
    {
        if (_promptFallback is null)
        {
            _promptFallback = LoadEmbeddedDictionary("prompts", FallbackLanguageCode);
            _loadedPromptLanguageCodes.Add(FallbackLanguageCode);
        }

        if (_promptActive is null || !string.Equals(_loadedPromptActiveCode, _currentLanguageCode, StringComparison.Ordinal))
        {
            if (string.Equals(_currentLanguageCode, FallbackLanguageCode, StringComparison.Ordinal))
            {
                _promptActive = _promptFallback;
            }
            else
            {
                _promptActive = LoadEmbeddedDictionary("prompts", _currentLanguageCode);
                _loadedPromptLanguageCodes.Add(_currentLanguageCode);
            }
            _loadedPromptActiveCode = _currentLanguageCode;
        }
    }

    internal Dictionary<string, string> LoadEmbeddedDictionary(string category, string languageCode)
    {
        var resourceName = $"AINovelGarden.Localization.{category}.{languageCode}.json";
        using var stream = _assembly.GetManifestResourceStream(resourceName);
        if (stream is null)
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }

        return JsonSerializer.Deserialize(stream, AppJsonContext.Compact.DictionaryStringString)
               ?? new Dictionary<string, string>(StringComparer.Ordinal);
    }

    /// <summary>
    /// Resets diagnostic load tracking (internal helper for startup/lazy-loading unit tests).
    /// </summary>
    internal void ResetCachesForTest(string? initialSetting = null, CultureInfo? osCulture = null)
    {
        lock (_sync)
        {
            _uiFallback = new Dictionary<string, string>(StringComparer.Ordinal);
            _uiActive = new Dictionary<string, string>(StringComparer.Ordinal);
            _promptFallback = null;
            _promptActive = null;
            _loadedPromptActiveCode = null;
            _loadedUiLanguageCodes.Clear();
            _loadedPromptLanguageCodes.Clear();
            _currentLanguageCode = string.Empty;
            _configuredLanguage = string.Empty;
        }
        ApplyLanguage(initialSetting ?? SystemSettingValue, osCulture, notify: true);
    }
}
