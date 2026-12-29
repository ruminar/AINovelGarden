using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace AINovelGarden.Services;

/// <summary>
/// Resolves all application paths strictly relative to the application's base directory,
/// ensuring 100% portability even when the application folder is moved or renamed.
/// </summary>
public sealed partial class PortablePathService
{
    public string AppBaseDirectory { get; }
    public string DataDirectory { get; }
    public string ConfigDirectory { get; }
    public string AssetsDirectory { get; }
    public string AssetImagesDirectory { get; }
    public string NovelsDirectory { get; }
    public string StandaloneEpisodesDirectory { get; }
    public string StandaloneExportsDirectory { get; }
    public string WebView2UserDataDirectory { get; }
    public string LogsDirectory { get; }
    public string TempDirectory { get; }
    public string CliWorkspaceDirectory { get; }

    public string SettingsFilePath => Path.Combine(ConfigDirectory, "settings.json");
    public string SecretsFilePath => Path.Combine(ConfigDirectory, "secrets.dat");
    public string BatchQueueFilePath => Path.Combine(ConfigDirectory, "batch-queue.json");
    public string BatchTimingHistoryFilePath => Path.Combine(ConfigDirectory, "batch-timing-history.json");
    public string AssetsIndexFilePath => Path.Combine(AssetsDirectory, "assets.json");

    public PortablePathService(string? appBaseDirectory = null, bool readOnly = false)
    {
        AppBaseDirectory = Path.GetFullPath(
            string.IsNullOrWhiteSpace(appBaseDirectory)
                ? AppContext.BaseDirectory
                : appBaseDirectory);

        DataDirectory = Path.Combine(AppBaseDirectory, "data");
        ConfigDirectory = Path.Combine(DataDirectory, "config");
        AssetsDirectory = Path.Combine(DataDirectory, "assets");
        AssetImagesDirectory = Path.Combine(AssetsDirectory, "images");
        NovelsDirectory = Path.Combine(DataDirectory, "novels");
        StandaloneEpisodesDirectory = Path.Combine(DataDirectory, "standalone-episodes");
        StandaloneExportsDirectory = Path.Combine(StandaloneEpisodesDirectory, "_exports");
        WebView2UserDataDirectory = Path.Combine(DataDirectory, "webview2");
        LogsDirectory = Path.Combine(DataDirectory, "logs");
        TempDirectory = Path.Combine(DataDirectory, "temp");
        CliWorkspaceDirectory = Path.Combine(DataDirectory, "cli-workspace");

        if (!readOnly)
        {
            EnsureDirectories();
        }
    }

    public void EnsureDirectories()
    {
        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(ConfigDirectory);
        Directory.CreateDirectory(AssetsDirectory);
        Directory.CreateDirectory(AssetImagesDirectory);
        Directory.CreateDirectory(NovelsDirectory);
        Directory.CreateDirectory(StandaloneEpisodesDirectory);
        Directory.CreateDirectory(WebView2UserDataDirectory);
        Directory.CreateDirectory(LogsDirectory);
        Directory.CreateDirectory(TempDirectory);
        Directory.CreateDirectory(CliWorkspaceDirectory);
    }

    /// <summary>
    /// Creates an isolated per-invocation working directory strictly inside data/cli-workspace/.
    /// </summary>
    public string CreateIsolatedCliJobDirectory(string prefix)
    {
        EnsureDirectories();
        var safePrefix = SanitizePathSegment(prefix, "job");
        var dir = Path.GetFullPath(Path.Combine(CliWorkspaceDirectory, $"{safePrefix}_{Guid.NewGuid():N}"));
        EnsureUnderDirectory(CliWorkspaceDirectory, dir);
        Directory.CreateDirectory(dir);
        return dir;
    }

    public string GetNovelDirectory(string novelFolderName)
    {
        var safeFolder = SanitizePathSegment(novelFolderName, "novel");
        var dir = Path.GetFullPath(Path.Combine(NovelsDirectory, safeFolder));
        EnsureUnderDirectory(NovelsDirectory, dir);
        return dir;
    }

    public string GetNovelEpisodesDirectory(string novelFolderName) =>
        Path.Combine(GetNovelDirectory(novelFolderName), "episodes");

    public string GetNovelExportsDirectory(string novelFolderName) =>
        Path.Combine(GetNovelDirectory(novelFolderName), "exports");

    public string GetNovelReferenceAssetsDirectory(string novelFolderName) =>
        Path.Combine(GetNovelDirectory(novelFolderName), "assets");

    public string GetNovelBatchDraftFilePath(string novelFolderName) =>
        Path.Combine(GetNovelDirectory(novelFolderName), "batch-draft.json");

