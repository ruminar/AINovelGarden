using System.Text;
using System.Text.RegularExpressions;
using AINovelGarden.Models;

namespace AINovelGarden.Services;

public sealed class RevisionAnchorLine
{
    public string Text { get; init; } = string.Empty;
    public bool IsUserLocked { get; init; }
    public bool IsImplicitIllustrationAnchor { get; init; }
    public bool IsScopeFrozen { get; init; }
}

public sealed class RevisionEditableSlot
{
    public string SlotId { get; init; } = string.Empty;
    public int SlotIndex { get; init; }
    /// <summary>True when this slot originally contained no lines (pure prepend/append gap).</summary>
    public bool WasOriginallyZeroLines { get; init; }
    public List<string> OriginalLines { get; init; } = [];
    public string OriginalText => string.Join("\n", OriginalLines);
}

public sealed class RevisionFixedAnchor
{
    public string AnchorId { get; init; } = string.Empty;
    public int AnchorIndex { get; init; }
    public List<RevisionAnchorLine> Lines { get; init; } = [];
    public bool HasUserLockedLines => Lines.Any(l => l.IsUserLocked);
    public string JoinedText => string.Join("\n", Lines.Select(l => l.Text));
}

/// <summary>
/// Strictly alternating sequence: Slots[0], Anchors[0], Slots[1], Anchors[1], ..., Anchors[N-1], Slots[N].
/// Invariant: Slots.Count == Anchors.Count + 1.
/// </summary>
public sealed class RevisionSlotPartition
{
    public List<RevisionEditableSlot> Slots { get; init; } = [];
    public List<RevisionFixedAnchor> Anchors { get; init; } = [];
    public RevisionTargetScope Scope { get; init; } = RevisionTargetScope.WholeEpisode;

    public int EditableSlotCount => Slots.Count;
    public int FixedAnchorCount => Anchors.Count;

    public string RenderAnnotatedManuscript()
    {
        var sb = new StringBuilder();
        for (var i = 0; i < Slots.Count; i++)
        {
            var slot = Slots[i];
            sb.AppendLine($"[[SLOT:{slot.SlotId}]]");
            if (slot.OriginalLines.Count > 0)
            {
                sb.AppendLine(slot.OriginalText);
            }
            sb.AppendLine($"[[/SLOT:{slot.SlotId}]]");

            if (i < Anchors.Count)
            {
                var anchor = Anchors[i];
                sb.AppendLine($"[[LOCKED:{anchor.AnchorId}]]");
                sb.AppendLine(anchor.JoinedText);
                sb.AppendLine($"[[/LOCKED:{anchor.AnchorId}]]");
            }
        }
        return sb.ToString().TrimEnd('\r', '\n');
    }
}

/// <summary>
/// Partitions a ParagraphLockDocument into immutable locked blocks and editable slots,
/// mechanically assembles AI slot outputs with a 100% C#-enforced lock preservation invariant,
/// sanitizes control tags &amp; line-level boundary echoes, and applies full or per-slot updates safely.
/// </summary>
public static partial class RevisionSlotEngine
{
    [GeneratedRegex(@"\{\{ILLUSTRATION:[^}]+\}\}", RegexOptions.CultureInvariant)]
    private static partial Regex IllustrationMarkerRegex();

