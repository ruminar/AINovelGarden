using System.Text;
using AINovelGarden.Models;

namespace AINovelGarden.Services;

/// <summary>
/// Manages Story Bible serialization to human-readable Markdown, AI prompt context generation,
/// and adopting AI-extracted setting candidates cleanly into a NovelProject's StoryBible.
/// </summary>
public static class StoryBibleService
{
    public static string BuildPromptContext(
        NovelProject novel,
        IReadOnlyList<NovelEpisode>? previousEpisodes = null,
        bool includeResolvedForeshadowing = false)
    {
        var loc = LocalizationService.Instance;
        var sb = new StringBuilder();
        AppendCoreBibleContent(sb, novel, includeResolvedForeshadowing, useLocalizedHeadings: true);

        if (previousEpisodes is { Count: > 0 })
        {
            sb.AppendLine();
            sb.AppendLine(loc.GetPrompt("Bible.Context.PreviousEpisodesHeading"));
            foreach (var ep in NovelStructureOrder.OrderEpisodes(novel, previousEpisodes))
            {
                var summary = !string.IsNullOrWhiteSpace(ep.Summary)
                    ? ep.Summary
                    : Truncate(ep.BodyText, 240);
                sb.AppendLine($"- **{ep.EpisodeLabel} \"{ep.DisplayTitle}\"**: {summary}");
                if (!string.IsNullOrWhiteSpace(ep.KeyEventsAndChanges))
                    sb.AppendLine(loc.FormatPrompt("Bible.Context.EpisodeKeyEvents", ep.KeyEventsAndChanges));
            }
        }

        return sb.ToString().Trim();
    }

    /// <summary>
    /// Shared Story Bible text collector used by both runtime prompt assembly and token scale estimation
    /// so field coverage (including TimelineEvents, Hinted foreshadowings, and ResolutionNotes) never diverges.
    /// Setting <paramref name="useLocalizedHeadings"/> to false avoids eagerly loading prompt resource dictionaries.
    /// </summary>
    public static string BuildCoreBibleTextForTokenEstimate(
        NovelProject novel,
        bool includeResolvedForeshadowing = false)
    {
        var sb = new StringBuilder();
        AppendCoreBibleContent(sb, novel, includeResolvedForeshadowing, useLocalizedHeadings: false);
        return sb.ToString().Trim();
    }

