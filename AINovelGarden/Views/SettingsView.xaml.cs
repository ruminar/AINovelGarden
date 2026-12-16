using System.Windows;
using System.Windows.Controls;
using AINovelGarden.ViewModels;

namespace AINovelGarden.Views;

public partial class SettingsView : UserControl
{
    public SettingsView()
    {
        InitializeComponent();
    }

    private void SaveGeminiKey_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm && !string.IsNullOrWhiteSpace(GeminiKeyBox.Password))
        {
            vm.SetGeminiApiKey(GeminiKeyBox.Password);
            GeminiKeyBox.Clear();
        }
    }

    private void ClearGeminiKey_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
        {
            vm.ClearGeminiApiKey();
            GeminiKeyBox.Clear();
        }
    }

    private void SaveNanoBananaKey_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm && !string.IsNullOrWhiteSpace(NanoBananaKeyBox.Password))
        {
            vm.SetNanoBananaApiKey(NanoBananaKeyBox.Password);
            NanoBananaKeyBox.Clear();
        }
    }

    private void ClearNanoBananaKey_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
        {
            vm.ClearNanoBananaApiKey();
            NanoBananaKeyBox.Clear();
        }
    }
}
