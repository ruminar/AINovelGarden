using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AINovelGarden.Infrastructure;
using AINovelGarden.ViewModels;

namespace AINovelGarden.Views;

public partial class WritingStudioView : UserControl
{
    private bool _isImeComposing;

    public WritingStudioView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;

        // Track Japanese IME composition state reliably on the consultation input box
        TextCompositionManager.AddPreviewTextInputStartHandler(ConsultationInputBox, OnImeCompositionStart);
        TextCompositionManager.AddPreviewTextInputUpdateHandler(ConsultationInputBox, OnImeCompositionUpdate);
        TextCompositionManager.AddPreviewTextInputHandler(ConsultationInputBox, OnImeCompositionEnd);
        ConsultationInputBox.LostKeyboardFocus += (_, _) => _isImeComposing = false;
    }

    private void OnImeCompositionStart(object sender, TextCompositionEventArgs e) => _isImeComposing = true;

    private void OnImeCompositionUpdate(object sender, TextCompositionEventArgs e)
    {
        _isImeComposing = !string.IsNullOrEmpty(e.TextComposition?.CompositionText);
    }

    private void OnImeCompositionEnd(object sender, TextCompositionEventArgs e) => _isImeComposing = false;

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is MainViewModel oldVm)
        {
            oldVm.InsertTextAtCaretRequested -= OnInsertTextAtCaretRequested;
        }
        if (e.NewValue is MainViewModel newVm)
        {
            newVm.InsertTextAtCaretRequested += OnInsertTextAtCaretRequested;
        }
    }

    private void OnInsertTextAtCaretRequested(object? sender, string textToInsert)
    {
        if (BodyEditorTextBox is null) return;
        var caret = BodyEditorTextBox.CaretIndex;
        var current = BodyEditorTextBox.Text ?? string.Empty;
        BodyEditorTextBox.Text = current.Insert(caret, textToInsert);
        BodyEditorTextBox.CaretIndex = caret + textToInsert.Length;
        BodyEditorTextBox.Focus();
    }

    private void BodyEditorTextBox_SelectionChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm && sender is TextBox tb)
        {
            vm.EditorSelectionStart = tb.SelectionStart;
            vm.EditorSelectionLength = tb.SelectionLength;
            vm.EditorSelectedText = tb.SelectedText;
        }
    }

    private void BodyEditorTextBox_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control && DataContext is MainViewModel vm)
        {
            var step = ConsultationInputHelper.ComputeZoomStep(e.Delta);
            if (step != 0)
            {
                vm.AdjustEditorFontSize(step);
                e.Handled = true;
            }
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

    private void ConsultationInputBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        if (e.Key == Key.Escape)
        {
            _isImeComposing = false;
            return;
        }

        // Prevent accidental send while IME is active/composing, and prevent duplicate sends while waiting for AI
        var shouldSend = ConsultationInputHelper.ShouldSendOnPreviewKeyDown(
            e.Key,
            Keyboard.Modifiers,
            _isImeComposing,
            vm.IsBusy || vm.IsSendingConsultation,
            ConsultationInputBox.Text);

        if (shouldSend)
        {
            e.Handled = true;
            if (vm.SendConsultationCommand.CanExecute(null))
            {
                vm.SendConsultationCommand.Execute(null);
            }
        }
        else if (e.Key is Key.Return or Key.Enter && Keyboard.Modifiers == ModifierKeys.Control && !_isImeComposing)
        {
            // Swallow Ctrl+Enter even when empty or busy so it doesn't insert an unwanted newline
            e.Handled = true;
        }
    }
}
