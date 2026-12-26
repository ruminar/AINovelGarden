using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using AINovelGarden.Models;

namespace AINovelGarden.Services;

public sealed class ComfyUiDispatchSlotResult
{
    public required IllustrationSlot Slot { get; init; }
    public bool Success { get; init; }
    public int DispatchedCount { get; init; }
    public string DispatchedFilename { get; init; } = string.Empty;
    public string OutputFolder { get; init; } = string.Empty;
    public List<PublishedDispatcherInstruction> PublishedInstructions { get; init; } = [];
    public string? ErrorMessage { get; init; }
}

/// <summary>
/// UI-independent ComfyUI (WorkflowDispatcher) illustration dispatch service.
/// Designed so both single-slot / episode-batch UI actions (0.1.9) and future
/// multi-episode / overnight batch dispatchers can reuse the exact same logic.
/// </summary>
public static partial class ComfyUiIllustrationService
{
    private static readonly HashSet<string> WindowsReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    /// <summary>
    /// Sanitizes an illustration title into a safe filename stem for WorkflowDispatcher / Image Saver.
    /// </summary>
    public static string SanitizeFilenameStem(string? title, string fallbackId)
    {
        var raw = (title ?? string.Empty).Trim();
        // Strip trailing .jpg/.jpeg (case-insensitive) matching Image Saver §7.5 rules
        raw = TrailingJpegExtRegex().Replace(raw, string.Empty).Trim();

        var invalidChars = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(raw.Length);
        foreach (var ch in raw)
        {
            if (ch < 0x20 || ch is '\\' or '/' or ':' or '*' or '?' or '"' or '<' or '>' or '|' || Array.IndexOf(invalidChars, ch) >= 0)
            {
                sb.Append('_');
            }
            else
            {
                sb.Append(ch);
            }
        }

        var cleaned = CollapseUnderscoresRegex().Replace(sb.ToString(), "_").Trim(' ', '.', '_');
        if (cleaned.Length > 80)
        {
            cleaned = cleaned[..80].Trim(' ', '.', '_');
        }

        if (string.IsNullOrWhiteSpace(cleaned))
        {
            cleaned = PortablePathService.SanitizePathSegment(fallbackId, "illustration");
        }

        if (WindowsReservedNames.Contains(cleaned))
        {
            cleaned += "_img";
        }

        return cleaned;
    }

