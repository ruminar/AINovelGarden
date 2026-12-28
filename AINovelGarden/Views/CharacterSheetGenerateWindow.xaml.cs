using System.Windows;
using System.Windows.Controls;
using AINovelGarden.Models;
using AINovelGarden.Services;

namespace AINovelGarden.Views;

public partial class CharacterSheetGenerateWindow : Window
{
    public CharacterSheetGenerationOptions? ResultOptions { get; private set; }

    public CharacterSheetGenerateWindow(
        string characterDisplayName,
        string initialPrompt,
        bool hasLinkedReferenceAssets)
    {
        InitializeComponent();
        var loc = LocalizationService.Instance;
        TargetCharacterText.Text = loc.Format("Bible.CharSheet.TargetLabel", characterDisplayName);
        PromptTextBox.Text = initialPrompt;
        UseLinkedRefsCheckBox.IsChecked = hasLinkedReferenceAssets;
        UseLinkedRefsCheckBox.IsEnabled = hasLinkedReferenceAssets;
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

    private void GenerateButton_Click(object sender, RoutedEventArgs e)
    {
        var prompt = (PromptTextBox.Text ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(prompt))
        {
            MessageBox.Show(
                this,
                LocalizationService.Instance.Get("Bible.CharSheet.PromptRequired"),
                Title,
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var aspect = (AspectRatioCombo.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "16:9";
        ResultOptions = new CharacterSheetGenerationOptions
        {
            Prompt = prompt,
            AdditionalInstruction = (AdditionalTextBox.Text ?? string.Empty).Trim(),
            AppendAdditionalToAppearance = AppendToAppearanceCheckBox.IsChecked == true,
            UseLinkedReferenceAssets = UseLinkedRefsCheckBox.IsEnabled && UseLinkedRefsCheckBox.IsChecked == true,
            AspectRatio = aspect
        };
        DialogResult = true;
        Close();
    }
}
