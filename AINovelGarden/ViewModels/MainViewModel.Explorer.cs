using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using AINovelGarden.Infrastructure;
using AINovelGarden.Models;
using AINovelGarden.Services;

namespace AINovelGarden.ViewModels;

public sealed partial class MainViewModel
{
    private readonly Dictionary<string, List<NovelEpisode>> _episodesByNovelId = new(StringComparer.Ordinal);
    private readonly List<NovelEpisode> _standaloneEpisodes = [];
    private readonly Dictionary<string, ExplorerTreeNodeViewModel> _treeNodeByKey = new(StringComparer.Ordinal);
    private readonly HashSet<string> _expandedNodeKeys = new(StringComparer.Ordinal);
    private readonly HashSet<string> _hiddenNovelIds = new(StringComparer.Ordinal);
    private readonly List<ConsultationMessage> _standaloneConsultationHistory = [];

    private bool _suppressTreeEvents;
    private string? _suppressActivateOnCollapseNodeKey;
    private NovelEpisode? _pendingEpisodeToSelectOnNovelSwitch;
    private ExplorerTreeNodeViewModel? _selectedTreeNode;
    private ExplorerTreeNodeViewModel? _editingCurrentTreeNode;

    public ObservableCollection<ExplorerTreeNodeViewModel> ExplorerTreeRoots { get; } = [];
    public ObservableCollection<ChapterChoiceOption> EpisodeChapterChoices { get; } = [];

    // Dialog hooks supplied by MainWindow (null-safe for headless unit tests)
    public Func<IReadOnlyList<NovelVisibilityItemViewModel>, bool>? ShowNovelVisibilityDialogHandler { get; set; }
    public Func<EpisodeItemViewModel, NovelItemViewModel?, (bool Confirmed, NovelItemViewModel? TargetNovel, string? TargetChapterId)>? ShowEpisodeAssignmentDialogHandler { get; set; }
    public Action<NovelItemViewModel>? OpenNovelInNewWindowHandler { get; set; }

    // Tree & assignment commands
    public ICommand OpenNovelVisibilityManagerCommand { get; private set; } = null!;
    public ICommand OpenNovelInNewWindowCommand { get; private set; } = null!;
    public ICommand HideNovelFromTreeCommand { get; private set; } = null!;
    public ICommand AssignEpisodeCommand { get; private set; } = null!;
    public ICommand UnassignEpisodeChapterCommand { get; private set; } = null!;
    public ICommand UnassignEpisodeNovelCommand { get; private set; } = null!;
    public ICommand NewStandaloneEpisodeCommand { get; private set; } = null!;
    public ICommand AddEpisodeToNodeCommand { get; private set; } = null!;
    public ICommand AddChapterToNovelNodeCommand { get; private set; } = null!;
    public ICommand DeleteChapterNodeCommand { get; private set; } = null!;
    public ICommand OpenStandaloneFolderCommand { get; private set; } = null!;
    public ICommand OpenTreeNodeFolderCommand { get; private set; } = null!;
    public ICommand OpenNovelBibleNodeCommand { get; private set; } = null!;
    public ICommand DuplicateNovelNodeCommand { get; private set; } = null!;
    public ICommand DeleteNovelNodeCommand { get; private set; } = null!;
    public ICommand DuplicateEpisodeNodeCommand { get; private set; } = null!;
    public ICommand DeleteEpisodeNodeCommand { get; private set; } = null!;

    /// <summary>
    /// Optional test hook invoked during pre-duplication save to verify fail-closed behavior.
    /// </summary>
    internal Action? SaveBeforeDuplicateTestHook { get; set; }

    public ExplorerTreeNodeViewModel? SelectedTreeNode
    {
        get => _selectedTreeNode;
        set
        {
            if (_selectedTreeNode == value) return;
            _selectedTreeNode = value;
            OnPropertyChanged();
            if (!_suppressTreeEvents && value is not null)
            {
                if (string.Equals(_suppressActivateOnCollapseNodeKey, value.Key, StringComparison.Ordinal))
                {
                    // Ignore WPF's automatic collapse-induced parent selection so collapsing an active novel/chapter
                    // stays collapsed without immediately re-expanding or switching the active story.
                    _suppressActivateOnCollapseNodeKey = null;
                }
                else
                {
                    _suppressActivateOnCollapseNodeKey = null;
                    ActivateTreeNode(value);
                }
            }
        }
    }

    public bool IsSelectedEpisodeStandalone => SelectedEpisode?.Model.IsStandalone == true;
    public bool CanChangeEpisodeChapter => SelectedEpisode is not null && !IsSelectedEpisodeStandalone;
    public bool CanExportFullNovel => SelectedNovel is not null && !IsSelectedEpisodeStandalone;
    public int HiddenNovelsCount => _hiddenNovelIds.Count(id => Novels.Any(n => n.Id == id));
    public string VisibilityButtonTooltip => HiddenNovelsCount > 0
        ? LocalizationService.Instance.Format("Main.Explorer.VisibilityTooltipHidden", HiddenNovelsCount)
        : LocalizationService.Instance.Get("Main.Explorer.VisibilityTooltipDefault");

    public string EpisodeAssignmentBadgeText
    {
        get
        {
            if (SelectedEpisode is null) return string.Empty;
            var loc = LocalizationService.Instance;
            if (SelectedEpisode.Model.IsStandalone) return loc.Get("Common.StandaloneStories");
            var novelTitle = SelectedNovel?.DisplayTitle ?? loc.Get("Common.UntitledNovel");
            var chTitle = string.IsNullOrWhiteSpace(SelectedEpisode.Model.ChapterId)
                ? loc.Get("Common.Uncategorized")
                : SelectedNovel?.Model.Chapters.FirstOrDefault(c => c.Id == SelectedEpisode.Model.ChapterId)?.DisplayTitle ?? loc.Get("Common.Uncategorized");
            return $"{novelTitle} / {chTitle}";
        }
    }

    private void InitializeExplorerCommands()
    {
        OpenNovelVisibilityManagerCommand = new RelayCommand(OpenNovelVisibilityManager, () => IsMainWindow);
        OpenNovelInNewWindowCommand = new RelayCommand(
            p =>
            {
                var novel = ResolveNovelFromParam(p);
                if (novel is not null && IsMainWindow && !IsNovelDetached(novel.Id))
                {
                    OpenNovelInNewWindowHandler?.Invoke(novel);
                }
            },
            p => IsMainWindow && ResolveNovelFromParam(p) is { } n && !IsNovelDetached(n.Id));
        HideNovelFromTreeCommand = new RelayCommand(p => HideNovelFromTree(ResolveNovelFromParam(p)), p => IsMainWindow && ResolveNovelFromParam(p) is { } n && !IsNovelDetached(n.Id));
        AssignEpisodeCommand = new RelayCommand(p => OpenEpisodeAssignmentDialog(ResolveEpisodeFromParam(p)), p => ResolveEpisodeFromParam(p) is not null);
        UnassignEpisodeChapterCommand = new RelayCommand(p => UnassignEpisodeChapter(ResolveEpisodeFromParam(p)), p =>
        {
            var ep = ResolveEpisodeFromParam(p);
            return ep is not null && !ep.Model.IsStandalone && !string.IsNullOrWhiteSpace(ep.Model.ChapterId);
        });
        UnassignEpisodeNovelCommand = new RelayCommand(p => UnassignEpisodeNovel(ResolveEpisodeFromParam(p)), p =>
        {
            var ep = ResolveEpisodeFromParam(p);
            return IsMainWindow && ep is not null && !ep.Model.IsStandalone;
        });
        NewStandaloneEpisodeCommand = new RelayCommand(CreateStandaloneEpisode, () => IsMainWindow);
        AddEpisodeToNodeCommand = new RelayCommand(p => CreateEpisodeForTreeNode(p as ExplorerTreeNodeViewModel));
        AddChapterToNovelNodeCommand = new RelayCommand(p =>
        {
            if (p is ExplorerTreeNodeViewModel { Novel: not null } node)
            {
                AddChapterToNovel(node.Novel);
            }
        });
        DeleteChapterNodeCommand = new RelayCommand(p =>
        {
            if (p is ExplorerTreeNodeViewModel { Novel: not null, Chapter: not null } node)
            {
                DeleteChapterFromNovel(node.Novel, node.Chapter);
            }
        });
        OpenStandaloneFolderCommand = new RelayCommand(() => OpenFolderInExplorer(Paths.StandaloneEpisodesDirectory));
        OpenTreeNodeFolderCommand = new RelayCommand(p => OpenFolderForTreeNode(p as ExplorerTreeNodeViewModel));
        OpenNovelBibleNodeCommand = new RelayCommand(p =>
        {
            var novel = ResolveNovelFromParam(p);
            if (novel is not null)
            {
                if (SelectedNovel != novel) SelectedNovel = novel;
                ActiveTab = "Bible";
            }
        });
        DuplicateNovelNodeCommand = new AsyncRelayCommand(
            async p =>
            {
                var novel = ResolveNovelFromParam(p);
                if (novel is not null)
                {
                    await DuplicateNovelAsync(novel);
                }
            },
            p => IsMainWindow
                 && !IsBusy
                 && !IsSendingConsultation
                 && !(_windowCoordinator?.IsAnyWindowBusy ?? false)
                 && ResolveNovelFromParam(p) is { } n
                 && !IsNovelDetached(n.Id),
            HandleAsyncError);
        DeleteNovelNodeCommand = new RelayCommand(p =>
        {
            var novel = ResolveNovelFromParam(p);
            if (novel is not null)
            {
                DeleteNovel(novel);
            }
        });
        DuplicateEpisodeNodeCommand = new RelayCommand(p =>
        {
            var ep = ResolveEpisodeFromParam(p);
            if (ep is not null)
            {
                DuplicateEpisode(ep);
            }
        });
        DeleteEpisodeNodeCommand = new RelayCommand(p =>
        {
            var ep = ResolveEpisodeFromParam(p);
            if (ep is not null)
            {
                DeleteEpisode(ep);
            }
        });

        InitializeStructureCommands();
    }

