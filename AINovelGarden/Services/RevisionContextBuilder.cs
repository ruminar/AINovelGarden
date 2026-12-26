using System.Text;
using AINovelGarden.Models;

namespace AINovelGarden.Services;

/// <summary>
/// Builds prompt inputs for Revision Mode (推敲モード), combining the Novel-Wide Prompt (StyleGuide),
/// active Story Bible, preceding episode continuity (spoiler-free), episode metadata,
/// slot-annotated manuscript, preset guidance, and user instruction.
/// </summary>
public static class RevisionContextBuilder
{
    public static (string SystemPrompt, string UserPrompt) BuildRevisionPrompts(
        NovelProject? novel,
        NovelEpisode episode,
        IReadOnlyList<NovelEpisode>? previousEpisodes,
        RevisionSlotPartition partition,
        RevisionPresetKind preset,
        string? userInstruction,
        int targetWordCount)
    {
        var loc = LocalizationService.Instance;
        var systemPrompt = loc.GetPrompt("Prompt.Revision.System");
        var sb = new StringBuilder();

        if (novel is not null)
        {
            var bibleContext = StoryBibleService.BuildPromptContext(novel, previousEpisodes);
            if (!string.IsNullOrWhiteSpace(bibleContext))
            {
                sb.AppendLine(bibleContext);
                sb.AppendLine();
            }

            if (!string.IsNullOrWhiteSpace(novel.Bible.StyleGuide))
            {
                sb.AppendLine(loc.FormatPrompt("Prompt.Revision.StyleEmphasis", novel.Bible.StyleGuide));
                sb.AppendLine();
            }
        }

        sb.AppendLine(loc.FormatPrompt(
            "Prompt.Revision.EpisodeHeader",
            episode.EpisodeLabel,
            episode.DisplayTitle,
            targetWordCount > 0 ? targetWordCount : episode.TargetWordCount));

        if (!string.IsNullOrWhiteSpace(episode.OutlineMemo))
        {
            sb.AppendLine(loc.FormatPrompt("Prompt.Revision.OutlineMemo", episode.OutlineMemo.Trim()));
        }

        sb.AppendLine();
        sb.AppendLine(loc.FormatPrompt("Prompt.Revision.PresetLine", GetPresetPromptDescription(preset)));

        if (!string.IsNullOrWhiteSpace(userInstruction))
        {
            sb.AppendLine(loc.FormatPrompt("Prompt.Revision.UserInstruction", userInstruction.Trim()));
        }

        if (partition.Scope == RevisionTargetScope.AroundSelection)
        {
            sb.AppendLine(loc.GetPrompt("Prompt.Revision.ScopeAroundSelectionNote"));
        }

        sb.AppendLine();
        sb.AppendLine(loc.FormatPrompt("Prompt.Revision.SlotListLine", string.Join(", ", partition.Slots.Select(s => s.SlotId))));
        sb.AppendLine(loc.GetPrompt("Prompt.Revision.ManuscriptHeader"));
        sb.AppendLine(partition.RenderAnnotatedManuscript());
        sb.AppendLine();
        sb.AppendLine(loc.GetPrompt("Prompt.Revision.OutputInstructions"));

        return (systemPrompt, sb.ToString().Trim());
    }

    public static string GetPresetPromptDescription(RevisionPresetKind preset)
    {
        var loc = LocalizationService.Instance;
        return preset switch
        {
            RevisionPresetKind.BridgeAndExpand => loc.GetPrompt("Prompt.Revision.Preset.BridgeAndExpand"),
            RevisionPresetKind.RewriteUnlocked => loc.GetPrompt("Prompt.Revision.Preset.RewriteUnlocked"),
            RevisionPresetKind.EnrichDescription => loc.GetPrompt("Prompt.Revision.Preset.EnrichDescription"),
            RevisionPresetKind.TightenProse => loc.GetPrompt("Prompt.Revision.Preset.TightenProse"),
            _ => loc.GetPrompt("Prompt.Revision.Preset.Custom")
        };
    }
}
