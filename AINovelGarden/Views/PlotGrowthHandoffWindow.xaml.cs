using System.Text;
using System.Windows;
using AINovelGarden.Models;
using AINovelGarden.Services;

namespace AINovelGarden.Views;

public partial class PlotGrowthHandoffWindow : Window
{
    public PlotGrowthHandoffOptions? ResultOptions { get; private set; }

    public PlotGrowthHandoffWindow(NovelProject novel, PlotGrowthSession session)
    {
        InitializeComponent();
        SourceInitialized += (_, _) => ThemeService.ApplyWindowChrome(this);

        var loc = LocalizationService.Instance;
        SummaryTextBlock.Text = loc.Format("PlotGrowth.Handoff.Summary", novel.DisplayTitle);

        var charCount = session.AdoptedCharacters.Count;
        SyncCharsConsultCheck.Content = loc.Format("PlotGrowth.Handoff.SyncCharsConsult", charCount);
        SyncCharsBibleCheck.Content = loc.Format("PlotGrowth.Handoff.SyncCharsBible", charCount);
        if (charCount == 0)
        {
            SyncCharsConsultCheck.IsChecked = false;
            SyncCharsBibleCheck.IsChecked = false;
            SyncCharsConsultCheck.IsEnabled = false;
            SyncCharsBibleCheck.IsEnabled = false;
        }

        var structure = session.OrganizedStructure ?? PlotGrowthService.BuildMechanicalStructureFromBeats(session);
        var epTotal = structure.Chapters.Sum(c => c.Episodes.Count);
        PreviewHeaderText.Text = loc.Format("PlotGrowth.Handoff.PreviewHeader", structure.Chapters.Count, epTotal);

        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(structure.Summary))
        {
            sb.AppendLine(structure.Summary);
            sb.AppendLine();
        }
        foreach (var ch in structure.Chapters.OrderBy(c => c.Order))
        {
            sb.AppendLine($"■ {ch.Title}");
            if (!string.IsNullOrWhiteSpace(ch.Summary)) sb.AppendLine($"  {ch.Summary}");
            foreach (var ep in ch.Episodes.OrderBy(e => e.Order))
            {
                sb.AppendLine($"  - {ep.Title} (~{ep.TargetWordCount}): {ep.OutlineMemo}");
            }
            sb.AppendLine();
        }
        StructurePreviewBox.Text = sb.ToString().Trim();
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        ResultOptions = new PlotGrowthHandoffOptions
        {
            SendToConsultationMode = SendToConsultCheck.IsChecked == true,
            SendToBatchDraft = SendToBatchCheck.IsChecked == true,
            SendToNovelTree = SendToTreeCheck.IsChecked == true,
            SyncAdoptedCharactersToConsultation = SyncCharsConsultCheck.IsChecked == true,
            SyncAdoptedCharactersToStoryBible = SyncCharsBibleCheck.IsChecked == true
        };
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
