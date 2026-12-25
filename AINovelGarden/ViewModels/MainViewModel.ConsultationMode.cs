using System.Collections.ObjectModel;
using System.Windows.Input;
using AINovelGarden.Infrastructure;
using AINovelGarden.Models;
using AINovelGarden.Services;

namespace AINovelGarden.ViewModels;

public sealed partial class MainViewModel
{
    private ConsultationSession? _currentConsultationSession;
    private string? _consultationLoadedNovelId;
    private bool _isConsultationSessionDirty;
    private bool _suppressConsultationDirty;
    private CancellationTokenSource? _consultationModeCts;

    public ObservableCollection<ConsultationFocusOption> ConsultationFocusOptions { get; } = [];
    public ObservableCollection<ConsultationTurnViewModel> ConceptConsultationTurns { get; } = [];
    public ObservableCollection<ConceptProposalViewModel> ConceptPendingProposals { get; } = [];
    public ObservableCollection<ConceptCharacterViewModel> ConceptCharacters { get; } = [];
    public ObservableCollection<ConceptRelationshipViewModel> ConceptRelationships { get; } = [];
    public ObservableCollection<ConceptLoreViewModel> ConceptLoreEntries { get; } = [];
    public ObservableCollection<ConceptForeshadowingViewModel> ConceptForeshadowings { get; } = [];
    public ObservableCollection<ConceptChapterPlanViewModel> ConceptChapterPlans { get; } = [];

    /// <summary>
    /// Optional UI dialog handler for confirming handoff options (wired to ConsultationHandoffWindow in MainWindow).
    /// </summary>
    public Func<NovelProject, ConsultationSession, ConsultationHandoffOptions?>? ShowConsultationHandoffDialogHandler { get; set; }

    /// <summary>
    /// Optional confirmation handler for destructive/reset consultation actions (wired to MessageBox in MainWindow).
    /// </summary>
    public Func<string, string, bool>? ConfirmConsultationActionHandler { get; set; }

    public ICommand SwitchConceptSubTabCommand { get; private set; } = null!;
    public ICommand SendConceptConsultationCommand { get; private set; } = null!;
    public ICommand CancelConsultationModeCommand { get; private set; } = null!;
    public ICommand ExtractConceptUpdatesCommand { get; private set; } = null!;
    public ICommand CompactConsultationHistoryCommand { get; private set; } = null!;
    public ICommand ResetConsultationHistoryOnlyCommand { get; private set; } = null!;
    public ICommand DeleteConceptTurnCommand { get; private set; } = null!;
    public ICommand UseFollowUpQuestionCommand { get; private set; } = null!;
    public ICommand ApproveConceptProposalCommand { get; private set; } = null!;
    public ICommand RejectConceptProposalCommand { get; private set; } = null!;
    public ICommand ApproveAllUnlockedConceptProposalsCommand { get; private set; } = null!;
    public ICommand RejectAllConceptProposalsCommand { get; private set; } = null!;
    public ICommand AddConceptCharacterCommand { get; private set; } = null!;
    public ICommand RemoveConceptCharacterCommand { get; private set; } = null!;
    public ICommand AddConceptRelationshipCommand { get; private set; } = null!;
    public ICommand RemoveConceptRelationshipCommand { get; private set; } = null!;
    public ICommand AddConceptLoreCommand { get; private set; } = null!;
    public ICommand RemoveConceptLoreCommand { get; private set; } = null!;
    public ICommand AddConceptForeshadowingCommand { get; private set; } = null!;
    public ICommand RemoveConceptForeshadowingCommand { get; private set; } = null!;
    public ICommand AddConceptChapterPlanCommand { get; private set; } = null!;
    public ICommand RemoveConceptChapterPlanCommand { get; private set; } = null!;
    public ICommand AddConceptEpisodeOutlineCommand { get; private set; } = null!;
    public ICommand RemoveConceptEpisodeOutlineCommand { get; private set; } = null!;
    public ICommand ImportExistingNovelToConceptCommand { get; private set; } = null!;
    public ICommand OpenConsultationHandoffCommand { get; private set; } = null!;
    public ICommand SaveConsultationSessionCommand { get; private set; } = null!;
    public ICommand ClearUnlockedConceptCommand { get; private set; } = null!;
    public ICommand ClearAllUnlockedConceptCommand { get; private set; } = null!;
    public ICommand FullResetConsultationModeCommand { get; private set; } = null!;

    private bool _isConsultationModeBusy;
    public bool IsConsultationModeBusy
    {
        get => _isConsultationModeBusy;
        private set
        {
            if (SetProperty(ref _isConsultationModeBusy, value))
            {
                OnPropertyChanged(nameof(CanSendConceptConsultation));
                OnPropertyChanged(nameof(CanEditConsultationMode));
                OnPropertyChanged(nameof(CanChangeUiLanguage));
                RelayCommand.RaiseCanExecuteChanged();
            }
        }
    }

    private string _consultationModeStatusBanner = string.Empty;
    public string ConsultationModeStatusBanner
    {
        get => _consultationModeStatusBanner;
        private set
        {
            if (SetProperty(ref _consultationModeStatusBanner, value))
            {
                OnPropertyChanged(nameof(HasConsultationModeStatusBanner));
            }
        }
    }

    public bool HasConsultationModeStatusBanner => !string.IsNullOrWhiteSpace(ConsultationModeStatusBanner);

    private string _consultationModeWarningBanner = string.Empty;
    public string ConsultationModeWarningBanner
    {
        get => _consultationModeWarningBanner;
        private set
        {
            if (SetProperty(ref _consultationModeWarningBanner, value))
            {
                OnPropertyChanged(nameof(HasConsultationModeWarningBanner));
            }
        }
    }

    public bool HasConsultationModeWarningBanner => !string.IsNullOrWhiteSpace(ConsultationModeWarningBanner);

    private string _conceptChatInput = string.Empty;
    public string ConceptChatInput
    {
        get => _conceptChatInput;
        set
        {
            if (SetProperty(ref _conceptChatInput, value))
            {
                OnPropertyChanged(nameof(CanSendConceptConsultation));
                RelayCommand.RaiseCanExecuteChanged();
            }
        }
    }

    private string _activeConceptSubTab = "Premise";
    public string ActiveConceptSubTab
    {
        get => _activeConceptSubTab;
        set
        {
            if (SetProperty(ref _activeConceptSubTab, value))
            {
                OnPropertyChanged(nameof(IsConceptPremiseActive));
                OnPropertyChanged(nameof(IsConceptWorldActive));
                OnPropertyChanged(nameof(IsConceptCharactersActive));
                OnPropertyChanged(nameof(IsConceptRelationshipsActive));
                OnPropertyChanged(nameof(IsConceptLoreActive));
                OnPropertyChanged(nameof(IsConceptForeshadowingActive));
                OnPropertyChanged(nameof(IsConceptChaptersActive));
            }
        }
    }

    public bool IsConceptPremiseActive => ActiveConceptSubTab == "Premise";
    public bool IsConceptWorldActive => ActiveConceptSubTab == "World";
    public bool IsConceptCharactersActive => ActiveConceptSubTab == "Characters";
    public bool IsConceptRelationshipsActive => ActiveConceptSubTab == "Relationships";
    public bool IsConceptLoreActive => ActiveConceptSubTab == "Lore";
    public bool IsConceptForeshadowingActive => ActiveConceptSubTab == "Foreshadowing";
    public bool IsConceptChaptersActive => ActiveConceptSubTab == "Chapters";

