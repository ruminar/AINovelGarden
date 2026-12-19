using AINovelGarden.Models;

namespace AINovelGarden.Services;

public sealed class BatchPlanCommitResult
{
    public List<NovelChapter> CreatedChapters { get; } = [];
    public List<NovelEpisode> CreatedEpisodes { get; } = [];
    public List<NovelEpisode> UpdatedEpisodes { get; } = [];
}

/// <summary>
/// Manages uncommitted batch outline drafts, importing existing unwritten episodes,
/// applying AI proposals without clobbering manual edits, and idempotent commit into
/// normal NovelChapter / NovelEpisode entries.
/// </summary>
public static class BatchPlanService
{
    public static int ImportUnwrittenEpisodesIntoDraft(
        WorkspaceRepository repository,
        NovelProject novel,
        IReadOnlyList<NovelEpisode> existingEpisodes,
        BatchPlanDraft draft)
    {
        var ordered = NovelStructureOrder.OrderEpisodes(novel, existingEpisodes);
        var chapterById = novel.Chapters.ToDictionary(c => c.Id, StringComparer.Ordinal);
        var existingById = new HashSet<string>(
            draft.Items
                .Where(i => !string.IsNullOrWhiteSpace(i.ExistingEpisodeId))
                .Select(i => i.ExistingEpisodeId!),
            StringComparer.Ordinal);

        var added = 0;
        foreach (var ep in ordered)
        {
            if (ep.IsStandalone || repository.HasExistingEpisodeBody(novel, ep))
            {
                continue;
            }

            if (!existingById.Add(ep.Id))
            {
                continue;
            }

            var chapterTitle = !string.IsNullOrWhiteSpace(ep.ChapterId) && chapterById.TryGetValue(ep.ChapterId, out var ch)
                ? ch.DisplayTitle
                : LocalizationService.Instance.Get("Common.Uncategorized");

            draft.Items.Add(new BatchPlanItem
            {
                IsIncluded = true,
                ExistingEpisodeId = ep.Id,
                ExistingChapterId = ep.ChapterId ?? string.Empty,
                ProposedChapterKey = string.Empty,
                ProposedChapterTitle = chapterTitle,
                OrderIndex = draft.Items.Count,
                DisplayEpisodeNumber = ep.EpisodeNumber,
                Title = ep.Title,
                OutlineMemo = ep.OutlineMemo,
                TargetWordCount = ep.TargetWordCount > 0 ? ep.TargetWordCount : draft.DefaultTargetWordCount,
                IsUserEdited = !string.IsNullOrWhiteSpace(ep.OutlineMemo) || !string.IsNullOrWhiteSpace(ep.Title),
                IsCommitted = true
            });
            added++;
        }

        ReindexDraftItems(draft);
        return added;
    }

