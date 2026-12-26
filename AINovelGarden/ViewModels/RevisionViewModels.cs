using System.Windows;
using AINovelGarden.Infrastructure;
using AINovelGarden.Models;
using AINovelGarden.Services;

namespace AINovelGarden.ViewModels;

public sealed class RevisionPresetOption
{
    public RevisionPresetKind Kind { get; }
    public string LabelKey { get; }
    public string TooltipKey { get; }

    public RevisionPresetOption(RevisionPresetKind kind, string labelKey, string tooltipKey)
    {
        Kind = kind;
        LabelKey = labelKey;
        TooltipKey = tooltipKey;
    }

    public string DisplayName => LocalizationService.Instance.Get(LabelKey);
    public string ToolTip => LocalizationService.Instance.Get(TooltipKey);
}

public sealed class RevisionProposalHistoryItemViewModel : ObservableObject
{
    public RevisionProposalRecord Model { get; }
    public int DisplayNumber { get; }
    public int TotalCount { get; }

    public RevisionProposalHistoryItemViewModel(RevisionProposalRecord model, int displayNumber, int totalCount)
    {
        Model = model;
        DisplayNumber = displayNumber;
        TotalCount = totalCount;
    }

    public string Id => Model.Id;

    public string DisplayLabel
    {
        get
        {
            var loc = LocalizationService.Instance;
            var time = Model.CreatedAt.ToLocalTime().ToString("HH:mm");
            var appliedTag = Model.IsFullyApplied ? $" {loc.Get("Revision.Proposal.AppliedTag")}" : string.Empty;
            var provider = string.IsNullOrWhiteSpace(Model.ProviderSummary) ? string.Empty : $" · {Model.ProviderSummary}";
            return loc.Format("Revision.Proposal.HistoryItemFormat", DisplayNumber, TotalCount, time, provider, appliedTag);
        }
    }

    public void RefreshLabel() => OnPropertyChanged(nameof(DisplayLabel));
}

/// <summary>
/// Represents one item in the Right Pane's Slot Comparison view:
/// either a Fixed Locked Block (L_k, verbatim protected) or an Editable Slot (G_k, with Original/Proposed/Note &amp; individual Apply).
/// </summary>
public sealed class RevisionRightBlockItemViewModel : ObservableObject
{
    public bool IsFixedAnchor { get; init; }
    public string BlockId { get; init; } = string.Empty; // "L1" or "G0"
    public string HeaderLabel { get; init; } = string.Empty;
    public string OriginalText { get; init; } = string.Empty;
    public string ProposedText { get; init; } = string.Empty;
    public string Note { get; init; } = string.Empty;
    public bool HasChanges { get; init; }
    public bool HasOriginalText => !string.IsNullOrWhiteSpace(OriginalText);
    public bool HasProposedText => !string.IsNullOrWhiteSpace(ProposedText);
    public bool HasNote => !string.IsNullOrWhiteSpace(Note);

    private bool _isApplied;
    public bool IsApplied
    {
        get => _isApplied;
        set
        {
            if (SetProperty(ref _isApplied, value))
            {
                OnPropertyChanged(nameof(CanApplyIndividually));
                OnPropertyChanged(nameof(StatusBadgeText));
            }
        }
    }

    public bool CanApplyIndividually => !IsFixedAnchor && HasChanges && !IsApplied;

    public string StatusBadgeText
    {
        get
        {
            var loc = LocalizationService.Instance;
            if (IsFixedAnchor) return loc.Get("Revision.Block.LockedPreserved");
            if (IsApplied) return loc.Get("Revision.Block.Applied");
            if (!HasChanges) return loc.Get("Revision.Block.Unchanged");
            if (!HasOriginalText && HasProposedText) return loc.Get("Revision.Block.Added");
            if (HasOriginalText && !HasProposedText) return loc.Get("Revision.Block.Deleted");
            return loc.Get("Revision.Block.Modified");
        }
    }
}

/// <summary>
/// Represents one logical line in the Right Pane's Read-Through preview mode.
/// </summary>
public sealed class RevisionReadThroughLineViewModel
{
    public string Text { get; init; } = string.Empty;
    public bool IsLocked { get; init; }
    public bool IsChangedByAi { get; init; }
    public bool IsEmptyLine => string.IsNullOrWhiteSpace(Text);
    public string DisplayText => IsEmptyLine ? " " : Text;
    public Thickness LeftAccentThickness => IsLocked ? new Thickness(3, 0, 0, 0) : new Thickness(3, 0, 0, 0);
}