    public string GetNovelBatchStateFilePath(string novelFolderName) =>
        Path.Combine(GetNovelDirectory(novelFolderName), "batch-state.json");

    public string GetNovelConsultationSessionFilePath(string novelFolderName) =>
        Path.Combine(GetNovelDirectory(novelFolderName), "consultation-session.json");

    public string GetNovelConsultationConceptMarkdownPath(string novelFolderName) =>
        Path.Combine(GetNovelDirectory(novelFolderName), "consultation-concept.md");

    public string GetNovelPlotGrowthFilePath(string novelFolderName) =>
        Path.Combine(GetNovelDirectory(novelFolderName), "plot-growth.json");

    public string GetNovelPlotGrowthMarkdownPath(string novelFolderName) =>
        Path.Combine(GetNovelDirectory(novelFolderName), "plot-growth.md");

    public string GetExportsDirectory(string? novelFolderName) =>
        string.IsNullOrWhiteSpace(novelFolderName)
            ? StandaloneExportsDirectory
            : GetNovelExportsDirectory(novelFolderName);

    public string GetEpisodeDirectory(string? novelFolderName, string episodeFolderName)
    {
        var episodesRoot = string.IsNullOrWhiteSpace(novelFolderName)
            ? StandaloneEpisodesDirectory
            : GetNovelEpisodesDirectory(novelFolderName);
        var safeEpisode = SanitizePathSegment(episodeFolderName, "episode");
        if (string.IsNullOrWhiteSpace(novelFolderName) &&
            string.Equals(safeEpisode, "_exports", StringComparison.OrdinalIgnoreCase))
        {
            safeEpisode = "episode_exports";
        }
        var dir = Path.GetFullPath(Path.Combine(episodesRoot, safeEpisode));
        EnsureUnderDirectory(episodesRoot, dir);
        return dir;
    }

    public string GetEpisodeImagesDirectory(string? novelFolderName, string episodeFolderName) =>
        Path.Combine(GetEpisodeDirectory(novelFolderName, episodeFolderName), "images");

    public string GetEpisodeRevisionStateFilePath(string? novelFolderName, string episodeFolderName) =>
        Path.Combine(GetEpisodeDirectory(novelFolderName, episodeFolderName), "revision-state.json");

    public string ResolveDataRelativePath(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            return string.Empty;
        }

        var normalized = relativePath.Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
        var fullPath = Path.GetFullPath(Path.Combine(DataDirectory, normalized));
        EnsureUnderDirectory(DataDirectory, fullPath);
        return fullPath;
    }

    public string ResolveEpisodeRelativePath(string? novelFolderName, string episodeFolderName, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            return string.Empty;
        }

        var episodeDir = GetEpisodeDirectory(novelFolderName, episodeFolderName);
        var normalized = relativePath.Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
        var fullPath = Path.GetFullPath(Path.Combine(episodeDir, normalized));
        EnsureUnderDirectory(episodeDir, fullPath);
        return fullPath;
    }

    public string ToPortableRelativePath(string baseDirectory, string fullPath)
    {
        var relative = Path.GetRelativePath(baseDirectory, fullPath);
        return relative.Replace('\\', '/');
    }

    public static string SanitizePathSegment(string raw, string fallback)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return fallback;
        }

        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(raw.Length);
        foreach (var ch in raw.Trim())
        {
            if (invalid.Contains(ch) || ch is '/' or '\\' or ':')
            {
                sb.Append('_');
            }
            else if (char.IsWhiteSpace(ch))
            {
                sb.Append('-');
            }
            else
            {
                sb.Append(ch);
            }
        }

        var cleaned = MultiDashRegex().Replace(sb.ToString(), "-").Trim('-', '.', ' ');
        if (string.IsNullOrWhiteSpace(cleaned) || cleaned is "." or "..")
        {
            return fallback;
        }

        return cleaned.Length > 60 ? cleaned[..60].TrimEnd('-', '.') : cleaned;
    }

    private static void EnsureUnderDirectory(string rootDir, string candidateFullPath)
    {
        var root = Path.GetFullPath(rootDir);
        if (!root.EndsWith(Path.DirectorySeparatorChar))
        {
            root += Path.DirectorySeparatorChar;
        }

        if (!candidateFullPath.StartsWith(root, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(candidateFullPath.TrimEnd(Path.DirectorySeparatorChar), root.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Path escapes portable root directory: {candidateFullPath}");
        }
    }

    [GeneratedRegex("-{2,}")]
    private static partial Regex MultiDashRegex();
}
