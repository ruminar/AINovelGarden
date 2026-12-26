using System.IO;
using System.Text.RegularExpressions;
using AINovelGarden.Models;

namespace AINovelGarden.Services;

public sealed class NovelDuplicationResult
{
    public bool Success { get; init; }
    public NovelProject? DuplicatedNovel { get; init; }
    public List<NovelEpisode> DuplicatedEpisodes { get; init; } = [];
    public List<ReferenceAsset> AddedReferenceAssets { get; init; } = [];
    public int CopiedReferenceImageCount { get; init; }
    public int CopiedIllustrationImageCount { get; init; }
    public string? ErrorMessage { get; init; }

    public static NovelDuplicationResult Failed(string errorMessage) => new()
    {
        Success = false,
        ErrorMessage = errorMessage
    };
}

/// <summary>
/// Duplicates an entire NovelProject — including all chapters, episodes, manuscripts,
/// Story Bible cards, consultation history, extracted candidates, reference images,
/// and illustration slots/versions — into a completely independent new novel with
/// brand-new internal IDs, remapped internal references, and transactional rollback on failure.
/// </summary>
public static partial class NovelDuplicationService
{
    /// <summary>
    /// Computes a collision-free copy title such as "Title（コピー）", "Title（コピー 2）", "Title（コピー 3）".
    /// </summary>
    public static string BuildUniqueCopyTitle(
        string baseTitle,
        IEnumerable<string> existingTitles,
        string? copyFormat = null,
        string? numberedCopyFormat = null)
    {
        var loc = LocalizationService.Instance;
        var baseFmt = string.IsNullOrWhiteSpace(copyFormat)
            ? loc.Get("Explorer.DuplicateNovel.TitleFormat")
            : copyFormat;
        var numFmt = string.IsNullOrWhiteSpace(numberedCopyFormat)
            ? loc.Get("Explorer.DuplicateNovel.TitleNumberedFormat")
            : numberedCopyFormat;

        var normalizedBase = string.IsNullOrWhiteSpace(baseTitle)
            ? loc.Get("Common.UntitledNovel")
            : baseTitle.Trim();

        var existing = new HashSet<string>(
            existingTitles.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim()),
            StringComparer.OrdinalIgnoreCase);

        var firstCandidate = string.Format(baseFmt, normalizedBase);
        if (!existing.Contains(firstCandidate))
        {
            return firstCandidate;
        }

