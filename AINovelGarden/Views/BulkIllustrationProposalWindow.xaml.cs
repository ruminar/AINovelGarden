using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using AINovelGarden.Services;

namespace AINovelGarden.Views;

public partial class BulkIllustrationProposalWindow : Window
{
    private readonly BulkIllustrationProposalPlan _plan;
    private readonly Func<bool, bool, IProgress<BulkIllustrationProposalProgress>, CancellationToken, Task<BulkIllustrationProposalResult>>? _executor;
    private readonly ObservableCollection<string> _logs = [];
    private CancellationTokenSource? _cts;
    private bool _isRunning;
    private bool _isCompleted;
    private readonly bool _isInitialized;

    public BulkIllustrationProposalResult? ExecutionResult { get; private set; }

    public BulkIllustrationProposalWindow(
        BulkIllustrationProposalPlan plan,
        bool defaultIncludeComfyUiPrompt,
        Func<bool, bool, IProgress<BulkIllustrationProposalProgress>, CancellationToken, Task<BulkIllustrationProposalResult>>? executor = null)
    {
        InitializeComponent();
        SourceInitialized += (_, _) => ThemeService.ApplyWindowChrome(this);
        Closing += OnWindowClosing;

        _plan = plan;
        _executor = executor;

        ScopeLabelText.Text = plan.ScopeDisplayLabel;
        ProgressLogListBox.ItemsSource = _logs;
        IncludeComfyUiCheckBox.IsChecked = defaultIncludeComfyUiPrompt;

        _isInitialized = true;
        RefreshPlanCounters();
    }

    private void RefreshPlanCounters()
    {
        var loc = LocalizationService.Instance;
        var includeComfy = IncludeComfyUiCheckBox.IsChecked == true;
        var autoApprove = AutoApproveCheckBox.IsChecked == true;

        NewProposalCountText.Text = loc.Format("Illustrations.BulkProposal.EpisodeCountUnit", _plan.EpisodesForNewProposal.Count);

        var missingSlotCount = _plan.MissingComfyUiPromptSlots.Count;
        var missingEpCount = _plan.MissingComfyUiPromptSlots.Select(x => x.Episode.Id).Distinct(StringComparer.Ordinal).Count();
        FillComfyRow.Visibility = includeComfy ? Visibility.Visible : Visibility.Collapsed;
        FillComfyCountText.Text = missingSlotCount > 0
            ? loc.Format("Illustrations.BulkProposal.SlotAndEpisodeCountUnit", missingSlotCount, missingEpCount)
            : loc.Format("Illustrations.BulkProposal.SlotCountUnit", 0);

        var unapprovedSlotCount = _plan.UnapprovedExistingSlots.Count;
        var unapprovedEpCount = _plan.UnapprovedExistingSlots.Select(x => x.Episode.Id).Distinct(StringComparer.Ordinal).Count();
        AutoApproveRow.Visibility = autoApprove ? Visibility.Visible : Visibility.Collapsed;
        AutoApproveCountText.Text = unapprovedSlotCount > 0
            ? loc.Format("Illustrations.BulkProposal.SlotAndEpisodeCountUnit", unapprovedSlotCount, unapprovedEpCount)
            : _plan.EpisodesForNewProposal.Count > 0
                ? loc.Get("Illustrations.BulkProposal.AutoApproveNewOnly")
                : loc.Format("Illustrations.BulkProposal.SlotCountUnit", 0);

        SkippedCountText.Text = _plan.SkippedEmptyBodyCount > 0
            ? loc.Format(
                "Illustrations.BulkProposal.SkippedWithEmptyUnit",
                _plan.TotalSkippedForNewProposal,
                _plan.SkippedAlreadyHasIllustrationsCount,
                _plan.SkippedEmptyBodyCount)
            : loc.Format("Illustrations.BulkProposal.EpisodeCountUnit", _plan.TotalSkippedForNewProposal);

        var workCount = _plan.CountWorkItems(includeComfy, autoApprove);
        NoWorkNoticeText.Visibility = workCount == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (!_isRunning && !_isCompleted)
        {
            ExecuteButton.IsEnabled = workCount > 0 && _executor is not null;
        }
    }

