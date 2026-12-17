using System.Windows;
using AINovelGarden.Services;

namespace AINovelGarden.Views;

public partial class RenameItemWindow : Window
{
    public string NewName { get; private set; } = string.Empty;

    public RenameItemWindow(string dialogTitle, string currentName)
    {
        InitializeComponent();
        Title = dialogTitle;
        PromptLabel.Text = $"✏ {dialogTitle}";
        NameTextBox.Text = currentName;
        SourceInitialized += (_, _) => ThemeService.ApplyWindowChrome(this);
        Loaded += (_, _) =>
        {
            NameTextBox.Focus();
            NameTextBox.SelectAll();
        };
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        NewName = string.Empty;
        DialogResult = true;
        Close();
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        NewName = NameTextBox.Text.Trim();
        DialogResult = true;
        Close();
    }
}
