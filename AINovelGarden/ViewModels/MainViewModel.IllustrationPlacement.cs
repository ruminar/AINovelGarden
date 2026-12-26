using System.Collections.ObjectModel;
using System.Windows.Input;
using AINovelGarden.Infrastructure;
using AINovelGarden.Models;
using AINovelGarden.Services;

namespace AINovelGarden.ViewModels;

public sealed class IllustrationPlacementItemViewModel : ObservableObject
{
    public bool IsIllustration { get; init; }
    public int VisualIndex { get; set; }
    public string DisplayText { get; init; } = string.Empty;
    public string SlotId { get; init; } = string.Empty;
    public IllustrationSlotViewModel? SlotViewModel { get; init; }
    public bool IsUnknownSlot => IsIllustration && SlotViewModel is null;

    private bool _isSelectedSlot;
    public bool IsSelectedSlot
    {
        get => _isSelectedSlot;
        set => SetProperty(ref _isSelectedSlot, value);
    }

    private bool _isDropBeforeTarget;
    public bool IsDropBeforeTarget
    {
        get => _isDropBeforeTarget;
        set => SetProperty(ref _isDropBeforeTarget, value);
    }

    private bool _isDropAfterTarget;
    public bool IsDropAfterTarget
    {
        get => _isDropAfterTarget;
        set => SetProperty(ref _isDropAfterTarget, value);
    }

    public string Title => SlotViewModel?.Title ?? SlotId;
    public string Caption => SlotViewModel?.Caption ?? string.Empty;
    public bool HasCaption => !string.IsNullOrWhiteSpace(Caption);
    public string? SelectedImageAbsolutePath => SlotViewModel?.SelectedImageAbsolutePath;
    public bool HasImage => SlotViewModel?.HasImage ?? false;
    public IllustrationStatus Status => SlotViewModel?.Status ?? IllustrationStatus.Proposed;
    public string StatusDisplayName => SlotViewModel?.StatusDisplayName ?? string.Empty;
}

public sealed partial class MainViewModel
{
    public ObservableCollection<IllustrationPlacementItemViewModel> IllustrationPlacementItems { get; } = [];
    public ObservableCollection<IllustrationSlotViewModel> UnplacedIllustrationSlots { get; } = [];

    public event EventHandler<string>? ScrollIllustrationPlacementToSlotRequested;

    private string _activeIllustrationRightTab = "Preview"; // "Preview" | "Placement"
    public string ActiveIllustrationRightTab
    {
        get => _activeIllustrationRightTab;
        set
        {
            if (SetProperty(ref _activeIllustrationRightTab, value))
            {
                OnPropertyChanged(nameof(IsIllustrationRightPreviewActive));
                OnPropertyChanged(nameof(IsIllustrationRightPlacementActive));
                if (value == "Placement")
                {
                    RebuildIllustrationPlacementItems();
                    if (SelectedIllustration is not null)
                    {
                        ScrollIllustrationPlacementToSlotRequested?.Invoke(this, SelectedIllustration.Id);
                    }
                }
            }
        }
    }

    public bool IsIllustrationRightPreviewActive => ActiveIllustrationRightTab == "Preview";
    public bool IsIllustrationRightPlacementActive => ActiveIllustrationRightTab == "Placement";

    public bool HasUnplacedIllustrationSlots => UnplacedIllustrationSlots.Count > 0;
    public bool HasIllustrationPlacementItems => IllustrationPlacementItems.Count > 0;

    public ICommand SwitchIllustrationRightTabCommand { get; private set; } = null!;
    public ICommand SelectIllustrationBySlotIdCommand { get; private set; } = null!;

    private void InitializeIllustrationPlacementCommands()
    {
        SwitchIllustrationRightTabCommand = new RelayCommand(p =>
        {
            if (p is string tab && tab is "Preview" or "Placement")
            {
                ActiveIllustrationRightTab = tab;
            }
        });

        SelectIllustrationBySlotIdCommand = new RelayCommand(p =>
        {
            if (p is string slotId && !string.IsNullOrWhiteSpace(slotId))
            {
                var match = CurrentIllustrations.FirstOrDefault(s => string.Equals(s.Id, slotId, StringComparison.Ordinal));
                if (match is not null)
                {
                    SelectedIllustration = match;
                }
            }
        });
    }

