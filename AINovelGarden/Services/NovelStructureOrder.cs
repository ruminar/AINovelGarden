using AINovelGarden.Models;

namespace AINovelGarden.Services;

/// <summary>
/// Single source of truth for the official structural order of chapters and episodes
/// matching the left-pane explorer tree (independent from ChapterNumber / EpisodeNumber).
/// Used consistently across the TreeView, AI context handoff, Story Bible Markdown, and multi-format export.
/// </summary>
public static class NovelStructureOrder
{
    public static List<NovelChapter> OrderChapters(NovelProject novel) =>
        novel.Chapters
            .OrderBy(c => c.Order)
            .ThenBy(c => c.EffectiveChapterNumber)
            .ToList();

    public static List<NovelEpisode> OrderEpisodesInGroup(IEnumerable<NovelEpisode> episodes) =>
        episodes
            .OrderBy(e => e.SortOrder ?? int.MaxValue)
            .ThenBy(e => e.EpisodeNumber)
            .ThenBy(e => e.CreatedAt)
            .ToList();

    public static List<NovelEpisode> OrderEpisodes(NovelProject? novel, IEnumerable<NovelEpisode> episodes)
    {
        if (novel is null)
        {
            return OrderEpisodesInGroup(episodes);
        }

        var orderedChapters = OrderChapters(novel);
        var chapterRank = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < orderedChapters.Count; i++)
        {
            chapterRank[orderedChapters[i].Id] = i;
        }

        return episodes
            .OrderBy(e => !string.IsNullOrWhiteSpace(e.ChapterId) && chapterRank.TryGetValue(e.ChapterId, out var rank)
                ? rank
                : int.MaxValue)
            .ThenBy(e => e.SortOrder ?? int.MaxValue)
            .ThenBy(e => e.EpisodeNumber)
            .ThenBy(e => e.CreatedAt)
            .ToList();
    }

    public static void EnsureChapterNumbersInitialized(NovelProject novel)
    {
        var ordered = OrderChapters(novel);
        for (var i = 0; i < ordered.Count; i++)
        {
            ordered[i].Order = i;
            ordered[i].ChapterNumber ??= i + 1;
        }
    }
}