    public bool HasConsultationTargetNovel => SelectedNovel is not null;
    public bool HasNoConsultationTargetNovel => SelectedNovel is null;
    public bool CanEditConsultationMode => SelectedNovel is not null && !IsSelectedNovelLockedByBatch && !IsConsultationModeBusy;
    public bool CanSendConceptConsultation =>
        SelectedNovel is not null &&
        !IsSelectedNovelLockedByBatch &&
        !IsBusy &&
        !IsConsultationModeBusy &&
        !string.IsNullOrWhiteSpace(ConceptChatInput);

    public string ConsultationTargetNovelTitle =>
        SelectedNovel?.DisplayTitle ?? LocalizationService.Instance.Get("Consult.NoNovelSelected");

    public string ConsultationEngineSummary
    {
        get
        {
            var loc = LocalizationService.Instance;
            return Settings.TextAiProvider switch
            {
                TextAiProviderKind.Ollama => loc.Format("Consult.Engine.Ollama", string.IsNullOrWhiteSpace(Settings.OllamaModel) ? loc.Get("Common.Unset") : Settings.OllamaModel),
                TextAiProviderKind.GeminiApi => loc.Get("Consult.Engine.GeminiApi"),
                _ => loc.Get("Consult.Engine.Antigravity")
            };
        }
    }

    public int PendingConceptProposalCount => ConceptPendingProposals.Count;
    public bool HasPendingConceptProposals => ConceptPendingProposals.Count > 0;
    public bool HasConsultationDigest => _currentConsultationSession?.Digest.HasContent == true;

    public string ConsultationDigestSummaryDisplay
    {
        get
        {
            var d = _currentConsultationSession?.Digest;
            if (d is null || !d.HasContent) return string.Empty;
            return LocalizationService.Instance.Format("Consult.Digest.Banner", d.CompactedTurnCount, d.SummaryText);
        }
    }

    public string ConsultationSeedPlot
    {
        get => _currentConsultationSession?.SeedPlot ?? string.Empty;
        set
        {
            if (_currentConsultationSession is null || _currentConsultationSession.SeedPlot == value) return;
            _currentConsultationSession.SeedPlot = value ?? string.Empty;
            OnPropertyChanged();
            MarkConsultationSessionDirty();
        }
    }

    public ConsultationFocusArea ConsultationFocus
    {
        get => _currentConsultationSession?.FocusArea ?? ConsultationFocusArea.General;
        set
        {
            if (_currentConsultationSession is null || _currentConsultationSession.FocusArea == value) return;
            _currentConsultationSession.FocusArea = value;
            OnPropertyChanged();
            MarkConsultationSessionDirty();
        }
    }

    public bool ConsultationIncludeExistingNovelContext
    {
        get => _currentConsultationSession?.IncludeExistingNovelContext ?? true;
        set
        {
            if (_currentConsultationSession is null || _currentConsultationSession.IncludeExistingNovelContext == value) return;
            _currentConsultationSession.IncludeExistingNovelContext = value;
            OnPropertyChanged();
            MarkConsultationSessionDirty();
        }
    }

    // Scalar concept fields + per-field confirmation locks
    public string ConceptTitle
    {
        get => _currentConsultationSession?.Concept.Title.Value ?? string.Empty;
        set => UpdateScalarConceptField(c => c.Title, value, nameof(ConceptTitle));
    }
    public bool ConceptTitleConfirmed
    {
        get => _currentConsultationSession?.Concept.Title.IsConfirmed ?? false;
        set => UpdateScalarConceptLock(c => c.Title, value, nameof(ConceptTitleConfirmed));
    }

    public string ConceptGenre
    {
        get => _currentConsultationSession?.Concept.Genre.Value ?? string.Empty;
        set => UpdateScalarConceptField(c => c.Genre, value, nameof(ConceptGenre));
    }
    public bool ConceptGenreConfirmed
    {
        get => _currentConsultationSession?.Concept.Genre.IsConfirmed ?? false;
        set => UpdateScalarConceptLock(c => c.Genre, value, nameof(ConceptGenreConfirmed));
    }

    public string ConceptThemeAndHook
    {
        get => _currentConsultationSession?.Concept.ThemeAndHook.Value ?? string.Empty;
        set => UpdateScalarConceptField(c => c.ThemeAndHook, value, nameof(ConceptThemeAndHook));
    }
    public bool ConceptThemeAndHookConfirmed
    {
        get => _currentConsultationSession?.Concept.ThemeAndHook.IsConfirmed ?? false;
        set => UpdateScalarConceptLock(c => c.ThemeAndHook, value, nameof(ConceptThemeAndHookConfirmed));
    }

    public string ConceptSynopsis
    {
        get => _currentConsultationSession?.Concept.Synopsis.Value ?? string.Empty;
        set => UpdateScalarConceptField(c => c.Synopsis, value, nameof(ConceptSynopsis));
    }
    public bool ConceptSynopsisConfirmed
    {
        get => _currentConsultationSession?.Concept.Synopsis.IsConfirmed ?? false;
        set => UpdateScalarConceptLock(c => c.Synopsis, value, nameof(ConceptSynopsisConfirmed));
    }

    public string ConceptEndingPlan
    {
        get => _currentConsultationSession?.Concept.EndingPlan.Value ?? string.Empty;
        set => UpdateScalarConceptField(c => c.EndingPlan, value, nameof(ConceptEndingPlan));
    }
    public bool ConceptEndingPlanConfirmed
    {
        get => _currentConsultationSession?.Concept.EndingPlan.IsConfirmed ?? false;
        set => UpdateScalarConceptLock(c => c.EndingPlan, value, nameof(ConceptEndingPlanConfirmed));
    }

    public string ConceptWorldSetting
    {
        get => _currentConsultationSession?.Concept.WorldSetting.Value ?? string.Empty;
        set => UpdateScalarConceptField(c => c.WorldSetting, value, nameof(ConceptWorldSetting));
    }
    public bool ConceptWorldSettingConfirmed
    {
        get => _currentConsultationSession?.Concept.WorldSetting.IsConfirmed ?? false;
        set => UpdateScalarConceptLock(c => c.WorldSetting, value, nameof(ConceptWorldSettingConfirmed));
    }

    public string ConceptStyleGuide
    {
        get => _currentConsultationSession?.Concept.StyleGuide.Value ?? string.Empty;
        set => UpdateScalarConceptField(c => c.StyleGuide, value, nameof(ConceptStyleGuide));
    }
    public bool ConceptStyleGuideConfirmed
    {
        get => _currentConsultationSession?.Concept.StyleGuide.IsConfirmed ?? false;
        set => UpdateScalarConceptLock(c => c.StyleGuide, value, nameof(ConceptStyleGuideConfirmed));
    }

    public string ConceptArtStyleHint
    {
        get => _currentConsultationSession?.Concept.ArtStyleHint.Value ?? string.Empty;
        set => UpdateScalarConceptField(c => c.ArtStyleHint, value, nameof(ConceptArtStyleHint));
    }
    public bool ConceptArtStyleHintConfirmed
    {
        get => _currentConsultationSession?.Concept.ArtStyleHint.IsConfirmed ?? false;
        set => UpdateScalarConceptLock(c => c.ArtStyleHint, value, nameof(ConceptArtStyleHintConfirmed));
    }

