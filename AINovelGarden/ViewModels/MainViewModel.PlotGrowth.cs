using System.Collections.ObjectModel;
using System.Windows.Input;
using AINovelGarden.Infrastructure;
using AINovelGarden.Models;
using AINovelGarden.Services;

namespace AINovelGarden.ViewModels;

public sealed partial class MainViewModel
{
    private PlotGrowthSession? _currentPlotGrowthSession;
    private string? _plotGrowthLoadedNovelId;
    private bool _isPlotGrowthSessionDirty;
    private bool _suppressPlotGrowthDirty;
    private OllamaModelContextInfo? _detectedOllamaModelInfo;
    private int? _detectedOllamaRunningCtx;
    private bool _plotScaleOfflineFallback;
    private PlotScaleEstimate? _currentPlotScaleEstimate;
    private CancellationTokenSource? _plotGrowthCts;

    public ObservableCollection<PlotExpansionAngleOption> PlotExpansionAngleOptions { get; } = [];
    public ObservableCollection<PlotArcStageOption> PlotArcStageOptions { get; } = [];
    public ObservableCollection<PlotArcBalanceItemViewModel> PlotArcBalanceItems { get; } = [];
    public ObservableCollection<PlotBeatViewModel> PlotBeats { get; } = [];
    public ObservableCollection<PlotBeatProposalViewModel> PlotPendingBeatProposals { get; } = [];
    public ObservableCollection<PlotCharacterProposalViewModel> PlotPendingCharacterProposals { get; } = [];
    public ObservableCollection<PlotGrowthCharacterViewModel> PlotAdoptedCharacters { get; } = [];
    public ObservableCollection<ConsultationTurnViewModel> PlotGrowthTurns { get; } = [];
    public ObservableCollection<string> PlotCreativeInvitations { get; } = [];

    public IReadOnlyList<double> PlotBeatEpisodePresets { get; } = [0.5, 1.0, 1.5, 2.0, 3.0];

    public Func<NovelProject, PlotGrowthSession, PlotGrowthHandoffOptions?>? ShowPlotGrowthHandoffDialogHandler { get; set; }

    public ICommand SwitchConsultationSubModeCommand { get; private set; } = null!;
    public ICommand RecalculatePlotScaleCommand { get; private set; } = null!;
    public ICommand ApplyRecommendedPlotScaleCommand { get; private set; } = null!;
    public ICommand SyncSeedFromConsultationCommand { get; private set; } = null!;
    public ICommand RequestPlotAutoProposalsCommand { get; private set; } = null!;
    public ICommand RequestPlotProposalsByAngleCommand { get; private set; } = null!;
    public ICommand RequestPlotProposalsByArcStageCommand { get; private set; } = null!;
    public ICommand SendPlotGrowthChatCommand { get; private set; } = null!;
    public ICommand DeletePlotGrowthTurnCommand { get; private set; } = null!;
    public ICommand CancelPlotGrowthCommand { get; private set; } = null!;
    public ICommand UsePlotInvitationCommand { get; private set; } = null!;
    public ICommand AdoptPlotBeatProposalCommand { get; private set; } = null!;
    public ICommand RejectPlotBeatProposalCommand { get; private set; } = null!;
    public ICommand AdoptPlotCharacterProposalCommand { get; private set; } = null!;
    public ICommand RejectPlotCharacterProposalCommand { get; private set; } = null!;
    public ICommand SyncPlotCharacterToConceptCommand { get; private set; } = null!;
    public ICommand AddManualPlotBeatCommand { get; private set; } = null!;
    public ICommand RemovePlotBeatCommand { get; private set; } = null!;
    public ICommand MovePlotBeatUpCommand { get; private set; } = null!;
    public ICommand MovePlotBeatDownCommand { get; private set; } = null!;
    public ICommand OpenPlotBeatReorderCommand { get; private set; } = null!;
    public ICommand OrganizePlotWithAiCommand { get; private set; } = null!;
    public ICommand OrganizePlotMechanicallyCommand { get; private set; } = null!;
    public ICommand OpenPlotGrowthHandoffCommand { get; private set; } = null!;
    public ICommand SavePlotGrowthSessionCommand { get; private set; } = null!;
    public ICommand ClearUnlockedPlotGrowthCommand { get; private set; } = null!;
    public ICommand ExpandCoreSeedPlotCommand { get; private set; } = null!;

    private string _activeConsultationSubMode = "Concept";
    public string ActiveConsultationSubMode
    {
        get => _activeConsultationSubMode;
        set
        {
            if (_activeConsultationSubMode == "Concept" && value != "Concept")
            {
                SaveConsultationSessionIfDirty();
            }
            else if (_activeConsultationSubMode == "PlotGrowth" && value != "PlotGrowth")
            {
                SavePlotGrowthSessionIfDirty();
            }

            if (SetProperty(ref _activeConsultationSubMode, value))
            {
                OnPropertyChanged(nameof(IsConceptConsultSubModeActive));
                OnPropertyChanged(nameof(IsPlotGrowthSubModeActive));

                if (value == "PlotGrowth" && IsConsultationActive)
                {
                    NotifyConsultationModeHeaderProperties();
                    EnsurePlotGrowthLoaded(forceReload: true);
                }
                else if (value == "Concept" && IsConsultationActive)
                {
                    EnsureConsultationModeLoaded(forceReload: true);
                }
            }
        }
    }

    public bool IsConceptConsultSubModeActive => ActiveConsultationSubMode == "Concept";
    public bool IsPlotGrowthSubModeActive => ActiveConsultationSubMode == "PlotGrowth";

    private bool _isPlotGrowthBusy;
    public bool IsPlotGrowthBusy
    {
        get => _isPlotGrowthBusy;
        private set
        {
            if (SetProperty(ref _isPlotGrowthBusy, value))
            {
                OnPropertyChanged(nameof(CanEditPlotGrowth));
                OnPropertyChanged(nameof(CanSendPlotGrowthChat));
                OnPropertyChanged(nameof(CanExpandCoreSeedPlot));
                OnPropertyChanged(nameof(CanChangeUiLanguage));
                RelayCommand.RaiseCanExecuteChanged();
            }
        }
    }

    private string _plotGrowthStatusBanner = string.Empty;
    public string PlotGrowthStatusBanner
    {
        get => _plotGrowthStatusBanner;
        private set
        {
            if (SetProperty(ref _plotGrowthStatusBanner, value))
            {
                OnPropertyChanged(nameof(HasPlotGrowthStatusBanner));
            }
        }
    }
    public bool HasPlotGrowthStatusBanner => !string.IsNullOrWhiteSpace(PlotGrowthStatusBanner);

    private string _plotGrowthWarningBanner = string.Empty;
    public string PlotGrowthWarningBanner
    {
        get => _plotGrowthWarningBanner;
        private set
        {
            if (SetProperty(ref _plotGrowthWarningBanner, value))
            {
                OnPropertyChanged(nameof(HasPlotGrowthWarningBanner));
            }
        }
    }
    public bool HasPlotGrowthWarningBanner => !string.IsNullOrWhiteSpace(PlotGrowthWarningBanner);