    private void OptionCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (!_isInitialized) return;
        RefreshPlanCounters();
    }

    private async void ExecuteButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isCompleted)
        {
            DialogResult = true;
            Close();
            return;
        }

        if (_isRunning || _executor is null) return;

        var loc = LocalizationService.Instance;
        var includeComfy = IncludeComfyUiCheckBox.IsChecked == true;
        var autoApprove = AutoApproveCheckBox.IsChecked == true;
        var totalWork = _plan.CountWorkItems(includeComfy, autoApprove);
        if (totalWork <= 0) return;

        _isRunning = true;
        _cts = new CancellationTokenSource();
        IncludeComfyUiCheckBox.IsEnabled = false;
        AutoApproveCheckBox.IsEnabled = false;
        ExecuteButton.IsEnabled = false;
        CancelButton.Content = loc.Get("Illustrations.BulkProposal.AbortButton");
        ProgressPanel.Visibility = Visibility.Visible;
        ProposalProgressBar.Maximum = Math.Max(1, totalWork);
        ProposalProgressBar.Value = 0;
        ProgressStatusText.Text = loc.Get("Illustrations.BulkProposal.Starting");
        FooterSummaryText.Text = loc.Get("Illustrations.BulkProposal.PerEpisodeSaveHint");

        var progress = new Progress<BulkIllustrationProposalProgress>(p =>
        {
            ProposalProgressBar.Maximum = Math.Max(1, p.TotalSteps);
            ProposalProgressBar.Value = Math.Clamp(p.CompletedSteps, 0, Math.Max(1, p.TotalSteps));
            if (!string.IsNullOrWhiteSpace(p.CurrentStatusText))
            {
                ProgressStatusText.Text = p.CurrentStatusText;
            }
            if (!string.IsNullOrWhiteSpace(p.LogEntry))
            {
                _logs.Add(p.LogEntry);
                ProgressLogListBox.ScrollIntoView(p.LogEntry);
            }
        });

        try
        {
            var result = await _executor(includeComfy, autoApprove, progress, _cts.Token);
            ExecutionResult = result;
            _isCompleted = true;

            ProposalProgressBar.Value = result.WasCanceled ? ProposalProgressBar.Value : ProposalProgressBar.Maximum;
            ProgressStatusText.Text = result.WasCanceled
                ? loc.Format(
                    "Illustrations.BulkProposal.CanceledSummary",
                    result.ProposedEpisodesCount,
                    result.CreatedSlotsCount,
                    result.FilledComfyUiPromptsCount,
                    result.ApprovedSlotsCount)
                : loc.Format(
                    "Illustrations.BulkProposal.CompletedSummary",
                    result.ProposedEpisodesCount,
                    result.CreatedSlotsCount,
                    result.FilledComfyUiPromptsCount,
                    result.ApprovedSlotsCount,
                    result.ErrorCount);

            CancelButton.Visibility = Visibility.Collapsed;
            ExecuteButton.Content = loc.Get("Common.Close");
            ExecuteButton.IsEnabled = true;
            FooterSummaryText.Text = string.Empty;
        }
        catch (Exception ex)
        {
            ProgressStatusText.Text = ex.Message;
            _logs.Add($"⚠ {ex.Message}");
            _isCompleted = true;
            CancelButton.Visibility = Visibility.Collapsed;
            ExecuteButton.Content = loc.Get("Common.Close");
            ExecuteButton.IsEnabled = true;
        }
        finally
        {
            _isRunning = false;
            _cts?.Dispose();
            _cts = null;
        }
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isRunning)
        {
            CancelButton.IsEnabled = false;
            ProgressStatusText.Text = LocalizationService.Instance.Get("Illustrations.BulkProposal.Canceling");
            _cts?.Cancel();
            return;
        }

        DialogResult = false;
        Close();
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (_isRunning)
        {
            _cts?.Cancel();
            CancelButton.IsEnabled = false;
            ProgressStatusText.Text = LocalizationService.Instance.Get("Illustrations.BulkProposal.Canceling");
            e.Cancel = true;
        }
    }
}