    private void InitializeConsultationModeCommands()
    {
        RefreshConsultationFocusOptions();

        SwitchConceptSubTabCommand = new RelayCommand(p => { if (p is string tab) ActiveConceptSubTab = tab; });
        SendConceptConsultationCommand = new AsyncRelayCommand(SendConceptConsultationAsync, () => CanSendConceptConsultation, HandleAsyncError);
        CancelConsultationModeCommand = new RelayCommand(CancelConsultationModeOperation, () => IsConsultationModeBusy);
        ExtractConceptUpdatesCommand = new AsyncRelayCommand(ExtractConceptUpdatesAsync, () => CanEditConsultationMode && !IsBusy && _currentConsultationSession is not null && (_currentConsultationSession.Messages.Count > 0 || !string.IsNullOrWhiteSpace(_currentConsultationSession.SeedPlot)), HandleAsyncError);
        CompactConsultationHistoryCommand = new AsyncRelayCommand(() => CompactConsultationHistoryAsync(force: true), () => CanEditConsultationMode && !IsBusy && _currentConsultationSession is not null && ConsultationContextBuilder.GetTurnsEligibleForCompaction(_currentConsultationSession, keepRecentTurns: 4).Count > 0, HandleAsyncError);
        ResetConsultationHistoryOnlyCommand = new RelayCommand(ResetConsultationHistoryOnly, () => CanEditConsultationMode && _currentConsultationSession is not null && (_currentConsultationSession.Messages.Count > 0 || _currentConsultationSession.Digest.HasContent));
        DeleteConceptTurnCommand = new RelayCommand(
            p => { if (p is ConsultationTurnViewModel vm) DeleteConceptTurn(vm); },
            p => CanEditConsultationMode && p is ConsultationTurnViewModel);
        UseFollowUpQuestionCommand = new RelayCommand(p =>
        {
            if (p is string question && !string.IsNullOrWhiteSpace(question))
            {
                ConceptChatInput = string.IsNullOrWhiteSpace(ConceptChatInput)
                    ? question
                    : $"{ConceptChatInput.TrimEnd()}{Environment.NewLine}{question}";
            }
        });

        ApproveConceptProposalCommand = new RelayCommand(
            p => { if (p is ConceptProposalViewModel vm) ApproveConceptProposal(vm); },
            p => CanEditConsultationMode && p is ConceptProposalViewModel { CanApprove: true });
        RejectConceptProposalCommand = new RelayCommand(
            p => { if (p is ConceptProposalViewModel vm) RejectConceptProposal(vm); },
            p => CanEditConsultationMode && p is ConceptProposalViewModel);
        ApproveAllUnlockedConceptProposalsCommand = new RelayCommand(
            ApproveAllUnlockedConceptProposals,
            () => CanEditConsultationMode && ConceptPendingProposals.Any(p => p.CanApprove));
        RejectAllConceptProposalsCommand = new RelayCommand(
            RejectAllConceptProposals,
            () => CanEditConsultationMode && ConceptPendingProposals.Count > 0);

        AddConceptCharacterCommand = new RelayCommand(AddConceptCharacter, () => CanEditConsultationMode);
        RemoveConceptCharacterCommand = new RelayCommand(p => { if (p is ConceptCharacterViewModel vm) RemoveConceptCharacter(vm); }, p => CanEditConsultationMode && p is ConceptCharacterViewModel);
        AddConceptRelationshipCommand = new RelayCommand(AddConceptRelationship, () => CanEditConsultationMode);
        RemoveConceptRelationshipCommand = new RelayCommand(p => { if (p is ConceptRelationshipViewModel vm) RemoveConceptRelationship(vm); }, p => CanEditConsultationMode && p is ConceptRelationshipViewModel);
        AddConceptLoreCommand = new RelayCommand(AddConceptLore, () => CanEditConsultationMode);
        RemoveConceptLoreCommand = new RelayCommand(p => { if (p is ConceptLoreViewModel vm) RemoveConceptLore(vm); }, p => CanEditConsultationMode && p is ConceptLoreViewModel);
        AddConceptForeshadowingCommand = new RelayCommand(AddConceptForeshadowing, () => CanEditConsultationMode);
        RemoveConceptForeshadowingCommand = new RelayCommand(p => { if (p is ConceptForeshadowingViewModel vm) RemoveConceptForeshadowing(vm); }, p => CanEditConsultationMode && p is ConceptForeshadowingViewModel);
        AddConceptChapterPlanCommand = new RelayCommand(AddConceptChapterPlan, () => CanEditConsultationMode);
        RemoveConceptChapterPlanCommand = new RelayCommand(p => { if (p is ConceptChapterPlanViewModel vm) RemoveConceptChapterPlan(vm); }, p => CanEditConsultationMode && p is ConceptChapterPlanViewModel);
        AddConceptEpisodeOutlineCommand = new RelayCommand(p => { if (p is ConceptChapterPlanViewModel ch) AddConceptEpisodeOutline(ch); }, p => CanEditConsultationMode && p is ConceptChapterPlanViewModel);
        RemoveConceptEpisodeOutlineCommand = new RelayCommand(p => { if (p is ConceptEpisodeOutlineViewModel ep) RemoveConceptEpisodeOutline(ep); }, p => CanEditConsultationMode && p is ConceptEpisodeOutlineViewModel);

        ImportExistingNovelToConceptCommand = new RelayCommand(ImportExistingNovelToConcept, () => CanEditConsultationMode);
        OpenConsultationHandoffCommand = new RelayCommand(ExecuteConsultationHandoff, () => CanEditConsultationMode && _currentConsultationSession is not null && _currentConsultationSession.Concept.HasAnyContent());
        SaveConsultationSessionCommand = new RelayCommand(() => SaveConsultationSession(showStatus: true), () => SelectedNovel is not null && _currentConsultationSession is not null);
        ClearUnlockedConceptCommand = new RelayCommand(ClearCurrentSubTabUnlockedConceptItems, () => CanEditConsultationMode && _currentConsultationSession is not null);
        ClearAllUnlockedConceptCommand = new RelayCommand(ClearAllUnlockedConceptItems, () => CanEditConsultationMode);
        FullResetConsultationModeCommand = new RelayCommand(FullResetConsultationMode, () => SelectedNovel is not null && !IsSelectedNovelLockedByBatch && !IsConsultationModeBusy && !IsPlotGrowthBusy);
    }

    private void RefreshConsultationFocusOptions()
    {
        var loc = LocalizationService.Instance;
        if (ConsultationFocusOptions.Count == 0)
        {
            foreach (var focus in Enum.GetValues<ConsultationFocusArea>())
            {
                ConsultationFocusOptions.Add(new ConsultationFocusOption(focus, loc.Get($"Consult.Focus.{focus}")));
            }
        }
        else
        {
            foreach (var opt in ConsultationFocusOptions)
            {
                opt.DisplayName = loc.Get($"Consult.Focus.{opt.Focus}");
            }
        }
    }

    internal void RefreshConsultationModeLocalization()
    {
        RefreshConsultationFocusOptions();
        foreach (var t in ConceptConsultationTurns) t.RefreshLocalization();
        foreach (var c in ConceptCharacters) c.RefreshLocalization();
        foreach (var r in ConceptRelationships) r.RefreshLocalization();
        foreach (var l in ConceptLoreEntries) l.RefreshLocalization();
        foreach (var f in ConceptForeshadowings) f.RefreshLocalization();
        foreach (var ch in ConceptChapterPlans) ch.RefreshLocalization();
        RefreshProposalViewModels();
        OnPropertyChanged(nameof(ConsultationTargetNovelTitle));
        OnPropertyChanged(nameof(ConsultationEngineSummary));
        OnPropertyChanged(nameof(ConsultationDigestSummaryDisplay));
    }

