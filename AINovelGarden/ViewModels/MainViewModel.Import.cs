using System.Windows.Input;
using AINovelGarden.Infrastructure;
using AINovelGarden.Models;
using AINovelGarden.Services;

namespace AINovelGarden.ViewModels;

public sealed class NovelImportDialogOutput
{
    public ImportDestinationKind DestinationKind { get; init; }
    public NovelProject? TargetNovel { get; init; }
    public string? TargetChapterId { get; init; }
    public string NovelTitle { get; init; } = string.Empty;
    public string Author { get; init; } = string.Empty;
    public List<ImportedEpisodeDraft> Drafts { get; init; } = [];
    public bool InitialLockAllParagraphs { get; init; } = true;
}

public sealed partial class MainViewModel
{
    public Func<ImportDestinationContext, IReadOnlyList<NovelProject>, NovelImportDialogOutput?>? ShowNovelImportDialogHandler { get; set; }

    public ICommand ImportNovelFromContextNodeCommand { get; private set; } = null!;

    private void InitializeNovelImportCommands()
    {
        ImportNovelFromContextNodeCommand = new RelayCommand(
            p => ImportNovelFromContextNode(p as ExplorerTreeNodeViewModel),
            p => !IsBusy && CanImportIntoContextNode(p as ExplorerTreeNodeViewModel));
    }

    private bool CanImportIntoContextNode(ExplorerTreeNodeViewModel? contextNode)
    {
        if (contextNode is null)
        {
            return IsMainWindow;
        }

        if (contextNode.Kind == ExplorerNodeKind.StandaloneRoot)
        {
            return IsMainWindow;
        }

        var nodeNovelId = contextNode.Novel?.Id;
        if (!string.IsNullOrWhiteSpace(nodeNovelId) && IsNovelLockedByBatch(nodeNovelId))
        {
            return false;
        }

        return true;
    }

    /// <summary>
    /// Resolves the initial import destination strictly from the right-clicked context node
    /// (never from the currently selected/editing item).
    /// </summary>
    public static ImportDestinationContext ResolveImportDestinationFromContextNode(ExplorerTreeNodeViewModel? contextNode)
    {
        if (contextNode is null)
        {
            return new ImportDestinationContext
            {
                Kind = ImportDestinationKind.NewNovel
            };
        }

        return contextNode.Kind switch
        {
            ExplorerNodeKind.Novel => new ImportDestinationContext
            {
                Kind = ImportDestinationKind.ExistingNovel,
                TargetNovelId = contextNode.Novel?.Id,
                TargetDisplayLabel = contextNode.DisplayTitle
            },
            ExplorerNodeKind.Chapter => new ImportDestinationContext
            {
                Kind = ImportDestinationKind.ExistingChapter,
                TargetNovelId = contextNode.Novel?.Id,
                TargetChapterId = contextNode.Chapter?.Id,
                TargetDisplayLabel = contextNode.DisplayTitle
            },
            ExplorerNodeKind.UncategorizedGroup => new ImportDestinationContext
            {
                Kind = ImportDestinationKind.ExistingNovelUncategorized,
                TargetNovelId = contextNode.Novel?.Id,
                TargetDisplayLabel = contextNode.DisplayTitle
            },
            ExplorerNodeKind.StandaloneRoot => new ImportDestinationContext
            {
                Kind = ImportDestinationKind.StandaloneEpisodes,
                TargetDisplayLabel = contextNode.DisplayTitle
            },
            _ => new ImportDestinationContext
            {
                Kind = ImportDestinationKind.NewNovel
            }
        };
    }

    public void ImportNovelFromContextNode(ExplorerTreeNodeViewModel? contextNode)
    {
        if (ShowNovelImportDialogHandler is null || IsBusy)
        {
            return;
        }

        var initialDestination = ResolveImportDestinationFromContextNode(contextNode);

        // Offer only novels hosted by this window that are not detached and not batch-locked
        var availableNovels = Novels
            .Where(n => (IsDetachedNovelWindow || !IsNovelDetached(n.Id)) && !IsNovelLockedByBatch(n.Id))
            .Select(n => n.Model)
            .ToList();

        var dialogOutput = ShowNovelImportDialogHandler(initialDestination, availableNovels);
        if (dialogOutput is null)
        {
            return;
        }

        ExecuteConfiguredNovelImport(dialogOutput);
    }

