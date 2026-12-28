using System.Text.RegularExpressions;
using AINovelGarden.Models;

namespace AINovelGarden.Services;

public sealed class RedundancyAutoApplyResult
{
    public string UpdatedBodyText { get; init; } = string.Empty;
    public int AppliedCount { get; init; }
    public int SkippedLockedCount { get; init; }
    public int SkippedAmbiguousOrOverlapCount { get; init; }
    public List<RedundancySuggestion> RemainingSuggestions { get; init; } = [];
}

/// <summary>
/// Safely auto-applies redundancy &amp; proofreading suggestions to an episode manuscript
/// while strictly protecting any paragraph locked in Revision Mode (ParagraphLockDocument)
/// and preserving {{ILLUSTRATION:...}} markers.
/// </summary>
public static partial class RedundancyAutoApplyService
{
    public static RedundancyAutoApplyResult ApplySafeSuggestions(
        string originalBodyText,
        IReadOnlyList<RedundancySuggestion> suggestions,
        EpisodeRevisionState? revisionState)
    {
        var normalized = ParagraphLockDocument.NormalizeLineEndings(originalBodyText ?? string.Empty);
        if (string.IsNullOrEmpty(normalized) || suggestions.Count == 0)
        {
            return new RedundancyAutoApplyResult
            {
                UpdatedBodyText = originalBodyText ?? string.Empty,
                RemainingSuggestions = suggestions.ToList()
            };
        }

        // Resolve locked logical paragraph indices (0-based) via Revision Mode's canonical lock engine
        var lockedLineIndices = new HashSet<int>();
        if (revisionState is not null && revisionState.LockedParagraphs.Count > 0)
        {
            var realigned = ParagraphLockDocument.FromPlainText(
                normalized,
                revisionState.LockedParagraphs,
                revisionState.SyncedBodyHash);
            var doc = realigned.Document;
            for (var i = 0; i < doc.Paragraphs.Count; i++)
            {
                if (doc.Paragraphs[i].IsLocked)
                {
                    lockedLineIndices.Add(i);
                }
            }
        }

        // Precompute character start offsets for every logical line
        var lineStarts = ComputeLineStartOffsets(normalized);

        var candidateMatches = new List<(int Start, int Length, RedundancySuggestion Suggestion)>();
        var remaining = new List<RedundancySuggestion>();
        var skippedLocked = 0;
        var skippedAmbiguous = 0;

        foreach (var suggestion in suggestions)
        {
            var before = ParagraphLockDocument.NormalizeLineEndings(suggestion.BeforeText ?? string.Empty);
            var after = ParagraphLockDocument.NormalizeLineEndings(suggestion.AfterText ?? string.Empty);

            if (string.IsNullOrEmpty(before) || string.Equals(before, after, StringComparison.Ordinal))
            {
                skippedAmbiguous++;
                remaining.Add(suggestion);
                continue;
            }

            // Never alter or remove {{ILLUSTRATION:...}} markers
            if (!PreservesIllustrationMarkers(before, after))
            {
                skippedAmbiguous++;
                remaining.Add(suggestion);
                continue;
            }

            // Require an exact, unambiguous single occurrence in the manuscript
            var firstIdx = normalized.IndexOf(before, StringComparison.Ordinal);
            if (firstIdx < 0 || normalized.IndexOf(before, firstIdx + 1, StringComparison.Ordinal) >= 0)
            {
                skippedAmbiguous++;
                remaining.Add(suggestion);
                continue;
            }

            var endExclusive = firstIdx + before.Length;

            // Strictly protect every Revision Mode locked paragraph!
            if (lockedLineIndices.Count > 0 && OverlapsAnyLockedLine(lineStarts, firstIdx, endExclusive, lockedLineIndices))
            {
                skippedLocked++;
                remaining.Add(suggestion);
                continue;
            }

            candidateMatches.Add((firstIdx, before.Length, suggestion));
        }

        // Reject overlapping spans deterministically (earlier suggestions win)
        var nonOverlapping = new List<(int Start, int Length, RedundancySuggestion Suggestion)>();
        foreach (var cand in candidateMatches.OrderBy(c => c.Start))
        {
            var candEnd = cand.Start + cand.Length;
            var overlaps = nonOverlapping.Any(prev =>
                cand.Start < prev.Start + prev.Length && candEnd > prev.Start);
            if (overlaps)
            {
                skippedAmbiguous++;
                remaining.Add(cand.Suggestion);
                continue;
            }
            nonOverlapping.Add(cand);
        }

        // Apply from end to start so character offsets never shift
        var updated = normalized;
        foreach (var patch in nonOverlapping.OrderByDescending(p => p.Start))
        {
            var after = ParagraphLockDocument.NormalizeLineEndings(patch.Suggestion.AfterText ?? string.Empty);
            updated = updated[..patch.Start] + after + updated[(patch.Start + patch.Length)..];
        }

        return new RedundancyAutoApplyResult
        {
            UpdatedBodyText = updated,
            AppliedCount = nonOverlapping.Count,
            SkippedLockedCount = skippedLocked,
            SkippedAmbiguousOrOverlapCount = skippedAmbiguous,
            RemainingSuggestions = remaining
        };
    }

    private static List<int> ComputeLineStartOffsets(string normalizedText)
    {
        var starts = new List<int> { 0 };
        for (var i = 0; i < normalizedText.Length; i++)
        {
            if (normalizedText[i] == '\n')
            {
                starts.Add(i + 1);
            }
        }
        return starts;
    }

    private static bool OverlapsAnyLockedLine(
        List<int> lineStarts,
        int spanStart,
        int spanEndExclusive,
        HashSet<int> lockedLineIndices)
    {
        var startLine = FindLineIndex(lineStarts, spanStart);
        var lastCharIdx = Math.Max(spanStart, spanEndExclusive - 1);
        var endLine = FindLineIndex(lineStarts, lastCharIdx);

        for (var line = startLine; line <= endLine; line++)
        {
            if (lockedLineIndices.Contains(line))
            {
                return true;
            }
        }
        return false;
    }

    private static int FindLineIndex(List<int> lineStarts, int charOffset)
    {
        var idx = lineStarts.BinarySearch(charOffset);
        return idx >= 0 ? idx : (~idx) - 1;
    }

    private static bool PreservesIllustrationMarkers(string before, string after)
    {
        var beforeMarkers = IllustrationMarkerRegex().Matches(before).Select(m => m.Value).ToList();
        if (beforeMarkers.Count == 0)
        {
            return true;
        }

        var afterMarkers = IllustrationMarkerRegex().Matches(after).Select(m => m.Value).ToList();
        return beforeMarkers.SequenceEqual(afterMarkers, StringComparer.Ordinal);
    }

    [GeneratedRegex(@"\{\{ILLUSTRATION:[^}]+\}\}", RegexOptions.CultureInvariant)]
    private static partial Regex IllustrationMarkerRegex();
}