    public void EnsureConsultationModeLoaded(bool forceReload = false)
    {
        if (SelectedNovel is null)
        {
            ClearConsultationModeViewState();
            return;
        }

        if (!forceReload &&
            string.Equals(_consultationLoadedNovelId, SelectedNovel.Id, StringComparison.Ordinal) &&
            _currentConsultationSession is not null)
        {
            NotifyConsultationModeHeaderProperties();
            return;
        }

        var isNovelSwitch = !string.Equals(_consultationLoadedNovelId, SelectedNovel.Id, StringComparison.Ordinal);
        _suppressConsultationDirty = true;
        try
        {
            var loaded = Repository.LoadConsultationSession(SelectedNovel.Model);
            _currentConsultationSession = loaded ?? new ConsultationSession
            {
                NovelId = SelectedNovel.Id,
                IncludeExistingNovelContext = true
            };
            _currentConsultationSession.EnsureNonNullMembers();
            _consultationLoadedNovelId = SelectedNovel.Id;
            _isConsultationSessionDirty = false;
            ConsultationModeWarningBanner = string.Empty;
            ConsultationModeStatusBanner = string.Empty;
            if (isNovelSwitch)
            {
                ConceptChatInput = string.Empty;
            }

            SyncConsultationSessionToCollections();
            NotifyAllConsultationProperties();
        }
        finally
        {
            _suppressConsultationDirty = false;
        }
    }

    internal void SaveConsultationSessionIfDirty()
    {
        if (!_isConsultationSessionDirty || _currentConsultationSession is null)
        {
            return;
        }

        var targetNovel = Novels.FirstOrDefault(n => string.Equals(n.Id, _consultationLoadedNovelId, StringComparison.Ordinal))?.Model
                          ?? SelectedNovel?.Model;
        if (targetNovel is null || !_currentConsultationSession.HasAnyUserContent())
        {
            _isConsultationSessionDirty = false;
            return;
        }

        var md = ConsultationConceptService.BuildStandaloneConceptMarkdown(targetNovel, _currentConsultationSession);
        Repository.SaveConsultationSession(targetNovel, _currentConsultationSession, md);
        _isConsultationSessionDirty = false;
    }

    public void SaveConsultationSession(bool showStatus = true)
    {
        if (SelectedNovel is null || _currentConsultationSession is null)
        {
            return;
        }

        var md = ConsultationConceptService.BuildStandaloneConceptMarkdown(SelectedNovel.Model, _currentConsultationSession);
        Repository.SaveConsultationSession(SelectedNovel.Model, _currentConsultationSession, md);
        _isConsultationSessionDirty = false;
        if (showStatus)
        {
            StatusMessage = LocalizationService.Instance.Get("Consult.Status.Saved");
        }
    }

    private void MarkConsultationSessionDirty()
    {
        if (_suppressConsultationDirty) return;
        _isConsultationSessionDirty = true;
        if (_currentConsultationSession is not null)
        {
            ConsultationConceptService.ReevaluateProposalStates(_currentConsultationSession.Concept, _currentConsultationSession.PendingProposals);
            RefreshProposalViewModels();
        }
        RelayCommand.RaiseCanExecuteChanged();
    }

    private void ClearConsultationModeViewState()
    {
        _currentConsultationSession = null;
        _consultationLoadedNovelId = null;
        _isConsultationSessionDirty = false;
        ConceptConsultationTurns.Clear();
        ConceptPendingProposals.Clear();
        ConceptCharacters.Clear();
        ConceptRelationships.Clear();
        ConceptLoreEntries.Clear();
        ConceptForeshadowings.Clear();
        ConceptChapterPlans.Clear();
        ConsultationModeStatusBanner = string.Empty;
        ConsultationModeWarningBanner = string.Empty;
        ConceptChatInput = string.Empty;
        NotifyAllConsultationProperties();
    }

    private void SyncConsultationSessionToCollections()
    {
        ConceptConsultationTurns.Clear();
        ConceptCharacters.Clear();
        ConceptRelationships.Clear();
        ConceptLoreEntries.Clear();
        ConceptForeshadowings.Clear();
        ConceptChapterPlans.Clear();

        if (_currentConsultationSession is null)
        {
            ConceptPendingProposals.Clear();
            return;
        }

        foreach (var turn in _currentConsultationSession.Messages)
        {
            ConceptConsultationTurns.Add(new ConsultationTurnViewModel(turn));
        }

        var concept = _currentConsultationSession.Concept;
        foreach (var c in concept.Characters)
        {
            ConceptCharacters.Add(new ConceptCharacterViewModel(c, MarkConsultationSessionDirty));
        }
        foreach (var r in concept.Relationships)
        {
            ConceptRelationships.Add(new ConceptRelationshipViewModel(r, MarkConsultationSessionDirty));
        }
        foreach (var l in concept.LoreEntries)
        {
            ConceptLoreEntries.Add(new ConceptLoreViewModel(l, MarkConsultationSessionDirty));
        }
        foreach (var f in concept.Foreshadowings)
        {
            ConceptForeshadowings.Add(new ConceptForeshadowingViewModel(f, MarkConsultationSessionDirty));
        }
        foreach (var ch in concept.ChapterPlans.OrderBy(x => x.Order))
        {
            ConceptChapterPlans.Add(new ConceptChapterPlanViewModel(ch, MarkConsultationSessionDirty));
        }

        ConsultationConceptService.ReevaluateProposalStates(concept, _currentConsultationSession.PendingProposals);
        RebuildPendingProposalsCollection();
    }

    private void RebuildPendingProposalsCollection()
    {
        ConceptPendingProposals.Clear();
        if (_currentConsultationSession is null) return;

        foreach (var p in _currentConsultationSession.PendingProposals.Where(x => x.Status == ConceptProposalStatus.Pending))
        {
            var isStale = ConsultationConceptService.IsProposalStale(_currentConsultationSession.Concept, p);
            ConceptPendingProposals.Add(new ConceptProposalViewModel(p, isStale));
        }

        OnPropertyChanged(nameof(PendingConceptProposalCount));
        OnPropertyChanged(nameof(HasPendingConceptProposals));
        RelayCommand.RaiseCanExecuteChanged();
    }

    private void RefreshProposalViewModels()
    {
        if (_currentConsultationSession is null) return;
        foreach (var vm in ConceptPendingProposals)
        {
            var isStale = ConsultationConceptService.IsProposalStale(_currentConsultationSession.Concept, vm.Model);
            vm.RefreshState(isStale);
        }
        OnPropertyChanged(nameof(PendingConceptProposalCount));
        OnPropertyChanged(nameof(HasPendingConceptProposals));
        RelayCommand.RaiseCanExecuteChanged();
    }

    private void UpdateScalarConceptField(Func<NovelConceptDocument, LockableTextField> selector, string value, string propertyName)
    {
        if (_currentConsultationSession is null) return;
        var field = selector(_currentConsultationSession.Concept);
        var next = value ?? string.Empty;
        if (field.Value == next) return;
        field.Value = next;
        field.UpdatedBy = ConceptEditSource.User;
        field.UpdatedAt = DateTimeOffset.Now;
        OnPropertyChanged(propertyName);
        MarkConsultationSessionDirty();
    }

    private void UpdateScalarConceptLock(Func<NovelConceptDocument, LockableTextField> selector, bool isConfirmed, string propertyName)
    {
        if (_currentConsultationSession is null) return;
        var field = selector(_currentConsultationSession.Concept);
        if (field.IsConfirmed == isConfirmed) return;
        field.IsConfirmed = isConfirmed;
        OnPropertyChanged(propertyName);
        MarkConsultationSessionDirty();
    }

    private void NotifyConsultationModeHeaderProperties()
    {
        OnPropertyChanged(nameof(HasConsultationTargetNovel));
        OnPropertyChanged(nameof(HasNoConsultationTargetNovel));
        OnPropertyChanged(nameof(CanEditConsultationMode));
        OnPropertyChanged(nameof(CanSendConceptConsultation));
        OnPropertyChanged(nameof(ConsultationTargetNovelTitle));
        OnPropertyChanged(nameof(ConsultationEngineSummary));
        OnPropertyChanged(nameof(HasConsultationDigest));
        OnPropertyChanged(nameof(ConsultationDigestSummaryDisplay));
        RelayCommand.RaiseCanExecuteChanged();
    }

