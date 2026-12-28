using System.IO;
using AINovelGarden.Models;
using AINovelGarden.ViewModels;

namespace AINovelGarden.Services;

public enum StoryBibleCardKind
{
    Character,
    Relationship,
    Lore,
    TimelineEvent,
    Foreshadowing
}

/// <summary>
/// Drag-and-drop payload carried between Story Bible views within the same window
/// (reorder) or across different windows/novels (copy).
/// </summary>
public sealed class StoryBibleDragPayload
{
    public required Guid SourceWindowId { get; init; }
    public required string SourceNovelId { get; init; }
    public required StoryBibleCardKind Kind { get; init; }
    public required ReorderableBibleItemViewModel ItemViewModel { get; init; }
}

public sealed class StoryBibleCardCopyResult
{
    public bool Success { get; init; }
    public StoryBibleCardKind Kind { get; init; }
    public object? ClonedModel { get; init; }
    public int InsertedIndex { get; init; } = -1;
    public List<ReferenceAsset> CopiedAssets { get; init; } = [];
    public int CopiedImageCount { get; init; }
    public int SkippedExistingImageCount { get; init; }
    public string? ErrorMessage { get; init; }

    public static StoryBibleCardCopyResult Failed(StoryBibleCardKind kind, string errorMessage) => new()
    {
        Success = false,
        Kind = kind,
        ErrorMessage = errorMessage
    };
}

/// <summary>
/// Unified Story Bible card cloning and cross-novel copy service.
/// Reused by both same-novel duplication and cross-window/cross-novel drag-and-drop copying.
/// Guarantees transactional safety: on any file copy or save failure, only newly created
/// files/assets/cards from the failed operation are rolled back; pre-existing data is untouched.
/// </summary>
public static class StoryBibleCardCopyService
{
    public static StoryBibleCardKind ResolveKind(ReorderableBibleItemViewModel item) => item switch
    {
        CharacterItemViewModel => StoryBibleCardKind.Character,
        RelationshipItemViewModel => StoryBibleCardKind.Relationship,
        LoreItemViewModel => StoryBibleCardKind.Lore,
        TimelineEventItemViewModel => StoryBibleCardKind.TimelineEvent,
        ForeshadowingItemViewModel => StoryBibleCardKind.Foreshadowing,
        _ => throw new ArgumentOutOfRangeException(nameof(item), $"Unsupported Story Bible item type: {item.GetType().Name}")
    };

    public static CharacterProfile CloneCharacter(
        CharacterProfile src,
        bool? overrideIsEnabled = null,
        bool copyReferenceAssetIds = false) => new()
    {
        Name = src.Name,
        ManagementLabel = src.ManagementLabel,
        IsEnabled = overrideIsEnabled ?? src.IsEnabled,
        Reading = src.Reading,
        Role = src.Role,
        AgeOrGeneration = src.AgeOrGeneration,
        Gender = src.Gender,
        Species = src.Species,
        Appearance = src.Appearance,
        Personality = src.Personality,
        SpeechStyle = src.SpeechStyle,
        Abilities = src.Abilities,
        CurrentStatusAndChanges = src.CurrentStatusAndChanges,
        ReferenceAssetIds = copyReferenceAssetIds ? [.. src.ReferenceAssetIds] : []
    };

    public static CharacterRelationship CloneRelationship(
        CharacterRelationship src,
        bool? overrideIsEnabled = null) => new()
    {
        IsEnabled = overrideIsEnabled ?? src.IsEnabled,
        FromCharacterName = src.FromCharacterName,
        ToCharacterName = src.ToCharacterName,
        RelationType = src.RelationType,
        Description = src.Description
    };

    public static LoreEntry CloneLoreEntry(
        LoreEntry src,
        bool? overrideIsEnabled = null) => new()
    {
        Name = src.Name,
        ManagementLabel = src.ManagementLabel,
        IsEnabled = overrideIsEnabled ?? src.IsEnabled,
        Category = src.Category,
        Summary = src.Summary,
        Details = src.Details
    };

    public static TimelineEvent CloneTimelineEvent(
        TimelineEvent src,
        bool? overrideIsEnabled = null) => new()
    {
        IsEnabled = overrideIsEnabled ?? src.IsEnabled,
        EpisodeLabel = src.EpisodeLabel,
        Title = src.Title,
        Description = src.Description,
        CharacterChanges = src.CharacterChanges
    };

