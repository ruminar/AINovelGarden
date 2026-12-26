using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using AINovelGarden.Infrastructure;
using AINovelGarden.Models;
using AINovelGarden.Services;

namespace AINovelGarden.ViewModels;

public sealed partial class MainViewModel
{
    private readonly ParagraphLockDocument _revisionDocument = new();
    private readonly RevisionHistoryStack _revisionHistory = new();
    private EpisodeRevisionState? _currentRevisionState;
    private string? _loadedRevisionEpisodeId;
    private bool _isRevisionStateDirty;
    private int _revisionSelectionStartLine;
    private int _revisionSelectionEndLine;
    private bool _suppressRevisionSyncFromEditor;

    /// <summary>
    /// Raised whenever the Revision Mode document is loaded, replaced (apply/undo/redo), or lock styles changed programmatically.
    /// The boolean argument indicates whether the full text must be reloaded into the RichTextBox (true)
    /// or only paragraph lock visual styles need to be refreshed (false).
    /// </summary>
    public event EventHandler<bool>? RevisionDocumentViewSyncRequested;

    public IReadOnlyList<RevisionPresetOption> RevisionPresetOptions { get; } =
    [
        new(RevisionPresetKind.BridgeAndExpand, "Revision.Preset.BridgeAndExpand", "Revision.Preset.BridgeAndExpand.Tooltip"),
        new(RevisionPresetKind.RewriteUnlocked, "Revision.Preset.RewriteUnlocked", "Revision.Preset.RewriteUnlocked.Tooltip"),
        new(RevisionPresetKind.EnrichDescription, "Revision.Preset.EnrichDescription", "Revision.Preset.EnrichDescription.Tooltip"),
        new(RevisionPresetKind.TightenProse, "Revision.Preset.TightenProse", "Revision.Preset.TightenProse.Tooltip")
    ];

    public ObservableCollection<RevisionProposalHistoryItemViewModel> RevisionProposalHistory { get; } = [];
    public ObservableCollection<RevisionRightBlockItemViewModel> RevisionRightBlocks { get; } = [];
    public ObservableCollection<RevisionReadThroughLineViewModel> RevisionReadThroughLines { get; } = [];

    private RevisionPresetKind _revisionSelectedPreset = RevisionPresetKind.BridgeAndExpand;
    public RevisionPresetKind RevisionSelectedPreset
    {
        get => _revisionSelectedPreset;
        set
        {
            if (SetProperty(ref _revisionSelectedPreset, value))
            {
                if (_currentRevisionState is not null)
                {
                    _currentRevisionState.LastPresetKey = value.ToString();
                    _isRevisionStateDirty = true;
                }
                OnPropertyChanged(nameof(IsRevisionPresetBridgeActive));
                OnPropertyChanged(nameof(IsRevisionPresetRewriteActive));
                OnPropertyChanged(nameof(IsRevisionPresetEnrichActive));
                OnPropertyChanged(nameof(IsRevisionPresetTightenActive));
            }
        }
    }

    public bool IsRevisionPresetBridgeActive => RevisionSelectedPreset == RevisionPresetKind.BridgeAndExpand;
    public bool IsRevisionPresetRewriteActive => RevisionSelectedPreset == RevisionPresetKind.RewriteUnlocked;
    public bool IsRevisionPresetEnrichActive => RevisionSelectedPreset == RevisionPresetKind.EnrichDescription;
    public bool IsRevisionPresetTightenActive => RevisionSelectedPreset == RevisionPresetKind.TightenProse;

    private RevisionTargetScope _revisionTargetScope = RevisionTargetScope.WholeEpisode;
    public RevisionTargetScope RevisionTargetScope
    {
        get => _revisionTargetScope;
        set
        {
            if (SetProperty(ref _revisionTargetScope, value))
            {
                OnPropertyChanged(nameof(IsRevisionScopeWholeEpisode));
                OnPropertyChanged(nameof(IsRevisionScopeAroundSelection));
            }
        }
    }