        var counter = 2;
        while (true)
        {
            var candidate = string.Format(numFmt, normalizedBase, counter);
            if (!existing.Contains(candidate))
            {
                return candidate;
            }
            counter++;
        }
    }

    public static Task<NovelDuplicationResult> DuplicateNovelAsync(
        PortablePathService paths,
        WorkspaceRepository repository,
        NovelProject sourceNovel,
        IReadOnlyList<NovelEpisode> sourceEpisodes,
        IEnumerable<string> existingNovelTitles,
        CancellationToken ct = default,
        Action<string, string>? copyFileAction = null,
        Action<IEnumerable<ReferenceAsset>>? saveAssetsAction = null,
        Action<NovelProject, IReadOnlyList<NovelEpisode>>? saveNovelAction = null,
        Action<NovelProject, NovelEpisode>? saveEpisodeAction = null)
    {
        var existingTitlesSnapshot = existingNovelTitles.ToList();
        var episodesSnapshot = sourceEpisodes.ToList();
        var loc = LocalizationService.Instance;
        var copyFormat = loc.Get("Explorer.DuplicateNovel.TitleFormat");
        var numberedCopyFormat = loc.Get("Explorer.DuplicateNovel.TitleNumberedFormat");

        return Task.Run(() => DuplicateNovelCore(
            paths,
            repository,
            sourceNovel,
            episodesSnapshot,
            existingTitlesSnapshot,
            copyFormat,
            numberedCopyFormat,
            ct,
            copyFileAction,
            saveAssetsAction,
            saveNovelAction,
            saveEpisodeAction), ct);
    }

    private static NovelDuplicationResult DuplicateNovelCore(
        PortablePathService paths,
        WorkspaceRepository repository,
        NovelProject sourceNovel,
        IReadOnlyList<NovelEpisode> sourceEpisodes,
        IReadOnlyList<string> existingNovelTitles,
        string copyFormat,
        string numberedCopyFormat,
        CancellationToken ct,
        Action<string, string>? copyFileAction,
        Action<IEnumerable<ReferenceAsset>>? saveAssetsAction,
        Action<NovelProject, IReadOnlyList<NovelEpisode>>? saveNovelAction,
        Action<NovelProject, NovelEpisode>? saveEpisodeAction)
    {
        var copyFile = copyFileAction ?? ((src, dst) => File.Copy(src, dst, overwrite: false));
        var saveAssets = saveAssetsAction ?? repository.SaveReferenceAssets;
        var saveNovel = saveNovelAction ?? ((n, eps) => repository.SaveNovel(n, eps));
        var saveEpisode = saveEpisodeAction ?? ((n, ep) => repository.SaveEpisode(n, ep));

        string? createdNovelDir = null;
        List<ReferenceAsset>? originalAssetsSnapshot = null;
        var assetsWriteAttempted = false;

        try
        {
            ct.ThrowIfCancellationRequested();
            paths.EnsureDirectories();

            var now = DateTimeOffset.Now;
            var newNovelId = GenerateUniqueId(12, sourceNovel.Id);
            var baseTitle = string.IsNullOrWhiteSpace(sourceNovel.Title)
                ? sourceNovel.DisplayTitle
                : sourceNovel.Title.Trim();
            var newTitle = BuildUniqueCopyTitle(baseTitle, existingNovelTitles, copyFormat, numberedCopyFormat);
            var newFolderName = ResolveCollisionFreeNovelFolderName(paths, newTitle, newNovelId);

            // Reserve & create the brand-new novel directory (guaranteed not to pre-exist)
            createdNovelDir = paths.GetNovelDirectory(newFolderName);
            Directory.CreateDirectory(createdNovelDir);
            Directory.CreateDirectory(paths.GetNovelEpisodesDirectory(newFolderName));
            Directory.CreateDirectory(paths.GetNovelExportsDirectory(newFolderName));

            // 1. Clone chapters and build old->new chapter ID map
            var chapterIdMap = new Dictionary<string, string>(StringComparer.Ordinal);
            var newChapters = new List<NovelChapter>(sourceNovel.Chapters.Count);
            foreach (var srcCh in sourceNovel.Chapters)
            {
                ct.ThrowIfCancellationRequested();
                var newChId = $"ch-{GenerateUniqueId(8, srcCh.Id)}";
                chapterIdMap[srcCh.Id] = newChId;
                newChapters.Add(new NovelChapter
                {
                    Id = newChId,
                    Order = srcCh.Order,
                    ChapterNumber = srcCh.ChapterNumber,
                    Title = srcCh.Title,
                    Summary = srcCh.Summary
                });
            }

            // 2. Clone Story Bible cards (reusing StoryBibleCardCopyService; preserve IsEnabled & ManagementLabel)
            var srcBible = sourceNovel.Bible ?? new StoryBible();
            var characterIdMap = new Dictionary<string, string>(StringComparer.Ordinal);
            var newCharacters = new List<CharacterProfile>(srcBible.Characters.Count);
            var sourceCharRefIdsByNewChar = new Dictionary<CharacterProfile, List<string>>();

            foreach (var srcChar in srcBible.Characters)
            {
                ct.ThrowIfCancellationRequested();
                var clonedChar = StoryBibleCardCopyService.CloneCharacter(
                    srcChar,
                    overrideIsEnabled: null,
                    copyReferenceAssetIds: false);
                if (string.Equals(clonedChar.Id, srcChar.Id, StringComparison.Ordinal))
                {
                    clonedChar.Id = $"char-{GenerateUniqueId(8, srcChar.Id)}";
                }
                characterIdMap[srcChar.Id] = clonedChar.Id;
                sourceCharRefIdsByNewChar[clonedChar] = srcChar.ReferenceAssetIds.ToList();
                newCharacters.Add(clonedChar);
            }

            var relationshipIdMap = new Dictionary<string, string>(StringComparer.Ordinal);
            var newRelationships = new List<CharacterRelationship>(srcBible.Relationships.Count);
            foreach (var srcRel in srcBible.Relationships)
            {
                var cloned = StoryBibleCardCopyService.CloneRelationship(srcRel, overrideIsEnabled: null);
                if (string.Equals(cloned.Id, srcRel.Id, StringComparison.Ordinal))
                {
                    cloned.Id = $"rel-{GenerateUniqueId(8, srcRel.Id)}";
                }
                relationshipIdMap[srcRel.Id] = cloned.Id;
                newRelationships.Add(cloned);
            }

            var loreIdMap = new Dictionary<string, string>(StringComparer.Ordinal);
            var newLoreEntries = new List<LoreEntry>(srcBible.LoreEntries.Count);
            foreach (var srcLore in srcBible.LoreEntries)
            {
                var cloned = StoryBibleCardCopyService.CloneLoreEntry(srcLore, overrideIsEnabled: null);
                if (string.Equals(cloned.Id, srcLore.Id, StringComparison.Ordinal))
                {
                    cloned.Id = $"lore-{GenerateUniqueId(8, srcLore.Id)}";
                }
                loreIdMap[srcLore.Id] = cloned.Id;
                newLoreEntries.Add(cloned);
            }

            var newTimelineEvents = new List<TimelineEvent>(srcBible.TimelineEvents.Count);
            foreach (var srcEv in srcBible.TimelineEvents)
            {
                var cloned = StoryBibleCardCopyService.CloneTimelineEvent(srcEv, overrideIsEnabled: null);
                if (string.Equals(cloned.Id, srcEv.Id, StringComparison.Ordinal))
                {
                    cloned.Id = $"ev-{GenerateUniqueId(8, srcEv.Id)}";
                }
                newTimelineEvents.Add(cloned);
            }

            var foreshadowingIdMap = new Dictionary<string, string>(StringComparer.Ordinal);
            var newForeshadowings = new List<ForeshadowingEntry>(srcBible.Foreshadowings.Count);
            foreach (var srcFsh in srcBible.Foreshadowings)
            {
                var cloned = StoryBibleCardCopyService.CloneForeshadowing(srcFsh);
                if (string.Equals(cloned.Id, srcFsh.Id, StringComparison.Ordinal))
                {
                    cloned.Id = $"fsh-{GenerateUniqueId(8, srcFsh.Id)}";
                }
                foreshadowingIdMap[srcFsh.Id] = cloned.Id;
                newForeshadowings.Add(cloned);
            }

            // 3. Clone consultation history
            var newConsultationHistory = new List<ConsultationMessage>(sourceNovel.ConsultationHistory.Count);
            foreach (var srcMsg in sourceNovel.ConsultationHistory)
            {
                newConsultationHistory.Add(new ConsultationMessage
                {
                    Id = GenerateUniqueId(10, srcMsg.Id),
                    Role = srcMsg.Role,
                    Content = srcMsg.Content,
                    CreatedAt = srcMsg.CreatedAt
                });
            }

            // 4. Collect & duplicate ALL reference assets belonging to or referenced by the source novel
            //    (regardless of checked ON/OFF state, including legacy data/assets/images/ references)
            //    AND copy all files in the source novel's reference assets directory.
            originalAssetsSnapshot = repository.LoadReferenceAssets();
            var assetById = originalAssetsSnapshot.ToDictionary(a => a.Id, StringComparer.Ordinal);

            var referencedAssetIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var id in sourceNovel.DefaultReferenceAssetIds)
            {
                if (!string.IsNullOrWhiteSpace(id)) referencedAssetIds.Add(id);
            }
            foreach (var srcChar in srcBible.Characters)
            {
                foreach (var id in srcChar.ReferenceAssetIds)
                {
                    if (!string.IsNullOrWhiteSpace(id)) referencedAssetIds.Add(id);
                }
            }
            foreach (var srcEp in sourceEpisodes)
            {
                foreach (var slot in srcEp.Illustrations)
                {
                    foreach (var id in slot.ReferenceAssetIds)
                    {
                        if (!string.IsNullOrWhiteSpace(id)) referencedAssetIds.Add(id);
                    }
                }
            }

            var assetsToDuplicate = new List<ReferenceAsset>();
            var addedSourceAssetIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var asset in originalAssetsSnapshot)
            {
                var ownedBySourceNovel = string.Equals(asset.NovelId, sourceNovel.Id, StringComparison.Ordinal);
                var referencedBySourceNovel = referencedAssetIds.Contains(asset.Id);
                if ((ownedBySourceNovel || referencedBySourceNovel) && addedSourceAssetIds.Add(asset.Id))
                {
                    assetsToDuplicate.Add(asset);
                }
            }

            var targetRefDir = paths.GetNovelReferenceAssetsDirectory(newFolderName);
            var sourceRefDir = !string.IsNullOrWhiteSpace(sourceNovel.FolderName)
                ? paths.GetNovelReferenceAssetsDirectory(sourceNovel.FolderName)
                : null;

            var assetIdMap = new Dictionary<string, string>(StringComparer.Ordinal);
            var newReferenceAssets = new List<ReferenceAsset>(assetsToDuplicate.Count);
            var copiedSourceFileMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var copiedRefImageCount = 0;

            foreach (var srcAsset in assetsToDuplicate)
            {
                ct.ThrowIfCancellationRequested();

                var newAssetId = GenerateUniqueId(12, srcAsset.Id);
                var newRelPath = string.Empty;

                if (!string.IsNullOrWhiteSpace(srcAsset.RelativeImagePath))
                {
                    var srcFullPath = paths.ResolveDataRelativePath(srcAsset.RelativeImagePath);
                    if (!File.Exists(srcFullPath))
                    {
                        throw new FileNotFoundException(
                            $"Reference image file was not found: {Path.GetFileName(srcFullPath)}",
                            srcFullPath);
                    }

                    if (copiedSourceFileMap.TryGetValue(srcFullPath, out var existingDestPath))
                    {
                        newRelPath = paths.ToPortableRelativePath(paths.DataDirectory, existingDestPath);
                    }
                    else
                    {
                        Directory.CreateDirectory(targetRefDir);
                        var destFullPath = ResolveTargetReferenceFilePath(sourceRefDir, targetRefDir, srcFullPath);
                        Directory.CreateDirectory(Path.GetDirectoryName(destFullPath)!);
                        copyFile(srcFullPath, destFullPath);
                        copiedSourceFileMap[srcFullPath] = destFullPath;
                        copiedRefImageCount++;
                        newRelPath = paths.ToPortableRelativePath(paths.DataDirectory, destFullPath);
                    }
                }

                string? remappedCharacterId = null;
                if (!string.IsNullOrWhiteSpace(srcAsset.CharacterId) &&
                    characterIdMap.TryGetValue(srcAsset.CharacterId, out var mappedCharId))
                {
                    remappedCharacterId = mappedCharId;
                }

                var clonedAsset = new ReferenceAsset
                {
                    Id = newAssetId,
                    Name = srcAsset.Name,
                    Category = srcAsset.Category,
                    RelativeImagePath = newRelPath,
                    Description = srcAsset.Description,
                    PromptHint = srcAsset.PromptHint,
                    Tags = [.. srcAsset.Tags],
                    NovelId = newNovelId,
                    CharacterId = remappedCharacterId,
                    CreatedAt = now,
                    UpdatedAt = now
                };

                assetIdMap[srcAsset.Id] = newAssetId;
                newReferenceAssets.Add(clonedAsset);
            }

            // Copy any remaining unindexed files in the source novel's reference assets directory
            if (sourceRefDir is not null && Directory.Exists(sourceRefDir))
            {
                foreach (var srcFile in Directory.EnumerateFiles(sourceRefDir, "*", SearchOption.AllDirectories))
                {
                    ct.ThrowIfCancellationRequested();
                    var fullSrc = Path.GetFullPath(srcFile);
                    if (copiedSourceFileMap.ContainsKey(fullSrc))
                    {
                        continue;
                    }

                    Directory.CreateDirectory(targetRefDir);
                    var relToRefDir = Path.GetRelativePath(sourceRefDir, fullSrc);
                    var destFullPath = EnsureUniqueFilePath(Path.Combine(targetRefDir, relToRefDir));
                    Directory.CreateDirectory(Path.GetDirectoryName(destFullPath)!);
                    copyFile(fullSrc, destFullPath);
                    copiedSourceFileMap[fullSrc] = destFullPath;
                    copiedRefImageCount++;
                }
            }

            // Remap ReferenceAssetIds on cloned characters
            foreach (var (clonedChar, srcRefIds) in sourceCharRefIdsByNewChar)
            {
                clonedChar.ReferenceAssetIds = RemapIds(srcRefIds, assetIdMap);
            }

            // 5. Build the cloned NovelProject
            var newNovel = new NovelProject
            {
                Id = newNovelId,
                FolderName = newFolderName,
                Title = newTitle,
                Author = sourceNovel.Author,
                Genre = sourceNovel.Genre,
                Synopsis = sourceNovel.Synopsis,
                Chapters = newChapters,
                Bible = new StoryBible
                {
                    WorldSetting = srcBible.WorldSetting,
                    StyleGuide = srcBible.StyleGuide,
                    ArtStyleHint = srcBible.ArtStyleHint,
                    Characters = newCharacters,
                    Relationships = newRelationships,
                    LoreEntries = newLoreEntries,
                    TimelineEvents = newTimelineEvents,
                    Foreshadowings = newForeshadowings,
                    LastUpdatedAt = now
                },
                DefaultReferenceAssetIds = RemapIds(sourceNovel.DefaultReferenceAssetIds, assetIdMap),
                ConsultationHistory = newConsultationHistory,
                CreatedAt = now,
                UpdatedAt = now
            };

            // 6. Duplicate every episode (manuscript body.txt, metadata, candidates, illustrations & version history)
            var orderedSourceEpisodes = NovelStructureOrder.OrderEpisodes(sourceNovel, sourceEpisodes);
            var newEpisodes = new List<NovelEpisode>(orderedSourceEpisodes.Count);
            var episodeIdMap = new Dictionary<string, string>(StringComparer.Ordinal);
            var usedEpisodeFolderNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var copiedIllustrationCount = 0;

            foreach (var srcEp in orderedSourceEpisodes)
            {
                ct.ThrowIfCancellationRequested();

                // Read body text without mutating source episode if not yet loaded
                var bodyText = ReadEpisodeBodyText(paths, sourceNovel, srcEp);

                var newEpId = GenerateUniqueId(12, srcEp.Id);
                episodeIdMap[srcEp.Id] = newEpId;
                var newChapterId = !string.IsNullOrWhiteSpace(srcEp.ChapterId) &&
                                   chapterIdMap.TryGetValue(srcEp.ChapterId, out var mappedChId)
                    ? mappedChId
                    : string.Empty;

                var newEpFolderName = GenerateUniqueEpisodeFolderName(srcEp, newEpId, usedEpisodeFolderNames);
                var newEpDir = paths.GetEpisodeDirectory(newFolderName, newEpFolderName);
                var newEpImagesDir = paths.GetEpisodeImagesDirectory(newFolderName, newEpFolderName);
                Directory.CreateDirectory(newEpDir);
                Directory.CreateDirectory(newEpImagesDir);

                var srcEpDir = !string.IsNullOrWhiteSpace(sourceNovel.FolderName) &&
                               !string.IsNullOrWhiteSpace(srcEp.FolderName)
                    ? paths.GetEpisodeDirectory(sourceNovel.FolderName, srcEp.FolderName)
                    : null;

                // Clone illustration slots, copy all version/selected image files, and build slot ID map
                var slotIdMap = new Dictionary<string, string>(StringComparer.Ordinal);
                var copiedEpFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var newSlots = new List<IllustrationSlot>(srcEp.Illustrations.Count);

                foreach (var srcSlot in srcEp.Illustrations)
                {
                    ct.ThrowIfCancellationRequested();

                    var newSlotId = $"ill-{GenerateUniqueId(6, srcSlot.Id)}";
                    slotIdMap[srcSlot.Id] = newSlotId;

                    var newVersions = new List<IllustrationVersion>(srcSlot.Versions.Count);
                    foreach (var srcVer in srcSlot.Versions)
                    {
                        ct.ThrowIfCancellationRequested();
                        var copiedRelPath = CopyEpisodeImageFileIfPresent(
                            paths,
                            sourceNovel.FolderName,
                            srcEp.FolderName,
                            newEpDir,
                            newEpImagesDir,
                            srcVer.RelativeImagePath,
                            copiedEpFiles,
                            copyFile,
                            ref copiedIllustrationCount);

                        newVersions.Add(new IllustrationVersion
                        {
                            VersionId = GenerateUniqueId(8, srcVer.VersionId),
                            RelativeImagePath = copiedRelPath,
                            PromptUsed = srcVer.PromptUsed,
                            Source = srcVer.Source,
                            CreatedAt = srcVer.CreatedAt
                        });
                    }

                    string? newSelectedRelPath = null;
                    if (!string.IsNullOrWhiteSpace(srcSlot.SelectedImageRelativePath))
                    {
                        newSelectedRelPath = CopyEpisodeImageFileIfPresent(
                            paths,
                            sourceNovel.FolderName,
                            srcEp.FolderName,
                            newEpDir,
                            newEpImagesDir,
                            srcSlot.SelectedImageRelativePath,
                            copiedEpFiles,
                            copyFile,
                            ref copiedIllustrationCount);
                    }

                    // Never copy transient in-flight AI "Generating" or pending "Queued" status without an image
                    var clonedStatus = srcSlot.Status is IllustrationStatus.Generating or IllustrationStatus.Queued
                        ? (!string.IsNullOrWhiteSpace(newSelectedRelPath)
                            ? IllustrationStatus.Generated
                            : srcSlot.ApprovedAt.HasValue
                                ? IllustrationStatus.Approved
                                : IllustrationStatus.Proposed)
                        : srcSlot.Status;

                    newSlots.Add(new IllustrationSlot
                    {
                        Id = newSlotId,
                        Order = srcSlot.Order,
                        Title = srcSlot.Title,
                        PlacementDescription = srcSlot.PlacementDescription,
                        Purpose = srcSlot.Purpose,
                        Prompt = srcSlot.Prompt,
                        ComfyUiPrompt = srcSlot.ComfyUiPrompt,
                        ComfyUiDispatchedFilename = srcSlot.ComfyUiDispatchedFilename,
                        Caption = srcSlot.Caption,
                        AspectRatio = srcSlot.AspectRatio,
                        IsCoverOrFrontispiece = srcSlot.IsCoverOrFrontispiece,
                        ReferenceAssetIds = RemapIds(srcSlot.ReferenceAssetIds, assetIdMap),
                        Status = clonedStatus,
                        SelectedImageRelativePath = newSelectedRelPath,
                        Versions = newVersions,
                        ApprovedAt = srcSlot.ApprovedAt,
                        LastError = srcSlot.LastError,
                        IsMarkerInserted = srcSlot.IsMarkerInserted,
                        PendingInsertAfterLine = srcSlot.PendingInsertAfterLine
                    });
                }

                // Copy any remaining unindexed image files in source episode's images/ folder
                if (srcEpDir is not null)
                {
                    var srcEpImagesDir = Path.Combine(srcEpDir, "images");
                    if (Directory.Exists(srcEpImagesDir))
                    {
                        foreach (var srcImg in Directory.EnumerateFiles(srcEpImagesDir, "*", SearchOption.AllDirectories))
                        {
                            ct.ThrowIfCancellationRequested();
                            var fullSrc = Path.GetFullPath(srcImg);
                            if (copiedEpFiles.ContainsKey(fullSrc))
                            {
                                continue;
                            }

                            var relToImages = Path.GetRelativePath(srcEpImagesDir, fullSrc);
                            var destPath = EnsureUniqueFilePath(Path.Combine(newEpImagesDir, relToImages));
                            Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
                            copyFile(fullSrc, destPath);
                            copiedEpFiles[fullSrc] = destPath;
                            copiedIllustrationCount++;
                        }
                    }
                }

                // Remap {{ILLUSTRATION:<oldId>}} tokens inside the duplicated manuscript body
                var remappedBodyText = RemapIllustrationMarkers(bodyText, slotIdMap);

                // Clone extracted setting candidates
                var newCandidates = new List<SettingCandidate>(srcEp.ExtractedCandidates.Count);
                foreach (var srcCand in srcEp.ExtractedCandidates)
                {
                    newCandidates.Add(new SettingCandidate
                    {
                        Id = $"cand-{GenerateUniqueId(8, srcCand.Id)}",
                        Kind = srcCand.Kind,
                        Name = srcCand.Name,
                        SubCategory = srcCand.SubCategory,
                        Summary = srcCand.Summary,
                        Details = srcCand.Details,
                        ExtraField1 = srcCand.ExtraField1,
                        ExtraField2 = srcCand.ExtraField2,
                        ExtraField3 = srcCand.ExtraField3,
                        ExtraField4 = srcCand.ExtraField4,
                        SourceEpisodeTitle = srcCand.SourceEpisodeTitle,
                        IsAdopted = srcCand.IsAdopted,
                        IsDismissed = srcCand.IsDismissed
                    });
                }

                var newEp = new NovelEpisode
                {
                    Id = newEpId,
                    NovelId = newNovelId,
                    ChapterId = newChapterId,
                    FolderName = newEpFolderName,
                    EpisodeNumber = srcEp.EpisodeNumber,
                    SortOrder = srcEp.SortOrder,
                    Title = srcEp.Title,
                    OutlineMemo = srcEp.OutlineMemo,
                    BodyText = remappedBodyText,
                    IsBodyLoaded = true,
                    CachedWordCount = NovelExportService.CountReadableChars(remappedBodyText),
                    Summary = srcEp.Summary,
                    KeyEventsAndChanges = srcEp.KeyEventsAndChanges,
                    TargetWordCount = srcEp.TargetWordCount,
                    Status = srcEp.Status,
                    Illustrations = newSlots,
                    ExtractedCandidates = newCandidates,
                    CreatedAt = now,
                    UpdatedAt = now
                };

                saveEpisode(newNovel, newEp);

                // Clone Revision Mode sidecar state (revision-state.json) if present
                var srcRevision = repository.LoadEpisodeRevisionState(sourceNovel, srcEp);
                if (srcRevision is not null)
                {
                    ct.ThrowIfCancellationRequested();
                    var clonedRevision = CloneEpisodeRevisionStateForDuplicate(srcRevision, newEpId, slotIdMap, now);
                    repository.SaveEpisodeRevisionState(newNovel, newEp, clonedRevision);
                }

                newEpisodes.Add(newEp);
            }

            // 7. Save duplicated novel.json & story-bible.md
            ct.ThrowIfCancellationRequested();
            saveNovel(newNovel, newEpisodes);

            // 7b. Duplicate Consultation Mode session (consultation-session.json & consultation-concept.md) if present
            Dictionary<string, string> conceptCharIdMap = new(StringComparer.Ordinal);
            var sourceConsultation = repository.LoadConsultationSession(sourceNovel);
            if (sourceConsultation is not null)
            {
                ct.ThrowIfCancellationRequested();
                var clonedSession = CloneConsultationSessionForDuplicateNovel(
                    sourceConsultation,
                    newNovelId,
                    characterIdMap,
                    relationshipIdMap,
                    loreIdMap,
                    foreshadowingIdMap,
                    chapterIdMap,
                    episodeIdMap,
                    now,
                    conceptCharIdMap);
                var conceptMd = ConsultationConceptService.BuildStandaloneConceptMarkdown(newNovel, clonedSession);
                repository.SaveConsultationSession(newNovel, clonedSession, conceptMd);
            }

            // 7c. Duplicate Plot Growth session (plot-growth.json & plot-growth.md) if present
            var sourcePlotGrowth = repository.LoadPlotGrowthSession(sourceNovel);
            if (sourcePlotGrowth is not null)
            {
                ct.ThrowIfCancellationRequested();
                var clonedPlot = ClonePlotGrowthSessionForDuplicateNovel(
                    sourcePlotGrowth,
                    newNovelId,
                    characterIdMap,
                    conceptCharIdMap,
                    chapterIdMap,
                    episodeIdMap,
                    now);
                var plotMd = PlotGrowthService.BuildStandalonePlotGrowthMarkdown(newNovel, clonedPlot);
                repository.SavePlotGrowthSession(newNovel, clonedPlot, plotMd);
            }

            // 8. Persist newly created ReferenceAssets to assets.json last (atomic rollback if it fails)
            if (newReferenceAssets.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var updatedAssets = new List<ReferenceAsset>(originalAssetsSnapshot.Count + newReferenceAssets.Count);
                updatedAssets.AddRange(originalAssetsSnapshot);
                updatedAssets.AddRange(newReferenceAssets);
                assetsWriteAttempted = true;
                saveAssets(updatedAssets);
            }

            return new NovelDuplicationResult
            {
                Success = true,
                DuplicatedNovel = newNovel,
                DuplicatedEpisodes = newEpisodes,
                AddedReferenceAssets = newReferenceAssets,
                CopiedReferenceImageCount = copiedRefImageCount,
                CopiedIllustrationImageCount = copiedIllustrationCount
            };
        }
        catch (OperationCanceledException)
        {
            RollbackFailedDuplication(createdNovelDir, assetsWriteAttempted, originalAssetsSnapshot, repository);
            throw;
        }
        catch (Exception ex)
        {
            RollbackFailedDuplication(createdNovelDir, assetsWriteAttempted, originalAssetsSnapshot, repository);
            return NovelDuplicationResult.Failed(ex.Message);
        }
    }

    private static string ReadEpisodeBodyText(PortablePathService paths, NovelProject sourceNovel, NovelEpisode srcEp)
    {
        if (srcEp.IsBodyLoaded)
        {
            return srcEp.BodyText ?? string.Empty;
        }

        if (!string.IsNullOrWhiteSpace(sourceNovel.FolderName) && !string.IsNullOrWhiteSpace(srcEp.FolderName))
        {
            var bodyPath = Path.Combine(paths.GetEpisodeDirectory(sourceNovel.FolderName, srcEp.FolderName), "body.txt");
            if (File.Exists(bodyPath))
            {
                return File.ReadAllText(bodyPath, System.Text.Encoding.UTF8);
            }
        }

        return string.Empty;
    }

    private static string CopyEpisodeImageFileIfPresent(
        PortablePathService paths,
        string sourceNovelFolder,
        string sourceEpFolder,
        string newEpDir,
        string newEpImagesDir,
        string? relativeImagePath,
        Dictionary<string, string> copiedEpFiles,
        Action<string, string> copyFile,
        ref int copiedCount)
    {
        if (string.IsNullOrWhiteSpace(relativeImagePath))
        {
            return string.Empty;
        }

        if (string.IsNullOrWhiteSpace(sourceNovelFolder) || string.IsNullOrWhiteSpace(sourceEpFolder))
        {
            return string.Empty;
        }

        var srcFullPath = paths.ResolveEpisodeRelativePath(sourceNovelFolder, sourceEpFolder, relativeImagePath);
        if (!File.Exists(srcFullPath))
        {
            throw new FileNotFoundException(
                $"Illustration image file was not found: {Path.GetFileName(srcFullPath)}",
                srcFullPath);
        }

        if (copiedEpFiles.TryGetValue(srcFullPath, out var existingDestPath))
        {
            return paths.ToPortableRelativePath(newEpDir, existingDestPath);
        }

        Directory.CreateDirectory(newEpImagesDir);
        var fileName = Path.GetFileName(srcFullPath);
        var destFullPath = EnsureUniqueFilePath(Path.Combine(newEpImagesDir, fileName));
        copyFile(srcFullPath, destFullPath);
        copiedEpFiles[srcFullPath] = destFullPath;
        copiedCount++;
        return paths.ToPortableRelativePath(newEpDir, destFullPath);
    }

    private static string ResolveTargetReferenceFilePath(string? sourceRefDir, string targetRefDir, string srcFullPath)
    {
        if (sourceRefDir is not null)
        {
            var normalizedRoot = Path.GetFullPath(sourceRefDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var normalizedSrc = Path.GetFullPath(srcFullPath);
            if (normalizedSrc.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase))
            {
                var relPath = Path.GetRelativePath(sourceRefDir, normalizedSrc);
                return EnsureUniqueFilePath(Path.Combine(targetRefDir, relPath));
            }
        }

        var fileName = Path.GetFileName(srcFullPath);
        return EnsureUniqueFilePath(Path.Combine(targetRefDir, fileName));
    }

    private static string EnsureUniqueFilePath(string candidatePath)
    {
        if (!File.Exists(candidatePath))
        {
            return candidatePath;
        }

        var dir = Path.GetDirectoryName(candidatePath) ?? string.Empty;
        var stem = Path.GetFileNameWithoutExtension(candidatePath);
        var ext = Path.GetExtension(candidatePath);
        var counter = 2;
        while (true)
        {
            var next = Path.Combine(dir, $"{stem}_{counter}{ext}");
            if (!File.Exists(next))
            {
                return next;
            }
            counter++;
        }
    }

    private static string ResolveCollisionFreeNovelFolderName(PortablePathService paths, string title, string newNovelId)
    {
        var slug = PortablePathService.SanitizePathSegment(title, "novel");
        var idPrefix = newNovelId.Length >= 6 ? newNovelId[..6] : newNovelId;
        var baseName = $"{DateTime.Now:yyyyMMdd}_{slug}_{idPrefix}";
        if (!Directory.Exists(paths.GetNovelDirectory(baseName)))
        {
            return baseName;
        }

        var counter = 2;
        while (true)
        {
            var candidate = $"{baseName}_{counter}";
            if (!Directory.Exists(paths.GetNovelDirectory(candidate)))
            {
                return candidate;
            }
            counter++;
        }
    }

    private static string GenerateUniqueEpisodeFolderName(
        NovelEpisode srcEp,
        string newEpId,
        HashSet<string> usedFolderNames)
    {
        var slug = PortablePathService.SanitizePathSegment(srcEp.Title, $"ep{srcEp.EpisodeNumber:D3}");
        var idSuffix = newEpId.Length >= 6 ? newEpId[..6] : newEpId;
        var candidate = $"ep{srcEp.EpisodeNumber:D3}_{slug}_{idSuffix}";
        if (usedFolderNames.Add(candidate))
        {
            return candidate;
        }

        var counter = 2;
        while (true)
        {
            var numbered = $"{candidate}_{counter}";
            if (usedFolderNames.Add(numbered))
            {
                return numbered;
            }
            counter++;
        }
    }

    private static List<string> RemapIds(IEnumerable<string> sourceIds, Dictionary<string, string> idMap)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var oldId in sourceIds)
        {
            if (!string.IsNullOrWhiteSpace(oldId) &&
                idMap.TryGetValue(oldId, out var newId) &&
                seen.Add(newId))
            {
                result.Add(newId);
            }
        }
        return result;
    }

    internal static string RemapIllustrationMarkers(string bodyText, IReadOnlyDictionary<string, string> slotIdMap)
    {
        if (string.IsNullOrEmpty(bodyText) || slotIdMap.Count == 0)
        {
            return bodyText;
        }

        return IllustrationMarkerRegex().Replace(bodyText, match =>
        {
            var oldId = match.Groups[1].Value;
            return slotIdMap.TryGetValue(oldId, out var newId)
                ? $"{{{{ILLUSTRATION:{newId}}}}}"
                : match.Value;
        });
    }

    private static ConsultationSession CloneConsultationSessionForDuplicateNovel(
        ConsultationSession source,
        string newNovelId,
        Dictionary<string, string> characterIdMap,
        Dictionary<string, string> relationshipIdMap,
        Dictionary<string, string> loreIdMap,
        Dictionary<string, string> foreshadowingIdMap,
        Dictionary<string, string> chapterIdMap,
        Dictionary<string, string> episodeIdMap,
        DateTimeOffset now,
        Dictionary<string, string>? conceptCharacterIdMapOut = null)
    {
        source.EnsureNonNullMembers();
        var conceptCardIdMap = new Dictionary<string, string>(StringComparer.Ordinal);
        var turnIdMap = new Dictionary<string, string>(StringComparer.Ordinal);

        var clonedConcept = new NovelConceptDocument
        {
            Title = source.Concept.Title.Clone(),
            Genre = source.Concept.Genre.Clone(),
            ThemeAndHook = source.Concept.ThemeAndHook.Clone(),
            Synopsis = source.Concept.Synopsis.Clone(),
            EndingPlan = source.Concept.EndingPlan.Clone(),
            WorldSetting = source.Concept.WorldSetting.Clone(),
            StyleGuide = source.Concept.StyleGuide.Clone(),
            ArtStyleHint = source.Concept.ArtStyleHint.Clone()
        };

        foreach (var c in source.Concept.Characters)
        {
            var copy = c.Clone(newId: true);
            if (string.Equals(copy.Id, c.Id, StringComparison.Ordinal))
            {
                copy.Id = $"cchar-{GenerateUniqueId(8, c.Id)}";
            }
            copy.LinkedStoryBibleId = RemapOptionalId(c.LinkedStoryBibleId, characterIdMap);
            conceptCardIdMap[c.Id] = copy.Id;
            if (conceptCharacterIdMapOut is not null) conceptCharacterIdMapOut[c.Id] = copy.Id;
            clonedConcept.Characters.Add(copy);
        }

        foreach (var r in source.Concept.Relationships)
        {
            var copy = r.Clone(newId: true);
            if (string.Equals(copy.Id, r.Id, StringComparison.Ordinal))
            {
                copy.Id = $"crel-{GenerateUniqueId(8, r.Id)}";
            }
            copy.LinkedStoryBibleId = RemapOptionalId(r.LinkedStoryBibleId, relationshipIdMap);
            conceptCardIdMap[r.Id] = copy.Id;
            clonedConcept.Relationships.Add(copy);
        }

        foreach (var l in source.Concept.LoreEntries)
        {
            var copy = l.Clone(newId: true);
            if (string.Equals(copy.Id, l.Id, StringComparison.Ordinal))
            {
                copy.Id = $"clore-{GenerateUniqueId(8, l.Id)}";
            }
            copy.LinkedStoryBibleId = RemapOptionalId(l.LinkedStoryBibleId, loreIdMap);
            conceptCardIdMap[l.Id] = copy.Id;
            clonedConcept.LoreEntries.Add(copy);
        }

        foreach (var f in source.Concept.Foreshadowings)
        {
            var copy = f.Clone(newId: true);
            if (string.Equals(copy.Id, f.Id, StringComparison.Ordinal))
            {
                copy.Id = $"cfsh-{GenerateUniqueId(8, f.Id)}";
            }
            copy.LinkedStoryBibleId = RemapOptionalId(f.LinkedStoryBibleId, foreshadowingIdMap);
            conceptCardIdMap[f.Id] = copy.Id;
            clonedConcept.Foreshadowings.Add(copy);
        }

        foreach (var ch in source.Concept.ChapterPlans)
        {
            var copy = ch.Clone(newId: true);
            if (string.Equals(copy.Id, ch.Id, StringComparison.Ordinal))
            {
                copy.Id = $"cch-{GenerateUniqueId(8, ch.Id)}";
            }
            copy.LinkedChapterId = RemapOptionalId(ch.LinkedChapterId, chapterIdMap);
            conceptCardIdMap[ch.Id] = copy.Id;
            for (var i = 0; i < ch.Episodes.Count && i < copy.Episodes.Count; i++)
            {
                var srcEp = ch.Episodes[i];
                var dstEp = copy.Episodes[i];
                if (string.Equals(dstEp.Id, srcEp.Id, StringComparison.Ordinal))
                {
                    dstEp.Id = $"cep-{GenerateUniqueId(8, srcEp.Id)}";
                }
                dstEp.LinkedEpisodeId = RemapOptionalId(srcEp.LinkedEpisodeId, episodeIdMap);
                conceptCardIdMap[srcEp.Id] = dstEp.Id;
            }
            clonedConcept.ChapterPlans.Add(copy);
        }

        var clonedMessages = new List<ConsultationTurn>(source.Messages.Count);
        foreach (var msg in source.Messages)
        {
            var newTurnId = $"cturn-{GenerateUniqueId(8, msg.Id)}";
            turnIdMap[msg.Id] = newTurnId;
            clonedMessages.Add(new ConsultationTurn
            {
                Id = newTurnId,
                Role = msg.Role,
                Content = msg.Content,
                FollowUpQuestions = msg.FollowUpQuestions.ToList(),
                IsCompactedIntoDigest = msg.IsCompactedIntoDigest,
                CreatedAt = msg.CreatedAt
            });
        }

        var clonedProposals = new List<ConceptUpdateProposal>(source.PendingProposals.Count);
        foreach (var prop in source.PendingProposals)
        {
            clonedProposals.Add(new ConceptUpdateProposal
            {
                ProposalId = $"cprop-{GenerateUniqueId(8, prop.ProposalId)}",
                Section = prop.Section,
                Operation = prop.Operation,
                TargetItemId = RemapOptionalId(prop.TargetItemId, conceptCardIdMap),
                TargetDisplayName = prop.TargetDisplayName,
                BeforePreview = prop.BeforePreview,
                AfterPreview = prop.AfterPreview,
                Reason = prop.Reason,
                Payload = prop.Payload.Clone(newIds: true),
                TargetsConfirmedItem = prop.TargetsConfirmedItem,
                Status = prop.Status,
                SourceTurnId = RemapOptionalId(prop.SourceTurnId, turnIdMap),
                TargetSnapshotFingerprint = prop.TargetSnapshotFingerprint,
                CreatedAt = prop.CreatedAt
            });
        }

        var clonedDigest = source.Digest.Clone();
        clonedDigest.CompactedUpToTurnId = RemapOptionalId(source.Digest.CompactedUpToTurnId, turnIdMap);

        return new ConsultationSession
        {
            SchemaVersion = source.SchemaVersion,
            SessionId = $"csess-{GenerateUniqueId(10, source.SessionId)}",
            NovelId = newNovelId,
            SeedPlot = source.SeedPlot,
            FocusArea = source.FocusArea,
            IncludeExistingNovelContext = source.IncludeExistingNovelContext,
            Concept = clonedConcept,
            Messages = clonedMessages,
            PendingProposals = clonedProposals,
            Digest = clonedDigest,
            LastHandedOffAt = source.LastHandedOffAt,
            CreatedAt = now,
            UpdatedAt = now
        };
    }

    private static PlotGrowthSession ClonePlotGrowthSessionForDuplicateNovel(
        PlotGrowthSession source,
        string newNovelId,
        Dictionary<string, string> characterIdMap,
        Dictionary<string, string> conceptCharIdMap,
        Dictionary<string, string> chapterIdMap,
        Dictionary<string, string> episodeIdMap,
        DateTimeOffset now)
    {
        source.EnsureNonNullMembers();
        var beatIdMap = new Dictionary<string, string>(StringComparer.Ordinal);
        var turnIdMap = new Dictionary<string, string>(StringComparer.Ordinal);

        var clonedBeats = new List<PlotBeat>(source.Beats.Count);
        foreach (var b in source.Beats)
        {
            var copy = b.Clone(newId: true);
            if (string.Equals(copy.Id, b.Id, StringComparison.Ordinal))
            {
                copy.Id = $"pbeat-{GenerateUniqueId(8, b.Id)}";
            }
            beatIdMap[b.Id] = copy.Id;
            clonedBeats.Add(copy);
        }

        var clonedProposals = new List<PlotBeatProposal>(source.PendingProposals.Count);
        foreach (var p in source.PendingProposals)
        {
            var copy = p.Clone(newId: true);
            copy.InsertAnchorBeatId = RemapOptionalId(p.InsertAnchorBeatId, beatIdMap);
            clonedProposals.Add(copy);
        }

        var clonedCharProposals = source.PendingCharacterProposals.Select(p => p.Clone(newId: true)).ToList();

        var clonedChars = new List<PlotGrowthCharacter>(source.AdoptedCharacters.Count);
        foreach (var c in source.AdoptedCharacters)
        {
            var copy = c.Clone(newId: true);
            copy.LinkedStoryBibleId = RemapOptionalId(c.LinkedStoryBibleId, characterIdMap);
            copy.LinkedConceptCharacterId = RemapOptionalId(c.LinkedConceptCharacterId, conceptCharIdMap);
            clonedChars.Add(copy);
        }

        var clonedMessages = new List<ConsultationTurn>(source.Messages.Count);
        foreach (var msg in source.Messages)
        {
            var newTurnId = $"cturn-{GenerateUniqueId(8, msg.Id)}";
            turnIdMap[msg.Id] = newTurnId;
            clonedMessages.Add(new ConsultationTurn
            {
                Id = newTurnId,
                Role = msg.Role,
                Content = msg.Content,
                FollowUpQuestions = msg.FollowUpQuestions.ToList(),
                IsCompactedIntoDigest = msg.IsCompactedIntoDigest,
                CreatedAt = msg.CreatedAt
            });
        }

        var clonedDigest = source.Digest.Clone();
        clonedDigest.CompactedUpToTurnId = RemapOptionalId(source.Digest.CompactedUpToTurnId, turnIdMap);

        PlotChapterStructureDraft? clonedOrg = null;
        if (source.OrganizedStructure is not null)
        {
            clonedOrg = source.OrganizedStructure.Clone(newIds: true);
            for (var i = 0; i < source.OrganizedStructure.Chapters.Count && i < clonedOrg.Chapters.Count; i++)
            {
                var srcCh = source.OrganizedStructure.Chapters[i];
                var dstCh = clonedOrg.Chapters[i];
                dstCh.LinkedChapterId = RemapOptionalId(srcCh.LinkedChapterId, chapterIdMap);
                for (var j = 0; j < srcCh.Episodes.Count && j < dstCh.Episodes.Count; j++)
                {
                    dstCh.Episodes[j].LinkedEpisodeId = RemapOptionalId(srcCh.Episodes[j].LinkedEpisodeId, episodeIdMap);
                }
            }
        }

        return new PlotGrowthSession
        {
            SchemaVersion = source.SchemaVersion,
            SessionId = $"pgrow-{GenerateUniqueId(10, source.SessionId)}",
            NovelId = newNovelId,
            CoreSeedPlot = source.CoreSeedPlot,
            ScaleTarget = new PlotScaleTarget
            {
                TargetWordsPerEpisode = source.ScaleTarget.TargetWordsPerEpisode,
                TargetEpisodeCount = source.ScaleTarget.TargetEpisodeCount,
                IsUserCustomized = source.ScaleTarget.IsUserCustomized,
                LastEstimatedContextLength = source.ScaleTarget.LastEstimatedContextLength,
                LastRecommendedWordsPerEpisode = source.ScaleTarget.LastRecommendedWordsPerEpisode,
                LastRecommendedEpisodeCount = source.ScaleTarget.LastRecommendedEpisodeCount
            },
            IncludeExistingBibleAndConcept = source.IncludeExistingBibleAndConcept,
            Beats = clonedBeats,
            PendingProposals = clonedProposals,
            PendingCharacterProposals = clonedCharProposals,
            AdoptedCharacters = clonedChars,
            RejectedProposalNotes = source.RejectedProposalNotes.ToList(),
            Messages = clonedMessages,
            Digest = clonedDigest,
            OrganizedStructure = clonedOrg,
            LastHandedOffAt = source.LastHandedOffAt,
            CreatedAt = now,
            UpdatedAt = now
        };
    }

    private static string? RemapOptionalId(string? oldId, Dictionary<string, string> map)
    {
        if (string.IsNullOrWhiteSpace(oldId))
        {
            return null;
        }

        return map.TryGetValue(oldId, out var mapped) ? mapped : null;
    }

    private static EpisodeRevisionState CloneEpisodeRevisionStateForDuplicate(
        EpisodeRevisionState source,
        string newEpisodeId,
        Dictionary<string, string> slotIdMap,
        DateTimeOffset now)
    {
        source.EnsureNonNullMembers();
        var proposalIdMap = new Dictionary<string, string>(StringComparer.Ordinal);
        var clonedProposals = new List<RevisionProposalRecord>(source.Proposals.Count);

        foreach (var srcProp in source.Proposals)
        {
            var newPropId = $"rev-{GenerateUniqueId(8, srcProp.Id)}";
            proposalIdMap[srcProp.Id] = newPropId;

            var remappedAssembled = RemapIllustrationMarkers(srcProp.AssembledText, slotIdMap);
            clonedProposals.Add(new RevisionProposalRecord
            {
                Id = newPropId,
                CreatedAt = srcProp.CreatedAt,
                Instruction = srcProp.Instruction,
                PresetKey = srcProp.PresetKey,
                ProviderSummary = srcProp.ProviderSummary,
                Summary = srcProp.Summary,
                SourceBodyHash = srcProp.SourceBodyHash,
                SourceLocksHash = srcProp.SourceLocksHash,
                SourceLockedParagraphs = srcProp.SourceLockedParagraphs.Select(a => new LockedParagraphAnchor
                {
                    LineIndex = a.LineIndex,
                    Text = RemapIllustrationMarkers(a.Text, slotIdMap)
                }).ToList(),
                AnchorBlocks = srcProp.AnchorBlocks.Select(ab => new RevisionAnchorBlockSummary
                {
                    AnchorId = ab.AnchorId,
                    Text = RemapIllustrationMarkers(ab.Text, slotIdMap),
                    HasUserLockedLines = ab.HasUserLockedLines,
                    IsScopeFrozen = ab.IsScopeFrozen
                }).ToList(),
                SlotChanges = srcProp.SlotChanges.Select(sc => new RevisionSlotChange
                {
                    SlotId = sc.SlotId,
                    SlotIndex = sc.SlotIndex,
                    OriginalText = RemapIllustrationMarkers(sc.OriginalText, slotIdMap),
                    ProposedText = RemapIllustrationMarkers(sc.ProposedText, slotIdMap),
                    Note = sc.Note,
                    IsApplied = sc.IsApplied
                }).ToList(),
                AssembledText = remappedAssembled,
                AssembledLockedLineIndices = [.. srcProp.AssembledLockedLineIndices],
                IsFullyApplied = srcProp.IsFullyApplied,
                SanitizedBoundaryCount = srcProp.SanitizedBoundaryCount,
                IgnoredUnknownSlotCount = srcProp.IgnoredUnknownSlotCount
            });
        }

        string? remappedSelectedProposal = null;
        if (!string.IsNullOrWhiteSpace(source.SelectedProposalId) &&
            proposalIdMap.TryGetValue(source.SelectedProposalId, out var mappedSelId))
        {
            remappedSelectedProposal = mappedSelId;
        }

        return new EpisodeRevisionState
        {
            SchemaVersion = source.SchemaVersion,
            EpisodeId = newEpisodeId,
            SyncedBodyHash = source.SyncedBodyHash,
            LockedParagraphs = source.LockedParagraphs.Select(a => new LockedParagraphAnchor
            {
                LineIndex = a.LineIndex,
                Text = RemapIllustrationMarkers(a.Text, slotIdMap)
            }).ToList(),
            LastInstruction = source.LastInstruction,
            LastPresetKey = source.LastPresetKey,
            TargetWordCountOverride = source.TargetWordCountOverride,
            SelectedProposalId = remappedSelectedProposal,
            Proposals = clonedProposals,
            UpdatedAt = now
        };
    }

    private static string GenerateUniqueId(int length, string? avoidId)
    {
        for (var i = 0; i < 8; i++)
        {
            var candidate = Guid.NewGuid().ToString("N")[..length];
            if (!string.Equals(candidate, avoidId, StringComparison.Ordinal))
            {
                return candidate;
            }
        }
        return Guid.NewGuid().ToString("N")[..length];
    }

    private static void RollbackFailedDuplication(
        string? createdNovelDir,
        bool assetsWriteAttempted,
        List<ReferenceAsset>? originalAssetsSnapshot,
        WorkspaceRepository repository)
    {
        if (assetsWriteAttempted && originalAssetsSnapshot is not null)
        {
            try
            {
                repository.SaveReferenceAssets(originalAssetsSnapshot);
            }
            catch
            {
                // Best-effort restore of pre-existing assets index
            }
        }

        if (!string.IsNullOrWhiteSpace(createdNovelDir))
        {
            try
            {
                if (Directory.Exists(createdNovelDir))
                {
                    Directory.Delete(createdNovelDir, recursive: true);
                }
            }
            catch
            {
                // Best-effort cleanup of ONLY the newly created novel directory
            }
        }
    }

    [GeneratedRegex(@"\{\{ILLUSTRATION:([^}\r\n]+)\}\}", RegexOptions.CultureInvariant)]
    private static partial Regex IllustrationMarkerRegex();
}
