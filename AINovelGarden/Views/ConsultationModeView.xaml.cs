using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AINovelGarden.Infrastructure;
using AINovelGarden.ViewModels;

namespace AINovelGarden.Views;

public partial class ConsultationModeView : UserControl
{
    private bool _isImeComposing;
    private MainViewModel? _boundVm;

    public ConsultationModeView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;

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
        }
        _boundVm = e.NewValue as MainViewModel;
        if (_boundVm is not null)
        {
            _boundVm.ConceptConsultationTurns.CollectionChanged += OnTurnsCollectionChanged;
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