    private RevisionPointerMode _revisionPointerMode = RevisionPointerMode.NormalEdit;
    public RevisionPointerMode RevisionPointerMode
    {
        get => _revisionPointerMode;
        set
        {
            if (SetProperty(ref _revisionPointerMode, value))
            {
                OnPropertyChanged(nameof(IsRevisionNormalEditMode));
                OnPropertyChanged(nameof(IsRevisionContinuousLockMode));
                OnPropertyChanged(nameof(IsRevisionContinuousUnlockMode));
                OnPropertyChanged(nameof(IsRevisionPointerPaintMode));
                OnPropertyChanged(nameof(IsRevisionLeftEditorReadOnly));
                OnPropertyChanged(nameof(RevisionPointerModeBannerText));
                RelayCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsRevisionNormalEditMode => RevisionPointerMode == RevisionPointerMode.NormalEdit;
    public bool IsRevisionContinuousLockMode => RevisionPointerMode == RevisionPointerMode.ContinuousLock;
    public bool IsRevisionContinuousUnlockMode => RevisionPointerMode == RevisionPointerMode.ContinuousUnlock;
    public bool IsRevisionPointerPaintMode => RevisionPointerMode != RevisionPointerMode.NormalEdit;
    public bool IsRevisionLeftEditorReadOnly => IsSelectedNovelLockedByBatch || IsRevisionPointerPaintMode;

    public string RevisionPointerModeBannerText => RevisionPointerMode switch
    {
        RevisionPointerMode.ContinuousLock => LocalizationService.Instance.Get("Revision.PointerMode.LockBanner"),
        RevisionPointerMode.ContinuousUnlock => LocalizationService.Instance.Get("Revision.PointerMode.UnlockBanner"),
        _ => string.Empty
    };

    public bool IsRevisionScopeWholeEpisode
    {
        get => RevisionTargetScope == RevisionTargetScope.WholeEpisode;
        set
        {
            if (value) RevisionTargetScope = RevisionTargetScope.WholeEpisode;
        }
    }

    public bool IsRevisionScopeAroundSelection
    {
        get => RevisionTargetScope == RevisionTargetScope.AroundSelection;
        set
        {
            if (value) RevisionTargetScope = RevisionTargetScope.AroundSelection;
        }
    }

    private string _revisionModeInstruction = string.Empty;
    public string RevisionModeInstruction
    {
        get => _revisionModeInstruction;
        set
        {
            if (SetProperty(ref _revisionModeInstruction, value) && _currentRevisionState is not null)
            {
                _currentRevisionState.LastInstruction = value ?? string.Empty;
                _isRevisionStateDirty = true;
            }
        }
    }

    private int _revisionTargetWordCount = 3000;
    public int RevisionTargetWordCount
    {
        get => _revisionTargetWordCount;
        set
        {
            var clamped = Math.Clamp(value, 300, 30000);
            if (SetProperty(ref _revisionTargetWordCount, clamped) && _currentRevisionState is not null)
            {
                _currentRevisionState.TargetWordCountOverride = clamped;
                _isRevisionStateDirty = true;
            }
        }
    }

    private bool _isRevisionInstructionPanelExpanded = true;
    public bool IsRevisionInstructionPanelExpanded
    {
        get => _isRevisionInstructionPanelExpanded;
        set => SetProperty(ref _isRevisionInstructionPanelExpanded, value);
    }

    private string _revisionRightViewMode = "Slots"; // "Slots" | "ReadThrough"
    public string RevisionRightViewMode
    {
        get => _revisionRightViewMode;
        set
        {
            if (SetProperty(ref _revisionRightViewMode, value))
            {
                OnPropertyChanged(nameof(IsRevisionRightSlotsView));
                OnPropertyChanged(nameof(IsRevisionRightReadThroughView));
            }
        }
    }

    public bool IsRevisionRightSlotsView => RevisionRightViewMode == "Slots";
    public bool IsRevisionRightReadThroughView => RevisionRightViewMode == "ReadThrough";

    private RevisionProposalHistoryItemViewModel? _selectedRevisionProposalItem;
    public RevisionProposalHistoryItemViewModel? SelectedRevisionProposalItem
    {
        get => _selectedRevisionProposalItem;
        set
        {
            if (SetProperty(ref _selectedRevisionProposalItem, value))
            {
                if (_currentRevisionState is not null)
                {
                    _currentRevisionState.SelectedProposalId = value?.Id;
                    _isRevisionStateDirty = true;
                }
                RebuildRevisionRightPaneViews();
                NotifyRevisionProposalProperties();
                RelayCommand.RaiseCanExecuteChanged();
            }
        }
    }

    private string _revisionRealignNotice = string.Empty;
    public string RevisionRealignNotice
    {
        get => _revisionRealignNotice;
        set
        {
            if (SetProperty(ref _revisionRealignNotice, value))
            {
                OnPropertyChanged(nameof(HasRevisionRealignNotice));
            }
        }
    }

    public bool HasRevisionRealignNotice => !string.IsNullOrWhiteSpace(RevisionRealignNotice);

    public IReadOnlyList<RevisionParagraph> CurrentRevisionParagraphs => _revisionDocument.Paragraphs;

    public bool HasSelectedRevisionProposal => SelectedRevisionProposalItem is not null;

    public string SelectedRevisionProposalSummary => SelectedRevisionProposalItem?.Model.Summary ?? string.Empty;

    public bool HasSelectedRevisionProposalSummary => !string.IsNullOrWhiteSpace(SelectedRevisionProposalSummary);

    public string SelectedRevisionProposalMetaText
    {
        get
        {
            if (SelectedRevisionProposalItem is null) return string.Empty;
            var m = SelectedRevisionProposalItem.Model;
            var loc = LocalizationService.Instance;
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(m.ProviderSummary))
            {
                parts.Add(m.ProviderSummary);
            }
            var changedCount = m.SlotChanges.Count(s => s.HasChanges);
            parts.Add(loc.Format("Revision.Proposal.ChangedSlotsCount", changedCount));
            if (m.SanitizedBoundaryCount > 0)
            {
                parts.Add(loc.Format("Revision.Proposal.BoundarySanitizedNote", m.SanitizedBoundaryCount));
            }
            return string.Join("  |  ", parts);
        }
    }

    public bool IsSelectedRevisionProposalStale =>
        SelectedRevisionProposalItem is not null &&
        !RevisionSlotEngine.IsProposalBaselineCurrent(_revisionDocument, SelectedRevisionProposalItem.Model);

    public bool CanApplySelectedRevisionProposalAll =>
        SelectedEpisode is not null &&
        !IsBusy &&
        !IsSelectedNovelLockedByBatch &&
        SelectedRevisionProposalItem is not null &&
        !IsSelectedRevisionProposalStale &&
        SelectedRevisionProposalItem.Model.SlotChanges.Any(s => !s.IsApplied && s.HasChanges);

    public bool CanRevisionUndo => SelectedEpisode is not null && !IsBusy && !IsSelectedNovelLockedByBatch && _revisionHistory.CanUndo;
    public bool CanRevisionRedo => SelectedEpisode is not null && !IsBusy && !IsSelectedNovelLockedByBatch && _revisionHistory.CanRedo;

    public string RevisionHeaderEpisodeTitle =>
        SelectedEpisode is null
            ? string.Empty
            : $"{SelectedEpisode.EpisodeLabel}  {SelectedEpisode.DisplayTitle}";

    public string RevisionLockStatsText
    {
        get
        {
            var loc = LocalizationService.Instance;
            var total = _revisionDocument.NonEmptyParagraphCount;
            var locked = _revisionDocument.LockedParagraphCount;
            var pct = total > 0 ? (int)Math.Round(100.0 * locked / total) : 0;
            return loc.Format("Revision.Header.LockStats", locked, total, pct);
        }
    }

    public string RevisionSelectionStatusText
    {
        get
        {
            if (SelectedEpisode is null || _revisionDocument.LineCount == 0)
            {
                return string.Empty;
            }

            var lo = Math.Clamp(Math.Min(_revisionSelectionStartLine, _revisionSelectionEndLine), 0, _revisionDocument.LineCount - 1);
            var hi = Math.Clamp(Math.Max(_revisionSelectionStartLine, _revisionSelectionEndLine), 0, _revisionDocument.LineCount - 1);
            var count = hi - lo + 1;
            var lockedCount = 0;
            var unlockedCount = 0;
            for (var i = lo; i <= hi; i++)
            {
                var p = _revisionDocument.Paragraphs[i];
                if (string.IsNullOrWhiteSpace(p.Text)) continue;
                if (p.IsLocked) lockedCount++;
                else unlockedCount++;
            }

            return LocalizationService.Instance.Format("Revision.Footer.SelectionStatus", count, lockedCount, unlockedCount);
        }
    }

    public string RevisionAiProviderLabel
    {
        get
        {
            var loc = LocalizationService.Instance;
            return Settings.TextAiProvider switch
            {
                TextAiProviderKind.Ollama => string.IsNullOrWhiteSpace(Settings.OllamaModel)
                    ? loc.Get("Settings.Provider.Ollama")
                    : $"Ollama ({Settings.OllamaModel})",
                TextAiProviderKind.GeminiApi => $"Gemini API ({Settings.GeminiApiTextModel})",
                _ => string.IsNullOrWhiteSpace(Settings.AntigravityCliModel)
                    ? "Antigravity CLI"
                    : $"Antigravity CLI ({Settings.AntigravityCliModel})"
            };
        }
    }

    // Commands
    public ICommand GenerateRevisionProposalCommand { get; private set; } = null!;
    public ICommand SelectRevisionPresetCommand { get; private set; } = null!;
    public ICommand LockSelectedParagraphsCommand { get; private set; } = null!;
    public ICommand UnlockSelectedParagraphsCommand { get; private set; } = null!;
    public ICommand ToggleSelectedParagraphsLockCommand { get; private set; } = null!;
    public ICommand SetRevisionPointerModeCommand { get; private set; } = null!;
    public ICommand ExitRevisionPointerModeCommand { get; private set; } = null!;
    public ICommand InsertRevisionGapCommand { get; private set; } = null!;
    public ICommand LockAllParagraphsCommand { get; private set; } = null!;
    public ICommand UnlockAllParagraphsCommand { get; private set; } = null!;
    public ICommand RevisionUndoCommand { get; private set; } = null!;
    public ICommand RevisionRedoCommand { get; private set; } = null!;
    public ICommand ApplyRevisionProposalAllCommand { get; private set; } = null!;
    public ICommand ApplyRevisionSlotCommand { get; private set; } = null!;
    public ICommand DeleteSelectedRevisionProposalCommand { get; private set; } = null!;
    public ICommand SwitchRevisionRightViewModeCommand { get; private set; } = null!;
    public ICommand DismissRevisionRealignNoticeCommand { get; private set; } = null!;

    private void InitializeRevisionModeCommands()
    {
        GenerateRevisionProposalCommand = new AsyncRelayCommand(
            GenerateRevisionProposalAsync,
            () => SelectedEpisode is not null && !IsBusy && !IsSelectedNovelLockedByBatch,
            HandleAsyncError);

        SelectRevisionPresetCommand = new RelayCommand(p =>
        {
            if (p is RevisionPresetKind kind)
            {
                RevisionSelectedPreset = kind;
            }
            else if (p is string s && Enum.TryParse<RevisionPresetKind>(s, ignoreCase: true, out var parsed))
            {
                RevisionSelectedPreset = parsed;
            }
        });

        LockSelectedParagraphsCommand = new RelayCommand(
            () => ApplyManualLockOperation(isLocked: true),
            () => SelectedEpisode is not null && !IsBusy && !IsSelectedNovelLockedByBatch);

        UnlockSelectedParagraphsCommand = new RelayCommand(
            () => ApplyManualLockOperation(isLocked: false),
            () => SelectedEpisode is not null && !IsBusy && !IsSelectedNovelLockedByBatch);

        ToggleSelectedParagraphsLockCommand = new RelayCommand(
            ToggleSelectedParagraphsLock,
            () => SelectedEpisode is not null && !IsBusy && !IsSelectedNovelLockedByBatch);

        SetRevisionPointerModeCommand = new RelayCommand(
            p =>
            {
                RevisionPointerMode target;
                if (p is RevisionPointerMode m)
                {
                    target = m;
                }
                else if (p is string s && Enum.TryParse<RevisionPointerMode>(s, ignoreCase: true, out var parsed))
                {
                    target = parsed;
                }
                else
                {
                    return;
                }

                // Clicking the already-active continuous mode toggles cleanly back to NormalEdit
                if (target != RevisionPointerMode.NormalEdit && RevisionPointerMode == target)
                {
                    RevisionPointerMode = RevisionPointerMode.NormalEdit;
                    StatusMessage = LocalizationService.Instance.Get("Revision.Status.ModeNormalEdit");
                    return;
                }

                RevisionPointerMode = target;
                StatusMessage = target switch
                {
                    RevisionPointerMode.ContinuousLock => LocalizationService.Instance.Get("Revision.Status.ModeContinuousLock"),
                    RevisionPointerMode.ContinuousUnlock => LocalizationService.Instance.Get("Revision.Status.ModeContinuousUnlock"),
                    _ => LocalizationService.Instance.Get("Revision.Status.ModeNormalEdit")
                };
            },
            _ => SelectedEpisode is not null && !IsBusy && !IsSelectedNovelLockedByBatch);

        ExitRevisionPointerModeCommand = new RelayCommand(
            () =>
            {
                if (RevisionPointerMode != RevisionPointerMode.NormalEdit)
                {
                    RevisionPointerMode = RevisionPointerMode.NormalEdit;
                    StatusMessage = LocalizationService.Instance.Get("Revision.Status.ModeNormalEdit");
                }
            },
            () => IsRevisionPointerPaintMode);

        InsertRevisionGapCommand = new RelayCommand(
            InsertRevisionEmptyGap,
            () => SelectedEpisode is not null && !IsBusy && !IsSelectedNovelLockedByBatch);

        LockAllParagraphsCommand = new RelayCommand(
            () => ApplyLockAllOperation(isLocked: true),
            () => SelectedEpisode is not null && !IsBusy && !IsSelectedNovelLockedByBatch);

        UnlockAllParagraphsCommand = new RelayCommand(
            () => ApplyLockAllOperation(isLocked: false),
            () => SelectedEpisode is not null && !IsBusy && !IsSelectedNovelLockedByBatch);

        RevisionUndoCommand = new RelayCommand(ExecuteRevisionUndo, () => CanRevisionUndo);
        RevisionRedoCommand = new RelayCommand(ExecuteRevisionRedo, () => CanRevisionRedo);

        ApplyRevisionProposalAllCommand = new RelayCommand(
            ApplySelectedRevisionProposalAll,
            () => CanApplySelectedRevisionProposalAll);

        ApplyRevisionSlotCommand = new RelayCommand(
            p =>
            {
                if (p is RevisionRightBlockItemViewModel block && !block.IsFixedAnchor)
                {
                    ApplySingleRevisionSlot(block.BlockId);
                }
                else if (p is string slotId)
                {
                    ApplySingleRevisionSlot(slotId);
                }
            },
            p => SelectedEpisode is not null && !IsBusy && !IsSelectedNovelLockedByBatch &&
                 SelectedRevisionProposalItem is not null && !IsSelectedRevisionProposalStale &&
                 (p is not RevisionRightBlockItemViewModel b || b.CanApplyIndividually));

        DeleteSelectedRevisionProposalCommand = new RelayCommand(
            DeleteSelectedRevisionProposal,
            () => SelectedRevisionProposalItem is not null && !IsBusy);

        SwitchRevisionRightViewModeCommand = new RelayCommand(p =>
        {
            if (p is string mode && mode is "Slots" or "ReadThrough")
            {
                RevisionRightViewMode = mode;
            }
        });

        DismissRevisionRealignNoticeCommand = new RelayCommand(() => RevisionRealignNotice = string.Empty);
    }

    /// <summary>
    /// Lazily loads or reloads Revision Mode state for the currently selected episode.
    /// Never runs at startup or when browsing other tabs.
    /// </summary>
    public void EnsureRevisionModeLoaded(bool forceReload = false)
    {
        if (SelectedEpisode is null)
        {
            _loadedRevisionEpisodeId = null;
            _currentRevisionState = null;
            _isRevisionStateDirty = false;
            _revisionDocument.ReplaceAll([new RevisionParagraph(string.Empty, false)]);
            _revisionHistory.Clear();
            RevisionProposalHistory.Clear();
            RevisionRightBlocks.Clear();
            RevisionReadThroughLines.Clear();
            SelectedRevisionProposalItem = null;
            RevisionRealignNotice = string.Empty;
            NotifyRevisionAllProperties();
            RevisionDocumentViewSyncRequested?.Invoke(this, true);
            return;
        }

        var episode = SelectedEpisode.Model;
        var ownerNovel = episode.IsStandalone ? null : GetRealOwnerNovel(episode);
        Repository.EnsureEpisodeBodyLoaded(ownerNovel, episode);

        var currentBodyHash = ParagraphLockDocument.ComputeBodyHash(episode.BodyText);
        if (!forceReload &&
            string.Equals(_loadedRevisionEpisodeId, episode.Id, StringComparison.Ordinal) &&
            _currentRevisionState is not null &&
            string.Equals(_revisionDocument.ComputeCurrentBodyHash(), currentBodyHash, StringComparison.OrdinalIgnoreCase))
        {
            // Already synced in memory with current body.txt
            NotifyRevisionAllProperties();
            RevisionDocumentViewSyncRequested?.Invoke(this, true);
            return;
        }

        var loadedState = Repository.LoadEpisodeRevisionState(ownerNovel, episode);
        var realign = ParagraphLockDocument.FromPlainText(
            episode.BodyText,
            loadedState?.LockedParagraphs,
            loadedState?.SyncedBodyHash);

        _revisionDocument.ReplaceAll(realign.Document.Paragraphs);
        _revisionHistory.Clear();
        RevisionPointerMode = RevisionPointerMode.NormalEdit;
        _loadedRevisionEpisodeId = episode.Id;

        if (loadedState is null)
        {
            _currentRevisionState = new EpisodeRevisionState
            {
                EpisodeId = episode.Id,
                SyncedBodyHash = _revisionDocument.ComputeCurrentBodyHash(),
                LockedParagraphs = _revisionDocument.ExportAnchors(),
                LastPresetKey = nameof(RevisionPresetKind.BridgeAndExpand),
                TargetWordCountOverride = episode.TargetWordCount
            };
            _isRevisionStateDirty = false;
        }
        else
        {
            _currentRevisionState = loadedState;
            _currentRevisionState.SyncedBodyHash = _revisionDocument.ComputeCurrentBodyHash();
            _currentRevisionState.LockedParagraphs = _revisionDocument.ExportAnchors();
            _isRevisionStateDirty = realign.WasExternalEdit;
        }

        _revisionModeInstruction = _currentRevisionState.LastInstruction;
        _revisionTargetWordCount = _currentRevisionState.TargetWordCountOverride ?? Math.Clamp(episode.TargetWordCount, 300, 30000);
        _revisionSelectedPreset = Enum.TryParse<RevisionPresetKind>(_currentRevisionState.LastPresetKey, ignoreCase: true, out var parsedPreset)
            ? parsedPreset
            : RevisionPresetKind.BridgeAndExpand;
        _revisionSelectionStartLine = 0;
        _revisionSelectionEndLine = 0;

        if (realign.WasExternalEdit && (realign.RealignedLockCount > 0 || realign.LostLockCount > 0))
        {
            RevisionRealignNotice = LocalizationService.Instance.Format(
                "Revision.Notice.ExternalEditRealigned",
                realign.RealignedLockCount,
                realign.LostLockCount);
        }
        else
        {
            RevisionRealignNotice = string.Empty;
        }

        RebuildRevisionProposalHistoryList(_currentRevisionState.SelectedProposalId);
        NotifyRevisionAllProperties();
        RevisionDocumentViewSyncRequested?.Invoke(this, true);
    }

    public void SaveRevisionStateIfDirty()
    {
        if (!_isRevisionStateDirty || _currentRevisionState is null || SelectedEpisode is null)
        {
            return;
        }

        var episode = SelectedEpisode.Model;
        if (!string.Equals(_loadedRevisionEpisodeId, episode.Id, StringComparison.Ordinal))
        {
            return;
        }

        var ownerNovel = episode.IsStandalone ? null : GetRealOwnerNovel(episode);
        if (ownerNovel is not null && IsNovelLockedByBatch(ownerNovel.Id))
        {
            return;
        }

        _currentRevisionState.EpisodeId = episode.Id;
        _currentRevisionState.SyncedBodyHash = _revisionDocument.ComputeCurrentBodyHash();
        _currentRevisionState.LockedParagraphs = _revisionDocument.ExportAnchors();
        _currentRevisionState.LastInstruction = _revisionModeInstruction;
        _currentRevisionState.LastPresetKey = _revisionSelectedPreset.ToString();
        _currentRevisionState.TargetWordCountOverride = _revisionTargetWordCount;
        _currentRevisionState.SelectedProposalId = SelectedRevisionProposalItem?.Id;

        Repository.SaveEpisodeRevisionState(ownerNovel, episode, _currentRevisionState);
        _isRevisionStateDirty = false;
    }

    /// <summary>
    /// Called by RevisionModeView after direct user edits (only once Japanese IME composition finishes).
    /// Updates paragraph locks automatically, syncs canonical body.txt in memory, and refreshes lock visuals.
    /// </summary>
    public void OnRevisionEditorUserTextChanged(string newPlainText, int caretLine)
    {
        if (_suppressRevisionSyncFromEditor || SelectedEpisode is null)
        {
            return;
        }

        if (IsSelectedNovelLockedByBatch)
        {
            RevisionDocumentViewSyncRequested?.Invoke(this, true);
            return;
        }

        var beforeSnapshot = _revisionDocument.CloneParagraphs();
        if (!_revisionDocument.ApplyUserTextEdit(newPlainText))
        {
            return;
        }

        _revisionHistory.PushUndoCheckpoint(beforeSnapshot, caretLine, coalesceEligible: true);
        SyncRevisionDocumentToEpisodeBody(markRevisionDirty: true);
        RevisionDocumentViewSyncRequested?.Invoke(this, false);
        NotifyRevisionAllProperties();
    }

    public void UpdateRevisionSelectionLineRange(int startLine, int endLine)
    {
        var maxLine = Math.Max(0, _revisionDocument.LineCount - 1);
        var lo = Math.Clamp(Math.Min(startLine, endLine), 0, maxLine);
        var hi = Math.Clamp(Math.Max(startLine, endLine), 0, maxLine);
        if (_revisionSelectionStartLine == lo && _revisionSelectionEndLine == hi)
        {
            return;
        }

        _revisionSelectionStartLine = lo;
        _revisionSelectionEndLine = hi;
        OnPropertyChanged(nameof(RevisionSelectionStatusText));
    }

    public void ApplyManualLockOperation(bool isLocked)
    {
        if (SelectedEpisode is null || IsSelectedNovelLockedByBatch) return;
        EnsureRevisionModeLoaded();

        var before = _revisionDocument.CloneParagraphs();
        if (!_revisionDocument.SetLockForRange(_revisionSelectionStartLine, _revisionSelectionEndLine, isLocked))
        {
            return;
        }

        _revisionHistory.PushUndoCheckpoint(before, _revisionSelectionStartLine, coalesceEligible: false);
        _isRevisionStateDirty = true;
        SaveRevisionStateIfDirty();
        RevisionDocumentViewSyncRequested?.Invoke(this, false);
        NotifyRevisionAllProperties();
        StatusMessage = LocalizationService.Instance.Get(isLocked ? "Revision.Status.ParagraphsLocked" : "Revision.Status.ParagraphsUnlocked");
    }

    public void ToggleSelectedParagraphsLock()
    {
        if (SelectedEpisode is null || IsSelectedNovelLockedByBatch) return;
        EnsureRevisionModeLoaded();

        var before = _revisionDocument.CloneParagraphs();
        if (!_revisionDocument.ToggleLockForRange(_revisionSelectionStartLine, _revisionSelectionEndLine))
        {
            return;
        }

        _revisionHistory.PushUndoCheckpoint(before, _revisionSelectionStartLine, coalesceEligible: false);
        _isRevisionStateDirty = true;
        SaveRevisionStateIfDirty();
        RevisionDocumentViewSyncRequested?.Invoke(this, false);
        NotifyRevisionAllProperties();
    }

    /// <summary>
    /// Applies the active continuous lock / unlock pointer mode to a single clicked or swept paragraph.
    /// Keeps the active pointer mode unchanged so the user can process multiple paragraphs in sequence.
    /// Returns true only when the paragraph's lock state actually changed (no-op on empty or already-matching lines).
    /// </summary>
    public bool ApplyRevisionPointerActionToLine(int lineIndex, bool pushUndoCheckpoint = true)
    {
        if (SelectedEpisode is null || IsBusy || IsSelectedNovelLockedByBatch || !IsRevisionPointerPaintMode)
        {
            return false;
        }

        if (lineIndex < 0 || lineIndex >= _revisionDocument.LineCount)
        {
            return false;
        }

        var targetLock = RevisionPointerMode == RevisionPointerMode.ContinuousLock;
        var before = pushUndoCheckpoint ? _revisionDocument.CloneParagraphs() : null;
        if (!_revisionDocument.SetLockForRange(lineIndex, lineIndex, targetLock))
        {
            UpdateRevisionSelectionLineRange(lineIndex, lineIndex);
            return false;
        }

        if (before is not null)
        {
            _revisionHistory.PushUndoCheckpoint(before, lineIndex, coalesceEligible: false);
        }

        _revisionSelectionStartLine = lineIndex;
        _revisionSelectionEndLine = lineIndex;
        _isRevisionStateDirty = true;
        SaveRevisionStateIfDirty();
        RevisionDocumentViewSyncRequested?.Invoke(this, false);
        NotifyRevisionAllProperties();
        return true;
    }

    public void ApplyLockAllOperation(bool isLocked)
    {
        if (SelectedEpisode is null || IsSelectedNovelLockedByBatch) return;
        EnsureRevisionModeLoaded();

        var before = _revisionDocument.CloneParagraphs();
        if (!_revisionDocument.SetAllLocked(isLocked))
        {
            return;
        }

        _revisionHistory.PushUndoCheckpoint(before, _revisionSelectionStartLine, coalesceEligible: false);
        _isRevisionStateDirty = true;
        SaveRevisionStateIfDirty();
        RevisionDocumentViewSyncRequested?.Invoke(this, false);
        NotifyRevisionAllProperties();
        StatusMessage = LocalizationService.Instance.Get(isLocked ? "Revision.Status.AllLocked" : "Revision.Status.AllUnlocked");
    }

    public void InsertRevisionEmptyGap()
    {
        if (SelectedEpisode is null || IsSelectedNovelLockedByBatch) return;
        EnsureRevisionModeLoaded();

        var before = _revisionDocument.CloneParagraphs();
        var insertedLine = _revisionDocument.InsertEmptyGapAfter(_revisionSelectionEndLine);
        _revisionHistory.PushUndoCheckpoint(before, _revisionSelectionEndLine, coalesceEligible: false);
        _revisionSelectionStartLine = insertedLine;
        _revisionSelectionEndLine = insertedLine;

        SyncRevisionDocumentToEpisodeBody(markRevisionDirty: true);
        SaveCurrentEpisode(showStatus: false);
        SaveRevisionStateIfDirty();
        RevisionDocumentViewSyncRequested?.Invoke(this, true);
        NotifyRevisionAllProperties();
        StatusMessage = LocalizationService.Instance.Get("Revision.Status.GapInserted");
    }

    public void ExecuteRevisionUndo()
    {
        if (!CanRevisionUndo) return;
        var snap = _revisionHistory.Undo(_revisionDocument.Paragraphs, _revisionSelectionStartLine);
        if (snap is null) return;

        _revisionDocument.ReplaceAll(snap.Paragraphs);
        _revisionSelectionStartLine = Math.Clamp(snap.CaretLine, 0, Math.Max(0, _revisionDocument.LineCount - 1));
        _revisionSelectionEndLine = _revisionSelectionStartLine;
        SyncRevisionDocumentToEpisodeBody(markRevisionDirty: true);
        SaveCurrentEpisode(showStatus: false);
        SaveRevisionStateIfDirty();
        RevisionDocumentViewSyncRequested?.Invoke(this, true);
        NotifyRevisionAllProperties();
        StatusMessage = LocalizationService.Instance.Get("Revision.Status.Undone");
    }

    public void ExecuteRevisionRedo()
    {
        if (!CanRevisionRedo) return;
        var snap = _revisionHistory.Redo(_revisionDocument.Paragraphs, _revisionSelectionStartLine);
        if (snap is null) return;

        _revisionDocument.ReplaceAll(snap.Paragraphs);
        _revisionSelectionStartLine = Math.Clamp(snap.CaretLine, 0, Math.Max(0, _revisionDocument.LineCount - 1));
        _revisionSelectionEndLine = _revisionSelectionStartLine;
        SyncRevisionDocumentToEpisodeBody(markRevisionDirty: true);
        SaveCurrentEpisode(showStatus: false);
        SaveRevisionStateIfDirty();
        RevisionDocumentViewSyncRequested?.Invoke(this, true);
        NotifyRevisionAllProperties();
        StatusMessage = LocalizationService.Instance.Get("Revision.Status.Redone");
    }

    public async Task GenerateRevisionProposalAsync()
    {
        if (SelectedEpisode is null) return;
        if (IsSelectedNovelLockedByBatch)
        {
            StatusMessage = LocalizationService.Instance.Get("Batch.Error.TargetNovelLocked");
            return;
        }

        EnsureRevisionModeLoaded();
        // Flush user's current left-pane edits safely before invoking AI (AI generation itself remains strictly non-destructive)
        SaveCurrentEpisodeIfDirty();
        SaveRevisionStateIfDirty();

        var episode = SelectedEpisode.Model;
        var ownerNovel = episode.IsStandalone ? null : GetRealOwnerNovel(episode);
        var previousEpisodes = ownerNovel is not null
            ? GetPrecedingEpisodesInOrder(ownerNovel, episode)
            : null;

        var partition = RevisionSlotEngine.Partition(
            _revisionDocument,
            RevisionTargetScope,
            _revisionSelectionStartLine,
            _revisionSelectionEndLine);

        var request = new RevisionModeRequest
        {
            Novel = ownerNovel,
            Episode = episode,
            PreviousEpisodes = previousEpisodes,
            Partition = partition,
            Preset = RevisionSelectedPreset,
            UserInstruction = RevisionModeInstruction,
            TargetWordCount = RevisionTargetWordCount
        };

        var loc = LocalizationService.Instance;
        var providerSummary = RevisionAiProviderLabel;
        var docSnapshotAtStart = new ParagraphLockDocument(_revisionDocument.CloneParagraphs());

        await RunBusyAsync(loc.Format("Revision.Busy.Generating", providerSummary), async ct =>
        {
            var aiResponse = await AiService.GenerateRevisionSlotsAsync(request, Settings, ct);
            var proposal = RevisionSlotEngine.AssembleProposal(
                docSnapshotAtStart,
                partition,
                aiResponse,
                RevisionModeInstruction,
                RevisionSelectedPreset.ToString(),
                providerSummary);

            _currentRevisionState ??= new EpisodeRevisionState
            {
                EpisodeId = episode.Id
            };
            _currentRevisionState.Proposals.Add(proposal);
            while (_currentRevisionState.Proposals.Count > EpisodeRevisionState.MaxStoredProposals)
            {
                _currentRevisionState.Proposals.RemoveAt(0);
            }
            _currentRevisionState.SelectedProposalId = proposal.Id;
            _isRevisionStateDirty = true;
            SaveRevisionStateIfDirty();

            RebuildRevisionProposalHistoryList(proposal.Id);
            NotifyRevisionAllProperties();

            var changedSlots = proposal.SlotChanges.Count(s => s.HasChanges);
            var baseStatus = loc.Format("Revision.Status.ProposalGenerated", changedSlots);
            StatusMessage = AppendAiGenerationWarning(baseStatus);
        });
    }

    public void ApplySelectedRevisionProposalAll()
    {
        if (SelectedEpisode is null || SelectedRevisionProposalItem is null || IsSelectedNovelLockedByBatch) return;

        var proposal = SelectedRevisionProposalItem.Model;
        var before = _revisionDocument.CloneParagraphs();
        var result = RevisionSlotEngine.ApplyProposalAll(_revisionDocument, proposal);

        if (result.Status == RevisionApplyStatus.BodyModifiedSinceGeneration)
        {
            StatusMessage = LocalizationService.Instance.Get("Revision.Status.StaleProposalBlocked");
            NotifyRevisionProposalProperties();
            return;
        }

        if (result.Status != RevisionApplyStatus.Applied)
        {
            StatusMessage = LocalizationService.Instance.Get("Revision.Status.NoChangesToApply");
            return;
        }

        _revisionHistory.PushUndoCheckpoint(before, _revisionSelectionStartLine, coalesceEligible: false);
        SyncRevisionDocumentToEpisodeBody(markRevisionDirty: true);
        SaveCurrentEpisode(showStatus: false);
        SaveRevisionStateIfDirty();

        SelectedRevisionProposalItem.RefreshLabel();
        RebuildRevisionRightPaneViews();
        RevisionDocumentViewSyncRequested?.Invoke(this, true);
        NotifyRevisionAllProperties();
        StatusMessage = LocalizationService.Instance.Format("Revision.Status.AppliedAll", result.AppliedSlotCount);
    }

    public void ApplySingleRevisionSlot(string slotId)
    {
        if (SelectedEpisode is null || SelectedRevisionProposalItem is null || IsSelectedNovelLockedByBatch) return;

        var proposal = SelectedRevisionProposalItem.Model;
        var before = _revisionDocument.CloneParagraphs();
        var result = RevisionSlotEngine.ApplyProposalSlot(_revisionDocument, proposal, slotId);

        if (result.Status == RevisionApplyStatus.BodyModifiedSinceGeneration)
        {
            StatusMessage = LocalizationService.Instance.Get("Revision.Status.StaleProposalBlocked");
            NotifyRevisionProposalProperties();
            return;
        }

        if (result.Status != RevisionApplyStatus.Applied)
        {
            return;
        }

        _revisionHistory.PushUndoCheckpoint(before, _revisionSelectionStartLine, coalesceEligible: false);
        SyncRevisionDocumentToEpisodeBody(markRevisionDirty: true);
        SaveCurrentEpisode(showStatus: false);
        SaveRevisionStateIfDirty();

        SelectedRevisionProposalItem.RefreshLabel();
        RebuildRevisionRightPaneViews();
        RevisionDocumentViewSyncRequested?.Invoke(this, true);
        NotifyRevisionAllProperties();
        StatusMessage = LocalizationService.Instance.Format("Revision.Status.AppliedSlot", slotId);
    }

    private void DeleteSelectedRevisionProposal()
    {
        if (_currentRevisionState is null || SelectedRevisionProposalItem is null) return;

        var idToRemove = SelectedRevisionProposalItem.Id;
        _currentRevisionState.Proposals.RemoveAll(p => string.Equals(p.Id, idToRemove, StringComparison.Ordinal));
        var nextId = _currentRevisionState.Proposals.LastOrDefault()?.Id;
        _currentRevisionState.SelectedProposalId = nextId;
        _isRevisionStateDirty = true;
        SaveRevisionStateIfDirty();

        RebuildRevisionProposalHistoryList(nextId);
        NotifyRevisionAllProperties();
        StatusMessage = LocalizationService.Instance.Get("Revision.Status.ProposalDeleted");
    }

    private void SyncRevisionDocumentToEpisodeBody(bool markRevisionDirty)
    {
        if (SelectedEpisode is null) return;
        var ep = SelectedEpisode.Model;
        var platformText = _revisionDocument.ToPlatformText(ep.BodyText);

        _suppressRevisionSyncFromEditor = true;
        try
        {
            if (!string.Equals(ep.BodyText, platformText, StringComparison.Ordinal))
            {
                ep.BodyText = platformText;
                ep.IsBodyLoaded = true;
                ep.CachedWordCount = NovelExportService.CountReadableChars(platformText);
                MarkEpisodeDirty();
                OnPropertyChanged(nameof(EpisodeBodyText));
                OnPropertyChanged(nameof(CurrentWordCountText));
                SelectedEpisode.NotifyChanged();
                NotifyTreeNodeUpdatedForEpisode(ep);
            }
        }
        finally
        {
            _suppressRevisionSyncFromEditor = false;
        }

        if (markRevisionDirty)
        {
            _isRevisionStateDirty = true;
        }
    }

    private void RebuildRevisionProposalHistoryList(string? preferredProposalId)
    {
        RevisionProposalHistory.Clear();
        if (_currentRevisionState is null || _currentRevisionState.Proposals.Count == 0)
        {
            SelectedRevisionProposalItem = null;
            return;
        }

        var total = _currentRevisionState.Proposals.Count;
        RevisionProposalHistoryItemViewModel? toSelect = null;
        for (var i = 0; i < total; i++)
        {
            var item = new RevisionProposalHistoryItemViewModel(_currentRevisionState.Proposals[i], i + 1, total);
            RevisionProposalHistory.Add(item);
            if (!string.IsNullOrWhiteSpace(preferredProposalId) &&
                string.Equals(item.Id, preferredProposalId, StringComparison.Ordinal))
            {
                toSelect = item;
            }
        }

        SelectedRevisionProposalItem = toSelect ?? RevisionProposalHistory.LastOrDefault();
    }

    private void RebuildRevisionRightPaneViews()
    {
        RevisionRightBlocks.Clear();
        RevisionReadThroughLines.Clear();

        if (SelectedRevisionProposalItem is null) return;
        var proposal = SelectedRevisionProposalItem.Model;
        var loc = LocalizationService.Instance;

        // 1. Build Slot Comparison blocks: alternate Slot[i] and FixedAnchor[i]
        var hasExplicitAnchorBlocks = proposal.AnchorBlocks.Count > 0;
        var groupedAnchors = hasExplicitAnchorBlocks
            ? null
            : GroupConsecutiveAnchors(proposal.SourceLockedParagraphs.OrderBy(a => a.LineIndex).ToList());

        for (var i = 0; i < proposal.SlotChanges.Count; i++)
        {
            var sc = proposal.SlotChanges[i];
            RevisionRightBlocks.Add(new RevisionRightBlockItemViewModel
            {
                IsFixedAnchor = false,
                BlockId = sc.SlotId,
                HeaderLabel = loc.Format("Revision.Block.SlotHeader", sc.SlotId),
                OriginalText = sc.OriginalText,
                ProposedText = sc.ProposedText,
                Note = sc.Note,
                HasChanges = sc.HasChanges,
                IsApplied = sc.IsApplied
            });

            if (hasExplicitAnchorBlocks && i < proposal.AnchorBlocks.Count)
            {
                var ab = proposal.AnchorBlocks[i];
                var header = ab.IsScopeFrozen
                    ? loc.Format("Revision.Block.ScopeFrozenHeader", i + 1)
                    : loc.Format("Revision.Block.LockedHeader", i + 1);
                RevisionRightBlocks.Add(new RevisionRightBlockItemViewModel
                {
                    IsFixedAnchor = true,
                    BlockId = string.IsNullOrWhiteSpace(ab.AnchorId) ? $"L{i + 1}" : ab.AnchorId,
                    HeaderLabel = header,
                    OriginalText = ab.Text,
                    ProposedText = ab.Text,
                    HasChanges = false,
                    IsApplied = false
                });
            }
            else if (groupedAnchors is not null && i < groupedAnchors.Count)
            {
                var anchorText = string.Join("\n", groupedAnchors[i].Select(a => a.Text));
                RevisionRightBlocks.Add(new RevisionRightBlockItemViewModel
                {
                    IsFixedAnchor = true,
                    BlockId = $"L{i + 1}",
                    HeaderLabel = loc.Format("Revision.Block.LockedHeader", i + 1),
                    OriginalText = anchorText,
                    ProposedText = anchorText,
                    HasChanges = false,
                    IsApplied = false
                });
            }
        }

        // 2. Build Read-Through lines
        var assembledLines = ParagraphLockDocument.NormalizeLineEndings(proposal.AssembledText).Split('\n');
        var lockedLineSet = proposal.AssembledLockedLineIndices.ToHashSet();
        var changedProposedLineSet = new HashSet<string>(StringComparer.Ordinal);
        foreach (var sc in proposal.SlotChanges.Where(s => s.HasChanges))
        {
            foreach (var l in ParagraphLockDocument.NormalizeLineEndings(sc.ProposedText).Split('\n'))
            {
                if (!string.IsNullOrWhiteSpace(l))
                {
                    changedProposedLineSet.Add(l);
                }
            }
        }

        for (var i = 0; i < assembledLines.Length; i++)
        {
            var line = assembledLines[i];
            var isLocked = lockedLineSet.Contains(i) && !string.IsNullOrWhiteSpace(line);
            var isChanged = !isLocked && !string.IsNullOrWhiteSpace(line) && changedProposedLineSet.Contains(line);
            RevisionReadThroughLines.Add(new RevisionReadThroughLineViewModel
            {
                Text = line,
                IsLocked = isLocked,
                IsChangedByAi = isChanged
            });
        }
    }

    private static List<List<LockedParagraphAnchor>> GroupConsecutiveAnchors(IReadOnlyList<LockedParagraphAnchor> sorted)
    {
        var groups = new List<List<LockedParagraphAnchor>>();
        foreach (var anchor in sorted)
        {
            if (groups.Count > 0 && groups[^1][^1].LineIndex + 1 == anchor.LineIndex)
            {
                groups[^1].Add(anchor);
            }
            else
            {
                groups.Add([anchor]);
            }
        }
        return groups;
    }

    private List<NovelEpisode> GetPrecedingEpisodesInOrder(NovelProject novel, NovelEpisode currentEpisode)
    {
        var all = NovelStructureOrder.OrderEpisodes(novel, GetOrLoadCachedEpisodes(novel));
        var preceding = new List<NovelEpisode>();
        foreach (var ep in all)
        {
            if (string.Equals(ep.Id, currentEpisode.Id, StringComparison.Ordinal))
            {
                break;
            }
            preceding.Add(ep);
        }
        return preceding;
    }

    private void NotifyRevisionProposalProperties()
    {
        OnPropertyChanged(nameof(HasSelectedRevisionProposal));
        OnPropertyChanged(nameof(SelectedRevisionProposalSummary));
        OnPropertyChanged(nameof(HasSelectedRevisionProposalSummary));
        OnPropertyChanged(nameof(SelectedRevisionProposalMetaText));
        OnPropertyChanged(nameof(IsSelectedRevisionProposalStale));
        OnPropertyChanged(nameof(CanApplySelectedRevisionProposalAll));
    }

    private void NotifyRevisionAllProperties()
    {
        OnPropertyChanged(nameof(RevisionHeaderEpisodeTitle));
        OnPropertyChanged(nameof(RevisionLockStatsText));
        OnPropertyChanged(nameof(RevisionSelectionStatusText));
        OnPropertyChanged(nameof(RevisionAiProviderLabel));
        OnPropertyChanged(nameof(RevisionModeInstruction));
        OnPropertyChanged(nameof(RevisionTargetWordCount));
        OnPropertyChanged(nameof(RevisionSelectedPreset));
        OnPropertyChanged(nameof(IsRevisionPresetBridgeActive));
        OnPropertyChanged(nameof(IsRevisionPresetRewriteActive));
        OnPropertyChanged(nameof(IsRevisionPresetEnrichActive));
        OnPropertyChanged(nameof(IsRevisionPresetTightenActive));
        OnPropertyChanged(nameof(CanRevisionUndo));
        OnPropertyChanged(nameof(CanRevisionRedo));
        OnPropertyChanged(nameof(IsRevisionLeftEditorReadOnly));
        OnPropertyChanged(nameof(RevisionPointerModeBannerText));
        NotifyRevisionProposalProperties();
        RelayCommand.RaiseCanExecuteChanged();
    }

    private void RefreshRevisionLocalization()
    {
        foreach (var item in RevisionProposalHistory)
        {
            item.RefreshLabel();
        }
        if (SelectedRevisionProposalItem is not null || RevisionRightBlocks.Count > 0 || RevisionReadThroughLines.Count > 0)
        {
            RebuildRevisionRightPaneViews();
        }
        NotifyRevisionAllProperties();
    }
}
