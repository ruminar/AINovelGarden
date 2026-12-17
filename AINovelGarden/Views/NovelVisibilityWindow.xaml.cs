using System.Windows;
using AINovelGarden.Services;
using AINovelGarden.ViewModels;

namespace AINovelGarden.Views;

public partial class NovelVisibilityWindow : Window
{
    private readonly IReadOnlyList<NovelVisibilityItemViewModel> _items;

    public NovelVisibilityWindow(IReadOnlyList<NovelVisibilityItemViewModel> items)
    {
        InitializeComponent();
        _items = items;
        NovelsListBox.ItemsSource = _items;
        SourceInitialized += (_, _) => ThemeService.ApplyWindowChrome(this);
        UpdateSummary();
    }

    private void UpdateSummary()
    {
        var visibleCount = _items.Count(i => i.IsVisible);
        SummaryText.Text = $"全 {_items.Count} 作品中 {visibleCount} 作品を表示";
    }

    private void ShowAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in _items) item.IsVisible = true;
        UpdateSummary();
    }

    private void HideAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in _items) item.IsVisible = false;
        UpdateSummary();
    }

    private void ItemCheckBox_Click(object sender, RoutedEventArgs e) => UpdateSummary();

    private void Apply_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }
}