    public static ForeshadowingEntry CloneForeshadowing(ForeshadowingEntry src) => new()
    {
        Title = src.Title,
        Description = src.Description,
        PlantedInEpisode = src.PlantedInEpisode,
        Status = src.Status,
        ResolutionNotes = src.ResolutionNotes
    };

    public static StoryBibleCardCopyResult CopyCardAcrossNovels(
        PortablePathService paths,
        WorkspaceRepository repository,
        NovelProject targetNovel,
        IReadOnlyList<NovelEpisode> targetEpisodes,
        StoryBibleCardKind kind,
        object sourceModel,
        int? insertIndex = null,
        Action<string, string>? copyFileAction = null,
        Action<IEnumerable<ReferenceAsset>>? saveAssetsAction = null,
        Action<NovelProject, IReadOnlyList<NovelEpisode>>? saveNovelAction = null)
    {
        var copyFile = copyFileAction ?? ((src, dst) => File.Copy(src, dst, overwrite: false));
        var saveAssets = saveAssetsAction ?? repository.SaveReferenceAssets;
        var saveNovel = saveNovelAction ?? ((n, eps) => repository.SaveNovel(n, eps));

        var newlyCreatedFiles = new List<string>();
        var newlyCreatedAssets = new List<ReferenceAsset>();
        var skippedExistingImageCount = 0;

        List<ReferenceAsset>? originalAssetsSnapshot = null;
        var assetsIndexSaved = false;
        object? insertedCard = null;
        var previousBibleUpdatedAt = targetNovel.Bible.LastUpdatedAt;

        try
        {
            object clonedModel;

            switch (kind)
            {
                case StoryBibleCardKind.Character when sourceModel is CharacterProfile srcChar:
                {
                    var clonedChar = CloneCharacter(srcChar, overrideIsEnabled: null, copyReferenceAssetIds: false);

                    // Ensure target novel has a persisted folder name before resolving its reference assets directory
                    if (string.IsNullOrWhiteSpace(targetNovel.FolderName))
                    {
                        saveNovel(targetNovel, targetEpisodes);
                    }

                    // Selective reference image copy: ONLY checked-ON assets on source card
                    if (srcChar.ReferenceAssetIds.Count > 0)
                    {
                        originalAssetsSnapshot = repository.LoadReferenceAssets();
                        var assetById = originalAssetsSnapshot.ToDictionary(a => a.Id, StringComparer.Ordinal);
                        var targetRefDir = paths.GetNovelReferenceAssetsDirectory(targetNovel.FolderName);

                        var existingTargetAssetsByFileName = new Dictionary<string, ReferenceAsset>(StringComparer.OrdinalIgnoreCase);
                        foreach (var existingAsset in originalAssetsSnapshot)
                        {
                            if (string.Equals(existingAsset.NovelId, targetNovel.Id, StringComparison.Ordinal) &&
                                !string.IsNullOrWhiteSpace(existingAsset.RelativeImagePath))
                            {
                                var fn = Path.GetFileName(existingAsset.RelativeImagePath);
                                if (!string.IsNullOrWhiteSpace(fn) && !existingTargetAssetsByFileName.ContainsKey(fn))
                                {
                                    existingTargetAssetsByFileName[fn] = existingAsset;
                                }
                            }
                        }

                        var processedSourceIds = new HashSet<string>(StringComparer.Ordinal);
                        foreach (var srcAssetId in srcChar.ReferenceAssetIds)
                        {
                            if (string.IsNullOrWhiteSpace(srcAssetId) || !processedSourceIds.Add(srcAssetId))
                            {
                                continue;
                            }

                            if (!assetById.TryGetValue(srcAssetId, out var srcAsset) ||
                                string.IsNullOrWhiteSpace(srcAsset.RelativeImagePath))
                            {
                                continue;
                            }

                            var sourceFullPath = paths.ResolveDataRelativePath(srcAsset.RelativeImagePath);
                            var fileName = Path.GetFileName(sourceFullPath);
                            if (string.IsNullOrWhiteSpace(fileName))
                            {
                                continue;
                            }

                            var destFullPath = Path.Combine(targetRefDir, fileName);

                            // Same-name file already exists in target novel -> do NOT copy/overwrite; check ON existing target image!
                            if (existingTargetAssetsByFileName.TryGetValue(fileName, out var existingTargetAsset))
                            {
                                skippedExistingImageCount++;
                                if (!clonedChar.ReferenceAssetIds.Contains(existingTargetAsset.Id, StringComparer.Ordinal))
                                {
                                    clonedChar.ReferenceAssetIds.Add(existingTargetAsset.Id);
                                }
                                continue;
                            }

                            if (File.Exists(destFullPath))
                            {
                                // Pre-existing unindexed file in target novel's directory: do NOT overwrite and never mark for deletion on rollback.
                                skippedExistingImageCount++;
                                var linkedExistingAsset = new ReferenceAsset
                                {
                                    Id = Guid.NewGuid().ToString("N")[..12],
                                    Name = srcAsset.Name,
                                    Category = srcAsset.Category,
                                    RelativeImagePath = paths.ToPortableRelativePath(paths.DataDirectory, destFullPath),
                                    Description = srcAsset.Description,
                                    PromptHint = srcAsset.PromptHint,
                                    Tags = [.. srcAsset.Tags],
                                    NovelId = targetNovel.Id,
                                    CharacterId = clonedChar.Id,
                                    CreatedAt = DateTimeOffset.Now,
                                    UpdatedAt = DateTimeOffset.Now
                                };
                                newlyCreatedAssets.Add(linkedExistingAsset);
                                existingTargetAssetsByFileName[fileName] = linkedExistingAsset;
                                clonedChar.ReferenceAssetIds.Add(linkedExistingAsset.Id);
                                continue;
                            }

                            if (!File.Exists(sourceFullPath))
                            {
                                throw new FileNotFoundException(
                                    $"Reference image file was not found: {fileName}",
                                    sourceFullPath);
                            }

                            Directory.CreateDirectory(targetRefDir);
                            copyFile(sourceFullPath, destFullPath);
                            newlyCreatedFiles.Add(destFullPath);

                            var copiedAsset = new ReferenceAsset
                            {
                                Id = Guid.NewGuid().ToString("N")[..12],
                                Name = srcAsset.Name,
                                Category = srcAsset.Category,
                                RelativeImagePath = paths.ToPortableRelativePath(paths.DataDirectory, destFullPath),
                                Description = srcAsset.Description,
                                PromptHint = srcAsset.PromptHint,
                                Tags = [.. srcAsset.Tags],
                                NovelId = targetNovel.Id,
                                CharacterId = clonedChar.Id,
                                CreatedAt = DateTimeOffset.Now,
                                UpdatedAt = DateTimeOffset.Now
                            };

                            newlyCreatedAssets.Add(copiedAsset);
                            existingTargetAssetsByFileName[fileName] = copiedAsset;
                            clonedChar.ReferenceAssetIds.Add(copiedAsset.Id);
                        }

                        if (newlyCreatedAssets.Count > 0)
                        {
                            var updatedAssets = new List<ReferenceAsset>(originalAssetsSnapshot.Count + newlyCreatedAssets.Count);
                            updatedAssets.AddRange(originalAssetsSnapshot);
                            updatedAssets.AddRange(newlyCreatedAssets);
                            saveAssets(updatedAssets);
                            assetsIndexSaved = true;
                        }
                    }

                    clonedModel = clonedChar;
                    var idx = ClampInsertIndex(insertIndex, targetNovel.Bible.Characters.Count);
                    targetNovel.Bible.Characters.Insert(idx, clonedChar);
                    insertedCard = clonedChar;
                    targetNovel.Bible.LastUpdatedAt = DateTimeOffset.Now;
                    saveNovel(targetNovel, targetEpisodes);

                    return new StoryBibleCardCopyResult
                    {
                        Success = true,
                        Kind = kind,
                        ClonedModel = clonedModel,
                        InsertedIndex = idx,
                        CopiedAssets = newlyCreatedAssets,
                        CopiedImageCount = newlyCreatedFiles.Count,
                        SkippedExistingImageCount = skippedExistingImageCount
                    };
                }

                case StoryBibleCardKind.Relationship when sourceModel is CharacterRelationship srcRel:
                {
                    var clonedRel = CloneRelationship(srcRel, overrideIsEnabled: null);
                    var idx = ClampInsertIndex(insertIndex, targetNovel.Bible.Relationships.Count);
                    targetNovel.Bible.Relationships.Insert(idx, clonedRel);
                    insertedCard = clonedRel;
                    targetNovel.Bible.LastUpdatedAt = DateTimeOffset.Now;
                    saveNovel(targetNovel, targetEpisodes);

                    return new StoryBibleCardCopyResult
                    {
                        Success = true,
                        Kind = kind,
                        ClonedModel = clonedRel,
                        InsertedIndex = idx
                    };
                }

                case StoryBibleCardKind.Lore when sourceModel is LoreEntry srcLore:
                {
                    var clonedLore = CloneLoreEntry(srcLore, overrideIsEnabled: null);
                    var idx = ClampInsertIndex(insertIndex, targetNovel.Bible.LoreEntries.Count);
                    targetNovel.Bible.LoreEntries.Insert(idx, clonedLore);
                    insertedCard = clonedLore;
                    targetNovel.Bible.LastUpdatedAt = DateTimeOffset.Now;
                    saveNovel(targetNovel, targetEpisodes);

                    return new StoryBibleCardCopyResult
                    {
                        Success = true,
                        Kind = kind,
                        ClonedModel = clonedLore,
                        InsertedIndex = idx
                    };
                }

                case StoryBibleCardKind.TimelineEvent when sourceModel is TimelineEvent srcEvent:
                {
                    var clonedEvent = CloneTimelineEvent(srcEvent, overrideIsEnabled: null);
                    var idx = ClampInsertIndex(insertIndex, targetNovel.Bible.TimelineEvents.Count);
                    targetNovel.Bible.TimelineEvents.Insert(idx, clonedEvent);
                    insertedCard = clonedEvent;
                    targetNovel.Bible.LastUpdatedAt = DateTimeOffset.Now;
                    saveNovel(targetNovel, targetEpisodes);

                    return new StoryBibleCardCopyResult
                    {
                        Success = true,
                        Kind = kind,
                        ClonedModel = clonedEvent,
                        InsertedIndex = idx
                    };
                }

                case StoryBibleCardKind.Foreshadowing when sourceModel is ForeshadowingEntry srcFsh:
                {
                    var clonedFsh = CloneForeshadowing(srcFsh);
                    var idx = ClampInsertIndex(insertIndex, targetNovel.Bible.Foreshadowings.Count);
                    targetNovel.Bible.Foreshadowings.Insert(idx, clonedFsh);
                    insertedCard = clonedFsh;
                    targetNovel.Bible.LastUpdatedAt = DateTimeOffset.Now;
                    saveNovel(targetNovel, targetEpisodes);

                    return new StoryBibleCardCopyResult
                    {
                        Success = true,
                        Kind = kind,
                        ClonedModel = clonedFsh,
                        InsertedIndex = idx
                    };
                }

                default:
                    return StoryBibleCardCopyResult.Failed(kind, "Unsupported Story Bible card type.");
            }
        }
        catch (Exception ex)
        {
            // Transactional rollback: undo ONLY data created by this failed copy attempt.
            RollbackFailedCopy(
                targetNovel,
                previousBibleUpdatedAt,
                insertedCard,
                assetsIndexSaved,
                originalAssetsSnapshot,
                repository,
                newlyCreatedFiles);

            return StoryBibleCardCopyResult.Failed(kind, ex.Message);
        }
    }

