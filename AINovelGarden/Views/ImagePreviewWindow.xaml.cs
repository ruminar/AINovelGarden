using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using AINovelGarden.Services;

namespace AINovelGarden.Views;

public partial class ImagePreviewWindow : Window
{
    private readonly string _imagePath;
    private BitmapSource? _bitmap;
    private bool _isFitMode = true;
    private double _zoomScale = 1.0;

    public ImagePreviewWindow(string imagePath, string? displayTitle = null)
    {
        InitializeComponent();
        _imagePath = imagePath;

        var title = string.IsNullOrWhiteSpace(displayTitle)
            ? Path.GetFileName(imagePath)
            : displayTitle.Trim();
        Title = $"{title} - {LocalizationService.Instance.Get("ImagePreview.DefaultTitle")}";
        HeaderTitleText.Text = title;

        LoadImage();
        SizeChanged += (_, _) => { if (_isFitMode) ApplyFit(); };
    }

    private void LoadImage()
    {
        if (string.IsNullOrWhiteSpace(_imagePath) || !File.Exists(_imagePath))
        {
            ResolutionInfoText.Text = LocalizationService.Instance.Get("ImagePreview.FileMissing");
            return;
        }

        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            bmp.UriSource = new Uri(_imagePath, UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();

            _bitmap = bmp;
            PreviewImage.Source = bmp;
            ResolutionInfoText.Text = $"{bmp.PixelWidth} × {bmp.PixelHeight} px  |  {Path.GetFileName(_imagePath)}";
            ApplyFit();
        }
        catch (Exception ex)
        {
            ResolutionInfoText.Text = ex.Message;
        }
    }

    private void ApplyFit()
    {
        if (_bitmap is null) return;
        _isFitMode = true;
        var availW = Math.Max(200, ImageScrollViewer.ViewportWidth > 40 ? ImageScrollViewer.ViewportWidth - 32 : Width - 64);
        var availH = Math.Max(200, ImageScrollViewer.ViewportHeight > 40 ? ImageScrollViewer.ViewportHeight - 32 : Height - 140);
        var scale = Math.Min(1.0, Math.Min(availW / _bitmap.PixelWidth, availH / _bitmap.PixelHeight));
        if (scale <= 0 || double.IsNaN(scale) || double.IsInfinity(scale)) scale = 1.0;

        _zoomScale = scale;
        PreviewImage.Width = _bitmap.PixelWidth * scale;
        PreviewImage.Height = _bitmap.PixelHeight * scale;
        ZoomPercentText.Text = $"{Math.Round(scale * 100)}%";
    }

    private void ApplyZoom(double newScale)
    {
        if (_bitmap is null) return;
        _isFitMode = false;
        _zoomScale = Math.Clamp(newScale, 0.15, 5.0);
        PreviewImage.Width = _bitmap.PixelWidth * _zoomScale;
        PreviewImage.Height = _bitmap.PixelHeight * _zoomScale;
        ZoomPercentText.Text = $"{Math.Round(_zoomScale * 100)}%";
    }

    private void ZoomIn_Click(object sender, RoutedEventArgs e) => ApplyZoom(_zoomScale * 1.25);
    private void ZoomOut_Click(object sender, RoutedEventArgs e) => ApplyZoom(_zoomScale / 1.25);
    private void Fit_Click(object sender, RoutedEventArgs e) => ApplyFit();
    private void ActualSize_Click(object sender, RoutedEventArgs e) => ApplyZoom(1.0);

    private void OpenExternal_Click(object sender, RoutedEventArgs e)
    {
        if (!File.Exists(_imagePath)) return;
        try
        {
            Process.Start(new ProcessStartInfo(_imagePath) { UseShellExecute = true });
        }
        catch
        {
            // Ignore shell open failure
        }
    }

    private void ImageScrollViewer_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            ApplyZoom(e.Delta > 0 ? _zoomScale * 1.15 : _zoomScale / 1.15);
            e.Handled = true;
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
    }
}
