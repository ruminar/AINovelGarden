using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using AINovelGarden.Infrastructure;
using AINovelGarden.Models;
using AINovelGarden.Services;

namespace AINovelGarden.Views;

public sealed class PlotBeatReorderRowViewModel : ObservableObject
{
    private int _index;
    private bool _isDropInsertBefore;
    private bool _isDropInsertAfter;

    public string BeatId { get; }
    public PlotArcStage ArcStage { get; }
    public string ArcStageLabel { get; }
    public string EpisodesText { get; }
    public string DisplayTitle { get; }
    public bool IsConfirmed { get; }

    public int Index
    {
        get => _index;
        set
        {
            if (SetProperty(ref _index, value))
            {
                OnPropertyChanged(nameof(SequenceText));
            }
        }
    }

    public string SequenceText => $"#{_index + 1}";

    public bool IsDropInsertBefore
    {
        get => _isDropInsertBefore;
        set => SetProperty(ref _isDropInsertBefore, value);
    }

    public bool IsDropInsertAfter
    {
        get => _isDropInsertAfter;
        set => SetProperty(ref _isDropInsertAfter, value);
    }

    public PlotBeatReorderRowViewModel(PlotBeat beat, int index)
    {
        var loc = LocalizationService.Instance;
        BeatId = beat.Id;
        ArcStage = beat.ArcStage;
        ArcStageLabel = loc.Get($"PlotGrowth.Arc.{beat.ArcStage}");
        EpisodesText = loc.Format("PlotGrowth.Reorder.EpisodesShort", beat.EstimatedEpisodes.ToString("0.#"));
        DisplayTitle = !string.IsNullOrWhiteSpace(beat.Title)
            ? beat.Title.Trim()
            : (!string.IsNullOrWhiteSpace(beat.Summary)
                ? beat.Summary.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? loc.Get("PlotGrowth.Default.NewBeatTitle")
                : loc.Get("PlotGrowth.Default.NewBeatTitle"));
        IsConfirmed = beat.IsConfirmed;
        _index = index;
    }
}

public partial class PlotBeatReorderWindow : Window
{
    private readonly ObservableCollection<PlotBeatReorderRowViewModel> _rows = [];
    private Point _dragStartPoint;
    private PlotBeatReorderRowViewModel? _dragCandidate;
    private PlotBeatReorderRowViewModel? _activeDropTarget;

    public List<string>? ReorderedBeatIds { get; private set; }

    public PlotBeatReorderWindow(IReadOnlyList<PlotBeat> beats)
    {
        InitializeComponent();
        for (var i = 0; i < beats.Count; i++)
        {
            _rows.Add(new PlotBeatReorderRowViewModel(beats[i], i));
        }
        BeatListBox.ItemsSource = _rows;
    }

    private void ReindexRows()
    {
        for (var i = 0; i < _rows.Count; i++)
        {
            _rows[i].Index = i;
        }
    }

    private void ClearDropIndicators()
    {
        if (_activeDropTarget is not null)
        {
            _activeDropTarget.IsDropInsertBefore = false;
            _activeDropTarget.IsDropInsertAfter = false;
            _activeDropTarget = null;
        }
    }

    private void Row_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragCandidate = sender is FrameworkElement { DataContext: PlotBeatReorderRowViewModel row } ? row : null;
        _dragStartPoint = e.GetPosition(this);
    }

    private void Row_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _dragCandidate is null) return;
        var pos = e.GetPosition(this);
        if (Math.Abs(pos.X - _dragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(pos.Y - _dragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        var source = _dragCandidate;
        _dragCandidate = null;
        try
        {
            DragDrop.DoDragDrop(this, new DataObject(typeof(PlotBeatReorderRowViewModel), source), DragDropEffects.Move);
        }
        finally
        {
            ClearDropIndicators();
        }
    }

    private void Row_DragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(typeof(PlotBeatReorderRowViewModel)) ||
            e.Data.GetData(typeof(PlotBeatReorderRowViewModel)) is not PlotBeatReorderRowViewModel source ||
            sender is not FrameworkElement { DataContext: PlotBeatReorderRowViewModel target } ||
            ReferenceEquals(source, target))
        {
            ClearDropIndicators();
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        var pos = e.GetPosition((IInputElement)sender);
        var height = sender is FrameworkElement fe && fe.ActualHeight > 0 ? fe.ActualHeight : 36.0;
        var insertAfter = pos.Y >= height * 0.5;

        if (!ReferenceEquals(_activeDropTarget, target))
        {
            ClearDropIndicators();
            _activeDropTarget = target;
        }
        target.IsDropInsertBefore = !insertAfter;
        target.IsDropInsertAfter = insertAfter;

        e.Effects = DragDropEffects.Move;
        e.Handled = true;
    }

    private void Row_DragLeave(object sender, DragEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: PlotBeatReorderRowViewModel row })
        {
            row.IsDropInsertBefore = false;
            row.IsDropInsertAfter = false;
        }
    }

    private void Row_Drop(object sender, DragEventArgs e)
    {
        ClearDropIndicators();
        if (!e.Data.GetDataPresent(typeof(PlotBeatReorderRowViewModel)) ||
            e.Data.GetData(typeof(PlotBeatReorderRowViewModel)) is not PlotBeatReorderRowViewModel source ||
            sender is not FrameworkElement { DataContext: PlotBeatReorderRowViewModel target } ||
            ReferenceEquals(source, target))
        {
            return;
        }

        var pos = e.GetPosition((IInputElement)sender);
        var height = sender is FrameworkElement fe && fe.ActualHeight > 0 ? fe.ActualHeight : 36.0;
        var insertAfter = pos.Y >= height * 0.5;

        var fromIdx = _rows.IndexOf(source);
        var toIdx = _rows.IndexOf(target);
        if (fromIdx < 0 || toIdx < 0) return;

        var destIdx = insertAfter ? toIdx + 1 : toIdx;
        if (fromIdx < destIdx) destIdx--;
        destIdx = Math.Clamp(destIdx, 0, _rows.Count - 1);
        if (fromIdx != destIdx)
        {
            _rows.Move(fromIdx, destIdx);
            ReindexRows();
        }
        e.Handled = true;
    }

    private void SortByArcStage_Click(object sender, RoutedEventArgs e)
    {
        var sorted = _rows.OrderBy(r => (int)r.ArcStage).ToList();
        _rows.Clear();
        foreach (var r in sorted) _rows.Add(r);
        ReindexRows();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        ReorderedBeatIds = _rows.Select(r => r.BeatId).ToList();
        DialogResult = true;
        Close();
    }
}