    private NovelItemViewModel? ResolveNovelFromParam(object? param) => param switch
    {
        ExplorerTreeNodeViewModel node => node.Novel,
        NovelItemViewModel novel => novel,
        _ => SelectedNovel
    };

    private EpisodeItemViewModel? ResolveEpisodeFromParam(object? param) => param switch
    {
        ExplorerTreeNodeViewModel node => node.Episode,
        EpisodeItemViewModel ep => ep,
        _ => SelectedEpisode
    };

    private void LoadTreeNavigationSettingsIntoMemory()
    {
        _hiddenNovelIds.Clear();
        _expandedNodeKeys.Clear();
        var nav = Settings.TreeNavigation;
        if (nav is null) return;

        foreach (var id in nav.HiddenNovelIds)
        {
            if (!string.IsNullOrWhiteSpace(id)) _hiddenNovelIds.Add(id);
        }
        foreach (var key in nav.ExpandedNodeKeys)
        {
            if (!string.IsNullOrWhiteSpace(key)) _expandedNodeKeys.Add(key);
        }
    }

    public void SyncTreeStateToSettings()
    {
        if (IsDetachedNovelWindow) return;
        var nav = Settings.TreeNavigation;
        nav.HasSavedState = true;
        nav.HiddenNovelIds = _hiddenNovelIds.OrderBy(x => x, StringComparer.Ordinal).ToList();
        nav.ExpandedNodeKeys = _expandedNodeKeys.OrderBy(x => x, StringComparer.Ordinal).ToList();
        nav.NovelDisplayOrderIds = Novels.Select(n => n.Id).ToList();
        nav.SelectedNodeKey = SelectedTreeNode?.Key
            ?? (SelectedEpisode is not null
                ? ExplorerTreeNodeViewModel.BuildEpisodeKey(SelectedEpisode.Model)
                : SelectedNovel is not null
                    ? ExplorerTreeNodeViewModel.BuildNovelKey(SelectedNovel.Id)
                    : null);
    }

    internal List<NovelProject> SortNovelsBySavedDisplayOrder(List<NovelProject> novels)
    {
        var savedOrder = Settings.TreeNavigation.NovelDisplayOrderIds;
        if (savedOrder is null || savedOrder.Count == 0)
        {
            return novels;
        }

        var rank = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < savedOrder.Count; i++)
        {
            if (!string.IsNullOrWhiteSpace(savedOrder[i]) && !rank.ContainsKey(savedOrder[i]))
            {
                rank[savedOrder[i]] = i;
            }
        }

