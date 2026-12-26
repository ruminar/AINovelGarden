using System.Windows;
using AINovelGarden.Models;
using AINovelGarden.Services;
using AINovelGarden.ViewModels;

namespace AINovelGarden.Views;

public partial class BatchIllustrationDispatchWindow : Window
{
    private readonly bool _isComfyUiConfigured;
    private readonly bool _isInitialized;

    public BatchIllustrationDispatchRequest? Result { get; private set; }

    public BatchIllustrationDispatchWindow(
        IReadOnlyList<IllustrationSlot> approvedSlots,
        int defaultDispatchCount,
        bool isComfyUiConfigured)
    {
        InitializeComponent();
        SourceInitialized += (_, _) => ThemeService.ApplyWindowChrome(this);

        _isComfyUiConfigured = isComfyUiConfigured;
        var loc = LocalizationService.Instance;

        ApprovedCountSummaryText.Text = loc.Format("Illustrations.BatchDialog.Summary", approvedSlots.Count);

        var presets = new[] { 1, 2, 3, 4, 5, 8, 10 };
        DispatchCountComboBox.ItemsSource = presets;
        DispatchCountComboBox.SelectedItem = presets.Contains(defaultDispatchCount) ? defaultDispatchCount : 1;

        var readyComfyCount = approvedSlots.Count(s => !string.IsNullOrWhiteSpace(s.ComfyUiPrompt));
        var missingComfyCount = approvedSlots.Count - readyComfyCount;
        ComfyUiPromptStatusText.Text = loc.Format("Illustrations.BatchDialog.ComfyPromptStatus", readyComfyCount, missingComfyCount);
        AutoGeneratePromptsCheckBox.IsEnabled = missingComfyCount > 0;
        AutoGeneratePromptsCheckBox.IsChecked = missingComfyCount > 0;

        NotConfiguredWarningBorder.Visibility = isComfyUiConfigured ? Visibility.Collapsed : Visibility.Visible;

        _isInitialized = true;
        UpdateUiState();
    }

    private void EngineRadio_Changed(object sender, RoutedEventArgs e)
    {
        if (!_isInitialized) return;
        UpdateUiState();
    }

    private void UpdateUiState()
    {
        var isComfy = ComfyUiRadio.IsChecked == true;
        ComfyUiOptionsPanel.Visibility = isComfy ? Visibility.Visible : Visibility.Collapsed;
        ExecuteButton.IsEnabled = !isComfy || _isComfyUiConfigured;
    }

    private void ExecuteButton_Click(object sender, RoutedEventArgs e)
    {
        var isComfy = ComfyUiRadio.IsChecked == true;
        var count = DispatchCountComboBox.SelectedItem is int n ? n : 1;
        Result = new BatchIllustrationDispatchRequest
        {
            Engine = isComfy ? BatchIllustrationEngineChoice.ComfyUi : BatchIllustrationEngineChoice.NanoBanana,
            ComfyUiDispatchCount = Math.Clamp(count, 1, 20),
            AutoGenerateMissingComfyUiPrompts = AutoGeneratePromptsCheckBox.IsChecked == true
        };
        DialogResult = true;
        Close();
    }
}