    private string _plotGrowthChatInput = string.Empty;
    public string PlotGrowthChatInput
    {
        get => _plotGrowthChatInput;
        set
        {
            if (SetProperty(ref _plotGrowthChatInput, value))
            {
                OnPropertyChanged(nameof(CanSendPlotGrowthChat));
                RelayCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool CanEditPlotGrowth => SelectedNovel is not null && !IsSelectedNovelLockedByBatch && !IsPlotGrowthBusy;
    public bool CanSendPlotGrowthChat => CanEditPlotGrowth && !IsBusy && !string.IsNullOrWhiteSpace(PlotGrowthChatInput);
    public bool CanExpandCoreSeedPlot => CanEditPlotGrowth && !IsBusy && !string.IsNullOrWhiteSpace(PlotCoreSeedPlot);

    public string PlotCoreSeedPlot
    {
        get => _currentPlotGrowthSession?.CoreSeedPlot ?? string.Empty;
        set
        {
            if (_currentPlotGrowthSession is null || _currentPlotGrowthSession.CoreSeedPlot == value) return;
            _currentPlotGrowthSession.CoreSeedPlot = value ?? string.Empty;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CanExpandCoreSeedPlot));
            RelayCommand.RaiseCanExecuteChanged();
            MarkPlotGrowthDirty();
        }
    }

    public int PlotTargetWordsPerEpisode
    {
        get => _currentPlotGrowthSession?.ScaleTarget.TargetWordsPerEpisode ?? 3000;
        set
        {
            if (_currentPlotGrowthSession is null) return;
            var clamped = Math.Clamp(value, 300, 30000);
            if (_currentPlotGrowthSession.ScaleTarget.TargetWordsPerEpisode == clamped) return;
            _currentPlotGrowthSession.ScaleTarget.TargetWordsPerEpisode = clamped;
            _currentPlotGrowthSession.ScaleTarget.IsUserCustomized = true;
            OnPropertyChanged();
            RefreshPlotScaleAndProgress();
            MarkPlotGrowthDirty();
        }
    }

    public int PlotTargetEpisodeCount
    {
        get => _currentPlotGrowthSession?.ScaleTarget.TargetEpisodeCount ?? 10;
        set
        {
            if (_currentPlotGrowthSession is null) return;
            var clamped = Math.Clamp(value, 1, 200);
            if (_currentPlotGrowthSession.ScaleTarget.TargetEpisodeCount == clamped) return;
            _currentPlotGrowthSession.ScaleTarget.TargetEpisodeCount = clamped;
            _currentPlotGrowthSession.ScaleTarget.IsUserCustomized = true;
            OnPropertyChanged();
            RefreshPlotScaleAndProgress();
            MarkPlotGrowthDirty();
        }
    }

    public bool PlotIncludeExistingContext
    {
        get => _currentPlotGrowthSession?.IncludeExistingBibleAndConcept ?? true;
        set
        {
            if (_currentPlotGrowthSession is null || _currentPlotGrowthSession.IncludeExistingBibleAndConcept == value) return;
            _currentPlotGrowthSession.IncludeExistingBibleAndConcept = value;
            OnPropertyChanged();
            MarkPlotGrowthDirty();
        }
    }

    public string PlotTotalTargetCharsDisplay =>
        LocalizationService.Instance.Format("PlotGrowth.Scale.TotalChars", PlotTargetWordsPerEpisode * PlotTargetEpisodeCount);

    public string PlotScaleEngineSummary => _currentPlotScaleEstimate?.EngineSummary ?? ConsultationEngineSummary;

    public string PlotScaleRecommendationDisplay => _currentPlotScaleEstimate is null
        ? string.Empty
        : LocalizationService.Instance.Format(
            "PlotGrowth.Scale.RecommendedLine",
            _currentPlotScaleEstimate.RecommendedWordsPerEpisode,
            _currentPlotScaleEstimate.RecommendedEpisodeCount);

    public string PlotScaleCapacityLimitsDisplay => _currentPlotScaleEstimate is null
        ? string.Empty
        : LocalizationService.Instance.Format(
            "PlotGrowth.Scale.CapacityLimitsLine",
            _currentPlotScaleEstimate.MaxEpisodesAllSummaries,
            _currentPlotScaleEstimate.MaxEpisodesCompressedSummaries,
            _currentPlotScaleEstimate.MaxEpisodesFullBodySingleCall);

    public string PlotScaleFeasibilityText => _currentPlotScaleEstimate?.FeasibilityMessage ?? string.Empty;
    public bool IsPlotScaleComfortable => _currentPlotScaleEstimate?.FeasibilityLevel == ScaleFeasibilityLevel.Comfortable;
    public bool IsPlotScaleCompact => _currentPlotScaleEstimate?.FeasibilityLevel == ScaleFeasibilityLevel.Compact;
    public bool IsPlotScaleOvercrowded => _currentPlotScaleEstimate?.FeasibilityLevel == ScaleFeasibilityLevel.Overcrowded;

    private string _plotGrowthProgressHeadline = string.Empty;
    public string PlotGrowthProgressHeadline
    {
        get => _plotGrowthProgressHeadline;
        private set => SetProperty(ref _plotGrowthProgressHeadline, value);
    }

    private double _plotGrowthProgressPercent;
    public double PlotGrowthProgressPercent
    {
        get => _plotGrowthProgressPercent;
        private set => SetProperty(ref _plotGrowthProgressPercent, value);
    }

    public bool HasPlotPendingBeatProposals => PlotPendingBeatProposals.Count > 0;
    public bool HasPlotPendingCharacterProposals => PlotPendingCharacterProposals.Count > 0;
    public bool HasPlotAdoptedCharacters => PlotAdoptedCharacters.Count > 0;
    public bool HasPlotCreativeInvitations => PlotCreativeInvitations.Count > 0;
    public bool HasPlotOrganizedStructure => _currentPlotGrowthSession?.OrganizedStructure is { Chapters.Count: > 0 };

    public string PlotOrganizedStructureSummary
    {
        get
        {
            var org = _currentPlotGrowthSession?.OrganizedStructure;
            if (org is null || org.Chapters.Count == 0) return string.Empty;
            var epTotal = org.Chapters.Sum(c => c.Episodes.Count);
            return LocalizationService.Instance.Format("PlotGrowth.Organize.ReadyBadge", org.Chapters.Count, epTotal);
        }
    }

    private void InitializePlotGrowthCommands()
    {
        RefreshPlotGrowthOptions();

        SwitchConsultationSubModeCommand = new RelayCommand(p => { if (p is string mode) ActiveConsultationSubMode = mode; });
        RecalculatePlotScaleCommand = new AsyncRelayCommand(() => RecalculatePlotScaleAsync(applyIfNotCustomized: false), () => SelectedNovel is not null && !IsPlotGrowthBusy, HandleAsyncError);
        ApplyRecommendedPlotScaleCommand = new RelayCommand(ApplyRecommendedPlotScale, () => CanEditPlotGrowth && _currentPlotScaleEstimate is not null);
        SyncSeedFromConsultationCommand = new RelayCommand(SyncSeedFromConsultation, () => CanEditPlotGrowth);

        RequestPlotAutoProposalsCommand = new AsyncRelayCommand(() => RunPlotGrowthAiAsync(null, null, string.Empty), () => CanEditPlotGrowth && !IsBusy, HandleAsyncError);
        RequestPlotProposalsByAngleCommand = new AsyncRelayCommand(
            p => RunPlotGrowthAiAsync(p is PlotExpansionAngle a ? a : null, null, string.Empty),
            _ => CanEditPlotGrowth && !IsBusy,
            HandleAsyncError);
        RequestPlotProposalsByArcStageCommand = new AsyncRelayCommand(
            p => RunPlotGrowthAiAsync(null, p is PlotArcStage s ? s : null, string.Empty),
            _ => CanEditPlotGrowth && !IsBusy,
            HandleAsyncError);
        SendPlotGrowthChatCommand = new AsyncRelayCommand(
            () => RunPlotGrowthAiAsync(null, null, PlotGrowthChatInput),
            () => CanSendPlotGrowthChat,
            HandleAsyncError);
        DeletePlotGrowthTurnCommand = new RelayCommand(
            p => { if (p is ConsultationTurnViewModel vm) DeletePlotGrowthTurn(vm); },
            p => CanEditPlotGrowth && p is ConsultationTurnViewModel);
        CancelPlotGrowthCommand = new RelayCommand(() => _plotGrowthCts?.Cancel(), () => IsPlotGrowthBusy);
        UsePlotInvitationCommand = new RelayCommand(p =>
        {
            if (p is string text && !string.IsNullOrWhiteSpace(text))
            {
                PlotGrowthChatInput = string.IsNullOrWhiteSpace(PlotGrowthChatInput)
                    ? text
                    : $"{PlotGrowthChatInput.TrimEnd()}{Environment.NewLine}{text}";
            }
        });

        AdoptPlotBeatProposalCommand = new RelayCommand(p => { if (p is PlotBeatProposalViewModel vm) AdoptPlotBeatProposal(vm); }, p => CanEditPlotGrowth && p is PlotBeatProposalViewModel);
        RejectPlotBeatProposalCommand = new RelayCommand(p => { if (p is PlotBeatProposalViewModel vm) RejectPlotBeatProposal(vm); }, p => CanEditPlotGrowth && p is PlotBeatProposalViewModel);
        AdoptPlotCharacterProposalCommand = new RelayCommand(p => { if (p is PlotCharacterProposalViewModel vm) AdoptPlotCharacterProposal(vm, syncToConsultation: true); }, p => CanEditPlotGrowth && p is PlotCharacterProposalViewModel);
        RejectPlotCharacterProposalCommand = new RelayCommand(p => { if (p is PlotCharacterProposalViewModel vm) RejectPlotCharacterProposal(vm); }, p => CanEditPlotGrowth && p is PlotCharacterProposalViewModel);
        SyncPlotCharacterToConceptCommand = new RelayCommand(p => { if (p is PlotGrowthCharacterViewModel vm) SyncPlotCharacterToConsultation(vm); }, p => CanEditPlotGrowth && p is PlotGrowthCharacterViewModel);

        AddManualPlotBeatCommand = new RelayCommand(AddManualPlotBeat, () => CanEditPlotGrowth);
        RemovePlotBeatCommand = new RelayCommand(p => { if (p is PlotBeatViewModel vm && vm.CanDelete) RemovePlotBeat(vm); }, p => CanEditPlotGrowth && p is PlotBeatViewModel { CanDelete: true });
        MovePlotBeatUpCommand = new RelayCommand(p => { if (p is PlotBeatViewModel vm) MovePlotBeat(vm, -1); }, p => CanEditPlotGrowth && p is PlotBeatViewModel);
        MovePlotBeatDownCommand = new RelayCommand(p => { if (p is PlotBeatViewModel vm) MovePlotBeat(vm, 1); }, p => CanEditPlotGrowth && p is PlotBeatViewModel);
        OpenPlotBeatReorderCommand = new RelayCommand(OpenPlotBeatReorderDialog, () => CanEditPlotGrowth && PlotBeats.Count >= 2);

        OrganizePlotWithAiCommand = new AsyncRelayCommand(OrganizePlotWithAiAsync, () => CanEditPlotGrowth && !IsBusy && PlotBeats.Count > 0, HandleAsyncError);
        OrganizePlotMechanicallyCommand = new RelayCommand(OrganizePlotMechanically, () => CanEditPlotGrowth && PlotBeats.Count > 0);
        OpenPlotGrowthHandoffCommand = new RelayCommand(ExecutePlotGrowthHandoff, () => CanEditPlotGrowth && (PlotBeats.Count > 0 || PlotAdoptedCharacters.Count > 0));
        SavePlotGrowthSessionCommand = new RelayCommand(() => SavePlotGrowthSession(showStatus: true), () => SelectedNovel is not null && _currentPlotGrowthSession is not null);
        ClearUnlockedPlotGrowthCommand = new RelayCommand(ClearUnlockedPlotGrowthItems, () => CanEditPlotGrowth && _currentPlotGrowthSession is not null);
        ExpandCoreSeedPlotCommand = new AsyncRelayCommand(async () => { await ExpandCoreSeedPlotAsync(); }, () => CanExpandCoreSeedPlot, HandleAsyncError);
    }

    private void RefreshPlotGrowthOptions()
    {
        var loc = LocalizationService.Instance;
        if (PlotExpansionAngleOptions.Count == 0)
        {
            foreach (var a in Enum.GetValues<PlotExpansionAngle>())
            {
                PlotExpansionAngleOptions.Add(new PlotExpansionAngleOption(a, loc.Get($"PlotGrowth.Angle.{a}")));
            }
        }
        else
        {
            foreach (var opt in PlotExpansionAngleOptions) opt.DisplayName = loc.Get($"PlotGrowth.Angle.{opt.Angle}");
        }

        if (PlotArcStageOptions.Count == 0)
        {
            foreach (var s in Enum.GetValues<PlotArcStage>())
            {
                PlotArcStageOptions.Add(new PlotArcStageOption(s, loc.Get($"PlotGrowth.Arc.{s}")));
            }
        }
        else
        {
            foreach (var opt in PlotArcStageOptions) opt.DisplayName = loc.Get($"PlotGrowth.Arc.{opt.Stage}");
        }
    }

    internal void RefreshPlotGrowthLocalization()
    {
        RefreshPlotGrowthOptions();
        foreach (var b in PlotBeats) b.RefreshLocalization();
        foreach (var p in PlotPendingBeatProposals) p.RefreshLocalization();
        foreach (var c in PlotAdoptedCharacters) c.RefreshState();
        foreach (var t in PlotGrowthTurns) t.RefreshLocalization();
        RefreshPlotScaleAndProgress();
        OnPropertyChanged(nameof(PlotOrganizedStructureSummary));
    }

    private ConsultationSession? GetConsultationSessionForSelectedNovel(bool createIfMissing = false)
    {
        if (SelectedNovel is null)
        {
            return null;
        }

        if (_currentConsultationSession is not null &&
            string.Equals(_consultationLoadedNovelId, SelectedNovel.Id, StringComparison.Ordinal) &&
            string.Equals(_currentConsultationSession.NovelId, SelectedNovel.Id, StringComparison.Ordinal))
        {
            return _currentConsultationSession;
        }

        var loaded = Repository.LoadConsultationSession(SelectedNovel.Model);
        if (loaded is not null)
        {
            loaded.EnsureNonNullMembers();
            return loaded;
        }

        if (!createIfMissing)
        {
            return null;
        }

        return new ConsultationSession
        {
            NovelId = SelectedNovel.Id,
            SeedPlot = _currentPlotGrowthSession?.CoreSeedPlot ?? string.Empty,
            IncludeExistingNovelContext = true
        };
    }

    public void EnsurePlotGrowthLoaded(bool forceReload = false)
    {
        if (SelectedNovel is null)
        {
            ClearPlotGrowthViewState();
            return;
        }

        if (!forceReload &&
            string.Equals(_plotGrowthLoadedNovelId, SelectedNovel.Id, StringComparison.Ordinal) &&
            _currentPlotGrowthSession is not null)
        {
            NotifyConsultationModeHeaderProperties();
            RefreshPlotScaleAndProgress();
            return;
        }

        var isNovelSwitch = !string.Equals(_plotGrowthLoadedNovelId, SelectedNovel.Id, StringComparison.Ordinal);
        _suppressPlotGrowthDirty = true;
        try
        {
            var loaded = Repository.LoadPlotGrowthSession(SelectedNovel.Model);
            var isBrandNew = loaded is null;
            _currentPlotGrowthSession = loaded ?? new PlotGrowthSession
            {
                NovelId = SelectedNovel.Id,
                IncludeExistingBibleAndConcept = true
            };
            _currentPlotGrowthSession.EnsureNonNullMembers();

            // If brand-new and Consultation Mode for THIS SAME NOVEL already has a SeedPlot, inherit it cleanly (without auto-creating a beat)
            if (isBrandNew && string.IsNullOrWhiteSpace(_currentPlotGrowthSession.CoreSeedPlot))
            {
                var consult = GetConsultationSessionForSelectedNovel();
                if (consult is not null && !string.IsNullOrWhiteSpace(consult.SeedPlot))
                {
                    _currentPlotGrowthSession.CoreSeedPlot = consult.SeedPlot;
                }
            }

            _plotGrowthLoadedNovelId = SelectedNovel.Id;
            _isPlotGrowthSessionDirty = false;
            PlotGrowthWarningBanner = string.Empty;
            PlotGrowthStatusBanner = string.Empty;
            if (isNovelSwitch)
            {
                PlotGrowthChatInput = string.Empty;
            }

            SyncPlotGrowthToCollections();
            RefreshPlotScaleAndProgress();
            NotifyConsultationModeHeaderProperties();
            NotifyAllPlotGrowthProperties();

            // Trigger non-blocking async Ollama context probe only when Ollama auto-detection is needed
            if (Settings.TextAiProvider == TextAiProviderKind.Ollama && Settings.OllamaContextLength is null)
            {
                _ = RecalculatePlotScaleAsync(applyIfNotCustomized: isBrandNew);
            }
            else if (isBrandNew && !_currentPlotGrowthSession.ScaleTarget.IsUserCustomized && _currentPlotScaleEstimate is not null)
            {
                _currentPlotGrowthSession.ScaleTarget.TargetWordsPerEpisode = _currentPlotScaleEstimate.RecommendedWordsPerEpisode;
                _currentPlotGrowthSession.ScaleTarget.TargetEpisodeCount = _currentPlotScaleEstimate.RecommendedEpisodeCount;
                OnPropertyChanged(nameof(PlotTargetWordsPerEpisode));
                OnPropertyChanged(nameof(PlotTargetEpisodeCount));
                RefreshPlotScaleAndProgress();
            }
        }
        finally
        {
            _suppressPlotGrowthDirty = false;
        }
    }

    public async Task RecalculatePlotScaleAsync(bool applyIfNotCustomized = false)
    {
        if (SelectedNovel is null) return;
        _plotScaleOfflineFallback = false;

        if (Settings.TextAiProvider == TextAiProviderKind.Ollama)
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(4));
                _detectedOllamaModelInfo = await OllamaClient.GetModelContextInfoAsync(Settings, Settings.OllamaModel, cts.Token);
                _detectedOllamaRunningCtx = Settings.OllamaContextLength is > 0
                    ? null
                    : await OllamaClient.GetRunningModelContextLengthAsync(Settings, Settings.OllamaModel, cts.Token);
                _plotScaleOfflineFallback = _detectedOllamaModelInfo is null && _detectedOllamaRunningCtx is null;
            }
            catch
            {
                _detectedOllamaModelInfo = null;
                _detectedOllamaRunningCtx = null;
                _plotScaleOfflineFallback = true;
            }
        }

        RefreshPlotScaleAndProgress();

        if (applyIfNotCustomized &&
            _currentPlotGrowthSession is not null &&
            !_currentPlotGrowthSession.ScaleTarget.IsUserCustomized &&
            _currentPlotScaleEstimate is not null)
        {
            _suppressPlotGrowthDirty = true;
            try
            {
                _currentPlotGrowthSession.ScaleTarget.TargetWordsPerEpisode = _currentPlotScaleEstimate.RecommendedWordsPerEpisode;
                _currentPlotGrowthSession.ScaleTarget.TargetEpisodeCount = _currentPlotScaleEstimate.RecommendedEpisodeCount;
                OnPropertyChanged(nameof(PlotTargetWordsPerEpisode));
                OnPropertyChanged(nameof(PlotTargetEpisodeCount));
                RefreshPlotScaleAndProgress();
            }
            finally
            {
                _suppressPlotGrowthDirty = false;
            }
        }
    }

    private void ApplyRecommendedPlotScale()
    {
        if (_currentPlotGrowthSession is null || _currentPlotScaleEstimate is null) return;
        _currentPlotGrowthSession.ScaleTarget.TargetWordsPerEpisode = _currentPlotScaleEstimate.RecommendedWordsPerEpisode;
        _currentPlotGrowthSession.ScaleTarget.TargetEpisodeCount = _currentPlotScaleEstimate.RecommendedEpisodeCount;
        _currentPlotGrowthSession.ScaleTarget.IsUserCustomized = false;
        OnPropertyChanged(nameof(PlotTargetWordsPerEpisode));
        OnPropertyChanged(nameof(PlotTargetEpisodeCount));
        RefreshPlotScaleAndProgress();
        MarkPlotGrowthDirty();
    }

    private void SyncSeedFromConsultation()
    {
        if (SelectedNovel is null || _currentPlotGrowthSession is null) return;
        var consult = GetConsultationSessionForSelectedNovel();
        if (consult is null || string.IsNullOrWhiteSpace(consult.SeedPlot))
        {
            StatusMessage = LocalizationService.Instance.Get("PlotGrowth.Status.NoConsultSeed");
            return;
        }

        PlotCoreSeedPlot = consult.SeedPlot;
        RefreshPlotScaleAndProgress();
        SavePlotGrowthSession(showStatus: false);
        StatusMessage = LocalizationService.Instance.Get("PlotGrowth.Status.SeedSynced");
    }

    public async Task<bool> ExpandCoreSeedPlotAsync()
    {
        if (SelectedNovel is null || IsSelectedNovelLockedByBatch || IsBusy || IsPlotGrowthBusy) return false;
        EnsurePlotGrowthLoaded();
        if (_currentPlotGrowthSession is null) return false;

        var loc = LocalizationService.Instance;
        var seed = _currentPlotGrowthSession.CoreSeedPlot?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(seed))
        {
            PlotGrowthWarningBanner = loc.Get("PlotGrowth.Status.SeedExpandEmpty");
            return false;
        }

        var novel = SelectedNovel.Model;
        var session = _currentPlotGrowthSession;

        IsPlotGrowthBusy = true;
        PlotGrowthWarningBanner = string.Empty;
        PlotGrowthStatusBanner = loc.Get("PlotGrowth.Status.ExpandingSeed");
        _plotGrowthCts?.Dispose();
        _plotGrowthCts = new CancellationTokenSource();
        var ct = _plotGrowthCts.Token;

        try
        {
            var effectiveCtx = await ResolveEffectiveContextLengthForConsultationAsync(ct);
            var existingEpisodes = _episodesByNovelId.TryGetValue(novel.Id, out var eps) ? eps : [];
            var consultSession = GetConsultationSessionForSelectedNovel();

            var ctxBuild = PlotGrowthContextBuilder.BuildContext(
                novel,
                session,
                consultSession,
                existingEpisodes,
                seed,
                effectiveCtx);

            var result = await AiService.ExpandSeedPlotAsync(
                new PlotSeedExpandRequest
                {
                    Novel = novel,
                    Session = session,
                    SeedPlot = seed,
                    AssembledContext = ctxBuild.AssembledContext
                },
                Settings,
                ct);

            var added = PlotGrowthService.ApplyExpandedSeedBeats(session, result.Beats);
            var addedChars = PlotGrowthService.EnqueueSeedCharacterProposals(session, novel, consultSession, result.CharacterProposals);
            SyncPlotBeatsToCollection();
            SyncPlotProposalsToCollections();
            RefreshPlotScaleAndProgress();
            SavePlotGrowthSession(showStatus: false);
            StatusMessage = addedChars > 0
                ? loc.Format("PlotGrowth.Status.SeedExpandedWithCharacters", added, addedChars)
                : loc.Format("PlotGrowth.Status.SeedExpanded", added);
            return added > 0 || addedChars > 0;
        }
        catch (OperationCanceledException)
        {
            StatusMessage = loc.Get("Status.Canceled");
            return false;
        }
        catch (Exception ex)
        {
            PlotGrowthWarningBanner = ex.Message;
            return false;
        }
        finally
        {
            IsPlotGrowthBusy = false;
            PlotGrowthStatusBanner = string.Empty;
            NotifyAllPlotGrowthProperties();
        }
    }

    private void RefreshPlotScaleAndProgress()
    {
        if (SelectedNovel is null || _currentPlotGrowthSession is null)
        {
            _currentPlotScaleEstimate = null;
            PlotArcBalanceItems.Clear();
            PlotGrowthProgressHeadline = string.Empty;
            PlotGrowthProgressPercent = 0;
            return;
        }

        var consult = GetConsultationSessionForSelectedNovel();
        _currentPlotScaleEstimate = NovelScaleEstimator.Estimate(
            Settings,
            SelectedNovel.Model,
            consult,
            _detectedOllamaModelInfo,
            _detectedOllamaRunningCtx,
            _plotScaleOfflineFallback,
            _currentPlotGrowthSession.ScaleTarget.TargetWordsPerEpisode,
            _currentPlotGrowthSession.ScaleTarget.TargetEpisodeCount);

        _currentPlotGrowthSession.ScaleTarget.LastEstimatedContextLength = _currentPlotScaleEstimate.EffectiveContextLength;
        _currentPlotGrowthSession.ScaleTarget.LastRecommendedWordsPerEpisode = _currentPlotScaleEstimate.RecommendedWordsPerEpisode;
        _currentPlotGrowthSession.ScaleTarget.LastRecommendedEpisodeCount = _currentPlotScaleEstimate.RecommendedEpisodeCount;

        var progress = PlotGrowthService.ComputeProgress(_currentPlotGrowthSession);
        PlotGrowthProgressPercent = Math.Min(100.0, progress.CoveragePercent);

        var loc = LocalizationService.Instance;
        var currentChars = (int)Math.Round(progress.CurrentEpisodes * progress.TargetWordsPerEpisode);
        var targetChars = progress.TargetEpisodes * progress.TargetWordsPerEpisode;
        PlotGrowthProgressHeadline = progress.IsUnderfed
            ? loc.Format("PlotGrowth.Progress.Underfed", progress.CurrentEpisodes, progress.TargetEpisodes, currentChars, targetChars, progress.MissingEpisodes)
            : progress.IsOverloaded
                ? loc.Format("PlotGrowth.Progress.Overloaded", progress.CurrentEpisodes, progress.TargetEpisodes, currentChars, targetChars)
                : loc.Format("PlotGrowth.Progress.Healthy", progress.CurrentEpisodes, progress.TargetEpisodes, currentChars, targetChars);

        PlotArcBalanceItems.Clear();
        foreach (var bal in progress.StageBalances)
        {
            PlotArcBalanceItems.Add(new PlotArcBalanceItemViewModel(bal));
        }

        OnPropertyChanged(nameof(PlotTotalTargetCharsDisplay));
        OnPropertyChanged(nameof(PlotScaleEngineSummary));
        OnPropertyChanged(nameof(PlotScaleRecommendationDisplay));
        OnPropertyChanged(nameof(PlotScaleCapacityLimitsDisplay));
        OnPropertyChanged(nameof(PlotScaleFeasibilityText));
        OnPropertyChanged(nameof(IsPlotScaleComfortable));
        OnPropertyChanged(nameof(IsPlotScaleCompact));
        OnPropertyChanged(nameof(IsPlotScaleOvercrowded));
    }

    internal void SavePlotGrowthSessionIfDirty()
    {
        if (!_isPlotGrowthSessionDirty || _currentPlotGrowthSession is null) return;
        var targetNovel = Novels.FirstOrDefault(n => string.Equals(n.Id, _plotGrowthLoadedNovelId, StringComparison.Ordinal))?.Model
                          ?? SelectedNovel?.Model;
        if (targetNovel is null || !_currentPlotGrowthSession.HasAnyUserContent())
        {
            _isPlotGrowthSessionDirty = false;
            return;
        }

        var md = PlotGrowthService.BuildStandalonePlotGrowthMarkdown(targetNovel, _currentPlotGrowthSession);
        Repository.SavePlotGrowthSession(targetNovel, _currentPlotGrowthSession, md);
        _isPlotGrowthSessionDirty = false;
    }

    public void SavePlotGrowthSession(bool showStatus = true)
    {
        if (SelectedNovel is null || _currentPlotGrowthSession is null) return;
        var md = PlotGrowthService.BuildStandalonePlotGrowthMarkdown(SelectedNovel.Model, _currentPlotGrowthSession);
        Repository.SavePlotGrowthSession(SelectedNovel.Model, _currentPlotGrowthSession, md);
        _isPlotGrowthSessionDirty = false;
        if (showStatus)
        {
            StatusMessage = LocalizationService.Instance.Get("PlotGrowth.Status.Saved");
        }
    }

    private void ClearUnlockedPlotGrowthItems()
    {
        if (_currentPlotGrowthSession is null || !CanEditPlotGrowth) return;
        var loc = LocalizationService.Instance;
        if (ConfirmConsultationActionHandler is not null &&
            !ConfirmConsultationActionHandler(
                loc.Get("Consult.Dialog.ClearUnlockedTitle"),
                loc.Get("PlotGrowth.Dialog.ClearUnlockedBody")))
        {
            return;
        }

        var cleared = PlotGrowthService.ClearUnlockedItems(_currentPlotGrowthSession);

        _suppressPlotGrowthDirty = true;
        try
        {
            SyncPlotGrowthToCollections();
            RefreshPlotScaleAndProgress();
            NotifyAllPlotGrowthProperties();
        }
        finally
        {
            _suppressPlotGrowthDirty = false;
        }

        SavePlotGrowthSession(showStatus: false);
        StatusMessage = loc.Format("PlotGrowth.Status.UnlockedCleared", cleared);
        RelayCommand.RaiseCanExecuteChanged();
    }

    private void DeletePlotGrowthTurn(ConsultationTurnViewModel vm)
    {
        if (_currentPlotGrowthSession is null || !CanEditPlotGrowth) return;
        _currentPlotGrowthSession.Messages.Remove(vm.Model);
        PlotGrowthTurns.Remove(vm);

        PlotCreativeInvitations.Clear();
        var lastAi = _currentPlotGrowthSession.Messages.LastOrDefault(m => m.IsAssistant && m.FollowUpQuestions.Count > 0);
        if (lastAi is not null)
        {
            foreach (var inv in lastAi.FollowUpQuestions)
            {
                PlotCreativeInvitations.Add(inv);
            }
        }
        OnPropertyChanged(nameof(HasPlotCreativeInvitations));

        SavePlotGrowthSession(showStatus: false);
        StatusMessage = LocalizationService.Instance.Get("Consult.Status.TurnDeleted");
        RelayCommand.RaiseCanExecuteChanged();
    }

    private void InvalidateOrganizedStructure()
    {
        if (_currentPlotGrowthSession?.OrganizedStructure is null) return;
        _currentPlotGrowthSession.OrganizedStructure = null;
        OnPropertyChanged(nameof(HasPlotOrganizedStructure));
        OnPropertyChanged(nameof(PlotOrganizedStructureSummary));
    }

    private void MarkPlotGrowthDirty()
    {
        if (_suppressPlotGrowthDirty) return;
        _isPlotGrowthSessionDirty = true;
        InvalidateOrganizedStructure();
        RefreshPlotScaleAndProgress();
        RelayCommand.RaiseCanExecuteChanged();
    }

    private void ClearPlotGrowthViewState()
    {
        _currentPlotGrowthSession = null;
        _plotGrowthLoadedNovelId = null;
        _isPlotGrowthSessionDirty = false;
        _currentPlotScaleEstimate = null;
        PlotBeats.Clear();
        PlotPendingBeatProposals.Clear();
        PlotPendingCharacterProposals.Clear();
        PlotAdoptedCharacters.Clear();
        PlotGrowthTurns.Clear();
        PlotCreativeInvitations.Clear();
        PlotArcBalanceItems.Clear();
        PlotGrowthChatInput = string.Empty;
        PlotGrowthStatusBanner = string.Empty;
        PlotGrowthWarningBanner = string.Empty;
        NotifyConsultationModeHeaderProperties();
        NotifyAllPlotGrowthProperties();
    }

    private void SyncPlotGrowthToCollections()
    {
        SyncPlotBeatsToCollection();
        SyncPlotProposalsToCollections();
        PlotAdoptedCharacters.Clear();
        PlotGrowthTurns.Clear();
        PlotCreativeInvitations.Clear();

        if (_currentPlotGrowthSession is null) return;

        foreach (var ch in _currentPlotGrowthSession.AdoptedCharacters)
        {
            PlotAdoptedCharacters.Add(new PlotGrowthCharacterViewModel(ch));
        }

        foreach (var turn in _currentPlotGrowthSession.Messages)
        {
            PlotGrowthTurns.Add(new ConsultationTurnViewModel(turn));
        }

        var lastAi = _currentPlotGrowthSession.Messages.LastOrDefault(m => m.IsAssistant && m.FollowUpQuestions.Count > 0);
        if (lastAi is not null)
        {
            foreach (var inv in lastAi.FollowUpQuestions)
            {
                PlotCreativeInvitations.Add(inv);
            }
        }

        OnPropertyChanged(nameof(HasPlotAdoptedCharacters));
        OnPropertyChanged(nameof(HasPlotCreativeInvitations));
        OnPropertyChanged(nameof(HasPlotOrganizedStructure));
        OnPropertyChanged(nameof(PlotOrganizedStructureSummary));
    }

    private void SyncPlotBeatsToCollection()
    {
        PlotBeats.Clear();
        if (_currentPlotGrowthSession is null) return;
        foreach (var b in _currentPlotGrowthSession.Beats.OrderBy(x => x.Order))
        {
            PlotBeats.Add(new PlotBeatViewModel(b, MarkPlotGrowthDirty));
        }
        RelayCommand.RaiseCanExecuteChanged();
    }

    private void SyncPlotProposalsToCollections()
    {
        PlotPendingBeatProposals.Clear();
        PlotPendingCharacterProposals.Clear();
        if (_currentPlotGrowthSession is null) return;

        foreach (var p in _currentPlotGrowthSession.PendingProposals.Where(x => x.Status == PlotProposalStatus.Pending))
        {
            PlotPendingBeatProposals.Add(new PlotBeatProposalViewModel(p));
        }
        foreach (var cp in _currentPlotGrowthSession.PendingCharacterProposals.Where(x => x.Status == PlotProposalStatus.Pending))
        {
            PlotPendingCharacterProposals.Add(new PlotCharacterProposalViewModel(cp));
        }

        OnPropertyChanged(nameof(HasPlotPendingBeatProposals));
        OnPropertyChanged(nameof(HasPlotPendingCharacterProposals));
        RelayCommand.RaiseCanExecuteChanged();
    }

    private void NotifyAllPlotGrowthProperties()
    {
        OnPropertyChanged(nameof(CanEditPlotGrowth));
        OnPropertyChanged(nameof(CanSendPlotGrowthChat));
        OnPropertyChanged(nameof(CanExpandCoreSeedPlot));
        OnPropertyChanged(nameof(PlotCoreSeedPlot));
        OnPropertyChanged(nameof(PlotTargetWordsPerEpisode));
        OnPropertyChanged(nameof(PlotTargetEpisodeCount));
        OnPropertyChanged(nameof(PlotIncludeExistingContext));
        OnPropertyChanged(nameof(PlotTotalTargetCharsDisplay));
        OnPropertyChanged(nameof(PlotScaleEngineSummary));
        OnPropertyChanged(nameof(PlotScaleRecommendationDisplay));
        OnPropertyChanged(nameof(PlotScaleCapacityLimitsDisplay));
        OnPropertyChanged(nameof(PlotScaleFeasibilityText));
        OnPropertyChanged(nameof(IsPlotScaleComfortable));
        OnPropertyChanged(nameof(IsPlotScaleCompact));
        OnPropertyChanged(nameof(IsPlotScaleOvercrowded));
        OnPropertyChanged(nameof(HasPlotPendingBeatProposals));
        OnPropertyChanged(nameof(HasPlotPendingCharacterProposals));
        OnPropertyChanged(nameof(HasPlotAdoptedCharacters));
        OnPropertyChanged(nameof(HasPlotCreativeInvitations));
        OnPropertyChanged(nameof(HasPlotOrganizedStructure));
        OnPropertyChanged(nameof(PlotOrganizedStructureSummary));
        RelayCommand.RaiseCanExecuteChanged();
    }

    public async Task RunPlotGrowthAiAsync(PlotExpansionAngle? angle, PlotArcStage? stage, string userMessage)
    {
        if (SelectedNovel is null || IsSelectedNovelLockedByBatch || IsBusy || IsPlotGrowthBusy) return;
        EnsurePlotGrowthLoaded();
        if (_currentPlotGrowthSession is null) return;

        var novel = SelectedNovel.Model;
        var session = _currentPlotGrowthSession;
        var loc = LocalizationService.Instance;

        // Default prompt when clicking quick buttons with empty chat box
        var effectiveMessage = userMessage?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(effectiveMessage))
        {
            if (angle.HasValue)
            {
                effectiveMessage = loc.Format("PlotGrowth.Prompt.QuickAngleMessage", loc.Get($"PlotGrowth.Angle.{angle.Value}"));
            }
            else if (stage.HasValue)
            {
                effectiveMessage = loc.Format("PlotGrowth.Prompt.QuickStageMessage", loc.Get($"PlotGrowth.Arc.{stage.Value}"));
            }
            else
            {
                var progress = PlotGrowthService.ComputeProgress(session);
                effectiveMessage = loc.Format("PlotGrowth.Prompt.AutoGapMessage", progress.MissingEpisodes, loc.Get($"PlotGrowth.Arc.{progress.RecommendedFocusStage}"));
            }
        }

        IsPlotGrowthBusy = true;
        PlotGrowthWarningBanner = string.Empty;
        PlotGrowthStatusBanner = loc.Get("PlotGrowth.Status.Thinking");
        _plotGrowthCts?.Dispose();
        _plotGrowthCts = new CancellationTokenSource();
        var ct = _plotGrowthCts.Token;

        try
        {
            var effectiveCtx = await ResolveEffectiveContextLengthForConsultationAsync(ct);
            var existingEpisodes = _episodesByNovelId.TryGetValue(novel.Id, out var eps) ? eps : [];
            var consultSession = GetConsultationSessionForSelectedNovel();

            var ctxBuild = PlotGrowthContextBuilder.BuildContext(
                novel,
                session,
                consultSession,
                existingEpisodes,
                effectiveMessage,
                effectiveCtx);

            var response = await AiService.GrowPlotAsync(
                new PlotGrowthConsultationRequest
                {
                    Novel = novel,
                    Session = session,
                    AssembledContext = ctxBuild.AssembledContext,
                    UserMessage = effectiveMessage,
                    RequestedAngle = angle,
                    RequestedArcStage = stage
                },
                Settings,
                ct);

            var userTurn = new ConsultationTurn { Role = "user", Content = effectiveMessage, CreatedAt = DateTimeOffset.Now };
            var aiTurn = new ConsultationTurn
            {
                Role = "assistant",
                Content = response.Reply,
                FollowUpQuestions = response.CreativeInvitations.ToList(),
                CreatedAt = DateTimeOffset.Now
            };
            session.Messages.Add(userTurn);
            session.Messages.Add(aiTurn);
            PlotGrowthTurns.Add(new ConsultationTurnViewModel(userTurn));
            PlotGrowthTurns.Add(new ConsultationTurnViewModel(aiTurn));

            PlotCreativeInvitations.Clear();
            foreach (var inv in response.CreativeInvitations) PlotCreativeInvitations.Add(inv);
            OnPropertyChanged(nameof(HasPlotCreativeInvitations));

            if (!string.IsNullOrWhiteSpace(userMessage))
            {
                PlotGrowthChatInput = string.Empty;
            }

            foreach (var p in response.Proposals)
            {
                session.PendingProposals.Add(p);
            }
            foreach (var cp in response.CharacterProposals)
            {
                session.PendingCharacterProposals.Add(cp);
            }
            SyncPlotProposalsToCollections();

            if (!string.IsNullOrWhiteSpace(response.ParseWarning))
            {
                PlotGrowthWarningBanner = response.ParseWarning;
            }

            SavePlotGrowthSession(showStatus: false);
            StatusMessage = loc.Format("PlotGrowth.Status.ProposalsReceived", response.Proposals.Count, response.CharacterProposals.Count);
        }
        catch (OperationCanceledException)
        {
            StatusMessage = loc.Get("PlotGrowth.Status.Canceled");
        }
        catch (OllamaContextOverflowException ex)
        {
            PlotGrowthWarningBanner = ex.Message;
            StatusMessage = ex.Message;
        }
        catch (Exception ex)
        {
            PlotGrowthWarningBanner = ex.Message;
            StatusMessage = loc.Format("PlotGrowth.Status.Failed", ex.Message);
        }
        finally
        {
            PlotGrowthStatusBanner = string.Empty;
            IsPlotGrowthBusy = false;
        }
    }

    private void AdoptPlotBeatProposal(PlotBeatProposalViewModel vm)
    {
        if (_currentPlotGrowthSession is null) return;
        PlotGrowthService.AdoptBeatProposal(_currentPlotGrowthSession, vm.Model);
        InvalidateOrganizedStructure();
        SyncPlotBeatsToCollection();
        SyncPlotProposalsToCollections();
        RefreshPlotScaleAndProgress();
        SavePlotGrowthSession(showStatus: false);
        StatusMessage = LocalizationService.Instance.Format("PlotGrowth.Status.BeatAdopted", vm.Title);
    }

    private void RejectPlotBeatProposal(PlotBeatProposalViewModel vm)
    {
        if (_currentPlotGrowthSession is null) return;
        PlotGrowthService.RejectBeatProposal(_currentPlotGrowthSession, vm.Model);
        SyncPlotProposalsToCollections();
        SavePlotGrowthSession(showStatus: false);
    }

    public void AdoptPlotCharacterProposal(PlotCharacterProposalViewModel vm, bool syncToConsultation = true)
    {
        if (SelectedNovel is null || _currentPlotGrowthSession is null) return;

        ConsultationSession? consultToSync = null;
        if (syncToConsultation)
        {
            consultToSync = GetConsultationSessionForSelectedNovel(createIfMissing: true);
        }

        PlotGrowthService.AdoptCharacterProposal(_currentPlotGrowthSession, vm.Model, consultToSync);
        if (consultToSync is not null)
        {
            var md = ConsultationConceptService.BuildStandaloneConceptMarkdown(SelectedNovel.Model, consultToSync);
            Repository.SaveConsultationSession(SelectedNovel.Model, consultToSync, md);
            if (_currentConsultationSession is not null && string.Equals(_consultationLoadedNovelId, SelectedNovel.Id, StringComparison.Ordinal))
            {
                _currentConsultationSession = consultToSync;
                SyncConsultationSessionToCollections();
            }
        }

        SyncPlotGrowthToCollections();
        SavePlotGrowthSession(showStatus: false);
        StatusMessage = LocalizationService.Instance.Format("PlotGrowth.Status.CharacterAdopted", vm.Name);
    }

    private void RejectPlotCharacterProposal(PlotCharacterProposalViewModel vm)
    {
        if (_currentPlotGrowthSession is null) return;
        PlotGrowthService.RejectCharacterProposal(_currentPlotGrowthSession, vm.Model);
        SyncPlotProposalsToCollections();
        SavePlotGrowthSession(showStatus: false);
    }

    private void SyncPlotCharacterToConsultation(PlotGrowthCharacterViewModel vm)
    {
        if (SelectedNovel is null || _currentPlotGrowthSession is null) return;
        var consult = GetConsultationSessionForSelectedNovel(createIfMissing: true);
        if (consult is null) return;

        var synced = PlotGrowthService.SyncCharacterToConsultationSession(vm.Model, consult);
        var md = ConsultationConceptService.BuildStandaloneConceptMarkdown(SelectedNovel.Model, consult);
        Repository.SaveConsultationSession(SelectedNovel.Model, consult, md);
        if (_currentConsultationSession is not null && string.Equals(_consultationLoadedNovelId, SelectedNovel.Id, StringComparison.Ordinal))
        {
            _currentConsultationSession = consult;
            SyncConsultationSessionToCollections();
        }

        vm.RefreshState();
        SavePlotGrowthSession(showStatus: false);
        StatusMessage = synced
            ? LocalizationService.Instance.Format("PlotGrowth.Status.CharacterSynced", vm.Name)
            : LocalizationService.Instance.Format("PlotGrowth.Status.CharacterLockedSkip", vm.Name);
    }

    private void AddManualPlotBeat()
    {
        EnsurePlotGrowthLoaded();
        if (_currentPlotGrowthSession is null) return;
        var progress = PlotGrowthService.ComputeProgress(_currentPlotGrowthSession);
        var beat = new PlotBeat
        {
            Order = _currentPlotGrowthSession.Beats.Count,
            Angle = PlotExpansionAngle.FreeIdea,
            ArcStage = progress.RecommendedFocusStage,
            EstimatedEpisodes = 1.0,
            Title = string.Empty,
            Source = PlotBeatSource.User
        };
        _currentPlotGrowthSession.Beats.Add(beat);
        PlotGrowthService.ReindexBeatOrders(_currentPlotGrowthSession);
        PlotBeats.Add(new PlotBeatViewModel(beat, MarkPlotGrowthDirty));
        MarkPlotGrowthDirty();
    }

    private void RemovePlotBeat(PlotBeatViewModel vm)
    {
        if (_currentPlotGrowthSession is null || vm.IsCoreSeed) return;
        _currentPlotGrowthSession.Beats.Remove(vm.Model);
        PlotBeats.Remove(vm);
        PlotGrowthService.ReindexBeatOrders(_currentPlotGrowthSession);
        foreach (var b in PlotBeats) b.NotifyOrderChanged();
        MarkPlotGrowthDirty();
    }

    private void MovePlotBeat(PlotBeatViewModel vm, int delta)
    {
        var idx = PlotBeats.IndexOf(vm);
        ReorderPlotBeat(idx, idx + delta);
    }

    public void ReorderPlotBeat(int oldIndex, int newIndex)
    {
        if (_currentPlotGrowthSession is null) return;
        if (oldIndex < 0 || newIndex < 0 || oldIndex >= PlotBeats.Count || newIndex >= PlotBeats.Count || oldIndex == newIndex)
        {
            return;
        }

        PlotBeats.Move(oldIndex, newIndex);
        _currentPlotGrowthSession.Beats.Clear();
        for (var i = 0; i < PlotBeats.Count; i++)
        {
            PlotBeats[i].Model.Order = i;
            _currentPlotGrowthSession.Beats.Add(PlotBeats[i].Model);
            PlotBeats[i].NotifyOrderChanged();
        }
        MarkPlotGrowthDirty();
    }

    private void OpenPlotBeatReorderDialog()
    {
        if (_currentPlotGrowthSession is null || _currentPlotGrowthSession.Beats.Count < 2) return;
        var dlg = new Views.PlotBeatReorderWindow(_currentPlotGrowthSession.Beats);
        var owner = System.Windows.Application.Current?.Windows.OfType<System.Windows.Window>().FirstOrDefault(w => w.IsActive)
                    ?? System.Windows.Application.Current?.MainWindow;
        if (owner is not null && owner != dlg)
        {
            dlg.Owner = owner;
        }

        if (dlg.ShowDialog() == true && dlg.ReorderedBeatIds is { Count: > 0 })
        {
            ApplyPlotBeatOrder(dlg.ReorderedBeatIds);
        }
    }

    public bool ApplyPlotBeatOrder(IReadOnlyList<string> orderedBeatIds)
    {
        if (_currentPlotGrowthSession is null) return false;
        if (!PlotGrowthService.ReorderBeatsByIdOrder(_currentPlotGrowthSession, orderedBeatIds))
        {
            return false;
        }

        SyncPlotBeatsToCollection();
        OnPropertyChanged(nameof(HasPlotOrganizedStructure));
        OnPropertyChanged(nameof(PlotOrganizedStructureSummary));
        SavePlotGrowthSession(showStatus: false);
        StatusMessage = LocalizationService.Instance.Get("PlotGrowth.Reorder.AppliedStatus");
        return true;
    }

    public async Task OrganizePlotWithAiAsync()
    {
        if (SelectedNovel is null || IsSelectedNovelLockedByBatch || IsBusy || IsPlotGrowthBusy) return;
        EnsurePlotGrowthLoaded();
        if (_currentPlotGrowthSession is null || _currentPlotGrowthSession.Beats.Count == 0) return;

        var novel = SelectedNovel.Model;
        var session = _currentPlotGrowthSession;
        var loc = LocalizationService.Instance;

        IsPlotGrowthBusy = true;
        PlotGrowthWarningBanner = string.Empty;
        PlotGrowthStatusBanner = loc.Get("PlotGrowth.Status.Organizing");
        _plotGrowthCts?.Dispose();
        _plotGrowthCts = new CancellationTokenSource();
        var ct = _plotGrowthCts.Token;

        try
        {
            var effectiveCtx = await ResolveEffectiveContextLengthForConsultationAsync(ct);
            var existingEpisodes = _episodesByNovelId.TryGetValue(novel.Id, out var eps) ? eps : [];
            var consult = GetConsultationSessionForSelectedNovel();
            var ctxBuild = PlotGrowthContextBuilder.BuildContext(novel, session, consult, existingEpisodes, string.Empty, effectiveCtx);

            var progress = PlotGrowthService.ComputeProgress(session);
            var effectiveTargetEpisodeCount = Math.Clamp(
                (int)Math.Round(progress.CurrentEpisodes, MidpointRounding.AwayFromZero),
                1,
                200);

            var organized = await AiService.OrganizePlotIntoChaptersAsync(
                new PlotOrganizeStructureRequest
                {
                    Novel = novel,
                    Session = session,
                    AssembledContext = ctxBuild.AssembledContext,
                    TargetEpisodeCount = effectiveTargetEpisodeCount,
                    TargetWordsPerEpisode = session.ScaleTarget.TargetWordsPerEpisode
                },
                Settings,
                ct);

            session.OrganizedStructure = new PlotChapterStructureDraft
            {
                Summary = organized.Summary,
                Chapters = organized.Chapters,
                GeneratedAt = DateTimeOffset.Now
            };
            OnPropertyChanged(nameof(HasPlotOrganizedStructure));
            OnPropertyChanged(nameof(PlotOrganizedStructureSummary));
            SavePlotGrowthSession(showStatus: false);
            StatusMessage = loc.Format("PlotGrowth.Status.OrganizedDone", organized.Chapters.Count, organized.Chapters.Sum(c => c.Episodes.Count));
        }
        catch (OperationCanceledException)
        {
            StatusMessage = loc.Get("PlotGrowth.Status.Canceled");
        }
        catch (Exception ex)
        {
            PlotGrowthWarningBanner = ex.Message;
            StatusMessage = loc.Format("PlotGrowth.Status.Failed", ex.Message);
        }
        finally
        {
            PlotGrowthStatusBanner = string.Empty;
            IsPlotGrowthBusy = false;
        }
    }

    public void OrganizePlotMechanically()
    {
        if (SelectedNovel is null || _currentPlotGrowthSession is null || _currentPlotGrowthSession.Beats.Count == 0) return;
        _currentPlotGrowthSession.OrganizedStructure = PlotGrowthService.BuildMechanicalStructureFromBeats(_currentPlotGrowthSession);
        OnPropertyChanged(nameof(HasPlotOrganizedStructure));
        OnPropertyChanged(nameof(PlotOrganizedStructureSummary));
        SavePlotGrowthSession(showStatus: false);
        var org = _currentPlotGrowthSession.OrganizedStructure;
        StatusMessage = LocalizationService.Instance.Format("PlotGrowth.Status.OrganizedDone", org.Chapters.Count, org.Chapters.Sum(c => c.Episodes.Count));
    }

    private void ExecutePlotGrowthHandoff()
    {
        if (SelectedNovel is null || IsSelectedNovelLockedByBatch || _currentPlotGrowthSession is null) return;
        if (_currentPlotGrowthSession.OrganizedStructure is null && _currentPlotGrowthSession.Beats.Count > 0)
        {
            _currentPlotGrowthSession.OrganizedStructure = PlotGrowthService.BuildMechanicalStructureFromBeats(_currentPlotGrowthSession);
            OnPropertyChanged(nameof(HasPlotOrganizedStructure));
            OnPropertyChanged(nameof(PlotOrganizedStructureSummary));
        }

        var options = ShowPlotGrowthHandoffDialogHandler is not null
            ? ShowPlotGrowthHandoffDialogHandler(SelectedNovel.Model, _currentPlotGrowthSession)
            : new PlotGrowthHandoffOptions();
        if (options is null) return;

        ApplyPlotGrowthHandoff(options);
    }

    public PlotGrowthHandoffResult? ApplyPlotGrowthHandoff(PlotGrowthHandoffOptions options)
    {
        if (SelectedNovel is null || IsSelectedNovelLockedByBatch || _currentPlotGrowthSession is null) return null;

        var novel = SelectedNovel.Model;
        if (!_episodesByNovelId.TryGetValue(novel.Id, out var episodes))
        {
            episodes = Repository.LoadEpisodesForNovel(novel, readOnly: _readOnlyProbe, loadBodies: false);
            _episodesByNovelId[novel.Id] = episodes;
        }

        var consultSession = GetConsultationSessionForSelectedNovel();
        var result = PlotGrowthService.ApplyHandoff(
            Repository,
            novel,
            episodes,
            _currentPlotGrowthSession,
            consultSession,
            options);

        _isPlotGrowthSessionDirty = false;
        foreach (var c in PlotAdoptedCharacters) c.RefreshState();

        if (options.SendToConsultationMode || options.SyncAdoptedCharactersToConsultation)
        {
            _consultationLoadedNovelId = null;
        }
        if (result.AddedStoryBibleCharacters > 0 || result.AddedTreeChapters > 0 || result.AddedTreeEpisodes > 0)
        {
            _bibleSyncedNovelId = null;
            SelectedNovel.NotifyChanged();
            LoadSelectedNovelWorkspace();
            RebuildExplorerTree();
        }
        if (result.BatchDraftUpdated)
        {
            _batchLoadedNovelId = null;
            if (IsBatchActive) EnsureBatchWorkspaceLoaded(forceReload: true);
        }

        var loc = LocalizationService.Instance;
        var parts = new List<string>();
        if (result.AddedConsultationChapters > 0 || result.SyncedConsultationCharacters > 0)
            parts.Add(loc.Format("PlotGrowth.Handoff.PartConsult", result.AddedConsultationChapters, result.SyncedConsultationCharacters));
        if (result.BatchDraftUpdated)
            parts.Add(loc.Format("Consult.Handoff.PartBatch", result.AddedBatchPlanItems));
        if (result.AddedTreeChapters > 0 || result.AddedTreeEpisodes > 0)
            parts.Add(loc.Format("Consult.Handoff.PartTree", result.AddedTreeChapters, result.AddedTreeEpisodes));
        if (result.AddedStoryBibleCharacters > 0)
            parts.Add(loc.Format("PlotGrowth.Handoff.PartBibleChars", result.AddedStoryBibleCharacters));

        StatusMessage = parts.Count > 0
            ? loc.Format("Consult.Status.HandedOff", string.Join(" / ", parts))
            : loc.Get("Consult.Status.HandedOffNoChanges");

        return result;
    }
}
