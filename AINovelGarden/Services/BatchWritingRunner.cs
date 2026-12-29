using System.Diagnostics;
using System.IO;
using System.Net.Http;
using AINovelGarden.Models;

namespace AINovelGarden.Services;

public sealed class BatchWritingRunner
{
    private const int MaxConsecutivePostCheckConnectionFailures = 2;

    private readonly PortablePathService _paths;
    private readonly WorkspaceRepository _repository;
    private readonly INovelAiService _aiService;
    private readonly IOllamaClient _ollamaClient;

    public BatchWritingRunner(
        PortablePathService paths,
        WorkspaceRepository repository,
        INovelAiService aiService,
        IOllamaClient ollamaClient)
    {
        _paths = paths;
        _repository = repository;
        _aiService = aiService;
        _ollamaClient = ollamaClient;
    }

    public static AppSettings CreateLockedOllamaSettings(AppSettings source) => new()
    {
        UiLanguage = source.UiLanguage,
        TextAiProvider = TextAiProviderKind.Ollama,
        OllamaBaseUrl = string.IsNullOrWhiteSpace(source.OllamaBaseUrl)
            ? AppSettings.DefaultOllamaBaseUrl
            : source.OllamaBaseUrl.Trim(),
        OllamaModel = (source.OllamaModel ?? string.Empty).Trim(),
        OllamaContextLength = source.OllamaContextLength,
        OllamaTemperature = source.OllamaTemperature,
        OllamaTopP = source.OllamaTopP,
        OllamaMaxTokens = source.OllamaMaxTokens,
        OllamaTimeoutSeconds = source.OllamaTimeoutSeconds is > 0
            ? Math.Clamp(source.OllamaTimeoutSeconds.Value, 30, 3600)
            : null,
        DefaultNovelStyle = source.DefaultNovelStyle,
        DefaultArtStyleHint = source.DefaultArtStyleHint,
        DefaultEpisodeWordCount = source.DefaultEpisodeWordCount,
        ComfyUiDispatcherDataDirectory = source.ComfyUiDispatcherDataDirectory,
        ComfyUiRemoteDataRootPath = source.ComfyUiRemoteDataRootPath,
        ComfyUiDefaultDispatchCount = source.ComfyUiDefaultDispatchCount,
        GenerateComfyUiPromptOnIllustrationProposal = source.GenerateComfyUiPromptOnIllustrationProposal
    };

    public async Task<BatchPreFlightReport> ValidatePreFlightAsync(
        NovelProject novel,
        IReadOnlyList<NovelEpisode> allEpisodes,
        IReadOnlyList<string> selectedEpisodeIds,
        AppSettings settings,
        Func<string, bool>? hasUnsavedBodyInEditor = null,
        CancellationToken ct = default)
    {
        var loc = LocalizationService.Instance;
        var locked = CreateLockedOllamaSettings(settings);
        var issues = new List<BatchPreFlightIssue>();
        var eligible = new List<string>();
        var skippedExisting = new List<string>();

        // 1. Validate Ollama configuration (unattended batch strictly requires Ollama)
        string normalizedUrl = locked.OllamaBaseUrl;
        try
        {
            normalizedUrl = OllamaClient.NormalizeBaseUrl(locked.OllamaBaseUrl);
        }
        catch (Exception ex)
        {
            issues.Add(new BatchPreFlightIssue { IsBlocking = true, Message = ex.Message });
        }

        if (string.IsNullOrWhiteSpace(locked.OllamaModel))
        {
            issues.Add(new BatchPreFlightIssue
            {
                IsBlocking = true,
                Message = loc.Get("Batch.PreFlight.OllamaModelMissing")
            });
        }
        else if (!issues.Any(i => i.IsBlocking))
        {
            var conn = await _ollamaClient.TestConnectionAsync(locked, ct);
            if (!conn.Success)
            {
                issues.Add(new BatchPreFlightIssue
                {
                    IsBlocking = true,
                    Message = loc.Format("Batch.PreFlight.OllamaConnectionFailed", conn.Message)
                });
            }
            else if (conn.Models.Count > 0 &&
                     !conn.Models.Any(m => string.Equals(m.Name, locked.OllamaModel, StringComparison.OrdinalIgnoreCase)))
            {
                issues.Add(new BatchPreFlightIssue
                {
                    IsBlocking = true,
                    Message = loc.Format("Batch.PreFlight.OllamaModelNotFound", locked.OllamaModel)
                });
            }
        }

        // 2. Validate selected episodes in canonical NovelStructureOrder
        var selectedSet = new HashSet<string>(selectedEpisodeIds.Where(id => !string.IsNullOrWhiteSpace(id)), StringComparer.Ordinal);
        if (selectedSet.Count == 0)
        {
            issues.Add(new BatchPreFlightIssue
            {
                IsBlocking = true,
                Message = loc.Get("Batch.PreFlight.NoTargetsSelected")
            });
        }

        var ordered = NovelStructureOrder.OrderEpisodes(novel, allEpisodes);
        var foundIds = new HashSet<string>(StringComparer.Ordinal);

        foreach (var ep in ordered)
        {
            if (!selectedSet.Contains(ep.Id))
            {
                continue;
            }

            foundIds.Add(ep.Id);

            if (ep.IsStandalone)
            {
                issues.Add(new BatchPreFlightIssue
                {
                    IsBlocking = true,
                    EpisodeId = ep.Id,
                    Message = loc.Format("Batch.PreFlight.StandaloneNotAllowed", ep.DisplayTitle)
                });
                continue;
            }

            var hasBody = _repository.HasExistingEpisodeBody(novel, ep) ||
                          (hasUnsavedBodyInEditor?.Invoke(ep.Id) == true);
            if (hasBody)
            {
                skippedExisting.Add(ep.Id);
                issues.Add(new BatchPreFlightIssue
                {
                    IsBlocking = false,
                    EpisodeId = ep.Id,
                    Message = loc.Format("Batch.PreFlight.ExistingBodyWillSkip", ep.EpisodeLabel, ep.DisplayTitle)
                });
                continue;
            }

            if (string.IsNullOrWhiteSpace(ep.OutlineMemo))
            {
                issues.Add(new BatchPreFlightIssue
                {
                    IsBlocking = true,
                    EpisodeId = ep.Id,
                    Message = loc.Format("Batch.PreFlight.MissingOutline", ep.EpisodeLabel, ep.DisplayTitle)
                });
                continue;
            }

            if (ep.Illustrations.Count > 0 || !string.IsNullOrWhiteSpace(ep.Summary) || !string.IsNullOrWhiteSpace(ep.KeyEventsAndChanges))
            {
                issues.Add(new BatchPreFlightIssue
                {
                    IsBlocking = false,
                    EpisodeId = ep.Id,
                    Message = loc.Format("Batch.PreFlight.ExistingExtrasPreserved", ep.EpisodeLabel, ep.DisplayTitle)
                });
            }

            eligible.Add(ep.Id);
        }

        foreach (var missingId in selectedSet.Where(id => !foundIds.Contains(id)))
        {
            issues.Add(new BatchPreFlightIssue
            {
                IsBlocking = true,
                EpisodeId = missingId,
                Message = loc.Format("Batch.PreFlight.TargetEpisodeNotFound", missingId)
            });
        }

        if (eligible.Count == 0 && !issues.Any(i => i.IsBlocking))
        {
            issues.Add(new BatchPreFlightIssue
            {
                IsBlocking = true,
                Message = loc.Get("Batch.PreFlight.NoUnwrittenTargets")
            });
        }

        return new BatchPreFlightReport
        {
            NovelId = novel.Id,
            NovelTitle = novel.DisplayTitle,
            OllamaBaseUrl = normalizedUrl,
            OllamaModel = locked.OllamaModel,
            WritingLanguageCode = LocalizationService.Instance.CurrentLanguageCode,
            EligibleEpisodeIds = eligible,
            SkippedExistingBodyEpisodeIds = skippedExisting,
            Issues = issues
        };
    }

