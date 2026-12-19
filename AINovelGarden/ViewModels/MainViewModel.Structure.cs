using System.Text.RegularExpressions;
using System.Windows.Input;
using AINovelGarden.Infrastructure;
using AINovelGarden.Models;
using AINovelGarden.Services;

namespace AINovelGarden.ViewModels;

public sealed partial class MainViewModel
{
    public Func<string, string, string?>? ShowRenameDialogHandler { get; set; }

    public ICommand RenameTreeNodeCommand { get; private set; } = null!;
    public ICommand RenumberChaptersCommand { get; private set; } = null!;
    public ICommand RenumberEpisodesInNovelCommand { get; private set; } = null!;
    public ICommand RestoreChaptersByNumberCommand { get; private set; } = null!;
    public ICommand RestoreEpisodesByNumberInNovelCommand { get; private set; } = null!;
    public ICommand RenumberEpisodesInChapterCommand { get; private set; } = null!;
    public ICommand RestoreEpisodesByNumberInChapterCommand { get; private set; } = null!;

    private void InitializeStructureCommands()
    {
        RenameTreeNodeCommand = new RelayCommand(
            p => OpenRenameDialogForNode(p as ExplorerTreeNodeViewModel),
            p => p is ExplorerTreeNodeViewModel { Kind: ExplorerNodeKind.Novel or ExplorerNodeKind.Chapter or ExplorerNodeKind.Episode });

        RenumberChaptersCommand = new RelayCommand(
            p => { if (ResolveNovelFromParam(p) is { } novel) RenumberChapters(novel); },
            p => ResolveNovelFromParam(p) is not null);

        RenumberEpisodesInNovelCommand = new RelayCommand(
            p => { if (ResolveNovelFromParam(p) is { } novel) RenumberEpisodesInNovel(novel); },
            p => ResolveNovelFromParam(p) is not null);

        RestoreChaptersByNumberCommand = new RelayCommand(
            p => { if (ResolveNovelFromParam(p) is { } novel) RestoreChaptersByNumberOrder(novel); },
            p => ResolveNovelFromParam(p) is not null);

        RestoreEpisodesByNumberInNovelCommand = new RelayCommand(
            p => { if (ResolveNovelFromParam(p) is { } novel) RestoreEpisodesByNumberOrderInNovel(novel); },
            p => ResolveNovelFromParam(p) is not null);

        RenumberEpisodesInChapterCommand = new RelayCommand(
            p =>
            {
                if (p is ExplorerTreeNodeViewModel { Novel: not null, Chapter: not null } node)
                {
                    RenumberEpisodesInChapter(node.Novel, node.Chapter.Id);
                }
            },
            p => p is ExplorerTreeNodeViewModel { Novel: not null, Chapter: not null });

        RestoreEpisodesByNumberInChapterCommand = new RelayCommand(
            p =>
            {
                if (p is ExplorerTreeNodeViewModel { Novel: not null, Chapter: not null } node)
                {
                    RestoreEpisodesByNumberOrderInChapter(node.Novel, node.Chapter.Id);
                }
            },
            p => p is ExplorerTreeNodeViewModel { Novel: not null, Chapter: not null });
    }

    // --- Rename Operations (target-isolated, never alters IDs or switches editing story) ---

