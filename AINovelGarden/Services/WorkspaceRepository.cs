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
    private const int MaxTimingSamplesPerModelStage = 30;
    private const int MaxTotalTimingSamples = 600;
    private const double MaxValidTimingSampleSeconds = 3600.0;

    private readonly PortablePathService _paths;
    private readonly object _timingHistoryLock = new();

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
                        novel.Chapters.Add(new NovelChapter { Order = 0, ChapterNumber = 1, Title = "第一章" });
                    }
                    NovelStructureOrder.EnsureChapterNumbersInitialized(novel);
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

    public NovelProject? LoadNovelByFolder(string folderName)
    {
        if (string.IsNullOrWhiteSpace(folderName))
        {
            return null;
        }

        var dir = _paths.GetNovelDirectory(folderName);
        var metaPath = Path.Combine(dir, "novel.json");
        if (!File.Exists(metaPath))
        {
            return null;
        }

        var json = File.ReadAllText(metaPath, Encoding.UTF8);
        var novel = JsonSerializer.Deserialize(json, AppJsonContext.Pretty.NovelProject);
        if (novel is null)
        {
            return null;
        }

        novel.FolderName = Path.GetFileName(dir);
        novel.Bible ??= new StoryBible();
        novel.Chapters ??= [];
        if (novel.Chapters.Count == 0)
        {
            novel.Chapters.Add(new NovelChapter { Order = 0, ChapterNumber = 1, Title = "第一章" });
        }
        NovelStructureOrder.EnsureChapterNumbersInitialized(novel);
        return novel;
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
            novel.Chapters.Add(new NovelChapter { Order = 0, ChapterNumber = 1, Title = "第一章" });
        }
        NovelStructureOrder.EnsureChapterNumbersInitialized(novel);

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

        return NovelStructureOrder.OrderEpisodes(novel, result);
    }

    public List<NovelEpisode> LoadStandaloneEpisodes(bool readOnly = false, bool loadBodies = false)
    {
        if (!readOnly)
        {
            _paths.EnsureDirectories();
        }

        if (!Directory.Exists(_paths.StandaloneEpisodesDirectory))
        {
            return [];
        }

        var result = new List<NovelEpisode>();
        foreach (var dir in Directory.GetDirectories(_paths.StandaloneEpisodesDirectory))
        {
            var folderName = Path.GetFileName(dir);
            if (string.Equals(folderName, "_exports", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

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
                    ep.FolderName = folderName;
                    ep.NovelId = string.Empty;
                    ep.ChapterId = string.Empty;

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

        return result
            .OrderBy(e => e.SortOrder ?? int.MaxValue)
            .ThenByDescending(e => e.UpdatedAt)
            .ThenBy(e => e.EpisodeNumber)
            .ToList();
    }

    public void EnsureEpisodeBodyLoaded(NovelProject? novel, NovelEpisode episode)
    {
        if (episode.IsBodyLoaded)
        {
            return;
        }

        var novelFolder = novel?.FolderName;
        if (!string.IsNullOrWhiteSpace(episode.FolderName) &&
            (novel is null || !string.IsNullOrWhiteSpace(novelFolder)))
        {
            var bodyPath = Path.Combine(_paths.GetEpisodeDirectory(novelFolder, episode.FolderName), "body.txt");
            if (File.Exists(bodyPath))
            {
                episode.BodyText = File.ReadAllText(bodyPath, Encoding.UTF8);
            }
        }

        episode.IsBodyLoaded = true;
        episode.CachedWordCount = NovelExportService.CountReadableChars(episode.BodyText);
    }

    public void EnsureEpisodeBodiesLoaded(NovelProject? novel, IEnumerable<NovelEpisode> episodes)
    {
        foreach (var ep in episodes)
        {
            EnsureEpisodeBodyLoaded(novel, ep);
        }
    }

    public void SaveEpisode(NovelProject? novel, NovelEpisode episode)
    {
        _paths.EnsureDirectories();
        if (novel is not null && string.IsNullOrWhiteSpace(novel.FolderName))
        {
            SaveNovel(novel, []);
        }

        var novelFolder = novel?.FolderName;
        if (string.IsNullOrWhiteSpace(episode.FolderName))
        {
            episode.FolderName = GenerateUniqueEpisodeFolderName(novelFolder, episode);
        }

        episode.NovelId = novel?.Id ?? string.Empty;
        if (novel is null)
        {
            episode.ChapterId = string.Empty;
        }
        episode.UpdatedAt = DateTimeOffset.Now;

        var epDir = _paths.GetEpisodeDirectory(novelFolder, episode.FolderName);
        var imagesDir = _paths.GetEpisodeImagesDirectory(novelFolder, episode.FolderName);
        Directory.CreateDirectory(epDir);
        Directory.CreateDirectory(imagesDir);

        // Only write body.txt when the body is actually loaded, never overwriting an unloaded episode with empty text.
        if (episode.IsBodyLoaded)
        {
            episode.CachedWordCount = NovelExportService.CountReadableChars(episode.BodyText);
            WriteTextAtomic(Path.Combine(epDir, "body.txt"), episode.BodyText ?? string.Empty);
        }

        var json = JsonSerializer.Serialize(episode, AppJsonContext.Pretty.NovelEpisode);
        WriteTextAtomic(Path.Combine(epDir, "episode.json"), json);
    }

    /// <summary>
    /// Checks whether an episode already has non-empty manuscript text either in memory
    /// (when loaded) or persisted on disk in body.txt (even when IsBodyLoaded is false).
    /// Prevents batch writing from mistaking an unloaded episode for an empty episode.
    /// </summary>
    public bool HasExistingEpisodeBody(NovelProject? novel, NovelEpisode episode)
    {
        if (episode.IsBodyLoaded && !string.IsNullOrWhiteSpace(episode.BodyText))
        {
            return true;
        }

        var novelFolder = novel?.FolderName;
        if (!string.IsNullOrWhiteSpace(episode.FolderName) &&
            (novel is null || !string.IsNullOrWhiteSpace(novelFolder)))
        {
            var bodyPath = Path.Combine(_paths.GetEpisodeDirectory(novelFolder, episode.FolderName), "body.txt");
            if (File.Exists(bodyPath))
            {
                var persisted = File.ReadAllText(bodyPath, Encoding.UTF8);
                if (!string.IsNullOrWhiteSpace(persisted))
                {
                    return true;
                }
            }
        }

        return false;
    }

    public BatchPlanDraft? LoadBatchPlanDraft(NovelProject novel)
    {
        if (string.IsNullOrWhiteSpace(novel.FolderName))
        {
            return null;
        }

        var filePath = _paths.GetNovelBatchDraftFilePath(novel.FolderName);
        if (!File.Exists(filePath))
        {
            return null;
        }

        try
        {
            var json = File.ReadAllText(filePath, Encoding.UTF8);
            var draft = JsonSerializer.Deserialize(json, AppJsonContext.Pretty.BatchPlanDraft);
            if (draft is not null)
            {
                draft.NovelId = novel.Id;
                draft.Items ??= [];
                draft.CommittedChapterIdsByKey ??= new Dictionary<string, string>(StringComparer.Ordinal);
                draft.Options ??= new BatchExecutionOptions();
            }
            return draft;
        }
        catch
        {
            return null;
        }
    }

    public void SaveBatchPlanDraft(NovelProject novel, BatchPlanDraft draft)
    {
        _paths.EnsureDirectories();
        if (string.IsNullOrWhiteSpace(novel.FolderName))
        {
            SaveNovel(novel, []);
        }

        draft.NovelId = novel.Id;
        draft.UpdatedAt = DateTimeOffset.Now;
        var filePath = _paths.GetNovelBatchDraftFilePath(novel.FolderName);
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        var json = JsonSerializer.Serialize(draft, AppJsonContext.Pretty.BatchPlanDraft);
        WriteTextAtomic(filePath, json);
    }

    public BatchQueueState LoadBatchQueue()
    {
        var filePath = _paths.BatchQueueFilePath;
        if (!File.Exists(filePath))
        {
            return new BatchQueueState();
        }

        try
        {
            var json = File.ReadAllText(filePath, Encoding.UTF8);
            var state = JsonSerializer.Deserialize(json, AppJsonContext.Pretty.BatchQueueState) ?? new BatchQueueState();
            state.Options ??= new BatchExecutionOptions();
            state.Items ??= [];
            foreach (var item in state.Items)
            {
                item.EpisodeIds ??= [];
            }
            return state;
        }
        catch
        {
            return new BatchQueueState();
        }
    }

    public void SaveBatchQueue(BatchQueueState state)
    {
        _paths.EnsureDirectories();
        state.UpdatedAt = DateTimeOffset.Now;
        var json = JsonSerializer.Serialize(state, AppJsonContext.Pretty.BatchQueueState);
        WriteTextAtomic(_paths.BatchQueueFilePath, json);
    }

    public BatchTimingHistory LoadBatchTimingHistory()
    {
        lock (_timingHistoryLock)
        {
            var filePath = _paths.BatchTimingHistoryFilePath;
            if (!File.Exists(filePath))
            {
                return new BatchTimingHistory();
            }

            try
            {
                var json = File.ReadAllText(filePath, Encoding.UTF8);
                var history = JsonSerializer.Deserialize(json, AppJsonContext.Pretty.BatchTimingHistory) ?? new BatchTimingHistory();
                history.Samples ??= [];
                return history;
            }
            catch
            {
                return new BatchTimingHistory();
            }
        }
    }

    public void SaveBatchTimingHistory(BatchTimingHistory history)
    {
        lock (_timingHistoryLock)
        {
            _paths.EnsureDirectories();
            history.UpdatedAt = DateTimeOffset.Now;
            history.Samples ??= [];
            var json = JsonSerializer.Serialize(history, AppJsonContext.Pretty.BatchTimingHistory);
            WriteTextAtomic(_paths.BatchTimingHistoryFilePath, json);
        }
    }

    public void AppendBatchTimingSample(BatchTimingSample sample)
    {
        if (sample is null ||
            string.IsNullOrWhiteSpace(sample.ModelName) ||
            sample.Stage == BatchStage.None ||
            double.IsNaN(sample.DurationSeconds) ||
            double.IsInfinity(sample.DurationSeconds) ||
            sample.DurationSeconds <= 0.0 ||
            sample.DurationSeconds > MaxValidTimingSampleSeconds)
        {
            return;
        }

        lock (_timingHistoryLock)
        {
            var history = LoadBatchTimingHistory();
            var normalized = new BatchTimingSample
            {
                ModelName = sample.ModelName.Trim(),
                Stage = sample.Stage,
                DurationSeconds = Math.Round(sample.DurationSeconds, 3),
                TargetWordCount = Math.Max(0, sample.TargetWordCount),
                ActualWordCount = Math.Max(0, sample.ActualWordCount),
                IncludedComfyUiPrompt = sample.IncludedComfyUiPrompt,
                RecordedAt = sample.RecordedAt == default ? DateTimeOffset.Now : sample.RecordedAt
            };

            history.Samples.Add(normalized);

            // Keep only the latest N samples per (ModelName, Stage) so estimates stay fresh and compact
            var trimmed = history.Samples
                .GroupBy(s => (Model: (s.ModelName ?? string.Empty).Trim().ToLowerInvariant(), s.Stage))
                .SelectMany(g => g.OrderByDescending(x => x.RecordedAt).Take(MaxTimingSamplesPerModelStage))
                .OrderByDescending(x => x.RecordedAt)
                .Take(MaxTotalTimingSamples)
                .OrderBy(x => x.RecordedAt)
                .ToList();

            history.Samples = trimmed;
            SaveBatchTimingHistory(history);
        }
    }

    public void ClearBatchTimingHistory(string? modelName = null)
    {
        lock (_timingHistoryLock)
        {
            if (string.IsNullOrWhiteSpace(modelName))
            {
                SaveBatchTimingHistory(new BatchTimingHistory());
                return;
            }

            var target = modelName.Trim();
            var history = LoadBatchTimingHistory();
            history.Samples.RemoveAll(s => string.Equals((s.ModelName ?? string.Empty).Trim(), target, StringComparison.OrdinalIgnoreCase));
            SaveBatchTimingHistory(history);
        }
    }

    public BatchRunState? LoadBatchRunState(NovelProject novel)
    {
        if (string.IsNullOrWhiteSpace(novel.FolderName))
        {
            return null;
        }

        var filePath = _paths.GetNovelBatchStateFilePath(novel.FolderName);
        if (!File.Exists(filePath))
        {
            return null;
        }

        try
        {
            var json = File.ReadAllText(filePath, Encoding.UTF8);
            var state = JsonSerializer.Deserialize(json, AppJsonContext.Pretty.BatchRunState);
            if (state is not null)
            {
                state.NovelId = novel.Id;
                state.Episodes ??= [];
                state.TargetOrderSnapshot ??= [];
                state.SafeLogEntries ??= [];
                state.Options ??= new BatchExecutionOptions();
            }
            return state;
        }
        catch
        {
            return null;
        }
    }

    public void SaveBatchRunState(NovelProject novel, BatchRunState state)
    {
        _paths.EnsureDirectories();
        if (string.IsNullOrWhiteSpace(novel.FolderName))
        {
            SaveNovel(novel, []);
        }

        state.NovelId = novel.Id;
        state.UpdatedAt = DateTimeOffset.Now;
        var filePath = _paths.GetNovelBatchStateFilePath(novel.FolderName);
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        var json = JsonSerializer.Serialize(state, AppJsonContext.Pretty.BatchRunState);
        WriteTextAtomic(filePath, json);
    }

    public void DeleteBatchRunState(NovelProject novel)
    {
        if (string.IsNullOrWhiteSpace(novel.FolderName))
        {
            return;
        }

        var filePath = _paths.GetNovelBatchStateFilePath(novel.FolderName);
        if (File.Exists(filePath))
        {
            File.Delete(filePath);
        }
    }

    public ConsultationSession? LoadConsultationSession(NovelProject novel)
    {
        if (string.IsNullOrWhiteSpace(novel.FolderName))
        {
            return null;
        }

        var filePath = _paths.GetNovelConsultationSessionFilePath(novel.FolderName);
        if (!File.Exists(filePath))
        {
            return null;
        }

        try
        {
            var json = File.ReadAllText(filePath, Encoding.UTF8);
            var session = JsonSerializer.Deserialize(json, AppJsonContext.Pretty.ConsultationSession);
            if (session is not null)
            {
                session.NovelId = novel.Id;
                session.EnsureNonNullMembers();
            }
            return session;
        }
        catch
        {
            return null;
        }
    }

    public void SaveConsultationSession(NovelProject novel, ConsultationSession session, string? conceptMarkdown = null)
    {
        _paths.EnsureDirectories();
        if (string.IsNullOrWhiteSpace(novel.FolderName))
        {
            SaveNovel(novel, []);
        }

        session.NovelId = novel.Id;
        session.EnsureNonNullMembers();
        session.UpdatedAt = DateTimeOffset.Now;

        var filePath = _paths.GetNovelConsultationSessionFilePath(novel.FolderName);
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        var json = JsonSerializer.Serialize(session, AppJsonContext.Pretty.ConsultationSession);
        WriteTextAtomic(filePath, json);

        if (conceptMarkdown is not null)
        {
            var mdPath = _paths.GetNovelConsultationConceptMarkdownPath(novel.FolderName);
            WriteTextAtomic(mdPath, conceptMarkdown);
        }
    }

    public PlotGrowthSession? LoadPlotGrowthSession(NovelProject novel)
    {
        if (string.IsNullOrWhiteSpace(novel.FolderName))
        {
            return null;
        }

        var filePath = _paths.GetNovelPlotGrowthFilePath(novel.FolderName);
        if (!File.Exists(filePath))
        {
            return null;
        }

        try
        {
            var json = File.ReadAllText(filePath, Encoding.UTF8);
            var session = JsonSerializer.Deserialize(json, AppJsonContext.Pretty.PlotGrowthSession);
            if (session is not null)
            {
                session.NovelId = novel.Id;
                session.EnsureNonNullMembers();
            }
            return session;
        }
        catch
        {
            return null;
        }
    }

    public void SavePlotGrowthSession(NovelProject novel, PlotGrowthSession session, string? markdown = null)
    {
        _paths.EnsureDirectories();
        if (string.IsNullOrWhiteSpace(novel.FolderName))
        {
            SaveNovel(novel, []);
        }

        session.NovelId = novel.Id;
        session.EnsureNonNullMembers();
        session.UpdatedAt = DateTimeOffset.Now;

        var filePath = _paths.GetNovelPlotGrowthFilePath(novel.FolderName);
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        var json = JsonSerializer.Serialize(session, AppJsonContext.Pretty.PlotGrowthSession);
        WriteTextAtomic(filePath, json);

        if (markdown is not null)
        {
            var mdPath = _paths.GetNovelPlotGrowthMarkdownPath(novel.FolderName);
            WriteTextAtomic(mdPath, markdown);
        }
    }

    public void DeleteConsultationAndPlotGrowthSessions(NovelProject novel)
    {
        if (string.IsNullOrWhiteSpace(novel.FolderName))
        {
            return;
        }

        var files = new[]
        {
            _paths.GetNovelConsultationSessionFilePath(novel.FolderName),
            _paths.GetNovelConsultationConceptMarkdownPath(novel.FolderName),
            _paths.GetNovelPlotGrowthFilePath(novel.FolderName),
            _paths.GetNovelPlotGrowthMarkdownPath(novel.FolderName)
        };

        foreach (var path in files)
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    public EpisodeRevisionState? LoadEpisodeRevisionState(NovelProject? novel, NovelEpisode episode)
    {
        if (string.IsNullOrWhiteSpace(episode.FolderName) ||
            (novel is not null && string.IsNullOrWhiteSpace(novel.FolderName)))
        {
            return null;
        }

        var filePath = _paths.GetEpisodeRevisionStateFilePath(novel?.FolderName, episode.FolderName);
        if (!File.Exists(filePath))
        {
            return null;
        }

        try
        {
            var json = File.ReadAllText(filePath, Encoding.UTF8);
            var state = JsonSerializer.Deserialize(json, AppJsonContext.Pretty.EpisodeRevisionState);
            if (state is not null)
            {
                state.EpisodeId = episode.Id;
                state.EnsureNonNullMembers();
            }
            return state;
        }
        catch
        {
            return null;
        }
    }

    public void SaveEpisodeRevisionState(NovelProject? novel, NovelEpisode episode, EpisodeRevisionState state)
    {
        _paths.EnsureDirectories();
        if (string.IsNullOrWhiteSpace(episode.FolderName) ||
            (novel is not null && string.IsNullOrWhiteSpace(novel.FolderName)))
        {
            SaveEpisode(novel, episode);
        }

        state.EpisodeId = episode.Id;
        state.EnsureNonNullMembers();
        state.UpdatedAt = DateTimeOffset.Now;

        var filePath = _paths.GetEpisodeRevisionStateFilePath(novel?.FolderName, episode.FolderName);
        var json = JsonSerializer.Serialize(state, AppJsonContext.Pretty.EpisodeRevisionState);
        WriteTextAtomic(filePath, json);
    }

    public void DeleteEpisodeRevisionState(NovelProject? novel, NovelEpisode episode)
    {
        if (string.IsNullOrWhiteSpace(episode.FolderName) ||
            (novel is not null && string.IsNullOrWhiteSpace(novel.FolderName)))
        {
            return;
        }

        var filePath = _paths.GetEpisodeRevisionStateFilePath(novel?.FolderName, episode.FolderName);
        if (File.Exists(filePath))
        {
            File.Delete(filePath);
        }
    }

    private static void WriteTextAtomic(string targetPath, string content)
    {
        var dir = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tempPath = $"{targetPath}.{Guid.NewGuid().ToString("N")[..8]}.tmp";
        try
        {
            File.WriteAllText(tempPath, content, Utf8NoBom);
            File.Move(tempPath, targetPath, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch
            {
                // Best-effort cleanup of temp file
            }
            throw;
        }
    }

    /// <summary>
    /// Safely changes an episode's assignment (novel, chapter, uncategorized, or standalone/unassigned)
    /// while preserving body.txt, illustrations/images, preview files, and all episode metadata.
    /// </summary>
    public void MoveEpisode(
        NovelEpisode episode,
        NovelProject? sourceNovel,
        NovelProject? targetNovel,
        string? targetChapterId)
    {
        _paths.EnsureDirectories();

        var normalizedChapterId = string.Empty;
        if (targetNovel is not null && !string.IsNullOrWhiteSpace(targetChapterId) &&
            targetNovel.Chapters.Any(c => string.Equals(c.Id, targetChapterId, StringComparison.Ordinal)))
        {
            normalizedChapterId = targetChapterId;
        }

        var sameContainer = string.Equals(sourceNovel?.Id ?? string.Empty, targetNovel?.Id ?? string.Empty, StringComparison.Ordinal);
        if (sameContainer)
        {
            episode.ChapterId = normalizedChapterId;
            SaveEpisode(targetNovel, episode);
            return;
        }

        if (targetNovel is not null && string.IsNullOrWhiteSpace(targetNovel.FolderName))
        {
            SaveNovel(targetNovel, []);
        }

        var sourceFolder = sourceNovel?.FolderName;
        var targetFolder = targetNovel?.FolderName;
        var targetParentDir = targetNovel is null
            ? _paths.StandaloneEpisodesDirectory
            : _paths.GetNovelEpisodesDirectory(targetFolder!);
        Directory.CreateDirectory(targetParentDir);

        var sourceDir = !string.IsNullOrWhiteSpace(episode.FolderName) &&
                        (sourceNovel is null || !string.IsNullOrWhiteSpace(sourceFolder))
            ? _paths.GetEpisodeDirectory(sourceFolder, episode.FolderName)
            : null;

        var destFolderName = ResolveCollisionFreeEpisodeFolderName(targetFolder, episode);
        var destDir = _paths.GetEpisodeDirectory(targetFolder, destFolderName);

        if (sourceDir is not null && Directory.Exists(sourceDir) &&
            !string.Equals(sourceDir, destDir, StringComparison.OrdinalIgnoreCase))
        {
            MoveDirectorySafely(sourceDir, destDir);
        }

        episode.NovelId = targetNovel?.Id ?? string.Empty;
        episode.ChapterId = normalizedChapterId;
        episode.FolderName = destFolderName;

        SaveEpisode(targetNovel, episode);
    }

    public void DeleteEpisode(NovelProject? novel, NovelEpisode episode)
    {
        if (string.IsNullOrWhiteSpace(episode.FolderName) ||
            (novel is not null && string.IsNullOrWhiteSpace(novel.FolderName)))
        {
            return;
        }

        var dir = _paths.GetEpisodeDirectory(novel?.FolderName, episode.FolderName);
        if (Directory.Exists(dir))
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    public IllustrationVersion ImportLocalImageForSlot(
        NovelProject? novel,
        NovelEpisode episode,
        IllustrationSlot slot,
        string sourceFilePath)
    {
        if (string.IsNullOrWhiteSpace(episode.FolderName))
        {
            SaveEpisode(novel, episode);
        }

        var novelFolder = novel?.FolderName;
        var imagesDir = _paths.GetEpisodeImagesDirectory(novelFolder, episode.FolderName);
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

        var epDir = _paths.GetEpisodeDirectory(novelFolder, episode.FolderName);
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

    private string GenerateUniqueEpisodeFolderName(string? novelFolderName, NovelEpisode episode)
    {
        var slug = PortablePathService.SanitizePathSegment(episode.Title, $"ep{episode.EpisodeNumber:D3}");
        var idSuffix = episode.Id.Length >= 6 ? episode.Id[..6] : episode.Id;
        var candidate = $"ep{episode.EpisodeNumber:D3}_{slug}_{idSuffix}";
        var full = _paths.GetEpisodeDirectory(novelFolderName, candidate);
        if (!Directory.Exists(full))
        {
            return candidate;
        }

        return $"{candidate}_{Guid.NewGuid().ToString("N")[..4]}";
    }

    private string ResolveCollisionFreeEpisodeFolderName(string? targetNovelFolder, NovelEpisode episode)
    {
        if (!string.IsNullOrWhiteSpace(episode.FolderName) &&
            !string.Equals(episode.FolderName, "_exports", StringComparison.OrdinalIgnoreCase))
        {
            var candidateDir = _paths.GetEpisodeDirectory(targetNovelFolder, episode.FolderName);
            if (!Directory.Exists(candidateDir))
            {
                return episode.FolderName;
            }
        }

        return GenerateUniqueEpisodeFolderName(targetNovelFolder, episode);
    }

    private static void MoveDirectorySafely(string sourceDir, string destDir)
    {
        try
        {
            Directory.Move(sourceDir, destDir);
            return;
        }
        catch (IOException)
        {
            // Fallback to verified copy-then-delete if a file handle or cross-volume move blocks atomic rename.
        }

        CopyDirectoryVerified(sourceDir, destDir);
        try
        {
            Directory.Delete(sourceDir, recursive: true);
        }
        catch
        {
            // Destination has already been verified intact; leave any locked temp file behind rather than failing the move.
        }
    }

    private static void CopyDirectoryVerified(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (var file in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(sourceDir, file);
            var target = Path.Combine(destDir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);

            var srcLen = new FileInfo(file).Length;
            var dstLen = new FileInfo(target).Length;
            if (srcLen != dstLen)
            {
                throw new IOException($"エピソードファイルのコピー検証に失敗しました: {rel}");
            }
        }
    }
}
