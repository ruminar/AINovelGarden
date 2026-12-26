using System.Text.RegularExpressions;
using AINovelGarden.Models;

namespace AINovelGarden.Services;

public sealed class IllustrationPlacementEntry
{
    public bool IsIllustration { get; init; }
    public int LineIndex { get; init; }
    public string RawText { get; init; } = string.Empty;
    public string DisplayText { get; init; } = string.Empty;
    public string SlotId { get; init; } = string.Empty;
}

public sealed class IllustrationMarkerMoveResult
{
    public bool Changed { get; init; }
    public string UpdatedBodyText { get; init; } = string.Empty;
    public bool PlacedBeforeFirstParagraph { get; init; }
}

/// <summary>
/// Parses episode body.txt into visual paragraphs and {{ILLUSTRATION:id}} markers,
/// and safely moves or inserts marker lines without altering a single character of prose.
/// </summary>
public static partial class IllustrationPlacementService
{
    [GeneratedRegex(@"^\s*\{\{ILLUSTRATION:([^}\r\n]+)\}\}\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex StandaloneMarkerLineRegex();

    [GeneratedRegex(@"｜([^《\r\n]+)《([^》\r\n]+)》", RegexOptions.CultureInvariant)]
    private static partial Regex AozoraRubyRegex();

    public static bool TryExtractMarkerSlotId(string? line, out string slotId)
    {
        slotId = string.Empty;
        if (string.IsNullOrWhiteSpace(line))
        {
            return false;
        }

        var match = StandaloneMarkerLineRegex().Match(line);
        if (!match.Success)
        {
            return false;
        }

        slotId = match.Groups[1].Value.Trim();
        return !string.IsNullOrEmpty(slotId);
    }

    /// <summary>
    /// Formats a raw manuscript line for comfortable visual reading inside the placement view
    /// (e.g. "｜漢字《かんじ》" -> "漢字（かんじ）") without altering underlying body.txt.
    /// </summary>
    public static string FormatDisplayParagraphText(string rawLine)
    {
        if (string.IsNullOrEmpty(rawLine))
        {
            return string.Empty;
        }

        return AozoraRubyRegex().Replace(rawLine, "$1（$2）");
    }

    public static List<IllustrationPlacementEntry> ParseEntries(string? bodyText)
    {
        var normalized = ParagraphLockDocument.NormalizeLineEndings(bodyText);
        if (string.IsNullOrEmpty(normalized))
        {
            return [];
        }

        var lines = normalized.Split('\n');
        var entries = new List<IllustrationPlacementEntry>();

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            if (TryExtractMarkerSlotId(line, out var slotId))
            {
                entries.Add(new IllustrationPlacementEntry
                {
                    IsIllustration = true,
                    LineIndex = i,
                    RawText = line,
                    DisplayText = line,
                    SlotId = slotId
                });
            }
            else
            {
                entries.Add(new IllustrationPlacementEntry
                {
                    IsIllustration = false,
                    LineIndex = i,
                    RawText = line,
                    DisplayText = FormatDisplayParagraphText(line)
                });
            }
        }

        return entries;
    }

    public static HashSet<string> FindPlacedSlotIds(string? bodyText)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in ParseEntries(bodyText))
        {
            if (entry.IsIllustration && !string.IsNullOrWhiteSpace(entry.SlotId))
            {
                set.Add(entry.SlotId);
            }
        }
        return set;
    }

    /// <summary>
    /// Moves an existing illustration marker (or inserts a newly placed one) so that it lands
    /// immediately before visual entry index <paramref name="insertBeforeVisualIndex"/> in the
    /// current visual list (0 = very top, count = very bottom).
    /// Preserves every non-marker prose line verbatim and in exact order.
    /// </summary>
    public static IllustrationMarkerMoveResult MoveOrInsertMarker(
        string? bodyText,
        string slotId,
        int insertBeforeVisualIndex)
    {
        var originalBody = bodyText ?? string.Empty;
        if (string.IsNullOrWhiteSpace(slotId))
        {
            return new IllustrationMarkerMoveResult
            {
                Changed = false,
                UpdatedBodyText = originalBody
            };
        }

        var useCrLf = originalBody.Contains("\r\n", StringComparison.Ordinal);
        var normalized = ParagraphLockDocument.NormalizeLineEndings(originalBody);
        var lines = string.IsNullOrEmpty(normalized) ? new List<string>() : normalized.Split('\n').ToList();
        var visualBefore = ParseEntries(normalized);

        // Adjust target index if the same slot already appears earlier in visualBefore
        var existingVisualIndex = visualBefore.FindIndex(
            e => e.IsIllustration && string.Equals(e.SlotId, slotId, StringComparison.Ordinal));

        var clampedTarget = Math.Clamp(insertBeforeVisualIndex, 0, visualBefore.Count);
        if (existingVisualIndex >= 0 &&
            (clampedTarget == existingVisualIndex || clampedTarget == existingVisualIndex + 1))
        {
            // Dropping right before or right after its own current slot is a no-op
            return new IllustrationMarkerMoveResult
            {
                Changed = false,
                UpdatedBodyText = originalBody,
                PlacedBeforeFirstParagraph = IsBeforeFirstParagraph(visualBefore, existingVisualIndex)
            };
        }

        var adjustedTargetAfterRemoval = existingVisualIndex >= 0 && clampedTarget > existingVisualIndex
            ? clampedTarget - 1
            : clampedTarget;

        // 1. Remove any existing occurrence(s) of this slot's marker line cleanly
        var removedAny = false;
        for (var i = lines.Count - 1; i >= 0; i--)
        {
            if (TryExtractMarkerSlotId(lines[i], out var foundId) &&
                string.Equals(foundId, slotId, StringComparison.Ordinal))
            {
                lines.RemoveAt(i);
                removedAny = true;

                // Clean up redundant adjacent blank line created strictly by marker removal
                if (i < lines.Count && string.IsNullOrWhiteSpace(lines[i]) &&
                    (i == 0 || string.IsNullOrWhiteSpace(lines[i - 1])))
                {
                    lines.RemoveAt(i);
                }
                else if (i > 0 && i == lines.Count && string.IsNullOrWhiteSpace(lines[i - 1]))
                {
                    lines.RemoveAt(i - 1);
                }
            }
        }

        // Trim leading/trailing blank lines left only by removal at document extremes
        if (removedAny)
        {
            while (lines.Count > 0 && string.IsNullOrWhiteSpace(lines[0]))
            {
                lines.RemoveAt(0);
            }
            while (lines.Count > 0 && string.IsNullOrWhiteSpace(lines[^1]))
            {
                lines.RemoveAt(lines.Count - 1);
            }
        }

        var remainingBody = string.Join("\n", lines);
        var visualRemaining = ParseEntries(remainingBody);
        var markerLine = NovelExportService.BuildMarker(slotId);
        var finalTargetIdx = Math.Clamp(adjustedTargetAfterRemoval, 0, visualRemaining.Count);

        // 2. Insert marker line at exact target boundary
        if (visualRemaining.Count == 0)
        {
            lines = [markerLine];
        }
        else if (finalTargetIdx == 0)
        {
            var firstLineIdx = visualRemaining[0].LineIndex;
            lines.Insert(firstLineIdx, string.Empty);
            lines.Insert(firstLineIdx, markerLine);
        }
        else if (finalTargetIdx >= visualRemaining.Count)
        {
            if (lines.Count > 0 && !string.IsNullOrWhiteSpace(lines[^1]))
            {
                lines.Add(string.Empty);
            }
            lines.Add(markerLine);
        }
        else
        {
            var targetLineIdx = visualRemaining[finalTargetIdx].LineIndex;
            var hasBlankBefore = targetLineIdx > 0 && string.IsNullOrWhiteSpace(lines[targetLineIdx - 1]);

            lines.Insert(targetLineIdx, string.Empty);
            lines.Insert(targetLineIdx, markerLine);
            if (!hasBlankBefore)
            {
                lines.Insert(targetLineIdx, string.Empty);
            }
        }

        var updatedNormalized = CollapseTripleBlankLines(string.Join("\n", lines));
        VerifyProseLinesUnchanged(normalized, updatedNormalized);

        var updatedVisual = ParseEntries(updatedNormalized);
        var newIdx = updatedVisual.FindIndex(
            e => e.IsIllustration && string.Equals(e.SlotId, slotId, StringComparison.Ordinal));
        var beforeFirstPara = newIdx >= 0 && IsBeforeFirstParagraph(updatedVisual, newIdx);

        var updatedPlatform = useCrLf
            ? updatedNormalized.Replace("\n", "\r\n", StringComparison.Ordinal)
            : updatedNormalized;

        return new IllustrationMarkerMoveResult
        {
            Changed = !string.Equals(normalized, updatedNormalized, StringComparison.Ordinal),
            UpdatedBodyText = updatedPlatform,
            PlacedBeforeFirstParagraph = beforeFirstPara
        };
    }

    private static bool IsBeforeFirstParagraph(IReadOnlyList<IllustrationPlacementEntry> entries, int markerEntryIndex)
    {
        for (var i = 0; i < markerEntryIndex; i++)
        {
            if (!entries[i].IsIllustration)
            {
                return false;
            }
        }
        return true;
    }

    private static string CollapseTripleBlankLines(string text)
    {
        while (text.Contains("\n\n\n", StringComparison.Ordinal))
        {
            text = text.Replace("\n\n\n", "\n\n", StringComparison.Ordinal);
        }
        return text;
    }

    private static void VerifyProseLinesUnchanged(string originalNormalized, string updatedNormalized)
    {
        var origProse = ParseEntries(originalNormalized)
            .Where(e => !e.IsIllustration)
            .Select(e => e.RawText)
            .ToList();
        var newProse = ParseEntries(updatedNormalized)
            .Where(e => !e.IsIllustration)
            .Select(e => e.RawText)
            .ToList();

        if (!origProse.SequenceEqual(newProse, StringComparer.Ordinal))
        {
            throw new InvalidOperationException("Illustration marker move unexpectedly altered manuscript prose.");
        }
    }
}
