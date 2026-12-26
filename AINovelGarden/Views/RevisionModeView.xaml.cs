using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AINovelGarden.Infrastructure;
using AINovelGarden.Models;
using AINovelGarden.Services;
using AINovelGarden.ViewModels;

namespace AINovelGarden.Views;

public partial class RevisionModeView : UserControl
{
    private MainViewModel? _boundViewModel;
    private bool _isSyncingFromViewModel;
    private bool _isEditorImeComposing;
    private bool _pendingEditorSyncAfterIme;
    private bool _isInstructionImeComposing;
    private bool _isPaintDragging;
    private bool _paintDragUndoPushed;
    private int _lastPaintedLineIndex = -1;

    public RevisionModeView()
    {
        InitializeComponent();

        DataObject.AddPastingHandler(LeftManuscriptRichTextBox, OnLeftManuscriptPasting);

        TextCompositionManager.AddPreviewTextInputStartHandler(LeftManuscriptRichTextBox, OnEditorImeStart);
        TextCompositionManager.AddPreviewTextInputUpdateHandler(LeftManuscriptRichTextBox, OnEditorImeUpdate);
        TextCompositionManager.AddPreviewTextInputHandler(LeftManuscriptRichTextBox, OnEditorImeCommit);

        TextCompositionManager.AddPreviewTextInputStartHandler(RevisionInstructionTextBox, OnInstructionImeStart);
        TextCompositionManager.AddPreviewTextInputUpdateHandler(RevisionInstructionTextBox, OnInstructionImeUpdate);
        TextCompositionManager.AddPreviewTextInputHandler(RevisionInstructionTextBox, OnInstructionImeCommit);

        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ThemeService.EffectiveThemeChanged -= OnEffectiveThemeChanged;
        ThemeService.EffectiveThemeChanged += OnEffectiveThemeChanged;

        if (_boundViewModel is not null)
        {
            var savedHeight = _boundViewModel.Settings.PanelWidths.RevisionInstructionHeight;
            if (savedHeight is >= 120 and <= 340)
            {
                InstructionRow.Height = new GridLength(savedHeight.Value, GridUnitType.Pixel);
            }

            SyncRichTextBoxFromViewModel(fullReload: true);
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        ThemeService.EffectiveThemeChanged -= OnEffectiveThemeChanged;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_boundViewModel is not null)
        {
            _boundViewModel.RevisionDocumentViewSyncRequested -= OnRevisionDocumentViewSyncRequested;
        }

        _boundViewModel = DataContext as MainViewModel;
        if (_boundViewModel is not null)
        {
            _boundViewModel.RevisionDocumentViewSyncRequested += OnRevisionDocumentViewSyncRequested;
            if (IsLoaded)
            {
                SyncRichTextBoxFromViewModel(fullReload: true);
            }
        }
    }

    private void OnEffectiveThemeChanged(object? sender, bool isDark)
    {
        Dispatcher.BeginInvoke(() => RefreshParagraphLockVisualsOnly(forceReapply: true));
    }

