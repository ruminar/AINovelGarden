using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using AINovelGarden.Services;
using AINovelGarden.ViewModels;

namespace AINovelGarden.Views;

public partial class StoryBibleView : UserControl
{
    private const string BibleItemDragFormat = "AINovelGarden.StoryBibleItem";

    private Point _dragStartPoint;
    private ReorderableBibleItemViewModel? _dragCandidate;
    private FrameworkElement? _dragCandidateElement;
    private ReorderableBibleItemViewModel? _activeDropTarget;
    private Border? _activeCopyHighlightBorder;

    public StoryBibleView()
    {
        InitializeComponent();
    }

    private void StoryBibleView_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.IsRepeat ||
            e.Key != Key.V ||
            (Keyboard.Modifiers & ModifierKeys.Control) != ModifierKeys.Control ||
            (Keyboard.Modifiers & (ModifierKeys.Alt | ModifierKeys.Shift)) != 0)
        {
            return;
        }

        if (DataContext is not MainViewModel vm ||
            !vm.IsBibleCharactersActive ||
            vm.SelectedCharacter is null ||
            vm.IsSelectedNovelLockedByBatch)
        {
            return;
        }

        var isTextInput = Keyboard.FocusedElement is TextBoxBase;
        if (ClipboardImageService.HasPasteableImage(ignoreIfTextPresent: isTextInput))
        {
            vm.PasteCharacterReferenceImageFromClipboard();
            e.Handled = true;
        }
    }

    private void CharRefDropArea_DragOver(object sender, DragEventArgs e)
    {
        if (DataContext is MainViewModel vm &&
            vm.SelectedCharacter is not null &&
            !vm.IsSelectedNovelLockedByBatch &&
            e.Data.GetDataPresent(DataFormats.FileDrop) &&
            e.Data.GetData(DataFormats.FileDrop) is string[] files &&
            files.Any(ClipboardImageService.IsSupportedImageFile))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
    }

    private void CharRefDropArea_Drop(object sender, DragEventArgs e)
    {
        if (DataContext is MainViewModel vm &&
            vm.SelectedCharacter is not null &&
            !vm.IsSelectedNovelLockedByBatch &&
            e.Data.GetDataPresent(DataFormats.FileDrop) &&
            e.Data.GetData(DataFormats.FileDrop) is string[] files)
        {
            if (vm.ImportDroppedImageFilesToSelectedCharacter(files) > 0)
            {
                e.Handled = true;
            }
        }
    }

    private void CharacterCard_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not FrameworkElement container ||
            container.DataContext is not CharacterItemViewModel target ||
            container.ContextMenu is not { } menu ||
            DataContext is not MainViewModel vm)
        {
            e.Handled = true;
            return;
        }

        var loc = LocalizationService.Instance;
        menu.Items.Clear();

        var duplicateItem = new MenuItem { Header = loc.Get("Bible.Char.Context.Duplicate") };
        duplicateItem.Click += (_, _) => vm.DuplicateCharacter(target);
        menu.Items.Add(duplicateItem);

        var enableItem = new MenuItem
        {
            Header = loc.Get("Bible.Char.Context.Enable"),
            IsEnabled = !target.IsEnabled
        };
        enableItem.Click += (_, _) => vm.SetCharacterEnabled(target, true);
        menu.Items.Add(enableItem);

        var disableItem = new MenuItem
        {
            Header = loc.Get("Bible.Char.Context.Disable"),
            IsEnabled = target.IsEnabled
        };
        disableItem.Click += (_, _) => vm.SetCharacterEnabled(target, false);
        menu.Items.Add(disableItem);

        menu.Items.Add(new Separator());

        var deleteItem = new MenuItem { Header = loc.Get("Bible.Char.Context.Delete") };
        deleteItem.Click += (_, _) => vm.DeleteCharacter(target);
        menu.Items.Add(deleteItem);
    }

    private void LoreCard_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not FrameworkElement container ||
            container.DataContext is not LoreItemViewModel target ||
            container.ContextMenu is not { } menu ||
            DataContext is not MainViewModel vm)
        {
            e.Handled = true;
            return;
        }

        var loc = LocalizationService.Instance;
        menu.Items.Clear();

        var duplicateItem = new MenuItem { Header = loc.Get("Bible.Char.Context.Duplicate") };
        duplicateItem.Click += (_, _) => vm.DuplicateLoreEntry(target);
        menu.Items.Add(duplicateItem);

        var enableItem = new MenuItem
        {
            Header = loc.Get("Bible.Char.Context.Enable"),
            IsEnabled = !target.IsEnabled
        };
        enableItem.Click += (_, _) => vm.SetLoreEntryEnabled(target, true);
        menu.Items.Add(enableItem);

        var disableItem = new MenuItem
        {
            Header = loc.Get("Bible.Char.Context.Disable"),
            IsEnabled = target.IsEnabled
        };
        disableItem.Click += (_, _) => vm.SetLoreEntryEnabled(target, false);
        menu.Items.Add(disableItem);

        menu.Items.Add(new Separator());

        var deleteItem = new MenuItem { Header = loc.Get("Bible.Char.Context.Delete") };
        deleteItem.Click += (_, _) => vm.DeleteLoreEntry(target);
        menu.Items.Add(deleteItem);
    }

    private void RelationshipMenuButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button ||
            button.DataContext is not RelationshipItemViewModel target ||
            DataContext is not MainViewModel vm)
        {
            return;
        }

        var loc = LocalizationService.Instance;
        var menu = new ContextMenu
        {
            PlacementTarget = button,
            Placement = PlacementMode.Bottom,
            HorizontalOffset = 0,
            VerticalOffset = 2
        };

        var duplicateItem = new MenuItem { Header = loc.Get("Bible.Char.Context.Duplicate") };
        duplicateItem.Click += (_, _) => vm.DuplicateRelationship(target);
        menu.Items.Add(duplicateItem);

        var enableItem = new MenuItem
        {
            Header = loc.Get("Bible.Char.Context.Enable"),
            IsEnabled = !target.IsEnabled
        };
        enableItem.Click += (_, _) => vm.SetRelationshipEnabled(target, true);
        menu.Items.Add(enableItem);

        var disableItem = new MenuItem
        {
            Header = loc.Get("Bible.Char.Context.Disable"),
            IsEnabled = target.IsEnabled
        };
        disableItem.Click += (_, _) => vm.SetRelationshipEnabled(target, false);
        menu.Items.Add(disableItem);

        menu.Items.Add(new Separator());

        var deleteItem = new MenuItem { Header = loc.Get("Bible.Char.Context.Delete") };
        deleteItem.Click += (_, _) => vm.DeleteRelationship(target);
        menu.Items.Add(deleteItem);

        menu.IsOpen = true;
        e.Handled = true;
    }

    private void TimelineEventMenuButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button ||
            button.DataContext is not TimelineEventItemViewModel target ||
            DataContext is not MainViewModel vm)
        {
            return;
        }

        var loc = LocalizationService.Instance;
        var menu = new ContextMenu
        {
            PlacementTarget = button,
            Placement = PlacementMode.Bottom,
            HorizontalOffset = 0,
            VerticalOffset = 2
        };

        var duplicateItem = new MenuItem { Header = loc.Get("Bible.Char.Context.Duplicate") };
        duplicateItem.Click += (_, _) => vm.DuplicateTimelineEvent(target);
        menu.Items.Add(duplicateItem);

        var enableItem = new MenuItem
        {
            Header = loc.Get("Bible.Char.Context.Enable"),
            IsEnabled = !target.IsEnabled
        };
        enableItem.Click += (_, _) => vm.SetTimelineEventEnabled(target, true);
        menu.Items.Add(enableItem);

        var disableItem = new MenuItem
        {
            Header = loc.Get("Bible.Char.Context.Disable"),
            IsEnabled = target.IsEnabled
        };
        disableItem.Click += (_, _) => vm.SetTimelineEventEnabled(target, false);
        menu.Items.Add(disableItem);

        menu.Items.Add(new Separator());

        var deleteItem = new MenuItem { Header = loc.Get("Bible.Char.Context.Delete") };
        deleteItem.Click += (_, _) => vm.DeleteTimelineEvent(target);
        menu.Items.Add(deleteItem);

        menu.IsOpen = true;
        e.Handled = true;
    }

    private void BibleItem_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragCandidate = null;
        _dragCandidateElement = null;

        if (sender is not FrameworkElement container ||
            container.DataContext is not ReorderableBibleItemViewModel item)
        {
            return;
        }

        // Never hijack text selection inside TextBoxes or clicks on Buttons/ComboBoxes/ScrollBars.
        if (IsInsideInteractiveControl(e.OriginalSource as DependencyObject, container))
        {
            return;
        }

        _dragStartPoint = e.GetPosition(this);
        _dragCandidate = item;
        _dragCandidateElement = container;
    }

    private void BibleItem_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed ||
            _dragCandidate is null ||
            _dragCandidateElement is null)
        {
            return;
        }

        var currentPos = e.GetPosition(this);
        var diff = currentPos - _dragStartPoint;
        if (Math.Abs(diff.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(diff.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        var sourceItem = _dragCandidate;
        var dragSourceElement = _dragCandidateElement;
        _dragCandidate = null;
        _dragCandidateElement = null;

        if (DataContext is not MainViewModel vm || vm.SelectedNovel is null)
        {
            return;
        }

        try
        {
            var payload = new StoryBibleDragPayload
            {
                SourceWindowId = vm.WindowId,
                SourceNovelId = vm.SelectedNovel.Id,
                Kind = StoryBibleCardCopyService.ResolveKind(sourceItem),
                ItemViewModel = sourceItem
            };
            var data = new DataObject(BibleItemDragFormat, payload);
            DragDrop.DoDragDrop(dragSourceElement, data, DragDropEffects.Move | DragDropEffects.Copy);
        }
        finally
        {
            ClearActiveDropIndicator();
            ClearCopyTargetHighlight();
        }
    }

    private void BibleItem_DragOver(object sender, DragEventArgs e)
    {
        if (sender is not FrameworkElement container ||
            container.DataContext is not ReorderableBibleItemViewModel targetItem ||
            DataContext is not MainViewModel vm ||
            vm.SelectedNovel is null ||
            !TryExtractDragPayload(e, out var payload))
        {
            ClearActiveDropIndicator();
            ClearCopyTargetHighlight();
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        var targetKind = StoryBibleCardCopyService.ResolveKind(targetItem);
        if (payload.Kind != targetKind)
        {
            ClearActiveDropIndicator();
            ClearCopyTargetHighlight();
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        var isSameNovel = string.Equals(payload.SourceNovelId, vm.SelectedNovel.Id, StringComparison.Ordinal);
        if (isSameNovel)
        {
            if (ReferenceEquals(payload.ItemViewModel, targetItem))
            {
                ClearActiveDropIndicator();
                e.Effects = DragDropEffects.None;
                e.Handled = true;
                return;
            }

            ClearCopyTargetHighlight();
            e.Effects = DragDropEffects.Move;
        }
        else
        {
            if (!vm.CanAcceptCrossNovelBibleDrop(payload, targetKind))
            {
                ClearActiveDropIndicator();
                ClearCopyTargetHighlight();
                e.Effects = DragDropEffects.None;
                e.Handled = true;
                return;
            }

            e.Effects = DragDropEffects.Copy;
            var hostBorder = FindAncestorCopyContainerBorder(container);
            if (hostBorder is not null)
            {
                SetCopyTargetHighlight(hostBorder);
            }
        }

        e.Handled = true;

        var pos = e.GetPosition(container);
        var insertAfter = pos.Y >= container.ActualHeight / 2.0;

        if (!ReferenceEquals(_activeDropTarget, targetItem))
        {
            ClearActiveDropIndicator();
            _activeDropTarget = targetItem;
        }

        targetItem.IsDropInsertBefore = !insertAfter;
        targetItem.IsDropInsertAfter = insertAfter;
    }

    private void BibleItem_DragLeave(object sender, DragEventArgs e)
    {
        if (sender is FrameworkElement container &&
            container.DataContext is ReorderableBibleItemViewModel item &&
            ReferenceEquals(_activeDropTarget, item))
        {
            var pos = e.GetPosition(container);
            if (pos.X < 0 || pos.Y < 0 || pos.X > container.ActualWidth || pos.Y > container.ActualHeight)
            {
                ClearActiveDropIndicator();
            }
        }
    }

    private void BibleItem_Drop(object sender, DragEventArgs e)
    {
        try
        {
            if (sender is not FrameworkElement container ||
                container.DataContext is not ReorderableBibleItemViewModel targetItem ||
                DataContext is not MainViewModel vm ||
                vm.SelectedNovel is null ||
                !TryExtractDragPayload(e, out var payload))
            {
                return;
            }

            var targetKind = StoryBibleCardCopyService.ResolveKind(targetItem);
            if (payload.Kind != targetKind)
            {
                return;
            }

            var pos = e.GetPosition(container);
            var insertAfter = pos.Y >= container.ActualHeight / 2.0;

            var isSameNovel = string.Equals(payload.SourceNovelId, vm.SelectedNovel.Id, StringComparison.Ordinal);
            if (isSameNovel)
            {
                if (ReferenceEquals(payload.ItemViewModel, targetItem))
                {
                    return;
                }

                switch (payload.ItemViewModel)
                {
                    case CharacterItemViewModel srcChar when targetItem is CharacterItemViewModel tgtChar:
                        vm.ReorderBibleCharacter(srcChar, tgtChar, insertAfter);
                        break;
                    case RelationshipItemViewModel srcRel when targetItem is RelationshipItemViewModel tgtRel:
                        vm.ReorderBibleRelationship(srcRel, tgtRel, insertAfter);
                        break;
                    case LoreItemViewModel srcLore when targetItem is LoreItemViewModel tgtLore:
                        vm.ReorderBibleLoreEntry(srcLore, tgtLore, insertAfter);
                        break;
                    case TimelineEventItemViewModel srcEvent when targetItem is TimelineEventItemViewModel tgtEvent:
                        vm.ReorderBibleTimelineEvent(srcEvent, tgtEvent, insertAfter);
                        break;
                    case ForeshadowingItemViewModel srcFsh when targetItem is ForeshadowingItemViewModel tgtFsh:
                        vm.ReorderBibleForeshadowing(srcFsh, tgtFsh, insertAfter);
                        break;
                }
            }
            else if (vm.CanAcceptCrossNovelBibleDrop(payload, targetKind))
            {
                var targetIndex = ResolveItemIndex(vm, targetItem);
                int? insertIndex = targetIndex >= 0 ? targetIndex + (insertAfter ? 1 : 0) : null;
                vm.CopyStoryBibleCardFromPayload(payload, targetKind, insertIndex);
            }

            e.Handled = true;
        }
        finally
        {
            ClearActiveDropIndicator();
            ClearCopyTargetHighlight();
        }
    }

    private void BibleListContainer_DragOver(object sender, DragEventArgs e)
    {
        if (sender is not Border border ||
            !TryParseContainerKind(border, out var targetKind) ||
            DataContext is not MainViewModel vm ||
            !TryExtractDragPayload(e, out var payload))
        {
            ClearCopyTargetHighlight();
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        if (vm.CanAcceptCrossNovelBibleDrop(payload, targetKind))
        {
            ClearActiveDropIndicator();
            SetCopyTargetHighlight(border);
            e.Effects = DragDropEffects.Copy;
        }
        else
        {
            ClearCopyTargetHighlight();
            e.Effects = DragDropEffects.None;
        }

        e.Handled = true;
    }

    private void BibleListContainer_DragLeave(object sender, DragEventArgs e)
    {
        if (sender is Border border && ReferenceEquals(_activeCopyHighlightBorder, border))
        {
            var pos = e.GetPosition(border);
            if (pos.X < 0 || pos.Y < 0 || pos.X > border.ActualWidth || pos.Y > border.ActualHeight)
            {
                ClearCopyTargetHighlight();
            }
        }
    }

    private void BibleListContainer_Drop(object sender, DragEventArgs e)
    {
        try
        {
            if (sender is not Border border ||
                !TryParseContainerKind(border, out var targetKind) ||
                DataContext is not MainViewModel vm ||
                !TryExtractDragPayload(e, out var payload))
            {
                return;
            }

            if (vm.CanAcceptCrossNovelBibleDrop(payload, targetKind))
            {
                vm.CopyStoryBibleCardFromPayload(payload, targetKind, insertIndex: null);
                e.Handled = true;
            }
        }
        finally
        {
            ClearActiveDropIndicator();
            ClearCopyTargetHighlight();
        }
    }

    private static bool TryExtractDragPayload(DragEventArgs e, out StoryBibleDragPayload payload)
    {
        payload = null!;
        if (!e.Data.GetDataPresent(BibleItemDragFormat) ||
            e.Data.GetData(BibleItemDragFormat) is not StoryBibleDragPayload extracted)
        {
            return false;
        }

        payload = extracted;
        return true;
    }

    private static bool TryParseContainerKind(Border border, out StoryBibleCardKind kind)
    {
        kind = default;
        return border.Tag is string tag && Enum.TryParse(tag, ignoreCase: false, out kind);
    }

    private static int ResolveItemIndex(MainViewModel vm, ReorderableBibleItemViewModel item) => item switch
    {
        CharacterItemViewModel c => vm.BibleCharacters.IndexOf(c),
        RelationshipItemViewModel r => vm.BibleRelationships.IndexOf(r),
        LoreItemViewModel l => vm.BibleLoreEntries.IndexOf(l),
        TimelineEventItemViewModel ev => vm.BibleTimelineEvents.IndexOf(ev),
        ForeshadowingItemViewModel f => vm.BibleForeshadowings.IndexOf(f),
        _ => -1
    };

    private static Border? FindAncestorCopyContainerBorder(DependencyObject? origin)
    {
        var current = VisualTreeHelper.GetParent(origin!);
        while (current is not null)
        {
            if (current is Border b && TryParseContainerKind(b, out _))
            {
                return b;
            }
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    private void SetCopyTargetHighlight(Border border)
    {
        if (ReferenceEquals(_activeCopyHighlightBorder, border))
        {
            return;
        }

        ClearCopyTargetHighlight();
        _activeCopyHighlightBorder = border;
        border.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
        border.BorderThickness = new Thickness(2);
    }

    private void ClearCopyTargetHighlight()
    {
        if (_activeCopyHighlightBorder is not null)
        {
            _activeCopyHighlightBorder.ClearValue(Border.BorderBrushProperty);
            _activeCopyHighlightBorder.ClearValue(Border.BorderThicknessProperty);
            _activeCopyHighlightBorder = null;
        }
    }

    private void ClearActiveDropIndicator()
    {
        _activeDropTarget?.ClearDropIndicators();
        _activeDropTarget = null;
    }

    private static bool IsInsideInteractiveControl(DependencyObject? origin, DependencyObject stopAt)
    {
        var current = origin;
        while (current is not null && !ReferenceEquals(current, stopAt))
        {
            if (current is TextBoxBase or ButtonBase or ComboBox or ScrollBar)
            {
                return true;
            }
            current = VisualTreeHelper.GetParent(current);
        }
        return false;
    }
}
