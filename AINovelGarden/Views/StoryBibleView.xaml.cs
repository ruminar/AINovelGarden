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

    public StoryBibleView()
    {
        InitializeComponent();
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

        try
        {
            var data = new DataObject(BibleItemDragFormat, sourceItem);
            DragDrop.DoDragDrop(dragSourceElement, data, DragDropEffects.Move);
        }
        finally
        {
            ClearActiveDropIndicator();
        }
    }

    private void BibleItem_DragOver(object sender, DragEventArgs e)
    {
        if (!TryGetValidDragPair(sender, e, out var source, out var target, out var container))
        {
            ClearActiveDropIndicator();
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        e.Effects = DragDropEffects.Move;
        e.Handled = true;

        var pos = e.GetPosition(container);
        var insertAfter = pos.Y >= container.ActualHeight / 2.0;

        if (!ReferenceEquals(_activeDropTarget, target))
        {
            ClearActiveDropIndicator();
            _activeDropTarget = target;
        }

        target.IsDropInsertBefore = !insertAfter;
        target.IsDropInsertAfter = insertAfter;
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
            if (!TryGetValidDragPair(sender, e, out var source, out var target, out var container) ||
                DataContext is not MainViewModel vm)
            {
                return;
            }

            var pos = e.GetPosition(container);
            var insertAfter = pos.Y >= container.ActualHeight / 2.0;

            switch (source)
            {
                case CharacterItemViewModel srcChar when target is CharacterItemViewModel tgtChar:
                    vm.ReorderBibleCharacter(srcChar, tgtChar, insertAfter);
                    break;
                case RelationshipItemViewModel srcRel when target is RelationshipItemViewModel tgtRel:
                    vm.ReorderBibleRelationship(srcRel, tgtRel, insertAfter);
                    break;
                case LoreItemViewModel srcLore when target is LoreItemViewModel tgtLore:
                    vm.ReorderBibleLoreEntry(srcLore, tgtLore, insertAfter);
                    break;
                case TimelineEventItemViewModel srcEvent when target is TimelineEventItemViewModel tgtEvent:
                    vm.ReorderBibleTimelineEvent(srcEvent, tgtEvent, insertAfter);
                    break;
                case ForeshadowingItemViewModel srcFsh when target is ForeshadowingItemViewModel tgtFsh:
                    vm.ReorderBibleForeshadowing(srcFsh, tgtFsh, insertAfter);
                    break;
            }

            e.Handled = true;
        }
        finally
        {
            ClearActiveDropIndicator();
        }
    }

    private static bool TryGetValidDragPair(
        object sender,
        DragEventArgs e,
        out ReorderableBibleItemViewModel source,
        out ReorderableBibleItemViewModel target,
        out FrameworkElement container)
    {
        source = null!;
        target = null!;
        container = null!;

        if (sender is not FrameworkElement fe ||
            fe.DataContext is not ReorderableBibleItemViewModel targetItem ||
            !e.Data.GetDataPresent(BibleItemDragFormat) ||
            e.Data.GetData(BibleItemDragFormat) is not ReorderableBibleItemViewModel sourceItem)
        {
            return false;
        }

        if (ReferenceEquals(sourceItem, targetItem) || sourceItem.GetType() != targetItem.GetType())
        {
            return false;
        }

        source = sourceItem;
        target = targetItem;
        container = fe;
        return true;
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