    public BatchRunState CreateInitialRunState(
        NovelProject novel,
        IReadOnlyList<NovelEpisode> allEpisodes,
        BatchPreFlightReport preFlight,
        BatchExecutionOptions options)
    {
        var ordered = NovelStructureOrder.OrderEpisodes(novel, allEpisodes);
        var eligibleSet = preFlight.EligibleEpisodeIds.ToHashSet(StringComparer.Ordinal);
        var skippedSet = preFlight.SkippedExistingBodyEpisodeIds.ToHashSet(StringComparer.Ordinal);

        var episodes = new List<BatchEpisodeProgress>();
        var targetOrderSnapshot = new List<string>();
        var orderIdx = 0;

        foreach (var ep in ordered)
        {
            if (eligibleSet.Contains(ep.Id))
            {
                targetOrderSnapshot.Add(ep.Id);
                episodes.Add(new BatchEpisodeProgress
                {
                    EpisodeId = ep.Id,
                    OrderIndex = orderIdx++,
                    EpisodeTitleSnapshot = ep.DisplayTitle,
                    OutlineFingerprint = BatchContextBuilder.ComputeEpisodeOutlineFingerprint(ep),
                    Status = BatchEpisodeStatus.Pending
                });
            }
            else if (skippedSet.Contains(ep.Id))
            {
                episodes.Add(new BatchEpisodeProgress
                {
                    EpisodeId = ep.Id,
                    OrderIndex = orderIdx++,
                    EpisodeTitleSnapshot = ep.DisplayTitle,
                    OutlineFingerprint = BatchContextBuilder.ComputeEpisodeOutlineFingerprint(ep),
                    Status = BatchEpisodeStatus.SkippedExistingBody,
                    FailureReason = LocalizationService.Instance.Get("Batch.Episode.SkippedExistingBodyNote")
                });
            }
        }

        return new BatchRunState
        {
            RunId = $"batch-{Guid.NewGuid().ToString("N")[..10]}",
            NovelId = novel.Id,
            Status = BatchRunStatus.Idle,
            StartedAt = DateTimeOffset.Now,
            UpdatedAt = DateTimeOffset.Now,
            LockedOllamaBaseUrl = preFlight.OllamaBaseUrl,
            LockedOllamaModel = preFlight.OllamaModel,
            LockedLanguageCode = preFlight.WritingLanguageCode,
            Options = options.Clone(),
            TargetOrderSnapshot = targetOrderSnapshot,
            StoryBibleFingerprint = BatchContextBuilder.ComputeStoryBibleFingerprint(novel),
            Episodes = episodes
        };
    }

    /// <summary>
    /// Inspects a saved BatchRunState before resuming, detecting deleted targets,
    /// order changes, externally edited bodies, outline edits, and Story Bible edits.
    /// </summary>
    public BatchResumeInspectionResult InspectResumeState(
        NovelProject novel,
        IReadOnlyList<NovelEpisode> allEpisodes,
        BatchRunState state)
    {
        var loc = LocalizationService.Instance;
        var warnings = new List<string>();
        var blocking = new List<string>();

        if (!string.Equals(state.NovelId, novel.Id, StringComparison.Ordinal))
        {
            blocking.Add(loc.Get("Batch.Resume.NovelMismatch"));
            return new BatchResumeInspectionResult
            {
                CanResume = false,
                BlockingReasons = blocking
            };
        }

        var ordered = NovelStructureOrder.OrderEpisodes(novel, allEpisodes);
        var episodeById = ordered.ToDictionary(e => e.Id, StringComparer.Ordinal);

        // Detect Story Bible changes
        var currentBibleFp = BatchContextBuilder.ComputeStoryBibleFingerprint(novel);
        if (!string.IsNullOrWhiteSpace(state.StoryBibleFingerprint) &&
            !string.Equals(state.StoryBibleFingerprint, currentBibleFp, StringComparison.Ordinal))
        {
            warnings.Add(loc.Get("Batch.Resume.WarnBibleChanged"));
        }

        // Detect order changes among surviving target episodes
        var currentOrderOfTargets = ordered
            .Where(e => state.TargetOrderSnapshot.Contains(e.Id, StringComparer.Ordinal))
            .Select(e => e.Id)
            .ToList();
        var expectedSurvivingOrder = state.TargetOrderSnapshot
            .Where(id => episodeById.ContainsKey(id))
            .ToList();
        if (!currentOrderOfTargets.SequenceEqual(expectedSurvivingOrder, StringComparer.Ordinal))
        {
            warnings.Add(loc.Get("Batch.Resume.WarnOrderChanged"));
        }

        string? nextEpId = null;
        string? nextEpLabel = null;
        var nextStage = BatchStage.None;

        foreach (var epProg in state.Episodes)
        {
            if (epProg.Status is BatchEpisodeStatus.SkippedExistingBody or BatchEpisodeStatus.Excluded)
            {
                continue;
            }

            if (!episodeById.TryGetValue(epProg.EpisodeId, out var ep))
            {
                warnings.Add(loc.Format("Batch.Resume.WarnEpisodeDeleted", epProg.EpisodeTitleSnapshot));
                continue;
            }

            if (epProg.BodySaved)
            {
                // Verify saved body was not externally deleted or modified
                _repository.EnsureEpisodeBodyLoaded(novel, ep);
                var currentBodyHash = BatchContextBuilder.ComputeTextSha256(ep.BodyText);
                if (!string.IsNullOrWhiteSpace(epProg.BodyHashAfterSave) &&
                    !string.Equals(epProg.BodyHashAfterSave, currentBodyHash, StringComparison.Ordinal))
                {
                    warnings.Add(loc.Format("Batch.Resume.WarnBodyModified", ep.EpisodeLabel, ep.DisplayTitle));
                }
            }
            else
            {
                // Pending body: check if outline changed or body was added externally
                var currentOutlineFp = BatchContextBuilder.ComputeEpisodeOutlineFingerprint(ep);
                if (!string.IsNullOrWhiteSpace(epProg.OutlineFingerprint) &&
                    !string.Equals(epProg.OutlineFingerprint, currentOutlineFp, StringComparison.Ordinal))
                {
                    warnings.Add(loc.Format("Batch.Resume.WarnOutlineChanged", ep.EpisodeLabel, ep.DisplayTitle));
                }

                if (_repository.HasExistingEpisodeBody(novel, ep))
                {
                    warnings.Add(loc.Format("Batch.Resume.WarnExternalBodyAdded", ep.EpisodeLabel, ep.DisplayTitle));
                }
            }

            // Identify first remaining stage for Phase 1
            if (nextStage == BatchStage.None)
            {
                if (!epProg.BodySaved)
                {
                    nextEpId = ep.Id;
                    nextEpLabel = $"{ep.EpisodeLabel} {ep.DisplayTitle}";
                    nextStage = BatchStage.DraftingBody;
                }
                else if (!epProg.HandoverSaved)
                {
                    nextEpId = ep.Id;
                    nextEpLabel = $"{ep.EpisodeLabel} {ep.DisplayTitle}";
                    nextStage = BatchStage.ExtractingHandover;
                }
            }
        }

        // If all Phase 1 stages are done, inspect Phase 2 post-checks
        if (nextStage == BatchStage.None)
        {
            foreach (var epProg in state.Episodes)
            {
                if (!epProg.BodySaved || !episodeById.TryGetValue(epProg.EpisodeId, out var ep))
                {
                    continue;
                }

                if (state.Options.RunRedundancyCheck && !epProg.RedundancyCheckDone)
                {
                    nextEpId = ep.Id;
                    nextEpLabel = $"{ep.EpisodeLabel} {ep.DisplayTitle}";
                    nextStage = BatchStage.CheckingRedundancy;
                    break;
                }
                if (state.Options.RunConsistencyCheck && !epProg.ConsistencyCheckDone)
                {
                    nextEpId = ep.Id;
                    nextEpLabel = $"{ep.EpisodeLabel} {ep.DisplayTitle}";
                    nextStage = BatchStage.CheckingConsistency;
                    break;
                }
                if (state.Options.RunIllustrationProposal && !epProg.IllustrationProposalDone)
                {
                    nextEpId = ep.Id;
                    nextEpLabel = $"{ep.EpisodeLabel} {ep.DisplayTitle}";
                    nextStage = BatchStage.ProposingIllustrations;
                    break;
                }
                if (state.Options.DispatchToComfyUi && !epProg.ComfyUiDispatchDone)
                {
                    nextEpId = ep.Id;
                    nextEpLabel = $"{ep.EpisodeLabel} {ep.DisplayTitle}";
                    nextStage = BatchStage.DispatchingComfyUi;
                    break;
                }
            }
        }

        if (nextStage == BatchStage.None)
        {
            blocking.Add(loc.Get("Batch.Resume.NothingRemaining"));
        }

        return new BatchResumeInspectionResult
        {
            CanResume = blocking.Count == 0,
            RequiresUserConfirmation = warnings.Count > 0,
            NextEpisodeId = nextEpId,
            NextEpisodeLabel = nextEpLabel,
            NextStage = nextStage,
            Warnings = warnings,
            BlockingReasons = blocking
        };
    }