    private void OpenRenameDialogForNode(ExplorerTreeNodeViewModel? node)
    {
        if (node is null || ShowRenameDialogHandler is null) return;
        if (node.Novel is not null && IsNovelLockedByBatch(node.Novel.Id)) return;
        if (node.Episode is not null && !node.Episode.Model.IsStandalone && IsNovelLockedByBatch(node.Episode.Model.NovelId)) return;

        switch (node.Kind)
        {
            case ExplorerNodeKind.Novel when node.Novel is not null:
                var novelName = ShowRenameDialogHandler(LocalizationService.Instance.Get("Dialog.Rename.NovelTitle"), node.Novel.Model.Title);
                if (novelName is not null)
                {
                    RenameNovel(node.Novel, novelName);
                }
                break;

            case ExplorerNodeKind.Chapter when node.Novel is not null && node.Chapter is not null:
                var chapterName = ShowRenameDialogHandler(LocalizationService.Instance.Get("Dialog.Rename.ChapterTitle"), node.Chapter.Model.Title);
                if (chapterName is not null)
                {
                    RenameChapter(node.Novel, node.Chapter, chapterName);
                }
                break;

            case ExplorerNodeKind.Episode when node.Episode is not null:
                var epName = ShowRenameDialogHandler(LocalizationService.Instance.Get("Dialog.Rename.StoryTitle"), node.Episode.Model.Title);
                if (epName is not null)
                {
                    RenameEpisode(node.Episode, epName);
                }
                break;
        }
    }

    public void RenameNovel(NovelItemViewModel novelVm, string? newTitle)
    {
        var trimmed = newTitle?.Trim() ?? string.Empty;
        if ((novelVm.Model.Title ?? string.Empty) == trimmed) return;

        novelVm.Model.Title = trimmed;
        var episodes = GetOrLoadCachedEpisodes(novelVm.Model);
        Repository.SaveNovel(novelVm.Model, episodes);
        novelVm.NotifyChanged();
        NotifyTreeNodeUpdatedForNovel(novelVm.Model);

        if (SelectedNovel == novelVm)
        {
            _isCurrentNovelDirty = false;
            OnPropertyChanged(nameof(NovelTitle));
            OnPropertyChanged(nameof(EpisodeAssignmentBadgeText));
        }

        StatusMessage = string.IsNullOrEmpty(trimmed)
            ? LocalizationService.Instance.Get("Status.NovelNameCleared")
            : LocalizationService.Instance.Format("Status.NovelRenamed", trimmed);
    }

    public void RenameChapter(NovelItemViewModel novelVm, ChapterItemViewModel chapterVm, string? newTitle)
    {
        var trimmed = newTitle?.Trim() ?? string.Empty;
        if ((chapterVm.Model.Title ?? string.Empty) == trimmed) return;

        chapterVm.Model.Title = trimmed;
        chapterVm.NotifyChanged();

        var episodes = GetOrLoadCachedEpisodes(novelVm.Model);
        Repository.SaveNovel(novelVm.Model, episodes);

        if (SelectedNovel == novelVm)
        {
            _isCurrentNovelDirty = false;
            var currentChVm = CurrentChapters.FirstOrDefault(c => c.Id == chapterVm.Id);
            currentChVm?.NotifyChanged();
            foreach (var epVm in CurrentEpisodes.Where(e => e.ChapterId == chapterVm.Id))
            {
                epVm.NotifyChanged(chapterVm.DisplayTitle);
            }
            RebuildEpisodeChapterChoices();
            OnPropertyChanged(nameof(EpisodeAssignmentBadgeText));
        }

        var chKey = ExplorerTreeNodeViewModel.BuildChapterKey(novelVm.Id, chapterVm.Id);
        if (_treeNodeByKey.TryGetValue(chKey, out var chNode))
        {
            chNode.NotifyDisplayChanged();
        }
        StatusMessage = string.IsNullOrEmpty(trimmed)
            ? LocalizationService.Instance.Format("Status.ChapterNameCleared", chapterVm.ChapterLabel)
            : LocalizationService.Instance.Format("Status.ChapterRenamed", trimmed);
    }

