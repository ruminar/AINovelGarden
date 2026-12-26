using System.Security.Cryptography;
using System.Text;
using AINovelGarden.Models;

namespace AINovelGarden.Services;

public sealed class ParagraphRealignResult
{
    public ParagraphLockDocument Document { get; init; } = new();
    public bool WasExternalEdit { get; init; }
    public int RealignedLockCount { get; init; }
    public int LostLockCount { get; init; }
}

/// <summary>
/// Pure logical-line (paragraph) lock document model.
/// Minimum lock unit is a single '\n'-delimited logical line (including standalone dialogue lines).
/// Empty / whitespace-only lines are never locked and act as natural AI insertion slots.
/// </summary>
public sealed class ParagraphLockDocument
{
    private readonly List<RevisionParagraph> _paragraphs = [];

    public IReadOnlyList<RevisionParagraph> Paragraphs => _paragraphs;

    public int LineCount => _paragraphs.Count;

    public int NonEmptyParagraphCount => _paragraphs.Count(p => !string.IsNullOrWhiteSpace(p.Text));

    public int LockedParagraphCount => _paragraphs.Count(p => p.IsLocked && !string.IsNullOrWhiteSpace(p.Text));

    public ParagraphLockDocument()
    {
        _paragraphs.Add(new RevisionParagraph(string.Empty, false));
    }

    public ParagraphLockDocument(IEnumerable<RevisionParagraph> paragraphs)
    {
        foreach (var p in paragraphs)
        {
            var text = StripLineBreaks(p.Text ?? string.Empty);
            var locked = p.IsLocked && !string.IsNullOrWhiteSpace(text);
            _paragraphs.Add(new RevisionParagraph(text, locked));
        }

        if (_paragraphs.Count == 0)
        {
            _paragraphs.Add(new RevisionParagraph(string.Empty, false));
        }
    }

    public static string NormalizeLineEndings(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        return text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
    }

    public static string ComputeBodyHash(string? text)
    {
        var normalized = NormalizeLineEndings(text);
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return Convert.ToHexString(bytes);
    }