    public NovelImportExecutionResult ExecuteConfiguredNovelImport(NovelImportDialogOutput input)
    {
        var loc = LocalizationService.Instance;

        if (input.TargetNovel is not null && IsNovelLockedByBatch(input.TargetNovel.Id))
        {
            var err = loc.Get("Batch.Error.TargetNovelLocked");
            ShowErrorDialogHandler?.Invoke(loc.Get("Import.Window.Title"), err);
            return NovelImportExecutionResult.Failed(err);
        }

        SaveCurrentEpisodeIfDirty();
        SaveCurrentNovelIfDirty();

        IReadOnlyList<NovelEpisode>? existingTargetEpisodes = input.DestinationKind == ImportDestinationKind.StandaloneEpisodes
            ? _standaloneEpisodes
            : input.TargetNovel is not null
                ? GetOrLoadCachedEpisodes(input.TargetNovel)
                : null;

        var result = NovelImportService.ExecuteImport(
            Paths,
            Repository,
            Settings,
            input.DestinationKind,
            input.TargetNovel,
            input.TargetChapterId,
            input.NovelTitle,
            input.Author,
            input.Drafts,
            input.InitialLockAllParagraphs,
            existingTargetEpisodes);

        if (!result.Success)
        {
            var errMsg = result.ErrorMessage ?? loc.Get("Import.Error.Failed");
            ShowErrorDialogHandler?.Invoke(loc.Get("Import.Window.Title"), errMsg);
            StatusMessage = loc.Format("Main.Status.ErrorPrefix", errMsg);
            return result;
        }

        if (result.DestinationKind == ImportDestinationKind.StandaloneEpisodes)
        {
            _standaloneEpisodes.AddRange(result.ImportedEpisodes);
            _expandedNodeKeys.Add(ExplorerTreeNodeViewModel.StandaloneRootKey);

            var firstStandalone = result.ImportedEpisodes.FirstOrDefault();
            var selectKey = firstStandalone is not null
                ? ExplorerTreeNodeViewModel.BuildEpisodeKey(firstStandalone)
                : ExplorerTreeNodeViewModel.StandaloneRootKey;
            RebuildExplorerTree(selectKey);
            if (firstStandalone is not null)
            {
                SelectedEpisode = FindOrCreateEpisodeVmForTree(firstStandalone, loc.Get("Common.Standalone"));
            }

            StatusMessage = loc.Format("Status.ImportCompletedStandalone", result.ImportedEpisodes.Count);
            return result;
        }

        if (result.CreatedNewNovel && result.TargetNovel is not null)
        {
            var newNovel = result.TargetNovel;
            _episodesByNovelId[newNovel.Id] = result.ImportedEpisodes.ToList();
            var novelVm = new NovelItemViewModel(newNovel);
            Novels.Insert(0, novelVm);

            var novelKey = ExplorerTreeNodeViewModel.BuildNovelKey(newNovel.Id);
            _expandedNodeKeys.Add(novelKey);
            foreach (var ch in newNovel.Chapters)
            {
                _expandedNodeKeys.Add(ExplorerTreeNodeViewModel.BuildChapterKey(newNovel.Id, ch.Id));
            }

            var firstEp = result.ImportedEpisodes.FirstOrDefault();
            var selectKey = firstEp is not null
                ? ExplorerTreeNodeViewModel.BuildEpisodeKey(firstEp)
                : novelKey;

            SelectedNovel = novelVm;
            RebuildExplorerTree(selectKey);
            if (firstEp is not null)
            {
                var epVm = CurrentEpisodes.FirstOrDefault(e => string.Equals(e.Id, firstEp.Id, StringComparison.Ordinal));
                if (epVm is not null)
                {
                    SelectedEpisode = epVm;
                }
            }

            StatusMessage = loc.Format("Status.ImportCompletedNewNovel", newNovel.DisplayTitle, result.ImportedEpisodes.Count);
            return result;
        }

        if (result.TargetNovel is not null)
        {
            var targetNovel = result.TargetNovel;
            var cached = GetOrLoadCachedEpisodes(targetNovel);
            cached.AddRange(result.ImportedEpisodes);

            var novelVm = Novels.FirstOrDefault(n => string.Equals(n.Id, targetNovel.Id, StringComparison.Ordinal));
            novelVm?.NotifyChanged();

            var novelKey = ExplorerTreeNodeViewModel.BuildNovelKey(targetNovel.Id);
            _expandedNodeKeys.Add(novelKey);
            foreach (var ep in result.ImportedEpisodes)
            {
                var groupKey = string.IsNullOrWhiteSpace(ep.ChapterId)
                    ? ExplorerTreeNodeViewModel.BuildUncategorizedKey(targetNovel.Id)
                    : ExplorerTreeNodeViewModel.BuildChapterKey(targetNovel.Id, ep.ChapterId);
                _expandedNodeKeys.Add(groupKey);
            }

            if (SelectedNovel is not null && string.Equals(SelectedNovel.Id, targetNovel.Id, StringComparison.Ordinal))
            {
                LoadSelectedNovelWorkspace();
            }

            var firstEp = result.ImportedEpisodes.FirstOrDefault();
            var selectKey = firstEp is not null
                ? ExplorerTreeNodeViewModel.BuildEpisodeKey(firstEp)
                : novelKey;
            RebuildExplorerTree(selectKey);

            if (novelVm is not null && firstEp is not null)
            {
                SelectedNovel = novelVm;
                var epVm = CurrentEpisodes.FirstOrDefault(e => string.Equals(e.Id, firstEp.Id, StringComparison.Ordinal));
                if (epVm is not null)
                {
                    SelectedEpisode = epVm;
                }
            }

            StatusMessage = loc.Format("Status.ImportCompletedExisting", targetNovel.DisplayTitle, result.ImportedEpisodes.Count);
        }

        return result;
    }
}