    private void OnRevisionDocumentViewSyncRequested(object? sender, bool fullReload)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => SyncRichTextBoxFromViewModel(fullReload));
            return;
        }

        SyncRichTextBoxFromViewModel(fullReload);
    }

    private void SyncRichTextBoxFromViewModel(bool fullReload)
    {
        if (_boundViewModel is null) return;

        if (!fullReload && !_isEditorImeComposing)
        {
            RefreshParagraphLockVisualsOnly(forceReapply: false);
            return;
        }

        if (_isEditorImeComposing)
        {
            _pendingEditorSyncAfterIme = true;
            return;
        }

        var (savedLine, savedCol) = GetCurrentCaretLineAndColumn();

        _isSyncingFromViewModel = true;
        try
        {
            var doc = LeftManuscriptRichTextBox.Document;
            doc.Blocks.Clear();

            var paragraphs = _boundViewModel.CurrentRevisionParagraphs;
            if (paragraphs.Count == 0)
            {
                doc.Blocks.Add(CreateStyledParagraph(string.Empty, isLocked: false));
            }
            else
            {
                foreach (var p in paragraphs)
                {
                    doc.Blocks.Add(CreateStyledParagraph(p.Text, p.IsLocked));
                }
            }

            RestoreCaretPosition(savedLine, savedCol);
        }
        finally
        {
            _isSyncingFromViewModel = false;
        }
    }

    private void RefreshParagraphLockVisualsOnly(bool forceReapply)
    {
        if (_boundViewModel is null) return;

        var modelParagraphs = _boundViewModel.CurrentRevisionParagraphs;
        var blocks = LeftManuscriptRichTextBox.Document.Blocks.OfType<Paragraph>().ToList();
        if (blocks.Count != modelParagraphs.Count)
        {
            SyncRichTextBoxFromViewModel(fullReload: true);
            return;
        }

        var lockedBg = TryFindResource("RevisionLockedBgBrush") as Brush ?? Brushes.Transparent;
        var lockedAccent = TryFindResource("RevisionLockedAccentBrush") as Brush ?? Brushes.Transparent;
        var isDark = ThemeService.IsDarkActive;

        _isSyncingFromViewModel = true;
        try
        {
            for (var i = 0; i < blocks.Count; i++)
            {
                var para = blocks[i];
                var shouldLock = modelParagraphs[i].IsLocked;
                var stateKey = (shouldLock, isDark);

                if (!forceReapply && para.Tag is ValueTuple<bool, bool> existing && existing == stateKey)
                {
                    continue;
                }

                ApplyParagraphLockAppearance(para, shouldLock, lockedBg, lockedAccent, isDark);
            }
        }
        finally
        {
            _isSyncingFromViewModel = false;
        }
    }

    private Paragraph CreateStyledParagraph(string text, bool isLocked)
    {
        var lockedBg = TryFindResource("RevisionLockedBgBrush") as Brush ?? Brushes.Transparent;
        var lockedAccent = TryFindResource("RevisionLockedAccentBrush") as Brush ?? Brushes.Transparent;
        var isDark = ThemeService.IsDarkActive;

        var para = new Paragraph
        {
            Margin = new Thickness(0, 1, 0, 1),
            Padding = new Thickness(8, 2, 6, 2),
            BorderThickness = new Thickness(3, 0, 0, 0)
        };

        if (!string.IsNullOrEmpty(text))
        {
            para.Inlines.Add(new Run(text));
        }

        ApplyParagraphLockAppearance(para, isLocked, lockedBg, lockedAccent, isDark);
        return para;
    }

    private static void ApplyParagraphLockAppearance(
        Paragraph para,
        bool isLocked,
        Brush lockedBg,
        Brush lockedAccent,
        bool isDark)
    {
        para.Background = isLocked ? lockedBg : Brushes.Transparent;
        para.BorderBrush = isLocked ? lockedAccent : Brushes.Transparent;
        para.Tag = (isLocked, isDark);
    }

    private void LeftManuscriptRichTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isSyncingFromViewModel || _boundViewModel is null)
        {
            return;
        }

        if (_isEditorImeComposing)
        {
            _pendingEditorSyncAfterIme = true;
            return;
        }

        FlushEditorTextToViewModel();
    }

    private void FlushEditorTextToViewModel()
    {
        if (_boundViewModel is null || _isSyncingFromViewModel) return;

        var (extractedText, hadInlineLineBreaks) = ExtractPlainTextFromDocument(LeftManuscriptRichTextBox.Document);
        var (caretLine, _) = GetCurrentCaretLineAndColumn();

        _boundViewModel.OnRevisionEditorUserTextChanged(extractedText, caretLine);
        UpdateSelectionRangeToViewModel();

        // If any Shift+Enter LineBreak snuck in, normalize cleanly so 1 Paragraph == 1 logical line
        if (hadInlineLineBreaks)
        {
            SyncRichTextBoxFromViewModel(fullReload: true);
        }
    }

    internal static (string PlainText, bool HadInlineLineBreaks) ExtractPlainTextFromDocument(FlowDocument doc)
    {
        var lines = new List<string>();
        var hadLineBreaks = false;

        foreach (var block in doc.Blocks)
        {
            if (block is Paragraph para)
            {
                var sb = new StringBuilder();
                foreach (var inline in para.Inlines)
                {
                    AppendInlineText(inline, sb, lines, ref hadLineBreaks);
                }
                lines.Add(sb.ToString());
            }
            else
            {
                var raw = new TextRange(block.ContentStart, block.ContentEnd).Text;
                foreach (var seg in ParagraphLockDocument.NormalizeLineEndings(raw).Split('\n'))
                {
                    lines.Add(seg);
                }
            }
        }

        if (lines.Count == 0)
        {
            return (string.Empty, false);
        }

        return (string.Join("\n", lines), hadLineBreaks);
    }

    private static void AppendInlineText(Inline inline, StringBuilder currentLine, List<string> lines, ref bool hadLineBreaks)
    {
        switch (inline)
        {
            case Run run:
                var text = ParagraphLockDocument.NormalizeLineEndings(run.Text);
                if (text.Contains('\n', StringComparison.Ordinal))
                {
                    hadLineBreaks = true;
                    var parts = text.Split('\n');
                    currentLine.Append(parts[0]);
                    for (var i = 1; i < parts.Length; i++)
                    {
                        lines.Add(currentLine.ToString());
                        currentLine.Clear();
                        currentLine.Append(parts[i]);
                    }
                }
                else
                {
                    currentLine.Append(text);
                }
                break;
            case LineBreak:
                hadLineBreaks = true;
                lines.Add(currentLine.ToString());
                currentLine.Clear();
                break;
            case Span span:
                foreach (var child in span.Inlines)
                {
                    AppendInlineText(child, currentLine, lines, ref hadLineBreaks);
                }
                break;
            default:
                var rangeText = new TextRange(inline.ContentStart, inline.ContentEnd).Text;
                currentLine.Append(rangeText);
                break;
        }
    }

    private void LeftManuscriptRichTextBox_SelectionChanged(object sender, RoutedEventArgs e)
    {
        if (_isSyncingFromViewModel || _boundViewModel is null) return;
        UpdateSelectionRangeToViewModel();
    }

    private void UpdateSelectionRangeToViewModel()
    {
        if (_boundViewModel is null) return;
        var (startLine, endLine) = GetSelectedParagraphLineRange();
        _boundViewModel.UpdateRevisionSelectionLineRange(startLine, endLine);
    }

    private (int StartLine, int EndLine) GetSelectedParagraphLineRange()
    {
        var blocks = LeftManuscriptRichTextBox.Document.Blocks.OfType<Paragraph>().ToList();
        if (blocks.Count == 0) return (0, 0);

        var startPara = LeftManuscriptRichTextBox.Selection.Start.Paragraph;
        var endPara = LeftManuscriptRichTextBox.Selection.End.Paragraph;

        var startIdx = startPara is not null ? blocks.IndexOf(startPara) : 0;
        var endIdx = endPara is not null ? blocks.IndexOf(endPara) : startIdx;

        if (startIdx < 0) startIdx = 0;
        if (endIdx < 0) endIdx = startIdx;
        return (Math.Min(startIdx, endIdx), Math.Max(startIdx, endIdx));
    }

    private (int Line, int Column) GetCurrentCaretLineAndColumn()
    {
        var blocks = LeftManuscriptRichTextBox.Document.Blocks.OfType<Paragraph>().ToList();
        if (blocks.Count == 0) return (0, 0);

        var caret = LeftManuscriptRichTextBox.CaretPosition;
        var para = caret.Paragraph;
        var lineIdx = para is not null ? blocks.IndexOf(para) : 0;
        if (lineIdx < 0 || para is null) return (0, 0);

        var col = new TextRange(para.ContentStart, caret).Text.Length;
        return (lineIdx, col);
    }

    private void RestoreCaretPosition(int lineIndex, int column)
    {
        var blocks = LeftManuscriptRichTextBox.Document.Blocks.OfType<Paragraph>().ToList();
        if (blocks.Count == 0) return;

        var clampedLine = Math.Clamp(lineIndex, 0, blocks.Count - 1);
        var para = blocks[clampedLine];
        var targetPos = para.ContentStart;
        var remaining = Math.Max(0, column);

        foreach (var inline in para.Inlines)
        {
            if (inline is Run run)
            {
                var len = run.Text.Length;
                if (remaining <= len)
                {
                    targetPos = run.ContentStart.GetPositionAtOffset(remaining) ?? para.ContentEnd;
                    remaining = 0;
                    break;
                }
                remaining -= len;
                targetPos = run.ContentEnd;
            }
        }

        if (remaining > 0)
        {
            targetPos = para.ContentEnd;
        }

        LeftManuscriptRichTextBox.CaretPosition = targetPos;
    }

    private void OnLeftManuscriptPasting(object sender, DataObjectPastingEventArgs e)
    {
        // Strip all rich formatting; accept Unicode plain text only so Paste never injects fonts/colors/HTML
        if (e.DataObject.GetDataPresent(DataFormats.UnicodeText))
        {
            var plain = e.DataObject.GetData(DataFormats.UnicodeText) as string ?? string.Empty;
            var cleanObj = new DataObject();
            cleanObj.SetData(DataFormats.UnicodeText, plain);
            e.DataObject = cleanObj;
        }
        else if (e.DataObject.GetDataPresent(DataFormats.Text))
        {
            var plain = e.DataObject.GetData(DataFormats.Text) as string ?? string.Empty;
            var cleanObj = new DataObject();
            cleanObj.SetData(DataFormats.UnicodeText, plain);
            e.DataObject = cleanObj;
        }
        else
        {
            e.CancelCommand();
        }
    }

    private void LeftManuscriptRichTextBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_boundViewModel is null || _isEditorImeComposing || e.Key == Key.ImeProcessed)
        {
            return;
        }

        var mods = Keyboard.Modifiers;

        if (e.Key == Key.Escape && _boundViewModel.IsRevisionPointerPaintMode)
        {
            _boundViewModel.ExitRevisionPointerModeCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.L && mods == ModifierKeys.Control)
        {
            UpdateSelectionRangeToViewModel();
            if (_boundViewModel.LockSelectedParagraphsCommand.CanExecute(null))
            {
                _boundViewModel.LockSelectedParagraphsCommand.Execute(null);
            }
            e.Handled = true;
            return;
        }

        if (e.Key == Key.L && mods == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            UpdateSelectionRangeToViewModel();
            if (_boundViewModel.UnlockSelectedParagraphsCommand.CanExecute(null))
            {
                _boundViewModel.UnlockSelectedParagraphsCommand.Execute(null);
            }
            e.Handled = true;
            return;
        }

        if (e.Key == Key.K && mods == ModifierKeys.Control)
        {
            UpdateSelectionRangeToViewModel();
            if (_boundViewModel.ToggleSelectedParagraphsLockCommand.CanExecute(null))
            {
                _boundViewModel.ToggleSelectedParagraphsLockCommand.Execute(null);
            }
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Z && mods == ModifierKeys.Control)
        {
            if (_boundViewModel.RevisionUndoCommand.CanExecute(null))
            {
                _boundViewModel.RevisionUndoCommand.Execute(null);
            }
            e.Handled = true;
            return;
        }

        if ((e.Key == Key.Y && mods == ModifierKeys.Control) ||
            (e.Key == Key.Z && mods == (ModifierKeys.Control | ModifierKeys.Shift)))
        {
            if (_boundViewModel.RevisionRedoCommand.CanExecute(null))
            {
                _boundViewModel.RevisionRedoCommand.Execute(null);
            }
            e.Handled = true;
            return;
        }

        // Convert Shift+Enter to normal Paragraph break so 1 Paragraph == 1 logical line
        if (e.Key is Key.Enter or Key.Return && mods == ModifierKeys.Shift && !_boundViewModel.IsRevisionLeftEditorReadOnly)
        {
            EditingCommands.EnterParagraphBreak.Execute(null, LeftManuscriptRichTextBox);
            e.Handled = true;
        }
    }

    private void RevisionModeView_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _boundViewModel?.IsRevisionPointerPaintMode == true)
        {
            _boundViewModel.ExitRevisionPointerModeCommand.Execute(null);
            LeftManuscriptRichTextBox.Focus();
            e.Handled = true;
        }
    }

    private void LeftManuscriptRichTextBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_boundViewModel is null || !_boundViewModel.IsRevisionPointerPaintMode)
        {
            return;
        }

        if (IsInsideScrollBar(e.OriginalSource as DependencyObject))
        {
            return;
        }

        var pos = e.GetPosition(LeftManuscriptRichTextBox);
        var lineIdx = ResolveParagraphIndexAtPoint(pos);
        if (lineIdx >= 0)
        {
            var changed = _boundViewModel.ApplyRevisionPointerActionToLine(lineIdx, pushUndoCheckpoint: true);
            _isPaintDragging = true;
            _paintDragUndoPushed = changed;
            _lastPaintedLineIndex = lineIdx;
        }
        else
        {
            _isPaintDragging = false;
            _paintDragUndoPushed = false;
            _lastPaintedLineIndex = -1;
        }

        LeftManuscriptRichTextBox.Focus();
        e.Handled = true;
    }

    private void LeftManuscriptRichTextBox_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isPaintDragging || _boundViewModel is null || !_boundViewModel.IsRevisionPointerPaintMode)
        {
            return;
        }

        if (e.LeftButton != MouseButtonState.Pressed)
        {
            ResetPaintDragState();
            return;
        }

        var pos = e.GetPosition(LeftManuscriptRichTextBox);
        var lineIdx = ResolveParagraphIndexAtPoint(pos);
        if (lineIdx >= 0 && lineIdx != _lastPaintedLineIndex)
        {
            var changed = _boundViewModel.ApplyRevisionPointerActionToLine(lineIdx, pushUndoCheckpoint: !_paintDragUndoPushed);
            if (changed)
            {
                _paintDragUndoPushed = true;
            }
            _lastPaintedLineIndex = lineIdx;
        }
    }

    private void LeftManuscriptRichTextBox_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        ResetPaintDragState();
    }

    private void LeftManuscriptRichTextBox_LostMouseCapture(object sender, MouseEventArgs e)
    {
        ResetPaintDragState();
    }

    private void ResetPaintDragState()
    {
        _isPaintDragging = false;
        _paintDragUndoPushed = false;
        _lastPaintedLineIndex = -1;
    }

    private int ResolveParagraphIndexAtPoint(Point point)
    {
        var pointer = LeftManuscriptRichTextBox.GetPositionFromPoint(point, snapToText: true);
        var para = pointer?.Paragraph;
        if (para is null) return -1;

        var blocks = LeftManuscriptRichTextBox.Document.Blocks.OfType<Paragraph>().ToList();
        var idx = blocks.IndexOf(para);
        if (idx < 0) return -1;

        // Guard against clicking empty whitespace far below the last paragraph
        var startRect = para.ContentStart.GetCharacterRect(LogicalDirection.Forward);
        var endRect = para.ContentEnd.GetCharacterRect(LogicalDirection.Backward);
        if (!startRect.IsEmpty && !endRect.IsEmpty)
        {
            var top = Math.Min(startRect.Top, endRect.Top) - 6;
            var bottom = Math.Max(startRect.Bottom, endRect.Bottom) + 6;
            if (point.Y < top || point.Y > bottom)
            {
                return -1;
            }
        }

        return idx;
    }

    private static bool IsInsideScrollBar(DependencyObject? source)
    {
        var current = source;
        while (current is not null)
        {
            if (current is ScrollBar)
            {
                return true;
            }

            current = current is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }
        return false;
    }

    private void LeftManuscriptRichTextBox_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control && _boundViewModel is not null)
        {
            var delta = ConsultationInputHelper.ComputeZoomStep(e.Delta);
            _boundViewModel.AdjustEditorFontSize(delta);
            e.Handled = true;
        }
    }

    private void RightPreviewScrollViewer_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control && _boundViewModel is not null)
        {
            var delta = ConsultationInputHelper.ComputeZoomStep(e.Delta);
            _boundViewModel.AdjustEditorFontSize(delta);
            e.Handled = true;
        }
    }

    private void ContextLockParagraph_Click(object sender, RoutedEventArgs e)
    {
        UpdateSelectionRangeToViewModel();
        if (_boundViewModel?.LockSelectedParagraphsCommand.CanExecute(null) == true)
        {
            _boundViewModel.LockSelectedParagraphsCommand.Execute(null);
        }
    }

    private void ContextUnlockParagraph_Click(object sender, RoutedEventArgs e)
    {
        UpdateSelectionRangeToViewModel();
        if (_boundViewModel?.UnlockSelectedParagraphsCommand.CanExecute(null) == true)
        {
            _boundViewModel.UnlockSelectedParagraphsCommand.Execute(null);
        }
    }

    private void ContextInsertGap_Click(object sender, RoutedEventArgs e)
    {
        UpdateSelectionRangeToViewModel();
        if (_boundViewModel?.InsertRevisionGapCommand.CanExecute(null) == true)
        {
            _boundViewModel.InsertRevisionGapCommand.Execute(null);
        }
    }

    private void OnEditorImeStart(object sender, TextCompositionEventArgs e)
    {
        _isEditorImeComposing = true;
    }

    private void OnEditorImeUpdate(object sender, TextCompositionEventArgs e)
    {
        _isEditorImeComposing = !string.IsNullOrEmpty(e.TextComposition?.CompositionText);
    }

    private void OnEditorImeCommit(object sender, TextCompositionEventArgs e)
    {
        _isEditorImeComposing = false;
        if (_pendingEditorSyncAfterIme)
        {
            _pendingEditorSyncAfterIme = false;
            Dispatcher.BeginInvoke(FlushEditorTextToViewModel, DispatcherPriority.Input);
        }
    }

    private void OnInstructionImeStart(object sender, TextCompositionEventArgs e)
    {
        _isInstructionImeComposing = true;
    }

    private void OnInstructionImeUpdate(object sender, TextCompositionEventArgs e)
    {
        _isInstructionImeComposing = !string.IsNullOrEmpty(e.TextComposition?.CompositionText);
    }

    private void OnInstructionImeCommit(object sender, TextCompositionEventArgs e)
    {
        _isInstructionImeComposing = false;
    }

    private void RevisionInstructionTextBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_boundViewModel is null) return;

        if (ConsultationInputHelper.ShouldSendOnPreviewKeyDown(
                e.Key,
                Keyboard.Modifiers,
                _isInstructionImeComposing,
                _boundViewModel.IsBusy,
                RevisionInstructionTextBox.Text,
                allowEmptyInput: true))
        {
            if (_boundViewModel.GenerateRevisionProposalCommand.CanExecute(null))
            {
                _boundViewModel.GenerateRevisionProposalCommand.Execute(null);
            }
            e.Handled = true;
        }
    }

    private void InstructionSplitter_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (_boundViewModel is null) return;
        var h = InstructionRow.ActualHeight;
        if (h is >= 120 and <= 340)
        {
            _boundViewModel.Settings.PanelWidths.RevisionInstructionHeight = Math.Round(h, 1);
            _boundViewModel.Repository.SaveSettings(_boundViewModel.Settings);
        }
    }
}
