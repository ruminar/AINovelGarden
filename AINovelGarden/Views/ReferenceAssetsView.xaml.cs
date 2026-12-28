using System.Windows;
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

    private void AssetsGallery_DragOver(object sender, DragEventArgs e)
    {
        if (DataContext is MainViewModel vm &&
            !vm.IsBusy &&
            e.Data.GetDataPresent(DataFormats.FileDrop) &&
            e.Data.GetData(DataFormats.FileDrop) is string[] files &&
            files.Any(ClipboardImageService.IsSupportedImageFile))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
    }

    private void AssetsGallery_Drop(object sender, DragEventArgs e)
    {
        if (DataContext is MainViewModel vm &&
            !vm.IsBusy &&
            e.Data.GetDataPresent(DataFormats.FileDrop) &&
            e.Data.GetData(DataFormats.FileDrop) is string[] files)
        {
            if (vm.ImportDroppedImageFilesToReferenceAssets(files) > 0)
            {
                e.Handled = true;
            }
        }
    }

    private void DetailPreview_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2 &&
            DataContext is MainViewModel vm &&
            vm.SelectedReferenceAsset is not null)
        {
            vm.OpenReferenceAssetPreview(vm.SelectedReferenceAsset);
            e.Handled = true;
        }
    }
}
