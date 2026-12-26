using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using AINovelGarden.Services;

namespace AINovelGarden.Views;

public partial class EpisodeImagePickerWindow : Window
{
    private readonly string _imagesDirectory;
    private readonly Func<List<EpisodeFolderImageItem>>? _reloadProvider;
    private readonly ObservableCollection<EpisodeFolderImageItem> _items = [];

    public EpisodeFolderImageItem? SelectedItem { get; private set; }

    public EpisodeImagePickerWindow(
        string imagesDirectory,
        IReadOnlyList<EpisodeFolderImageItem> initialItems,
        Func<List<EpisodeFolderImageItem>>? reloadProvider = null)
    {
        InitializeComponent();
        SourceInitialized += (_, _) => ThemeService.ApplyWindowChrome(this);

        _imagesDirectory = imagesDirectory;
        _reloadProvider = reloadProvider;
        FolderPathText.Text = imagesDirectory;
        ImagesListBox.ItemsSource = _items;

        PopulateItems(initialItems);
    }

    private void PopulateItems(IReadOnlyList<EpisodeFolderImageItem> items)
    {
        var prevRel = (ImagesListBox.SelectedItem as EpisodeFolderImageItem)?.RelativeImagePath;
        _items.Clear();
        foreach (var item in items)
        {
            _items.Add(item);
        }

        EmptyStateText.Visibility = _items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_items.Count > 0)
        {
            var matched = prevRel is not null
                ? _items.FirstOrDefault(i => string.Equals(i.RelativeImagePath, prevRel, StringComparison.OrdinalIgnoreCase))
                : null;
            ImagesListBox.SelectedItem = matched ?? _items[0];
        }
        else
        {
            UpdateLargePreview(null);
        }
    }

    private void UpdateLargePreview(EpisodeFolderImageItem? item)
    {
        AdoptButton.IsEnabled = item is not null;
        if (item is null || !File.Exists(item.AbsoluteImagePath))
        {
            LargePreviewImage.Source = null;
            PreviewFileNameText.Text = string.Empty;
            PreviewMetaText.Text = string.Empty;
            return;
        }

        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            bmp.UriSource = new Uri(item.AbsoluteImagePath, UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();

            LargePreviewImage.Source = bmp;
            PreviewFileNameText.Text = item.FileName;
            PreviewMetaText.Text = $"{bmp.PixelWidth} × {bmp.PixelHeight} px · {item.MetaText}";
        }
        catch
        {
            LargePreviewImage.Source = null;
            PreviewFileNameText.Text = item.FileName;
            PreviewMetaText.Text = item.MetaText;
        }
    }

    private void ImagesListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateLargePreview(ImagesListBox.SelectedItem as EpisodeFolderImageItem);
    }

    private void ImagesListBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ImagesListBox.SelectedItem is EpisodeFolderImageItem item)
        {
            SelectedItem = item;
            DialogResult = true;
            Close();
        }
    }

    private void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        if (_reloadProvider is not null)
        {
            PopulateItems(_reloadProvider());
        }
    }

    private void OpenFolderButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (Directory.Exists(_imagesDirectory))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_imagesDirectory}\"") { UseShellExecute = true });
            }
        }
        catch
        {
            // Ignore explorer launch errors
        }
    }

    private void AdoptButton_Click(object sender, RoutedEventArgs e)
    {
        if (ImagesListBox.SelectedItem is EpisodeFolderImageItem item)
        {
            SelectedItem = item;
            DialogResult = true;
            Close();
        }
    }
}
