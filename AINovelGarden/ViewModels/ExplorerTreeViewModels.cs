using System.Collections.ObjectModel;
using AINovelGarden.Infrastructure;
using AINovelGarden.Models;

namespace AINovelGarden.ViewModels;

public enum ExplorerNodeKind
{
    Novel,
    Chapter,
    UncategorizedGroup,
    StandaloneRoot,
    Episode
}

public enum ExplorerDropPosition
{
    None,
    InsertBefore,
    InsertAfter,
    DropInto
}

public sealed class ExplorerTreeNodeViewModel : ObservableObject
{
    private readonly Action<ExplorerTreeNodeViewModel, bool>? _onExpandedChanged;
    private bool _isExpanded;
    private bool _isSelected;
    private bool _isEditingCurrent;
    private bool _isContextTarget;
    private ExplorerDropPosition _dropIndicator = ExplorerDropPosition.None;

    public string Key { get; }
    public ExplorerNodeKind Kind { get; }
    public ExplorerTreeNodeViewModel? Parent { get; set; }
    public ObservableCollection<ExplorerTreeNodeViewModel> Children { get; } = [];

    public NovelItemViewModel? Novel { get; }
    public ChapterItemViewModel? Chapter { get; }
    public EpisodeItemViewModel? Episode { get; }

    public ExplorerTreeNodeViewModel(
        string key,
        ExplorerNodeKind kind,
        NovelItemViewModel? novel = null,
        ChapterItemViewModel? chapter = null,
        EpisodeItemViewModel? episode = null,
        Action<ExplorerTreeNodeViewModel, bool>? onExpandedChanged = null)
    {
        Key = key;
        Kind = kind;
        Novel = novel;
        Chapter = chapter;
        Episode = episode;
        _onExpandedChanged = onExpandedChanged;
    }

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (SetProperty(ref _isExpanded, value))
            {
                _onExpandedChanged?.Invoke(this, value);
            }
        }
    }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    public bool IsEditingCurrent
    {
        get => _isEditingCurrent;
        set => SetProperty(ref _isEditingCurrent, value);
    }

    public bool IsContextTarget
    {
        get => _isContextTarget;
        set => SetProperty(ref _isContextTarget, value);
    }

    public ExplorerDropPosition DropIndicator
    {
        get => _dropIndicator;
        set
        {
            if (SetProperty(ref _dropIndicator, value))
            {
                OnPropertyChanged(nameof(IsDropInsertBefore));
                OnPropertyChanged(nameof(IsDropInsertAfter));
                OnPropertyChanged(nameof(IsDropInto));
            }
        }
    }

    public bool IsDropInsertBefore => _dropIndicator == ExplorerDropPosition.InsertBefore;
    public bool IsDropInsertAfter => _dropIndicator == ExplorerDropPosition.InsertAfter;
    public bool IsDropInto => _dropIndicator == ExplorerDropPosition.DropInto;

    public void SetExpandedSilent(bool expanded)
    {
        if (_isExpanded != expanded)
        {
            _isExpanded = expanded;
            OnPropertyChanged(nameof(IsExpanded));
        }
    }

    public void SetSelectedSilent(bool selected)
    {
        if (_isSelected != selected)
        {
            _isSelected = selected;
            OnPropertyChanged(nameof(IsSelected));
        }
    }

    public string Icon => Kind switch
    {
        ExplorerNodeKind.Novel => "📚",
        ExplorerNodeKind.Chapter => "📑",
        ExplorerNodeKind.UncategorizedGroup => "📂",
        ExplorerNodeKind.StandaloneRoot => "📄",
        ExplorerNodeKind.Episode => Episode?.Model.IsStandalone == true ? "📝" : "📃",
        _ => "•"
    };

    public string DisplayTitle => Kind switch
    {
        ExplorerNodeKind.Novel => Novel?.DisplayTitle ?? "(無題の作品)",
        ExplorerNodeKind.Chapter => FormatChapterNodeTitle(Chapter),
        ExplorerNodeKind.UncategorizedGroup => "未分類（章なし）",
        ExplorerNodeKind.StandaloneRoot => "未所属の話",
        ExplorerNodeKind.Episode => FormatEpisodeNodeTitle(Episode),
        _ => string.Empty
    };

    private static string FormatChapterNodeTitle(ChapterItemViewModel? chapter)
    {
        if (chapter is null) return "章";
        var rawTitle = chapter.Title?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(rawTitle) ||
            string.Equals(rawTitle, chapter.ChapterLabel, StringComparison.Ordinal))
        {
            return chapter.ChapterLabel;
        }
        return $"{chapter.ChapterLabel} {rawTitle}";
    }

    private static string FormatEpisodeNodeTitle(EpisodeItemViewModel? episode)
    {
        if (episode is null) return "(無題)";
        if (episode.Model.IsStandalone) return episode.DisplayTitle;
        var rawTitle = episode.Model.Title?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(rawTitle))
        {
            return episode.DisplayTitle;
        }
        if (string.Equals(rawTitle, episode.EpisodeLabel, StringComparison.Ordinal))
        {
            return episode.EpisodeLabel;
        }
        return $"{episode.EpisodeLabel} {episode.DisplayTitle}";
    }

    public string BadgeText => Kind switch
    {
        ExplorerNodeKind.Novel => $"{CountEpisodesRecursive()}話",
        ExplorerNodeKind.Chapter => $"{Children.Count}話",
        ExplorerNodeKind.UncategorizedGroup => $"{Children.Count}話",
        ExplorerNodeKind.StandaloneRoot => $"{Children.Count}話",
        ExplorerNodeKind.Episode => Episode?.WordCountText ?? string.Empty,
        _ => string.Empty
    };

    public string SecondaryText => Kind switch
    {
        ExplorerNodeKind.Episode when Episode is not null =>
            $"{Episode.StatusDisplayName}・{Episode.UpdatedAt:MM/dd HH:mm}",
        _ => string.Empty
    };

    public bool HasSecondaryText => !string.IsNullOrEmpty(SecondaryText);
    public bool IsNovelNode => Kind == ExplorerNodeKind.Novel;
    public bool IsChapterNode => Kind == ExplorerNodeKind.Chapter;
    public bool IsUncategorizedNode => Kind == ExplorerNodeKind.UncategorizedGroup;
    public bool IsStandaloneRootNode => Kind == ExplorerNodeKind.StandaloneRoot;
    public bool IsEpisodeNode => Kind == ExplorerNodeKind.Episode;
    public bool IsStandaloneEpisode => IsEpisodeNode && Episode?.Model.IsStandalone == true;
    public bool CanUnassignChapter =>
        IsEpisodeNode && Episode is not null && !Episode.Model.IsStandalone && !string.IsNullOrWhiteSpace(Episode.Model.ChapterId);
    public bool CanUnassignNovel =>
        IsEpisodeNode && Episode is not null && !Episode.Model.IsStandalone;

    public string ToolTipText => Kind switch
    {
        ExplorerNodeKind.Novel => $"{DisplayTitle}（右クリックで操作）",
        ExplorerNodeKind.Chapter when Chapter is not null => $"{DisplayTitle}（ドラッグで並べ替え・右クリックで管理）",
        ExplorerNodeKind.Chapter => $"{DisplayTitle}（右クリックで話の追加・管理）",
        ExplorerNodeKind.UncategorizedGroup => "作品には所属するが、どの章にも所属していない話",
        ExplorerNodeKind.StandaloneRoot => "どの作品にも所属しない独立した話（執筆・AI・挿絵・プレビュー・出力に対応）",
        ExplorerNodeKind.Episode when Episode is not null =>
            $"{DisplayTitle}\n{Episode.StatusDisplayName} / {Episode.WordCountText}\n右クリックで所属変更・解除・複製・削除",
        _ => DisplayTitle
    };

    public int CountEpisodesRecursive()
    {
        if (Kind == ExplorerNodeKind.Episode)
        {
            return 1;
        }

        var count = 0;
        foreach (var child in Children)
        {
            count += child.CountEpisodesRecursive();
        }
        return count;
    }

    public void NotifyDisplayChanged()
    {
        OnPropertyChanged(nameof(Icon));
        OnPropertyChanged(nameof(DisplayTitle));
        OnPropertyChanged(nameof(BadgeText));
        OnPropertyChanged(nameof(SecondaryText));
        OnPropertyChanged(nameof(HasSecondaryText));
        OnPropertyChanged(nameof(ToolTipText));
        OnPropertyChanged(nameof(IsStandaloneEpisode));
        OnPropertyChanged(nameof(CanUnassignChapter));
        OnPropertyChanged(nameof(CanUnassignNovel));
    }

    public static string BuildNovelKey(string novelId) => $"novel:{novelId}";
    public static string BuildChapterKey(string novelId, string chapterId) => $"chapter:{novelId}:{chapterId}";
    public static string BuildUncategorizedKey(string novelId) => $"uncategorized:{novelId}";
    public const string StandaloneRootKey = "standalone-root";
    public static string BuildEpisodeKey(NovelEpisode ep) =>
        ep.IsStandalone ? $"standalone:{ep.Id}" : $"episode:{ep.NovelId}:{ep.Id}";
}

