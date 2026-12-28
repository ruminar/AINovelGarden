using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using AINovelGarden.Services;
using AINovelGarden.ViewModels;

namespace AINovelGarden.Views;

public partial class ReferenceAssetsView : UserControl
{
    public ReferenceAssetsView()
    {
        InitializeComponent();
    }

    private void ReferenceAssetsView_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.IsRepeat ||
            e.Key != Key.V ||
            (Keyboard.Modifiers & ModifierKeys.Control) != ModifierKeys.Control ||
            (Keyboard.Modifiers & (ModifierKeys.Alt | ModifierKeys.Shift)) != 0)
        {
            return;
        }

        if (DataContext is not MainViewModel vm || vm.IsBusy)
        {
            return;
        }

        var isTextInput = Keyboard.FocusedElement is TextBoxBase;
        if (ClipboardImageService.HasPasteableImage(ignoreIfTextPresent: isTextInput))
        {
            vm.PasteReferenceAssetsFromClipboard();
            e.Handled = true;
        }
    }
}