    public void RenameEpisode(EpisodeItemViewModel epVm, string? newTitle)
    {
        var trimmed = newTitle?.Trim() ?? string.Empty;
        if ((epVm.Model.Title ?? string.Empty) == trimmed) return;

        var isCurrent = SelectedEpisode is not null && ReferenceEquals(SelectedEpisode.Model, epVm.Model);
        epVm.Model.Title = trimmed;
        var ownerNovel = GetRealOwnerNovel(epVm.Model);
        Repository.SaveEpisode(ownerNovel, epVm.Model);
        epVm.NotifyChanged();
        NotifyTreeNodeUpdatedForEpisode(epVm.Model);

        if (isCurrent)
        {
            _isCurrentEpisodeDirty = false;
            OnPropertyChanged(nameof(EpisodeTitle));
        }

        StatusMessage = string.IsNullOrEmpty(trimmed)
            ? LocalizationService.Instance.Get("Status.StoryNameCleared")
            : LocalizationService.Instance.Format("Status.StoryRenamed", trimmed);
    }

    // --- Renumber & Restore-by-Number Operations (never alters IDs, body.txt, or illustrations) ---

    public void RenumberChapters(NovelItemViewModel novelVm)
    {
        var novel = novelVm.Model;
        NovelStructureOrder.EnsureChapterNumbersInitialized(novel);
        var ordered = NovelStructureOrder.OrderChapters(novel);
        var changed = false;
        for (var i = 0; i < ordered.Count; i++)
        {
            var ch = ordered[i];
            var newNumber = i + 1;
            if (ch.ChapterNumber != newNumber)
            {
                ch.ChapterNumber = newNumber;
                changed = true;
            }

            // If the chapter title was only an auto-generated bare chapter number (e.g., "第2章", "第一章"),
            // clear it so ChapterLabel ("第N章") stays accurately in sync without duplicating or contradicting the number.
            if (IsBareChapterNumberTitle(ch.Title))
            {
                ch.Title = string.Empty;
                changed = true;
            }
        }

        if (changed)
        {
            var episodes = GetOrLoadCachedEpisodes(novel);
            Repository.SaveNovel(novel, episodes);
            if (SelectedNovel == novelVm)
            {
                _isCurrentNovelDirty = false;
                foreach (var chVm in CurrentChapters) chVm.NotifyChanged();
                RebuildEpisodeChapterChoices();
                OnPropertyChanged(nameof(EpisodeAssignmentBadgeText));
            }
            RebuildExplorerTree();
        }

        StatusMessage = LocalizationService.Instance.Format("Status.ChaptersRenumbered", novelVm.DisplayTitle, ordered.Count);
    }

