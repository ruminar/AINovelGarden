using System.Windows;
using System.Windows.Controls;
using AINovelGarden.Services;
using AINovelGarden.ViewModels;

namespace AINovelGarden.Views;

public partial class EpisodeAssignmentWindow : Window
{
    private sealed record NovelChoice(NovelItemViewModel Novel, string DisplayLabel);

    private readonly MainViewModel _viewModel;
    private readonly List<NovelChoice> _novelChoices;
    private readonly string _initialChapterId;

    public NovelItemViewModel? SelectedTargetNovel { get; private set; }
    public string? SelectedTargetChapterId { get; private set; }

    public EpisodeAssignmentWindow(
        MainViewModel viewModel,
        EpisodeItemViewModel episode,
        NovelItemViewModel? currentOwnerNovel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _initialChapterId = episode.Model.ChapterId ?? string.Empty;

        SourceInitialized += (_, _) => ThemeService.ApplyWindowChrome(this);

        var loc = LocalizationService.Instance;
        var epTarget = episode.Model.IsStandalone
            ? episode.DisplayTitle
            : $"{episode.EpisodeLabel} {episode.DisplayTitle}";
        EpisodeHeaderText.Text = loc.Format("Dialog.Assignment.TargetLabel", epTarget);

        CurrentAssignmentText.Text = currentOwnerNovel is null
            ? loc.Get("Dialog.Assignment.CurrentStandalone")
            : string.IsNullOrWhiteSpace(_initialChapterId)
                ? loc.Format("Dialog.Assignment.CurrentNovel", currentOwnerNovel.DisplayTitle, loc.Get("Common.Uncategorized"))
                : loc.Format("Dialog.Assignment.CurrentNovel", currentOwnerNovel.DisplayTitle, currentOwnerNovel.Model.Chapters.FirstOrDefault(c => c.Id == _initialChapterId)?.DisplayTitle ?? loc.Get("Common.Uncategorized"));

        var hiddenSet = viewModel.Settings.TreeNavigation.HiddenNovelIds.ToHashSet(StringComparer.Ordinal);
        _novelChoices = viewModel.Novels
            .Where(n => !viewModel.IsNovelDetached(n.Id))
            .Select(n => new NovelChoice(
                n,
                hiddenSet.Contains(n.Id) ? loc.Format("Common.HiddenSuffix", n.DisplayTitle) : n.DisplayTitle))
            .ToList();

        NovelComboBox.ItemsSource = _novelChoices;

        if (viewModel.IsDetachedNovelWindow)
        {
            StandaloneRadio.IsEnabled = false;
            NovelComboBox.IsEnabled = false;
        }

        if (_novelChoices.Count == 0)
        {
            AssignToNovelRadio.IsEnabled = false;
            StandaloneRadio.IsChecked = true;
        }
        else if (currentOwnerNovel is not null)
        {
            AssignToNovelRadio.IsChecked = true;
            NovelComboBox.SelectedItem = _novelChoices.FirstOrDefault(c => c.Novel.Id == currentOwnerNovel.Id)
                ?? _novelChoices[0];
            PopulateChapters(currentOwnerNovel, _initialChapterId);
        }
        else
        {
            StandaloneRadio.IsChecked = true;
            NovelComboBox.SelectedItem = _novelChoices[0];
            PopulateChapters(_novelChoices[0].Novel, string.Empty);
        }

        UpdatePanelState();
    }

    private void PopulateChapters(NovelItemViewModel? novelVm, string preferredChapterId)
    {
        var choices = _viewModel.BuildChapterChoicesForNovel(novelVm?.Model);
        ChapterComboBox.ItemsSource = choices;
        var match = choices.FirstOrDefault(c => string.Equals(c.Id, preferredChapterId, StringComparison.Ordinal));
        ChapterComboBox.SelectedValue = match?.Id ?? string.Empty;
    }

    private void UpdatePanelState()
    {
        if (NovelSelectionPanel is null) return;
        NovelSelectionPanel.IsEnabled = AssignToNovelRadio.IsChecked == true && _novelChoices.Count > 0;
    }

    private void ModeRadio_Changed(object sender, RoutedEventArgs e) => UpdatePanelState();

    private void NovelComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (NovelComboBox.SelectedItem is NovelChoice choice)
        {
            PopulateChapters(choice.Novel, _initialChapterId);
        }
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        if (StandaloneRadio.IsChecked == true)
        {
            SelectedTargetNovel = null;
            SelectedTargetChapterId = null;
        }
        else if (NovelComboBox.SelectedItem is NovelChoice choice)
        {
            SelectedTargetNovel = choice.Novel;
            SelectedTargetChapterId = ChapterComboBox.SelectedValue as string ?? string.Empty;
        }
        else
        {
            MessageBox.Show(
                LocalizationService.Instance.Get("Dialog.Assignment.SelectNovelAlert"),
                LocalizationService.Instance.Get("Dialog.Assignment.Title"),
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        DialogResult = true;
        Close();
    }
}