    private static void AppendCoreBibleContent(
        StringBuilder sb,
        NovelProject novel,
        bool includeResolvedForeshadowing,
        bool useLocalizedHeadings)
    {
        var loc = LocalizationService.Instance;
        var bible = novel.Bible;

        sb.AppendLine(useLocalizedHeadings
            ? loc.FormatPrompt("Bible.Context.NovelHeader", novel.DisplayTitle)
            : $"## Novel: {novel.DisplayTitle}");
        if (!string.IsNullOrWhiteSpace(novel.Author))
            sb.AppendLine(useLocalizedHeadings ? loc.FormatPrompt("Bible.Context.Author", novel.Author) : $"- Author: {novel.Author}");
        if (!string.IsNullOrWhiteSpace(novel.Genre))
            sb.AppendLine(useLocalizedHeadings ? loc.FormatPrompt("Bible.Context.Genre", novel.Genre) : $"- Genre: {novel.Genre}");
        if (!string.IsNullOrWhiteSpace(novel.Synopsis))
            sb.AppendLine(useLocalizedHeadings ? loc.FormatPrompt("Bible.Context.Synopsis", novel.Synopsis) : $"- Synopsis:\n{novel.Synopsis}");

        if (!string.IsNullOrWhiteSpace(bible.WorldSetting))
        {
            sb.AppendLine();
            sb.AppendLine(useLocalizedHeadings ? loc.GetPrompt("Bible.Context.WorldHeading") : "### World Setting");
            sb.AppendLine(bible.WorldSetting);
        }

        if (!string.IsNullOrWhiteSpace(bible.StyleGuide))
        {
            sb.AppendLine();
            sb.AppendLine(useLocalizedHeadings ? loc.GetPrompt("Bible.Context.StyleHeading") : "### Style Guide");
            sb.AppendLine(bible.StyleGuide);
        }

        var activeCharacters = bible.Characters.Where(c => c.IsEnabled).ToList();
        if (activeCharacters.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine(useLocalizedHeadings ? loc.GetPrompt("Bible.Context.CharactersHeading") : "### Characters");
            foreach (var c in activeCharacters)
            {
                var reading = string.IsNullOrWhiteSpace(c.Reading) ? string.Empty : $" ({c.Reading})";
                sb.AppendLine($"- **{c.DisplayName}{reading}** [{c.Role}]");
                if (!string.IsNullOrWhiteSpace(c.AgeOrGeneration))
                    sb.AppendLine(useLocalizedHeadings ? loc.FormatPrompt("Bible.Context.CharAge", c.AgeOrGeneration) : $"  - Age/Generation: {c.AgeOrGeneration}");
                if (!string.IsNullOrWhiteSpace(c.Gender))
                    sb.AppendLine(useLocalizedHeadings ? loc.FormatPrompt("Bible.Context.CharGender", c.Gender) : $"  - Gender: {c.Gender}");
                if (!string.IsNullOrWhiteSpace(c.Species))
                    sb.AppendLine(useLocalizedHeadings ? loc.FormatPrompt("Bible.Context.CharSpecies", c.Species) : $"  - Species: {c.Species}");
                if (!string.IsNullOrWhiteSpace(c.Appearance))
                    sb.AppendLine(useLocalizedHeadings ? loc.FormatPrompt("Bible.Context.CharAppearance", c.Appearance) : $"  - Appearance: {c.Appearance}");
                if (!string.IsNullOrWhiteSpace(c.Personality))
                    sb.AppendLine(useLocalizedHeadings ? loc.FormatPrompt("Bible.Context.CharPersonality", c.Personality) : $"  - Personality: {c.Personality}");
                if (!string.IsNullOrWhiteSpace(c.SpeechStyle))
                    sb.AppendLine(useLocalizedHeadings ? loc.FormatPrompt("Bible.Context.CharSpeech", c.SpeechStyle) : $"  - Speech: {c.SpeechStyle}");
                if (!string.IsNullOrWhiteSpace(c.Abilities))
                    sb.AppendLine(useLocalizedHeadings ? loc.FormatPrompt("Bible.Context.CharAbilities", c.Abilities) : $"  - Abilities: {c.Abilities}");
                if (!string.IsNullOrWhiteSpace(c.CurrentStatusAndChanges))
                    sb.AppendLine(useLocalizedHeadings ? loc.FormatPrompt("Bible.Context.CharStatus", c.CurrentStatusAndChanges) : $"  - Status: {c.CurrentStatusAndChanges}");
            }
        }

        var activeRelationships = bible.Relationships.Where(r => r.IsEnabled).ToList();
        if (activeRelationships.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine(useLocalizedHeadings ? loc.GetPrompt("Bible.Context.RelationshipsHeading") : "### Relationships");
            foreach (var r in activeRelationships)
            {
                sb.AppendLine(useLocalizedHeadings
                    ? loc.FormatPrompt("Bible.Context.RelationshipLine", r.FromCharacterName, r.ToCharacterName, r.RelationType, r.Description)
                    : $"- {r.FromCharacterName} <-> {r.ToCharacterName} ({r.RelationType}): {r.Description}");
            }
        }

        var activeLore = bible.LoreEntries.Where(l => l.IsEnabled).ToList();
        if (activeLore.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine(useLocalizedHeadings ? loc.GetPrompt("Bible.Context.LoreHeading") : "### Lore");
            foreach (var l in activeLore)
            {
                sb.AppendLine($"- [{l.CategoryDisplayName}] **{l.Name}**: {l.Summary}");
                if (!string.IsNullOrWhiteSpace(l.Details))
                    sb.AppendLine(useLocalizedHeadings ? loc.FormatPrompt("Bible.Context.LoreDetails", l.Details) : $"  - Details: {l.Details}");
            }
        }

        var foreshadowings = includeResolvedForeshadowing
            ? bible.Foreshadowings
            : bible.Foreshadowings.Where(f => f.Status != ForeshadowingStatus.Resolved).ToList();
        if (foreshadowings.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine(useLocalizedHeadings ? loc.GetPrompt("Bible.Context.ForeshadowingHeading") : "### Foreshadowing");
            foreach (var f in foreshadowings)
            {
                var planted = string.IsNullOrWhiteSpace(f.PlantedInEpisode)
                    ? ""
                    : useLocalizedHeadings
                        ? loc.FormatPrompt("Bible.Context.ForeshadowingPlanted", f.PlantedInEpisode)
                        : $" [Planted: {f.PlantedInEpisode}]";
                sb.AppendLine($"- [{f.StatusDisplayName}]{planted} **{f.Title}**: {f.Description}");
                if (!string.IsNullOrWhiteSpace(f.ResolutionNotes))
                    sb.AppendLine(useLocalizedHeadings ? loc.FormatPrompt("Bible.Context.ForeshadowingNotes", f.ResolutionNotes) : $"  - Notes: {f.ResolutionNotes}");
            }
        }

        var activeTimelineEvents = bible.TimelineEvents.Where(ev => ev.IsEnabled).ToList();
        if (activeTimelineEvents.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine(useLocalizedHeadings ? loc.GetPrompt("Bible.Context.TimelineHeading") : "### Timeline");
            foreach (var ev in activeTimelineEvents)
            {
                var ep = string.IsNullOrWhiteSpace(ev.EpisodeLabel) ? "" : $"[{ev.EpisodeLabel}] ";
                sb.AppendLine($"- {ep}**{ev.Title}**: {ev.Description}");
                if (!string.IsNullOrWhiteSpace(ev.CharacterChanges))
                    sb.AppendLine(useLocalizedHeadings ? loc.FormatPrompt("Bible.Context.TimelineChanges", ev.CharacterChanges) : $"  - Changes: {ev.CharacterChanges}");
            }
        }
    }

