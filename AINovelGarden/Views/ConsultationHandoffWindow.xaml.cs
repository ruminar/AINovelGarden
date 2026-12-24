using System.Windows;
using System.Windows.Controls;
using AINovelGarden.Models;
using AINovelGarden.Services;

namespace AINovelGarden.Views;

public partial class ConsultationHandoffWindow : Window
{
    private sealed record MergeModeChoice(ConceptFieldMergeMode Mode, string Label);

    public ConsultationHandoffOptions? ResultOptions { get; private set; }

    public ConsultationHandoffWindow(NovelProject novel, ConsultationSession session)
    {
        InitializeComponent();
        SourceInitialized += (_, _) => ThemeService.ApplyWindowChrome(this);

        var loc = LocalizationService.Instance;
        var concept = session.Concept;

        SummaryTextBlock.Text = loc.Format("Consult.Handoff.Summary", novel.DisplayTitle);

        var choices = new List<MergeModeChoice>
        {
            new(ConceptFieldMergeMode.KeepExisting, loc.Get("Consult.Handoff.ModeKeep")),
            new(ConceptFieldMergeMode.Append, loc.Get("Consult.Handoff.ModeAppend")),
            new(ConceptFieldMergeMode.Overwrite, loc.Get("Consult.Handoff.ModeOverwrite"))
        };

        BindModeCombo(TitleModeCombo, choices, ConceptFieldMergeMode.KeepExisting);
        BindModeCombo(GenreModeCombo, choices, ConceptFieldMergeMode.KeepExisting);
        BindModeCombo(SynopsisModeCombo, choices, ConceptFieldMergeMode.Append);
        BindModeCombo(WorldModeCombo, choices, ConceptFieldMergeMode.Append);
        BindModeCombo(StyleModeCombo, choices, ConceptFieldMergeMode.Append);
        BindModeCombo(ArtModeCombo, choices, ConceptFieldMergeMode.KeepExisting);

        ApplyCharactersCheck.Content = loc.Format("Consult.Handoff.CountCharacters", concept.Characters.Count);
        ApplyRelationshipsCheck.Content = loc.Format("Consult.Handoff.CountRelationships", concept.Relationships.Count);
        ApplyLoreCheck.Content = loc.Format("Consult.Handoff.CountLore", concept.LoreEntries.Count);
        ApplyForeshadowingsCheck.Content = loc.Format("Consult.Handoff.CountForeshadowings", concept.Foreshadowings.Count);

        var epCount = concept.ChapterPlans.Sum(c => c.Episodes.Count);
        StructureHeaderText.Text = loc.Format("Consult.Handoff.StructureHeader", concept.ChapterPlans.Count, epCount);
        if (concept.ChapterPlans.Count == 0)
        {
            TargetNoneRadio.IsChecked = true;
            TargetBatchDraftRadio.IsEnabled = false;
            TargetNovelTreeRadio.IsEnabled = false;
        }
    }

    private static void BindModeCombo(ComboBox combo, List<MergeModeChoice> choices, ConceptFieldMergeMode selected)
    {
        combo.ItemsSource = choices;
        combo.DisplayMemberPath = nameof(MergeModeChoice.Label);
        combo.SelectedValuePath = nameof(MergeModeChoice.Mode);
        combo.SelectedValue = selected;
    }

    private static ConceptFieldMergeMode ReadMode(ComboBox combo, ConceptFieldMergeMode fallback) =>
        combo.SelectedValue is ConceptFieldMergeMode mode ? mode : fallback;

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        var structureTarget = ConceptStructureHandoffTarget.None;
        if (TargetBatchDraftRadio.IsChecked == true)
        {
            structureTarget = ConceptStructureHandoffTarget.BatchDraft;
        }
        else if (TargetNovelTreeRadio.IsChecked == true)
        {
            structureTarget = ConceptStructureHandoffTarget.NovelTree;
        }

        ResultOptions = new ConsultationHandoffOptions
        {
            ApplyBasicFields = ApplyBasicFieldsCheck.IsChecked == true,
            TitleMergeMode = ReadMode(TitleModeCombo, ConceptFieldMergeMode.KeepExisting),
            GenreMergeMode = ReadMode(GenreModeCombo, ConceptFieldMergeMode.KeepExisting),
            SynopsisMergeMode = ReadMode(SynopsisModeCombo, ConceptFieldMergeMode.Append),
            WorldSettingMergeMode = ReadMode(WorldModeCombo, ConceptFieldMergeMode.Append),
            StyleGuideMergeMode = ReadMode(StyleModeCombo, ConceptFieldMergeMode.Append),
            ArtStyleHintMergeMode = ReadMode(ArtModeCombo, ConceptFieldMergeMode.KeepExisting),
            ApplyCharacters = ApplyCharactersCheck.IsChecked == true,
            ApplyRelationships = ApplyRelationshipsCheck.IsChecked == true,
            ApplyLoreEntries = ApplyLoreCheck.IsChecked == true,
            ApplyForeshadowings = ApplyForeshadowingsCheck.IsChecked == true,
            UpdateLinkedExistingCards = UpdateLinkedCardsCheck.IsChecked == true,
            StructureTarget = structureTarget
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