    private static int ClampInsertIndex(int? insertIndex, int count)
        => insertIndex.HasValue ? Math.Clamp(insertIndex.Value, 0, count) : count;

    private static void RollbackFailedCopy(
        NovelProject targetNovel,
        DateTimeOffset previousBibleUpdatedAt,
        object? insertedCard,
        bool assetsIndexSaved,
        List<ReferenceAsset>? originalAssetsSnapshot,
        WorkspaceRepository repository,
        List<string> newlyCreatedFiles)
    {
        if (insertedCard is not null)
        {
            switch (insertedCard)
            {
                case CharacterProfile c:
                    targetNovel.Bible.Characters.Remove(c);
                    break;
                case CharacterRelationship r:
                    targetNovel.Bible.Relationships.Remove(r);
                    break;
                case LoreEntry l:
                    targetNovel.Bible.LoreEntries.Remove(l);
                    break;
                case TimelineEvent ev:
                    targetNovel.Bible.TimelineEvents.Remove(ev);
                    break;
                case ForeshadowingEntry f:
                    targetNovel.Bible.Foreshadowings.Remove(f);
                    break;
            }
            targetNovel.Bible.LastUpdatedAt = previousBibleUpdatedAt;
        }

        if (assetsIndexSaved && originalAssetsSnapshot is not null)
        {
            try
            {
                repository.SaveReferenceAssets(originalAssetsSnapshot);
            }
            catch
            {
                // Best-effort rollback of assets index
            }
        }

        foreach (var createdFile in newlyCreatedFiles)
        {
            try
            {
                if (File.Exists(createdFile))
                {
                    File.Delete(createdFile);
                }
            }
            catch
            {
                // Best-effort cleanup of newly created file only; never touch pre-existing files
            }
        }
    }
}
