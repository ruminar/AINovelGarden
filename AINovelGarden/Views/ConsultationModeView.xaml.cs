using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using AINovelGarden.Infrastructure;
using AINovelGarden.ViewModels;

namespace AINovelGarden.Views;

public partial class ConsultationModeView : UserControl
{
    private const double DefaultProposalsHeight = 240.0;
    private const double MinProposalsHeight = 110.0;
    private const double SplitterRowHeight = 10.0;

    private bool _isImeComposing;
    private MainViewModel? _boundVm;

    public ConsultationModeView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        SizeChanged += (_, _) => ClampProposalsRowHeight();

        TextCompositionManager.AddPreviewTextInputStartHandler(ConceptChatInputBox, (_, _) => _isImeComposing = true);
        TextCompositionManager.AddPreviewTextInputUpdateHandler(ConceptChatInputBox, (_, e) =>
            _isImeComposing = !string.IsNullOrEmpty(e.TextComposition?.CompositionText));
        TextCompositionManager.AddPreviewTextInputHandler(ConceptChatInputBox, (_, _) => _isImeComposing = false);
        ConceptChatInputBox.LostKeyboardFocus += (_, _) => _isImeComposing = false;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_boundVm is not null)
        {
            _boundVm.ConceptConsultationTurns.CollectionChanged -= OnTurnsCollectionChanged;
            _boundVm.PropertyChanged -= OnViewModelPropertyChanged;
        }
        _boundVm = e.NewValue as MainViewModel;
        if (_boundVm is not null)
        {
            _boundVm.ConceptConsultationTurns.CollectionChanged += OnTurnsCollectionChanged;
            _boundVm.PropertyChanged += OnViewModelPropertyChanged;
            ApplyProposalsRowLayout();
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.HasPendingConceptProposals))
        {
            ApplyProposalsRowLayout();
        }
    }

    private void ApplyProposalsRowLayout()
    {
        if (_boundVm is null || !_boundVm.HasPendingConceptProposals)
        {
            ProposalSplitterRow.Height = new GridLength(0);
            ProposalPanelRow.MinHeight = 0;
            ProposalPanelRow.MaxHeight = double.PositiveInfinity;
            ProposalPanelRow.Height = new GridLength(0);
            return;
        }

        var preferred = _boundVm.Settings.PanelWidths.ConsultationProposalsHeight;
        var targetHeight = preferred is double h && double.IsFinite(h) && h > 0
            ? Math.Max(MinProposalsHeight, h)
            : DefaultProposalsHeight;

        ProposalSplitterRow.Height = new GridLength(SplitterRowHeight);
        ProposalPanelRow.MinHeight = MinProposalsHeight;
        ProposalPanelRow.Height = new GridLength(targetHeight);
        ClampProposalsRowHeight();
    }

    private void ClampProposalsRowHeight()
    {
        if (_boundVm is null || !_boundVm.HasPendingConceptProposals) return;
        if (RightConceptProposalGrid.ActualHeight <= 0) return;

        var maxAllowed = Math.Max(MinProposalsHeight, RightConceptProposalGrid.ActualHeight - 180.0 - SplitterRowHeight);
        ProposalPanelRow.MaxHeight = maxAllowed;
        if (ProposalPanelRow.Height.IsAbsolute && ProposalPanelRow.Height.Value > maxAllowed)
        {
            ProposalPanelRow.Height = new GridLength(maxAllowed);
        }
    }

    private void ProposalGridSplitter_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (!e.Canceled && e.VerticalChange != 0)
        {
            SaveProposalsHeight();
        }
    }

    private void ProposalGridSplitter_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Up or Key.Down)
        {
            Dispatcher.BeginInvoke(SaveProposalsHeight);
        }
    }

    private void SaveProposalsHeight()
    {
        if (_boundVm is null || !_boundVm.HasPendingConceptProposals) return;
        if (ProposalPanelRow.Height.IsAbsolute && ProposalPanelRow.Height.Value >= MinProposalsHeight)
        {
            _boundVm.Settings.PanelWidths.ConsultationProposalsHeight = Math.Round(ProposalPanelRow.Height.Value, 1);
        }
    }

    private void OnTurnsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Add)
        {
            Dispatcher.BeginInvoke(() => ConceptChatScrollViewer.ScrollToEnd());
        }
    }

    private void ConsultationArea_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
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

    private void ConceptChatInputBox_PreviewKeyDown(object sender, KeyEventArgs e)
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
                vm.IsBusy || vm.IsConsultationModeBusy,
                ConceptChatInputBox.Text))
        {
            e.Handled = true;
            if (vm.SendConceptConsultationCommand.CanExecute(null))
            {
                vm.SendConceptConsultationCommand.Execute(null);
            }
        }
    }
}
