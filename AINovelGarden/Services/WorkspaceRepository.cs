using System.IO;
using System.Text;
using System.Text.Json;
using AINovelGarden.Models;

namespace AINovelGarden.Services;

/// <summary>
/// Persists all settings, reference assets, novels, Story Bibles (story-bible.md),
/// and episodes (human-readable UTF-8 body.txt + episode.json + images/) strictly inside <AppDir>/data/.
/// Uses source-generated System.Text.Json serialization for fast startup and supports lazy body.txt loading.
/// </summary>
public sealed class WorkspaceRepository
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly PortablePathService _paths;

    public WorkspaceRepository(PortablePathService paths)
    {
        _paths = paths;
    }

    public AppSettings LoadSettings(bool readOnly = false)
    {
        if (!File.Exists(_paths.SettingsFilePath))
        {
            var defaults = new AppSettings();
            if (!readOnly)
            {
                SaveSettings(defaults);
            }
            return defaults;
        }

        if (readOnly)
        {
            var raw = File.ReadAllText(_paths.SettingsFilePath, Encoding.UTF8);
            return JsonSerializer.Deserialize(raw, AppJsonContext.Pretty.AppSettings)
                   ?? throw new InvalidDataException("設定ファイル (settings.json) の形式が不正です。");
        }

        try
        {
            var json = File.ReadAllText(_paths.SettingsFilePath, Encoding.UTF8);
            return JsonSerializer.Deserialize(json, AppJsonContext.Pretty.AppSettings) ?? new AppSettings();
        }
        catch
        {
            return new AppSettings();
        }
    }

    public void SaveSettings(AppSettings settings)
    {
        _paths.EnsureDirectories();
        var json = JsonSerializer.Serialize(settings, AppJsonContext.Pretty.AppSettings);
        File.WriteAllText(_paths.SettingsFilePath, json, Utf8NoBom);
    }

    public List<ReferenceAsset> LoadReferenceAssets()
    {
        if (!File.Exists(_paths.AssetsIndexFilePath))
        {
            return [];
        }

        try
        {
            var json = File.ReadAllText(_paths.AssetsIndexFilePath, Encoding.UTF8);
            return JsonSerializer.Deserialize(json, AppJsonContext.Pretty.ListReferenceAsset) ?? [];
        }
        catch
        {
            return [];
        }
    }

    public void SaveReferenceAssets(IEnumerable<ReferenceAsset> assets)
    {
        _paths.EnsureDirectories();
        var json = JsonSerializer.Serialize(assets.ToList(), AppJsonContext.Pretty.ListReferenceAsset);
        File.WriteAllText(_paths.AssetsIndexFilePath, json, Utf8NoBom);
    }

    public ReferenceAsset ImportReferenceAsset(
        string sourceFilePath,
        string name,
        ReferenceAssetCategory category,
        string description = "",
        string promptHint = "",
        string? novelId = null,
        string? characterId = null)
    {
        _paths.EnsureDirectories();
        var id = Guid.NewGuid().ToString("N")[..12];
        var ext = Path.GetExtension(sourceFilePath);
        if (string.IsNullOrWhiteSpace(ext))
        {
            ext = ".png";
        }

        var safeName = PortablePathService.SanitizePathSegment(name, "ref");
        var destFileName = $"ref_{id}_{safeName}{ext.ToLowerInvariant()}";
        var destFullPath = Path.Combine(_paths.AssetImagesDirectory, destFileName);
        File.Copy(sourceFilePath, destFullPath, overwrite: true);

        return new ReferenceAsset
        {
            Id = id,
            Name = string.IsNullOrWhiteSpace(name) ? Path.GetFileNameWithoutExtension(sourceFilePath) : name.Trim(),
            Category = category,
            RelativeImagePath = _paths.ToPortableRelativePath(_paths.DataDirectory, destFullPath),
            Description = description,
            PromptHint = promptHint,
            NovelId = novelId,
            CharacterId = characterId,
            CreatedAt = DateTimeOffset.Now,
            UpdatedAt = DateTimeOffset.Now
        };
    }

    public void DeleteReferenceAssetFileIfExists(ReferenceAsset asset)
    {
        if (string.IsNullOrWhiteSpace(asset.RelativeImagePath))
        {
            return;
        }

        try
        {
            var fullPath = _paths.ResolveDataRelativePath(asset.RelativeImagePath);
            if (File.Exists(fullPath))
            {
                File.Delete(fullPath);
            }
        }
        catch
        {
            // Ignore file delete errors
        }
    }

    public List<NovelProject> LoadAllNovels(bool readOnly = false)
    {
        if (!readOnly)
        {
            _paths.EnsureDirectories();
        }

        if (!Directory.Exists(_paths.NovelsDirectory))
        {
            return [];
        }

        var result = new List<NovelProject>();
        foreach (var dir in Directory.GetDirectories(_paths.NovelsDirectory))
        {
            var metaPath = Path.Combine(dir, "novel.json");
            if (!File.Exists(metaPath))
            {
                continue;
            }

            try
            {
                var json = File.ReadAllText(metaPath, Encoding.UTF8);
                var novel = JsonSerializer.Deserialize(json, AppJsonContext.Pretty.NovelProject);
                if (novel is not null)
                {
                    novel.FolderName = Path.GetFileName(dir);
                    novel.Bible ??= new StoryBible();
                    novel.Chapters ??= [];
                    if (novel.Chapters.Count == 0)
                    {
                        novel.Chapters.Add(new NovelChapter { Order = 0, Title = "第一章" });
                    }
                    result.Add(novel);
                }
            }
            catch
            {
                // Skip malformed entry
            }
        }

        return result.OrderByDescending(n => n.UpdatedAt).ToList();
    }

    public void SaveNovel(NovelProject novel, IReadOnlyList<NovelEpisode>? episodes = null)
    {
        _paths.EnsureDirectories();
        if (string.IsNullOrWhiteSpace(novel.FolderName))
        {
            var slug = PortablePathService.SanitizePathSegment(novel.Title, "novel");
            novel.FolderName = $"{DateTime.Now:yyyyMMdd}_{slug}_{novel.Id[..6]}";
        }

        if (novel.Chapters.Count == 0)
        {
            novel.Chapters.Add(new NovelChapter { Order = 0, Title = "第一章" });
        }

        novel.UpdatedAt = DateTimeOffset.Now;
        var novelDir = _paths.GetNovelDirectory(novel.FolderName);
        Directory.CreateDirectory(novelDir);
        Directory.CreateDirectory(_paths.GetNovelEpisodesDirectory(novel.FolderName));
        Directory.CreateDirectory(_paths.GetNovelExportsDirectory(novel.FolderName));

        var json = JsonSerializer.Serialize(novel, AppJsonContext.Pretty.NovelProject);
        File.WriteAllText(Path.Combine(novelDir, "novel.json"), json, Utf8NoBom);

        // Always keep an app-independent human-readable Story Bible Markdown file
        var loadedEpisodes = episodes ?? LoadEpisodesForNovel(novel, readOnly: true, loadBodies: false);
        var bibleMd = StoryBibleService.BuildStandaloneBibleMarkdown(novel, loadedEpisodes);
        File.WriteAllText(Path.Combine(novelDir, "story-bible.md"), bibleMd, Utf8NoBom);
    }

    public void DeleteNovel(NovelProject novel)
    {
        if (string.IsNullOrWhiteSpace(novel.FolderName))
        {
            return;
        }

        var dir = _paths.GetNovelDirectory(novel.FolderName);
        if (Directory.Exists(dir))
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    public List<NovelEpisode> LoadEpisodesForNovel(NovelProject novel, bool readOnly = false, bool loadBodies = true)
    {
        if (string.IsNullOrWhiteSpace(novel.FolderName))
        {
            return [];
        }

        var episodesDir = _paths.GetNovelEpisodesDirectory(novel.FolderName);
        if (!Directory.Exists(episodesDir))
        {
            return [];
        }

        var result = new List<NovelEpisode>();
        foreach (var dir in Directory.GetDirectories(episodesDir))
        {
            var metaPath = Path.Combine(dir, "episode.json");
            if (!File.Exists(metaPath))
            {
                continue;
            }

            try
            {
                var json = File.ReadAllText(metaPath, Encoding.UTF8);
                var ep = JsonSerializer.Deserialize(json, AppJsonContext.Pretty.NovelEpisode);
                if (ep is not null)
                {
                    ep.FolderName = Path.GetFileName(dir);
                    ep.NovelId = novel.Id;

                    if (loadBodies)
                    {
                        var bodyPath = Path.Combine(dir, "body.txt");
                        ep.BodyText = File.Exists(bodyPath)
                            ? File.ReadAllText(bodyPath, Encoding.UTF8)
                            : string.Empty;
                        ep.IsBodyLoaded = true;
                        ep.CachedWordCount ??= NovelExportService.CountReadableChars(ep.BodyText);
                    }
                    else
                    {
                        ep.BodyText = string.Empty;
                        ep.IsBodyLoaded = false;
                    }

                    result.Add(ep);
                }
            }
            catch
            {
                // Skip malformed entry
            }
        }

        var chapterOrderMap = novel.Chapters
            .Select((ch, idx) => (ch.Id, Order: idx))
            .ToDictionary(x => x.Id, x => x.Order, StringComparer.Ordinal);

        return result
            .OrderBy(e => chapterOrderMap.TryGetValue(e.ChapterId, out var chOrder) ? chOrder : int.MaxValue)
            .ThenBy(e => e.EpisodeNumber)
            .ThenBy(e => e.CreatedAt)
            .ToList();
    }

    public void EnsureEpisodeBodyLoaded(NovelProject novel, NovelEpisode episode)
    {
        if (episode.IsBodyLoaded)
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(novel.FolderName) && !string.IsNullOrWhiteSpace(episode.FolderName))
        {
            var bodyPath = Path.Combine(_paths.GetEpisodeDirectory(novel.FolderName, episode.FolderName), "body.txt");
            if (File.Exists(bodyPath))
            {
                episode.BodyText = File.ReadAllText(bodyPath, Encoding.UTF8);
            }
        }

        episode.IsBodyLoaded = true;
        episode.CachedWordCount = NovelExportService.CountReadableChars(episode.BodyText);
    }

    public void EnsureEpisodeBodiesLoaded(NovelProject novel, IEnumerable<NovelEpisode> episodes)
    {
        foreach (var ep in episodes)
        {
            EnsureEpisodeBodyLoaded(novel, ep);
        }
    }

    public void SaveEpisode(NovelProject novel, NovelEpisode episode)
    {
        _paths.EnsureDirectories();
        if (string.IsNullOrWhiteSpace(novel.FolderName))
        {
            SaveNovel(novel, []);
        }

        if (string.IsNullOrWhiteSpace(episode.FolderName))
        {
            var slug = PortablePathService.SanitizePathSegment(episode.Title, $"ep{episode.EpisodeNumber:D3}");
            episode.FolderName = $"ep{episode.EpisodeNumber:D3}_{slug}_{episode.Id[..6]}";
        }

        episode.NovelId = novel.Id;
        episode.UpdatedAt = DateTimeOffset.Now;

        var epDir = _paths.GetEpisodeDirectory(novel.FolderName, episode.FolderName);
        var imagesDir = _paths.GetEpisodeImagesDirectory(novel.FolderName, episode.FolderName);
        Directory.CreateDirectory(epDir);
        Directory.CreateDirectory(imagesDir);

        // Only write body.txt when the body is actually loaded, never overwriting an unloaded episode with empty text.
        if (episode.IsBodyLoaded)
        {
            episode.CachedWordCount = NovelExportService.CountReadableChars(episode.BodyText);
            File.WriteAllText(Path.Combine(epDir, "body.txt"), episode.BodyText ?? string.Empty, Utf8NoBom);
        }

        var json = JsonSerializer.Serialize(episode, AppJsonContext.Pretty.NovelEpisode);
        File.WriteAllText(Path.Combine(epDir, "episode.json"), json, Utf8NoBom);
    }

    public void DeleteEpisode(NovelProject novel, NovelEpisode episode)
    {
        if (string.IsNullOrWhiteSpace(novel.FolderName) || string.IsNullOrWhiteSpace(episode.FolderName))
        {
            return;
        }

        var dir = _paths.GetEpisodeDirectory(novel.FolderName, episode.FolderName);
        if (Directory.Exists(dir))
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    public IllustrationVersion ImportLocalImageForSlot(
        NovelProject novel,
        NovelEpisode episode,
        IllustrationSlot slot,
        string sourceFilePath)
    {
        if (string.IsNullOrWhiteSpace(episode.FolderName))
        {
            SaveEpisode(novel, episode);
        }

        var imagesDir = _paths.GetEpisodeImagesDirectory(novel.FolderName, episode.FolderName);
        Directory.CreateDirectory(imagesDir);

        var ext = Path.GetExtension(sourceFilePath);
        if (string.IsNullOrWhiteSpace(ext))
        {
            ext = ".png";
        }

        var versionNumber = slot.Versions.Count + 1;
        var fileName = $"{PortablePathService.SanitizePathSegment(slot.Id, "ill")}_v{versionNumber}{ext.ToLowerInvariant()}";
        var destFullPath = Path.Combine(imagesDir, fileName);
        File.Copy(sourceFilePath, destFullPath, overwrite: true);

        var epDir = _paths.GetEpisodeDirectory(novel.FolderName, episode.FolderName);
        var relPath = _paths.ToPortableRelativePath(epDir, destFullPath);

        var version = new IllustrationVersion
        {
            RelativeImagePath = relPath,
            PromptUsed = slot.Prompt,
            Source = "ローカル差し替え",
            CreatedAt = DateTimeOffset.Now
        };

        slot.Versions.Add(version);
        slot.SelectedImageRelativePath = relPath;
        slot.Status = IllustrationStatus.Generated;
        slot.LastError = null;
        return version;
    }
}