    /// <summary>
    /// Applies an AI outline proposal to the draft:
    /// - Preserves ALL already-committed/existing episodes in the draft untouched (never silently overwrites hand-entered fields).
    /// - Replaces only uncommitted draft rows with the newly proposed episodes.
    /// - Never modifies NovelProject or Explorer tree until CommitPlan is explicitly called.
    /// </summary>
    public static void ApplyOutlineProposalToDraft(
        NovelProject novel,
        IReadOnlyList<NovelEpisode> existingEpisodes,
        BatchPlanDraft draft,
        BatchOutlineProposalResult proposal,
        WorkspaceRepository? repository = null)
    {
        var preservedCommitted = draft.Items.Where(i => i.IsCommitted || !string.IsNullOrWhiteSpace(i.ExistingEpisodeId)).ToList();
        if (repository is not null && preservedCommitted.Count > 0)
        {
            var epById = existingEpisodes.ToDictionary(e => e.Id, StringComparer.Ordinal);
            foreach (var item in preservedCommitted)
            {
                if (!string.IsNullOrWhiteSpace(item.ExistingEpisodeId) &&
                    epById.TryGetValue(item.ExistingEpisodeId, out var existingEp) &&
                    repository.HasExistingEpisodeBody(novel, existingEp))
                {
                    // Auto-uncheck already-written episodes from earlier batches so they don't trigger noisy skip warnings
                    item.IsIncluded = false;
                }
            }
        }
        draft.Items.Clear();
        draft.Items.AddRange(preservedCommitted);

        var maxExistingEpNum = existingEpisodes.Count > 0 ? existingEpisodes.Max(e => e.EpisodeNumber) : 0;
        var maxPreservedNum = preservedCommitted.Count > 0 ? preservedCommitted.Max(i => i.DisplayEpisodeNumber) : 0;
        var nextNumber = Math.Max(maxExistingEpNum, maxPreservedNum) + 1;

        var targetChapter = !string.IsNullOrWhiteSpace(draft.TargetChapterId)
            ? novel.Chapters.FirstOrDefault(c => string.Equals(c.Id, draft.TargetChapterId, StringComparison.Ordinal))
            : null;

        var singleNewChapterKey = $"newch-{Guid.NewGuid().ToString("N")[..6]}";
        var multiChapterKeyByTitle = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var proposed in proposal.Episodes)
        {
            string? existingChapterId = null;
            var chapterKey = string.Empty;
            var chapterTitle = proposed.ChapterTitle;

            switch (draft.TargetChapterMode)
            {
                case BatchTargetChapterMode.ExistingChapter:
                {
                    var resolvedExisting = targetChapter ?? NovelStructureOrder.OrderChapters(novel).LastOrDefault();
                    if (resolvedExisting is not null)
                    {
                        existingChapterId = resolvedExisting.Id;
                        chapterTitle = resolvedExisting.DisplayTitle;
                    }
                    else
                    {
                        chapterKey = singleNewChapterKey;
                        chapterTitle = LocalizationService.Instance.Format("Common.ChapterNumberLabel", 1);
                    }
                    break;
                }

                case BatchTargetChapterMode.NewChapter:
                    chapterKey = singleNewChapterKey;
                    chapterTitle = !string.IsNullOrWhiteSpace(draft.NewChapterTitle)
                        ? draft.NewChapterTitle.Trim()
                        : (!string.IsNullOrWhiteSpace(proposed.ChapterTitle)
                            ? proposed.ChapterTitle.Trim()
                            : LocalizationService.Instance.Format("Common.ChapterNumberLabel", novel.Chapters.Count + 1));
                    break;

                case BatchTargetChapterMode.Uncategorized:
                    existingChapterId = string.Empty;
                    chapterTitle = LocalizationService.Instance.Get("Common.Uncategorized");
                    break;

                case BatchTargetChapterMode.AutoMultiChapter:
                default:
                    var cleanChTitle = string.IsNullOrWhiteSpace(proposed.ChapterTitle)
                        ? LocalizationService.Instance.Format("Common.ChapterNumberLabel", novel.Chapters.Count + 1)
                        : proposed.ChapterTitle.Trim();
                    // Check if it matches an existing chapter title
                    var matchingExisting = novel.Chapters.FirstOrDefault(c =>
                        string.Equals(c.Title.Trim(), cleanChTitle, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(c.DisplayTitle.Trim(), cleanChTitle, StringComparison.OrdinalIgnoreCase));
                    if (matchingExisting is not null)
                    {
                        existingChapterId = matchingExisting.Id;
                        chapterTitle = matchingExisting.DisplayTitle;
                    }
                    else
                    {
                        if (!multiChapterKeyByTitle.TryGetValue(cleanChTitle, out chapterKey))
                        {
                            chapterKey = $"newch-{Guid.NewGuid().ToString("N")[..6]}";
                            multiChapterKeyByTitle[cleanChTitle] = chapterKey;
                        }
                        chapterTitle = cleanChTitle;
                    }
                    break;
            }

            draft.Items.Add(new BatchPlanItem
            {
                IsIncluded = true,
                ExistingEpisodeId = null,
                ExistingChapterId = existingChapterId,
                ProposedChapterKey = chapterKey,
                ProposedChapterTitle = chapterTitle,
                OrderIndex = draft.Items.Count,
                DisplayEpisodeNumber = nextNumber++,
                Title = proposed.Title.Trim(),
                OutlineMemo = proposed.OutlineMemo.Trim(),
                TargetWordCount = proposed.TargetWordCount > 0 ? proposed.TargetWordCount : draft.DefaultTargetWordCount,
                IsUserEdited = false,
                IsCommitted = false
            });
        }

        ReindexDraftItems(draft);
    }