        return novels
            .OrderBy(n => rank.TryGetValue(n.Id, out var idx) ? idx : int.MaxValue)
            .ThenByDescending(n => n.UpdatedAt)
            .ToList();
    }

    private static string BuildChapterMemoryKey(string novelId, string? chapterId) =>
        $"{novelId}:{chapterId ?? string.Empty}";

    internal void RecordLastWorkedEpisode(NovelEpisode? episode)
    {
        if (episode is null) return;
        var nav = Settings.TreeNavigation;
        if (episode.IsStandalone)
        {
            nav.LastStandaloneEpisodeId = episode.Id;
        }
        else if (!string.IsNullOrWhiteSpace(episode.NovelId))
        {
            nav.LastEpisodeIdByNovel[episode.NovelId] = episode.Id;
            nav.LastEpisodeIdByChapter[BuildChapterMemoryKey(episode.NovelId, episode.ChapterId)] = episode.Id;
        }
    }

    internal NovelEpisode? ResolveLastWorkedEpisodeForNovel(NovelProject novel)
    {
        var ordered = NovelStructureOrder.OrderEpisodes(novel, GetOrLoadCachedEpisodes(novel));
        if (ordered.Count == 0) return null;

        if (Settings.TreeNavigation.LastEpisodeIdByNovel.TryGetValue(novel.Id, out var lastId))
        {
            var match = ordered.FirstOrDefault(e => string.Equals(e.Id, lastId, StringComparison.Ordinal));
            if (match is not null) return match;
        }

        return ordered[0];
    }

    internal NovelEpisode? ResolveLastWorkedEpisodeForChapter(NovelProject novel, string chapterId)
    {
        var validChapters = novel.Chapters.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        var normalizedChapterId = !string.IsNullOrWhiteSpace(chapterId) && validChapters.Contains(chapterId)
            ? chapterId
            : string.Empty;

        var group = NovelStructureOrder.OrderEpisodesInGroup(
            GetOrLoadCachedEpisodes(novel).Where(e =>
            {
                var epKey = !string.IsNullOrWhiteSpace(e.ChapterId) && validChapters.Contains(e.ChapterId)
                    ? e.ChapterId
                    : string.Empty;
                return string.Equals(epKey, normalizedChapterId, StringComparison.Ordinal);
            }));

        if (group.Count == 0) return null;

        if (Settings.TreeNavigation.LastEpisodeIdByChapter.TryGetValue(BuildChapterMemoryKey(novel.Id, normalizedChapterId), out var lastChEpId))
        {
            var match = group.FirstOrDefault(e => string.Equals(e.Id, lastChEpId, StringComparison.Ordinal));
            if (match is not null) return match;
        }

        if (Settings.TreeNavigation.LastEpisodeIdByNovel.TryGetValue(novel.Id, out var lastNovelEpId))
        {
            var match = group.FirstOrDefault(e => string.Equals(e.Id, lastNovelEpId, StringComparison.Ordinal));
            if (match is not null) return match;
        }

        return group[0];
    }

    internal NovelEpisode? ResolveLastWorkedStandaloneEpisode()
    {
        var ordered = NovelStructureOrder.OrderEpisodesInGroup(_standaloneEpisodes);
        if (ordered.Count == 0) return null;

        var lastId = Settings.TreeNavigation.LastStandaloneEpisodeId;
        if (!string.IsNullOrWhiteSpace(lastId))
        {
            var match = ordered.FirstOrDefault(e => string.Equals(e.Id, lastId, StringComparison.Ordinal));
            if (match is not null) return match;
        }

        return ordered[0];
    }

    private void OnTreeNodeExpandedChanged(ExplorerTreeNodeViewModel node, bool isExpanded)
    {
        if (_suppressTreeEvents) return;
        if (isExpanded)
        {
            _expandedNodeKeys.Add(node.Key);
            if (string.Equals(_suppressActivateOnCollapseNodeKey, node.Key, StringComparison.Ordinal))
            {
                _suppressActivateOnCollapseNodeKey = null;
            }
        }
        else
        {
            _expandedNodeKeys.Remove(node.Key);
            // WPF TreeView automatically moves selection to the collapsing ancestor when a descendant is selected.
            if (IsDescendantTreeNode(_selectedTreeNode, node))
            {
                _suppressActivateOnCollapseNodeKey = node.Key;
            }
        }
        Settings.TreeNavigation.HasSavedState = true;
    }

    private static bool IsDescendantTreeNode(ExplorerTreeNodeViewModel? candidate, ExplorerTreeNodeViewModel ancestor)
    {
        var cur = candidate?.Parent;
        while (cur is not null)
        {
            if (ReferenceEquals(cur, ancestor) || string.Equals(cur.Key, ancestor.Key, StringComparison.Ordinal))
            {
                return true;
            }
            cur = cur.Parent;
        }
        return false;
    }

    private List<NovelEpisode> GetOrLoadCachedEpisodes(NovelProject novel)
    {
        if (!_episodesByNovelId.TryGetValue(novel.Id, out var episodes))
        {
            episodes = Repository.LoadEpisodesForNovel(novel, readOnly: _readOnlyProbe, loadBodies: false);
            _episodesByNovelId[novel.Id] = episodes;
        }
        return episodes;
    }

    private void RebuildExplorerTree(string? preferredSelectKey = null)
    {
        var previousSuppress = _suppressTreeEvents;
        _suppressTreeEvents = true;
        try
        {
            var selectKey = preferredSelectKey
                ?? SelectedTreeNode?.Key
                ?? (SelectedEpisode is not null ? ExplorerTreeNodeViewModel.BuildEpisodeKey(SelectedEpisode.Model) : null)
                ?? (SelectedNovel is not null ? ExplorerTreeNodeViewModel.BuildNovelKey(SelectedNovel.Id) : null);

            ExplorerTreeRoots.Clear();
            _treeNodeByKey.Clear();

            var isFirstDefaultExpand = !Settings.TreeNavigation.HasSavedState && _expandedNodeKeys.Count == 0;
            var firstVisibleNovelExpanded = false;

            foreach (var novelVm in Novels)
            {
                if ((!IsDetachedNovelWindow && _hiddenNovelIds.Contains(novelVm.Id)) || IsNovelDetached(novelVm.Id))
                {
                    continue;
                }

                var novel = novelVm.Model;
                var novelKey = ExplorerTreeNodeViewModel.BuildNovelKey(novel.Id);
                var novelNode = new ExplorerTreeNodeViewModel(
                    novelKey,
                    ExplorerNodeKind.Novel,
                    novel: novelVm,
                    onExpandedChanged: OnTreeNodeExpandedChanged);

                var episodes = GetOrLoadCachedEpisodes(novel);
                var chapterMap = novel.Chapters.ToDictionary(c => c.Id, c => c, StringComparer.Ordinal);
                var episodesByChapter = new Dictionary<string, List<NovelEpisode>>(StringComparer.Ordinal);
                var uncategorizedEpisodes = new List<NovelEpisode>();

                foreach (var ep in NovelStructureOrder.OrderEpisodesInGroup(episodes))
                {
                    if (!string.IsNullOrWhiteSpace(ep.ChapterId) && chapterMap.ContainsKey(ep.ChapterId))
                    {
                        if (!episodesByChapter.TryGetValue(ep.ChapterId, out var list))
                        {
                            list = [];
                            episodesByChapter[ep.ChapterId] = list;
                        }
                        list.Add(ep);
                    }
                    else
                    {
                        uncategorizedEpisodes.Add(ep);
                    }
                }

                var firstChapterInFirstNovel = false;
                foreach (var ch in NovelStructureOrder.OrderChapters(novel))
                {
                    var chVm = new ChapterItemViewModel(ch);
                    var chKey = ExplorerTreeNodeViewModel.BuildChapterKey(novel.Id, ch.Id);
                    var chNode = new ExplorerTreeNodeViewModel(
                        chKey,
                        ExplorerNodeKind.Chapter,
                        novel: novelVm,
                        chapter: chVm,
                        onExpandedChanged: OnTreeNodeExpandedChanged)
                    {
                        Parent = novelNode
                    };

                    if (episodesByChapter.TryGetValue(ch.Id, out var chEpisodes))
                    {
                        foreach (var ep in chEpisodes)
                        {
                            var epVm = FindOrCreateEpisodeVmForTree(ep, ch.DisplayTitle);
                            var epKey = ExplorerTreeNodeViewModel.BuildEpisodeKey(ep);
                            var epNode = new ExplorerTreeNodeViewModel(
                                epKey,
                                ExplorerNodeKind.Episode,
                                novel: novelVm,
                                chapter: chVm,
                                episode: epVm)
                            {
                                Parent = chNode
                            };
                            chNode.Children.Add(epNode);
                            _treeNodeByKey[epKey] = epNode;
                        }
                    }

                    bool expandChapter = _expandedNodeKeys.Contains(chKey)
                        || (isFirstDefaultExpand && !firstVisibleNovelExpanded && !firstChapterInFirstNovel);
                    if (expandChapter)
                    {
                        chNode.SetExpandedSilent(true);
                        _expandedNodeKeys.Add(chKey);
                        firstChapterInFirstNovel = true;
                    }

                    novelNode.Children.Add(chNode);
                    _treeNodeByKey[chKey] = chNode;
                }

                // Show 未分類 node whenever this novel has episodes without a valid chapter
                if (uncategorizedEpisodes.Count > 0)
                {
                    var uncatKey = ExplorerTreeNodeViewModel.BuildUncategorizedKey(novel.Id);
                    var uncatNode = new ExplorerTreeNodeViewModel(
                        uncatKey,
                        ExplorerNodeKind.UncategorizedGroup,
                        novel: novelVm,
                        onExpandedChanged: OnTreeNodeExpandedChanged)
                    {
                        Parent = novelNode
                    };

                    foreach (var ep in uncategorizedEpisodes)
                    {
                        var epVm = FindOrCreateEpisodeVmForTree(ep, LocalizationService.Instance.Get("Common.Uncategorized"));
                        var epKey = ExplorerTreeNodeViewModel.BuildEpisodeKey(ep);
                        var epNode = new ExplorerTreeNodeViewModel(
                            epKey,
                            ExplorerNodeKind.Episode,
                            novel: novelVm,
                            episode: epVm)
                        {
                            Parent = uncatNode
                        };
                        uncatNode.Children.Add(epNode);
                        _treeNodeByKey[epKey] = epNode;
                    }

                    if (_expandedNodeKeys.Contains(uncatKey) || isFirstDefaultExpand)
                    {
                        uncatNode.SetExpandedSilent(true);
                        _expandedNodeKeys.Add(uncatKey);
                    }

                    novelNode.Children.Add(uncatNode);
                    _treeNodeByKey[uncatKey] = uncatNode;
                }

                bool expandNovel = IsDetachedNovelWindow
                    || _expandedNodeKeys.Contains(novelKey)
                    || (isFirstDefaultExpand && !firstVisibleNovelExpanded);
                if (expandNovel)
                {
                    novelNode.SetExpandedSilent(true);
                    _expandedNodeKeys.Add(novelKey);
                    firstVisibleNovelExpanded = true;
                }

                ExplorerTreeRoots.Add(novelNode);
                _treeNodeByKey[novelKey] = novelNode;
            }

            if (!IsDetachedNovelWindow)
            {
                // Always include 未所属エピソード root node so standalone episodes are easy to view & create
                var standaloneRoot = new ExplorerTreeNodeViewModel(
                    ExplorerTreeNodeViewModel.StandaloneRootKey,
                    ExplorerNodeKind.StandaloneRoot,
                    onExpandedChanged: OnTreeNodeExpandedChanged);

                foreach (var ep in NovelStructureOrder.OrderEpisodesInGroup(_standaloneEpisodes))
                {
                    var epVm = FindOrCreateEpisodeVmForTree(ep, LocalizationService.Instance.Get("Common.Standalone"));
                    var epKey = ExplorerTreeNodeViewModel.BuildEpisodeKey(ep);
                    var epNode = new ExplorerTreeNodeViewModel(
                        epKey,
                        ExplorerNodeKind.Episode,
                        episode: epVm)
                    {
                        Parent = standaloneRoot
                    };
                    standaloneRoot.Children.Add(epNode);
                    _treeNodeByKey[epKey] = epNode;
                }

                if (_expandedNodeKeys.Contains(ExplorerTreeNodeViewModel.StandaloneRootKey) || _standaloneEpisodes.Count > 0 && isFirstDefaultExpand)
                {
                    standaloneRoot.SetExpandedSilent(true);
                    _expandedNodeKeys.Add(ExplorerTreeNodeViewModel.StandaloneRootKey);
                }

                ExplorerTreeRoots.Add(standaloneRoot);
                _treeNodeByKey[ExplorerTreeNodeViewModel.StandaloneRootKey] = standaloneRoot;
            }

            if (!string.IsNullOrWhiteSpace(selectKey) && _treeNodeByKey.TryGetValue(selectKey, out var selectedNode))
            {
                ExpandAncestorsSilent(selectedNode);
                selectedNode.SetSelectedSilent(true);
                _selectedTreeNode = selectedNode;
                OnPropertyChanged(nameof(SelectedTreeNode));
            }
            else
            {
                _selectedTreeNode = null;
                OnPropertyChanged(nameof(SelectedTreeNode));
            }

            OnPropertyChanged(nameof(HiddenNovelsCount));
            OnPropertyChanged(nameof(VisibilityButtonTooltip));
            UpdateEditingCurrentTreeNode();
        }
        finally
        {
            _suppressTreeEvents = previousSuppress;
        }
    }

    internal void UpdateEditingCurrentTreeNode()
    {
        if (_editingCurrentTreeNode is not null)
        {
            _editingCurrentTreeNode.IsEditingCurrent = false;
            _editingCurrentTreeNode = null;
        }

        if (SelectedEpisode is null) return;
        var key = ExplorerTreeNodeViewModel.BuildEpisodeKey(SelectedEpisode.Model);
        if (_treeNodeByKey.TryGetValue(key, out var node))
        {
            node.IsEditingCurrent = true;
            _editingCurrentTreeNode = node;
        }
    }

    private EpisodeItemViewModel FindOrCreateEpisodeVmForTree(NovelEpisode ep, string chapterDisplayName)
    {
        if (SelectedEpisode is not null && ReferenceEquals(SelectedEpisode.Model, ep))
        {
            return SelectedEpisode;
        }

        var existing = CurrentEpisodes.FirstOrDefault(e => ReferenceEquals(e.Model, ep));
        return existing ?? new EpisodeItemViewModel(ep, chapterDisplayName);
    }

    private void ExpandAncestorsSilent(ExplorerTreeNodeViewModel node)
    {
        var cur = node.Parent;
        while (cur is not null)
        {
            cur.SetExpandedSilent(true);
            _expandedNodeKeys.Add(cur.Key);
            cur = cur.Parent;
        }
    }

    private void SyncSelectedTreeNodeFromCurrentSelection()
    {
        var key = SelectedEpisode is not null
            ? ExplorerTreeNodeViewModel.BuildEpisodeKey(SelectedEpisode.Model)
            : SelectedNovel is not null
                ? ExplorerTreeNodeViewModel.BuildNovelKey(SelectedNovel.Id)
                : null;

        var previousSuppress = _suppressTreeEvents;
        _suppressTreeEvents = true;
        try
        {
            if (_selectedTreeNode is not null)
            {
                _selectedTreeNode.SetSelectedSilent(false);
            }

            if (key is not null && _treeNodeByKey.TryGetValue(key, out var target))
            {
                ExpandAncestorsSilent(target);
                target.SetSelectedSilent(true);
                _selectedTreeNode = target;
            }
            else
            {
                _selectedTreeNode = null;
            }
            OnPropertyChanged(nameof(SelectedTreeNode));
            UpdateEditingCurrentTreeNode();
        }
        finally
        {
            _suppressTreeEvents = previousSuppress;
        }
    }

    public void ActivateTreeNode(ExplorerTreeNodeViewModel node)
    {
        if (node is null) return;

        // If the user is viewing Story Bible and clicks an item in the left tree, return to Writing Studio.
        if (IsBibleActive)
        {
            ActiveTab = "Writing";
        }

        switch (node.Kind)
        {
            case ExplorerNodeKind.Episode when node.Episode is not null:
                SelectEpisodeItem(node.Episode);
                break;

            case ExplorerNodeKind.Novel when node.Novel is not null:
            {
                var targetEp = ResolveLastWorkedEpisodeForNovel(node.Novel.Model);
                if (SelectedNovel != node.Novel)
                {
                    _pendingEpisodeToSelectOnNovelSwitch = targetEp;
                    try
                    {
                        SelectedNovel = node.Novel;
                    }
                    finally
                    {
                        _pendingEpisodeToSelectOnNovelSwitch = null;
                    }
                }
                else if (targetEp is not null && SelectedEpisode?.Id != targetEp.Id)
                {
                    var epVm = CurrentEpisodes.FirstOrDefault(e => e.Id == targetEp.Id)
                        ?? FindOrCreateEpisodeVmForTree(targetEp, string.Empty);
                    SelectEpisodeItem(epVm);
                }

                // Expand the novel and target chapter so the active story is visible in the tree.
                SyncSelectedTreeNodeFromCurrentSelection();
                break;
            }

            case ExplorerNodeKind.Chapter when node.Novel is not null && node.Chapter is not null:
            {
                var targetEp = ResolveLastWorkedEpisodeForChapter(node.Novel.Model, node.Chapter.Id);
                if (SelectedNovel != node.Novel)
                {
                    _pendingEpisodeToSelectOnNovelSwitch = targetEp;
                    try
                    {
                        SelectedNovel = node.Novel;
                    }
                    finally
                    {
                        _pendingEpisodeToSelectOnNovelSwitch = null;
                    }
                }
                else if (targetEp is not null && SelectedEpisode?.Id != targetEp.Id)
                {
                    var epVm = CurrentEpisodes.FirstOrDefault(e => e.Id == targetEp.Id)
                        ?? FindOrCreateEpisodeVmForTree(targetEp, node.Chapter.DisplayTitle);
                    SelectEpisodeItem(epVm);
                }

                SelectedChapterForManagement = CurrentChapters.FirstOrDefault(c => c.Id == node.Chapter.Id);
                if (targetEp is not null)
                {
                    SyncSelectedTreeNodeFromCurrentSelection();
                }
                else
                {
                    node.SetExpandedSilent(true);
                    _expandedNodeKeys.Add(node.Key);
                    ExpandAncestorsSilent(node);
                }
                break;
            }

            case ExplorerNodeKind.UncategorizedGroup when node.Novel is not null:
            {
                var targetEp = ResolveLastWorkedEpisodeForChapter(node.Novel.Model, string.Empty);
                if (SelectedNovel != node.Novel)
                {
                    _pendingEpisodeToSelectOnNovelSwitch = targetEp;
                    try
                    {
                        SelectedNovel = node.Novel;
                    }
                    finally
                    {
                        _pendingEpisodeToSelectOnNovelSwitch = null;
                    }
                }
                else if (targetEp is not null && SelectedEpisode?.Id != targetEp.Id)
                {
                    var epVm = CurrentEpisodes.FirstOrDefault(e => e.Id == targetEp.Id)
                        ?? FindOrCreateEpisodeVmForTree(targetEp, LocalizationService.Instance.Get("Common.Uncategorized"));
                    SelectEpisodeItem(epVm);
                }

                if (targetEp is not null)
                {
                    SyncSelectedTreeNodeFromCurrentSelection();
                }
                else
                {
                    node.SetExpandedSilent(true);
                    _expandedNodeKeys.Add(node.Key);
                    ExpandAncestorsSilent(node);
                }
                break;
            }

            case ExplorerNodeKind.StandaloneRoot:
            {
                var targetEp = ResolveLastWorkedStandaloneEpisode();
                if (targetEp is not null)
                {
                    if (SelectedEpisode?.Id != targetEp.Id)
                    {
                        SelectEpisodeItem(FindOrCreateEpisodeVmForTree(targetEp, LocalizationService.Instance.Get("Common.Standalone")));
                    }
                    else
                    {
                        SyncSelectedTreeNodeFromCurrentSelection();
                    }
                }
                else
                {
                    node.SetExpandedSilent(true);
                    _expandedNodeKeys.Add(node.Key);
                }
                break;
            }
        }

        Settings.TreeNavigation.HasSavedState = true;
        Settings.TreeNavigation.SelectedNodeKey = SelectedTreeNode?.Key ?? node.Key;
    }

    public void SelectEpisodeItem(EpisodeItemViewModel episodeVm)
    {
        if (episodeVm is null) return;

        if (episodeVm.Model.IsStandalone)
        {
            if (SelectedNovel is not null)
            {
                SaveCurrentEpisodeIfDirty();
                SaveCurrentNovelIfDirty();
                SaveConsultationSessionIfDirty();
                SavePlotGrowthSessionIfDirty();
                _suppressAutoSave = true;
                try
                {
                    SelectedNovel = null;
                }
                finally
                {
                    _suppressAutoSave = false;
                }
            }
            SelectedEpisode = episodeVm;
            SyncSelectedTreeNodeFromCurrentSelection();
            return;
        }

        var ownerNovelVm = Novels.FirstOrDefault(n => string.Equals(n.Id, episodeVm.Model.NovelId, StringComparison.Ordinal));
        if (ownerNovelVm is not null && SelectedNovel != ownerNovelVm)
        {
            _pendingEpisodeToSelectOnNovelSwitch = episodeVm.Model;
            try
            {
                SelectedNovel = ownerNovelVm;
            }
            finally
            {
                _pendingEpisodeToSelectOnNovelSwitch = null;
            }
        }
        else
        {
            var match = CurrentEpisodes.FirstOrDefault(e => e.Id == episodeVm.Id) ?? episodeVm;
            SelectedEpisode = match;
        }

        SyncSelectedTreeNodeFromCurrentSelection();
    }

    private void RestoreInitialSelectionFromTreeState()
    {
        if (IsDetachedNovelWindow)
        {
            var detachedNovel = Novels.FirstOrDefault();
            if (detachedNovel is not null)
            {
                SelectedNovel = detachedNovel;
                SyncSelectedTreeNodeFromCurrentSelection();
            }
            return;
        }

        var savedKey = Settings.TreeNavigation.HasSavedState ? Settings.TreeNavigation.SelectedNodeKey : null;
        if (!string.IsNullOrWhiteSpace(savedKey) && _treeNodeByKey.TryGetValue(savedKey, out var savedNode))
        {
            _suppressAutoSave = true;
            try
            {
                ActivateTreeNode(savedNode);
                var prevSuppressTree = _suppressTreeEvents;
                _suppressTreeEvents = true;
                try
                {
                    ExpandAncestorsSilent(savedNode);
                    savedNode.SetSelectedSilent(true);
                    _selectedTreeNode = savedNode;
                    OnPropertyChanged(nameof(SelectedTreeNode));
                }
                finally
                {
                    _suppressTreeEvents = prevSuppressTree;
                }
            }
            finally
            {
                _suppressAutoSave = false;
            }
            return;
        }

        // Default selection: first visible novel's first episode, or first standalone episode
        var firstVisibleNovel = Novels.FirstOrDefault(n => !_hiddenNovelIds.Contains(n.Id) && !IsNovelDetached(n.Id));
        if (firstVisibleNovel is not null)
        {
            SelectedNovel = firstVisibleNovel;
            SyncSelectedTreeNodeFromCurrentSelection();
            return;
        }

        if (_standaloneEpisodes.Count > 0)
        {
            var firstStandaloneVm = FindOrCreateEpisodeVmForTree(_standaloneEpisodes[0], LocalizationService.Instance.Get("Common.Standalone"));
            SelectedEpisode = firstStandaloneVm;
            SyncSelectedTreeNodeFromCurrentSelection();
        }
    }

    // --- Novel Visibility Management ---

    public List<NovelVisibilityItemViewModel> GetNovelVisibilityItems()
    {
        return Novels.Select(n =>
        {
            int? count = _episodesByNovelId.TryGetValue(n.Id, out var eps) ? eps.Count : null;
            var detached = IsNovelDetached(n.Id);
            return new NovelVisibilityItemViewModel(n, !detached && !_hiddenNovelIds.Contains(n.Id), count, isDetached: detached);
        }).ToList();
    }

    private void OpenNovelVisibilityManager()
    {
        if (!IsMainWindow || ShowNovelVisibilityDialogHandler is null) return;
        var items = GetNovelVisibilityItems();
        if (ShowNovelVisibilityDialogHandler(items))
        {
            // Never mark detached novels as persistently hidden
            ApplyNovelVisibility(items.Where(i => i.CanToggleVisibility && !i.IsVisible).Select(i => i.NovelId));
        }
    }

    public void HideNovelFromTree(NovelItemViewModel? novel)
    {
        if (novel is null) return;
        var updated = new HashSet<string>(_hiddenNovelIds, StringComparer.Ordinal) { novel.Id };
        ApplyNovelVisibility(updated);
        StatusMessage = LocalizationService.Instance.Format("Status.NovelHidden", novel.DisplayTitle);
    }

    public void ApplyNovelVisibility(IEnumerable<string> hiddenNovelIds)
    {
        _hiddenNovelIds.Clear();
        foreach (var id in hiddenNovelIds)
        {
            if (!string.IsNullOrWhiteSpace(id))
            {
                _hiddenNovelIds.Add(id);
            }
        }

        // Ensure newly unhidden novels have their episode metadata cached
        foreach (var novelVm in Novels)
        {
            if (!_hiddenNovelIds.Contains(novelVm.Id) && !_episodesByNovelId.ContainsKey(novelVm.Id))
            {
                _episodesByNovelId[novelVm.Id] = Repository.LoadEpisodesForNovel(novelVm.Model, readOnly: _readOnlyProbe, loadBodies: false);
            }
        }

        // If currently selected novel was hidden, save if dirty and switch to another visible novel or clear
        if (SelectedNovel is not null && _hiddenNovelIds.Contains(SelectedNovel.Id))
        {
            SaveCurrentEpisodeIfDirty();
            SaveCurrentNovelIfDirty();

            var nextVisible = Novels.FirstOrDefault(n => !_hiddenNovelIds.Contains(n.Id));
            _suppressAutoSave = true;
            try
            {
                SelectedNovel = nextVisible;
                if (nextVisible is null)
                {
                    SelectedEpisode = _standaloneEpisodes.Count > 0
                        ? FindOrCreateEpisodeVmForTree(_standaloneEpisodes[0], LocalizationService.Instance.Get("Common.Standalone"))
                        : null;
                }
            }
            finally
            {
                _suppressAutoSave = false;
            }
        }

        RebuildExplorerTree();
        SyncTreeStateToSettings();
        PersistAppearanceSettings();
        StatusMessage = HiddenNovelsCount > 0
            ? LocalizationService.Instance.Format("Status.VisibilityUpdatedHidden", HiddenNovelsCount)
            : LocalizationService.Instance.Get("Status.VisibilityAllShown");
    }

    // --- Episode Assignment / Unassignment ---

    private void OpenEpisodeAssignmentDialog(EpisodeItemViewModel? epVm)
    {
        if (epVm is null || ShowEpisodeAssignmentDialogHandler is null) return;
        var currentOwner = epVm.Model.IsStandalone
            ? null
            : Novels.FirstOrDefault(n => string.Equals(n.Id, epVm.Model.NovelId, StringComparison.Ordinal));
        var (confirmed, targetNovel, targetChapterId) = ShowEpisodeAssignmentDialogHandler(epVm, currentOwner);
        if (!confirmed) return;

        AssignEpisode(epVm, targetNovel, targetChapterId);
    }

    public void UnassignEpisodeChapter(EpisodeItemViewModel? epVm)
    {
        if (epVm is null || epVm.Model.IsStandalone) return;
        var owner = Novels.FirstOrDefault(n => string.Equals(n.Id, epVm.Model.NovelId, StringComparison.Ordinal));
        if (owner is null) return;
        AssignEpisode(epVm, owner, targetChapterId: string.Empty);
    }

    public void UnassignEpisodeNovel(EpisodeItemViewModel? epVm)
    {
        if (epVm is null || epVm.Model.IsStandalone) return;
        AssignEpisode(epVm, targetNovelVm: null, targetChapterId: null);
    }

    public void AssignEpisode(EpisodeItemViewModel epVm, NovelItemViewModel? targetNovelVm, string? targetChapterId)
    {
        if (epVm is null) return;

        var episode = epVm.Model;
        if ((!episode.IsStandalone && IsNovelLockedByBatch(episode.NovelId)) ||
            (targetNovelVm is not null && IsNovelLockedByBatch(targetNovelVm.Id)))
        {
            return;
        }
        var wasSelected = SelectedEpisode is not null && ReferenceEquals(SelectedEpisode.Model, episode);

        // Save any unsaved edits on this episode BEFORE moving its folder
        if (wasSelected && _isCurrentEpisodeDirty)
        {
            SaveCurrentEpisode(showStatus: false);
        }

        var sourceNovelVm = episode.IsStandalone
            ? null
            : Novels.FirstOrDefault(n => string.Equals(n.Id, episode.NovelId, StringComparison.Ordinal));

        var normalizedChapterId = string.Empty;
        if (targetNovelVm is not null && !string.IsNullOrWhiteSpace(targetChapterId) &&
            targetNovelVm.Model.Chapters.Any(c => string.Equals(c.Id, targetChapterId, StringComparison.Ordinal)))
        {
            normalizedChapterId = targetChapterId;
        }

        var sameNovel = string.Equals(sourceNovelVm?.Id ?? string.Empty, targetNovelVm?.Id ?? string.Empty, StringComparison.Ordinal);
        var sameChapter = string.Equals(episode.ChapterId ?? string.Empty, normalizedChapterId, StringComparison.Ordinal);
        if (sameNovel && sameChapter)
        {
            return;
        }

        // Perform safe repository move (atomic rename or verified copy, preserving body.txt + images/)
        Repository.MoveEpisode(episode, sourceNovelVm?.Model, targetNovelVm?.Model, normalizedChapterId);

        // Update in-memory caches
        if (!sameNovel)
        {
            if (sourceNovelVm is null)
            {
                _standaloneEpisodes.RemoveAll(e => ReferenceEquals(e, episode) || e.Id == episode.Id);
            }
            else if (_episodesByNovelId.TryGetValue(sourceNovelVm.Id, out var srcList))
            {
                srcList.RemoveAll(e => ReferenceEquals(e, episode) || e.Id == episode.Id);
                Repository.SaveNovel(sourceNovelVm.Model, srcList);
            }

            if (targetNovelVm is null)
            {
                if (!_standaloneEpisodes.Any(e => ReferenceEquals(e, episode)))
                {
                    _standaloneEpisodes.Insert(0, episode);
                }
            }
            else
            {
                var dstList = GetOrLoadCachedEpisodes(targetNovelVm.Model);
                if (!dstList.Any(e => ReferenceEquals(e, episode)))
                {
                    dstList.Add(episode);
                }
                Repository.SaveNovel(targetNovelVm.Model, dstList);

                // If the destination novel was hidden, unhide it so the user doesn't lose sight of the moved episode
                if (_hiddenNovelIds.Remove(targetNovelVm.Id))
                {
                    SyncTreeStateToSettings();
                    PersistAppearanceSettings();
                }
            }
        }

        var loc = LocalizationService.Instance;
        var newChapterTitle = targetNovelVm is null
            ? loc.Get("Common.Standalone")
            : string.IsNullOrWhiteSpace(normalizedChapterId)
                ? loc.Get("Common.Uncategorized")
                : targetNovelVm.Model.Chapters.FirstOrDefault(c => c.Id == normalizedChapterId)?.DisplayTitle ?? loc.Get("Common.Uncategorized");
        epVm.NotifyChanged(newChapterTitle);

        // Synchronize active selection cleanly
        if (wasSelected)
        {
            _suppressAutoSave = true;
            try
            {
                if (targetNovelVm is null)
                {
                    SelectedNovel = null;
                    SelectedEpisode = epVm;
                }
                else if (SelectedNovel != targetNovelVm)
                {
                    _pendingEpisodeToSelectOnNovelSwitch = episode;
                    try
                    {
                        SelectedNovel = targetNovelVm;
                    }
                    finally
                    {
                        _pendingEpisodeToSelectOnNovelSwitch = null;
                    }
                }
                else
                {
                    // Same novel, chapter changed
                    OnPropertyChanged(nameof(EpisodeChapterId));
                    OnPropertyChanged(nameof(EpisodeAssignmentBadgeText));
                    OnPropertyChanged(nameof(IsSelectedEpisodeStandalone));
                    OnPropertyChanged(nameof(CanChangeEpisodeChapter));
                    OnPropertyChanged(nameof(CanExportFullNovel));
                }
            }
            finally
            {
                _suppressAutoSave = false;
            }
        }
        else if (!sameNovel && (SelectedNovel == sourceNovelVm || SelectedNovel == targetNovelVm))
        {
            // Keep CurrentEpisodes list in sync if the currently open novel gained/lost an episode
            RefreshCurrentEpisodesCollectionFromCache();
        }

        var targetKey = ExplorerTreeNodeViewModel.BuildEpisodeKey(episode);
        RebuildExplorerTree(wasSelected ? targetKey : null);
        if (wasSelected)
        {
            // Refresh illustration absolute paths since the episode directory moved
            RefreshCurrentIllustrationsPaths();
        }

        var destDesc = targetNovelVm is null
            ? loc.Get("Common.StandaloneStories")
            : string.IsNullOrWhiteSpace(normalizedChapterId)
                ? loc.Format("Status.MoveDestUncategorized", targetNovelVm.DisplayTitle)
                : loc.Format("Status.MoveDestChapter", targetNovelVm.DisplayTitle, newChapterTitle);
        StatusMessage = loc.Format("Status.StoryMoved", episode.DisplayTitle, destDesc);
        RelayCommand.RaiseCanExecuteChanged();
    }

    private void RefreshCurrentEpisodesCollectionFromCache()
    {
        if (SelectedNovel is null) return;
        var novel = SelectedNovel.Model;
        var cached = GetOrLoadCachedEpisodes(novel);
        var prevSelectedId = SelectedEpisode?.Id;
        CurrentEpisodes.Clear();
        foreach (var ep in cached)
        {
            var chName = string.IsNullOrWhiteSpace(ep.ChapterId)
                ? LocalizationService.Instance.Get("Common.Uncategorized")
                : novel.Chapters.FirstOrDefault(c => c.Id == ep.ChapterId)?.DisplayTitle ?? LocalizationService.Instance.Get("Common.Uncategorized");
            CurrentEpisodes.Add(new EpisodeItemViewModel(ep, chName));
        }
        if (prevSelectedId is not null)
        {
            var match = CurrentEpisodes.FirstOrDefault(e => e.Id == prevSelectedId);
            if (match is not null)
            {
                _suppressAutoSave = true;
                try { _selectedEpisode = match; OnPropertyChanged(nameof(SelectedEpisode)); }
                finally { _suppressAutoSave = false; }
            }
        }
    }

    private void RefreshCurrentIllustrationsPaths()
    {
        foreach (var slot in CurrentIllustrations)
        {
            slot.RefreshVersions();
        }
    }

    public void CreateStandaloneEpisode()
    {
        SaveCurrentEpisodeIfDirty();
        SaveCurrentNovelIfDirty();

        var nextNum = _standaloneEpisodes.Count == 0 ? 1 : _standaloneEpisodes.Max(e => e.EpisodeNumber) + 1;
        var nextSortOrder = _standaloneEpisodes.Count == 0 ? 0 : _standaloneEpisodes.Max(e => e.SortOrder ?? (_standaloneEpisodes.Count - 1)) + 1;
        var loc = LocalizationService.Instance;
        var ep = new NovelEpisode
        {
            NovelId = string.Empty,
            ChapterId = string.Empty,
            EpisodeNumber = nextNum,
            SortOrder = nextSortOrder,
            Title = loc.Format("Default.NewStandaloneTitle", nextNum),
            TargetWordCount = Settings.DefaultEpisodeWordCount
        };
        Repository.SaveEpisode(null, ep);
        _standaloneEpisodes.Add(ep);

        var vm = new EpisodeItemViewModel(ep, loc.Get("Common.Standalone"));
        _suppressAutoSave = true;
        try
        {
            SelectedNovel = null;
        }
        finally
        {
            _suppressAutoSave = false;
        }

        SelectedEpisode = vm;
        RebuildExplorerTree(ExplorerTreeNodeViewModel.BuildEpisodeKey(ep));
        ActiveTab = "Writing";
        StatusMessage = loc.Format("Status.StandaloneCreated", ep.DisplayTitle);
        RelayCommand.RaiseCanExecuteChanged();
    }

    public void DuplicateEpisode(EpisodeItemViewModel targetVm)
    {
        if (targetVm is null) return;

        var src = targetVm.Model;
        var isCurrent = SelectedEpisode is not null && ReferenceEquals(SelectedEpisode.Model, src);
        if (isCurrent)
        {
            SaveCurrentEpisodeIfDirty();
        }

        var ownerNovel = GetRealOwnerNovel(src);
        Repository.EnsureEpisodeBodyLoaded(ownerNovel, src);

        var loc = LocalizationService.Instance;
        if (ownerNovel is null)
        {
            var nextStandaloneNum = _standaloneEpisodes.Count == 0 ? 1 : _standaloneEpisodes.Max(e => e.EpisodeNumber) + 1;
            var standaloneCopy = new NovelEpisode
            {
                NovelId = string.Empty,
                ChapterId = string.Empty,
                EpisodeNumber = nextStandaloneNum,
                Title = loc.Format("Common.CopySuffix", src.DisplayTitle),
                OutlineMemo = src.OutlineMemo,
                BodyText = src.BodyText,
                Summary = src.Summary,
                KeyEventsAndChanges = src.KeyEventsAndChanges,
                TargetWordCount = src.TargetWordCount,
                Status = EpisodeStatus.Drafting
            };
            Repository.SaveEpisode(null, standaloneCopy);
            _standaloneEpisodes.Insert(0, standaloneCopy);
            RebuildExplorerTree();
            StatusMessage = loc.Format("Status.StandaloneDuplicated", standaloneCopy.DisplayTitle);
            return;
        }

        var cached = GetOrLoadCachedEpisodes(ownerNovel);
        var nextNum = cached.Count == 0 ? 1 : cached.Max(e => e.EpisodeNumber) + 1;
        var copy = new NovelEpisode
        {
            NovelId = ownerNovel.Id,
            ChapterId = src.ChapterId,
            EpisodeNumber = nextNum,
            Title = loc.Format("Common.CopySuffix", src.DisplayTitle),
            OutlineMemo = src.OutlineMemo,
            BodyText = src.BodyText,
            Summary = src.Summary,
            KeyEventsAndChanges = src.KeyEventsAndChanges,
            TargetWordCount = src.TargetWordCount,
            Status = EpisodeStatus.Drafting
        };
        Repository.SaveEpisode(ownerNovel, copy);
        cached.Add(copy);

        if (SelectedNovel is not null && string.Equals(SelectedNovel.Id, ownerNovel.Id, StringComparison.Ordinal))
        {
            var chTitle = string.IsNullOrWhiteSpace(copy.ChapterId)
                ? loc.Get("Common.Uncategorized")
                : ownerNovel.Chapters.FirstOrDefault(c => c.Id == copy.ChapterId)?.DisplayTitle ?? loc.Get("Common.Uncategorized");
            CurrentEpisodes.Add(new EpisodeItemViewModel(copy, chTitle));
        }

        RebuildExplorerTree();
        StatusMessage = loc.Format("Status.StoryDuplicated", copy.DisplayTitle);
    }

    public void DeleteEpisode(EpisodeItemViewModel targetVm, bool skipConfirmation = false)
    {
        if (targetVm is null) return;
        var ownerNovelCheck = GetRealOwnerNovel(targetVm.Model);
        if (ownerNovelCheck is not null && IsNovelLockedByBatch(ownerNovelCheck.Id)) return;
        var label = targetVm.Model.IsStandalone
            ? targetVm.DisplayTitle
            : $"{targetVm.EpisodeLabel} {targetVm.DisplayTitle}";
        if (!skipConfirmation)
        {
            var res = MessageBox.Show(
                LocalizationService.Instance.Format("Dialog.DeleteStory.Body", label),
                LocalizationService.Instance.Get("Dialog.DeleteStory.Title"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (res != MessageBoxResult.Yes) return;
        }

        var ownerNovel = GetRealOwnerNovel(targetVm.Model);
        var wasSelected = SelectedEpisode is not null && ReferenceEquals(SelectedEpisode.Model, targetVm.Model);
        Repository.DeleteEpisode(ownerNovel, targetVm.Model);

        if (ownerNovel is null)
        {
            _standaloneEpisodes.RemoveAll(e => ReferenceEquals(e, targetVm.Model) || e.Id == targetVm.Id);
            if (wasSelected)
            {
                _isCurrentEpisodeDirty = false;
                _suppressAutoSave = true;
                try
                {
                    SelectedEpisode = _standaloneEpisodes.Count > 0
                        ? FindOrCreateEpisodeVmForTree(_standaloneEpisodes[0], LocalizationService.Instance.Get("Common.Standalone"))
                        : null;
                }
                finally
                {
                    _suppressAutoSave = false;
                }
            }
        }
        else
        {
            if (_episodesByNovelId.TryGetValue(ownerNovel.Id, out var cached))
            {
                cached.RemoveAll(e => ReferenceEquals(e, targetVm.Model) || e.Id == targetVm.Id);
            }

            if (SelectedNovel is not null && string.Equals(SelectedNovel.Id, ownerNovel.Id, StringComparison.Ordinal))
            {
                var inCurrent = CurrentEpisodes.FirstOrDefault(e => ReferenceEquals(e.Model, targetVm.Model) || e.Id == targetVm.Id);
                if (wasSelected)
                {
                    _isCurrentEpisodeDirty = false;
                    _suppressAutoSave = true;
                    try
                    {
                        if (inCurrent is not null) CurrentEpisodes.Remove(inCurrent);
                        SelectedEpisode = CurrentEpisodes.FirstOrDefault();
                    }
                    finally
                    {
                        _suppressAutoSave = false;
                    }
                }
                else if (inCurrent is not null)
                {
                    CurrentEpisodes.Remove(inCurrent);
                }
            }
        }

        UpdatePendingCandidatesCountFast();
        if (IsBibleActive)
        {
            RefreshPendingCandidates();
        }
        RebuildExplorerTree();
        StatusMessage = LocalizationService.Instance.Format("Status.StoryDeleted", targetVm.DisplayTitle);
    }

    public void DeleteNovel(NovelItemViewModel targetVm, bool skipConfirmation = false)
    {
        if (targetVm is null || IsNovelLockedByBatch(targetVm.Id)) return;
        if (!skipConfirmation)
        {
            var res = MessageBox.Show(
                LocalizationService.Instance.Format("Dialog.DeleteNovel.Body", targetVm.DisplayTitle),
                LocalizationService.Instance.Get("Dialog.DeleteNovel.Title"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (res != MessageBoxResult.Yes) return;
        }

        var wasSelected = SelectedNovel == targetVm;
        Repository.DeleteNovel(targetVm.Model);
        _episodesByNovelId.Remove(targetVm.Id);
        _hiddenNovelIds.Remove(targetVm.Id);

        if (wasSelected)
        {
            _isCurrentNovelDirty = false;
            _isCurrentEpisodeDirty = false;
            _suppressAutoSave = true;
            try
            {
                Novels.Remove(targetVm);
                SelectedNovel = Novels.FirstOrDefault(n => !_hiddenNovelIds.Contains(n.Id));
                if (SelectedNovel is null)
                {
                    SelectedEpisode = _standaloneEpisodes.Count > 0
                        ? FindOrCreateEpisodeVmForTree(_standaloneEpisodes[0], LocalizationService.Instance.Get("Common.Standalone"))
                        : null;
                }
            }
            finally
            {
                _suppressAutoSave = false;
            }
        }
        else
        {
            Novels.Remove(targetVm);
        }

        RebuildExplorerTree();
        StatusMessage = LocalizationService.Instance.Format("Status.NovelDeleted", targetVm.DisplayTitle);
    }

    public async Task<NovelItemViewModel?> DuplicateNovelAsync(
        NovelItemViewModel? sourceVm,
        Action<string, string>? copyFileAction = null,
        Action<IEnumerable<ReferenceAsset>>? saveAssetsAction = null,
        Action<NovelProject, IReadOnlyList<NovelEpisode>>? saveNovelAction = null,
        Action<NovelProject, NovelEpisode>? saveEpisodeAction = null)
    {
        if (sourceVm is null || !IsMainWindow || IsNovelDetached(sourceVm.Id) || IsNovelLockedByBatch(sourceVm.Id))
        {
            return null;
        }

        var loc = LocalizationService.Instance;

        if (IsBusy || IsSendingConsultation || (_windowCoordinator?.IsAnyWindowBusy ?? false))
        {
            var busyMsg = loc.Get("Dialog.DuplicateNovelBlockedBusy.Body");
            StatusMessage = loc.Format("Status.NovelDuplicateFailed", busyMsg);
            ShowErrorDialogHandler?.Invoke(loc.Get("Dialog.DuplicateNovelFailed.Title"), busyMsg);
            return null;
        }

        // Flush any unsaved edits on the source novel before starting duplication; abort if saving fails.
        try
        {
            SaveBeforeDuplicateTestHook?.Invoke();

            if (SelectedEpisode is not null &&
                !SelectedEpisode.Model.IsStandalone &&
                string.Equals(SelectedEpisode.Model.NovelId, sourceVm.Id, StringComparison.Ordinal) &&
                _isCurrentEpisodeDirty)
            {
                SaveCurrentEpisode(showStatus: false);
            }

            if (SelectedNovel is not null &&
                string.Equals(SelectedNovel.Id, sourceVm.Id, StringComparison.Ordinal) &&
                _isCurrentNovelDirty)
            {
                SaveCurrentNovel(showStatus: false);
            }
        }
        catch (Exception ex)
        {
            StatusMessage = loc.Format("Status.NovelDuplicateFailed", ex.Message);
            ShowErrorDialogHandler?.Invoke(
                loc.Get("Dialog.DuplicateNovelFailed.Title"),
                loc.Format("Dialog.DuplicateNovelFailed.Body", ex.Message));
            return null;
        }

        var sourceEpisodes = GetOrLoadCachedEpisodes(sourceVm.Model);
        var existingTitles = Novels
            .Select(n => string.IsNullOrWhiteSpace(n.Model.Title) ? n.DisplayTitle : n.Model.Title)
            .ToList();

        NovelDuplicationResult? result = null;
        try
        {
            await RunBusyAsync(loc.Format("Status.NovelDuplicating", sourceVm.DisplayTitle), async ct =>
            {
                result = await NovelDuplicationService.DuplicateNovelAsync(
                    Paths,
                    Repository,
                    sourceVm.Model,
                    sourceEpisodes,
                    existingTitles,
                    ct,
                    copyFileAction,
                    saveAssetsAction,
                    saveNovelAction,
                    saveEpisodeAction);
            });
        }
        catch (OperationCanceledException)
        {
            StatusMessage = loc.Get("Main.Status.Canceled");
            return null;
        }

        if (result is null || !result.Success || result.DuplicatedNovel is null)
        {
            var errMsg = result?.ErrorMessage ?? string.Empty;
            StatusMessage = loc.Format("Status.NovelDuplicateFailed", errMsg);
            ShowErrorDialogHandler?.Invoke(
                loc.Get("Dialog.DuplicateNovelFailed.Title"),
                loc.Format("Dialog.DuplicateNovelFailed.Body", errMsg));
            return null;
        }

        var duplicatedNovel = result.DuplicatedNovel;
        var duplicatedVm = new NovelItemViewModel(duplicatedNovel);
        var sourceIdx = Novels.IndexOf(sourceVm);
        if (sourceIdx >= 0 && sourceIdx + 1 <= Novels.Count)
        {
            Novels.Insert(sourceIdx + 1, duplicatedVm);
        }
        else
        {
            Novels.Add(duplicatedVm);
        }

        _episodesByNovelId[duplicatedNovel.Id] = result.DuplicatedEpisodes;

        if (result.AddedReferenceAssets.Count > 0)
        {
            foreach (var asset in result.AddedReferenceAssets)
            {
                ReferenceAssets.Add(new ReferenceAssetViewModel(asset, Paths));
            }
            _assetsCollectionsDirty = true;
            RefreshFilteredReferenceAssets();
            RebuildSelectedSlotReferenceOptions();
            _windowCoordinator?.NotifyReferenceAssetsChanged(WindowId);
        }

        RebuildNovelScopeOptions();
        RebuildExplorerTree();
        SyncTreeStateToSettings();
        PersistAppearanceSettings();
        RelayCommand.RaiseCanExecuteChanged();
        StatusMessage = loc.Format("Status.NovelDuplicated", duplicatedVm.DisplayTitle);
        return duplicatedVm;
    }

    public void AddChapterToNovel(NovelItemViewModel novelVm)
    {
        if (novelVm is null) return;
        if (novelVm == SelectedNovel)
        {
            AddChapter();
            return;
        }

        var novel = novelVm.Model;
        NovelStructureOrder.EnsureChapterNumbersInitialized(novel);
        var nextOrder = novel.Chapters.Count;
        var nextChapterNum = novel.Chapters.Count == 0 ? 1 : novel.Chapters.Max(c => c.EffectiveChapterNumber) + 1;
        var ch = new NovelChapter { Order = nextOrder, ChapterNumber = nextChapterNum, Title = string.Empty };
        novel.Chapters.Add(ch);
        var episodes = GetOrLoadCachedEpisodes(novel);
        Repository.SaveNovel(novel, episodes);
        RebuildExplorerTree();
        StatusMessage = LocalizationService.Instance.Format("Status.ChapterAddedToNovel", novelVm.DisplayTitle, ch.DisplayTitle);
    }

    public void DeleteChapterFromNovel(NovelItemViewModel novelVm, ChapterItemViewModel chapterVm)
    {
        if (novelVm is null || chapterVm is null) return;
        if (novelVm == SelectedNovel)
        {
            SelectedChapterForManagement = CurrentChapters.FirstOrDefault(c => c.Id == chapterVm.Id);
            DeleteSelectedChapter();
            return;
        }

        var novel = novelVm.Model;
        if (novel.Chapters.Count <= 1)
        {
            MessageBox.Show(
                LocalizationService.Instance.Get("Dialog.DeleteChapter.MinOneBody"),
                LocalizationService.Instance.Get("Dialog.DeleteChapter.MinOneTitle"),
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var fallback = novel.Chapters.First(c => c.Id != chapterVm.Id);
        var episodes = GetOrLoadCachedEpisodes(novel);
        foreach (var ep in episodes.Where(e => e.ChapterId == chapterVm.Id))
        {
            ep.ChapterId = fallback.Id;
            Repository.SaveEpisode(novel, ep);
        }

        novel.Chapters.RemoveAll(c => c.Id == chapterVm.Id);
        for (var i = 0; i < novel.Chapters.Count; i++)
        {
            novel.Chapters[i].Order = i;
        }
        Repository.SaveNovel(novel, episodes);
        RebuildExplorerTree();
        StatusMessage = LocalizationService.Instance.Format("Status.ChapterDeleted", chapterVm.DisplayTitle, fallback.DisplayTitle);
    }

    private void CreateEpisodeForTreeNode(ExplorerTreeNodeViewModel? node)
    {
        if (node is null)
        {
            if (SelectedNovel is not null) CreateNewEpisode();
            else CreateStandaloneEpisode();
            return;
        }

        switch (node.Kind)
        {
            case ExplorerNodeKind.StandaloneRoot:
                CreateStandaloneEpisode();
                break;

            case ExplorerNodeKind.UncategorizedGroup when node.Novel is not null:
                if (SelectedNovel != node.Novel) SelectedNovel = node.Novel;
                CreateNewEpisodeInChapter(string.Empty);
                break;

            case ExplorerNodeKind.Chapter when node.Novel is not null && node.Chapter is not null:
                if (SelectedNovel != node.Novel) SelectedNovel = node.Novel;
                CreateNewEpisodeInChapter(node.Chapter.Id);
                break;

            case ExplorerNodeKind.Episode:
                if (node.Novel is not null)
                {
                    if (SelectedNovel != node.Novel) SelectedNovel = node.Novel;
                    CreateNewEpisodeInChapter(node.Chapter?.Id ?? string.Empty);
                }
                else
                {
                    CreateStandaloneEpisode();
                }
                break;

            case ExplorerNodeKind.Novel when node.Novel is not null:
                if (SelectedNovel != node.Novel) SelectedNovel = node.Novel;
                CreateNewEpisode();
                break;

            default:
                if (SelectedNovel is not null) CreateNewEpisode();
                else CreateStandaloneEpisode();
                break;
        }
    }

    private void OpenFolderForTreeNode(ExplorerTreeNodeViewModel? node)
    {
        if (node is null) return;
        switch (node.Kind)
        {
            case ExplorerNodeKind.Novel when node.Novel is not null:
                if (node.Novel == SelectedNovel) SaveCurrentNovelIfDirty();
                OpenFolderInExplorer(Paths.GetNovelDirectory(node.Novel.Model.FolderName));
                break;
            case ExplorerNodeKind.StandaloneRoot:
                OpenFolderInExplorer(Paths.StandaloneEpisodesDirectory);
                break;
            case ExplorerNodeKind.Episode when node.Episode is not null:
                if (SelectedEpisode is not null && ReferenceEquals(SelectedEpisode.Model, node.Episode.Model))
                {
                    SaveCurrentEpisodeIfDirty();
                }
                var ownerFolder = node.Episode.Model.IsStandalone ? null : node.Novel?.Model.FolderName;
                if (!string.IsNullOrWhiteSpace(node.Episode.Model.FolderName))
                {
                    OpenFolderInExplorer(Paths.GetEpisodeDirectory(ownerFolder, node.Episode.Model.FolderName));
                }
                break;
        }
    }

    public List<ChapterChoiceOption> BuildChapterChoicesForNovel(NovelProject? novel)
    {
        var loc = LocalizationService.Instance;
        var list = new List<ChapterChoiceOption>();
        if (novel is null)
        {
            list.Add(new ChapterChoiceOption { Id = string.Empty, DisplayTitle = loc.Get("Common.StandaloneParen") });
            return list;
        }

        list.Add(new ChapterChoiceOption { Id = string.Empty, DisplayTitle = loc.Get("Common.UncategorizedParen") });
        foreach (var ch in NovelStructureOrder.OrderChapters(novel))
        {
            var label = string.IsNullOrWhiteSpace(ch.Title) || string.Equals(ch.Title.Trim(), ch.ChapterLabel, StringComparison.Ordinal)
                ? ch.ChapterLabel
                : $"{ch.ChapterLabel} {ch.Title.Trim()}";
            list.Add(new ChapterChoiceOption { Id = ch.Id, DisplayTitle = label });
        }
        return list;
    }

    private string? _chapterChoicesNovelKey;

    private void EnsureEpisodeChapterChoicesUpToDate()
    {
        var key = IsSelectedEpisodeStandalone ? "__STANDALONE__" : (SelectedNovel?.Id ?? "__NONE__");
        if (!string.Equals(_chapterChoicesNovelKey, key, StringComparison.Ordinal) || EpisodeChapterChoices.Count == 0)
        {
            RebuildEpisodeChapterChoices();
        }
    }

    private void RebuildEpisodeChapterChoices()
    {
        var novel = IsSelectedEpisodeStandalone ? null : SelectedNovel?.Model;
        _chapterChoicesNovelKey = IsSelectedEpisodeStandalone ? "__STANDALONE__" : (SelectedNovel?.Id ?? "__NONE__");

        _isUpdatingChapterChoices = true;
        try
        {
            EpisodeChapterChoices.Clear();
            foreach (var opt in BuildChapterChoicesForNovel(novel))
            {
                EpisodeChapterChoices.Add(opt);
            }
        }
        finally
        {
            _isUpdatingChapterChoices = false;
        }
        OnPropertyChanged(nameof(EpisodeChapterId));
        if (IsBatchActive)
        {
            RefreshBatchTargetChapterOptions();
        }
    }

    private void NotifyTreeNodeUpdatedForEpisode(NovelEpisode ep)
    {
        var key = ExplorerTreeNodeViewModel.BuildEpisodeKey(ep);
        if (_treeNodeByKey.TryGetValue(key, out var node))
        {
            node.NotifyDisplayChanged();
        }
    }

    private void NotifyTreeNodeUpdatedForNovel(NovelProject novel)
    {
        var key = ExplorerTreeNodeViewModel.BuildNovelKey(novel.Id);
        if (_treeNodeByKey.TryGetValue(key, out var node))
        {
            node.NotifyDisplayChanged();
        }
    }

    private NovelProject? GetRealOwnerNovel(NovelEpisode? episode)
    {
        if (episode is null || episode.IsStandalone)
        {
            return null;
        }
        if (SelectedNovel is not null && string.Equals(SelectedNovel.Id, episode.NovelId, StringComparison.Ordinal))
        {
            return SelectedNovel.Model;
        }
        return Novels.FirstOrDefault(n => string.Equals(n.Id, episode.NovelId, StringComparison.Ordinal))?.Model;
    }

    private NovelProject GetEffectiveNovelContext(NovelEpisode? episode)
    {
        var real = GetRealOwnerNovel(episode);
        if (real is not null)
        {
            return real;
        }
        if (SelectedNovel is not null && (episode is null || !episode.IsStandalone))
        {
            return SelectedNovel.Model;
        }
        return NovelProject.CreateStandaloneContext(episode ?? new NovelEpisode { Title = LocalizationService.Instance.Get("Common.StandaloneStories") }, Settings);
    }
}