    private void NotifyAllConsultationProperties()
    {
        NotifyConsultationModeHeaderProperties();
        OnPropertyChanged(nameof(ConsultationSeedPlot));
        OnPropertyChanged(nameof(ConsultationFocus));
        OnPropertyChanged(nameof(ConsultationIncludeExistingNovelContext));
        OnPropertyChanged(nameof(ConceptTitle));
        OnPropertyChanged(nameof(ConceptTitleConfirmed));
        OnPropertyChanged(nameof(ConceptGenre));
        OnPropertyChanged(nameof(ConceptGenreConfirmed));
        OnPropertyChanged(nameof(ConceptThemeAndHook));
        OnPropertyChanged(nameof(ConceptThemeAndHookConfirmed));
        OnPropertyChanged(nameof(ConceptSynopsis));
        OnPropertyChanged(nameof(ConceptSynopsisConfirmed));
        OnPropertyChanged(nameof(ConceptEndingPlan));
        OnPropertyChanged(nameof(ConceptEndingPlanConfirmed));
        OnPropertyChanged(nameof(ConceptWorldSetting));
        OnPropertyChanged(nameof(ConceptWorldSettingConfirmed));
        OnPropertyChanged(nameof(ConceptStyleGuide));
        OnPropertyChanged(nameof(ConceptStyleGuideConfirmed));
        OnPropertyChanged(nameof(ConceptArtStyleHint));
        OnPropertyChanged(nameof(ConceptArtStyleHintConfirmed));
        OnPropertyChanged(nameof(PendingConceptProposalCount));
        OnPropertyChanged(nameof(HasPendingConceptProposals));
    }

    private void CancelConsultationModeOperation()
    {
        _consultationModeCts?.Cancel();
    }