    /// <summary>
    /// Updates ONLY the specified row in the draft from a single-episode re-proposal,
    /// preserving every other row's manual edits untouched.
    /// </summary>
    public static void ApplySingleReproposalToDraft(
        BatchPlanDraft draft,
        int targetIndex,
        BatchSingleEpisodeReproposalResult result)
    {
        if (targetIndex < 0 || targetIndex >= draft.Items.Count)
        {
            return;
        }

        var target = draft.Items[targetIndex];
        if (!string.IsNullOrWhiteSpace(result.Title))
        {
            target.Title = result.Title.Trim();
        }
        target.OutlineMemo = result.OutlineMemo.Trim();
        if (result.TargetWordCount >= 300)
        {
            target.TargetWordCount = result.TargetWordCount;
        }
        target.IsUserEdited = true;
    }

    public static BatchPlanItem AddManualDraftItem(
        NovelProject novel,
        IReadOnlyList<NovelEpisode> existingEpisodes,
        BatchPlanDraft draft)
    {
        var maxExisting = existingEpisodes.Count > 0 ? existingEpisodes.Max(e => e.EpisodeNumber) : 0;
        var maxDraft = draft.Items.Count > 0 ? draft.Items.Max(i => i.DisplayEpisodeNumber) : 0;
        var nextNum = Math.Max(maxExisting, maxDraft) + 1;

        var targetChapter = !string.IsNullOrWhiteSpace(draft.TargetChapterId)
            ? novel.Chapters.FirstOrDefault(c => string.Equals(c.Id, draft.TargetChapterId, StringComparison.Ordinal))
            : null;
        if (draft.TargetChapterMode == BatchTargetChapterMode.ExistingChapter && targetChapter is null)
        {
            targetChapter = NovelStructureOrder.OrderChapters(novel).LastOrDefault();
        }

        string? existingChapterId = null;
        var proposedChapterKey = string.Empty;
        var proposedChapterTitle = string.Empty;

        if (draft.TargetChapterMode == BatchTargetChapterMode.ExistingChapter && targetChapter is not null)
        {
            existingChapterId = targetChapter.Id;
            proposedChapterTitle = targetChapter.DisplayTitle;
        }
        else if (draft.TargetChapterMode == BatchTargetChapterMode.NewChapter)
        {
            var existingNewKey = draft.Items.LastOrDefault(i => !string.IsNullOrWhiteSpace(i.ProposedChapterKey))?.ProposedChapterKey;
            proposedChapterKey = !string.IsNullOrWhiteSpace(existingNewKey)
                ? existingNewKey
                : $"newch-{Guid.NewGuid().ToString("N")[..6]}";
            proposedChapterTitle = !string.IsNullOrWhiteSpace(draft.NewChapterTitle)
                ? draft.NewChapterTitle.Trim()
                : LocalizationService.Instance.Format("Common.ChapterNumberLabel", novel.Chapters.Count + 1);
        }
        else
        {
            existingChapterId = string.Empty;
            proposedChapterTitle = LocalizationService.Instance.Get("Common.Uncategorized");
        }

        var item = new BatchPlanItem
        {
            IsIncluded = true,
            ExistingEpisodeId = null,
            ExistingChapterId = existingChapterId,
            ProposedChapterKey = proposedChapterKey,
            ProposedChapterTitle = proposedChapterTitle,
            OrderIndex = draft.Items.Count,
            DisplayEpisodeNumber = nextNum,
            Title = LocalizationService.Instance.Format("Common.EpisodeUntitled", nextNum),
            OutlineMemo = string.Empty,
            TargetWordCount = Math.Clamp(draft.DefaultTargetWordCount, 300, 30000),
            IsUserEdited = true,
            IsCommitted = false
        };

        draft.Items.Add(item);
        ReindexDraftItems(draft);
        return item;
    }

    public static void ReindexDraftItems(BatchPlanDraft draft)
    {
        draft.Items.Sort((a, b) => a.OrderIndex.CompareTo(b.OrderIndex));
        for (var i = 0; i < draft.Items.Count; i++)
        {
            draft.Items[i].OrderIndex = i;
        }
    }

