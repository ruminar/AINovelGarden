using System.Windows;
using AINovelGarden.Models;
using AINovelGarden.Services;
using AINovelGarden.ViewModels;

namespace AINovelGarden.Views;

public partial class BatchExecutionConfirmWindow : Window
{
    private readonly bool _isResume;
    private readonly MultiNovelBatchPreFlightReport _preFlightReport;
    private readonly Func<BatchExecutionEstimate> _rebuildEstimate;
    private readonly Action<string?> _clearTimingHistory;
    private BatchExecutionEstimate _estimate;

    public BatchExecutionConfirmWindow(
        BatchExecutionEstimate initialEstimate,
        MultiNovelBatchPreFlightReport preFlightReport,
        bool isResume,
        Func<BatchExecutionEstimate> rebuildEstimate,
        Action<string?> clearTimingHistory)
    {
        InitializeComponent();
        SourceInitialized += (_, _) => ThemeService.ApplyWindowChrome(this);

        _estimate = initialEstimate;
        _preFlightReport = preFlightReport;
        _isResume = isResume;
        _rebuildEstimate = rebuildEstimate;
        _clearTimingHistory = clearTimingHistory;

        PopulateView();
    }

    private void PopulateView()
    {
        var loc = LocalizationService.Instance;

        Title = loc.Get(_isResume ? "Batch.Confirm.ResumeTitle" : "Batch.Confirm.StartTitle");
        HeaderTitleText.Text = loc.Get(_isResume ? "Batch.Confirm.ResumeHeader" : "Batch.Confirm.StartHeader");
        ConfirmStartButton.Content = loc.Get(_isResume ? "Batch.Confirm.ResumeButton" : "Batch.Confirm.StartButton");

        HeaderSummaryText.Text = _estimate.SkippedExistingBodyCount > 0
            ? loc.Format(
                "Batch.Confirm.HeaderSummaryWithSkipped",
                _estimate.RunnableNovelCount,
                _estimate.RemainingEpisodeCount,
                _estimate.SkippedExistingBodyCount)
            : loc.Format(
                "Batch.Confirm.HeaderSummary",
                _estimate.RunnableNovelCount,
                _estimate.RemainingEpisodeCount);

        // ETA Section
        var modelLabel = string.IsNullOrWhiteSpace(_estimate.ModelName)
            ? loc.Get("Common.Unset")
            : _estimate.ModelName;

        if (_estimate.Status == BatchEstimateStatus.Ready &&
            _estimate.EstimatedTotalSeconds.HasValue &&
            _estimate.EstimatedCompletionAt.HasValue)
        {
            var durText = BatchTimingEstimator.FormatDurationApprox(_estimate.EstimatedTotalSeconds.Value, loc);
            var clockText = BatchTimingEstimator.FormatCompletionClock(_estimate.EstimatedCompletionAt.Value);
            EtaHeadlineText.Text = loc.Format("Batch.Confirm.EtaReady", durText, clockText);
            EtaBasisText.Text = BuildBasisText(_estimate, modelLabel, loc);
        }
        else if (_estimate.Status == BatchEstimateStatus.Partial &&
                 _estimate.EstimatedTotalSeconds.HasValue &&
                 _estimate.EstimatedCompletionAt.HasValue)
        {
            var durText = BatchTimingEstimator.FormatDurationApprox(_estimate.EstimatedTotalSeconds.Value, loc);
            var clockText = BatchTimingEstimator.FormatCompletionClock(_estimate.EstimatedCompletionAt.Value);
            EtaHeadlineText.Text = loc.Format("Batch.Confirm.EtaPartial", durText, clockText);

            var missingNames = string.Join(" / ", _estimate.MissingStages.Select(BatchPlanItemViewModel.GetStageDisplayName));
            var basis = BuildBasisText(_estimate, modelLabel, loc);
            EtaBasisText.Text = $"{basis}\n{loc.Format("Batch.Confirm.EtaMissingStages", missingNames)}";
        }
        else
        {
            EtaHeadlineText.Text = loc.Get("Batch.Confirm.EtaNoDataHeadline");
            EtaBasisText.Text = loc.Format("Batch.Confirm.EtaNoDataBasis", modelLabel);
        }

        EtaComfyNoteText.Visibility = _estimate.Options.DispatchToComfyUi
            ? Visibility.Visible
            : Visibility.Collapsed;
        ResetHistoryButton.IsEnabled = _estimate.TotalModelSampleCount > 0;

        // Per-novel breakdown
        NovelItemsControl.ItemsSource = _estimate.Novels.Select(n => new NovelRowView(n, loc)).ToList();

        // Environment & options
        var urlLabel = string.IsNullOrWhiteSpace(_estimate.OllamaBaseUrl)
            ? loc.Get("Common.Unset")
            : _estimate.OllamaBaseUrl;
        EnvironmentSummaryText.Text = loc.Format(
            "Batch.Confirm.EnvironmentLine",
            modelLabel,
            urlLabel,
            _estimate.WritingLanguageCode);

        var stageLabels = new List<string>
        {
            loc.Get("Batch.Confirm.Stage.BodyAndHandover")
        };
        if (_estimate.Options.RunRedundancyCheck)
        {
            stageLabels.Add(_estimate.Options.AutoApplyRedundancySuggestions
                ? loc.Get("Batch.Confirm.Stage.RedundancyAutoApply")
                : loc.Get("Batch.Confirm.Stage.Redundancy"));
        }
        if (_estimate.Options.RunConsistencyCheck)
        {
            stageLabels.Add(loc.Get("Batch.Confirm.Stage.Consistency"));
        }
        if (_estimate.Options.RunIllustrationProposal)
        {
            var illExtras = new List<string>();
            if (_estimate.Options.GenerateComfyUiPrompt) illExtras.Add(loc.Get("Batch.Confirm.Stage.ComfyPromptShort"));
            if (_estimate.Options.AutoApproveIllustrations) illExtras.Add(loc.Get("Batch.Confirm.Stage.AutoApproveShort"));
            stageLabels.Add(illExtras.Count > 0
                ? loc.Format("Batch.Confirm.Stage.IllustrationsWithExtras", string.Join("・", illExtras))
                : loc.Get("Batch.Confirm.Stage.Illustrations"));
        }
        if (_estimate.Options.DispatchToComfyUi)
        {
            stageLabels.Add(loc.Format("Batch.Confirm.Stage.ComfyDispatch", _estimate.Options.ComfyUiDispatchCount));
        }

        EnabledStagesText.Text = string.Join(" → ", stageLabels);

        // Pre-flight warnings
        if (_preFlightReport.Warnings.Count > 0)
        {
            WarningsCard.Visibility = Visibility.Visible;
            WarningsItemsControl.ItemsSource = _preFlightReport.Warnings.Select(w => $"• {w}").ToList();
        }
        else
        {
            WarningsCard.Visibility = Visibility.Collapsed;
            WarningsItemsControl.ItemsSource = null;
        }
    }

