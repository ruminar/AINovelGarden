using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using AINovelGarden.Models;

namespace AINovelGarden.Services;

public sealed class EpisodeImageSyncResult
{
    public int AddedVersionsCount { get; init; }
    public int AutoSelectedSlotsCount { get; init; }
    public bool AnyChanges => AddedVersionsCount > 0 || AutoSelectedSlotsCount > 0;
}

public sealed class EpisodeFolderImageItem
{
    public required string FileName { get; init; }
    public required string RelativeImagePath { get; init; }
    public required string AbsoluteImagePath { get; init; }
    public DateTime LastWriteTime { get; init; }
    public long FileSizeBytes { get; init; }
    public bool IsRecommendedForSlot { get; init; }
    public bool IsCurrentlySelected { get; init; }

    public string MetaText => $"{LastWriteTime:yyyy/MM/dd HH:mm} · {FormatSize(FileSizeBytes)}";

    private static string FormatSize(long bytes) => bytes switch
    {
        >= 1024 * 1024 => $"{bytes / (1024.0 * 1024.0):F1} MB",
        >= 1024 => $"{bytes / 1024.0:F0} KB",
        _ => $"{bytes} B"
    };
}

/// <summary>
/// Scans an episode's images/ directory for externally generated images (e.g. ComfyUI Image Saver
/// outputs such as "凍りつく視線_0001.jpg"), safely integrates newly discovered readable files into
/// IllustrationSlot.Versions, auto-selects the first image ONLY when a slot has no image selected yet,
/// and provides image listings for the Episode Image Folder Picker.
/// </summary>
public static partial class EpisodeImageSyncService
{
    private static readonly HashSet<string> SupportedImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".webp"
    };

    /// <summary>
    /// Synchronizes all slots in an episode against existing readable images in episodes/&lt;ep&gt;/images/.
    /// Never overwrites an already-selected image, and skips 0-byte or write-locked files safely.
    /// </summary>
    public static EpisodeImageSyncResult SyncEpisodeSlots(
        PortablePathService paths,
        NovelProject? ownerNovel,
        NovelEpisode episode)
    {
        if (string.IsNullOrWhiteSpace(episode.FolderName) || episode.Illustrations.Count == 0)
        {
            return new EpisodeImageSyncResult();
        }

        var epDir = paths.GetEpisodeDirectory(ownerNovel?.FolderName, episode.FolderName);
        var imagesDir = paths.GetEpisodeImagesDirectory(ownerNovel?.FolderName, episode.FolderName);
        if (!Directory.Exists(imagesDir))
        {
            return new EpisodeImageSyncResult();
        }

        List<FileInfo> allImageFiles;
        try
        {
            allImageFiles = new DirectoryInfo(imagesDir)
                .EnumerateFiles()
                .Where(f => SupportedImageExtensions.Contains(f.Extension))
                .ToList();
        }
        catch
        {
            return new EpisodeImageSyncResult();
        }

        if (allImageFiles.Count == 0)
        {
            return new EpisodeImageSyncResult();
        }

        // Precompute which stems are explicitly claimed by each slot's ComfyUiDispatchedFilename
        var explicitOwnerByStem = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in episode.Illustrations)
        {
            if (!string.IsNullOrWhiteSpace(s.ComfyUiDispatchedFilename))
            {
                explicitOwnerByStem.TryAdd(s.ComfyUiDispatchedFilename.Trim(), s.Id);
            }
        }

        var addedVersions = 0;
        var autoSelected = 0;

        foreach (var slot in episode.Illustrations)
        {
            var candidateStems = BuildCandidateStemsForSlot(slot, episode.Illustrations, explicitOwnerByStem);
            if (candidateStems.Count == 0) continue;

            var matched = new List<(FileInfo File, long SeqNum, int Priority)>();
            foreach (var file in allImageFiles)
            {
                var nameWithoutExt = Path.GetFileNameWithoutExtension(file.Name);
                for (var p = 0; p < candidateStems.Count; p++)
                {
                    if (TryMatchNumberedImage(nameWithoutExt, candidateStems[p], out var seqNum))
                    {
                        if (IsReadableCompleteImageFile(file))
                        {
                            matched.Add((file, seqNum, p));
                        }
                        break;
                    }
                }
            }

            if (matched.Count == 0) continue;

            matched.Sort((a, b) =>
            {
                var pCmp = a.Priority.CompareTo(b.Priority);
                if (pCmp != 0) return pCmp;
                var sCmp = a.SeqNum.CompareTo(b.SeqNum);
                if (sCmp != 0) return sCmp;
                return StringComparer.OrdinalIgnoreCase.Compare(a.File.Name, b.File.Name);
            });

            var existingRelPaths = new HashSet<string>(
                slot.Versions.Select(v => v.RelativeImagePath),
                StringComparer.OrdinalIgnoreCase);

            string? firstMatchedRelPath = null;
            foreach (var item in matched)
            {
                var relPath = paths.ToPortableRelativePath(epDir, item.File.FullName);
                firstMatchedRelPath ??= relPath;

                if (existingRelPaths.Add(relPath))
                {
                    slot.Versions.Add(new IllustrationVersion
                    {
                        RelativeImagePath = relPath,
                        PromptUsed = !string.IsNullOrWhiteSpace(slot.ComfyUiPrompt) ? slot.ComfyUiPrompt : slot.Prompt,
                        Source = "ComfyUI",
                        CreatedAt = new DateTimeOffset(item.File.LastWriteTime)
                    });
                    addedVersions++;
                }
            }

            // Auto-select the first generated image ONLY when no image is currently selected
            if (string.IsNullOrWhiteSpace(slot.SelectedImageRelativePath) &&
                !string.IsNullOrWhiteSpace(firstMatchedRelPath))
            {
                slot.SelectedImageRelativePath = firstMatchedRelPath;
                slot.Status = IllustrationStatus.Generated;
                slot.LastError = null;
                autoSelected++;
            }
        }

        return new EpisodeImageSyncResult
        {
            AddedVersionsCount = addedVersions,
            AutoSelectedSlotsCount = autoSelected
        };
    }

    /// <summary>
    /// Lists all readable image files in the episode's images/ directory for the "Pick from Image Folder" dialog.
    /// Files matching the active slot's filename/title or already in its versions are sorted first.
    /// </summary>
    public static List<EpisodeFolderImageItem> ListEpisodeFolderImages(
        PortablePathService paths,
        NovelProject? ownerNovel,
        NovelEpisode episode,
        IllustrationSlot? activeSlot)
    {
        if (string.IsNullOrWhiteSpace(episode.FolderName))
        {
            return [];
        }

        var epDir = paths.GetEpisodeDirectory(ownerNovel?.FolderName, episode.FolderName);
        var imagesDir = paths.GetEpisodeImagesDirectory(ownerNovel?.FolderName, episode.FolderName);
        if (!Directory.Exists(imagesDir))
        {
            return [];
        }

        var recommendedStems = new List<string>();
        var slotVersionPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var selectedRel = activeSlot?.SelectedImageRelativePath ?? string.Empty;

        if (activeSlot is not null)
        {
            if (!string.IsNullOrWhiteSpace(activeSlot.ComfyUiDispatchedFilename))
            {
                recommendedStems.Add(activeSlot.ComfyUiDispatchedFilename.Trim());
            }
            var titleStem = ComfyUiIllustrationService.SanitizeFilenameStem(activeSlot.Title, activeSlot.Id);
            if (!recommendedStems.Contains(titleStem, StringComparer.OrdinalIgnoreCase))
            {
                recommendedStems.Add(titleStem);
            }
            foreach (var v in activeSlot.Versions)
            {
                slotVersionPaths.Add(v.RelativeImagePath);
            }
        }

        var items = new List<EpisodeFolderImageItem>();
        try
        {
            foreach (var file in new DirectoryInfo(imagesDir).EnumerateFiles())
            {
                if (!SupportedImageExtensions.Contains(file.Extension)) continue;
                if (!IsReadableCompleteImageFile(file)) continue;

                var relPath = paths.ToPortableRelativePath(epDir, file.FullName);
                var nameWithoutExt = Path.GetFileNameWithoutExtension(file.Name);
                var isMatch = slotVersionPaths.Contains(relPath) ||
                              recommendedStems.Any(stem =>
                                  TryMatchNumberedImage(nameWithoutExt, stem, out _) ||
                                  nameWithoutExt.StartsWith(stem, StringComparison.OrdinalIgnoreCase));

                items.Add(new EpisodeFolderImageItem
                {
                    FileName = file.Name,
                    RelativeImagePath = relPath,
                    AbsoluteImagePath = file.FullName,
                    LastWriteTime = file.LastWriteTime,
                    FileSizeBytes = file.Length,
                    IsRecommendedForSlot = isMatch,
                    IsCurrentlySelected = !string.IsNullOrWhiteSpace(selectedRel) &&
                                          string.Equals(relPath, selectedRel, StringComparison.OrdinalIgnoreCase)
                });
            }
        }
        catch
        {
            return items;
        }

        return items
            .OrderByDescending(i => i.IsCurrentlySelected)
            .ThenByDescending(i => i.IsRecommendedForSlot)
            .ThenBy(i => i.FileName, NaturalStringComparer.Instance)
            .ToList();
    }

    /// <summary>
    /// Selects an image already inside episodes/&lt;ep&gt;/images/ without duplicating the file on disk.
    /// </summary>
    public static IllustrationVersion AdoptExistingEpisodeImage(
        IllustrationSlot slot,
        EpisodeFolderImageItem item)
    {
        var existing = slot.Versions.FirstOrDefault(
            v => string.Equals(v.RelativeImagePath, item.RelativeImagePath, StringComparison.OrdinalIgnoreCase));

        IllustrationVersion version;
        if (existing is not null)
        {
            version = existing;
        }
        else
        {
            var isComfyMatch = !string.IsNullOrWhiteSpace(slot.ComfyUiDispatchedFilename) &&
                               TryMatchNumberedImage(
                                   Path.GetFileNameWithoutExtension(item.FileName),
                                   slot.ComfyUiDispatchedFilename,
                                   out _);
            version = new IllustrationVersion
            {
                RelativeImagePath = item.RelativeImagePath,
                PromptUsed = isComfyMatch ? slot.ComfyUiPrompt : slot.Prompt,
                Source = isComfyMatch ? "ComfyUI" : LocalizationService.Instance.Get("Illustrations.Source.ImageFolder"),
                CreatedAt = new DateTimeOffset(item.LastWriteTime)
            };
            slot.Versions.Add(version);
        }

        slot.SelectedImageRelativePath = item.RelativeImagePath;
        slot.Status = IllustrationStatus.Generated;
        slot.LastError = null;
        return version;
    }

    private static List<string> BuildCandidateStemsForSlot(
        IllustrationSlot slot,
        IReadOnlyList<IllustrationSlot> allSlots,
        Dictionary<string, string> explicitOwnerByStem)
    {
        var stems = new List<string>();
        if (!string.IsNullOrWhiteSpace(slot.ComfyUiDispatchedFilename))
        {
            stems.Add(slot.ComfyUiDispatchedFilename.Trim());
        }

        var resolvedTitleStem = ComfyUiIllustrationService.ResolveSlotFilenameStem(slot, allSlots);
        if (!stems.Contains(resolvedTitleStem, StringComparer.OrdinalIgnoreCase))
        {
            if (!explicitOwnerByStem.TryGetValue(resolvedTitleStem, out var ownerId) ||
                string.Equals(ownerId, slot.Id, StringComparison.Ordinal))
            {
                stems.Add(resolvedTitleStem);
            }
        }

        return stems;
    }

    internal static bool TryMatchNumberedImage(string fileNameWithoutExt, string stem, out long sequenceNumber)
    {
        sequenceNumber = 0;
        if (string.IsNullOrWhiteSpace(stem) || fileNameWithoutExt.Length <= stem.Length + 1)
        {
            return false;
        }

        if (!fileNameWithoutExt.StartsWith(stem, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (fileNameWithoutExt[stem.Length] != '_')
        {
            return false;
        }

        var tail = fileNameWithoutExt[(stem.Length + 1)..];
        if (tail.Length == 0 || !DigitsOnlyRegex().IsMatch(tail))
        {
            return false;
        }

        return long.TryParse(tail, NumberStyles.None, CultureInfo.InvariantCulture, out sequenceNumber);
    }

    private static bool IsReadableCompleteImageFile(FileInfo file)
    {
        try
        {
            file.Refresh();
            if (!file.Exists || file.Length <= 0)
            {
                return false;
            }

            // Reject files currently held with an exclusive write lock by ComfyUI/Image Saver
            using var fs = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.Read);
            return fs.Length > 0;
        }
        catch
        {
            return false;
        }
    }

    [GeneratedRegex(@"^[0-9]+$", RegexOptions.CultureInvariant)]
    private static partial Regex DigitsOnlyRegex();
}