    public async Task SendConceptConsultationAsync()
    {
        if (SelectedNovel is null || IsSelectedNovelLockedByBatch || IsBusy || IsConsultationModeBusy)
        {
            return;
        }

        EnsureConsultationModeLoaded();
        if (_currentConsultationSession is null) return;

        var message = ConceptChatInput.Trim();
        if (string.IsNullOrWhiteSpace(message)) return;

        var targetNovel = SelectedNovel.Model;
        var session = _currentConsultationSession;
        var loc = LocalizationService.Instance;

        // If seed plot is still empty on the first message, capture it automatically as the initial seed plot
        if (string.IsNullOrWhiteSpace(session.SeedPlot) && session.Messages.Count == 0)
        {
            session.SeedPlot = message;
            OnPropertyChanged(nameof(ConsultationSeedPlot));
        }

        IsConsultationModeBusy = true;
        ConsultationModeWarningBanner = string.Empty;
        ConsultationModeStatusBanner = loc.Get("Consult.Status.Thinking");
        _consultationModeCts?.Dispose();
        _consultationModeCts = new CancellationTokenSource();
        var ct = _consultationModeCts.Token;

        try
        {
            var effectiveCtx = await ResolveEffectiveContextLengthForConsultationAsync(ct);
            var existingEpisodes = _episodesByNovelId.TryGetValue(targetNovel.Id, out var eps) ? eps : [];

            var ctxBuild = ConsultationContextBuilder.BuildContext(
                targetNovel,
                session,
                existingEpisodes,
                message,
                effectiveCtx);

            // Auto-compact older turns when long session threshold is reached (fail-safe: continue even if compaction fails)
            if (ctxBuild.ShouldCompactHistory)
            {
                var turnsToCompact = ConsultationContextBuilder.GetTurnsEligibleForCompaction(session);
                if (turnsToCompact.Count > 0)
                {
                    ConsultationModeStatusBanner = loc.Get("Consult.Status.CompactingHistory");
                    try
                    {
                        var digestResult = await AiService.SummarizeConsultationHistoryAsync(
                            new ConsultationDigestRequest
                            {
                                Novel = targetNovel,
                                ExistingDigest = session.Digest,
                                TurnsToCompact = turnsToCompact
                            },
                            Settings,
                            ct);
                        ConsultationContextBuilder.ApplyDigestCompaction(session, turnsToCompact, digestResult);
                        foreach (var vm in ConceptConsultationTurns) vm.NotifyCompactedChanged();
                        OnPropertyChanged(nameof(HasConsultationDigest));
                        OnPropertyChanged(nameof(ConsultationDigestSummaryDisplay));

                        ctxBuild = ConsultationContextBuilder.BuildContext(
                            targetNovel,
                            session,
                            existingEpisodes,
                            message,
                            effectiveCtx);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch
                    {
                        // Non-fatal: keep recent window without losing user data
                    }
                }
            }

            ConsultationModeStatusBanner = loc.Get("Consult.Status.Thinking");
            var response = await AiService.ConsultConceptAsync(
                new ConceptConsultationRequest
                {
                    Novel = targetNovel,
                    Session = session,
                    UserMessage = message,
                    AssembledContext = ctxBuild.AssembledContext,
                    FocusArea = session.FocusArea
                },
                Settings,
                ct);

            var userTurn = new ConsultationTurn
            {
                Role = "user",
                Content = message,
                CreatedAt = DateTimeOffset.Now
            };
            var aiTurn = new ConsultationTurn
            {
                Role = "assistant",
                Content = response.Reply,
                FollowUpQuestions = response.FollowUpQuestions.ToList(),
                CreatedAt = DateTimeOffset.Now
            };

            session.Messages.Add(userTurn);
            session.Messages.Add(aiTurn);
            ConceptConsultationTurns.Add(new ConsultationTurnViewModel(userTurn));
            ConceptConsultationTurns.Add(new ConsultationTurnViewModel(aiTurn));
            ConceptChatInput = string.Empty;

            var staged = ConsultationConceptService.StageProposals(
                session.Concept,
                response.Proposals,
                session.PendingProposals,
                sourceTurnId: aiTurn.Id);
            RebuildPendingProposalsCollection();

            if (!string.IsNullOrWhiteSpace(response.ParseWarning))
            {
                ConsultationModeWarningBanner = response.ParseWarning;
            }
            else if (AiService is IAiGenerationStatusReporter reporter && !string.IsNullOrWhiteSpace(reporter.LastGenerationWarning))
            {
                ConsultationModeWarningBanner = reporter.LastGenerationWarning;
            }

            SaveConsultationSession(showStatus: false);
            StatusMessage = staged.Count > 0
                ? loc.Format("Consult.Status.RepliedWithProposals", staged.Count)
                : loc.Get("Consult.Status.Replied");
        }
        catch (OperationCanceledException)
        {
            StatusMessage = loc.Get("Consult.Status.Canceled");
        }
        catch (OllamaContextOverflowException ex)
        {
            ConsultationModeWarningBanner = ex.Message;
            StatusMessage = ex.Message;
        }
        catch (Exception ex)
        {
            ConsultationModeWarningBanner = ex.Message;
            StatusMessage = loc.Format("Consult.Status.Failed", ex.Message);
        }
        finally
        {
            ConsultationModeStatusBanner = string.Empty;
            IsConsultationModeBusy = false;
        }
    }

    public async Task ExtractConceptUpdatesAsync()
    {
        if (SelectedNovel is null || IsSelectedNovelLockedByBatch || IsBusy || IsConsultationModeBusy)
        {
            return;
        }

        EnsureConsultationModeLoaded();
        if (_currentConsultationSession is null) return;

        var targetNovel = SelectedNovel.Model;
        var session = _currentConsultationSession;
        var loc = LocalizationService.Instance;

        IsConsultationModeBusy = true;
        ConsultationModeWarningBanner = string.Empty;
        ConsultationModeStatusBanner = loc.Get("Consult.Status.Extracting");
        _consultationModeCts?.Dispose();
        _consultationModeCts = new CancellationTokenSource();
        var ct = _consultationModeCts.Token;

        try
        {
            var effectiveCtx = await ResolveEffectiveContextLengthForConsultationAsync(ct);
            var existingEpisodes = _episodesByNovelId.TryGetValue(targetNovel.Id, out var eps) ? eps : [];
            var ctxBuild = ConsultationContextBuilder.BuildContext(
                targetNovel,
                session,
                existingEpisodes,
                ConceptChatInput,
                effectiveCtx);

            var extracted = await AiService.ExtractConceptUpdatesAsync(
                new ConceptExtractionRequest
                {
                    Novel = targetNovel,
                    Session = session,
                    AssembledContext = ctxBuild.AssembledContext,
                    AdditionalInstruction = string.IsNullOrWhiteSpace(ConceptChatInput) ? null : ConceptChatInput.Trim()
                },
                Settings,
                ct);

            var staged = ConsultationConceptService.StageProposals(
                session.Concept,
                extracted.Proposals,
                session.PendingProposals);
            RebuildPendingProposalsCollection();

            if (!string.IsNullOrWhiteSpace(extracted.ParseWarning))
            {
                ConsultationModeWarningBanner = extracted.ParseWarning;
            }

            SaveConsultationSession(showStatus: false);
            StatusMessage = staged.Count > 0
                ? loc.Format("Consult.Status.ExtractedProposals", staged.Count)
                : loc.Get("Consult.Status.ExtractedNone");
        }
        catch (OperationCanceledException)
        {
            StatusMessage = loc.Get("Consult.Status.Canceled");
        }
        catch (Exception ex)
        {
            ConsultationModeWarningBanner = ex.Message;
            StatusMessage = loc.Format("Consult.Status.Failed", ex.Message);
        }
        finally
        {
            ConsultationModeStatusBanner = string.Empty;
            IsConsultationModeBusy = false;
        }
    }

    public async Task CompactConsultationHistoryAsync(bool force = false)
    {
        if (SelectedNovel is null || IsSelectedNovelLockedByBatch || IsBusy || IsConsultationModeBusy)
        {
            return;
        }

        EnsureConsultationModeLoaded();
        if (_currentConsultationSession is null) return;

        var session = _currentConsultationSession;
        var turnsToCompact = ConsultationContextBuilder.GetTurnsEligibleForCompaction(
            session,
            keepRecentTurns: force ? 4 : ConsultationContextBuilder.KeepRecentTurnsOnCompaction);
        if (turnsToCompact.Count == 0)
        {
            return;
        }

        var loc = LocalizationService.Instance;
        IsConsultationModeBusy = true;
        ConsultationModeStatusBanner = loc.Get("Consult.Status.CompactingHistory");
        _consultationModeCts?.Dispose();
        _consultationModeCts = new CancellationTokenSource();
        var ct = _consultationModeCts.Token;

        try
        {
            var digestResult = await AiService.SummarizeConsultationHistoryAsync(
                new ConsultationDigestRequest
                {
                    Novel = SelectedNovel.Model,
                    ExistingDigest = session.Digest,
                    TurnsToCompact = turnsToCompact
                },
                Settings,
                ct);

            ConsultationContextBuilder.ApplyDigestCompaction(session, turnsToCompact, digestResult);
            foreach (var vm in ConceptConsultationTurns) vm.NotifyCompactedChanged();
            OnPropertyChanged(nameof(HasConsultationDigest));
            OnPropertyChanged(nameof(ConsultationDigestSummaryDisplay));
            SaveConsultationSession(showStatus: false);
            StatusMessage = loc.Format("Consult.Status.CompactedDone", turnsToCompact.Count);
        }
        catch (OperationCanceledException)
        {
            StatusMessage = loc.Get("Consult.Status.Canceled");
        }
        catch (Exception ex)
        {
            ConsultationModeWarningBanner = ex.Message;
            StatusMessage = loc.Format("Consult.Status.Failed", ex.Message);
        }
        finally
        {
            ConsultationModeStatusBanner = string.Empty;
            IsConsultationModeBusy = false;
        }
    }

    private async Task<int?> ResolveEffectiveContextLengthForConsultationAsync(CancellationToken ct)
    {
        if (Settings.TextAiProvider != TextAiProviderKind.Ollama)
        {
            return null;
        }

        if (Settings.OllamaContextLength.HasValue && Settings.OllamaContextLength.Value > 0)
        {
            return Settings.OllamaContextLength.Value;
        }

        try
        {
            var info = await OllamaClient.GetModelContextInfoAsync(Settings, Settings.OllamaModel, ct);
            int? runningCtx = Settings.OllamaContextLength is > 0
                ? null
                : await OllamaClient.GetRunningModelContextLengthAsync(Settings, Settings.OllamaModel, ct);
            return Services.OllamaClient.ResolveEffectiveContextLength(Settings, info, runningCtx).EffectiveContextLength;
        }
        catch
        {
            return Services.OllamaClient.ResolveEffectiveContextLength(Settings, null, null).EffectiveContextLength;
        }
    }

    private void ApproveConceptProposal(ConceptProposalViewModel vm)
    {
        if (_currentConsultationSession is null) return;
        if (!ConsultationConceptService.TryApplyProposal(_currentConsultationSession.Concept, vm.Model, out var blockReason))
        {
            ConsultationModeWarningBanner = blockReason ?? string.Empty;
            StatusMessage = blockReason ?? string.Empty;
            RefreshProposalViewModels();
            return;
        }

        _suppressConsultationDirty = true;
        try
        {
            SyncConsultationSessionToCollections();
            NotifyAllConsultationProperties();
        }
        finally
        {
            _suppressConsultationDirty = false;
        }

        SaveConsultationSession(showStatus: false);
        StatusMessage = LocalizationService.Instance.Format("Consult.Status.ProposalApplied", vm.TargetDisplayName);
    }

    private void RejectConceptProposal(ConceptProposalViewModel vm)
    {
        if (_currentConsultationSession is null) return;
        ConsultationConceptService.RejectProposal(vm.Model);
        RebuildPendingProposalsCollection();
        SaveConsultationSession(showStatus: false);
    }

    private void ApproveAllUnlockedConceptProposals()
    {
        if (_currentConsultationSession is null) return;
        var res = ConsultationConceptService.ApplyAllUnlockedPending(
            _currentConsultationSession.Concept,
            _currentConsultationSession.PendingProposals);

        _suppressConsultationDirty = true;
        try
        {
            SyncConsultationSessionToCollections();
            NotifyAllConsultationProperties();
        }
        finally
        {
            _suppressConsultationDirty = false;
        }

        SaveConsultationSession(showStatus: false);
        var loc = LocalizationService.Instance;
        StatusMessage = res.SkippedConfirmedCount > 0
            ? loc.Format("Consult.Status.BatchAppliedWithLockedSkip", res.AppliedCount, res.SkippedConfirmedCount)
            : loc.Format("Consult.Status.BatchApplied", res.AppliedCount);
    }

    private void RejectAllConceptProposals()
    {
        if (_currentConsultationSession is null) return;
        ConsultationConceptService.RejectAllPending(_currentConsultationSession.PendingProposals);
        RebuildPendingProposalsCollection();
        SaveConsultationSession(showStatus: false);
    }

    private void ResetConsultationHistoryOnly()
    {
        if (_currentConsultationSession is null) return;
        var loc = LocalizationService.Instance;
        if (ConfirmConsultationActionHandler is not null &&
            !ConfirmConsultationActionHandler(
                loc.Get("Consult.Dialog.ResetHistoryTitle"),
                loc.Get("Consult.Dialog.ResetHistoryBody")))
        {
            return;
        }

        _currentConsultationSession.Messages.Clear();
        _currentConsultationSession.Digest = new ConsultationContextDigest();
        ConceptConsultationTurns.Clear();
        OnPropertyChanged(nameof(HasConsultationDigest));
        OnPropertyChanged(nameof(ConsultationDigestSummaryDisplay));
        SaveConsultationSession(showStatus: false);
        StatusMessage = loc.Get("Consult.Status.HistoryReset");
        RelayCommand.RaiseCanExecuteChanged();
    }

    private void DeleteConceptTurn(ConsultationTurnViewModel vm)
    {
        if (_currentConsultationSession is null || !CanEditConsultationMode) return;
        _currentConsultationSession.Messages.Remove(vm.Model);
        ConceptConsultationTurns.Remove(vm);
        OnPropertyChanged(nameof(HasConsultationDigest));
        OnPropertyChanged(nameof(ConsultationDigestSummaryDisplay));
        SaveConsultationSession(showStatus: false);
        StatusMessage = LocalizationService.Instance.Get("Consult.Status.TurnDeleted");
        RelayCommand.RaiseCanExecuteChanged();
    }

    private string GetConceptSubTabDisplayName(string subTab)
    {
        var loc = LocalizationService.Instance;
        return subTab switch
        {
            "Premise" => loc.Get("Consult.SubTab.Premise"),
            "World" => loc.Get("Consult.SubTab.World"),
            "Characters" => loc.Get("Consult.SubTab.Characters"),
            "Relationships" => loc.Get("Consult.SubTab.Relationships"),
            "Lore" => loc.Get("Consult.SubTab.Lore"),
            "Foreshadowing" => loc.Get("Consult.SubTab.Foreshadowing"),
            "Chapters" => loc.Get("Consult.SubTab.Chapters"),
            _ => subTab
        };
    }

    private void ClearCurrentSubTabUnlockedConceptItems()
    {
        if (_currentConsultationSession is null || !CanEditConsultationMode) return;
        var loc = LocalizationService.Instance;
        var subTabName = GetConceptSubTabDisplayName(ActiveConceptSubTab);
        if (ConfirmConsultationActionHandler is not null &&
            !ConfirmConsultationActionHandler(
                loc.Get("Consult.Dialog.ClearUnlockedTitle"),
                loc.Format("Consult.Dialog.ClearTabUnlockedBody", subTabName)))
        {
            return;
        }

        var cleared = ConsultationConceptService.ClearUnlockedItemsForSubTab(
            _currentConsultationSession.Concept,
            _currentConsultationSession.PendingProposals,
            ActiveConceptSubTab);

        _suppressConsultationDirty = true;
        try
        {
            SyncConsultationSessionToCollections();
            NotifyAllConsultationProperties();
        }
        finally
        {
            _suppressConsultationDirty = false;
        }

        SaveConsultationSession(showStatus: false);
        StatusMessage = loc.Format("Consult.Status.TabUnlockedCleared", subTabName, cleared);
        RelayCommand.RaiseCanExecuteChanged();
    }

    private void ClearAllUnlockedConceptItems()
    {
        if (!CanEditConsultationMode) return;
        EnsureConsultationModeLoaded();
        if (_currentConsultationSession is null) return;
        var loc = LocalizationService.Instance;
        if (ConfirmConsultationActionHandler is not null &&
            !ConfirmConsultationActionHandler(
                loc.Get("Consult.Dialog.ClearUnlockedTitle"),
                loc.Get("Consult.Dialog.ClearUnlockedBody")))
        {
            return;
        }

        var cleared = ConsultationConceptService.ClearUnlockedItems(
            _currentConsultationSession.Concept,
            _currentConsultationSession.PendingProposals);

        _suppressConsultationDirty = true;
        try
        {
            SyncConsultationSessionToCollections();
            NotifyAllConsultationProperties();
        }
        finally
        {
            _suppressConsultationDirty = false;
        }

        SaveConsultationSession(showStatus: false);
        StatusMessage = loc.Format("Consult.Status.UnlockedCleared", cleared);
        RelayCommand.RaiseCanExecuteChanged();
    }

    private void FullResetConsultationMode()
    {
        if (SelectedNovel is null || IsSelectedNovelLockedByBatch || IsConsultationModeBusy || IsPlotGrowthBusy) return;
        var loc = LocalizationService.Instance;
        if (ConfirmConsultationActionHandler is not null &&
            !ConfirmConsultationActionHandler(
                loc.Get("Consult.Dialog.FullResetTitle"),
                loc.Get("Consult.Dialog.FullResetBody")))
        {
            return;
        }

        Repository.DeleteConsultationAndPlotGrowthSessions(SelectedNovel.Model);

        // Reset both Concept Consultation & Plot Growth in memory to brand-new state
        _currentConsultationSession = null;
        _consultationLoadedNovelId = null;
        _isConsultationSessionDirty = false;
        _currentPlotGrowthSession = null;
        _plotGrowthLoadedNovelId = null;
        _isPlotGrowthSessionDirty = false;
        ConceptChatInput = string.Empty;
        PlotGrowthChatInput = string.Empty;

        EnsureConsultationModeLoaded(forceReload: true);
        EnsurePlotGrowthLoaded(forceReload: true);
        NotifyConsultationModeHeaderProperties();

        StatusMessage = loc.Get("Consult.Status.FullResetDone");
        RelayCommand.RaiseCanExecuteChanged();
    }

    private void AddConceptCharacter()
    {
        EnsureConsultationModeLoaded();
        if (_currentConsultationSession is null) return;
        var card = new ConceptCharacterCard { Name = LocalizationService.Instance.Get("Consult.Default.NewCharacter") };
        _currentConsultationSession.Concept.Characters.Add(card);
        ConceptCharacters.Add(new ConceptCharacterViewModel(card, MarkConsultationSessionDirty));
        MarkConsultationSessionDirty();
    }

    private void RemoveConceptCharacter(ConceptCharacterViewModel vm)
    {
        if (_currentConsultationSession is null) return;
        _currentConsultationSession.Concept.Characters.Remove(vm.Model);
        ConceptCharacters.Remove(vm);
        MarkConsultationSessionDirty();
    }

    private void AddConceptRelationship()
    {
        EnsureConsultationModeLoaded();
        if (_currentConsultationSession is null) return;
        var card = new ConceptRelationshipCard();
        _currentConsultationSession.Concept.Relationships.Add(card);
        ConceptRelationships.Add(new ConceptRelationshipViewModel(card, MarkConsultationSessionDirty));
        MarkConsultationSessionDirty();
    }

    private void RemoveConceptRelationship(ConceptRelationshipViewModel vm)
    {
        if (_currentConsultationSession is null) return;
        _currentConsultationSession.Concept.Relationships.Remove(vm.Model);
        ConceptRelationships.Remove(vm);
        MarkConsultationSessionDirty();
    }

    private void AddConceptLore()
    {
        EnsureConsultationModeLoaded();
        if (_currentConsultationSession is null) return;
        var card = new ConceptLoreCard { Name = LocalizationService.Instance.Get("Consult.Default.NewLore") };
        _currentConsultationSession.Concept.LoreEntries.Add(card);
        ConceptLoreEntries.Add(new ConceptLoreViewModel(card, MarkConsultationSessionDirty));
        MarkConsultationSessionDirty();
    }

    private void RemoveConceptLore(ConceptLoreViewModel vm)
    {
        if (_currentConsultationSession is null) return;
        _currentConsultationSession.Concept.LoreEntries.Remove(vm.Model);
        ConceptLoreEntries.Remove(vm);
        MarkConsultationSessionDirty();
    }

    private void AddConceptForeshadowing()
    {
        EnsureConsultationModeLoaded();
        if (_currentConsultationSession is null) return;
        var card = new ConceptForeshadowingCard { Title = LocalizationService.Instance.Get("Consult.Default.NewForeshadowing") };
        _currentConsultationSession.Concept.Foreshadowings.Add(card);
        ConceptForeshadowings.Add(new ConceptForeshadowingViewModel(card, MarkConsultationSessionDirty));
        MarkConsultationSessionDirty();
    }

    private void RemoveConceptForeshadowing(ConceptForeshadowingViewModel vm)
    {
        if (_currentConsultationSession is null) return;
        _currentConsultationSession.Concept.Foreshadowings.Remove(vm.Model);
        ConceptForeshadowings.Remove(vm);
        MarkConsultationSessionDirty();
    }

    private void AddConceptChapterPlan()
    {
        EnsureConsultationModeLoaded();
        if (_currentConsultationSession is null) return;
        var order = _currentConsultationSession.Concept.ChapterPlans.Count;
        var plan = new ConceptChapterPlan
        {
            Order = order,
            Title = LocalizationService.Instance.Format("Common.ChapterNumberLabel", order + 1)
        };
        _currentConsultationSession.Concept.ChapterPlans.Add(plan);
        ConceptChapterPlans.Add(new ConceptChapterPlanViewModel(plan, MarkConsultationSessionDirty));
        MarkConsultationSessionDirty();
    }

    private void RemoveConceptChapterPlan(ConceptChapterPlanViewModel vm)
    {
        if (_currentConsultationSession is null) return;
        _currentConsultationSession.Concept.ChapterPlans.Remove(vm.Model);
        ConceptChapterPlans.Remove(vm);
        for (var i = 0; i < _currentConsultationSession.Concept.ChapterPlans.Count; i++)
        {
            _currentConsultationSession.Concept.ChapterPlans[i].Order = i;
        }
        MarkConsultationSessionDirty();
    }

    private void AddConceptEpisodeOutline(ConceptChapterPlanViewModel chVm)
    {
        if (_currentConsultationSession is null) return;
        var ep = new ConceptEpisodeOutline
        {
            Order = chVm.Model.Episodes.Count,
            Title = LocalizationService.Instance.Format("Common.EpisodeNumberLabel", chVm.Model.Episodes.Count + 1),
            TargetWordCount = Settings.DefaultEpisodeWordCount
        };
        chVm.Model.Episodes.Add(ep);
        chVm.Episodes.Add(new ConceptEpisodeOutlineViewModel(chVm, ep, MarkConsultationSessionDirty));
        MarkConsultationSessionDirty();
    }

    private void RemoveConceptEpisodeOutline(ConceptEpisodeOutlineViewModel epVm)
    {
        if (_currentConsultationSession is null) return;
        epVm.ParentChapter.Model.Episodes.Remove(epVm.Model);
        epVm.ParentChapter.Episodes.Remove(epVm);
        for (var i = 0; i < epVm.ParentChapter.Model.Episodes.Count; i++)
        {
            epVm.ParentChapter.Model.Episodes[i].Order = i;
        }
        MarkConsultationSessionDirty();
    }

    public void ImportExistingNovelToConcept()
    {
        if (SelectedNovel is null || IsSelectedNovelLockedByBatch) return;
        EnsureConsultationModeLoaded();
        if (_currentConsultationSession is null) return;

        var existingEpisodes = _episodesByNovelId.TryGetValue(SelectedNovel.Id, out var eps) ? eps : [];
        var imported = ConsultationHandoffService.ImportFromNovel(
            SelectedNovel.Model,
            existingEpisodes,
            _currentConsultationSession.Concept,
            markImportedAsConfirmed: false);

        _suppressConsultationDirty = true;
        try
        {
            SyncConsultationSessionToCollections();
            NotifyAllConsultationProperties();
        }
        finally
        {
            _suppressConsultationDirty = false;
        }

        SaveConsultationSession(showStatus: false);
        StatusMessage = imported > 0
            ? LocalizationService.Instance.Format("Consult.Status.ImportedFromNovel", imported)
            : LocalizationService.Instance.Get("Consult.Status.ImportedNone");
    }

    private void ExecuteConsultationHandoff()
    {
        if (SelectedNovel is null || IsSelectedNovelLockedByBatch || _currentConsultationSession is null)
        {
            return;
        }

        var options = ShowConsultationHandoffDialogHandler is not null
            ? ShowConsultationHandoffDialogHandler(SelectedNovel.Model, _currentConsultationSession)
            : new ConsultationHandoffOptions();

        if (options is null)
        {
            return;
        }

        ApplyConsultationHandoff(options);
    }

    public ConsultationHandoffResult? ApplyConsultationHandoff(ConsultationHandoffOptions options)
    {
        if (SelectedNovel is null || IsSelectedNovelLockedByBatch || _currentConsultationSession is null)
        {
            return null;
        }

        var novel = SelectedNovel.Model;
        if (!_episodesByNovelId.TryGetValue(novel.Id, out var episodes))
        {
            episodes = Repository.LoadEpisodesForNovel(novel, readOnly: _readOnlyProbe, loadBodies: false);
            _episodesByNovelId[novel.Id] = episodes;
        }

        var result = ConsultationHandoffService.ApplyHandoff(
            Repository,
            novel,
            episodes,
            _currentConsultationSession,
            options);

        _isConsultationSessionDirty = false;

        if (result.NovelModified)
        {
            _bibleSyncedNovelId = null;
            SelectedNovel.NotifyChanged();
            LoadSelectedNovelWorkspace();
            RebuildExplorerTree();
            OnPropertyChanged(nameof(NovelTitle));
            OnPropertyChanged(nameof(NovelGenre));
            OnPropertyChanged(nameof(NovelSynopsis));
            OnPropertyChanged(nameof(BibleWorldSetting));
            OnPropertyChanged(nameof(BibleStyleGuide));
            OnPropertyChanged(nameof(BibleArtStyleHint));
            if (IsBibleActive)
            {
                EnsureBibleCollectionsLoaded();
            }
        }

        if (result.BatchDraftUpdated)
        {
            _batchLoadedNovelId = null;
            if (IsBatchActive)
            {
                EnsureBatchWorkspaceLoaded(forceReload: true);
            }
        }

        var loc = LocalizationService.Instance;
        var summaryParts = new List<string>();
        if (result.UpdatedScalarFieldCount > 0) summaryParts.Add(loc.Format("Consult.Handoff.PartScalars", result.UpdatedScalarFieldCount));
        var cardTotal = result.AddedCharacterCount + result.UpdatedCharacterCount +
                        result.AddedRelationshipCount + result.UpdatedRelationshipCount +
                        result.AddedLoreCount + result.UpdatedLoreCount +
                        result.AddedForeshadowingCount + result.UpdatedForeshadowingCount;
        if (cardTotal > 0) summaryParts.Add(loc.Format("Consult.Handoff.PartCards", cardTotal));
        if (result.BatchDraftUpdated) summaryParts.Add(loc.Format("Consult.Handoff.PartBatch", result.AddedBatchPlanItemCount));
        if (result.AddedChapterCount > 0 || result.AddedEpisodeCount > 0)
            summaryParts.Add(loc.Format("Consult.Handoff.PartTree", result.AddedChapterCount, result.AddedEpisodeCount));

        StatusMessage = summaryParts.Count > 0
            ? loc.Format("Consult.Status.HandedOff", string.Join(" / ", summaryParts))
            : loc.Get("Consult.Status.HandedOffNoChanges");

        return result;
    }
}
