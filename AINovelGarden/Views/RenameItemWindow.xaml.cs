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

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        var trimmed = NameTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            MessageBox.Show("名称を入力してください。", Title, MessageBoxButton.OK, MessageBoxImage.Information);
            NameTextBox.Focus();
            return;
        }

        NewName = trimmed;
        DialogResult = true;
        Close();
    }
}