    /// <summary>
    /// Exports the Story Bible into a clean standalone UTF-8 Markdown document usable without the app.
    /// </summary>
    public static string BuildStandaloneBibleMarkdown(NovelProject novel, IReadOnlyList<NovelEpisode> episodes)
    {
        var loc = LocalizationService.Instance;
        var sb = new StringBuilder();
        sb.AppendLine(loc.Format("Service.BibleMdTitle", novel.DisplayTitle));
        sb.AppendLine();
        if (!string.IsNullOrWhiteSpace(novel.Author)) sb.AppendLine($"- {loc.Format("Service.ExportAuthorLine", novel.Author)}");
        if (!string.IsNullOrWhiteSpace(novel.Genre)) sb.AppendLine($"- {loc.Get("Bible.World.GenreLabel")}: {novel.Genre}");
        sb.AppendLine(loc.Format("Service.BibleMdUpdated", novel.UpdatedAt.ToString("yyyy/MM/dd HH:mm")));
        sb.AppendLine();

        if (!string.IsNullOrWhiteSpace(novel.Synopsis))
        {
            sb.AppendLine(loc.Get("Service.BibleMdOverview"));
            sb.AppendLine(novel.Synopsis);
            sb.AppendLine();
        }

        if (!string.IsNullOrWhiteSpace(novel.Bible.WorldSetting))
        {
            sb.AppendLine(loc.Get("Service.BibleMdWorld"));
            sb.AppendLine(novel.Bible.WorldSetting);
            sb.AppendLine();
        }

        if (!string.IsNullOrWhiteSpace(novel.Bible.StyleGuide))
        {
            sb.AppendLine(loc.Get("Service.BibleMdStyle"));
            sb.AppendLine(novel.Bible.StyleGuide);
            sb.AppendLine();
        }

        if (!string.IsNullOrWhiteSpace(novel.Bible.ArtStyleHint))
        {
            sb.AppendLine(loc.Get("Service.BibleMdArtStyle"));
            sb.AppendLine(novel.Bible.ArtStyleHint);
            sb.AppendLine();
        }

        if (novel.Bible.Characters.Count > 0)
        {
            sb.AppendLine(loc.Get("Service.BibleMdCharacters"));
            foreach (var c in novel.Bible.Characters)
            {
                var reading = string.IsNullOrWhiteSpace(c.Reading) ? "" : $" ({c.Reading})";
                var mgmt = string.IsNullOrWhiteSpace(c.ManagementLabel) ? "" : $" [{c.ManagementLabel.Trim()}]";
                var disabledTag = c.IsEnabled ? "" : $" ({loc.Get("Bible.Char.DisabledBadge")})";
                sb.AppendLine($"### {c.DisplayName}{reading}{mgmt}{disabledTag}");
                if (!string.IsNullOrWhiteSpace(c.Role)) sb.AppendLine(loc.Format("Service.BibleMdRole", c.Role));
                if (!string.IsNullOrWhiteSpace(c.AgeOrGeneration)) sb.AppendLine(loc.Format("Service.BibleMdAge", c.AgeOrGeneration));
                if (!string.IsNullOrWhiteSpace(c.Gender)) sb.AppendLine(loc.Format("Service.BibleMdGender", c.Gender));
                if (!string.IsNullOrWhiteSpace(c.Species)) sb.AppendLine(loc.Format("Service.BibleMdSpecies", c.Species));
                if (!string.IsNullOrWhiteSpace(c.Appearance)) sb.AppendLine(loc.Format("Service.BibleMdAppearance", c.Appearance));
                if (!string.IsNullOrWhiteSpace(c.Personality)) sb.AppendLine(loc.Format("Service.BibleMdPersonality", c.Personality));
                if (!string.IsNullOrWhiteSpace(c.SpeechStyle)) sb.AppendLine(loc.Format("Service.BibleMdSpeech", c.SpeechStyle));
                if (!string.IsNullOrWhiteSpace(c.Abilities)) sb.AppendLine(loc.Format("Service.BibleMdAbilities", c.Abilities));
                if (!string.IsNullOrWhiteSpace(c.CurrentStatusAndChanges)) sb.AppendLine(loc.Format("Service.BibleMdStatus", c.CurrentStatusAndChanges));
                sb.AppendLine();
            }
        }

        if (novel.Bible.Relationships.Count > 0)
        {
            sb.AppendLine(loc.Get("Service.BibleMdRelationships"));
            foreach (var r in novel.Bible.Relationships)
            {
                var disabledTag = r.IsEnabled ? "" : $" ({loc.Get("Bible.Char.DisabledBadge")})";
                sb.AppendLine($"- **{r.FromCharacterName} ⇔ {r.ToCharacterName}** ({r.RelationType}){disabledTag}: {r.Description}");
            }
            sb.AppendLine();
        }

        if (novel.Bible.LoreEntries.Count > 0)
        {
            sb.AppendLine(loc.Get("Service.BibleMdLore"));
            foreach (var l in novel.Bible.LoreEntries)
            {
                var mgmt = string.IsNullOrWhiteSpace(l.ManagementLabel) ? "" : $" [{l.ManagementLabel.Trim()}]";
                var disabledTag = l.IsEnabled ? "" : $" ({loc.Get("Bible.Char.DisabledBadge")})";
                sb.AppendLine($"### [{l.CategoryDisplayName}] {l.Name}{mgmt}{disabledTag}");
                if (!string.IsNullOrWhiteSpace(l.Summary)) sb.AppendLine(l.Summary);
                if (!string.IsNullOrWhiteSpace(l.Details))
                {
                    sb.AppendLine();
                    sb.AppendLine(l.Details);
                }
                sb.AppendLine();
            }
        }

        if (novel.Bible.Foreshadowings.Count > 0)
        {
            sb.AppendLine(loc.Get("Service.BibleMdForeshadowing"));
            foreach (var f in novel.Bible.Foreshadowings)
            {
                sb.AppendLine($"- **[{f.StatusDisplayName}] {f.Title}**{loc.Format("Service.BibleMdPlanted", f.PlantedInEpisode)}");
                if (!string.IsNullOrWhiteSpace(f.Description)) sb.AppendLine(loc.Format("Service.BibleMdContent", f.Description));
                if (!string.IsNullOrWhiteSpace(f.ResolutionNotes)) sb.AppendLine(loc.Format("Service.BibleMdResolution", f.ResolutionNotes));
            }
            sb.AppendLine();
        }

        if (novel.Bible.TimelineEvents.Count > 0)
        {
            sb.AppendLine(loc.Get("Service.BibleMdTimeline"));
            foreach (var ev in novel.Bible.TimelineEvents)
            {
                var disabledTag = ev.IsEnabled ? "" : $" ({loc.Get("Bible.Char.DisabledBadge")})";
                sb.AppendLine($"- **[{ev.EpisodeLabel}] {ev.Title}**{disabledTag}: {ev.Description}");
                if (!string.IsNullOrWhiteSpace(ev.CharacterChanges))
                    sb.AppendLine(loc.Format("Service.BibleMdChange", ev.CharacterChanges));
            }
            sb.AppendLine();
        }

        if (episodes.Count > 0)
        {
            sb.AppendLine(loc.Get("Service.BibleMdEpisodes"));
            foreach (var ep in NovelStructureOrder.OrderEpisodes(novel, episodes))
            {
                sb.AppendLine($"### {ep.EpisodeLabel} {ep.DisplayTitle}");
                if (!string.IsNullOrWhiteSpace(ep.Summary)) sb.AppendLine(ep.Summary);
                if (!string.IsNullOrWhiteSpace(ep.KeyEventsAndChanges))
                    sb.AppendLine(loc.Format("Service.BibleMdKeyEvents", ep.KeyEventsAndChanges));
                sb.AppendLine();
            }
        }

        return sb.ToString().TrimEnd() + "\n";
    }