    /// <summary>
    /// Resolves a unique, human-readable filename stem for a slot within an episode,
    /// disambiguating duplicate titles (e.g. "Scene", "Scene_2") so automatic image sync
    /// never confuses two different slots in the same episode.
    /// </summary>
    public static string ResolveSlotFilenameStem(IllustrationSlot slot, IReadOnlyList<IllustrationSlot> episodeSlots)
    {
        var baseName = SanitizeFilenameStem(slot.Title, slot.Id);

        // Collect stems already owned by other slots in the same episode
        var usedByOthers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var other in episodeSlots)
        {
            if (ReferenceEquals(other, slot) || string.Equals(other.Id, slot.Id, StringComparison.Ordinal))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(other.ComfyUiDispatchedFilename))
            {
                usedByOthers.Add(other.ComfyUiDispatchedFilename.Trim());
            }
            else if (other.Order < slot.Order ||
                     (other.Order == slot.Order && string.CompareOrdinal(other.Id, slot.Id) < 0))
            {
                // Earlier sibling with the same title takes the unsuffixed name first
                usedByOthers.Add(SanitizeFilenameStem(other.Title, other.Id));
            }
        }

        if (!usedByOthers.Contains(baseName))
        {
            return baseName;
        }

        for (var suffix = 2; suffix < 1000; suffix++)
        {
            var candidate = $"{baseName}_{suffix}";
            if (!usedByOthers.Contains(candidate))
            {
                return candidate;
            }
        }

        return $"{baseName}_{PortablePathService.SanitizePathSegment(slot.Id, "slot")}";
    }

    /// <summary>
    /// Resolves the output_folder path written into WorkflowDispatcher JSON.
    /// When ComfyUiRemoteDataRootPath is blank, uses the local full path.
    /// When set, swaps the local data/ root for the ComfyUI-side root (supporting both
    /// Windows/UNC paths such as \\NOVEL-PC\NovelData and POSIX paths such as /mnt/noveldata).
    /// </summary>
    public static string ResolveOutputFolderPath(
        string localImagesDirectory,
        string localDataDirectory,
        string? remoteDataRootPath)
    {
        var fullLocalImages = Path.GetFullPath(localImagesDirectory);
        if (string.IsNullOrWhiteSpace(remoteDataRootPath))
        {
            return fullLocalImages;
        }

        var remoteRoot = remoteDataRootPath.Trim();
        var isPosix = remoteRoot.StartsWith('/');
        var isWindowsUnc = remoteRoot.StartsWith(@"\\", StringComparison.Ordinal);
        var isWindowsDrive = remoteRoot.Length >= 3 &&
                             char.IsLetter(remoteRoot[0]) &&
                             remoteRoot[1] == ':' &&
                             (remoteRoot[2] == '\\' || remoteRoot[2] == '/');

        if (!isPosix && !isWindowsUnc && !isWindowsDrive)
        {
            throw new InvalidOperationException(
                LocalizationService.Instance.Format("ComfyUi.Error.InvalidRemoteDataRoot", remoteRoot));
        }

        var fullLocalData = Path.GetFullPath(localDataDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var relative = Path.GetRelativePath(fullLocalData, fullLocalImages);

        if (string.IsNullOrWhiteSpace(relative) ||
            relative == "." ||
            relative.StartsWith("..", StringComparison.Ordinal) ||
            Path.IsPathRooted(relative))
        {
            throw new InvalidOperationException(
                LocalizationService.Instance.Format("ComfyUi.Error.OutputOutsideDataRoot", fullLocalImages));
        }

        if (isPosix)
        {
            var posixBase = remoteRoot.TrimEnd('/');
            var posixRel = relative.Replace('\\', '/').TrimStart('/');
            return $"{posixBase}/{posixRel}";
        }
        else
        {
            var winBase = remoteRoot.Replace('/', '\\').TrimEnd('\\');
            var winRel = relative.Replace('/', '\\').TrimStart('\\');
            return $"{winBase}\\{winRel}";
        }
    }

    /// <summary>
    /// Enqueues <paramref name="dispatchCount"/> WorkflowDispatcher instructions for a single approved slot.
    /// Does not wait for ComfyUI execution; returns immediately once instructions are safely published.
    /// </summary>
    public static ComfyUiDispatchSlotResult DispatchSlot(
        PortablePathService paths,
        AppSettings settings,
        NovelProject? ownerNovel,
        NovelEpisode episode,
        IllustrationSlot slot,
        int dispatchCount,
        TimeSpan? lockTimeout = null)
    {
        var loc = LocalizationService.Instance;
        if (!slot.IsApproved)
        {
            return new ComfyUiDispatchSlotResult
            {
                Slot = slot,
                Success = false,
                ErrorMessage = loc.Get("Service.ImageNotApproved")
            };
        }

        if (string.IsNullOrWhiteSpace(slot.ComfyUiPrompt))
        {
            return new ComfyUiDispatchSlotResult
            {
                Slot = slot,
                Success = false,
                ErrorMessage = loc.Get("ComfyUi.Error.PromptEmpty")
            };
        }

        if (string.IsNullOrWhiteSpace(settings.ComfyUiDispatcherDataDirectory))
        {
            return new ComfyUiDispatchSlotResult
            {
                Slot = slot,
                Success = false,
                ErrorMessage = loc.Get("ComfyUi.Error.DispatcherDirNotConfigured")
            };
        }

        var effectiveCount = Math.Clamp(dispatchCount, 1, 20);
        try
        {
            var localImagesDir = paths.GetEpisodeImagesDirectory(ownerNovel?.FolderName, episode.FolderName);
            Directory.CreateDirectory(localImagesDir);

            var outputFolder = ResolveOutputFolderPath(
                localImagesDir,
                paths.DataDirectory,
                settings.ComfyUiRemoteDataRootPath);

            var filenameStem = ResolveSlotFilenameStem(slot, episode.Illustrations);
            var published = new List<PublishedDispatcherInstruction>(effectiveCount);

            for (var i = 0; i < effectiveCount; i++)
            {
                var instruction = new WorkflowDispatcherInstruction
                {
                    Prompt = slot.ComfyUiPrompt.Trim(),
                    OutputFolder = outputFolder,
                    Filename = filenameStem,
                    DirectOutput = true
                };

                var item = ComfyUiWorkflowDispatcherClient.Publish(
                    settings.ComfyUiDispatcherDataDirectory,
                    instruction,
                    lockTimeout);
                published.Add(item);
            }

            // Record dispatch metadata without altering any already-selected image
            slot.ComfyUiDispatchedFilename = filenameStem;
            slot.ComfyUiLastDispatchedAt = DateTimeOffset.Now;
            slot.ComfyUiDispatchTotalCount += effectiveCount;
            slot.LastError = null;
            if (!slot.HasImage)
            {
                slot.Status = IllustrationStatus.Queued;
            }

            return new ComfyUiDispatchSlotResult
            {
                Slot = slot,
                Success = true,
                DispatchedCount = effectiveCount,
                DispatchedFilename = filenameStem,
                OutputFolder = outputFolder,
                PublishedInstructions = published
            };
        }
        catch (Exception ex)
        {
            slot.LastError = ex.Message;
            return new ComfyUiDispatchSlotResult
            {
                Slot = slot,
                Success = false,
                ErrorMessage = ex.Message
            };
        }
    }

    /// <summary>
    /// Enqueues instructions for multiple slots in order (reusable for episode batch and future novel-wide batch).
    /// </summary>
    public static List<ComfyUiDispatchSlotResult> DispatchSlots(
        PortablePathService paths,
        AppSettings settings,
        NovelProject? ownerNovel,
        NovelEpisode episode,
        IEnumerable<IllustrationSlot> slots,
        int dispatchCountPerSlot,
        TimeSpan? lockTimeout = null)
    {
        var results = new List<ComfyUiDispatchSlotResult>();
        foreach (var slot in slots)
        {
            results.Add(DispatchSlot(paths, settings, ownerNovel, episode, slot, dispatchCountPerSlot, lockTimeout));
        }
        return results;
    }

    [GeneratedRegex(@"\.(?:jpe?g)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TrailingJpegExtRegex();

    [GeneratedRegex(@"_{2,}", RegexOptions.CultureInvariant)]
    private static partial Regex CollapseUnderscoresRegex();
}
