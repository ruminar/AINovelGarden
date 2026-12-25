using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using AINovelGarden.Infrastructure;
using AINovelGarden.ViewModels;

namespace AINovelGarden.Views;

public partial class PlotGrowthView : UserControl
{
    private const double MinChatHeight = 160.0;
    private bool _isImeComposing;
    private MainViewModel? _boundVm;

    public PlotGrowthView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;

        TextCompositionManager.AddPreviewTextInputStartHandler(PlotGrowthChatInputBox, (_, _) => _isImeComposing = true);
        TextCompositionManager.AddPreviewTextInputUpdateHandler(PlotGrowthChatInputBox, (_, e) =>
            _isImeComposing = !string.IsNullOrEmpty(e.TextComposition?.CompositionText));
        TextCompositionManager.AddPreviewTextInputHandler(PlotGrowthChatInputBox, (_, _) => _isImeComposing = false);
        PlotGrowthChatInputBox.LostKeyboardFocus += (_, _) => _isImeComposing = false;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_boundVm is not null)
        {
            _boundVm.PlotGrowthTurns.CollectionChanged -= OnTurnsChanged;
        }
        _boundVm = e.NewValue as MainViewModel;
        if (_boundVm is not null)
        {
            _boundVm.PlotGrowthTurns.CollectionChanged += OnTurnsChanged;
            var saved = _boundVm.Settings.PanelWidths.PlotGrowthChatHeight;
            if (saved is double h && double.IsFinite(h) && h >= MinChatHeight)
            {
                PlotChatRow.Height = new GridLength(h);
            }
        }
    }

    private void OnTurnsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Add)
        {
            Dispatcher.BeginInvoke(() => PlotGrowthChatScrollViewer.ScrollToEnd());
        }
    }

    private void PlotChatSplitter_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (!e.Canceled && e.VerticalChange != 0) SaveChatHeight();
    }

    private void PlotChatSplitter_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Up or Key.Down) Dispatcher.BeginInvoke(SaveChatHeight);
    }

    private void SaveChatHeight()
    {
        if (_boundVm is null) return;
        if (PlotChatRow.Height.IsAbsolute && PlotChatRow.Height.Value >= MinChatHeight)
        {
            _boundVm.Settings.PanelWidths.PlotGrowthChatHeight = Math.Round(PlotChatRow.Height.Value, 1);
        }
    }

    private void PlotGrowthArea_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control && DataContext is MainViewModel vm)
        {
            var step = ConsultationInputHelper.ComputeZoomStep(e.Delta);
            if (step != 0)
            {
                vm.AdjustConsultationFontSize(step);
                e.Handled = true;
            }
        }
    }

    private void PlotGrowthChatInputBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        if (e.Key == Key.Escape)
        {
            _isImeComposing = false;
            return;
        }

        if (ConsultationInputHelper.ShouldSendOnPreviewKeyDown(
                e.Key,
                Keyboard.Modifiers,
                _isImeComposing,
                vm.IsBusy || vm.IsPlotGrowthBusy,
                PlotGrowthChatInputBox.Text))
        {
            e.Handled = true;
            if (vm.SendPlotGrowthChatCommand.CanExecute(null))
            {
                vm.SendPlotGrowthChatCommand.Execute(null);
            }
        }
    }
}