    [GeneratedRegex(@"^\s*\[\[(?:/?)(?:SLOT|LOCKED):[^\]]+\]\]\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex StandaloneControlTagLineRegex();

    [GeneratedRegex(@"\[\[(?:/?)(?:SLOT|LOCKED):[^\]]+\]\]", RegexOptions.CultureInvariant)]
    private static partial Regex InlineControlTagRegex();

    public static bool ContainsIllustrationMarker(string? line) =>
        !string.IsNullOrEmpty(line) && IllustrationMarkerRegex().IsMatch(line);

    public static RevisionSlotPartition Partition(
        ParagraphLockDocument document,
        RevisionTargetScope scope = RevisionTargetScope.WholeEpisode,
        int? selectionStartLine = null,
        int? selectionEndLine = null)
    {
        var paragraphs = document.Paragraphs;
        if (paragraphs.Count == 0 || (paragraphs.Count == 1 && string.IsNullOrEmpty(paragraphs[0].Text) && !paragraphs[0].IsLocked))
        {
            return new RevisionSlotPartition
            {
                Scope = scope,
                Slots =
                [
                    new RevisionEditableSlot
                    {
                        SlotId = "G0",
                        SlotIndex = 0,
                        WasOriginallyZeroLines = true,
                        OriginalLines = []
                    }
                ],
                Anchors = []
            };
        }

        // Step 1: Identify fixed lines (user locked OR implicit illustration marker)
        var isBaseFixed = new bool[paragraphs.Count];
        for (var i = 0; i < paragraphs.Count; i++)
        {
            isBaseFixed[i] = (paragraphs[i].IsLocked && !string.IsNullOrWhiteSpace(paragraphs[i].Text))
                             || ContainsIllustrationMarker(paragraphs[i].Text);
        }

        // Step 2: If AroundSelection is requested, freeze unlocked lines outside the active selection window
        var isScopeFrozen = new bool[paragraphs.Count];
        if (scope == RevisionTargetScope.AroundSelection &&
            selectionStartLine.HasValue &&
            selectionEndLine.HasValue &&
            paragraphs.Count > 1)
        {
            var lo = Math.Clamp(Math.Min(selectionStartLine.Value, selectionEndLine.Value), 0, paragraphs.Count - 1);
            var hi = Math.Clamp(Math.Max(selectionStartLine.Value, selectionEndLine.Value), 0, paragraphs.Count - 1);

            // Expand window to include the full unlocked spans immediately touching [lo..hi]
            var activeEditable = new bool[paragraphs.Count];
            var anyEditableInSelection = false;
            for (var i = lo; i <= hi; i++)
            {
                if (!isBaseFixed[i])
                {
                    MarkContiguousUnlockedRun(isBaseFixed, activeEditable, i);
                    anyEditableInSelection = true;
                }
            }

            // If user selected only locked line(s), unlock the immediately adjacent unlocked runs before/after
            if (!anyEditableInSelection)
            {
                if (lo > 0 && !isBaseFixed[lo - 1])
                {
                    MarkContiguousUnlockedRun(isBaseFixed, activeEditable, lo - 1);
                }
                if (hi + 1 < paragraphs.Count && !isBaseFixed[hi + 1])
                {
                    MarkContiguousUnlockedRun(isBaseFixed, activeEditable, hi + 1);
                }
            }

            var hasAnyActiveUnlocked = activeEditable.Any(x => x);
            var touchesDocumentStart = lo == 0;
            var touchesDocumentEnd = hi == paragraphs.Count - 1;

            // Only apply freezing when there actually is a surrounding region to freeze
            if (hasAnyActiveUnlocked || touchesDocumentStart || touchesDocumentEnd)
            {
                for (var i = 0; i < paragraphs.Count; i++)
                {
                    if (!isBaseFixed[i] && !activeEditable[i])
                    {
                        isScopeFrozen[i] = true;
                    }
                }
            }
        }

        // Step 3: Build alternating Slots (G0..GN) and Anchors (L1..LN)
        var slots = new List<RevisionEditableSlot>();
        var anchors = new List<RevisionFixedAnchor>();

        var idx = 0;
        var slotCounter = 0;
        var anchorCounter = 0;

        // Leading slot G0
        var leadingLines = new List<string>();
        while (idx < paragraphs.Count && !isBaseFixed[idx] && !isScopeFrozen[idx])
        {
            leadingLines.Add(paragraphs[idx].Text);
            idx++;
        }

        slots.Add(new RevisionEditableSlot
        {
            SlotId = $"G{slotCounter}",
            SlotIndex = slotCounter,
            WasOriginallyZeroLines = leadingLines.Count == 0,
            OriginalLines = leadingLines
        });
        slotCounter++;

        while (idx < paragraphs.Count)
        {
            // Collect contiguous fixed anchor lines (user-locked, illustration marker, or scope-frozen)
            var anchorLines = new List<RevisionAnchorLine>();
            while (idx < paragraphs.Count && (isBaseFixed[idx] || isScopeFrozen[idx]))
            {
                var p = paragraphs[idx];
                anchorLines.Add(new RevisionAnchorLine
                {
                    Text = p.Text,
                    IsUserLocked = p.IsLocked && !string.IsNullOrWhiteSpace(p.Text),
                    IsImplicitIllustrationAnchor = ContainsIllustrationMarker(p.Text),
                    IsScopeFrozen = isScopeFrozen[idx]
                });
                idx++;
            }

            anchorCounter++;
            anchors.Add(new RevisionFixedAnchor
            {
                AnchorId = $"L{anchorCounter}",
                AnchorIndex = anchorCounter,
                Lines = anchorLines
            });

            // Collect following editable slot lines
            var gapLines = new List<string>();
            while (idx < paragraphs.Count && !isBaseFixed[idx] && !isScopeFrozen[idx])
            {
                gapLines.Add(paragraphs[idx].Text);
                idx++;
            }

            slots.Add(new RevisionEditableSlot
            {
                SlotId = $"G{slotCounter}",
                SlotIndex = slotCounter,
                WasOriginallyZeroLines = gapLines.Count == 0,
                OriginalLines = gapLines
            });
            slotCounter++;
        }

        return new RevisionSlotPartition
        {
            Scope = scope,
            Slots = slots,
            Anchors = anchors
        };
    }

    /// <summary>
    /// Mechanically assembles the AI proposal by stitching C#-owned authoritative locked paragraphs
    /// with validated AI slot outputs. Guarantees 100% verbatim &amp; order preservation of locked paragraphs.
    /// </summary>
    public static RevisionProposalRecord AssembleProposal(
        ParagraphLockDocument sourceDocument,
        RevisionSlotPartition partition,
        RevisionAiResponse aiResponse,
        string instruction,
        string presetKey,
        string providerSummary)
    {
        var knownSlotIds = partition.Slots.ToDictionary(s => s.SlotId, StringComparer.OrdinalIgnoreCase);
        var aiSlotMap = new Dictionary<string, RevisionAiSlotOutput>(StringComparer.OrdinalIgnoreCase);
        var ignoredUnknownCount = 0;

        foreach (var item in aiResponse.Slots)
        {
            var id = item.SlotId?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(id) || !knownSlotIds.ContainsKey(id))
            {
                ignoredUnknownCount++;
                continue;
            }

            if (!aiSlotMap.ContainsKey(id))
            {
                aiSlotMap[id] = item;
            }
        }

        var slotChanges = new List<RevisionSlotChange>(partition.Slots.Count);
        var assembledParagraphs = new List<RevisionParagraph>();
        var sanitizedBoundaryCount = 0;

        for (var i = 0; i < partition.Slots.Count; i++)
        {
            var slot = partition.Slots[i];
            var prevAnchor = i > 0 ? partition.Anchors[i - 1] : null;
            var nextAnchor = i < partition.Anchors.Count ? partition.Anchors[i] : null;

            List<string> finalSlotLines;
            var note = string.Empty;

            if (aiSlotMap.TryGetValue(slot.SlotId, out var aiSlot))
            {
                note = aiSlot.Note?.Trim() ?? string.Empty;
                var cleanedText = StripLeakedControlTags(ParagraphLockDocument.NormalizeLineEndings(aiSlot.Text));
                var candidateLines = ParseProposedSlotLines(cleanedText, slot.WasOriginallyZeroLines);

                // Line-level boundary echo sanitizer
                var trimmedCount = SanitizeBoundaryEchoes(candidateLines, prevAnchor, nextAnchor);
                sanitizedBoundaryCount += trimmedCount;
                finalSlotLines = candidateLines;
            }
            else
            {
                // Omitted slot -> safely preserve original unlocked lines verbatim
                finalSlotLines = [.. slot.OriginalLines];
            }

            slotChanges.Add(new RevisionSlotChange
            {
                SlotId = slot.SlotId,
                SlotIndex = slot.SlotIndex,
                OriginalText = slot.OriginalText,
                ProposedText = string.Join("\n", finalSlotLines),
                Note = note,
                IsApplied = false
            });

            foreach (var line in finalSlotLines)
            {
                assembledParagraphs.Add(new RevisionParagraph(line, IsLocked: false));
            }

            if (nextAnchor is not null)
            {
                foreach (var anchorLine in nextAnchor.Lines)
                {
                    assembledParagraphs.Add(new RevisionParagraph(anchorLine.Text, IsLocked: anchorLine.IsUserLocked));
                }
            }
        }

        if (assembledParagraphs.Count == 0)
        {
            assembledParagraphs.Add(new RevisionParagraph(string.Empty, false));
        }

        // Strict C#-enforced post-assembly invariant: every user-locked paragraph must survive 100% verbatim and in exact order.
        VerifyLockedParagraphInvariant(sourceDocument.Paragraphs, assembledParagraphs);

        var assembledLockedIndices = new List<int>();
        for (var i = 0; i < assembledParagraphs.Count; i++)
        {
            if (assembledParagraphs[i].IsLocked)
            {
                assembledLockedIndices.Add(i);
            }
        }

        return new RevisionProposalRecord
        {
            Id = $"rev-{Guid.NewGuid().ToString("N")[..8]}",
            CreatedAt = DateTimeOffset.Now,
            Instruction = instruction?.Trim() ?? string.Empty,
            PresetKey = string.IsNullOrWhiteSpace(presetKey) ? nameof(RevisionPresetKind.BridgeAndExpand) : presetKey,
            ProviderSummary = providerSummary?.Trim() ?? string.Empty,
            Summary = aiResponse.Summary?.Trim() ?? string.Empty,
            SourceBodyHash = sourceDocument.ComputeCurrentBodyHash(),
            SourceLocksHash = sourceDocument.ComputeCurrentLocksHash(),
            SourceLockedParagraphs = sourceDocument.ExportAnchors(),
            AnchorBlocks = partition.Anchors.Select(a => new RevisionAnchorBlockSummary
            {
                AnchorId = a.AnchorId,
                Text = a.JoinedText,
                HasUserLockedLines = a.HasUserLockedLines,
                IsScopeFrozen = a.Lines.Any(l => l.IsScopeFrozen) && !a.HasUserLockedLines
            }).ToList(),
            SlotChanges = slotChanges,
            AssembledText = string.Join("\n", assembledParagraphs.Select(p => p.Text)),
            AssembledLockedLineIndices = assembledLockedIndices,
            IsFullyApplied = false,
            SanitizedBoundaryCount = sanitizedBoundaryCount,
            IgnoredUnknownSlotCount = ignoredUnknownCount
        };
    }

    public static bool IsProposalBaselineCurrent(ParagraphLockDocument currentDocument, RevisionProposalRecord proposal)
    {
        var curBodyHash = currentDocument.ComputeCurrentBodyHash();
        var curLocksHash = currentDocument.ComputeCurrentLocksHash();
        return string.Equals(curBodyHash, proposal.SourceBodyHash, StringComparison.OrdinalIgnoreCase) &&
               string.Equals(curLocksHash, proposal.SourceLocksHash, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Applies all remaining unapplied slot changes from the proposal onto the current document.
    /// Locked paragraphs remain locked; newly applied AI paragraphs enter unlocked.
    /// </summary>
    public static RevisionApplyResult ApplyProposalAll(
        ParagraphLockDocument currentDocument,
        RevisionProposalRecord proposal)
    {
        if (!IsProposalBaselineCurrent(currentDocument, proposal))
        {
            return new RevisionApplyResult
            {
                Status = RevisionApplyStatus.BodyModifiedSinceGeneration,
                UpdatedParagraphs = currentDocument.CloneParagraphs()
            };
        }

        var pending = proposal.SlotChanges.Where(s => !s.IsApplied && s.HasChanges).ToList();
        if (pending.Count == 0)
        {
            return new RevisionApplyResult
            {
                Status = RevisionApplyStatus.NoChangesToApply,
                UpdatedParagraphs = currentDocument.CloneParagraphs()
            };
        }

        var partition = Partition(currentDocument, RevisionTargetScope.WholeEpisode);
        var updated = RebuildWithSelectedSlots(
            currentDocument,
            partition,
            proposal,
            slotIdsToApply: pending.Select(s => s.SlotId).ToHashSet(StringComparer.OrdinalIgnoreCase));

        VerifyLockedParagraphInvariant(currentDocument.Paragraphs, updated);
        currentDocument.ReplaceAll(updated);

        foreach (var sc in proposal.SlotChanges)
        {
            sc.IsApplied = true;
        }
        proposal.IsFullyApplied = true;
        proposal.SourceBodyHash = currentDocument.ComputeCurrentBodyHash();
        proposal.SourceLocksHash = currentDocument.ComputeCurrentLocksHash();
        proposal.SourceLockedParagraphs = currentDocument.ExportAnchors();

        return new RevisionApplyResult
        {
            Status = RevisionApplyStatus.Applied,
            UpdatedParagraphs = currentDocument.CloneParagraphs(),
            AppliedSlotCount = pending.Count
        };
    }

    /// <summary>
    /// Applies a single slot from the proposal onto the current document,
    /// updating the proposal baseline so remaining slots can still be applied sequentially.
    /// </summary>
    public static RevisionApplyResult ApplyProposalSlot(
        ParagraphLockDocument currentDocument,
        RevisionProposalRecord proposal,
        string slotId)
    {
        if (!IsProposalBaselineCurrent(currentDocument, proposal))
        {
            return new RevisionApplyResult
            {
                Status = RevisionApplyStatus.BodyModifiedSinceGeneration,
                UpdatedParagraphs = currentDocument.CloneParagraphs()
            };
        }

        var target = proposal.SlotChanges.FirstOrDefault(s => string.Equals(s.SlotId, slotId, StringComparison.OrdinalIgnoreCase));
        if (target is null)
        {
            return new RevisionApplyResult
            {
                Status = RevisionApplyStatus.SlotNotFound,
                UpdatedParagraphs = currentDocument.CloneParagraphs()
            };
        }

        if (target.IsApplied)
        {
            return new RevisionApplyResult
            {
                Status = RevisionApplyStatus.SlotAlreadyApplied,
                UpdatedParagraphs = currentDocument.CloneParagraphs()
            };
        }

        if (!target.HasChanges)
        {
            return new RevisionApplyResult
            {
                Status = RevisionApplyStatus.NoChangesToApply,
                UpdatedParagraphs = currentDocument.CloneParagraphs()
            };
        }

        var partition = Partition(currentDocument, RevisionTargetScope.WholeEpisode);
        var updated = RebuildWithSelectedSlots(
            currentDocument,
            partition,
            proposal,
            slotIdsToApply: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { target.SlotId });

        VerifyLockedParagraphInvariant(currentDocument.Paragraphs, updated);
        currentDocument.ReplaceAll(updated);

        target.IsApplied = true;
        proposal.IsFullyApplied = proposal.SlotChanges.All(s => s.IsApplied || !s.HasChanges);
        proposal.SourceBodyHash = currentDocument.ComputeCurrentBodyHash();
        proposal.SourceLocksHash = currentDocument.ComputeCurrentLocksHash();
        proposal.SourceLockedParagraphs = currentDocument.ExportAnchors();

        return new RevisionApplyResult
        {
            Status = RevisionApplyStatus.Applied,
            UpdatedParagraphs = currentDocument.CloneParagraphs(),
            AppliedSlotCount = 1
        };
    }

    public static void VerifyLockedParagraphInvariant(
        IReadOnlyList<RevisionParagraph> original,
        IReadOnlyList<RevisionParagraph> assembled)
    {
        var origLocked = original
            .Where(p => p.IsLocked && !string.IsNullOrWhiteSpace(p.Text))
            .Select(p => p.Text)
            .ToList();
        var newLocked = assembled
            .Where(p => p.IsLocked && !string.IsNullOrWhiteSpace(p.Text))
            .Select(p => p.Text)
            .ToList();

        if (origLocked.Count != newLocked.Count)
        {
            throw new InvalidOperationException(
                $"Locked paragraph count invariant violated: expected {origLocked.Count}, got {newLocked.Count}.");
        }

        for (var i = 0; i < origLocked.Count; i++)
        {
            if (!string.Equals(origLocked[i], newLocked[i], StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"Locked paragraph text invariant violated at anchor #{i + 1}.");
            }
        }
    }

    private static List<RevisionParagraph> RebuildWithSelectedSlots(
        ParagraphLockDocument currentDocument,
        RevisionSlotPartition partition,
        RevisionProposalRecord proposal,
        HashSet<string> slotIdsToApply)
    {
        // Note: if the proposal was generated with AroundSelection, its SlotChanges list has fewer slots
        // than WholeEpisode partition. Match by SlotId when counts match; otherwise fall back to matching
        // against the proposal's AssembledText/SourceLockedParagraphs partition structure.
        if (partition.Slots.Count == proposal.SlotChanges.Count)
        {
            var result = new List<RevisionParagraph>();
            for (var i = 0; i < partition.Slots.Count; i++)
            {
                var slot = partition.Slots[i];
                var change = proposal.SlotChanges[i];

                if (slotIdsToApply.Contains(slot.SlotId))
                {
                    var proposedLines = ParseProposedSlotLines(
                        ParagraphLockDocument.NormalizeLineEndings(change.ProposedText),
                        slot.WasOriginallyZeroLines);
                    foreach (var line in proposedLines)
                    {
                        result.Add(new RevisionParagraph(line, IsLocked: false));
                    }
                }
                else
                {
                    foreach (var line in slot.OriginalLines)
                    {
                        result.Add(new RevisionParagraph(line, IsLocked: false));
                    }
                }

                if (i < partition.Anchors.Count)
                {
                    foreach (var anchorLine in partition.Anchors[i].Lines)
                    {
                        result.Add(new RevisionParagraph(anchorLine.Text, IsLocked: anchorLine.IsUserLocked));
                    }
                }
            }

            if (result.Count == 0)
            {
                result.Add(new RevisionParagraph(string.Empty, false));
            }
            return result;
        }

        // AroundSelection proposal (where non-selected unlocked lines were frozen as anchors during generation):
        // Reconstruct directly from AssembledText + AssembledLockedLineIndices when applying all,
        // or locate matching OriginalText segments for single-slot apply.
        var assembledLines = ParagraphLockDocument.NormalizeLineEndings(proposal.AssembledText).Split('\n');
        var lockedSet = proposal.AssembledLockedLineIndices.ToHashSet();
        if (slotIdsToApply.Count >= proposal.SlotChanges.Count(s => !s.IsApplied && s.HasChanges))
        {
            return assembledLines
                .Select((t, idx) => new RevisionParagraph(t, lockedSet.Contains(idx) && !string.IsNullOrWhiteSpace(t)))
                .ToList();
        }

        // Fallback for partial apply on an AroundSelection proposal: replace only matching unlocked original block
        var curList = currentDocument.CloneParagraphs();
        foreach (var sc in proposal.SlotChanges.Where(s => slotIdsToApply.Contains(s.SlotId)))
        {
            var origLines = string.IsNullOrEmpty(sc.OriginalText)
                ? []
                : ParagraphLockDocument.NormalizeLineEndings(sc.OriginalText).Split('\n');
            var newLines = ParseProposedSlotLines(
                ParagraphLockDocument.NormalizeLineEndings(sc.ProposedText),
                wasOriginallyZeroLines: origLines.Length == 0);

            if (origLines.Length > 0)
            {
                var matchStart = FindUnlockedSequenceStart(curList, origLines);
                if (matchStart >= 0)
                {
                    curList.RemoveRange(matchStart, origLines.Length);
                    curList.InsertRange(matchStart, newLines.Select(l => new RevisionParagraph(l, false)));
                }
            }
        }
        return curList;
    }

    private static int FindUnlockedSequenceStart(IReadOnlyList<RevisionParagraph> list, string[] needle)
    {
        if (needle.Length == 0 || needle.Length > list.Count) return -1;
        for (var i = 0; i <= list.Count - needle.Length; i++)
        {
            var ok = true;
            for (var j = 0; j < needle.Length; j++)
            {
                if (list[i + j].IsLocked || !string.Equals(list[i + j].Text, needle[j], StringComparison.Ordinal))
                {
                    ok = false;
                    break;
                }
            }
            if (ok) return i;
        }
        return -1;
    }

    private static void MarkContiguousUnlockedRun(bool[] isBaseFixed, bool[] activeEditable, int index)
    {
        var i = index;
        while (i >= 0 && !isBaseFixed[i])
        {
            activeEditable[i] = true;
            i--;
        }
        i = index + 1;
        while (i < isBaseFixed.Length && !isBaseFixed[i])
        {
            activeEditable[i] = true;
            i++;
        }
    }

    private static string StripLeakedControlTags(string text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var lines = text.Split('\n');
        var kept = new List<string>(lines.Length);
        foreach (var line in lines)
        {
            if (StandaloneControlTagLineRegex().IsMatch(line))
            {
                continue;
            }
            kept.Add(InlineControlTagRegex().Replace(line, string.Empty));
        }
        return string.Join("\n", kept);
    }

    private static List<string> ParseProposedSlotLines(string normalizedText, bool wasOriginallyZeroLines)
    {
        if (string.IsNullOrEmpty(normalizedText))
        {
            return [];
        }

        // Trim extraneous leading/trailing blank lines that LLMs often pad around JSON strings
        var lines = normalizedText.Split('\n').ToList();
        while (lines.Count > 0 && string.IsNullOrWhiteSpace(lines[0]))
        {
            lines.RemoveAt(0);
        }
        while (lines.Count > 0 && string.IsNullOrWhiteSpace(lines[^1]))
        {
            lines.RemoveAt(lines.Count - 1);
        }

        if (lines.Count == 0)
        {
            return wasOriginallyZeroLines ? [] : [];
        }

        return lines;
    }

    /// <summary>
    /// Removes whole-line boundary echoes where the AI accidentally repeated the immediately preceding
    /// or following locked paragraph at the edge of an editable slot.
    /// </summary>
    private static int SanitizeBoundaryEchoes(
        List<string> slotLines,
        RevisionFixedAnchor? prevAnchor,
        RevisionFixedAnchor? nextAnchor)
    {
        var removed = 0;

        if (prevAnchor is not null && slotLines.Count > 0)
        {
            var prevLast = prevAnchor.Lines.LastOrDefault(l => !string.IsNullOrWhiteSpace(l.Text))?.Text.Trim();
            if (!string.IsNullOrEmpty(prevLast))
            {
                while (slotLines.Count > 0 && string.Equals(slotLines[0].Trim(), prevLast, StringComparison.Ordinal))
                {
                    slotLines.RemoveAt(0);
                    removed++;
                }
            }
        }

        if (nextAnchor is not null && slotLines.Count > 0)
        {
            var nextFirst = nextAnchor.Lines.FirstOrDefault(l => !string.IsNullOrWhiteSpace(l.Text))?.Text.Trim();
            if (!string.IsNullOrEmpty(nextFirst))
            {
                while (slotLines.Count > 0 && string.Equals(slotLines[^1].Trim(), nextFirst, StringComparison.Ordinal))
                {
                    slotLines.RemoveAt(slotLines.Count - 1);
                    removed++;
                }
            }
        }

        return removed;
    }
}