    public void RebuildIllustrationPlacementItems()
    {
        IllustrationPlacementItems.Clear();
        UnplacedIllustrationSlots.Clear();

        if (SelectedEpisode is null)
        {
            OnPropertyChanged(nameof(HasUnplacedIllustrationSlots));
            OnPropertyChanged(nameof(HasIllustrationPlacementItems));
            return;
        }

        var slotById = CurrentIllustrations.ToDictionary(s => s.Id, StringComparer.Ordinal);
        var selectedId = SelectedIllustration?.Id;
        var entries = IllustrationPlacementService.ParseEntries(EpisodeBodyText);
        var placedIds = new HashSet<string>(StringComparer.Ordinal);

        for (var i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            if (e.IsIllustration)
            {
                placedIds.Add(e.SlotId);
                slotById.TryGetValue(e.SlotId, out var slotVm);
                IllustrationPlacementItems.Add(new IllustrationPlacementItemViewModel
                {
                    IsIllustration = true,
                    VisualIndex = i,
                    SlotId = e.SlotId,
                    DisplayText = e.DisplayText,
                    SlotViewModel = slotVm,
                    IsSelectedSlot = !string.IsNullOrWhiteSpace(selectedId) &&
                                     string.Equals(e.SlotId, selectedId, StringComparison.Ordinal)
                });
            }
            else
            {
                IllustrationPlacementItems.Add(new IllustrationPlacementItemViewModel
                {
                    IsIllustration = false,
                    VisualIndex = i,
                    DisplayText = e.DisplayText
                });
            }
        }

        foreach (var slot in CurrentIllustrations)
        {
            if (!placedIds.Contains(slot.Id))
            {
                UnplacedIllustrationSlots.Add(slot);
            }
        }

        OnPropertyChanged(nameof(HasUnplacedIllustrationSlots));
        OnPropertyChanged(nameof(HasIllustrationPlacementItems));
    }

    public void UpdateIllustrationPlacementSelectionHighlight()
    {
        var selectedId = SelectedIllustration?.Id;
        foreach (var item in IllustrationPlacementItems)
        {
            if (item.IsIllustration)
            {
                item.IsSelectedSlot = !string.IsNullOrWhiteSpace(selectedId) &&
                                      string.Equals(item.SlotId, selectedId, StringComparison.Ordinal);
            }
        }

        if (IsIllustrationRightPlacementActive && !string.IsNullOrWhiteSpace(selectedId))
        {
            ScrollIllustrationPlacementToSlotRequested?.Invoke(this, selectedId);
        }
    }

    public bool MoveOrInsertIllustrationAtVisualIndex(string slotId, int insertBeforeVisualIndex)
    {
        if (SelectedEpisode is null || string.IsNullOrWhiteSpace(slotId) || IsSelectedNovelLockedByBatch)
        {
            return false;
        }

        var slotVm = CurrentIllustrations.FirstOrDefault(s => string.Equals(s.Id, slotId, StringComparison.Ordinal));
        var moveResult = IllustrationPlacementService.MoveOrInsertMarker(
            EpisodeBodyText,
            slotId,
            insertBeforeVisualIndex);

        if (!moveResult.Changed)
        {
            return false;
        }

        EpisodeBodyText = moveResult.UpdatedBodyText;

        if (slotVm is not null)
        {
            slotVm.Model.IsMarkerInserted = true;
            // Avoid contradiction: if dragged after the first paragraph, clear frontispiece flag automatically
            if (!moveResult.PlacedBeforeFirstParagraph && slotVm.IsCoverOrFrontispiece)
            {
                slotVm.IsCoverOrFrontispiece = false;
            }
            SelectedIllustration = slotVm;
        }

        SaveCurrentEpisode(showStatus: false);
        RebuildIllustrationPlacementItems();
        ScrollIllustrationPlacementToSlotRequested?.Invoke(this, slotId);

        var title = slotVm?.Title ?? slotId;
        StatusMessage = LocalizationService.Instance.Format("Status.IllPlacementMoved", title);
        return true;
    }

    public void ClearIllustrationPlacementDropIndicators()
    {
        foreach (var item in IllustrationPlacementItems)
        {
            item.IsDropBeforeTarget = false;
            item.IsDropAfterTarget = false;
        }
    }
}