    /// <summary>
    /// Syncs edits made to committed unwritten draft rows (Title, OutlineMemo, TargetWordCount)
    /// directly onto the live NovelEpisode models so Pre-Flight and Start always see latest edits.
    /// Never modifies episodes that already have manuscript text.
    /// </summary>
    public static int SyncCommittedUnwrittenEditsToEpisodes(
        WorkspaceRepository repository,
        NovelProject novel,
        IReadOnlyList<NovelEpisode> cachedEpisodes,
        BatchPlanDraft draft)
    {
        var epById = cachedEpisodes.ToDictionary(e => e.Id, StringComparer.Ordinal);
        var updated = 0;

        foreach (var item in draft.Items)
        {
            if (!item.IsCommitted || string.IsNullOrWhiteSpace(item.ExistingEpisodeId))
            {
                continue;
            }

            if (!epById.TryGetValue(item.ExistingEpisodeId, out var ep) ||
                repository.HasExistingEpisodeBody(novel, ep))
            {
                continue;
            }

            var changed = false;
            var cleanTitle = item.Title.Trim();
            if (!string.IsNullOrWhiteSpace(cleanTitle) && ep.Title != cleanTitle)
            {
                ep.Title = cleanTitle;
                changed = true;
            }
            if (ep.OutlineMemo != item.OutlineMemo)
            {
                ep.OutlineMemo = item.OutlineMemo;
                changed = true;
            }
            var clampedWc = Math.Clamp(item.TargetWordCount > 0 ? item.TargetWordCount : draft.DefaultTargetWordCount, 300, 30000);
            if (ep.TargetWordCount != clampedWc)
            {
                ep.TargetWordCount = clampedWc;
                changed = true;
            }

            if (changed)
            {
                repository.SaveEpisode(novel, ep);
                updated++;
            }
        }

        return updated;
    }