    public static string ComputeLocksHash(IReadOnlyList<RevisionParagraph> paragraphs)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < paragraphs.Count; i++)
        {
            if (paragraphs[i].IsLocked && !string.IsNullOrWhiteSpace(paragraphs[i].Text))
            {
                sb.Append(i).Append(':').Append(paragraphs[i].Text).Append('\n');
            }
        }

        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
        return Convert.ToHexString(bytes);
    }

    public string ToNormalizedText() => string.Join("\n", _paragraphs.Select(p => p.Text));

    public string ToPlatformText(string? referenceTextWithLineEndings = null)
    {
        var normalized = ToNormalizedText();
        var useCrLf = referenceTextWithLineEndings is not null
            ? referenceTextWithLineEndings.Contains("\r\n", StringComparison.Ordinal)
            : Environment.NewLine == "\r\n";
        return useCrLf ? normalized.Replace("\n", "\r\n", StringComparison.Ordinal) : normalized;
    }

    public string ComputeCurrentBodyHash() => ComputeBodyHash(ToNormalizedText());

    public string ComputeCurrentLocksHash() => ComputeLocksHash(_paragraphs);

    public List<RevisionParagraph> CloneParagraphs() =>
        _paragraphs.Select(p => new RevisionParagraph(p.Text, p.IsLocked)).ToList();

    public List<LockedParagraphAnchor> ExportAnchors()
    {
        var list = new List<LockedParagraphAnchor>();
        for (var i = 0; i < _paragraphs.Count; i++)
        {
            var p = _paragraphs[i];
            if (p.IsLocked && !string.IsNullOrWhiteSpace(p.Text))
            {
                list.Add(new LockedParagraphAnchor
                {
                    LineIndex = i,
                    Text = p.Text
                });
            }
        }
        return list;
    }

    /// <summary>
    /// Creates a ParagraphLockDocument from body.txt and optional persisted revision state.
    /// When no prior revision state exists, all paragraphs start unlocked (approved spec ③A).
    /// When body.txt changed outside Revision Mode, deterministically realigns locks via ordered line LCS.
    /// </summary>
    public static ParagraphRealignResult FromPlainText(
        string? plainText,
        IReadOnlyList<LockedParagraphAnchor>? savedAnchors = null,
        string? syncedBodyHash = null)
    {
        var normalized = NormalizeLineEndings(plainText);
        var lines = normalized.Split('\n');
        var currentHash = ComputeBodyHash(normalized);

        if (savedAnchors is null || savedAnchors.Count == 0)
        {
            var doc = new ParagraphLockDocument(lines.Select(l => new RevisionParagraph(l, false)));
            return new ParagraphRealignResult
            {
                Document = doc,
                WasExternalEdit = !string.IsNullOrWhiteSpace(syncedBodyHash) &&
                                  !string.Equals(syncedBodyHash, currentHash, StringComparison.OrdinalIgnoreCase),
                RealignedLockCount = 0,
                LostLockCount = 0
            };
        }

        // Exact hash match: direct O(N) restoration by LineIndex
        if (!string.IsNullOrWhiteSpace(syncedBodyHash) &&
            string.Equals(syncedBodyHash, currentHash, StringComparison.OrdinalIgnoreCase))
        {
            var lockedFlags = new bool[lines.Length];
            var restored = 0;
            foreach (var anchor in savedAnchors)
            {
                if (anchor.LineIndex >= 0 &&
                    anchor.LineIndex < lines.Length &&
                    !string.IsNullOrWhiteSpace(lines[anchor.LineIndex]) &&
                    string.Equals(lines[anchor.LineIndex], anchor.Text, StringComparison.Ordinal))
                {
                    if (!lockedFlags[anchor.LineIndex])
                    {
                        lockedFlags[anchor.LineIndex] = true;
                        restored++;
                    }
                }
            }

            var exactDoc = new ParagraphLockDocument(
                lines.Select((l, idx) => new RevisionParagraph(l, lockedFlags[idx])));
            return new ParagraphRealignResult
            {
                Document = exactDoc,
                WasExternalEdit = false,
                RealignedLockCount = restored,
                LostLockCount = Math.Max(0, savedAnchors.Count - restored)
            };
        }

        // External edit detected: ordered line-level LCS with nearest-LineIndex preference
        var validAnchors = savedAnchors
            .Where(a => !string.IsNullOrWhiteSpace(a.Text))
            .OrderBy(a => a.LineIndex)
            .ToList();

        var matchedLineIndices = RealignAnchorsByOrderedLcs(lines, validAnchors);
        var flags = new bool[lines.Length];
        foreach (var lineIdx in matchedLineIndices)
        {
            if (lineIdx >= 0 && lineIdx < lines.Length && !string.IsNullOrWhiteSpace(lines[lineIdx]))
            {
                flags[lineIdx] = true;
            }
        }

        var realignedDoc = new ParagraphLockDocument(
            lines.Select((l, idx) => new RevisionParagraph(l, flags[idx])));
        return new ParagraphRealignResult
        {
            Document = realignedDoc,
            WasExternalEdit = true,
            RealignedLockCount = matchedLineIndices.Count,
            LostLockCount = Math.Max(0, validAnchors.Count - matchedLineIndices.Count)
        };
    }

    /// <summary>
    /// Updates the document after a direct user edit in the left editor.
    /// Unchanged lines preserve their exact lock state; modified or newly typed non-empty lines
    /// are automatically locked; empty / whitespace-only lines are always unlocked.
    /// </summary>
    public bool ApplyUserTextEdit(string? newPlainText)
    {
        var normalized = NormalizeLineEndings(newPlainText);
        var newLines = normalized.Split('\n');
        var oldLines = _paragraphs.Select(p => p.Text).ToArray();

        if (oldLines.Length == newLines.Length && oldLines.SequenceEqual(newLines, StringComparer.Ordinal))
        {
            return false;
        }

        var oldLocks = _paragraphs.Select(p => p.IsLocked).ToArray();
        var updated = new List<RevisionParagraph>(newLines.Length);

        // Trim common prefix
        var prefix = 0;
        var minLen = Math.Min(oldLines.Length, newLines.Length);
        while (prefix < minLen && string.Equals(oldLines[prefix], newLines[prefix], StringComparison.Ordinal))
        {
            prefix++;
        }

        // Trim common suffix
        var suffix = 0;
        while (suffix < (oldLines.Length - prefix) &&
               suffix < (newLines.Length - prefix) &&
               string.Equals(oldLines[oldLines.Length - 1 - suffix], newLines[newLines.Length - 1 - suffix], StringComparison.Ordinal))
        {
            suffix++;
        }

        // Prefix: unchanged
        for (var i = 0; i < prefix; i++)
        {
            var isLocked = oldLocks[i] && !string.IsNullOrWhiteSpace(newLines[i]);
            updated.Add(new RevisionParagraph(newLines[i], isLocked));
        }

        // Middle: match surviving identical lines via LCS; any new/modified non-empty line is auto-locked
        var oldMidLen = oldLines.Length - prefix - suffix;
        var newMidLen = newLines.Length - prefix - suffix;

        if (newMidLen > 0)
        {
            var preservedOldIndexForNewMid = oldMidLen > 0
                ? ComputeLineLcsMapping(oldLines, prefix, oldMidLen, newLines, prefix, newMidLen)
                : new Dictionary<int, int>();

            for (var j = 0; j < newMidLen; j++)
            {
                var lineText = newLines[prefix + j];
                if (string.IsNullOrWhiteSpace(lineText))
                {
                    updated.Add(new RevisionParagraph(lineText, false));
                }
                else if (preservedOldIndexForNewMid.TryGetValue(j, out var matchedOldMidIdx))
                {
                    updated.Add(new RevisionParagraph(lineText, oldLocks[prefix + matchedOldMidIdx]));
                }
                else
                {
                    // Newly added or user-edited non-empty paragraph -> auto-locked
                    updated.Add(new RevisionParagraph(lineText, true));
                }
            }
        }

        // Suffix: unchanged
        for (var i = 0; i < suffix; i++)
        {
            var oldIdx = oldLines.Length - suffix + i;
            var newIdx = newLines.Length - suffix + i;
            var isLocked = oldLocks[oldIdx] && !string.IsNullOrWhiteSpace(newLines[newIdx]);
            updated.Add(new RevisionParagraph(newLines[newIdx], isLocked));
        }

        _paragraphs.Clear();
        _paragraphs.AddRange(updated);
        if (_paragraphs.Count == 0)
        {
            _paragraphs.Add(new RevisionParagraph(string.Empty, false));
        }
        return true;
    }

    public bool SetLockForRange(int startLine, int endLine, bool isLocked)
    {
        if (_paragraphs.Count == 0) return false;
        var lo = Math.Clamp(Math.Min(startLine, endLine), 0, _paragraphs.Count - 1);
        var hi = Math.Clamp(Math.Max(startLine, endLine), 0, _paragraphs.Count - 1);
        var changed = false;

        for (var i = lo; i <= hi; i++)
        {
            var cur = _paragraphs[i];
            if (string.IsNullOrWhiteSpace(cur.Text))
            {
                if (cur.IsLocked)
                {
                    _paragraphs[i] = cur with { IsLocked = false };
                    changed = true;
                }
                continue;
            }

            if (cur.IsLocked != isLocked)
            {
                _paragraphs[i] = cur with { IsLocked = isLocked };
                changed = true;
            }
        }

        return changed;
    }

    public bool ToggleLockForRange(int startLine, int endLine)
    {
        if (_paragraphs.Count == 0) return false;
        var lo = Math.Clamp(Math.Min(startLine, endLine), 0, _paragraphs.Count - 1);
        var hi = Math.Clamp(Math.Max(startLine, endLine), 0, _paragraphs.Count - 1);

        var anyUnlockedNonEmpty = false;
        for (var i = lo; i <= hi; i++)
        {
            if (!string.IsNullOrWhiteSpace(_paragraphs[i].Text) && !_paragraphs[i].IsLocked)
            {
                anyUnlockedNonEmpty = true;
                break;
            }
        }

        return SetLockForRange(lo, hi, isLocked: anyUnlockedNonEmpty);
    }

    public bool SetAllLocked(bool isLocked) => SetLockForRange(0, _paragraphs.Count - 1, isLocked);

    public int InsertEmptyGapAfter(int lineIndex)
    {
        var insertIndex = Math.Clamp(lineIndex + 1, 0, _paragraphs.Count);
        _paragraphs.Insert(insertIndex, new RevisionParagraph(string.Empty, false));
        return insertIndex;
    }

    public void ReplaceAll(IReadOnlyList<RevisionParagraph> replacement)
    {
        _paragraphs.Clear();
        foreach (var p in replacement)
        {
            var text = StripLineBreaks(p.Text ?? string.Empty);
            _paragraphs.Add(new RevisionParagraph(text, p.IsLocked && !string.IsNullOrWhiteSpace(text)));
        }

        if (_paragraphs.Count == 0)
        {
            _paragraphs.Add(new RevisionParagraph(string.Empty, false));
        }
    }

    private static string StripLineBreaks(string s) =>
        s.Replace("\r\n", string.Empty, StringComparison.Ordinal)
         .Replace("\n", string.Empty, StringComparison.Ordinal)
         .Replace("\r", string.Empty, StringComparison.Ordinal);

    /// <summary>
    /// Standard ordered LCS with distance tie-breaking so duplicate short lines (e.g. "「はい」")
    /// map to the occurrence closest to their original LineIndex.
    /// </summary>
    private static List<int> RealignAnchorsByOrderedLcs(
        string[] lines,
        IReadOnlyList<LockedParagraphAnchor> anchors)
    {
        var m = anchors.Count;
        var n = lines.Length;
        if (m == 0 || n == 0) return [];

        // Estimate local line shift from unique (unambiguous) anchor matches so insertions/deletions above
        // preserve relative positions even for duplicate short dialogue lines (e.g. "「はい」").
        var lineCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var uniqueLinePos = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var j = 0; j < n; j++)
        {
            var t = lines[j];
            lineCounts[t] = lineCounts.TryGetValue(t, out var cnt) ? cnt + 1 : 1;
            uniqueLinePos[t] = j;
        }
        var anchorCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < m; i++)
        {
            var t = anchors[i].Text;
            anchorCounts[t] = anchorCounts.TryGetValue(t, out var cnt) ? cnt + 1 : 1;
        }

        var uniqueShifts = new List<(int AnchorIdx, int Shift)>();
        for (var i = 0; i < m; i++)
        {
            var t = anchors[i].Text;
            if (anchorCounts[t] == 1 && lineCounts.TryGetValue(t, out var lc) && lc == 1)
            {
                uniqueShifts.Add((i, uniqueLinePos[t] - anchors[i].LineIndex));
            }
        }

        var expectedLineIndices = new int[m];
        for (var i = 0; i < m; i++)
        {
            var shift = 0;
            if (uniqueShifts.Count > 0)
            {
                var nearest = uniqueShifts[0];
                var bestDist = Math.Abs(i - nearest.AnchorIdx);
                for (var u = 1; u < uniqueShifts.Count; u++)
                {
                    var d = Math.Abs(i - uniqueShifts[u].AnchorIdx);
                    if (d < bestDist)
                    {
                        bestDist = d;
                        nearest = uniqueShifts[u];
                    }
                }
                shift = nearest.Shift;
            }
            expectedLineIndices[i] = anchors[i].LineIndex + shift;
        }

        // DP over (anchorIndex, lineIndex): maximize match count, tie-break by minimal total |lineIdx - expectedIdx|
        var maxCount = new int[m + 1, n + 1];
        var minCost = new int[m + 1, n + 1];

        for (var i = m - 1; i >= 0; i--)
        {
            var anchorText = anchors[i].Text;
            var expectedIdx = expectedLineIndices[i];

            for (var j = n - 1; j >= 0; j--)
            {
                // Option 1: skip anchor i
                var bestCount = maxCount[i + 1, j];
                var bestCost = minCost[i + 1, j];

                // Option 2: skip line j
                var c2 = maxCount[i, j + 1];
                var cost2 = minCost[i, j + 1];
                if (c2 > bestCount || (c2 == bestCount && cost2 < bestCost))
                {
                    bestCount = c2;
                    bestCost = cost2;
                }

                // Option 3: match anchor i with line j
                if (string.Equals(lines[j], anchorText, StringComparison.Ordinal))
                {
                    var c3 = 1 + maxCount[i + 1, j + 1];
                    var cost3 = Math.Abs(j - expectedIdx) + minCost[i + 1, j + 1];
                    if (c3 > bestCount || (c3 == bestCount && cost3 < bestCost))
                    {
                        bestCount = c3;
                        bestCost = cost3;
                    }
                }

                maxCount[i, j] = bestCount;
                minCost[i, j] = bestCost;
            }
        }

        // Backtrack chosen line indices
        var result = new List<int>(maxCount[0, 0]);
        var ai = 0;
        var lj = 0;
        while (ai < m && lj < n)
        {
            var curCount = maxCount[ai, lj];
            var curCost = minCost[ai, lj];

            if (string.Equals(lines[lj], anchors[ai].Text, StringComparison.Ordinal) &&
                1 + maxCount[ai + 1, lj + 1] == curCount &&
                Math.Abs(lj - expectedLineIndices[ai]) + minCost[ai + 1, lj + 1] == curCost)
            {
                result.Add(lj);
                ai++;
                lj++;
            }
            else if (maxCount[ai + 1, lj] == curCount && minCost[ai + 1, lj] == curCost)
            {
                ai++;
            }
            else
            {
                lj++;
            }
        }

        return result;
    }

    private static Dictionary<int, int> ComputeLineLcsMapping(
        string[] oldLines,
        int oldOffset,
        int oldLen,
        string[] newLines,
        int newOffset,
        int newLen)
    {
        var map = new Dictionary<int, int>();
        // Safety cap for huge paste operations: fall back to greedy ordered match if O(M*N) would exceed ~250k cells
        if ((long)oldLen * newLen > 250_000)
        {
            var oi = 0;
            for (var nj = 0; nj < newLen && oi < oldLen; nj++)
            {
                for (var probe = oi; probe < Math.Min(oldLen, oi + 16); probe++)
                {
                    if (string.Equals(oldLines[oldOffset + probe], newLines[newOffset + nj], StringComparison.Ordinal))
                    {
                        map[nj] = probe;
                        oi = probe + 1;
                        break;
                    }
                }
            }
            return map;
        }

        var dp = new int[oldLen + 1, newLen + 1];
        for (var i = oldLen - 1; i >= 0; i--)
        {
            for (var j = newLen - 1; j >= 0; j--)
            {
                if (string.Equals(oldLines[oldOffset + i], newLines[newOffset + j], StringComparison.Ordinal))
                {
                    dp[i, j] = 1 + dp[i + 1, j + 1];
                }
                else
                {
                    dp[i, j] = Math.Max(dp[i + 1, j], dp[i, j + 1]);
                }
            }
        }

        var a = 0;
        var b = 0;
        while (a < oldLen && b < newLen)
        {
            if (string.Equals(oldLines[oldOffset + a], newLines[newOffset + b], StringComparison.Ordinal))
            {
                map[b] = a;
                a++;
                b++;
            }
            else if (dp[a + 1, b] >= dp[a, b + 1])
            {
                a++;
            }
            else
            {
                b++;
            }
        }

        return map;
    }
}