    private static string BuildBasisText(BatchExecutionEstimate estimate, string modelLabel, LocalizationService loc)
    {
        var parts = new List<string>();
        void AddPart(BatchStage stage)
        {
            if (estimate.StageSampleCounts.TryGetValue(stage, out var count) && count > 0)
            {
                parts.Add(loc.Format("Batch.Confirm.BasisStageCount", BatchPlanItemViewModel.GetStageDisplayName(stage), count));
            }
        }

        AddPart(BatchStage.DraftingBody);
        if (estimate.Options.RunRedundancyCheck) AddPart(BatchStage.CheckingRedundancy);
        if (estimate.Options.RunConsistencyCheck) AddPart(BatchStage.CheckingConsistency);
        if (estimate.Options.RunIllustrationProposal) AddPart(BatchStage.ProposingIllustrations);

        var detail = parts.Count > 0
            ? string.Join(" / ", parts)
            : loc.Format("Batch.Confirm.BasisTotalSamples", estimate.TotalModelSampleCount);

        return loc.Format("Batch.Confirm.EtaBasis", modelLabel, detail);
    }

    private void ResetHistoryButton_Click(object sender, RoutedEventArgs e)
    {
        var loc = LocalizationService.Instance;
        var modelLabel = string.IsNullOrWhiteSpace(_estimate.ModelName)
            ? loc.Get("Common.Unset")
            : _estimate.ModelName;

        var res = MessageBox.Show(
            this,
            loc.Format("Batch.Confirm.ResetHistoryConfirmBody", modelLabel),
            loc.Get("Batch.Confirm.ResetHistoryConfirmTitle"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (res != MessageBoxResult.Yes)
        {
            return;
        }

        _clearTimingHistory(_estimate.ModelName);
        _estimate = _rebuildEstimate();
        PopulateView();
    }

    private void ConfirmStartButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }

    private sealed class NovelRowView
    {
        public string TitleLine { get; }
        public string DetailLine { get; }
        public string EtaLabel { get; }
        public bool IsResumeItem { get; }

        public NovelRowView(BatchNovelEstimateItem item, LocalizationService loc)
        {
            IsResumeItem = item.IsResumeItem;
            TitleLine = $"{item.DisplayOrder}. {item.NovelTitle}";

            var detailParts = new List<string>
            {
                loc.Format("Batch.Confirm.NovelEpisodeCount", item.TargetEpisodeCount)
            };
            if (item.TotalTargetWordCount > 0)
            {
                detailParts.Add(loc.Format("Batch.Confirm.NovelWordCount", item.TotalTargetWordCount));
            }
            if (item.SkippedExistingBodyCount > 0)
            {
                detailParts.Add(loc.Format("Batch.Confirm.NovelSkippedCount", item.SkippedExistingBodyCount));
            }
            DetailLine = string.Join(" / ", detailParts);

            EtaLabel = item.EstimatedSeconds.HasValue
                ? BatchTimingEstimator.FormatDurationApprox(item.EstimatedSeconds.Value, loc)
                : string.Empty;
        }
    }
}