    public async Task<BatchRunState> RunAsync(
        NovelProject novel,
        List<NovelEpisode> allEpisodes,
        BatchRunState state,
        AppSettings settingsSnapshot,
        Func<bool> isPauseRequested,
        Action<BatchRunState>? onStateUpdated = null,
        Action<NovelEpisode>? onEpisodeSaved = null,
        Func<string, bool>? hasUnsavedBodyInEditor = null,
        Action<NovelProject, NovelEpisode>? saveEpisodeAction = null,
        Action<NovelProject, BatchRunState>? saveStateAction = null,
        CancellationToken ct = default)
    {
        var loc = LocalizationService.Instance;
        var lockedSettings = CreateLockedOllamaSettings(settingsSnapshot);
        var saveEpisode = saveEpisodeAction ?? ((n, ep) => _repository.SaveEpisode(n, ep));
        var saveState = saveStateAction ?? _repository.SaveBatchRunState;

        state.Status = BatchRunStatus.Running;
        state.LastErrorMessage = null;
        state.LastErrorGuidance = null;
        state.CompletedAt = null;
        AppendSafeLog(state, $"Run started ({state.Episodes.Count(e => e.Status != BatchEpisodeStatus.SkippedExistingBody)} targets, model={lockedSettings.OllamaModel})");
        PersistState(novel, state, saveState, onStateUpdated);

        var episodeById = allEpisodes.ToDictionary(e => e.Id, StringComparer.Ordinal);
        int? effectiveContextTokens = await ResolveEffectiveContextTokensAsync(lockedSettings, ct);

        try
        {
            // === PHASE 1: Serial Body Drafting & Handover Extraction (Story Continuity First) ===
            var phase1Failed = false;
            foreach (var epProg in state.Episodes)
            {
                if (epProg.Status is BatchEpisodeStatus.SkippedExistingBody or BatchEpisodeStatus.Excluded)
                {
                    continue;
                }

                if (ct.IsCancellationRequested)
                {
                    MarkCanceled(novel, state, epProg, saveState, onStateUpdated);
                    return state;
                }

                if (isPauseRequested())
                {
                    MarkPaused(novel, state, saveState, onStateUpdated);
                    return state;
                }

                if (!episodeById.TryGetValue(epProg.EpisodeId, out var episode))
                {
                    epProg.Status = BatchEpisodeStatus.Failed;
                    epProg.FailedStage = BatchStage.DraftingBody;
                    epProg.FailureReason = loc.Format("Batch.PreFlight.TargetEpisodeNotFound", epProg.EpisodeTitleSnapshot);
                    epProg.SuggestedAction = loc.Get("Batch.Guidance.CheckTargetEpisode");
                    state.Status = BatchRunStatus.Failed;
                    state.LastErrorMessage = epProg.FailureReason;
                    state.LastErrorGuidance = epProg.SuggestedAction;
                    PersistState(novel, state, saveState, onStateUpdated);
                    return state;
                }

                // Step 1a: Draft manuscript body (if not already saved in a previous attempt)
                EpisodeDraftResult? freshDraft = null;
                if (!epProg.BodySaved)
                {
                    // Guard right before drafting & saving: NEVER overwrite existing body on disk or in editor!
                    if (_repository.HasExistingEpisodeBody(novel, episode) ||
                        (hasUnsavedBodyInEditor?.Invoke(episode.Id) == true))
                    {
                        epProg.Status = BatchEpisodeStatus.SkippedExistingBody;
                        epProg.FailureReason = loc.Get("Batch.Episode.SkippedExistingBodyNote");
                        AppendSafeLog(state, $"Skipped epId={episode.Id} (existing body detected)");
                        PersistState(novel, state, saveState, onStateUpdated);
                        continue;
                    }

                    state.CurrentEpisodeId = episode.Id;
                    state.CurrentStage = BatchStage.DraftingBody;
                    epProg.Status = BatchEpisodeStatus.InProgress;
                    epProg.FailedStage = BatchStage.None;
                    epProg.FailureReason = null;
                    epProg.SuggestedAction = null;
                    PersistState(novel, state, saveState, onStateUpdated);

                    // Ensure strictly preceding episodes have loaded bodies/summaries for context assembly
                    var ordered = NovelStructureOrder.OrderEpisodes(novel, allEpisodes);
                    var precedingWritten = BatchContextBuilder.GetPrecedingWrittenEpisodes(ordered, episode.Id);
                    foreach (var prev in precedingWritten)
                    {
                        _repository.EnsureEpisodeBodyLoaded(novel, prev);
                    }
                    // Also check on-disk bodies for any unloaded preceding episode
                    var epIndex = ordered.FindIndex(e => string.Equals(e.Id, episode.Id, StringComparison.Ordinal));
                    if (epIndex > 0)
                    {
                        foreach (var prev in ordered.Take(epIndex))
                        {
                            if (!prev.IsBodyLoaded && _repository.HasExistingEpisodeBody(novel, prev))
                            {
                                _repository.EnsureEpisodeBodyLoaded(novel, prev);
                            }
                        }
                    }

                    BatchDraftContextBuildResult builtContext;
                    try
                    {
                        builtContext = BatchContextBuilder.BuildDraftContext(novel, ordered, episode, effectiveContextTokens, lockedSettings.OllamaModel);
                    }
                    catch (OllamaContextOverflowException ovEx)
                    {
                        FailPhase1Episode(
                            novel,
                            state,
                            epProg,
                            BatchStage.DraftingBody,
                            ovEx.Message,
                            loc.Get("Batch.Guidance.IncreaseContextOrTrimBible"),
                            saveState,
                            onStateUpdated);
                        return state;
                    }

                    var chapter = !string.IsNullOrWhiteSpace(episode.ChapterId)
                        ? novel.Chapters.FirstOrDefault(c => string.Equals(c.Id, episode.ChapterId, StringComparison.Ordinal))
                        : null;

                    var draftReq = new EpisodeDraftRequest
                    {
                        Novel = novel,
                        Chapter = chapter,
                        EpisodeNumber = episode.EpisodeNumber,
                        EpisodeTitleHint = episode.Title,
                        OutlineMemo = episode.OutlineMemo,
                        TargetWordCount = episode.TargetWordCount > 0 ? episode.TargetWordCount : 3000,
                        OverrideBibleContext = builtContext.BibleContext,
                        AdditionalPromptGuidance = builtContext.AdditionalGuidance
                    };

                    var draftSw = Stopwatch.StartNew();
                    var draftAttempt = await ExecuteWithFiniteRetryAsync(
                        async token =>
                        {
                            var res = await _aiService.DraftEpisodeAsync(draftReq, lockedSettings, token);
                            ValidateDraftResponse(res, _aiService);
                            return res;
                        },
                        state.Options.MaxRetriesPerStep,
                        epProg,
                        ct);
                    draftSw.Stop();

                    // CRITICAL: If canceled while awaiting, discard response immediately without saving!
                    if (ct.IsCancellationRequested)
                    {
                        MarkCanceled(novel, state, epProg, saveState, onStateUpdated);
                        return state;
                    }

                    if (!draftAttempt.Success || draftAttempt.Value is null)
                    {
                        FailPhase1Episode(
                            novel,
                            state,
                            epProg,
                            BatchStage.DraftingBody,
                            draftAttempt.ErrorMessage ?? loc.Get("Service.AiInvalidStructuredResponse"),
                            draftAttempt.Guidance ?? loc.Get("Batch.Guidance.CheckOllamaAndResume"),
                            saveState,
                            onStateUpdated);
                        phase1Failed = true;
                        break;
                    }

                    freshDraft = draftAttempt.Value;

                    // Re-verify right before saving that no body appeared externally
                    if (_repository.HasExistingEpisodeBody(novel, episode) ||
                        (hasUnsavedBodyInEditor?.Invoke(episode.Id) == true))
                    {
                        epProg.Status = BatchEpisodeStatus.SkippedExistingBody;
                        epProg.FailureReason = loc.Get("Batch.Episode.SkippedExistingBodyNote");
                        AppendSafeLog(state, $"Aborted save for epId={episode.Id} (body modified externally)");
                        PersistState(novel, state, saveState, onStateUpdated);
                        continue;
                    }

                    // Preserve human-confirmed Title, OutlineMemo, TargetWordCount; NEVER mark Completed!
                    if (string.IsNullOrWhiteSpace(episode.Title) && !string.IsNullOrWhiteSpace(freshDraft.Title))
                    {
                        episode.Title = freshDraft.Title.Trim();
                    }
                    episode.BodyText = freshDraft.BodyText.Trim();
                    episode.IsBodyLoaded = true;
                    episode.CachedWordCount = NovelExportService.CountReadableChars(episode.BodyText);
                    if (episode.Status == EpisodeStatus.Idea)
                    {
                        episode.Status = EpisodeStatus.Drafting;
                    }

                    try
                    {
                        saveEpisode(novel, episode);
                        onEpisodeSaved?.Invoke(episode);
                    }
                    catch (Exception saveEx)
                    {
                        // Save failures are NEVER auto-retried; protect existing data and stop immediately!
                        FailPhase1Episode(
                            novel,
                            state,
                            epProg,
                            BatchStage.DraftingBody,
                            loc.Format("Batch.Error.SaveFailed", saveEx.Message),
                            loc.Get("Batch.Guidance.CheckDiskSpaceAndPermissions"),
                            saveState,
                            onStateUpdated);
                        return state;
                    }

                    epProg.BodySaved = true;
                    epProg.BodyHashAfterSave = BatchContextBuilder.ComputeTextSha256(episode.BodyText);
                    epProg.WordCount = episode.CachedWordCount ?? 0;
                    epProg.UpdatedAt = DateTimeOffset.Now;
                    TryRecordStageTiming(
                        lockedSettings.OllamaModel,
                        BatchStage.DraftingBody,
                        draftSw.Elapsed.TotalSeconds,
                        targetWordCount: draftReq.TargetWordCount,
                        actualWordCount: epProg.WordCount);
                    AppendSafeLog(state, $"Body saved epId={episode.Id} ({epProg.WordCount} chars)");
                    PersistState(novel, state, saveState, onStateUpdated);

                    if (isPauseRequested())
                    {
                        MarkPaused(novel, state, saveState, onStateUpdated);
                        return state;
                    }
                }

                // Step 1b: Save handover (Summary + KeyEventsAndChanges + ExtractedCandidates)
                if (!epProg.HandoverSaved)
                {
                    if (ct.IsCancellationRequested)
                    {
                        MarkCanceled(novel, state, epProg, saveState, onStateUpdated);
                        return state;
                    }

                    state.CurrentEpisodeId = episode.Id;
                    state.CurrentStage = BatchStage.ExtractingHandover;
                    epProg.Status = BatchEpisodeStatus.InProgress;
                    PersistState(novel, state, saveState, onStateUpdated);

                    var handoverSw = Stopwatch.StartNew();
                    var summary = freshDraft?.Summary?.Trim() ?? string.Empty;
                    var keyEvents = freshDraft?.KeyEventsAndChanges?.Trim() ?? string.Empty;
                    var candidates = freshDraft?.NewSettingCandidates ?? [];

                    // Reuse draft response whenever complete; call Analyze ONLY if summary or key events are missing!
                    var needsSupplementaryAnalysis = string.IsNullOrWhiteSpace(summary) || string.IsNullOrWhiteSpace(keyEvents);
                    if (needsSupplementaryAnalysis)
                    {
                        _repository.EnsureEpisodeBodyLoaded(novel, episode);
                        var analyzeAttempt = await ExecuteWithFiniteRetryAsync(
                            token => _aiService.AnalyzeEpisodeAndExtractSettingsAsync(novel, episode, lockedSettings, token),
                            state.Options.MaxRetriesPerStep,
                            epProg,
                            ct);

                        if (ct.IsCancellationRequested)
                        {
                            MarkCanceled(novel, state, epProg, saveState, onStateUpdated);
                            return state;
                        }

                        if (!analyzeAttempt.Success || analyzeAttempt.Value is null)
                        {
                            FailPhase1Episode(
                                novel,
                                state,
                                epProg,
                                BatchStage.ExtractingHandover,
                                analyzeAttempt.ErrorMessage ?? loc.Get("Service.AiInvalidStructuredResponse"),
                                analyzeAttempt.Guidance ?? loc.Get("Batch.Guidance.CheckOllamaAndResume"),
                                saveState,
                                onStateUpdated);
                            phase1Failed = true;
                            break;
                        }

                        if (string.IsNullOrWhiteSpace(summary))
                        {
                            summary = analyzeAttempt.Value.Summary?.Trim() ?? string.Empty;
                        }
                        if (string.IsNullOrWhiteSpace(keyEvents))
                        {
                            keyEvents = analyzeAttempt.Value.KeyEventsAndChanges?.Trim() ?? string.Empty;
                        }
                        if (candidates.Count == 0 && analyzeAttempt.Value.Candidates.Count > 0)
                        {
                            candidates = analyzeAttempt.Value.Candidates;
                        }
                    }

                    if (string.IsNullOrWhiteSpace(summary))
                    {
                        FailPhase1Episode(
                            novel,
                            state,
                            epProg,
                            BatchStage.ExtractingHandover,
                            loc.Get("Batch.Error.EmptyHandoverSummary"),
                            loc.Get("Batch.Guidance.CheckOllamaAndResume"),
                            saveState,
                            onStateUpdated);
                        phase1Failed = true;
                        break;
                    }

                    // Preserve any pre-existing manual handover notes; fill empty fields cleanly
                    if (string.IsNullOrWhiteSpace(episode.Summary))
                    {
                        episode.Summary = summary;
                    }
                    if (string.IsNullOrWhiteSpace(episode.KeyEventsAndChanges))
                    {
                        episode.KeyEventsAndChanges = keyEvents;
                    }

                    // Merge candidates WITHOUT auto-adopting and WITHOUT resurrecting previously dismissed candidates!
                    var sourceLabel = $"{episode.EpisodeLabel}『{episode.DisplayTitle}』";
                    foreach (var cand in candidates)
                    {
                        if (string.IsNullOrWhiteSpace(cand.Name))
                        {
                            continue;
                        }

                        var alreadyExists = episode.ExtractedCandidates.Any(x =>
                            x.Kind == cand.Kind &&
                            string.Equals(x.Name.Trim(), cand.Name.Trim(), StringComparison.OrdinalIgnoreCase));
                        if (!alreadyExists)
                        {
                            cand.SourceEpisodeTitle = sourceLabel;
                            cand.IsAdopted = false;
                            cand.IsDismissed = false;
                            episode.ExtractedCandidates.Add(cand);
                        }
                    }

                    try
                    {
                        saveEpisode(novel, episode);
                        onEpisodeSaved?.Invoke(episode);
                    }
                    catch (Exception saveEx)
                    {
                        FailPhase1Episode(
                            novel,
                            state,
                            epProg,
                            BatchStage.ExtractingHandover,
                            loc.Format("Batch.Error.SaveFailed", saveEx.Message),
                            loc.Get("Batch.Guidance.CheckDiskSpaceAndPermissions"),
                            saveState,
                            onStateUpdated);
                        return state;
                    }

                    epProg.HandoverSaved = true;
                    epProg.CandidateCount = episode.ExtractedCandidates.Count(c => !c.IsAdopted && !c.IsDismissed);
                    epProg.Status = HasAnyPostCheckPending(state.Options, epProg)
                        ? BatchEpisodeStatus.InProgress
                        : BatchEpisodeStatus.Completed;
                    epProg.UpdatedAt = DateTimeOffset.Now;
                    handoverSw.Stop();
                    TryRecordStageTiming(
                        lockedSettings.OllamaModel,
                        BatchStage.ExtractingHandover,
                        handoverSw.Elapsed.TotalSeconds,
                        targetWordCount: episode.TargetWordCount,
                        actualWordCount: epProg.WordCount);
                    AppendSafeLog(state, $"Handover saved epId={episode.Id} (candidates={epProg.CandidateCount})");
                    PersistState(novel, state, saveState, onStateUpdated);

                    if (isPauseRequested())
                    {
                        MarkPaused(novel, state, saveState, onStateUpdated);
                        return state;
                    }
                }
            }

            if (phase1Failed)
            {
                return state;
            }

            // === PHASE 2: Optional Post-Checks (Run AFTER all Phase 1 drafts & handovers succeed) ===
            var anyPostChecksEnabled = state.Options.RunRedundancyCheck ||
                                       state.Options.RunConsistencyCheck ||
                                       state.Options.RunIllustrationProposal;

            if (anyPostChecksEnabled)
            {
                var consecutiveConnectionFailures = 0;
                var allRefAssets = state.Options.RunIllustrationProposal
                    ? _repository.LoadReferenceAssets()
                        .Where(a => string.IsNullOrWhiteSpace(a.NovelId) || string.Equals(a.NovelId, novel.Id, StringComparison.Ordinal))
                        .ToList()
                    : new List<ReferenceAsset>();
                var aiEligibleAssets = state.Options.RunIllustrationProposal
                    ? StoryBibleService.GetAiEligibleReferenceAssets(novel, allRefAssets)
                    : new List<ReferenceAsset>();

                var ordered = NovelStructureOrder.OrderEpisodes(novel, allEpisodes);

                foreach (var epProg in state.Episodes)
                {
                    if (!epProg.BodySaved || !episodeById.TryGetValue(epProg.EpisodeId, out var episode))
                    {
                        continue;
                    }

                    if (ct.IsCancellationRequested)
                    {
                        MarkCanceled(novel, state, epProg, saveState, onStateUpdated);
                        return state;
                    }

                    if (isPauseRequested())
                    {
                        MarkPaused(novel, state, saveState, onStateUpdated);
                        return state;
                    }

                    _repository.EnsureEpisodeBodyLoaded(novel, episode);

                    // 2a. Redundancy & Proofreading Check (strictly past <=3 written episodes)
                    if (state.Options.RunRedundancyCheck && !epProg.RedundancyCheckDone)
                    {
                        state.CurrentEpisodeId = episode.Id;
                        state.CurrentStage = BatchStage.CheckingRedundancy;
                        epProg.Status = BatchEpisodeStatus.InProgress;
                        PersistState(novel, state, saveState, onStateUpdated);

                        var recentPrev = BatchContextBuilder.GetPrecedingWrittenEpisodes(ordered, episode.Id, maxCount: 3);
                        foreach (var p in recentPrev)
                        {
                            _repository.EnsureEpisodeBodyLoaded(novel, p);
                        }

                        var snapshotBody = episode.BodyText ?? string.Empty;
                        var redSw = Stopwatch.StartNew();
                        var redAttempt = await ExecuteWithFiniteRetryAsync(
                            token => _aiService.CheckRedundancyAsync(
                                new RedundancyCheckRequest
                                {
                                    Novel = novel,
                                    CurrentEpisode = episode,
                                    RecentPreviousEpisodes = recentPrev
                                },
                                lockedSettings,
                                token),
                            state.Options.MaxRetriesPerStep,
                            epProg,
                            ct);
                        redSw.Stop();

                        if (ct.IsCancellationRequested)
                        {
                            MarkCanceled(novel, state, epProg, saveState, onStateUpdated);
                            return state;
                        }

                        if (redAttempt.Success && redAttempt.Value is not null)
                        {
                            consecutiveConnectionFailures = 0;
                            var comparedInfo = recentPrev.Count > 0
                                ? loc.Format("Writing.Redundancy.ComparedWith", string.Join(" / ", recentPrev.Select(e => e.EpisodeLabel)))
                                : loc.Get("Writing.Redundancy.ComparedCurrentOnly");

                            var suggestionsToPersist = redAttempt.Value.Suggestions.ToList();
                            var effectiveBodyAfterRedundancy = snapshotBody;
                            var autoAppliedCount = 0;
                            var lockedSkippedCount = 0;

                            // Optional: auto-apply safe suggestions while strictly protecting Revision Mode locked paragraphs
                            if (state.Options.AutoApplyRedundancySuggestions && suggestionsToPersist.Count > 0)
                            {
                                state.CurrentStage = BatchStage.ApplyingRedundancyFixes;
                                PersistState(novel, state, saveState, onStateUpdated);

                                var revState = _repository.LoadEpisodeRevisionState(novel, episode);
                                var applyRes = RedundancyAutoApplyService.ApplySafeSuggestions(
                                    snapshotBody,
                                    suggestionsToPersist,
                                    revState);

                                autoAppliedCount = applyRes.AppliedCount;
                                lockedSkippedCount = applyRes.SkippedLockedCount;
                                suggestionsToPersist = applyRes.RemainingSuggestions;

                                if (applyRes.AppliedCount > 0)
                                {
                                    episode.BodyText = applyRes.UpdatedBodyText;
                                    episode.CachedWordCount = NovelExportService.CountReadableChars(episode.BodyText);
                                    effectiveBodyAfterRedundancy = episode.BodyText;
                                    epProg.BodyHashAfterSave = BatchContextBuilder.ComputeTextSha256(episode.BodyText);
                                    epProg.WordCount = episode.CachedWordCount ?? 0;
                                }
                            }

                            episode.LastRedundancyCheck = new PersistedRedundancyCheck
                            {
                                Summary = redAttempt.Value.Summary,
                                ComparedEpisodesInfo = comparedInfo,
                                CheckedBodySnapshot = effectiveBodyAfterRedundancy,
                                Suggestions = suggestionsToPersist,
                                CheckedAt = DateTimeOffset.Now
                            };

                            try
                            {
                                saveEpisode(novel, episode);
                                onEpisodeSaved?.Invoke(episode);
                            }
                            catch (Exception saveEx)
                            {
                                FailPhase1Episode(
                                    novel,
                                    state,
                                    epProg,
                                    BatchStage.CheckingRedundancy,
                                    loc.Format("Batch.Error.SaveFailed", saveEx.Message),
                                    loc.Get("Batch.Guidance.CheckDiskSpaceAndPermissions"),
                                    saveState,
                                    onStateUpdated,
                                    isGlobalError: BatchErrorClassifier.Classify(saveEx) == BatchErrorSeverity.GlobalHalt);
                                return state;
                            }

                            epProg.RedundancyCheckDone = true;
                            epProg.RedundancyCheckFailed = false;
                            epProg.RedundancyError = null;
                            epProg.RedundancySuggestionCount = suggestionsToPersist.Count;
                            epProg.RedundancyAutoAppliedCount = autoAppliedCount;
                            epProg.RedundancyLockedSkippedCount = lockedSkippedCount;
                            TryRecordStageTiming(
                                lockedSettings.OllamaModel,
                                BatchStage.CheckingRedundancy,
                                redSw.Elapsed.TotalSeconds,
                                targetWordCount: episode.TargetWordCount,
                                actualWordCount: epProg.WordCount);
                            AppendSafeLog(state, $"Redundancy check saved epId={episode.Id} (remaining={epProg.RedundancySuggestionCount}, autoApplied={autoAppliedCount}, lockedSkipped={lockedSkippedCount})");
                            PersistState(novel, state, saveState, onStateUpdated);
                        }
                        else
                        {
                            epProg.RedundancyCheckFailed = true;
                            epProg.RedundancyError = redAttempt.ErrorMessage;
                            epProg.FailedStage = BatchStage.CheckingRedundancy;
                            epProg.FailureReason = redAttempt.ErrorMessage;
                            AppendSafeLog(state, $"Redundancy check failed epId={episode.Id}");
                            PersistState(novel, state, saveState, onStateUpdated);

                            if (redAttempt.IsConnectionError && ++consecutiveConnectionFailures >= MaxConsecutivePostCheckConnectionFailures)
                            {
                                StopOnRepeatedConnectionFailure(novel, state, redAttempt.ErrorMessage, saveState, onStateUpdated);
                                return state;
                            }
                        }

                        if (isPauseRequested())
                        {
                            MarkPaused(novel, state, saveState, onStateUpdated);
                            return state;
                        }
                    }

                    // 2b. Story Bible Consistency Check (strictly past episodes only; never episodes after this one!)
                    if (state.Options.RunConsistencyCheck && !epProg.ConsistencyCheckDone)
                    {
                        state.CurrentEpisodeId = episode.Id;
                        state.CurrentStage = BatchStage.CheckingConsistency;
                        epProg.Status = BatchEpisodeStatus.InProgress;
                        PersistState(novel, state, saveState, onStateUpdated);

                        var precedingWritten = BatchContextBuilder.GetPrecedingWrittenEpisodes(ordered, episode.Id);
                        var snapshotBody = episode.BodyText ?? string.Empty;
                        var consSw = Stopwatch.StartNew();
                        var consAttempt = await ExecuteWithFiniteRetryAsync(
                            token => _aiService.CheckConsistencyAsync(
                                novel,
                                [episode],
                                precedingWritten,
                                lockedSettings,
                                token),
                            state.Options.MaxRetriesPerStep,
                            epProg,
                            ct);
                        consSw.Stop();

                        if (ct.IsCancellationRequested)
                        {
                            MarkCanceled(novel, state, epProg, saveState, onStateUpdated);
                            return state;
                        }

                        if (consAttempt.Success && consAttempt.Value is not null)
                        {
                            consecutiveConnectionFailures = 0;
                            // Ensure every returned issue references this episodeId cleanly
                            foreach (var issue in consAttempt.Value.Issues)
                            {
                                if (string.IsNullOrWhiteSpace(issue.EpisodeId))
                                {
                                    issue.EpisodeId = episode.Id;
                                }
                                if (string.IsNullOrWhiteSpace(issue.EpisodeLabel))
                                {
                                    issue.EpisodeLabel = episode.EpisodeLabel;
                                }
                            }

                            episode.LastConsistencyCheck = new PersistedConsistencyCheck
                            {
                                Summary = consAttempt.Value.Summary,
                                CheckedBodySnapshot = snapshotBody,
                                Issues = consAttempt.Value.Issues.ToList(),
                                CheckedAt = DateTimeOffset.Now
                            };

                            try
                            {
                                saveEpisode(novel, episode);
                                onEpisodeSaved?.Invoke(episode);
                            }
                            catch (Exception saveEx)
                            {
                                FailPhase1Episode(
                                    novel,
                                    state,
                                    epProg,
                                    BatchStage.CheckingConsistency,
                                    loc.Format("Batch.Error.SaveFailed", saveEx.Message),
                                    loc.Get("Batch.Guidance.CheckDiskSpaceAndPermissions"),
                                    saveState,
                                    onStateUpdated);
                                return state;
                            }

                            epProg.ConsistencyCheckDone = true;
                            epProg.ConsistencyCheckFailed = false;
                            epProg.ConsistencyError = null;
                            epProg.ConsistencyIssueCount = consAttempt.Value.Issues.Count;
                            TryRecordStageTiming(
                                lockedSettings.OllamaModel,
                                BatchStage.CheckingConsistency,
                                consSw.Elapsed.TotalSeconds,
                                targetWordCount: episode.TargetWordCount,
                                actualWordCount: epProg.WordCount);
                            AppendSafeLog(state, $"Consistency check saved epId={episode.Id} ({epProg.ConsistencyIssueCount} issues)");
                            PersistState(novel, state, saveState, onStateUpdated);
                        }
                        else
                        {
                            epProg.ConsistencyCheckFailed = true;
                            epProg.ConsistencyError = consAttempt.ErrorMessage;
                            epProg.FailedStage = BatchStage.CheckingConsistency;
                            epProg.FailureReason = consAttempt.ErrorMessage;
                            AppendSafeLog(state, $"Consistency check failed epId={episode.Id}");
                            PersistState(novel, state, saveState, onStateUpdated);

                            if (consAttempt.IsConnectionError && ++consecutiveConnectionFailures >= MaxConsecutivePostCheckConnectionFailures)
                            {
                                StopOnRepeatedConnectionFailure(novel, state, consAttempt.ErrorMessage, saveState, onStateUpdated);
                                return state;
                            }
                        }

                        if (isPauseRequested())
                        {
                            MarkPaused(novel, state, saveState, onStateUpdated);
                            return state;
                        }
                    }

                    // 2c. Illustration Proposals (optional ComfyUI prompt generation & optional auto-approval)
                    if (state.Options.RunIllustrationProposal && !epProg.IllustrationProposalDone)
                    {
                        state.CurrentEpisodeId = episode.Id;
                        state.CurrentStage = BatchStage.ProposingIllustrations;
                        epProg.Status = BatchEpisodeStatus.InProgress;
                        PersistState(novel, state, saveState, onStateUpdated);

                        lockedSettings.GenerateComfyUiPromptOnIllustrationProposal = state.Options.GenerateComfyUiPrompt;

                        var illSw = Stopwatch.StartNew();
                        var illAttempt = await ExecuteWithFiniteRetryAsync(
                            token => _aiService.ProposeIllustrationsAsync(
                                novel,
                                episode,
                                aiEligibleAssets,
                                lockedSettings,
                                token),
                            state.Options.MaxRetriesPerStep,
                            epProg,
                            ct);
                        illSw.Stop();

                        if (ct.IsCancellationRequested)
                        {
                            MarkCanceled(novel, state, epProg, saveState, onStateUpdated);
                            return state;
                        }

                        if (illAttempt.Success && illAttempt.Value is not null)
                        {
                            consecutiveConnectionFailures = 0;
                            var addedCount = 0;
                            var nextOrder = episode.Illustrations.Count;

                            foreach (var item in illAttempt.Value.Proposals)
                            {
                                var title = string.IsNullOrWhiteSpace(item.Title)
                                    ? loc.Format("Default.IllustrationTitle", nextOrder + 1)
                                    : item.Title.Trim();

                                // Deduplicate on resume/retry
                                var isDup = episode.Illustrations.Any(existing =>
                                    string.Equals(existing.Title.Trim(), title, StringComparison.OrdinalIgnoreCase) &&
                                    string.Equals(existing.Prompt.Trim(), (item.Prompt ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase));
                                if (isDup)
                                {
                                    continue;
                                }

                                var comfyPrompt = state.Options.GenerateComfyUiPrompt
                                    ? (item.ComfyUiPrompt?.Trim() ?? string.Empty)
                                    : string.Empty;
                                var autoApproveSlot = state.Options.AutoApproveIllustrations &&
                                                      (!string.IsNullOrWhiteSpace(item.Prompt) || !string.IsNullOrWhiteSpace(comfyPrompt));

                                var slot = new IllustrationSlot
                                {
                                    Order = nextOrder++,
                                    Title = title,
                                    PlacementDescription = item.PlacementDescription,
                                    Purpose = item.Purpose,
                                    Prompt = item.Prompt ?? string.Empty,
                                    ComfyUiPrompt = comfyPrompt,
                                    Caption = item.Caption ?? string.Empty,
                                    AspectRatio = string.IsNullOrWhiteSpace(item.AspectRatio) ? "16:9" : item.AspectRatio,
                                    IsCoverOrFrontispiece = item.IsCoverOrFrontispiece,
                                    Status = autoApproveSlot ? IllustrationStatus.Approved : IllustrationStatus.Proposed,
                                    ApprovedAt = autoApproveSlot ? DateTimeOffset.Now : null,
                                    // Defer marker insertion until approved so unapproved proposals keep BodyText offsets exact
                                    IsMarkerInserted = autoApproveSlot,
                                    PendingInsertAfterLine = item.InsertAfterLine
                                };

                                foreach (var refName in item.SuggestedReferenceAssetNames ?? [])
                                {
                                    var match = aiEligibleAssets.FirstOrDefault(a =>
                                        string.Equals(a.Name, refName, StringComparison.OrdinalIgnoreCase) ||
                                        a.Name.Contains(refName, StringComparison.OrdinalIgnoreCase));
                                    if (match is not null && !slot.ReferenceAssetIds.Contains(match.Id))
                                    {
                                        slot.ReferenceAssetIds.Add(match.Id);
                                    }
                                }

                                if (slot.ReferenceAssetIds.Count == 0 && novel.DefaultReferenceAssetIds.Count > 0)
                                {
                                    slot.ReferenceAssetIds.AddRange(novel.DefaultReferenceAssetIds);
                                }

                                episode.Illustrations.Add(slot);
                                if (autoApproveSlot)
                                {
                                    episode.BodyText = NovelExportService.InsertMarkerInBody(
                                        episode.BodyText ?? string.Empty,
                                        slot.Id,
                                        item.InsertAfterLine,
                                        slot.IsCoverOrFrontispiece);
                                }
                                addedCount++;
                            }

                            // Keep LastRedundancyCheck body snapshot synced when auto-approval inserted markers
                            if (state.Options.AutoApproveIllustrations &&
                                addedCount > 0 &&
                                episode.LastRedundancyCheck is not null)
                            {
                                episode.LastRedundancyCheck.CheckedBodySnapshot = episode.BodyText ?? string.Empty;
                                epProg.BodyHashAfterSave = BatchContextBuilder.ComputeTextSha256(episode.BodyText ?? string.Empty);
                            }

                            try
                            {
                                saveEpisode(novel, episode);
                                onEpisodeSaved?.Invoke(episode);
                            }
                            catch (Exception saveEx)
                            {
                                FailPhase1Episode(
                                    novel,
                                    state,
                                    epProg,
                                    BatchStage.ProposingIllustrations,
                                    loc.Format("Batch.Error.SaveFailed", saveEx.Message),
                                    loc.Get("Batch.Guidance.CheckDiskSpaceAndPermissions"),
                                    saveState,
                                    onStateUpdated,
                                    isGlobalError: BatchErrorClassifier.Classify(saveEx) == BatchErrorSeverity.GlobalHalt);
                                return state;
                            }

                            epProg.IllustrationProposalDone = true;
                            epProg.IllustrationProposalFailed = false;
                            epProg.IllustrationError = null;
                            epProg.IllustrationProposalCount = addedCount;
                            TryRecordStageTiming(
                                lockedSettings.OllamaModel,
                                BatchStage.ProposingIllustrations,
                                illSw.Elapsed.TotalSeconds,
                                targetWordCount: episode.TargetWordCount,
                                actualWordCount: epProg.WordCount,
                                includedComfyUiPrompt: state.Options.GenerateComfyUiPrompt);
                            AppendSafeLog(state, $"Illustration proposals saved epId={episode.Id} ({addedCount} slots, autoApproved={state.Options.AutoApproveIllustrations})");
                            PersistState(novel, state, saveState, onStateUpdated);
                        }
                        else
                        {
                            epProg.IllustrationProposalFailed = true;
                            epProg.IllustrationError = illAttempt.ErrorMessage;
                            epProg.FailedStage = BatchStage.ProposingIllustrations;
                            epProg.FailureReason = illAttempt.ErrorMessage;
                            AppendSafeLog(state, $"Illustration proposal failed epId={episode.Id}");
                            PersistState(novel, state, saveState, onStateUpdated);

                            if (illAttempt.IsConnectionError && ++consecutiveConnectionFailures >= MaxConsecutivePostCheckConnectionFailures)
                            {
                                StopOnRepeatedConnectionFailure(novel, state, illAttempt.ErrorMessage, saveState, onStateUpdated);
                                return state;
                            }
                        }

                        if (isPauseRequested())
                        {
                            MarkPaused(novel, state, saveState, onStateUpdated);
                            return state;
                        }
                    }

                    // 2d. Per-episode final stage: ComfyUI (WorkflowDispatcher) dispatch for ALL approved ungenerated slots
                    // (includes both newly proposed/approved slots AND previously approved ungenerated slots; persists per slot to prevent duplicate dispatch on crash/resume!)
                    if (state.Options.DispatchToComfyUi && !epProg.ComfyUiDispatchDone)
                    {
                        state.CurrentEpisodeId = episode.Id;
                        state.CurrentStage = BatchStage.DispatchingComfyUi;
                        epProg.Status = BatchEpisodeStatus.InProgress;
                        epProg.ComfyUiDispatchedSlotIds ??= [];
                        PersistState(novel, state, saveState, onStateUpdated);

                        var dispatchedSet = new HashSet<string>(epProg.ComfyUiDispatchedSlotIds, StringComparer.Ordinal);
                        var eligibleSlots = episode.Illustrations
                            .OrderBy(s => s.Order)
                            .Where(s => s.Status == IllustrationStatus.Approved &&
                                        !s.HasImage &&
                                        !dispatchedSet.Contains(s.Id))
                            .ToList();

                        var comfySw = Stopwatch.StartNew();
                        var dispatchHadError = false;
                        string? lastDispatchError = null;

                        foreach (var slot in eligibleSlots)
                        {
                            if (ct.IsCancellationRequested)
                            {
                                MarkCanceled(novel, state, epProg, saveState, onStateUpdated);
                                return state;
                            }

                            // Backfill missing ComfyUI prompt on previously-approved slots when enabled
                            if (string.IsNullOrWhiteSpace(slot.ComfyUiPrompt) && state.Options.GenerateComfyUiPrompt)
                            {
                                var promptAttempt = await ExecuteWithFiniteRetryAsync(
                                    token => _aiService.GenerateComfyUiPromptAsync(novel, episode, slot, lockedSettings, token),
                                    state.Options.MaxRetriesPerStep,
                                    epProg,
                                    ct);

                                if (ct.IsCancellationRequested)
                                {
                                    MarkCanceled(novel, state, epProg, saveState, onStateUpdated);
                                    return state;
                                }

                                if (promptAttempt.Success && !string.IsNullOrWhiteSpace(promptAttempt.Value))
                                {
                                    slot.ComfyUiPrompt = promptAttempt.Value.Trim();
                                    saveEpisode(novel, episode);
                                    onEpisodeSaved?.Invoke(episode);
                                }
                                else
                                {
                                    dispatchHadError = true;
                                    lastDispatchError = promptAttempt.ErrorMessage ?? loc.Get("ComfyUi.Error.PromptGenerateEmpty");
                                    continue;
                                }
                            }

                            if (string.IsNullOrWhiteSpace(slot.ComfyUiPrompt))
                            {
                                dispatchHadError = true;
                                lastDispatchError = loc.Get("ComfyUi.Error.PromptEmpty");
                                continue;
                            }

                            var dispatchRes = ComfyUiIllustrationService.DispatchSlot(
                                _paths,
                                lockedSettings,
                                novel,
                                episode,
                                slot,
                                state.Options.ComfyUiDispatchCount);

                            if (dispatchRes.Success)
                            {
                                // Persist BOTH episode.json (Status = Queued) AND batch-state.json (ComfyUiDispatchedSlotIds)
                                // immediately after EACH slot so a crash mid-episode never double-dispatches this slot!
                                epProg.ComfyUiDispatchedSlotIds.Add(slot.Id);
                                epProg.ComfyUiDispatchedCount += dispatchRes.DispatchedCount;
                                dispatchedSet.Add(slot.Id);
                                try
                                {
                                    saveEpisode(novel, episode);
                                    onEpisodeSaved?.Invoke(episode);
                                }
                                catch (Exception saveEx)
                                {
                                    FailPhase1Episode(
                                        novel,
                                        state,
                                        epProg,
                                        BatchStage.DispatchingComfyUi,
                                        loc.Format("Batch.Error.SaveFailed", saveEx.Message),
                                        loc.Get("Batch.Guidance.CheckDiskSpaceAndPermissions"),
                                        saveState,
                                        onStateUpdated,
                                        isGlobalError: BatchErrorClassifier.Classify(saveEx) == BatchErrorSeverity.GlobalHalt);
                                    return state;
                                }
                                PersistState(novel, state, saveState, onStateUpdated);
                            }
                            else
                            {
                                dispatchHadError = true;
                                lastDispatchError = dispatchRes.ErrorMessage;
                            }
                        }

                        comfySw.Stop();
                        if (!dispatchHadError)
                        {
                            epProg.ComfyUiDispatchDone = true;
                            epProg.ComfyUiDispatchFailed = false;
                            epProg.ComfyUiDispatchError = null;
                            if (eligibleSlots.Count > 0)
                            {
                                TryRecordStageTiming(
                                    lockedSettings.OllamaModel,
                                    BatchStage.DispatchingComfyUi,
                                    comfySw.Elapsed.TotalSeconds);
                            }
                            AppendSafeLog(state, $"ComfyUI dispatch completed epId={episode.Id} (slots={epProg.ComfyUiDispatchedSlotIds.Count}, instructions={epProg.ComfyUiDispatchedCount})");
                        }
                        else
                        {
                            epProg.ComfyUiDispatchFailed = true;
                            epProg.ComfyUiDispatchError = lastDispatchError;
                            epProg.FailedStage = BatchStage.DispatchingComfyUi;
                            epProg.FailureReason = lastDispatchError;
                            AppendSafeLog(state, $"ComfyUI dispatch partial/failed epId={episode.Id}");
                        }
                        PersistState(novel, state, saveState, onStateUpdated);
                    }

                    // Finalize episode morning status
                    FinalizeEpisodeStatus(epProg);
                    PersistState(novel, state, saveState, onStateUpdated);
                }
            }

            // Finalize batch run status
            var anyPostCheckWarnings = state.Episodes.Any(e =>
                e.RedundancyCheckFailed || e.ConsistencyCheckFailed || e.IllustrationProposalFailed || e.ComfyUiDispatchFailed);
            state.CurrentEpisodeId = null;
            state.CurrentStage = BatchStage.None;
            state.Status = anyPostCheckWarnings ? BatchRunStatus.CompletedWithWarnings : BatchRunStatus.Completed;
            state.CompletedAt = DateTimeOffset.Now;
            AppendSafeLog(state, $"Run finished with status={state.Status}");
            PersistState(novel, state, saveState, onStateUpdated);
            return state;
        }
        catch (OperationCanceledException)
        {
            var currentEp = state.Episodes.FirstOrDefault(e => string.Equals(e.EpisodeId, state.CurrentEpisodeId, StringComparison.Ordinal));
            MarkCanceled(novel, state, currentEp, saveState, onStateUpdated);
            return state;
        }
    }

    private void TryRecordStageTiming(
        string modelName,
        BatchStage stage,
        double durationSeconds,
        int targetWordCount = 0,
        int actualWordCount = 0,
        bool includedComfyUiPrompt = false)
    {
        try
        {
            _repository.AppendBatchTimingSample(new BatchTimingSample
            {
                ModelName = modelName,
                Stage = stage,
                DurationSeconds = durationSeconds,
                TargetWordCount = targetWordCount,
                ActualWordCount = actualWordCount,
                IncludedComfyUiPrompt = includedComfyUiPrompt,
                RecordedAt = DateTimeOffset.Now
            });
        }
        catch
        {
            // Never let timing telemetry disrupt unattended batch writing
        }
    }

    private async Task<int?> ResolveEffectiveContextTokensAsync(AppSettings lockedSettings, CancellationToken ct)
    {
        try
        {
            var info = await _ollamaClient.GetModelContextInfoAsync(lockedSettings, lockedSettings.OllamaModel, ct);
            int? runningCtx = lockedSettings.OllamaContextLength is > 0
                ? null
                : await _ollamaClient.GetRunningModelContextLengthAsync(lockedSettings, lockedSettings.OllamaModel, ct);
            return OllamaClient.ResolveEffectiveContextLength(lockedSettings, info, runningCtx).EffectiveContextLength;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return OllamaClient.ResolveEffectiveContextLength(lockedSettings, null, null).EffectiveContextLength;
        }
    }

    private static void ValidateDraftResponse(EpisodeDraftResult result, INovelAiService aiService)
    {
        var loc = LocalizationService.Instance;
        if (result is null || string.IsNullOrWhiteSpace(result.BodyText))
        {
            throw new InvalidOperationException(loc.Get("Batch.Error.EmptyBodyGenerated"));
        }

        if (aiService is IAiGenerationStatusReporter reporter &&
            string.Equals(reporter.LastDoneReason, "length", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(loc.Get("Batch.Error.TruncatedResponse"));
        }

        if (LooksTruncated(result.BodyText))
        {
            throw new InvalidOperationException(loc.Get("Batch.Error.TruncatedResponse"));
        }
    }

    internal static bool LooksTruncated(string bodyText)
    {
        var trimmed = (bodyText ?? string.Empty).TrimEnd();
        if (string.IsNullOrEmpty(trimmed))
        {
            return true;
        }

        // Clipped mid-illustration marker
        if (trimmed.Contains("{{ILLUSTRATION:", StringComparison.Ordinal))
        {
            var lastOpen = trimmed.LastIndexOf("{{ILLUSTRATION:", StringComparison.Ordinal);
            var lastClose = trimmed.IndexOf("}}", lastOpen, StringComparison.Ordinal);
            if (lastClose < 0)
            {
                return true;
            }
        }

        // Unclosed Japanese dialogue quote at the very end of the final paragraph
        var lastLine = trimmed.Split('\n')[^1].Trim();
        var openCorner = lastLine.Count(c => c == '「');
        var closeCorner = lastLine.Count(c => c == '」');
        if (openCorner > closeCorner)
        {
            return true;
        }

        return false;
    }

    private sealed record RetryAttemptResult<T>(
        bool Success,
        T? Value,
        string? ErrorMessage,
        string? Guidance,
        bool IsConnectionError);

    private static async Task<RetryAttemptResult<T>> ExecuteWithFiniteRetryAsync<T>(
        Func<CancellationToken, Task<T>> operation,
        int maxRetries,
        BatchEpisodeProgress progress,
        CancellationToken ct)
    {
        var loc = LocalizationService.Instance;
        var clampedRetries = Math.Clamp(maxRetries, 0, 3);
        Exception? lastEx = null;

        for (var attempt = 0; attempt <= clampedRetries; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            progress.AttemptCount++;

            try
            {
                var value = await operation(ct);
                return new RetryAttemptResult<T>(true, value, null, null, false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (OllamaContextOverflowException ovEx)
            {
                return new RetryAttemptResult<T>(
                    false,
                    default,
                    ovEx.Message,
                    loc.Get("Batch.Guidance.IncreaseContextOrTrimBible"),
                    false);
            }
            catch (IOException ioEx)
            {
                // Save / filesystem failures are never auto-retried
                return new RetryAttemptResult<T>(
                    false,
                    default,
                    ioEx.Message,
                    loc.Get("Batch.Guidance.CheckDiskSpaceAndPermissions"),
                    false);
            }
            catch (UnauthorizedAccessException authEx)
            {
                return new RetryAttemptResult<T>(
                    false,
                    default,
                    authEx.Message,
                    loc.Get("Batch.Guidance.CheckDiskSpaceAndPermissions"),
                    false);
            }
            catch (Exception ex)
            {
                lastEx = ex;
                var isRetryable = IsTransientRetryableError(ex);
                if (!isRetryable || attempt >= clampedRetries)
                {
                    return new RetryAttemptResult<T>(
                        false,
                        default,
                        ex.Message,
                        IsConnectionLikeException(ex)
                            ? loc.Get("Batch.Guidance.CheckOllamaServerAndResume")
                            : loc.Get("Batch.Guidance.CheckOllamaAndResume"),
                        IsConnectionLikeException(ex));
                }

                // Short bounded backoff before retry
                await Task.Delay(TimeSpan.FromMilliseconds(250 * (attempt + 1)), ct);
            }
        }

        return new RetryAttemptResult<T>(
            false,
            default,
            lastEx?.Message ?? loc.Get("Service.AiInvalidStructuredResponse"),
            loc.Get("Batch.Guidance.CheckOllamaAndResume"),
            lastEx is not null && IsConnectionLikeException(lastEx));
    }

    private static bool IsTransientRetryableError(Exception ex)
    {
        if (ex is HttpRequestException or TimeoutException or TaskCanceledException)
        {
            return true;
        }

        // Structured parse / empty / truncation errors are retryable up to MaxRetriesPerStep
        if (ex is InvalidOperationException)
        {
            var msg = ex.Message;
            // Do not waste retries on deterministic configuration errors (missing model / invalid URL)
            if (msg.Contains("404", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("not found", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("モデルが見つかりません", StringComparison.OrdinalIgnoreCase) ||
                msg.Contains("URL", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            return true;
        }

        return false;
    }

    private static bool IsConnectionLikeException(Exception ex)
    {
        if (ex is HttpRequestException or TimeoutException or TaskCanceledException)
        {
            return true;
        }

        var msg = ex.Message;
        return msg.Contains("接続", StringComparison.OrdinalIgnoreCase) ||
               msg.Contains("connect", StringComparison.OrdinalIgnoreCase) ||
               msg.Contains("timeout", StringComparison.OrdinalIgnoreCase) ||
               msg.Contains("タイムアウト", StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasAnyPostCheckPending(BatchExecutionOptions options, BatchEpisodeProgress epProg) =>
        (options.RunRedundancyCheck && !epProg.RedundancyCheckDone) ||
        (options.RunConsistencyCheck && !epProg.ConsistencyCheckDone) ||
        (options.RunIllustrationProposal && !epProg.IllustrationProposalDone) ||
        (options.DispatchToComfyUi && !epProg.ComfyUiDispatchDone);

    private static void FinalizeEpisodeStatus(BatchEpisodeProgress epProg)
    {
        if (epProg.Status is BatchEpisodeStatus.SkippedExistingBody or BatchEpisodeStatus.Excluded or BatchEpisodeStatus.Failed)
        {
            return;
        }

        var needsReview = epProg.RedundancyCheckFailed ||
                          epProg.ConsistencyCheckFailed ||
                          epProg.IllustrationProposalFailed ||
                          epProg.ComfyUiDispatchFailed ||
                          epProg.RedundancySuggestionCount > 0 ||
                          epProg.ConsistencyIssueCount > 0 ||
                          epProg.IllustrationProposalCount > 0;

        epProg.Status = needsReview ? BatchEpisodeStatus.NeedsReview : BatchEpisodeStatus.Completed;
        epProg.UpdatedAt = DateTimeOffset.Now;
    }

    private static void FailPhase1Episode(
        NovelProject novel,
        BatchRunState state,
        BatchEpisodeProgress epProg,
        BatchStage stage,
        string reason,
        string guidance,
        Action<NovelProject, BatchRunState> saveState,
        Action<BatchRunState>? onStateUpdated,
        bool? isGlobalError = null)
    {
        epProg.Status = BatchEpisodeStatus.Failed;
        epProg.FailedStage = stage;
        epProg.FailureReason = reason;
        epProg.SuggestedAction = guidance;
        epProg.UpdatedAt = DateTimeOffset.Now;

        state.CurrentEpisodeId = epProg.EpisodeId;
        state.CurrentStage = stage;
        state.Status = BatchRunStatus.Failed;
        state.LastErrorMessage = reason;
        state.LastErrorGuidance = guidance;
        state.StoppedByGlobalError = isGlobalError ?? (BatchErrorClassifier.Classify(null, reason) == BatchErrorSeverity.GlobalHalt);
        AppendSafeLog(state, $"Failed epId={epProg.EpisodeId} stage={stage} global={state.StoppedByGlobalError}");
        PersistState(novel, state, saveState, onStateUpdated);
    }

    private static void StopOnRepeatedConnectionFailure(
        NovelProject novel,
        BatchRunState state,
        string? reason,
        Action<NovelProject, BatchRunState> saveState,
        Action<BatchRunState>? onStateUpdated)
    {
        var loc = LocalizationService.Instance;
        state.Status = BatchRunStatus.Failed;
        state.StoppedByGlobalError = true;
        state.LastErrorMessage = reason ?? loc.Get("Batch.Error.RepeatedConnectionFailure");
        state.LastErrorGuidance = loc.Get("Batch.Guidance.CheckOllamaServerAndResume");
        AppendSafeLog(state, "Stopped safely after repeated Ollama connection failures");
        PersistState(novel, state, saveState, onStateUpdated);
    }

    private static void MarkPaused(
        NovelProject novel,
        BatchRunState state,
        Action<NovelProject, BatchRunState> saveState,
        Action<BatchRunState>? onStateUpdated)
    {
        state.Status = BatchRunStatus.Paused;
        state.CurrentStage = BatchStage.None;
        AppendSafeLog(state, "Paused cleanly after saving completed stage");
        PersistState(novel, state, saveState, onStateUpdated);
    }

    private static void MarkCanceled(
        NovelProject novel,
        BatchRunState state,
        BatchEpisodeProgress? currentEp,
        Action<NovelProject, BatchRunState> saveState,
        Action<BatchRunState>? onStateUpdated)
    {
        if (currentEp is not null && currentEp.Status == BatchEpisodeStatus.InProgress)
        {
            currentEp.Status = currentEp.BodySaved ? BatchEpisodeStatus.NeedsReview : BatchEpisodeStatus.Canceled;
            currentEp.UpdatedAt = DateTimeOffset.Now;
        }

        state.Status = BatchRunStatus.Canceled;
        state.CurrentStage = BatchStage.None;
        AppendSafeLog(state, "Canceled by user (saved episodes preserved)");
        PersistState(novel, state, saveState, onStateUpdated);
    }

    private static void PersistState(
        NovelProject novel,
        BatchRunState state,
        Action<NovelProject, BatchRunState> saveState,
        Action<BatchRunState>? onStateUpdated)
    {
        try
        {
            saveState(novel, state);
        }
        catch
        {
            // Avoid masking the original error if disk became unwritable
        }
        onStateUpdated?.Invoke(state);
    }

    private static void AppendSafeLog(BatchRunState state, string message)
    {
        // Strictly operational metadata only — NEVER log manuscript prose or secrets!
        state.SafeLogEntries.Add($"[{DateTimeOffset.Now:HH:mm:ss}] {message}");
        if (state.SafeLogEntries.Count > 200)
        {
            state.SafeLogEntries.RemoveRange(0, state.SafeLogEntries.Count - 200);
        }
    }
}
