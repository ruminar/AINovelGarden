using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using AINovelGarden.Infrastructure;
using AINovelGarden.Services;
using AINovelGarden.ViewModels;

namespace AINovelGarden.Views;

public partial class IllustrationsView : UserControl
{
    private const string DragDataFormat = "AINovelGarden.IllustrationPlacementSlotId";

    private MainViewModel? _boundViewModel;
    private Point _dragStartPoint;
    private string? _dragCandidateSlotId;
    private int _pendingDropInsertIndex = -1;

    public IllustrationsView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Unloaded += OnUnloaded;
    }

    private void IllustrationsView_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.IsRepeat ||
            e.Key != Key.V ||
            (Keyboard.Modifiers & ModifierKeys.Control) != ModifierKeys.Control ||
            (Keyboard.Modifiers & (ModifierKeys.Alt | ModifierKeys.Shift)) != 0)
        {
            return;
        }

        if (DataContext is not MainViewModel vm ||
            vm.SelectedEpisode is null ||
            vm.SelectedIllustration is null ||
            vm.IsSelectedNovelLockedByBatch)
        {
            return;
        }

        var isTextInput = Keyboard.FocusedElement is TextBoxBase;
        if (ClipboardImageService.HasPasteableImage(ignoreIfTextPresent: isTextInput))
        {
            vm.PasteIllustrationImageFromClipboard();
            e.Handled = true;
        }
    }

    private void IllustrationPreview_DragOver(object sender, DragEventArgs e)
    {
        if (DataContext is MainViewModel vm &&
            vm.SelectedEpisode is not null &&
            vm.SelectedIllustration is not null &&
            !vm.IsSelectedNovelLockedByBatch &&
            e.Data.GetDataPresent(DataFormats.FileDrop) &&
            e.Data.GetData(DataFormats.FileDrop) is string[] files &&
            files.Any(ClipboardImageService.IsSupportedImageFile))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
    }

    private void IllustrationPreview_Drop(object sender, DragEventArgs e)
    {
        if (DataContext is MainViewModel vm &&
            vm.SelectedEpisode is not null &&
            vm.SelectedIllustration is not null &&
            !vm.IsSelectedNovelLockedByBatch &&
            e.Data.GetDataPresent(DataFormats.FileDrop) &&
            e.Data.GetData(DataFormats.FileDrop) is string[] files)
        {
            if (vm.ImportDroppedImageFileToSelectedIllustration(files))
            {
                e.Handled = true;
            }
        }
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_boundViewModel is not null)
        {
            _boundViewModel.ScrollIllustrationPlacementToSlotRequested -= OnScrollToSlotRequested;
        }

        _boundViewModel = DataContext as MainViewModel;
        if (_boundViewModel is not null)
        {
            _boundViewModel.ScrollIllustrationPlacementToSlotRequested += OnScrollToSlotRequested;
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_boundViewModel is not null)
        {
            _boundViewModel.ScrollIllustrationPlacementToSlotRequested -= OnScrollToSlotRequested;
        }
    }

    private void OnScrollToSlotRequested(object? sender, string slotId)
    {
        if (string.IsNullOrWhiteSpace(slotId) || _boundViewModel is null) return;

        Dispatcher.BeginInvoke(() =>
        {
            var item = _boundViewModel.IllustrationPlacementItems.FirstOrDefault(
                i => i.IsIllustration && string.Equals(i.SlotId, slotId, StringComparison.Ordinal));
            if (item is null) return;

            var container = PlacementItemsControl.ItemContainerGenerator.ContainerFromItem(item) as FrameworkElement;
            container?.BringIntoView();
        }, DispatcherPriority.Loaded);
    }

    private void PlacedIllustrationCard_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not IllustrationPlacementItemViewModel item)
        {
            return;
        }

        _dragStartPoint = e.GetPosition(this);
        _dragCandidateSlotId = item.SlotId;

        if (_boundViewModel?.SelectIllustrationBySlotIdCommand.CanExecute(item.SlotId) == true)
        {
            _boundViewModel.SelectIllustrationBySlotIdCommand.Execute(item.SlotId);
        }
    }

    private void PlacedIllustrationCard_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        TryStartIllustrationDrag(sender as DependencyObject, e);
    }

    private void UnplacedSlotCard_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.DataContext is not IllustrationSlotViewModel slotVm)
        {
            return;
        }

        _dragStartPoint = e.GetPosition(this);
        _dragCandidateSlotId = slotVm.Id;

        if (_boundViewModel is not null)
        {
            _boundViewModel.SelectedIllustration = slotVm;
        }
    }

    private void UnplacedSlotCard_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        TryStartIllustrationDrag(sender as DependencyObject, e);
    }

    private void TryStartIllustrationDrag(DependencyObject? source, MouseEventArgs e)
    {
        if (source is null || e.LeftButton != MouseButtonState.Pressed || string.IsNullOrWhiteSpace(_dragCandidateSlotId))
        {
            return;
        }

        if (_boundViewModel is null || _boundViewModel.IsSelectedNovelLockedByBatch)
        {
            return;
        }

        var currentPos = e.GetPosition(this);
        if (Math.Abs(currentPos.X - _dragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(currentPos.Y - _dragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        var slotId = _dragCandidateSlotId;
        _dragCandidateSlotId = null;

        try
        {
            var data = new DataObject(DragDataFormat, slotId);
            DragDrop.DoDragDrop(source, data, DragDropEffects.Move);
        }
        finally
        {
            _pendingDropInsertIndex = -1;
            _boundViewModel?.ClearIllustrationPlacementDropIndicators();
        }
    }

    private void PlacementItem_DragOver(object sender, DragEventArgs e)
    {
        if (_boundViewModel is null || !e.Data.GetDataPresent(DragDataFormat))
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        if (sender is FrameworkElement fe && fe.DataContext is IllustrationPlacementItemViewModel targetItem)
        {
            var relPos = e.GetPosition(fe);
            var insertBefore = relPos.Y < (fe.ActualHeight / 2.0);

            _boundViewModel.ClearIllustrationPlacementDropIndicators();
            if (insertBefore)
            {
                targetItem.IsDropBeforeTarget = true;
                _pendingDropInsertIndex = targetItem.VisualIndex;
            }
            else
            {
                targetItem.IsDropAfterTarget = true;
                _pendingDropInsertIndex = targetItem.VisualIndex + 1;
            }

            AutoScrollDuringDrag(e);
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
        }
    }

    private void PlacementItem_Drop(object sender, DragEventArgs e)
    {
        if (_boundViewModel is null || !e.Data.GetDataPresent(DragDataFormat))
        {
            return;
        }

        var slotId = e.Data.GetData(DragDataFormat) as string;
        var targetIndex = _pendingDropInsertIndex;
        if (targetIndex < 0 && sender is FrameworkElement fe && fe.DataContext is IllustrationPlacementItemViewModel targetItem)
        {
            var relPos = e.GetPosition(fe);
            targetIndex = relPos.Y < (fe.ActualHeight / 2.0)
                ? targetItem.VisualIndex
                : targetItem.VisualIndex + 1;
        }

        _boundViewModel.ClearIllustrationPlacementDropIndicators();
        _pendingDropInsertIndex = -1;

        if (!string.IsNullOrWhiteSpace(slotId) && targetIndex >= 0)
        {
            _boundViewModel.MoveOrInsertIllustrationAtVisualIndex(slotId, targetIndex);
        }

        e.Handled = true;
    }

    private void PlacementContainer_DragOver(object sender, DragEventArgs e)
    {
        if (_boundViewModel is null || !e.Data.GetDataPresent(DragDataFormat))
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        // Hovering empty area below the last item (or empty body) -> drop at the end
        _boundViewModel.ClearIllustrationPlacementDropIndicators();
        var items = _boundViewModel.IllustrationPlacementItems;
        if (items.Count > 0)
        {
            items[^1].IsDropAfterTarget = true;
            _pendingDropInsertIndex = items.Count;
        }
        else
        {
            _pendingDropInsertIndex = 0;
        }

        AutoScrollDuringDrag(e);
        e.Effects = DragDropEffects.Move;
        e.Handled = true;
    }

    private void PlacementContainer_DragLeave(object sender, DragEventArgs e)
    {
        if (_boundViewModel is null) return;
        var pos = e.GetPosition(PlacementScrollViewer);
        if (pos.X < 0 || pos.Y < 0 || pos.X > PlacementScrollViewer.ActualWidth || pos.Y > PlacementScrollViewer.ActualHeight)
        {
            _boundViewModel.ClearIllustrationPlacementDropIndicators();
            _pendingDropInsertIndex = -1;
        }
    }

    private void PlacementContainer_Drop(object sender, DragEventArgs e)
    {
        if (_boundViewModel is null || !e.Data.GetDataPresent(DragDataFormat))
        {
            return;
        }

        var slotId = e.Data.GetData(DragDataFormat) as string;
        var targetIndex = _pendingDropInsertIndex >= 0
            ? _pendingDropInsertIndex
            : _boundViewModel.IllustrationPlacementItems.Count;

        _boundViewModel.ClearIllustrationPlacementDropIndicators();
        _pendingDropInsertIndex = -1;

        if (!string.IsNullOrWhiteSpace(slotId))
        {
            _boundViewModel.MoveOrInsertIllustrationAtVisualIndex(slotId, targetIndex);
        }

        e.Handled = true;
    }

    private void AutoScrollDuringDrag(DragEventArgs e)
    {
        const double edgeThreshold = 36.0;
        const double scrollStep = 18.0;
        var pos = e.GetPosition(PlacementScrollViewer);
        if (pos.Y < edgeThreshold)
        {
            PlacementScrollViewer.ScrollToVerticalOffset(Math.Max(0, PlacementScrollViewer.VerticalOffset - scrollStep));
        }
        else if (pos.Y > PlacementScrollViewer.ActualHeight - edgeThreshold)
        {
            PlacementScrollViewer.ScrollToVerticalOffset(PlacementScrollViewer.VerticalOffset + scrollStep);
        }
    }

    private void PlacementScrollViewer_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control && _boundViewModel is not null)
        {
            var delta = ConsultationInputHelper.ComputeZoomStep(e.Delta);
            _boundViewModel.AdjustEditorFontSize(delta);
            e.Handled = true;
        }
    }
}
