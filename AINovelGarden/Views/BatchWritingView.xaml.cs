using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using AINovelGarden.ViewModels;

namespace AINovelGarden.Views;

public partial class BatchWritingView : UserControl
{
    private Point _dragStartPoint;
    private BatchPlanItemViewModel? _dragCandidate;
    private Point _queueDragStartPoint;
    private BatchQueueItemViewModel? _queueDragCandidate;

    public BatchWritingView()
    {
        InitializeComponent();
    }

    // --- Prepare Sub-Tab: Plan Row Drag & Drop ---

    private void PlanRow_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragCandidate = null;
        if (IsInsideInteractiveControl(e.OriginalSource as DependencyObject))
        {
            return;
        }

        if (sender is FrameworkElement { DataContext: BatchPlanItemViewModel item } && item.CanDragReorder)
        {
            _dragStartPoint = e.GetPosition(this);
            _dragCandidate = item;
        }
    }

    private void PlanRow_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _dragCandidate is null)
        {
            return;
        }

        var pos = e.GetPosition(this);
        if (Math.Abs(pos.X - _dragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(pos.Y - _dragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        var candidate = _dragCandidate;
        _dragCandidate = null;
        if (candidate.CanDragReorder)
        {
            DragDrop.DoDragDrop(this, new DataObject(typeof(BatchPlanItemViewModel), candidate), DragDropEffects.Move);
        }
    }

    private void PlanRow_DragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(typeof(BatchPlanItemViewModel)) ||
            e.Data.GetData(typeof(BatchPlanItemViewModel)) is not BatchPlanItemViewModel source ||
            sender is not FrameworkElement { DataContext: BatchPlanItemViewModel target } ||
            ReferenceEquals(source, target) ||
            !source.CanDragReorder ||
            !target.CanDragReorder)
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        e.Effects = DragDropEffects.Move;
        e.Handled = true;
    }

    private void PlanRow_DragLeave(object sender, DragEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: BatchPlanItemViewModel item })
        {
            item.IsDropInsertBefore = false;
            item.IsDropInsertAfter = false;
        }
    }

    private void PlanRow_Drop(object sender, DragEventArgs e)
    {
        if (DataContext is not MainViewModel vm ||
            !e.Data.GetDataPresent(typeof(BatchPlanItemViewModel)) ||
            e.Data.GetData(typeof(BatchPlanItemViewModel)) is not BatchPlanItemViewModel source ||
            sender is not FrameworkElement { DataContext: BatchPlanItemViewModel target } ||
            ReferenceEquals(source, target))
        {
            return;
        }

        var pos = e.GetPosition((IInputElement)sender);
        var height = sender is FrameworkElement fe && fe.ActualHeight > 0 ? fe.ActualHeight : 80.0;
        var insertAfter = pos.Y >= height * 0.5;
        vm.ReorderBatchPlanItem(source, target, insertAfter);
        e.Handled = true;
    }

    // --- Execute Sub-Tab: Queue Row Drag & Drop + Delete Key ---

    private void QueueList_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Delete &&
            DataContext is MainViewModel vm &&
            vm.SelectedBatchQueueItem is not null &&
            vm.CanModifyBatchQueue)
        {
            vm.RemoveBatchQueueItem(vm.SelectedBatchQueueItem);
            e.Handled = true;
        }
    }

    private void QueueRow_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _queueDragCandidate = null;
        if (IsInsideInteractiveControl(e.OriginalSource as DependencyObject))
        {
            return;
        }

        if (DataContext is MainViewModel vm &&
            vm.CanModifyBatchQueue &&
            sender is FrameworkElement { DataContext: BatchQueueItemViewModel item })
        {
            _queueDragStartPoint = e.GetPosition(this);
            _queueDragCandidate = item;
        }
    }

    private void QueueRow_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _queueDragCandidate is null)
        {
            return;
        }

        var pos = e.GetPosition(this);
        if (Math.Abs(pos.X - _queueDragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(pos.Y - _queueDragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        var candidate = _queueDragCandidate;
        _queueDragCandidate = null;
        DragDrop.DoDragDrop(this, new DataObject(typeof(BatchQueueItemViewModel), candidate), DragDropEffects.Move);
    }

    private void QueueRow_DragOver(object sender, DragEventArgs e)
    {
        if (DataContext is not MainViewModel vm ||
            !vm.CanModifyBatchQueue ||
            !e.Data.GetDataPresent(typeof(BatchQueueItemViewModel)) ||
            e.Data.GetData(typeof(BatchQueueItemViewModel)) is not BatchQueueItemViewModel source ||
            sender is not FrameworkElement { DataContext: BatchQueueItemViewModel target } ||
            ReferenceEquals(source, target))
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        e.Effects = DragDropEffects.Move;
        e.Handled = true;
    }

    private void QueueRow_DragLeave(object sender, DragEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: BatchQueueItemViewModel item })
        {
            item.IsDropInsertBefore = false;
            item.IsDropInsertAfter = false;
        }
    }

    private void QueueRow_Drop(object sender, DragEventArgs e)
    {
        if (DataContext is not MainViewModel vm ||
            !vm.CanModifyBatchQueue ||
            !e.Data.GetDataPresent(typeof(BatchQueueItemViewModel)) ||
            e.Data.GetData(typeof(BatchQueueItemViewModel)) is not BatchQueueItemViewModel source ||
            sender is not FrameworkElement { DataContext: BatchQueueItemViewModel target } ||
            ReferenceEquals(source, target))
        {
            return;
        }

        var fromIndex = vm.BatchQueueItems.IndexOf(source);
        var toIndex = vm.BatchQueueItems.IndexOf(target);
        if (fromIndex >= 0 && toIndex >= 0)
        {
            vm.MoveBatchQueueItem(fromIndex, toIndex);
        }
        e.Handled = true;
    }

    private static bool IsInsideInteractiveControl(DependencyObject? dep)
    {
        while (dep is not null)
        {
            if (dep is TextBoxBase or ButtonBase or ComboBox)
            {
                return true;
            }
            dep = dep is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(dep)
                : LogicalTreeHelper.GetParent(dep);
        }
        return false;
    }
}