/// <summary>
/// Atomic Text + Lock Undo/Redo history stack (max 100 snapshots with optional typing coalescing).
/// </summary>
public sealed class RevisionHistoryStack
{
    public sealed record Snapshot(
        List<RevisionParagraph> Paragraphs,
        int CaretLine,
        DateTimeOffset Timestamp,
        bool CoalesceEligible);

    private const int MaxEntries = 100;
    private static readonly TimeSpan CoalesceWindow = TimeSpan.FromMilliseconds(600);

    private readonly List<Snapshot> _undo = [];
    private readonly List<Snapshot> _redo = [];

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public int UndoCount => _undo.Count;
    public int RedoCount => _redo.Count;

    public void Clear()
    {
        _undo.Clear();
        _redo.Clear();
    }

    public void PushUndoCheckpoint(
        IReadOnlyList<RevisionParagraph> paragraphsBeforeEdit,
        int caretLine,
        bool coalesceEligible = false)
    {
        var now = DateTimeOffset.Now;
        if (coalesceEligible &&
            _undo.Count > 0 &&
            _undo[^1].CoalesceEligible &&
            _undo[^1].CaretLine == caretLine &&
            (now - _undo[^1].Timestamp) <= CoalesceWindow)
        {
            // Keep the earlier baseline snapshot for rapid continuous typing on the same line
            _redo.Clear();
            return;
        }

        _undo.Add(new Snapshot(
            paragraphsBeforeEdit.Select(p => new RevisionParagraph(p.Text, p.IsLocked)).ToList(),
            caretLine,
            now,
            coalesceEligible));

        if (_undo.Count > MaxEntries)
        {
            _undo.RemoveAt(0);
        }

        _redo.Clear();
    }

    public Snapshot? Undo(IReadOnlyList<RevisionParagraph> currentParagraphs, int currentCaretLine)
    {
        if (_undo.Count == 0) return null;
        var target = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);

        _redo.Add(new Snapshot(
            currentParagraphs.Select(p => new RevisionParagraph(p.Text, p.IsLocked)).ToList(),
            currentCaretLine,
            DateTimeOffset.Now,
            CoalesceEligible: false));

        return target;
    }

    public Snapshot? Redo(IReadOnlyList<RevisionParagraph> currentParagraphs, int currentCaretLine)
    {
        if (_redo.Count == 0) return null;
        var target = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);

        _undo.Add(new Snapshot(
            currentParagraphs.Select(p => new RevisionParagraph(p.Text, p.IsLocked)).ToList(),
            currentCaretLine,
            DateTimeOffset.Now,
            CoalesceEligible: false));

        return target;
    }
}