    /// <summary>
    /// Applies AI-generated character completion strictly to BLANK fields only,
    /// preserving every field the user has already filled in.
    /// </summary>
    public static int ApplyCharacterCompletion(
        CharacterProfile target,
        CharacterProfileCompletionResult completion)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(completion);

        var filled = 0;
        if (string.IsNullOrWhiteSpace(target.Reading) && !string.IsNullOrWhiteSpace(completion.Reading))
        {
            target.Reading = completion.Reading.Trim();
            filled++;
        }
        if (string.IsNullOrWhiteSpace(target.Role) && !string.IsNullOrWhiteSpace(completion.Role))
        {
            target.Role = completion.Role.Trim();
            filled++;
        }
        if (string.IsNullOrWhiteSpace(target.AgeOrGeneration) && !string.IsNullOrWhiteSpace(completion.AgeOrGeneration))
        {
            target.AgeOrGeneration = completion.AgeOrGeneration.Trim();
            filled++;
        }
        if (string.IsNullOrWhiteSpace(target.Gender) && !string.IsNullOrWhiteSpace(completion.Gender))
        {
            target.Gender = completion.Gender.Trim();
            filled++;
        }
        if (string.IsNullOrWhiteSpace(target.Species) && !string.IsNullOrWhiteSpace(completion.Species))
        {
            target.Species = completion.Species.Trim();
            filled++;
        }
        if (string.IsNullOrWhiteSpace(target.Appearance) && !string.IsNullOrWhiteSpace(completion.Appearance))
        {
            target.Appearance = completion.Appearance.Trim();
            filled++;
        }
        if (string.IsNullOrWhiteSpace(target.Personality) && !string.IsNullOrWhiteSpace(completion.Personality))
        {
            target.Personality = completion.Personality.Trim();
            filled++;
        }
        if (string.IsNullOrWhiteSpace(target.SpeechStyle) && !string.IsNullOrWhiteSpace(completion.SpeechStyle))
        {
            target.SpeechStyle = completion.SpeechStyle.Trim();
            filled++;
        }
        if (string.IsNullOrWhiteSpace(target.Abilities) && !string.IsNullOrWhiteSpace(completion.Abilities))
        {
            target.Abilities = completion.Abilities.Trim();
            filled++;
        }
        if (string.IsNullOrWhiteSpace(target.CurrentStatusAndChanges) && !string.IsNullOrWhiteSpace(completion.CurrentStatusAndChanges))
        {
            target.CurrentStatusAndChanges = completion.CurrentStatusAndChanges.Trim();
            filled++;
        }
        return filled;
    }

    /// <summary>
    /// Builds an editable default Nano Banana character sheet prompt from the character's
    /// profile (appearance, age/generation, gender, species, role, personality) and novel art style.
    /// </summary>
    public static string BuildCharacterSheetDefaultPrompt(
        NovelProject novel,
        CharacterProfile character,
        string? fallbackArtStyle = null)
    {
        var loc = LocalizationService.Instance;
        var details = new List<string>();

        if (!string.IsNullOrWhiteSpace(character.Appearance))
            details.Add(character.Appearance.Trim());

        var traits = new List<string>();
        if (!string.IsNullOrWhiteSpace(character.Role)) traits.Add(character.Role.Trim());
        if (!string.IsNullOrWhiteSpace(character.AgeOrGeneration)) traits.Add(character.AgeOrGeneration.Trim());
        if (!string.IsNullOrWhiteSpace(character.Gender)) traits.Add(character.Gender.Trim());
        if (!string.IsNullOrWhiteSpace(character.Species)) traits.Add(character.Species.Trim());
        if (traits.Count > 0)
            details.Add(string.Join(" / ", traits));

        if (!string.IsNullOrWhiteSpace(character.Personality))
            details.Add(character.Personality.Trim());

        var artStyle = !string.IsNullOrWhiteSpace(novel.Bible.ArtStyleHint)
            ? novel.Bible.ArtStyleHint.Trim()
            : (fallbackArtStyle ?? string.Empty).Trim();

        var sb = new StringBuilder();
        if (details.Count > 0)
        {
            sb.AppendLine(string.Join(" ", details));
            sb.AppendLine();
        }
        else
        {
            sb.AppendLine(character.DisplayName);
            sb.AppendLine();
        }

        sb.Append(loc.Get("Bible.CharSheet.DefaultFraming"));
        if (!string.IsNullOrWhiteSpace(artStyle))
        {
            sb.AppendLine();
            sb.Append(loc.Format("Bible.CharSheet.ArtStyleLine", artStyle));
        }

        return sb.ToString().Trim();
    }

    /// <summary>
    /// Filters reference assets provided to AI illustration proposal/matching so assets belonging
    /// exclusively to disabled character cards are excluded, while assets linked to enabled character
    /// cards (including shared/duplicated sheets) and non-character assets remain eligible.
    /// </summary>
    public static List<ReferenceAsset> GetAiEligibleReferenceAssets(
        NovelProject novel,
        IEnumerable<ReferenceAsset> candidateAssets)
    {
        var enabledCharIds = new HashSet<string>(StringComparer.Ordinal);
        var disabledCharIds = new HashSet<string>(StringComparer.Ordinal);
        var enabledLinkedAssetIds = new HashSet<string>(StringComparer.Ordinal);
        var disabledLinkedAssetIds = new HashSet<string>(StringComparer.Ordinal);

        foreach (var ch in novel.Bible.Characters)
        {
            if (ch.IsEnabled)
            {
                enabledCharIds.Add(ch.Id);
                foreach (var aid in ch.ReferenceAssetIds)
                    enabledLinkedAssetIds.Add(aid);
            }
            else
            {
                disabledCharIds.Add(ch.Id);
                foreach (var aid in ch.ReferenceAssetIds)
                    disabledLinkedAssetIds.Add(aid);
            }
        }

        var result = new List<ReferenceAsset>();
        foreach (var asset in candidateAssets)
        {
            var linkedToEnabled = enabledLinkedAssetIds.Contains(asset.Id) ||
                                  (!string.IsNullOrWhiteSpace(asset.CharacterId) && enabledCharIds.Contains(asset.CharacterId));
            if (linkedToEnabled)
            {
                result.Add(asset);
                continue;
            }

            var linkedOnlyToDisabled = disabledLinkedAssetIds.Contains(asset.Id) ||
                                       (!string.IsNullOrWhiteSpace(asset.CharacterId) && disabledCharIds.Contains(asset.CharacterId));
            if (!linkedOnlyToDisabled)
            {
                result.Add(asset);
            }
        }

        return result;
    }

    /// <summary>
    /// Adopts an AI-extracted setting candidate into the novel's StoryBible (updating an existing matching entry or adding a new one).
    /// </summary>
    public static string AdoptCandidate(StoryBible bible, SettingCandidate candidate)
    {
        var name = candidate.Name.Trim();
        switch (candidate.Kind)
        {
            case SettingCandidateKind.Character:
                var existingChar = bible.Characters.FirstOrDefault(c =>
                    c.IsEnabled &&
                    string.Equals(c.Name.Trim(), name, StringComparison.OrdinalIgnoreCase));
                if (existingChar is not null)
                {
                    if (!string.IsNullOrWhiteSpace(candidate.SubCategory) && string.IsNullOrWhiteSpace(existingChar.Role))
                        existingChar.Role = candidate.SubCategory.Trim();
                    existingChar.Appearance = MergeNote(existingChar.Appearance, candidate.ExtraField1);
                    existingChar.Personality = MergeNote(existingChar.Personality, candidate.ExtraField2);
                    existingChar.SpeechStyle = MergeNote(existingChar.SpeechStyle, candidate.ExtraField3);
                    existingChar.Abilities = MergeNote(existingChar.Abilities, candidate.ExtraField4);
                    existingChar.CurrentStatusAndChanges = MergeNote(existingChar.CurrentStatusAndChanges, candidate.Details);
                    candidate.IsAdopted = true;
                    bible.LastUpdatedAt = DateTimeOffset.Now;
                    return LocalizationService.Instance.Format("Service.AdoptCharUpdated", existingChar.Name);
                }
                else
                {
                    bible.Characters.Add(new CharacterProfile
                    {
                        Name = name,
                        Role = candidate.SubCategory.Trim(),
                        Appearance = candidate.ExtraField1.Trim(),
                        Personality = string.IsNullOrWhiteSpace(candidate.ExtraField2) ? candidate.Summary.Trim() : candidate.ExtraField2.Trim(),
                        SpeechStyle = candidate.ExtraField3.Trim(),
                        Abilities = candidate.ExtraField4.Trim(),
                        CurrentStatusAndChanges = candidate.Details.Trim()
                    });
                    candidate.IsAdopted = true;
                    bible.LastUpdatedAt = DateTimeOffset.Now;
                    return LocalizationService.Instance.Format("Service.AdoptCharAdded", name);
                }

            case SettingCandidateKind.Relationship:
                var fromName = name;
                var toName = candidate.ExtraField1.Trim();
                var relType = string.IsNullOrWhiteSpace(candidate.ExtraField2) ? candidate.SubCategory.Trim() : candidate.ExtraField2.Trim();
                var desc = string.IsNullOrWhiteSpace(candidate.Details) ? candidate.Summary.Trim() : candidate.Details.Trim();
                var existingRel = bible.Relationships.FirstOrDefault(r =>
                    r.IsEnabled &&
                    ((string.Equals(r.FromCharacterName.Trim(), fromName, StringComparison.OrdinalIgnoreCase) &&
                      string.Equals(r.ToCharacterName.Trim(), toName, StringComparison.OrdinalIgnoreCase)) ||
                     (string.Equals(r.FromCharacterName.Trim(), toName, StringComparison.OrdinalIgnoreCase) &&
                      string.Equals(r.ToCharacterName.Trim(), fromName, StringComparison.OrdinalIgnoreCase))));
                if (existingRel is not null)
                {
                    if (!string.IsNullOrWhiteSpace(relType)) existingRel.RelationType = relType;
                    existingRel.Description = MergeNote(existingRel.Description, desc);
                }
                else
                {
                    bible.Relationships.Add(new CharacterRelationship
                    {
                        FromCharacterName = fromName,
                        ToCharacterName = toName,
                        RelationType = relType,
                        Description = desc
                    });
                }
                candidate.IsAdopted = true;
                bible.LastUpdatedAt = DateTimeOffset.Now;
                return LocalizationService.Instance.Format("Service.AdoptRel", fromName, toName);

            case SettingCandidateKind.Lore:
                var existingLore = bible.LoreEntries.FirstOrDefault(l =>
                    l.IsEnabled &&
                    string.Equals(l.Name.Trim(), name, StringComparison.OrdinalIgnoreCase));
                if (existingLore is not null)
                {
                    existingLore.Summary = MergeNote(existingLore.Summary, candidate.Summary);
                    existingLore.Details = MergeNote(existingLore.Details, candidate.Details);
                }
                else
                {
                    bible.LoreEntries.Add(new LoreEntry
                    {
                        Name = name,
                        Category = ParseLoreCategory(candidate.SubCategory),
                        Summary = candidate.Summary.Trim(),
                        Details = candidate.Details.Trim()
                    });
                }
                candidate.IsAdopted = true;
                bible.LastUpdatedAt = DateTimeOffset.Now;
                return LocalizationService.Instance.Format("Service.AdoptLore", name);

            case SettingCandidateKind.Foreshadowing:
                var existingFsh = bible.Foreshadowings.FirstOrDefault(f =>
                    string.Equals(f.Title.Trim(), name, StringComparison.OrdinalIgnoreCase));
                if (existingFsh is not null)
                {
                    existingFsh.Description = MergeNote(existingFsh.Description, candidate.Summary);
                    existingFsh.ResolutionNotes = MergeNote(existingFsh.ResolutionNotes, candidate.Details);
                }
                else
                {
                    bible.Foreshadowings.Add(new ForeshadowingEntry
                    {
                        Title = name,
                        Description = string.IsNullOrWhiteSpace(candidate.Summary) ? candidate.Details.Trim() : candidate.Summary.Trim(),
                        PlantedInEpisode = string.IsNullOrWhiteSpace(candidate.ExtraField1) ? candidate.SourceEpisodeTitle : candidate.ExtraField1.Trim(),
                        Status = ForeshadowingStatus.Unresolved,
                        ResolutionNotes = candidate.Details.Trim()
                    });
                }
                candidate.IsAdopted = true;
                bible.LastUpdatedAt = DateTimeOffset.Now;
                return LocalizationService.Instance.Format("Service.AdoptForeshadowing", name);

            case SettingCandidateKind.TimelineEvent:
                bible.TimelineEvents.Add(new TimelineEvent
                {
                    Title = name,
                    EpisodeLabel = string.IsNullOrWhiteSpace(candidate.ExtraField1) ? candidate.SourceEpisodeTitle : candidate.ExtraField1.Trim(),
                    Description = string.IsNullOrWhiteSpace(candidate.Summary) ? candidate.Details.Trim() : candidate.Summary.Trim(),
                    CharacterChanges = string.IsNullOrWhiteSpace(candidate.ExtraField2) ? candidate.Details.Trim() : candidate.ExtraField2.Trim()
                });
                candidate.IsAdopted = true;
                bible.LastUpdatedAt = DateTimeOffset.Now;
                return LocalizationService.Instance.Format("Service.AdoptTimeline", name);

            default:
                candidate.IsAdopted = true;
                return LocalizationService.Instance.Get("Service.AdoptDefault");
        }
    }

    public static LoreCategory ParseLoreCategory(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return LoreCategory.Other;
        var s = raw.Trim().ToLowerInvariant();
        if (s.Contains("地名") || s.Contains("場所") || s.Contains("location") || s.Contains("地理")) return LoreCategory.Location;
        if (s.Contains("施設") || s.Contains("建物") || s.Contains("facility") || s.Contains("店") || s.Contains("学校")) return LoreCategory.Facility;
        if (s.Contains("組織") || s.Contains("勢力") || s.Contains("ギルド") || s.Contains("organization") || s.Contains("国家")) return LoreCategory.Organization;
        if (s.Contains("魔法") || s.Contains("魔術") || s.Contains("スキル") || s.Contains("法則") || s.Contains("技術") || s.Contains("magic")) return LoreCategory.MagicOrSystem;
        if (s.Contains("道具") || s.Contains("アイテム") || s.Contains("遺物") || s.Contains("武器") || s.Contains("item")) return LoreCategory.Item;
        if (s.Contains("歴史") || s.Contains("文化") || s.Contains("風習") || s.Contains("culture") || s.Contains("history")) return LoreCategory.CultureOrHistory;
        return Enum.TryParse<LoreCategory>(raw, ignoreCase: true, out var parsed) ? parsed : LoreCategory.Other;
    }

    private static string MergeNote(string existing, string addition)
    {
        var add = addition.Trim();
        if (string.IsNullOrWhiteSpace(add)) return existing;
        if (string.IsNullOrWhiteSpace(existing)) return add;
        if (existing.Contains(add, StringComparison.OrdinalIgnoreCase)) return existing;
        return $"{existing.TrimEnd()}\n{add}";
    }

    private static string Truncate(string s, int max) =>
        string.IsNullOrEmpty(s) || s.Length <= max ? s : s[..max] + "...";
}