    /// <summary>
    /// Idempotently commits uncommitted included draft items as normal chapters and unwritten episodes,
    /// and updates metadata/outlines for already-committed unwritten episodes without ever duplicating
    /// episodes or overwriting existing manuscript bodies.
    /// </summary>
    public static BatchPlanCommitResult CommitPlan(
        WorkspaceRepository repository,
        NovelProject novel,
        List<NovelEpisode> cachedEpisodes,
        BatchPlanDraft draft)
    {
        var result = new BatchPlanCommitResult();
        NovelStructureOrder.EnsureChapterNumbersInitialized(novel);

        var episodesById = cachedEpisodes.ToDictionary(e => e.Id, StringComparer.Ordinal);
        var novelModified = false;

        foreach (var item in draft.Items.OrderBy(i => i.OrderIndex))
        {
            // Already committed / existing episode: NEVER duplicate; update title/outline/target ONLY if still unwritten!
            if (item.IsCommitted && !string.IsNullOrWhiteSpace(item.ExistingEpisodeId))
            {
                if (episodesById.TryGetValue(item.ExistingEpisodeId, out var existingEp) &&
                    !repository.HasExistingEpisodeBody(novel, existingEp))
                {
                    var changed = false;
                    var cleanTitle = item.Title.Trim();
                    if (!string.IsNullOrWhiteSpace(cleanTitle) && existingEp.Title != cleanTitle)
                    {
                        existingEp.Title = cleanTitle;
                        changed = true;
                    }
                    if (existingEp.OutlineMemo != item.OutlineMemo)
                    {
                        existingEp.OutlineMemo = item.OutlineMemo;
                        changed = true;
                    }
                    var clampedWc = Math.Clamp(item.TargetWordCount > 0 ? item.TargetWordCount : draft.DefaultTargetWordCount, 300, 30000);
                    if (existingEp.TargetWordCount != clampedWc)
                    {
                        existingEp.TargetWordCount = clampedWc;
                        changed = true;
                    }
                    if (changed)
                    {
                        repository.SaveEpisode(novel, existingEp);
                        result.UpdatedEpisodes.Add(existingEp);
                    }
                }
                continue;
            }

            // Uncommitted excluded rows are NOT added to the novel tree
            if (!item.IsIncluded)
            {
                continue;
            }

            // Resolve chapter for new episode
            var resolvedChapterId = string.Empty;
            if (!string.IsNullOrWhiteSpace(item.ExistingChapterId) &&
                novel.Chapters.Any(c => string.Equals(c.Id, item.ExistingChapterId, StringComparison.Ordinal)))
            {
                resolvedChapterId = item.ExistingChapterId;
            }
            else if (draft.TargetChapterMode == BatchTargetChapterMode.ExistingChapter && novel.Chapters.Count > 0)
            {
                // Defensive fallback: in ExistingChapter mode, never create an unwanted new chapter
                var targetExisting = !string.IsNullOrWhiteSpace(draft.TargetChapterId)
                    ? novel.Chapters.FirstOrDefault(c => string.Equals(c.Id, draft.TargetChapterId, StringComparison.Ordinal))
                    : null;
                resolvedChapterId = (targetExisting ?? NovelStructureOrder.OrderChapters(novel).Last()).Id;
            }
            else if (!string.IsNullOrWhiteSpace(item.ProposedChapterKey))
            {
                if (draft.CommittedChapterIdsByKey.TryGetValue(item.ProposedChapterKey, out var existingCreatedChId) &&
                    novel.Chapters.Any(c => string.Equals(c.Id, existingCreatedChId, StringComparison.Ordinal)))
                {
                    resolvedChapterId = existingCreatedChId;
                }
                else
                {
                    var nextOrder = novel.Chapters.Count;
                    var nextChNum = novel.Chapters.Count == 0
                        ? 1
                        : novel.Chapters.Max(c => c.EffectiveChapterNumber) + 1;
                    var newChapter = new NovelChapter
                    {
                        Order = nextOrder,
                        ChapterNumber = nextChNum,
                        Title = item.ProposedChapterTitle.Trim()
                    };
                    novel.Chapters.Add(newChapter);
                    draft.CommittedChapterIdsByKey[item.ProposedChapterKey] = newChapter.Id;
                    resolvedChapterId = newChapter.Id;
                    novelModified = true;
                    result.CreatedChapters.Add(newChapter);
                    // Persist novel immediately so chapter exists on disk before episode creation
                    repository.SaveNovel(novel, cachedEpisodes);
                }
            }

            // Compute collision-free next episode number and group sort order
            var nextEpisodeNum = cachedEpisodes.Count == 0 ? 1 : cachedEpisodes.Max(e => e.EpisodeNumber) + 1;
            var groupSiblings = cachedEpisodes
                .Where(e => string.Equals(e.ChapterId ?? string.Empty, resolvedChapterId, StringComparison.Ordinal))
                .ToList();
            var nextSortOrder = groupSiblings.Count == 0
                ? 0
                : groupSiblings.Max(e => e.SortOrder ?? (groupSiblings.Count - 1)) + 1;

            var newEpisode = new NovelEpisode
            {
                NovelId = novel.Id,
                ChapterId = resolvedChapterId,
                EpisodeNumber = nextEpisodeNum,
                SortOrder = nextSortOrder,
                Title = item.Title.Trim(),
                OutlineMemo = item.OutlineMemo,
                BodyText = string.Empty,
                IsBodyLoaded = true,
                CachedWordCount = 0,
                TargetWordCount = Math.Clamp(item.TargetWordCount > 0 ? item.TargetWordCount : draft.DefaultTargetWordCount, 300, 30000),
                Status = EpisodeStatus.Idea
            };

            repository.SaveEpisode(novel, newEpisode);
            cachedEpisodes.Add(newEpisode);
            episodesById[newEpisode.Id] = newEpisode;
            result.CreatedEpisodes.Add(newEpisode);

            // Immediately record commitment on draft & save atomically so crash recovery never duplicates!
            item.ExistingEpisodeId = newEpisode.Id;
            item.ExistingChapterId = resolvedChapterId;
            item.DisplayEpisodeNumber = newEpisode.EpisodeNumber;
            item.IsCommitted = true;
            if (!string.IsNullOrWhiteSpace(resolvedChapterId))
            {
                item.ProposedChapterTitle = novel.Chapters.FirstOrDefault(c => c.Id == resolvedChapterId)?.DisplayTitle ?? item.ProposedChapterTitle;
            }
            repository.SaveBatchPlanDraft(novel, draft);
        }

        if (novelModified || result.CreatedEpisodes.Count > 0 || result.UpdatedEpisodes.Count > 0)
        {
            repository.SaveNovel(novel, cachedEpisodes);
        }

        repository.SaveBatchPlanDraft(novel, draft);
        return result;
    }
}
