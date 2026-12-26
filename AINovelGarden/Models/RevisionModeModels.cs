using System.Text.Json.Serialization;

namespace AINovelGarden.Models;

/// <summary>
/// A single logical line (paragraph) in Revision Mode with its lock state.
/// </summary>
public sealed record RevisionParagraph(string Text, bool IsLocked);

/// <summary>
/// Persisted anchor for a locked logical line (paragraph), supporting fast exact restore
/// and deterministic line-level LCS realignment when body.txt is edited outside Revision Mode.
/// </summary>
public sealed class LockedParagraphAnchor
{
    public int LineIndex { get; set; }
    public string Text { get; set; } = string.Empty;
}

public enum RevisionPresetKind
{
    BridgeAndExpand,
    RewriteUnlocked,
    EnrichDescription,
    TightenProse,
    Custom
}

public enum RevisionTargetScope
{
    WholeEpisode,
    AroundSelection
}

public enum RevisionPointerMode
{
    NormalEdit,
    ContinuousLock,
    ContinuousUnlock
}

public sealed class RevisionSlotChange
{
    public string SlotId { get; set; } = string.Empty;
    public int SlotIndex { get; set; }
    public string OriginalText { get; set; } = string.Empty;
    public string ProposedText { get; set; } = string.Empty;
    public string Note { get; set; } = string.Empty;
    public bool IsApplied { get; set; }
    public bool HasChanges => !string.Equals(
        OriginalText.Replace("\r\n", "\n").Replace('\r', '\n'),
        ProposedText.Replace("\r\n", "\n").Replace('\r', '\n'),
        StringComparison.Ordinal);
}

public sealed class RevisionAnchorBlockSummary
{
    public string AnchorId { get; set; } = string.Empty;
    public string Text { get; set; } = string.Empty;
    public bool HasUserLockedLines { get; set; }
    public bool IsScopeFrozen { get; set; }
}

public sealed class RevisionProposalRecord
{
    public string Id { get; set; } = $"rev-{Guid.NewGuid().ToString("N")[..8]}";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public string Instruction { get; set; } = string.Empty;
    public string PresetKey { get; set; } = nameof(RevisionPresetKind.BridgeAndExpand);
    public string ProviderSummary { get; set; } = string.Empty;
    public string Summary { get; set; } = string.Empty;
    public string SourceBodyHash { get; set; } = string.Empty;
    public string SourceLocksHash { get; set; } = string.Empty;
    public List<LockedParagraphAnchor> SourceLockedParagraphs { get; set; } = [];
    public List<RevisionAnchorBlockSummary> AnchorBlocks { get; set; } = [];
    public List<RevisionSlotChange> SlotChanges { get; set; } = [];
    public string AssembledText { get; set; } = string.Empty;
    public List<int> AssembledLockedLineIndices { get; set; } = [];
    public bool IsFullyApplied { get; set; }
    public int SanitizedBoundaryCount { get; set; }
    public int IgnoredUnknownSlotCount { get; set; }

    public void EnsureNonNullMembers()
    {
        SourceLockedParagraphs ??= [];
        AnchorBlocks ??= [];
        SlotChanges ??= [];
        AssembledLockedLineIndices ??= [];
        Instruction ??= string.Empty;
        PresetKey ??= nameof(RevisionPresetKind.BridgeAndExpand);
        ProviderSummary ??= string.Empty;
        Summary ??= string.Empty;
        SourceBodyHash ??= string.Empty;
        SourceLocksHash ??= string.Empty;
        AssembledText ??= string.Empty;
    }
}

public sealed class EpisodeRevisionState
{
    public const int MaxStoredProposals = 10;

    public int SchemaVersion { get; set; } = 1;
    public string EpisodeId { get; set; } = string.Empty;
    public string SyncedBodyHash { get; set; } = string.Empty;
    public List<LockedParagraphAnchor> LockedParagraphs { get; set; } = [];
    public string LastInstruction { get; set; } = string.Empty;
    public string LastPresetKey { get; set; } = nameof(RevisionPresetKind.BridgeAndExpand);
    public int? TargetWordCountOverride { get; set; }
    public string? SelectedProposalId { get; set; }
    public List<RevisionProposalRecord> Proposals { get; set; } = [];
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;

    public void EnsureNonNullMembers()
    {
        EpisodeId ??= string.Empty;
        SyncedBodyHash ??= string.Empty;
        LockedParagraphs ??= [];
        LastInstruction ??= string.Empty;
        LastPresetKey ??= nameof(RevisionPresetKind.BridgeAndExpand);
        Proposals ??= [];
        foreach (var p in Proposals)
        {
            p.EnsureNonNullMembers();
        }
    }
}

public sealed class RevisionAiSlotOutput
{
    public string SlotId { get; set; } = string.Empty;
    public string Text { get; set; } = string.Empty;
    public string Note { get; set; } = string.Empty;
}

public sealed class RevisionAiResponse
{
    public string Summary { get; set; } = string.Empty;
    public List<RevisionAiSlotOutput> Slots { get; set; } = [];
    public string RawResponse { get; set; } = string.Empty;
}

public sealed class RevisionModeRequest
{
    public NovelProject? Novel { get; init; }
    public required NovelEpisode Episode { get; init; }
    public IReadOnlyList<NovelEpisode>? PreviousEpisodes { get; init; }
    public required Services.RevisionSlotPartition Partition { get; init; }
    public RevisionPresetKind Preset { get; init; } = RevisionPresetKind.BridgeAndExpand;
    public string UserInstruction { get; init; } = string.Empty;
    public int TargetWordCount { get; init; } = 3000;
}

public enum RevisionApplyStatus
{
    Applied,
    BodyModifiedSinceGeneration,
    SlotNotFound,
    SlotAlreadyApplied,
    NoChangesToApply
}

public sealed class RevisionApplyResult
{
    public RevisionApplyStatus Status { get; init; }
    public List<RevisionParagraph> UpdatedParagraphs { get; init; } = [];
    public int AppliedSlotCount { get; init; }
}
