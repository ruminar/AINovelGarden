using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AINovelGarden.Models;

namespace AINovelGarden.Services;

public static class SecretKeys
{
    public const string GeminiApiKey = "gemini_api_key";
    public const string NanoBananaApiKey = "nanobanana_api_key";
}

public interface ISecretStore
{
    string? GetSecret(string key);
    bool HasSecret(string key);
    void SetSecret(string key, string value);
    void RemoveSecret(string key);
    string? LastLoadWarning { get; }
}

/// <summary>
/// Stores optional external AI credentials encrypted at rest using Windows DPAPI (CurrentUser scope)
/// inside the portable app directory (<AppDir>/data/config/secrets.dat) with AINovelGarden-specific entropy.
/// </summary>
public sealed class DpapiSecretStore : ISecretStore
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("AINovelGarden.DPAPI.Entropy.v1");
    private readonly string _secretsFilePath;
    private readonly object _sync = new();
    private Dictionary<string, string>? _cache;

    public string? LastLoadWarning { get; private set; }

    public DpapiSecretStore(string secretsFilePath)
    {
        _secretsFilePath = secretsFilePath;
    }

    public string? GetSecret(string key)
    {
        lock (_sync)
        {
            var dict = LoadLocked();
            return dict.TryGetValue(key, out var val) && !string.IsNullOrWhiteSpace(val)
                ? val
                : null;
        }
    }

    public bool HasSecret(string key) => !string.IsNullOrWhiteSpace(GetSecret(key));

    public void SetSecret(string key, string value)
    {
        lock (_sync)
        {
            var dict = LoadLocked();
            if (string.IsNullOrWhiteSpace(value))
            {
                dict.Remove(key);
            }
            else
            {
                dict[key] = value.Trim();
            }

            SaveLocked(dict);
            LastLoadWarning = null;
        }
    }

    public void RemoveSecret(string key)
    {
        lock (_sync)
        {
            var dict = LoadLocked();
            if (dict.Remove(key))
            {
                SaveLocked(dict);
            }
        }
    }

    private Dictionary<string, string> LoadLocked()
    {
        if (_cache is not null)
        {
            return _cache;
        }

        if (!File.Exists(_secretsFilePath))
        {
            _cache = new Dictionary<string, string>(StringComparer.Ordinal);
            return _cache;
        }

        try
        {
            var protectedBytes = File.ReadAllBytes(_secretsFilePath);
            if (protectedBytes.Length == 0)
            {
                _cache = new Dictionary<string, string>(StringComparer.Ordinal);
                return _cache;
            }

            var plainBytes = ProtectedData.Unprotect(protectedBytes, Entropy, DataProtectionScope.CurrentUser);
            var json = Encoding.UTF8.GetString(plainBytes);
            _cache = JsonSerializer.Deserialize(json, AppJsonContext.Compact.DictionaryStringString)
                     ?? new Dictionary<string, string>(StringComparer.Ordinal);
            LastLoadWarning = null;
        }
        catch (CryptographicException)
        {
            _cache = new Dictionary<string, string>(StringComparer.Ordinal);
            LastLoadWarning = LocalizationService.Instance.Get("Service.SecretDecryptWarning");
        }
        catch (Exception ex)
        {
            _cache = new Dictionary<string, string>(StringComparer.Ordinal);
            LastLoadWarning = LocalizationService.Instance.Format("Service.SecretLoadFailed", ex.Message);
        }

        return _cache;
    }

    private void SaveLocked(Dictionary<string, string> dict)
    {
        var dir = Path.GetDirectoryName(_secretsFilePath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        if (dict.Count == 0)
        {
            if (File.Exists(_secretsFilePath))
            {
                File.Delete(_secretsFilePath);
            }
            return;
        }

        var json = JsonSerializer.Serialize(dict, AppJsonContext.Compact.DictionaryStringString);
        var plainBytes = Encoding.UTF8.GetBytes(json);
        var protectedBytes = ProtectedData.Protect(plainBytes, Entropy, DataProtectionScope.CurrentUser);
        File.WriteAllBytes(_secretsFilePath, protectedBytes);
    }
}