public sealed class ChapterChoiceOption
{
    public string Id { get; init; } = string.Empty;
    public string DisplayTitle { get; init; } = string.Empty;
    public bool IsUncategorized => string.IsNullOrEmpty(Id);
}

public sealed class NovelVisibilityItemViewModel : ObservableObject
{
    private bool _isVisible;

    public NovelItemViewModel Novel { get; }
    public int EpisodeCount { get; }
    public bool IsEpisodeCountKnown { get; }

    public NovelVisibilityItemViewModel(NovelItemViewModel novel, bool isVisible, int? episodeCount)
    {
        Novel = novel;
        _isVisible = isVisible;
        IsEpisodeCountKnown = episodeCount.HasValue;
        EpisodeCount = episodeCount ?? 0;
    }

    public string NovelId => Novel.Id;
    public string DisplayTitle => Novel.DisplayTitle;
    public string Genre => string.IsNullOrWhiteSpace(Novel.Genre) ? "ジャンル未設定" : Novel.Genre;
    public string UpdatedAtText => Novel.UpdatedAt.ToString("yyyy/MM/dd HH:mm");
    public string EpisodeCountText => IsEpisodeCountKnown ? $"{EpisodeCount}話" : "非表示（未読込）";

    public bool IsVisible
    {
        get => _isVisible;
        set => SetProperty(ref _isVisible, value);
    }
}