    private static bool IsBareChapterNumberTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return false;
        return BareChapterNumberRegex().IsMatch(title.Trim());
    }

    [GeneratedRegex(@"^第[0-9０-９一二三四五六七八九十百]+章$")]
    private static partial Regex BareChapterNumberRegex();

    public void RestoreChaptersByNumberOrder(NovelItemViewModel novelVm)
    {
        var novel = novelVm.Model;
        NovelStructureOrder.EnsureChapterNumbersInitialized(novel);
        var currentOrdered = NovelStructureOrder.OrderChapters(novel);
        var restored = currentOrdered
            .Select((ch, idx) => (Chapter: ch, OriginalIndex: idx))
            .OrderBy(x => x.Chapter.EffectiveChapterNumber)
            .ThenBy(x => x.OriginalIndex)
            .Select(x => x.Chapter)
            .ToList();

        ApplyChapterOrder(novelVm, restored);
        StatusMessage = LocalizationService.Instance.Format("Status.ChaptersRestored", novelVm.DisplayTitle);
    }

    public void RenumberEpisodesInNovel(NovelItemViewModel novelVm)
    {
        var novel = novelVm.Model;
        var ordered = NovelStructureOrder.OrderEpisodes(novel, GetOrLoadCachedEpisodes(novel));
        var changedCount = 0;
        for (var i = 0; i < ordered.Count; i++)
        {
            var ep = ordered[i];
            var oldNum = ep.EpisodeNumber;
            var newNum = i + 1;
            var epChanged = false;
            if (oldNum != newNum)
            {
                ep.EpisodeNumber = newNum;
                epChanged = true;
            }
            var oldAutoLabel = LocalizationService.Instance.Format("Common.EpisodeNumberLabel", oldNum);
            if ((string.Equals(ep.Title?.Trim(), $"第{oldNum}話", StringComparison.Ordinal) ||
                 string.Equals(ep.Title?.Trim(), oldAutoLabel, StringComparison.Ordinal)) && oldNum != newNum)
            {
                ep.Title = LocalizationService.Instance.Format("Common.EpisodeNumberLabel", newNum);
                epChanged = true;
            }
            if (epChanged)
            {
                Repository.SaveEpisode(novel, ep);
                changedCount++;
            }
        }

        _episodesByNovelId[novel.Id] = ordered;
        if (changedCount > 0)
        {
            Repository.SaveNovel(novel, ordered);
        }

        SyncSelectedNovelEpisodesAfterOrderOrNumberChange(novelVm);
        RebuildExplorerTree();
        StatusMessage = LocalizationService.Instance.Format("Status.StoriesRenumberedInNovel", novelVm.DisplayTitle, ordered.Count);
    }

    public void RestoreEpisodesByNumberOrderInNovel(NovelItemViewModel novelVm)
    {
        var novel = novelVm.Model;
        var cached = GetOrLoadCachedEpisodes(novel);
        var validChapters = novel.Chapters.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);

        // Group by chapter (and uncategorized) without changing chapter membership or episode numbers
        var groups = cached.GroupBy(ep =>
            !string.IsNullOrWhiteSpace(ep.ChapterId) && validChapters.Contains(ep.ChapterId)
                ? ep.ChapterId
                : string.Empty);

        var changedCount = 0;
        foreach (var group in groups)
        {
            var currentGroupOrder = NovelStructureOrder.OrderEpisodesInGroup(group);
            var restoredGroup = currentGroupOrder
                .Select((ep, idx) => (Episode: ep, OriginalIndex: idx))
                .OrderBy(x => x.Episode.EpisodeNumber)
                .ThenBy(x => x.OriginalIndex)
                .Select(x => x.Episode)
                .ToList();

            changedCount += PersistGroupSortOrders(novel, restoredGroup);
        }

        var orderedAll = NovelStructureOrder.OrderEpisodes(novel, cached);
        _episodesByNovelId[novel.Id] = orderedAll;
        if (changedCount > 0)
        {
            Repository.SaveNovel(novel, orderedAll);
        }

        SyncSelectedNovelEpisodesAfterOrderOrNumberChange(novelVm);
        RebuildExplorerTree();
        StatusMessage = LocalizationService.Instance.Format("Status.StoriesRestoredInNovel", novelVm.DisplayTitle);
    }

    public void RenumberEpisodesInChapter(NovelItemViewModel novelVm, string chapterId)
    {
        var novel = novelVm.Model;
        var cached = GetOrLoadCachedEpisodes(novel);
        var chapterEpisodes = NovelStructureOrder.OrderEpisodesInGroup(
            cached.Where(e => string.Equals(e.ChapterId, chapterId, StringComparison.Ordinal)));

        var changedCount = 0;
        for (var i = 0; i < chapterEpisodes.Count; i++)
        {
            var ep = chapterEpisodes[i];
            var oldNum = ep.EpisodeNumber;
            var newNum = i + 1;
            var epChanged = false;
            if (oldNum != newNum)
            {
                ep.EpisodeNumber = newNum;
                epChanged = true;
            }
            var oldAutoLabel = LocalizationService.Instance.Format("Common.EpisodeNumberLabel", oldNum);
            if ((string.Equals(ep.Title?.Trim(), $"第{oldNum}話", StringComparison.Ordinal) ||
                 string.Equals(ep.Title?.Trim(), oldAutoLabel, StringComparison.Ordinal)) && oldNum != newNum)
            {
                ep.Title = LocalizationService.Instance.Format("Common.EpisodeNumberLabel", newNum);
                epChanged = true;
            }
            if (epChanged)
            {
                Repository.SaveEpisode(novel, ep);
                changedCount++;
            }
        }

        var orderedAll = NovelStructureOrder.OrderEpisodes(novel, cached);
        _episodesByNovelId[novel.Id] = orderedAll;
        if (changedCount > 0)
        {
            Repository.SaveNovel(novel, orderedAll);
        }

        SyncSelectedNovelEpisodesAfterOrderOrNumberChange(novelVm);
        RebuildExplorerTree();
        var chTitle = novel.Chapters.FirstOrDefault(c => c.Id == chapterId)?.DisplayTitle ?? LocalizationService.Instance.Get("Common.Chapter");
        StatusMessage = LocalizationService.Instance.Format("Status.StoriesRenumberedInChapter", chTitle, chapterEpisodes.Count);
    }

    public void RestoreEpisodesByNumberOrderInChapter(NovelItemViewModel novelVm, string chapterId)
    {
        var novel = novelVm.Model;
        var cached = GetOrLoadCachedEpisodes(novel);
        var chapterEpisodes = NovelStructureOrder.OrderEpisodesInGroup(
            cached.Where(e => string.Equals(e.ChapterId, chapterId, StringComparison.Ordinal)));

        var restored = chapterEpisodes
            .Select((ep, idx) => (Episode: ep, OriginalIndex: idx))
            .OrderBy(x => x.Episode.EpisodeNumber)
            .ThenBy(x => x.OriginalIndex)
            .Select(x => x.Episode)
            .ToList();

        var changedCount = PersistGroupSortOrders(novel, restored);
        var orderedAll = NovelStructureOrder.OrderEpisodes(novel, cached);
        _episodesByNovelId[novel.Id] = orderedAll;
        if (changedCount > 0)
        {
            Repository.SaveNovel(novel, orderedAll);
        }

        SyncSelectedNovelEpisodesAfterOrderOrNumberChange(novelVm);
        RebuildExplorerTree();
        var chTitle = novel.Chapters.FirstOrDefault(c => c.Id == chapterId)?.DisplayTitle ?? LocalizationService.Instance.Get("Common.Chapter");
        StatusMessage = LocalizationService.Instance.Format("Status.StoriesRestoredInChapter", chTitle);
    }

    // --- Drag & Drop Reordering (independent from ChapterNumber / EpisodeNumber) ---

    public bool CanDropTreeNode(
        ExplorerTreeNodeViewModel? source,
        ExplorerTreeNodeViewModel? target,
        ExplorerDropPosition position)
    {
        if (source is null || target is null || position == ExplorerDropPosition.None || ReferenceEquals(source, target))
        {
            return false;
        }

        // Prevent drag-reordering chapters or episodes of a novel currently locked by an active batch run
        if (source.Kind != ExplorerNodeKind.Novel)
        {
            if ((source.Novel is not null && IsNovelLockedByBatch(source.Novel.Id)) ||
                (target.Novel is not null && IsNovelLockedByBatch(target.Novel.Id)) ||
                (source.Episode is not null && !source.Episode.Model.IsStandalone && IsNovelLockedByBatch(source.Episode.Model.NovelId)) ||
                (target.Episode is not null && !target.Episode.Model.IsStandalone && IsNovelLockedByBatch(target.Episode.Model.NovelId)))
            {
                return false;
            }
        }

        if (source.Kind == ExplorerNodeKind.Novel)
        {
            return target.Kind == ExplorerNodeKind.Novel &&
                   source.Novel is not null &&
                   target.Novel is not null &&
                   !string.Equals(source.Novel.Id, target.Novel.Id, StringComparison.Ordinal) &&
                   position is ExplorerDropPosition.InsertBefore or ExplorerDropPosition.InsertAfter;
        }

        if (source.Kind == ExplorerNodeKind.Chapter)
        {
            return target.Kind == ExplorerNodeKind.Chapter &&
                   source.Novel is not null &&
                   target.Novel is not null &&
                   string.Equals(source.Novel.Id, target.Novel.Id, StringComparison.Ordinal) &&
                   source.Chapter is not null &&
                   target.Chapter is not null &&
                   !string.Equals(source.Chapter.Id, target.Chapter.Id, StringComparison.Ordinal) &&
                   position is ExplorerDropPosition.InsertBefore or ExplorerDropPosition.InsertAfter;
        }

        if (source.Kind == ExplorerNodeKind.Episode && source.Episode is not null)
        {
            if (target.Kind == ExplorerNodeKind.Episode && target.Episode is not null)
            {
                return !string.Equals(source.Episode.Id, target.Episode.Id, StringComparison.Ordinal) &&
                       position is ExplorerDropPosition.InsertBefore or ExplorerDropPosition.InsertAfter;
            }

            if (target.Kind is ExplorerNodeKind.Chapter or ExplorerNodeKind.UncategorizedGroup or ExplorerNodeKind.StandaloneRoot)
            {
                return position == ExplorerDropPosition.DropInto;
            }
        }

        return false;
    }

    public void DropTreeNode(
        ExplorerTreeNodeViewModel source,
        ExplorerTreeNodeViewModel target,
        ExplorerDropPosition position)
    {
        if (!CanDropTreeNode(source, target, position))
        {
            return;
        }

        if (source.Kind == ExplorerNodeKind.Novel && source.Novel is not null && target.Novel is not null)
        {
            ReorderNovelByDrop(source.Novel.Id, target.Novel.Id, insertAfter: position == ExplorerDropPosition.InsertAfter);
            return;
        }

        if (source.Kind == ExplorerNodeKind.Chapter && source.Novel is not null && source.Chapter is not null && target.Chapter is not null)
        {
            ReorderChapterByDrop(source.Novel, source.Chapter.Id, target.Chapter.Id, insertAfter: position == ExplorerDropPosition.InsertAfter);
            return;
        }

        if (source.Kind == ExplorerNodeKind.Episode && source.Episode is not null)
        {
            if (target.Kind == ExplorerNodeKind.Episode && target.Episode is not null)
            {
                var targetNovelVm = target.Episode.Model.IsStandalone
                    ? null
                    : Novels.FirstOrDefault(n => string.Equals(n.Id, target.Episode.Model.NovelId, StringComparison.Ordinal));
                var targetChapterId = target.Episode.Model.IsStandalone
                    ? string.Empty
                    : (target.Episode.Model.ChapterId ?? string.Empty);

                ReorderOrMoveEpisodeByDrop(
                    source.Episode,
                    targetNovelVm,
                    targetChapterId,
                    anchorEpisodeId: target.Episode.Id,
                    insertAfter: position == ExplorerDropPosition.InsertAfter);
            }
            else if (target.Kind == ExplorerNodeKind.Chapter && target.Novel is not null && target.Chapter is not null)
            {
                ReorderOrMoveEpisodeByDrop(source.Episode, target.Novel, target.Chapter.Id, anchorEpisodeId: null, insertAfter: true);
            }
            else if (target.Kind == ExplorerNodeKind.UncategorizedGroup && target.Novel is not null)
            {
                ReorderOrMoveEpisodeByDrop(source.Episode, target.Novel, string.Empty, anchorEpisodeId: null, insertAfter: true);
            }
            else if (target.Kind == ExplorerNodeKind.StandaloneRoot)
            {
                ReorderOrMoveEpisodeByDrop(source.Episode, targetNovelVm: null, targetChapterId: string.Empty, anchorEpisodeId: null, insertAfter: true);
            }
        }
    }

    public void ReorderNovelByDrop(string sourceNovelId, string targetNovelId, bool insertAfter)
    {
        var sourceVm = Novels.FirstOrDefault(n => string.Equals(n.Id, sourceNovelId, StringComparison.Ordinal));
        var targetVm = Novels.FirstOrDefault(n => string.Equals(n.Id, targetNovelId, StringComparison.Ordinal));
        if (sourceVm is null || targetVm is null || ReferenceEquals(sourceVm, targetVm))
        {
            return;
        }

        var oldIndex = Novels.IndexOf(sourceVm);
        if (oldIndex < 0) return;
        Novels.RemoveAt(oldIndex);

        var targetIndex = Novels.IndexOf(targetVm);
        if (targetIndex < 0)
        {
            Novels.Add(sourceVm);
        }
        else
        {
            Novels.Insert(insertAfter ? targetIndex + 1 : targetIndex, sourceVm);
        }

        SyncTreeStateToSettings();
        PersistAppearanceSettings();
        RebuildExplorerTree();
        StatusMessage = LocalizationService.Instance.Format("Status.NovelReordered", sourceVm.DisplayTitle);
    }

    public void ReorderChapterByDrop(NovelItemViewModel novelVm, string sourceChapterId, string targetChapterId, bool insertAfter)
    {
        var novel = novelVm.Model;
        NovelStructureOrder.EnsureChapterNumbersInitialized(novel);
        var ordered = NovelStructureOrder.OrderChapters(novel);
        var sourceCh = ordered.FirstOrDefault(c => string.Equals(c.Id, sourceChapterId, StringComparison.Ordinal));
        if (sourceCh is null) return;

        ordered.Remove(sourceCh);
        var targetIndex = ordered.FindIndex(c => string.Equals(c.Id, targetChapterId, StringComparison.Ordinal));
        if (targetIndex < 0)
        {
            ordered.Add(sourceCh);
        }
        else
        {
            ordered.Insert(insertAfter ? targetIndex + 1 : targetIndex, sourceCh);
        }

        ApplyChapterOrder(novelVm, ordered);
        StatusMessage = LocalizationService.Instance.Format("Status.ChapterReordered", sourceCh.DisplayTitle);
    }

    public void ReorderOrMoveEpisodeByDrop(
        EpisodeItemViewModel sourceEpVm,
        NovelItemViewModel? targetNovelVm,
        string targetChapterId,
        string? anchorEpisodeId,
        bool insertAfter)
    {
        var episode = sourceEpVm.Model;
        var sourceNovelVm = episode.IsStandalone
            ? null
            : Novels.FirstOrDefault(n => string.Equals(n.Id, episode.NovelId, StringComparison.Ordinal));

        var normalizedTargetChapterId = string.Empty;
        if (targetNovelVm is not null && !string.IsNullOrWhiteSpace(targetChapterId) &&
            targetNovelVm.Model.Chapters.Any(c => string.Equals(c.Id, targetChapterId, StringComparison.Ordinal)))
        {
            normalizedTargetChapterId = targetChapterId;
        }

        var sameNovel = string.Equals(sourceNovelVm?.Id ?? string.Empty, targetNovelVm?.Id ?? string.Empty, StringComparison.Ordinal);
        var sameChapter = string.Equals(episode.ChapterId ?? string.Empty, normalizedTargetChapterId, StringComparison.Ordinal);

        // If crossing novel / chapter / standalone boundary, reuse safe AssignEpisode move first (preserving body.txt & images & EpisodeNumber)
        if (!sameNovel || !sameChapter)
        {
            AssignEpisode(sourceEpVm, targetNovelVm, normalizedTargetChapterId);
        }

        // Now set exact SortOrder within the destination group without altering EpisodeNumber
        var destGroupList = targetNovelVm is null
            ? NovelStructureOrder.OrderEpisodesInGroup(_standaloneEpisodes)
            : NovelStructureOrder.OrderEpisodesInGroup(
                GetOrLoadCachedEpisodes(targetNovelVm.Model)
                    .Where(e => string.Equals(
                        !string.IsNullOrWhiteSpace(e.ChapterId) && targetNovelVm.Model.Chapters.Any(c => c.Id == e.ChapterId)
                            ? e.ChapterId
                            : string.Empty,
                        normalizedTargetChapterId,
                        StringComparison.Ordinal)));

        destGroupList.RemoveAll(e => ReferenceEquals(e, episode) || string.Equals(e.Id, episode.Id, StringComparison.Ordinal));
        if (!string.IsNullOrWhiteSpace(anchorEpisodeId))
        {
            var anchorIndex = destGroupList.FindIndex(e => string.Equals(e.Id, anchorEpisodeId, StringComparison.Ordinal));
            if (anchorIndex >= 0)
            {
                destGroupList.Insert(insertAfter ? anchorIndex + 1 : anchorIndex, episode);
            }
            else
            {
                destGroupList.Add(episode);
            }
        }
        else
        {
            destGroupList.Add(episode);
        }

        PersistGroupSortOrders(targetNovelVm?.Model, destGroupList);

        if (targetNovelVm is null)
        {
            _standaloneEpisodes.Clear();
            _standaloneEpisodes.AddRange(destGroupList);
        }
        else
        {
            var orderedAll = NovelStructureOrder.OrderEpisodes(targetNovelVm.Model, GetOrLoadCachedEpisodes(targetNovelVm.Model));
            _episodesByNovelId[targetNovelVm.Id] = orderedAll;
            Repository.SaveNovel(targetNovelVm.Model, orderedAll);
            SyncSelectedNovelEpisodesAfterOrderOrNumberChange(targetNovelVm);
        }

        RebuildExplorerTree();
        StatusMessage = LocalizationService.Instance.Format("Status.StoryReordered", episode.DisplayTitle);
    }

    private void ApplyChapterOrder(NovelItemViewModel novelVm, List<NovelChapter> orderedChapters)
    {
        var novel = novelVm.Model;
        novel.Chapters.Clear();
        for (var i = 0; i < orderedChapters.Count; i++)
        {
            orderedChapters[i].Order = i;
            novel.Chapters.Add(orderedChapters[i]);
        }

        var orderedEpisodes = NovelStructureOrder.OrderEpisodes(novel, GetOrLoadCachedEpisodes(novel));
        _episodesByNovelId[novel.Id] = orderedEpisodes;
        Repository.SaveNovel(novel, orderedEpisodes);

        if (SelectedNovel == novelVm)
        {
            _isCurrentNovelDirty = false;
            var prevChId = SelectedChapterForManagement?.Id;
            CurrentChapters.Clear();
            foreach (var ch in orderedChapters)
            {
                var chVm = new ChapterItemViewModel(ch);
                chVm.PropertyChanged += (_, _) =>
                {
                    MarkNovelDirty();
                    RebuildEpisodeChapterChoices();
                };
                CurrentChapters.Add(chVm);
            }
            SelectedChapterForManagement = CurrentChapters.FirstOrDefault(c => c.Id == prevChId) ?? CurrentChapters.FirstOrDefault();
            RebuildEpisodeChapterChoices();
            SyncSelectedNovelEpisodesAfterOrderOrNumberChange(novelVm);
        }

        RebuildExplorerTree();
    }

    private int PersistGroupSortOrders(NovelProject? ownerNovel, List<NovelEpisode> orderedGroup)
    {
        var changedCount = 0;
        for (var i = 0; i < orderedGroup.Count; i++)
        {
            if (orderedGroup[i].SortOrder != i)
            {
                orderedGroup[i].SortOrder = i;
                Repository.SaveEpisode(ownerNovel, orderedGroup[i]);
                changedCount++;
            }
        }
        return changedCount;
    }

    private void SyncSelectedNovelEpisodesAfterOrderOrNumberChange(NovelItemViewModel novelVm)
    {
        if (SelectedNovel != novelVm) return;
        RefreshCurrentEpisodesCollectionFromCache();
        foreach (var epVm in CurrentEpisodes)
        {
            epVm.NotifyChanged();
        }
        if (SelectedEpisode is not null && !SelectedEpisode.Model.IsStandalone)
        {
            OnPropertyChanged(nameof(EpisodeNumber));
            OnPropertyChanged(nameof(EpisodeAssignmentBadgeText));
        }
    }
}
