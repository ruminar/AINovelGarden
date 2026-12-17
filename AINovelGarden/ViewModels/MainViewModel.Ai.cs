using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using AINovelGarden.Infrastructure;
using AINovelGarden.Models;
using AINovelGarden.Services;
using Microsoft.Win32;

namespace AINovelGarden.ViewModels;

public sealed partial class MainViewModel
{
    private string _consistencySummary = string.Empty;
    public string ConsistencySummary
    {
        get => _consistencySummary;
        set => SetProperty(ref _consistencySummary, value);
    }

    private bool _isSendingConsultation;
    public bool IsSendingConsultation
    {
        get => _isSendingConsultation;
        private set
        {
            if (SetProperty(ref _isSendingConsultation, value))
            {
                OnPropertyChanged(nameof(CanSendConsultation));
                OnPropertyChanged(nameof(CanChangeUiLanguage));
                RelayCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool CanSendConsultation => (SelectedNovel is not null || SelectedEpisode is not null) && !IsBusy && !IsSendingConsultation;

    private IllustrationSlotViewModel? _selectedIllustration;
    public IllustrationSlotViewModel? SelectedIllustration
    {
        get => _selectedIllustration;
        set
        {
            if (SetProperty(ref _selectedIllustration, value))
            {
                OnPropertyChanged(nameof(HasSelectedIllustration));
                if (IsIllustrationsActive)
                {
                    RebuildSelectedSlotReferenceOptions();
                }
            }
        }
    }

    public bool HasSelectedIllustration => SelectedIllustration is not null;

    private List<NovelEpisode> GetPreviousEpisodesForCurrent()
    {
        if (SelectedNovel is null || SelectedEpisode is null || SelectedEpisode.Model.IsStandalone) return [];
        var ordered = NovelStructureOrder.OrderEpisodes(SelectedNovel.Model, CurrentEpisodes.Select(e => e.Model));
        var currentIndex = ordered.FindIndex(e => string.Equals(e.Id, SelectedEpisode.Id, StringComparison.Ordinal));
        var previous = currentIndex > 0
            ? ordered.Take(currentIndex).ToList()
            : new List<NovelEpisode>();
        foreach (var ep in previous)
        {
            if (string.IsNullOrWhiteSpace(ep.Summary))
            {
                Repository.EnsureEpisodeBodyLoaded(SelectedNovel.Model, ep);
            }
        }
        return previous;
    }

    private async Task DraftEpisodeWithAiAsync()
    {
        if (SelectedEpisode is null) return;
        if (string.IsNullOrWhiteSpace(EpisodeOutlineMemo))
        {
            MessageBox.Show(
                LocalizationService.Instance.Get("Dialog.DraftNeedOutline.Body"),
                LocalizationService.Instance.Get("Dialog.DraftNeedOutline.Title"),
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        if (!string.IsNullOrWhiteSpace(EpisodeBodyText))
        {
            var confirm = MessageBox.Show(
                LocalizationService.Instance.Get("Dialog.ConfirmOverwrite.Body"),
                LocalizationService.Instance.Get("Dialog.ConfirmOverwrite.Title"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes) return;
        }

        await RunBusyAsync(LocalizationService.Instance.Get("Status.AiDraftBusy"), async ct =>
        {
            var effectiveNovel = GetEffectiveNovelContext(SelectedEpisode.Model);
            var chapter = effectiveNovel.Chapters.FirstOrDefault(c => c.Id == SelectedEpisode.ChapterId);
            var req = new EpisodeDraftRequest
            {
                Novel = effectiveNovel,
                Chapter = chapter,
                EpisodeNumber = EpisodeNumber,
                EpisodeTitleHint = EpisodeTitle,
                OutlineMemo = EpisodeOutlineMemo,
                TargetWordCount = EpisodeTargetWordCount,
                PreviousEpisodes = GetPreviousEpisodesForCurrent()
            };

            var res = await AiService.DraftEpisodeAsync(req, Settings, ct);
            EpisodeTitle = res.Title;
            EpisodeBodyText = res.BodyText;
            if (!string.IsNullOrWhiteSpace(res.Summary))
                EpisodeSummary = res.Summary;
            if (!string.IsNullOrWhiteSpace(res.KeyEventsAndChanges))
                EpisodeKeyEventsAndChanges = res.KeyEventsAndChanges;

            if (res.NewSettingCandidates.Count > 0)
            {
                var epLabel = SelectedEpisode.Model.IsStandalone
                    ? $"『{EpisodeTitle}』"
                    : $"{SelectedEpisode.EpisodeLabel}『{EpisodeTitle}』";
                foreach (var c in res.NewSettingCandidates)
                {
                    c.SourceEpisodeTitle = epLabel;
                    SelectedEpisode.Model.ExtractedCandidates.Add(c);
                }
                UpdatePendingCandidatesCountFast();
                if (IsBibleActive) RefreshPendingCandidates();
            }

            SaveCurrentEpisode(showStatus: false);
            if (SelectedNovel is not null && !SelectedEpisode.Model.IsStandalone)
            {
                SaveCurrentNovelIfDirty();
            }

            var candNote = res.NewSettingCandidates.Count > 0
                ? LocalizationService.Instance.Format("Status.AiDraftCandidatesNote", res.NewSettingCandidates.Count)
                : string.Empty;
            StatusMessage = AppendAiGenerationWarning(LocalizationService.Instance.Format("Status.AiDraftDone", CurrentWordCountText, candNote));
        });
    }

    private async Task ContinueEpisodeWithAiAsync()
    {
        if (SelectedEpisode is null) return;
        if (string.IsNullOrWhiteSpace(EpisodeBodyText))
        {
            MessageBox.Show(
                LocalizationService.Instance.Get("Dialog.ContinueNeedBody.Body"),
                LocalizationService.Instance.Get("Dialog.ContinueNeedBody.Title"),
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        await RunBusyAsync(LocalizationService.Instance.Get("Status.AiContinueBusy"), async ct =>
        {
            var effectiveNovel = GetEffectiveNovelContext(SelectedEpisode.Model);
            var chapter = effectiveNovel.Chapters.FirstOrDefault(c => c.Id == SelectedEpisode.ChapterId);
            var req = new EpisodeContinueRequest
            {
                Novel = effectiveNovel,
                Episode = SelectedEpisode.Model,
                Chapter = chapter,
                ContinuationGuidance = ContinuationGuidance,
                AdditionalWordCount = ContinueAdditionalWordCount,
                PreviousEpisodes = GetPreviousEpisodesForCurrent()
            };

            var res = await AiService.ContinueEpisodeAsync(req, Settings, ct);
            var existing = EpisodeBodyText.TrimEnd();
            EpisodeBodyText = string.IsNullOrEmpty(existing)
                ? res.ContinuationText.Trim()
                : $"{existing}\n\n{res.ContinuationText.Trim()}";
            ContinuationGuidance = string.Empty;
            SaveCurrentEpisode(showStatus: false);

            StatusMessage = AppendAiGenerationWarning(LocalizationService.Instance.Format("Status.AiContinueDone", CurrentWordCountText, res.Notes));
        });
    }

    private async Task ReviseSelectedExcerptAsync()
    {
        if (SelectedEpisode is null || !HasEditorSelection) return;
        if (string.IsNullOrWhiteSpace(RevisionInstruction))
        {
            MessageBox.Show(
                LocalizationService.Instance.Get("Dialog.ReviseNeedInstruction.Body"),
                LocalizationService.Instance.Get("Dialog.ReviseNeedInstruction.Title"),
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var selectedCopy = EditorSelectedText;
        var selStart = EditorSelectionStart;
        var selLen = EditorSelectionLength;

        await RunBusyAsync(LocalizationService.Instance.Get("Status.AiReviseSelectedBusy"), async ct =>
        {
            var effectiveNovel = GetEffectiveNovelContext(SelectedEpisode.Model);
            var req = new EpisodeRevisionRequest
            {
                Novel = effectiveNovel,
                Episode = SelectedEpisode.Model,
                SelectedExcerpt = selectedCopy,
                RevisionInstruction = RevisionInstruction,
                PreviousEpisodes = GetPreviousEpisodesForCurrent()
            };

            var res = await AiService.ReviseEpisodeAsync(req, Settings, ct);
            var body = EpisodeBodyText;
            if (selStart >= 0 && selStart + selLen <= body.Length &&
                string.Equals(body.Substring(selStart, selLen), selectedCopy, StringComparison.Ordinal))
            {
                EpisodeBodyText = body[..selStart] + res.RevisedText + body[(selStart + selLen)..];
            }
            else
            {
                var idx = body.IndexOf(selectedCopy, StringComparison.Ordinal);
                if (idx >= 0)
                {
                    EpisodeBodyText = body[..idx] + res.RevisedText + body[(idx + selectedCopy.Length)..];
                }
                else
                {
                    EpisodeBodyText = body + "\n\n" + res.RevisedText;
                }
            }

            SaveCurrentEpisode(showStatus: false);
            StatusMessage = AppendAiGenerationWarning(LocalizationService.Instance.Format("Status.AiReviseSelectedDone", res.ChangeNotes));
        });
    }

    private async Task ReviseWholeEpisodeAsync()
    {
        if (SelectedEpisode is null) return;
        if (string.IsNullOrWhiteSpace(EpisodeBodyText))
        {
            MessageBox.Show(
                LocalizationService.Instance.Get("Dialog.ReviseEmptyBody.Body"),
                LocalizationService.Instance.Get("Dialog.ReviseNeedInstruction.Title"),
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }
        if (string.IsNullOrWhiteSpace(RevisionInstruction))
        {
            MessageBox.Show(
                LocalizationService.Instance.Get("Dialog.ReviseNeedInstruction.Body"),
                LocalizationService.Instance.Get("Dialog.ReviseNeedInstruction.Title"),
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        await RunBusyAsync(LocalizationService.Instance.Get("Status.AiReviseWholeBusy"), async ct =>
        {
            var effectiveNovel = GetEffectiveNovelContext(SelectedEpisode.Model);
            var req = new EpisodeRevisionRequest
            {
                Novel = effectiveNovel,
                Episode = SelectedEpisode.Model,
                SelectedExcerpt = null,
                RevisionInstruction = RevisionInstruction,
                PreviousEpisodes = GetPreviousEpisodesForCurrent()
            };

            var res = await AiService.ReviseEpisodeAsync(req, Settings, ct);
            if (!string.IsNullOrWhiteSpace(res.Title))
                EpisodeTitle = res.Title;
            EpisodeBodyText = res.RevisedText;
            SaveCurrentEpisode(showStatus: false);
            StatusMessage = AppendAiGenerationWarning(LocalizationService.Instance.Format("Status.AiReviseWholeDone", res.ChangeNotes));
        });
    }

    internal void EnsureConsultationMessagesLoaded()
    {
        if (_consultationSynced) return;
        ConsultationMessages.Clear();
        var history = SelectedNovel is not null
            ? SelectedNovel.Model.ConsultationHistory
            : _standaloneConsultationHistory;
        foreach (var m in history)
        {
            ConsultationMessages.Add(m);
        }
        _consultationSynced = true;
    }

    internal async Task SendConsultationAsync()
    {
        if ((SelectedNovel is null && SelectedEpisode is null) || IsSendingConsultation || IsBusy) return;
        var text = ConsultationInput.Trim();
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        EnsureConsultationMessagesLoaded();
        IsSendingConsultation = true;
        try
        {
            await RunBusyAsync(LocalizationService.Instance.Get("Status.AiConsultBusy"), async ct =>
            {
                var isStandalone = SelectedNovel is null || SelectedEpisode?.Model.IsStandalone == true;
                var effectiveNovel = GetEffectiveNovelContext(SelectedEpisode?.Model);
                var historyTarget = isStandalone
                    ? _standaloneConsultationHistory
                    : SelectedNovel!.Model.ConsultationHistory;

                var userMsg = new ConsultationMessage { Role = "user", Content = text };
                historyTarget.Add(userMsg);
                ConsultationMessages.Add(userMsg);
                ConsultationInput = string.Empty;

                try
                {
                    var allEpisodes = isStandalone
                        ? (SelectedEpisode is not null ? [SelectedEpisode.Model] : new List<NovelEpisode>())
                        : CurrentEpisodes.Select(e => e.Model).ToList();
                    var ownerNovel = isStandalone ? null : SelectedNovel!.Model;
                    foreach (var ep in allEpisodes)
                    {
                        if (string.IsNullOrWhiteSpace(ep.Summary))
                        {
                            Repository.EnsureEpisodeBodyLoaded(ownerNovel, ep);
                        }
                    }
                    if (SelectedEpisode is not null)
                    {
                        Repository.EnsureEpisodeBodyLoaded(GetRealOwnerNovel(SelectedEpisode.Model), SelectedEpisode.Model);
                    }

                    if (isStandalone)
                    {
                        effectiveNovel.ConsultationHistory = _standaloneConsultationHistory;
                    }

                    var req = new ConsultationRequest
                    {
                        Novel = effectiveNovel,
                        CurrentEpisode = SelectedEpisode?.Model,
                        AllEpisodes = allEpisodes,
                        UserMessage = text
                    };

                    var res = await AiService.ConsultStoryAsync(req, Settings, ct);
                    var aiMsg = new ConsultationMessage { Role = "assistant", Content = res.Reply };
                    historyTarget.Add(aiMsg);
                    ConsultationMessages.Add(aiMsg);
                    LastSuggestedOutlineSnippet = res.SuggestedOutlineSnippet?.Trim() ?? string.Empty;

                    if (!isStandalone)
                    {
                        SaveCurrentNovel(showStatus: false);
                    }
                    StatusMessage = AppendAiGenerationWarning(LocalizationService.Instance.Get("Status.AiConsultDone"));
                }
                catch
                {
                    historyTarget.Remove(userMsg);
                    ConsultationMessages.Remove(userMsg);
                    if (string.IsNullOrWhiteSpace(ConsultationInput))
                    {
                        ConsultationInput = text;
                    }
                    throw;
                }
            });
        }
        finally
        {
            IsSendingConsultation = false;
        }
    }

    private void AppendConsultationSnippetToOutline()
    {
        if (SelectedEpisode is null || !HasSuggestedOutlineSnippet) return;
        EpisodeOutlineMemo = string.IsNullOrWhiteSpace(EpisodeOutlineMemo)
            ? LastSuggestedOutlineSnippet
            : $"{EpisodeOutlineMemo.TrimEnd()}\n\n{LastSuggestedOutlineSnippet}";
        ActiveEditorSideTab = "AiWrite";
        SaveCurrentEpisode(showStatus: false);
        StatusMessage = LocalizationService.Instance.Get("Status.AiConsultSnippetAppended");
    }

    private void ClearConsultationHistory()
    {
        if (SelectedNovel is null && !IsSelectedEpisodeStandalone) return;
        var confirm = MessageBox.Show(
            LocalizationService.Instance.Get("Dialog.ClearConsult.Body"),
            LocalizationService.Instance.Get("Dialog.ClearConsult.Title"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        if (SelectedNovel is not null)
        {
            SelectedNovel.Model.ConsultationHistory.Clear();
            SaveCurrentNovel(showStatus: false);
        }
        else
        {
            _standaloneConsultationHistory.Clear();
        }
        ConsultationMessages.Clear();
        LastSuggestedOutlineSnippet = string.Empty;
        StatusMessage = LocalizationService.Instance.Get("Status.AiConsultCleared");
    }

    private async Task AnalyzeAndExtractSettingsAsync()
    {
        if (SelectedEpisode is null) return;
        if (string.IsNullOrWhiteSpace(EpisodeBodyText))
        {
            MessageBox.Show(
                LocalizationService.Instance.Get("Dialog.AnalyzeNeedBody.Body"),
                LocalizationService.Instance.Get("Dialog.AnalyzeNeedBody.Title"),
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        await RunBusyAsync(LocalizationService.Instance.Get("Status.AiAnalyzeBusy"), async ct =>
        {
            var effectiveNovel = GetEffectiveNovelContext(SelectedEpisode.Model);
            var res = await AiService.AnalyzeEpisodeAndExtractSettingsAsync(effectiveNovel, SelectedEpisode.Model, Settings, ct);
            if (!string.IsNullOrWhiteSpace(res.Summary))
                EpisodeSummary = res.Summary;
            if (!string.IsNullOrWhiteSpace(res.KeyEventsAndChanges))
                EpisodeKeyEventsAndChanges = res.KeyEventsAndChanges;

            var added = 0;
            foreach (var c in res.Candidates)
            {
                var dup = SelectedEpisode.Model.ExtractedCandidates.Any(x =>
                    !x.IsDismissed &&
                    x.Kind == c.Kind &&
                    string.Equals(x.Name, c.Name, StringComparison.OrdinalIgnoreCase));
                if (!dup)
                {
                    SelectedEpisode.Model.ExtractedCandidates.Add(c);
                    added++;
                }
            }

            SaveCurrentEpisode(showStatus: false);
            if (SelectedNovel is not null && !SelectedEpisode.Model.IsStandalone)
            {
                SaveCurrentNovelIfDirty();
            }
            UpdatePendingCandidatesCountFast();
            if (IsBibleActive) RefreshPendingCandidates();

            StatusMessage = AppendAiGenerationWarning(SelectedEpisode.Model.IsStandalone
                ? LocalizationService.Instance.Format("Status.AiAnalyzeDoneStandalone", added)
                : LocalizationService.Instance.Format("Status.AiAnalyzeDoneNovel", added));
        });
    }

    private async Task CheckConsistencyAsync(bool allEpisodes)
    {
        if (SelectedNovel is null) return;
        SaveCurrentEpisode(showStatus: false);
        SaveCurrentNovel(showStatus: false);

        if (allEpisodes)
        {
            Repository.EnsureEpisodeBodiesLoaded(SelectedNovel.Model, CurrentEpisodes.Select(e => e.Model));
        }
        else if (SelectedEpisode is not null)
        {
            Repository.EnsureEpisodeBodyLoaded(SelectedNovel.Model, SelectedEpisode.Model);
        }

        var targets = allEpisodes
            ? CurrentEpisodes.Select(e => e.Model).Where(e => !string.IsNullOrWhiteSpace(e.BodyText)).ToList()
            : SelectedEpisode is not null && !string.IsNullOrWhiteSpace(SelectedEpisode.Model.BodyText)
                ? [SelectedEpisode.Model]
                : new List<NovelEpisode>();

        if (targets.Count == 0)
        {
            MessageBox.Show(
                LocalizationService.Instance.Get("Dialog.ConsistencyNoBody.Body"),
                LocalizationService.Instance.Get("Dialog.ConsistencyNoBody.Title"),
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        await RunBusyAsync(LocalizationService.Instance.Format("Status.AiConsistencyBusy", targets.Count), async ct =>
        {
            var res = await AiService.CheckConsistencyAsync(SelectedNovel.Model, targets, Settings, ct);
            ConsistencySummary = res.Summary;
            ConsistencyIssues.Clear();
            foreach (var issue in res.Issues)
            {
                ConsistencyIssues.Add(issue);
            }

            ActiveTab = "Bible";
            ActiveBibleTab = "Consistency";
            StatusMessage = AppendAiGenerationWarning(res.Issues.Count == 0
                ? LocalizationService.Instance.Get("Status.AiConsistencyNone")
                : LocalizationService.Instance.Format("Status.AiConsistencyFound", res.Issues.Count));
        });
    }

    private void JumpToConsistencyIssue(ConsistencyIssue issue)
    {
        var ep = CurrentEpisodes.FirstOrDefault(e => string.Equals(e.Id, issue.EpisodeId, StringComparison.OrdinalIgnoreCase));
        if (ep is not null)
        {
            SelectedEpisode = ep;
        }

        var loc = LocalizationService.Instance;
        RevisionInstruction = loc.Format("Status.AiConsistencyRevisionTemplate", issue.Description, issue.Suggestion) +
                              (string.IsNullOrWhiteSpace(issue.Excerpt) ? string.Empty : loc.Format("Status.AiConsistencyExcerptLine", issue.Excerpt));
        ActiveTab = "Writing";
        ActiveEditorSideTab = "AiWrite";
        StatusMessage = loc.Format("Status.AiConsistencyJumped", issue.EpisodeLabel);
    }

    // --- Illustrations workflow ---

    private async Task ProposeIllustrationsAsync()
    {
        if (SelectedEpisode is null) return;
        if (string.IsNullOrWhiteSpace(EpisodeBodyText))
        {
            MessageBox.Show(
                LocalizationService.Instance.Get("Dialog.ProposeNeedBody.Body"),
                LocalizationService.Instance.Get("Dialog.ProposeNeedBody.Title"),
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        await RunBusyAsync(LocalizationService.Instance.Get("Status.IllProposeBusy"), async ct =>
        {
            var effectiveNovel = GetEffectiveNovelContext(SelectedEpisode.Model);
            var scopedAssets = GetRelevantReferenceAssetsForCurrentNovel();
            var aiEligibleAssets = StoryBibleService.GetAiEligibleReferenceAssets(effectiveNovel, scopedAssets.Select(a => a.Model));
            var proposalRes = await AiService.ProposeIllustrationsAsync(
                effectiveNovel,
                SelectedEpisode.Model,
                aiEligibleAssets,
                Settings,
                ct);

            var nextOrder = SelectedEpisode.Model.Illustrations.Count;
            foreach (var item in proposalRes.Proposals)
            {
                var slot = new IllustrationSlot
                {
                    Order = nextOrder++,
                    Title = string.IsNullOrWhiteSpace(item.Title) ? LocalizationService.Instance.Format("Default.IllustrationTitle", nextOrder) : item.Title.Trim(),
                    PlacementDescription = item.PlacementDescription,
                    Purpose = item.Purpose,
                    Prompt = item.Prompt,
                    Caption = item.Caption,
                    AspectRatio = string.IsNullOrWhiteSpace(item.AspectRatio) ? "16:9" : item.AspectRatio,
                    IsCoverOrFrontispiece = item.IsCoverOrFrontispiece,
                    Status = IllustrationStatus.Proposed
                };

                // Auto-match suggested reference images by name (only from AI-eligible assets)
                foreach (var name in item.SuggestedReferenceAssetNames ?? [])
                {
                    var match = aiEligibleAssets.FirstOrDefault(a =>
                        string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase) ||
                        a.Name.Contains(name, StringComparison.OrdinalIgnoreCase));
                    if (match is not null && !slot.ReferenceAssetIds.Contains(match.Id))
                    {
                        slot.ReferenceAssetIds.Add(match.Id);
                    }
                }

                // Fallback to novel default reference assets if none matched
                if (slot.ReferenceAssetIds.Count == 0 && effectiveNovel.DefaultReferenceAssetIds.Count > 0)
                {
                    slot.ReferenceAssetIds.AddRange(effectiveNovel.DefaultReferenceAssetIds);
                }

                SelectedEpisode.Model.Illustrations.Add(slot);
                CurrentIllustrations.Add(CreateSlotViewModel(slot));

                EpisodeBodyText = NovelExportService.InsertMarkerInBody(
                    EpisodeBodyText,
                    slot.Id,
                    item.InsertAfterLine,
                    slot.IsCoverOrFrontispiece);
            }

            SelectedIllustration = CurrentIllustrations.FirstOrDefault();
            SaveCurrentEpisode(showStatus: false);
            ActiveTab = "Illustrations";
            StatusMessage = AppendAiGenerationWarning(LocalizationService.Instance.Format("Status.IllProposeDone", proposalRes.Proposals.Count));
        });
    }

    private void AddManualIllustrationSlot()
    {
        if (SelectedEpisode is null) return;
        var loc = LocalizationService.Instance;
        var slot = new IllustrationSlot
        {
            Order = SelectedEpisode.Model.Illustrations.Count,
            Title = loc.Format("Default.IllustrationTitle", SelectedEpisode.Model.Illustrations.Count + 1),
            PlacementDescription = loc.Get("Default.IllustrationPlacement"),
            AspectRatio = "16:9",
            Status = IllustrationStatus.Proposed
        };
        if (SelectedNovel is not null && !SelectedEpisode.Model.IsStandalone && SelectedNovel.Model.DefaultReferenceAssetIds.Count > 0)
        {
            slot.ReferenceAssetIds.AddRange(SelectedNovel.Model.DefaultReferenceAssetIds);
        }

        SelectedEpisode.Model.Illustrations.Add(slot);
        var vm = CreateSlotViewModel(slot);
        CurrentIllustrations.Add(vm);
        SelectedIllustration = vm;
        SaveCurrentEpisode(showStatus: false);
        StatusMessage = loc.Format("Status.IllManualAdded", slot.Title);
    }

    private void DeleteSelectedIllustration()
    {
        if (SelectedEpisode is null || SelectedIllustration is null) return;
        var target = SelectedIllustration;
        SelectedEpisode.Model.Illustrations.Remove(target.Model);
        CurrentIllustrations.Remove(target);
        EpisodeBodyText = NovelExportService.RemoveMarkerFromBody(EpisodeBodyText, target.Id);
        SelectedIllustration = CurrentIllustrations.FirstOrDefault();
        SaveCurrentEpisode(showStatus: false);
        StatusMessage = LocalizationService.Instance.Format("Status.IllDeleted", target.Title);
    }

    private void InsertSelectedIllustrationMarker()
    {
        if (SelectedEpisode is null || SelectedIllustration is null) return;
        EpisodeBodyText = NovelExportService.InsertMarkerInBody(
            EpisodeBodyText,
            SelectedIllustration.Id,
            null,
            SelectedIllustration.IsCoverOrFrontispiece);
        SaveCurrentEpisode(showStatus: false);
        StatusMessage = LocalizationService.Instance.Format("Status.IllMarkerInserted", SelectedIllustration.MarkerToken);
    }

    private void ToggleApproveSelectedIllustration()
    {
        if (SelectedIllustration is null) return;
        var loc = LocalizationService.Instance;
        if (SelectedIllustration.IsApproved)
        {
            SelectedIllustration.Model.Status = IllustrationStatus.Proposed;
            SelectedIllustration.Model.ApprovedAt = null;
            StatusMessage = loc.Format("Status.IllUnapproved", SelectedIllustration.Title);
        }
        else
        {
            if (string.IsNullOrWhiteSpace(SelectedIllustration.Prompt))
            {
                MessageBox.Show(loc.Get("Dialog.ApproveNeedPrompt.Body"), loc.Get("Dialog.ApproveNeedPrompt.Title"), MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            SelectedIllustration.Model.Status = IllustrationStatus.Approved;
            SelectedIllustration.Model.ApprovedAt = DateTimeOffset.Now;
            SelectedIllustration.Model.LastError = null;
            StatusMessage = loc.Format("Status.IllApproved", SelectedIllustration.Title);
        }
        SelectedIllustration.RefreshVersions();
        SaveCurrentEpisode(showStatus: false);
        RelayCommand.RaiseCanExecuteChanged();
    }

    private async Task GenerateSelectedIllustrationAsync()
    {
        if (SelectedEpisode is null || SelectedIllustration is null) return;
        SaveCurrentEpisode(showStatus: false);
        await RunBusyAsync(LocalizationService.Instance.Format("Status.IllGeneratingOne", SelectedIllustration.Title), async ct =>
        {
            await GenerateSlotCoreAsync(SelectedIllustration, ct);
        });
    }

    private async Task GenerateAllApprovedIllustrationsAsync()
    {
        if (SelectedEpisode is null) return;
        var loc = LocalizationService.Instance;
        var targets = CurrentIllustrations.Where(s => s.IsApproved).ToList();
        if (targets.Count == 0)
        {
            MessageBox.Show(loc.Get("Dialog.GenerateAllNone.Body"), loc.Get("Dialog.GenerateAllNone.Title"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        SaveCurrentEpisode(showStatus: false);
        await RunBusyAsync(loc.Format("Status.IllGeneratingBatch", targets.Count), async ct =>
        {
            var successCount = 0;
            for (var i = 0; i < targets.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                BusyMessage = loc.Format("Status.IllGeneratingProgress", i + 1, targets.Count, targets[i].Title);
                if (await GenerateSlotCoreAsync(targets[i], ct))
                {
                    successCount++;
                }
            }
            StatusMessage = loc.Format("Status.IllBatchDone", successCount, targets.Count);
        });
    }

    private async Task<bool> GenerateSlotCoreAsync(IllustrationSlotViewModel slotVm, CancellationToken ct)
    {
        if (SelectedEpisode is null) return false;
        slotVm.Model.Status = IllustrationStatus.Generating;
        slotVm.Model.LastError = null;
        slotVm.RefreshVersions();

        var refs = new List<ResolvedReferenceAsset>();
        foreach (var refId in slotVm.Model.ReferenceAssetIds)
        {
            var assetVm = ReferenceAssets.FirstOrDefault(a => a.Id == refId);
            if (assetVm is not null && File.Exists(assetVm.AbsoluteImagePath))
            {
                refs.Add(new ResolvedReferenceAsset { Asset = assetVm.Model, AbsoluteImagePath = assetVm.AbsoluteImagePath });
            }
        }

        var ownerNovel = GetRealOwnerNovel(SelectedEpisode.Model);
        var effectiveNovel = GetEffectiveNovelContext(SelectedEpisode.Model);
        var epDir = Paths.GetEpisodeDirectory(ownerNovel?.FolderName, SelectedEpisode.Model.FolderName);
        var artStyle = !string.IsNullOrWhiteSpace(effectiveNovel.Bible.ArtStyleHint)
            ? effectiveNovel.Bible.ArtStyleHint
            : Settings.DefaultArtStyleHint;

        var req = new IllustrationGenerationRequest
        {
            Slot = slotVm.Model,
            EpisodeFolderAbsolutePath = epDir,
            ArtStyleHint = artStyle,
            ReferenceAssets = refs
        };

        var result = await ImageService.GenerateAsync(req, Settings, ct);
        if (result.Success && !string.IsNullOrWhiteSpace(result.RelativeImagePath))
        {
            slotVm.Model.Versions.Add(new IllustrationVersion
            {
                RelativeImagePath = result.RelativeImagePath,
                PromptUsed = slotVm.Model.Prompt,
                Source = result.SourceLabel,
                CreatedAt = DateTimeOffset.Now
            });
            slotVm.Model.SelectedImageRelativePath = result.RelativeImagePath;
            slotVm.Model.Status = IllustrationStatus.Generated;
            slotVm.Model.LastError = null;
            slotVm.RefreshVersions();
            SaveCurrentEpisode(showStatus: false);
            StatusMessage = result.Message ?? LocalizationService.Instance.Format("Status.IllGenerated", slotVm.Title);
            return true;
        }
        else
        {
            slotVm.Model.Status = IllustrationStatus.Error;
            slotVm.Model.LastError = result.ErrorDetail ?? LocalizationService.Instance.Get("Status.IllGenerateFailed");
            slotVm.RefreshVersions();
            SaveCurrentEpisode(showStatus: false);
            StatusMessage = LocalizationService.Instance.Format("Status.IllGenerateError", slotVm.Title, slotVm.Model.LastError);
            return false;
        }
    }

    private void ReplaceSelectedIllustrationImage()
    {
        if (SelectedEpisode is null || SelectedIllustration is null) return;
        var loc = LocalizationService.Instance;
        var dlg = new OpenFileDialog
        {
            Title = loc.Get("Dialog.SelectReplaceImageTitle"),
            Filter = loc.Get("Common.ImageFileFilter")
        };
        if (dlg.ShowDialog() != true) return;

        var ownerNovel = GetRealOwnerNovel(SelectedEpisode.Model);
        Repository.ImportLocalImageForSlot(ownerNovel, SelectedEpisode.Model, SelectedIllustration.Model, dlg.FileName);
        SelectedIllustration.RefreshVersions();
        SaveCurrentEpisode(showStatus: false);
        StatusMessage = loc.Format("Status.IllReplaced", SelectedIllustration.Title);
    }

    private void SelectIllustrationVersion(IllustrationVersionViewModel versionVm)
    {
        if (SelectedIllustration is null) return;
        SelectedIllustration.Model.SelectedImageRelativePath = versionVm.Model.RelativeImagePath;
        SelectedIllustration.Model.Status = IllustrationStatus.Generated;
        SelectedIllustration.RefreshVersions();
        SaveCurrentEpisode(showStatus: false);
        StatusMessage = LocalizationService.Instance.Format("Status.IllVersionSwitched", SelectedIllustration.Title, versionVm.VersionNumber);
    }

    private void CopyIllustrationImage(IllustrationSlotViewModel? slotVm)
    {
        if (slotVm is null || !slotVm.HasImage || !File.Exists(slotVm.SelectedImageAbsolutePath))
            return;

        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(slotVm.SelectedImageAbsolutePath, UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();
            Clipboard.SetImage(bmp);
            StatusMessage = LocalizationService.Instance.Format("Status.IllCopied", slotVm.Title);
        }
        catch (Exception ex)
        {
            StatusMessage = LocalizationService.Instance.Format("Status.IllCopyFailed", ex.Message);
        }
    }

    private void OpenSelectedIllustrationExternal()
    {
        if (SelectedIllustration is null || !SelectedIllustration.HasImage || !File.Exists(SelectedIllustration.SelectedImageAbsolutePath))
            return;
        Process.Start(new ProcessStartInfo(SelectedIllustration.SelectedImageAbsolutePath) { UseShellExecute = true });
    }

    private void RebuildSelectedSlotReferenceOptions()
    {
        SelectedSlotReferenceOptions.Clear();
        if (SelectedIllustration is null) return;

        var selectedIds = SelectedIllustration.Model.ReferenceAssetIds.ToHashSet(StringComparer.Ordinal);
        foreach (var asset in GetRelevantReferenceAssetsForCurrentNovel())
        {
            SelectedSlotReferenceOptions.Add(new SelectableReferenceAssetViewModel(
                asset,
                selectedIds.Contains(asset.Id),
                (id, isChecked) =>
                {
                    if (SelectedIllustration is null) return;
                    if (isChecked)
                    {
                        if (!SelectedIllustration.Model.ReferenceAssetIds.Contains(id))
                            SelectedIllustration.Model.ReferenceAssetIds.Add(id);
                    }
                    else
                    {
                        SelectedIllustration.Model.ReferenceAssetIds.Remove(id);
                    }
                    SaveCurrentEpisode(showStatus: false);
                }));
        }
    }

    private List<ReferenceAssetViewModel> GetRelevantReferenceAssetsForCurrentNovel()
    {
        var novelId = SelectedNovel?.Id;
        return ReferenceAssets
            .Where(a => string.IsNullOrWhiteSpace(a.NovelId) || string.Equals(a.NovelId, novelId, StringComparison.Ordinal))
            .OrderByDescending(a => string.Equals(a.NovelId, novelId, StringComparison.Ordinal))
            .ThenBy(a => a.Category)
            .ThenBy(a => a.Name)
            .ToList();
    }
}
