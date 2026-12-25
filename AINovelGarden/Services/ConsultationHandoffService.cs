using System.Text;
using AINovelGarden.Models;

namespace AINovelGarden.Services;

public sealed class ConsultationHandoffOptions
{
    public bool ApplyBasicFields { get; set; } = true;
    public ConceptFieldMergeMode TitleMergeMode { get; set; } = ConceptFieldMergeMode.KeepExisting;
    public ConceptFieldMergeMode GenreMergeMode { get; set; } = ConceptFieldMergeMode.KeepExisting;
    public ConceptFieldMergeMode SynopsisMergeMode { get; set; } = ConceptFieldMergeMode.Append;
    public ConceptFieldMergeMode WorldSettingMergeMode { get; set; } = ConceptFieldMergeMode.Append;
    public ConceptFieldMergeMode StyleGuideMergeMode { get; set; } = ConceptFieldMergeMode.Append;
    public ConceptFieldMergeMode ArtStyleHintMergeMode { get; set; } = ConceptFieldMergeMode.KeepExisting;

    public bool ApplyCharacters { get; set; } = true;
    public bool ApplyRelationships { get; set; } = true;
    public bool ApplyLoreEntries { get; set; } = true;
    public bool ApplyForeshadowings { get; set; } = true;
    public bool UpdateLinkedExistingCards { get; set; } = true;

    public ConceptStructureHandoffTarget StructureTarget { get; set; } = ConceptStructureHandoffTarget.BatchDraft;
    public bool PersistConsultationSession { get; set; } = true;
}

public sealed class ConsultationHandoffResult
{
    public bool NovelModified { get; set; }
    public bool BatchDraftUpdated { get; set; }
    public int UpdatedScalarFieldCount { get; set; }
    public int AddedCharacterCount { get; set; }
    public int UpdatedCharacterCount { get; set; }
    public int AddedRelationshipCount { get; set; }
    public int UpdatedRelationshipCount { get; set; }
    public int AddedLoreCount { get; set; }
    public int UpdatedLoreCount { get; set; }
    public int AddedForeshadowingCount { get; set; }
    public int UpdatedForeshadowingCount { get; set; }
    public int AddedChapterCount { get; set; }
    public int AddedEpisodeCount { get; set; }
    public int AddedBatchPlanItemCount { get; set; }
    public int SkippedWrittenEpisodeCount { get; set; }
    public List<NovelEpisode> CreatedEpisodes { get; } = [];
    public BatchPlanDraft? ResultingBatchDraft { get; set; }
}

/// <summary>
/// Safely imports existing novel Story Bible / chapters into Consultation Mode,
/// and hands off completed novel concepts back to:
/// 1) NovelProject & StoryBible (preserving disabled cards, management labels, reference images),
/// 2) Batch Writing draft (batch-draft.json), and/or
/// 3) Novel Explorer tree (chapters & unwritten episodes only, never overwriting existing prose).
/// </summary>
public static class ConsultationHandoffService
{
    public static int ImportFromNovel(
        NovelProject novel,
        IReadOnlyList<NovelEpisode> existingEpisodes,
        NovelConceptDocument concept,
        bool markImportedAsConfirmed = false)
    {
        concept.EnsureNonNullMembers();
        var importedCount = 0;

        importedCount += ImportScalarIfEmpty(concept.Title, novel.Title, markImportedAsConfirmed);
        importedCount += ImportScalarIfEmpty(concept.Genre, novel.Genre, markImportedAsConfirmed);
        importedCount += ImportScalarIfEmpty(concept.Synopsis, novel.Synopsis, markImportedAsConfirmed);
        importedCount += ImportScalarIfEmpty(concept.WorldSetting, novel.Bible.WorldSetting, markImportedAsConfirmed);
        importedCount += ImportScalarIfEmpty(concept.StyleGuide, novel.Bible.StyleGuide, markImportedAsConfirmed);
        importedCount += ImportScalarIfEmpty(concept.ArtStyleHint, novel.Bible.ArtStyleHint, markImportedAsConfirmed);

        foreach (var ch in novel.Bible.Characters.Where(c => c.IsEnabled))
        {
            if (concept.Characters.Any(x => string.Equals(x.LinkedStoryBibleId, ch.Id, StringComparison.Ordinal)))
            {
                continue;
            }

            concept.Characters.Add(new ConceptCharacterCard
            {
                LinkedStoryBibleId = ch.Id,
                IsConfirmed = markImportedAsConfirmed,
                Name = ch.Name,
                Reading = ch.Reading,
                Role = ch.Role,
                Appearance = ch.Appearance,
                Personality = ch.Personality,
                SpeechStyle = ch.SpeechStyle,
                Abilities = ch.Abilities,
                Notes = ch.CurrentStatusAndChanges
            });
            importedCount++;
        }

        foreach (var rel in novel.Bible.Relationships.Where(r => r.IsEnabled))
        {
            if (concept.Relationships.Any(x => string.Equals(x.LinkedStoryBibleId, rel.Id, StringComparison.Ordinal)))
            {
                continue;
            }

            concept.Relationships.Add(new ConceptRelationshipCard
            {
                LinkedStoryBibleId = rel.Id,
                IsConfirmed = markImportedAsConfirmed,
                FromCharacterName = rel.FromCharacterName,
                ToCharacterName = rel.ToCharacterName,
                RelationType = rel.RelationType,
                Description = rel.Description
            });
            importedCount++;
        }

        foreach (var lore in novel.Bible.LoreEntries.Where(l => l.IsEnabled))
        {
            if (concept.LoreEntries.Any(x => string.Equals(x.LinkedStoryBibleId, lore.Id, StringComparison.Ordinal)))
            {
                continue;
            }

            concept.LoreEntries.Add(new ConceptLoreCard
            {
                LinkedStoryBibleId = lore.Id,
                IsConfirmed = markImportedAsConfirmed,
                Name = lore.Name,
                Category = lore.Category,
                Summary = lore.Summary,
                Details = lore.Details
            });
            importedCount++;
        }

        foreach (var fsh in novel.Bible.Foreshadowings.Where(f => f.Status != ForeshadowingStatus.Resolved))
        {
            if (concept.Foreshadowings.Any(x => string.Equals(x.LinkedStoryBibleId, fsh.Id, StringComparison.Ordinal)))
            {
                continue;
            }

            concept.Foreshadowings.Add(new ConceptForeshadowingCard
            {
                LinkedStoryBibleId = fsh.Id,
                IsConfirmed = markImportedAsConfirmed,
                Title = fsh.Title,
                Description = fsh.Description,
                PlannedPlantPoint = fsh.PlantedInEpisode,
                PlannedPayoffPoint = fsh.ResolutionNotes
            });
            importedCount++;
        }

        var orderedEpisodes = NovelStructureOrder.OrderEpisodes(novel, existingEpisodes);
        foreach (var chapter in novel.Chapters.OrderBy(c => c.Order))
        {
            if (concept.ChapterPlans.Any(x => string.Equals(x.LinkedChapterId, chapter.Id, StringComparison.Ordinal)))
            {
                continue;
            }

            var chEpisodes = orderedEpisodes
                .Where(e => string.Equals(e.ChapterId, chapter.Id, StringComparison.Ordinal))
                .Select((ep, idx) => new ConceptEpisodeOutline
                {
                    LinkedEpisodeId = ep.Id,
                    IsConfirmed = markImportedAsConfirmed,
                    Order = idx,
                    Title = ep.Title,
                    OutlineMemo = !string.IsNullOrWhiteSpace(ep.OutlineMemo) ? ep.OutlineMemo : ep.Summary,
                    TargetWordCount = ep.TargetWordCount
                })
                .ToList();

            if (string.IsNullOrWhiteSpace(chapter.Title) && string.IsNullOrWhiteSpace(chapter.Summary) && chEpisodes.Count == 0)
            {
                continue;
            }

            concept.ChapterPlans.Add(new ConceptChapterPlan
            {
                LinkedChapterId = chapter.Id,
                IsConfirmed = markImportedAsConfirmed,
                Order = concept.ChapterPlans.Count,
                Title = chapter.DisplayTitle,
                Summary = chapter.Summary,
                Episodes = chEpisodes
            });
            importedCount++;
        }

        return importedCount;
    }

    public static ConsultationHandoffResult ApplyHandoff(
        WorkspaceRepository repository,
        NovelProject novel,
        IList<NovelEpisode> currentEpisodes,
        ConsultationSession session,
        ConsultationHandoffOptions options)
    {
        session.EnsureNonNullMembers();
        var concept = session.Concept;
        var result = new ConsultationHandoffResult();

        // 1. Basic & Story Bible scalar fields
        if (options.ApplyBasicFields)
        {
            if (TryMergeText(novel.Title, concept.Title.Value, options.TitleMergeMode, out var mergedTitle))
            {
                novel.Title = mergedTitle;
                result.UpdatedScalarFieldCount++;
                result.NovelModified = true;
            }
            if (TryMergeText(novel.Genre, concept.Genre.Value, options.GenreMergeMode, out var mergedGenre))
            {
                novel.Genre = mergedGenre;
                result.UpdatedScalarFieldCount++;
                result.NovelModified = true;
            }
            if (TryMergeText(novel.Synopsis, BuildCombinedSynopsis(concept), options.SynopsisMergeMode, out var mergedSynopsis))
            {
                novel.Synopsis = mergedSynopsis;
                result.UpdatedScalarFieldCount++;
                result.NovelModified = true;
            }
            if (TryMergeText(novel.Bible.WorldSetting, concept.WorldSetting.Value, options.WorldSettingMergeMode, out var mergedWorld))
            {
                novel.Bible.WorldSetting = mergedWorld;
                result.UpdatedScalarFieldCount++;
                result.NovelModified = true;
            }
            if (TryMergeText(novel.Bible.StyleGuide, concept.StyleGuide.Value, options.StyleGuideMergeMode, out var mergedStyle))
            {
                novel.Bible.StyleGuide = mergedStyle;
                result.UpdatedScalarFieldCount++;
                result.NovelModified = true;
            }
            if (TryMergeText(novel.Bible.ArtStyleHint, concept.ArtStyleHint.Value, options.ArtStyleHintMergeMode, out var mergedArt))
            {
                novel.Bible.ArtStyleHint = mergedArt;
                result.UpdatedScalarFieldCount++;
                result.NovelModified = true;
            }
        }

        // 2. Story Bible Cards (never touch disabled cards or ReferenceAssetIds!)
        if (options.ApplyCharacters)
        {
            foreach (var src in concept.Characters.Where(c => !string.IsNullOrWhiteSpace(c.Name)))
            {
                var existing = FindLinkedOrMatchingCharacter(novel.Bible, src);
                if (existing is not null)
                {
                    if (options.UpdateLinkedExistingCards && existing.IsEnabled)
                    {
                        existing.Name = src.Name.Trim();
                        if (!string.IsNullOrWhiteSpace(src.Reading)) existing.Reading = src.Reading.Trim();
                        if (!string.IsNullOrWhiteSpace(src.Role)) existing.Role = src.Role.Trim();
                        if (!string.IsNullOrWhiteSpace(src.Appearance)) existing.Appearance = src.Appearance.Trim();
                        if (!string.IsNullOrWhiteSpace(src.Personality)) existing.Personality = src.Personality.Trim();
                        if (!string.IsNullOrWhiteSpace(src.SpeechStyle)) existing.SpeechStyle = src.SpeechStyle.Trim();
                        if (!string.IsNullOrWhiteSpace(src.Abilities)) existing.Abilities = src.Abilities.Trim();
                        if (!string.IsNullOrWhiteSpace(src.Notes)) existing.CurrentStatusAndChanges = src.Notes.Trim();
                        src.LinkedStoryBibleId = existing.Id;
                        result.UpdatedCharacterCount++;
                        result.NovelModified = true;
                    }
                    else
                    {
                        src.LinkedStoryBibleId ??= existing.Id;
                    }
                }
                else
                {
                    var added = new CharacterProfile
                    {
                        IsEnabled = true,
                        Name = src.Name.Trim(),
                        Reading = src.Reading.Trim(),
                        Role = src.Role.Trim(),
                        Appearance = src.Appearance.Trim(),
                        Personality = src.Personality.Trim(),
                        SpeechStyle = src.SpeechStyle.Trim(),
                        Abilities = src.Abilities.Trim(),
                        CurrentStatusAndChanges = src.Notes.Trim()
                    };
                    novel.Bible.Characters.Add(added);
                    src.LinkedStoryBibleId = added.Id;
                    result.AddedCharacterCount++;
                    result.NovelModified = true;
                }
            }
        }

        if (options.ApplyRelationships)
        {
            foreach (var src in concept.Relationships.Where(r => !string.IsNullOrWhiteSpace(r.FromCharacterName) || !string.IsNullOrWhiteSpace(r.ToCharacterName)))
            {
                var existing = FindLinkedOrMatchingRelationship(novel.Bible, src);
                if (existing is not null)
                {
                    if (options.UpdateLinkedExistingCards && existing.IsEnabled)
                    {
                        existing.FromCharacterName = src.FromCharacterName.Trim();
                        existing.ToCharacterName = src.ToCharacterName.Trim();
                        existing.RelationType = src.RelationType.Trim();
                        existing.Description = src.Description.Trim();
                        src.LinkedStoryBibleId = existing.Id;
                        result.UpdatedRelationshipCount++;
                        result.NovelModified = true;
                    }
                    else
                    {
                        src.LinkedStoryBibleId ??= existing.Id;
                    }
                }
                else
                {
                    var added = new CharacterRelationship
                    {
                        IsEnabled = true,
                        FromCharacterName = src.FromCharacterName.Trim(),
                        ToCharacterName = src.ToCharacterName.Trim(),
                        RelationType = src.RelationType.Trim(),
                        Description = src.Description.Trim()
                    };
                    novel.Bible.Relationships.Add(added);
                    src.LinkedStoryBibleId = added.Id;
                    result.AddedRelationshipCount++;
                    result.NovelModified = true;
                }
            }
        }

        if (options.ApplyLoreEntries)
        {
            foreach (var src in concept.LoreEntries.Where(l => !string.IsNullOrWhiteSpace(l.Name)))
            {
                var existing = FindLinkedOrMatchingLore(novel.Bible, src);
                if (existing is not null)
                {
                    if (options.UpdateLinkedExistingCards && existing.IsEnabled)
                    {
                        existing.Name = src.Name.Trim();
                        existing.Category = src.Category;
                        if (!string.IsNullOrWhiteSpace(src.Summary)) existing.Summary = src.Summary.Trim();
                        if (!string.IsNullOrWhiteSpace(src.Details)) existing.Details = src.Details.Trim();
                        src.LinkedStoryBibleId = existing.Id;
                        result.UpdatedLoreCount++;
                        result.NovelModified = true;
                    }
                    else
                    {
                        src.LinkedStoryBibleId ??= existing.Id;
                    }
                }
                else
                {
                    var added = new LoreEntry
                    {
                        IsEnabled = true,
                        Name = src.Name.Trim(),
                        Category = src.Category,
                        Summary = src.Summary.Trim(),
                        Details = src.Details.Trim()
                    };
                    novel.Bible.LoreEntries.Add(added);
                    src.LinkedStoryBibleId = added.Id;
                    result.AddedLoreCount++;
                    result.NovelModified = true;
                }
            }
        }

        if (options.ApplyForeshadowings)
        {
            foreach (var src in concept.Foreshadowings.Where(f => !string.IsNullOrWhiteSpace(f.Title)))
            {
                var existing = FindLinkedOrMatchingForeshadowing(novel.Bible, src);
                if (existing is not null)
                {
                    if (options.UpdateLinkedExistingCards)
                    {
                        existing.Title = src.Title.Trim();
                        if (!string.IsNullOrWhiteSpace(src.Description)) existing.Description = src.Description.Trim();
                        if (!string.IsNullOrWhiteSpace(src.PlannedPlantPoint)) existing.PlantedInEpisode = src.PlannedPlantPoint.Trim();
                        if (!string.IsNullOrWhiteSpace(src.PlannedPayoffPoint)) existing.ResolutionNotes = src.PlannedPayoffPoint.Trim();
                        src.LinkedStoryBibleId = existing.Id;
                        result.UpdatedForeshadowingCount++;
                        result.NovelModified = true;
                    }
                    else
                    {
                        src.LinkedStoryBibleId ??= existing.Id;
                    }
                }
                else
                {
                    var added = new ForeshadowingEntry
                    {
                        Title = src.Title.Trim(),
                        Description = src.Description.Trim(),
                        PlantedInEpisode = src.PlannedPlantPoint.Trim(),
                        ResolutionNotes = src.PlannedPayoffPoint.Trim(),
                        Status = ForeshadowingStatus.Unresolved
                    };
                    novel.Bible.Foreshadowings.Add(added);
                    src.LinkedStoryBibleId = added.Id;
                    result.AddedForeshadowingCount++;
                    result.NovelModified = true;
                }
            }
        }

        // 3. Structure Handoff (BatchDraft or NovelTree)
        if (options.StructureTarget == ConceptStructureHandoffTarget.BatchDraft && concept.ChapterPlans.Count > 0)
        {
            ApplyHandoffToBatchDraft(repository, novel, currentEpisodes, session, result);
        }
        else if (options.StructureTarget == ConceptStructureHandoffTarget.NovelTree && concept.ChapterPlans.Count > 0)
        {
            ApplyHandoffToNovelTree(repository, novel, currentEpisodes, session, result);
        }

        if (result.NovelModified)
        {
            novel.Bible.LastUpdatedAt = DateTimeOffset.Now;
            repository.SaveNovel(novel, currentEpisodes.ToList());
        }

        if (options.PersistConsultationSession)
        {
            session.LastHandedOffAt = DateTimeOffset.Now;
            var md = ConsultationConceptService.BuildStandaloneConceptMarkdown(novel, session);
            repository.SaveConsultationSession(novel, session, md);
        }

        return result;
    }

    private static void ApplyHandoffToBatchDraft(
        WorkspaceRepository repository,
        NovelProject novel,
        IList<NovelEpisode> currentEpisodes,
        ConsultationSession session,
        ConsultationHandoffResult result)
    {
        var concept = session.Concept;
        var draft = repository.LoadBatchPlanDraft(novel) ?? new BatchPlanDraft
        {
            NovelId = novel.Id,
            DefaultTargetWordCount = 3000
        };

        var overall = BuildBatchOverallConceptText(concept, session.SeedPlot);
        if (!string.IsNullOrWhiteSpace(overall))
        {
            draft.OverallConceptAndEnding = overall;
        }

        var nextDisplayNum = Math.Max(
            currentEpisodes.Count > 0 ? currentEpisodes.Max(e => e.EpisodeNumber) + 1 : 1,
            draft.Items.Count > 0 ? draft.Items.Max(i => i.DisplayEpisodeNumber) + 1 : 1);

        var chapterCount = concept.ChapterPlans.Count;
        draft.TargetChapterMode = chapterCount > 1
            ? BatchTargetChapterMode.AutoMultiChapter
            : BatchTargetChapterMode.NewChapter;

        var episodeById = currentEpisodes.ToDictionary(e => e.Id, StringComparer.Ordinal);
        var addedItems = 0;

        foreach (var chPlan in concept.ChapterPlans.OrderBy(c => c.Order))
        {
            var matchedChapter = !string.IsNullOrWhiteSpace(chPlan.LinkedChapterId)
                ? novel.Chapters.FirstOrDefault(c => string.Equals(c.Id, chPlan.LinkedChapterId, StringComparison.Ordinal))
                : novel.Chapters.FirstOrDefault(c => string.Equals(c.Title.Trim(), chPlan.Title.Trim(), StringComparison.OrdinalIgnoreCase));

            var chapterKey = $"consult:{chPlan.Id}";
            if (chapterCount == 1)
            {
                if (matchedChapter is not null)
                {
                    draft.TargetChapterMode = BatchTargetChapterMode.ExistingChapter;
                    draft.TargetChapterId = matchedChapter.Id;
                }
                else
                {
                    draft.TargetChapterMode = BatchTargetChapterMode.NewChapter;
                    draft.NewChapterTitle = chPlan.Title.Trim();
                }
            }

            foreach (var epPlan in chPlan.Episodes.OrderBy(e => e.Order))
            {
                // Never overwrite an already-written episode!
                if (!string.IsNullOrWhiteSpace(epPlan.LinkedEpisodeId) &&
                    episodeById.TryGetValue(epPlan.LinkedEpisodeId, out var linkedEp))
                {
                    if (repository.HasExistingEpisodeBody(novel, linkedEp))
                    {
                        result.SkippedWrittenEpisodeCount++;
                        continue;
                    }
                }

                // Deduplicate against already queued items with same title + outline or same linked episode
                var existingItem = draft.Items.FirstOrDefault(i =>
                    (!string.IsNullOrWhiteSpace(epPlan.LinkedEpisodeId) && string.Equals(i.ExistingEpisodeId, epPlan.LinkedEpisodeId, StringComparison.Ordinal)) ||
                    (string.Equals(i.ProposedChapterKey, chapterKey, StringComparison.Ordinal) &&
                     string.Equals(i.Title.Trim(), epPlan.Title.Trim(), StringComparison.OrdinalIgnoreCase)));

                if (existingItem is not null)
                {
                    if (!existingItem.IsCommitted)
                    {
                        existingItem.Title = epPlan.Title.Trim();
                        existingItem.OutlineMemo = epPlan.OutlineMemo.Trim();
                        existingItem.TargetWordCount = Math.Clamp(epPlan.TargetWordCount <= 0 ? 3000 : epPlan.TargetWordCount, 300, 30000);
                    }
                    continue;
                }

                draft.Items.Add(new BatchPlanItem
                {
                    IsIncluded = true,
                    ExistingEpisodeId = epPlan.LinkedEpisodeId,
                    ExistingChapterId = matchedChapter?.Id,
                    ProposedChapterKey = matchedChapter is null ? chapterKey : string.Empty,
                    ProposedChapterTitle = matchedChapter is null ? chPlan.Title.Trim() : matchedChapter.DisplayTitle,
                    OrderIndex = draft.Items.Count,
                    DisplayEpisodeNumber = nextDisplayNum++,
                    Title = epPlan.Title.Trim(),
                    OutlineMemo = epPlan.OutlineMemo.Trim(),
                    TargetWordCount = Math.Clamp(epPlan.TargetWordCount <= 0 ? 3000 : epPlan.TargetWordCount, 300, 30000),
                    IsUserEdited = true,
                    IsCommitted = false
                });
                addedItems++;
            }
        }

        if (addedItems > 0 || !string.IsNullOrWhiteSpace(overall))
        {
            draft.EpisodeCountToAdd = Math.Max(1, draft.Items.Count(i => !i.IsCommitted));
            repository.SaveBatchPlanDraft(novel, draft);
            result.BatchDraftUpdated = true;
            result.AddedBatchPlanItemCount = addedItems;
            result.ResultingBatchDraft = draft;
        }
    }

    private static void ApplyHandoffToNovelTree(
        WorkspaceRepository repository,
        NovelProject novel,
        IList<NovelEpisode> currentEpisodes,
        ConsultationSession session,
        ConsultationHandoffResult result)
    {
        var concept = session.Concept;
        var episodeById = currentEpisodes.ToDictionary(e => e.Id, StringComparer.Ordinal);
        var nextEpisodeNumber = currentEpisodes.Count > 0 ? currentEpisodes.Max(e => e.EpisodeNumber) + 1 : 1;

        foreach (var chPlan in concept.ChapterPlans.OrderBy(c => c.Order))
        {
            NovelChapter? targetChapter = null;
            if (!string.IsNullOrWhiteSpace(chPlan.LinkedChapterId))
            {
                targetChapter = novel.Chapters.FirstOrDefault(c => string.Equals(c.Id, chPlan.LinkedChapterId, StringComparison.Ordinal));
            }
            targetChapter ??= novel.Chapters.FirstOrDefault(c =>
                string.Equals(c.Title.Trim(), chPlan.Title.Trim(), StringComparison.OrdinalIgnoreCase));

            // Reuse default empty first chapter if novel has 0 episodes and 1 default chapter
            if (targetChapter is null &&
                currentEpisodes.Count == 0 &&
                novel.Chapters.Count == 1 &&
                string.IsNullOrWhiteSpace(novel.Chapters[0].Summary) &&
                result.AddedChapterCount == 0)
            {
                targetChapter = novel.Chapters[0];
                targetChapter.Title = chPlan.Title.Trim();
                targetChapter.Summary = chPlan.Summary.Trim();
                result.NovelModified = true;
            }
            else if (targetChapter is null)
            {
                var nextChapterNum = novel.Chapters.Count > 0
                    ? novel.Chapters.Max(c => c.EffectiveChapterNumber) + 1
                    : 1;
                targetChapter = new NovelChapter
                {
                    Order = novel.Chapters.Count,
                    ChapterNumber = nextChapterNum,
                    Title = chPlan.Title.Trim(),
                    Summary = chPlan.Summary.Trim()
                };
                novel.Chapters.Add(targetChapter);
                result.AddedChapterCount++;
                result.NovelModified = true;
            }
            else if (string.IsNullOrWhiteSpace(targetChapter.Summary) && !string.IsNullOrWhiteSpace(chPlan.Summary))
            {
                targetChapter.Summary = chPlan.Summary.Trim();
                result.NovelModified = true;
            }

            chPlan.LinkedChapterId = targetChapter.Id;

            var existingInChapter = currentEpisodes.Where(e => string.Equals(e.ChapterId, targetChapter.Id, StringComparison.Ordinal)).ToList();
            var nextSortOrder = existingInChapter.Count > 0
                ? existingInChapter.Max(e => e.SortOrder ?? 0) + 1
                : 0;

            foreach (var epPlan in chPlan.Episodes.OrderBy(e => e.Order))
            {
                if (!string.IsNullOrWhiteSpace(epPlan.LinkedEpisodeId) &&
                    episodeById.TryGetValue(epPlan.LinkedEpisodeId, out var existingEp))
                {
                    // NEVER overwrite an episode that already has prose!
                    if (repository.HasExistingEpisodeBody(novel, existingEp))
                    {
                        result.SkippedWrittenEpisodeCount++;
                        continue;
                    }

                    // Update unwritten linked episode metadata/outline only
                    existingEp.Title = epPlan.Title.Trim();
                    existingEp.OutlineMemo = epPlan.OutlineMemo.Trim();
                    existingEp.TargetWordCount = Math.Clamp(epPlan.TargetWordCount <= 0 ? 3000 : epPlan.TargetWordCount, 300, 30000);
                    repository.SaveEpisode(novel, existingEp);
                    continue;
                }

                var newEp = new NovelEpisode
                {
                    NovelId = novel.Id,
                    ChapterId = targetChapter.Id,
                    EpisodeNumber = nextEpisodeNumber++,
                    SortOrder = nextSortOrder++,
                    Title = epPlan.Title.Trim(),
                    OutlineMemo = epPlan.OutlineMemo.Trim(),
                    TargetWordCount = Math.Clamp(epPlan.TargetWordCount <= 0 ? 3000 : epPlan.TargetWordCount, 300, 30000),
                    Status = EpisodeStatus.Drafting,
                    BodyText = string.Empty,
                    IsBodyLoaded = true
                };

                repository.SaveEpisode(novel, newEp);
                currentEpisodes.Add(newEp);
                episodeById[newEp.Id] = newEp;
                epPlan.LinkedEpisodeId = newEp.Id;
                result.AddedEpisodeCount++;
                result.CreatedEpisodes.Add(newEp);
                result.NovelModified = true;
            }
        }
    }

    private static string BuildCombinedSynopsis(NovelConceptDocument concept)
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(concept.ThemeAndHook.Value))
        {
            sb.AppendLine(concept.ThemeAndHook.Value.Trim());
        }
        if (!string.IsNullOrWhiteSpace(concept.Synopsis.Value))
        {
            if (sb.Length > 0) sb.AppendLine();
            sb.AppendLine(concept.Synopsis.Value.Trim());
        }
        if (!string.IsNullOrWhiteSpace(concept.EndingPlan.Value))
        {
            if (sb.Length > 0) sb.AppendLine();
            sb.AppendLine($"[{LocalizationService.Instance.Get("Consult.Section.EndingPlan")}]");
            sb.AppendLine(concept.EndingPlan.Value.Trim());
        }
        return sb.ToString().Trim();
    }

    private static string BuildBatchOverallConceptText(NovelConceptDocument concept, string seedPlot)
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(concept.Synopsis.Value))
        {
            sb.AppendLine(concept.Synopsis.Value.Trim());
        }
        else if (!string.IsNullOrWhiteSpace(seedPlot))
        {
            sb.AppendLine(seedPlot.Trim());
        }

        if (!string.IsNullOrWhiteSpace(concept.EndingPlan.Value))
        {
            if (sb.Length > 0) sb.AppendLine();
            sb.AppendLine($"[{LocalizationService.Instance.Get("Consult.Section.EndingPlan")}]");
            sb.AppendLine(concept.EndingPlan.Value.Trim());
        }

        return sb.ToString().Trim();
    }

    private static int ImportScalarIfEmpty(LockableTextField target, string sourceValue, bool markConfirmed)
    {
        if (string.IsNullOrWhiteSpace(sourceValue) || !string.IsNullOrWhiteSpace(target.Value) || target.IsConfirmed)
        {
            return 0;
        }

        target.Value = sourceValue.Trim();
        target.IsConfirmed = markConfirmed;
        target.UpdatedBy = ConceptEditSource.ImportedFromNovel;
        target.UpdatedAt = DateTimeOffset.Now;
        return 1;
    }

    private static bool TryMergeText(string existing, string incoming, ConceptFieldMergeMode mode, out string merged)
    {
        merged = existing;
        if (string.IsNullOrWhiteSpace(incoming))
        {
            return false;
        }

        var trimmedIncoming = incoming.Trim();
        if (string.IsNullOrWhiteSpace(existing))
        {
            merged = trimmedIncoming;
            return true;
        }

        if (string.Equals(existing.Trim(), trimmedIncoming, StringComparison.Ordinal))
        {
            return false;
        }

        switch (mode)
        {
            case ConceptFieldMergeMode.KeepExisting:
                return false;
            case ConceptFieldMergeMode.Overwrite:
                merged = trimmedIncoming;
                return true;
            case ConceptFieldMergeMode.Append:
                merged = $"{existing.TrimEnd()}{Environment.NewLine}{Environment.NewLine}{trimmedIncoming}";
                return true;
            default:
                return false;
        }
    }

    private static CharacterProfile? FindLinkedOrMatchingCharacter(StoryBible bible, ConceptCharacterCard src)
    {
        if (!string.IsNullOrWhiteSpace(src.LinkedStoryBibleId))
        {
            var byId = bible.Characters.FirstOrDefault(c => string.Equals(c.Id, src.LinkedStoryBibleId, StringComparison.Ordinal));
            if (byId is not null) return byId;
        }
        return bible.Characters.FirstOrDefault(c =>
            c.IsEnabled &&
            string.Equals(c.Name.Trim(), src.Name.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    private static CharacterRelationship? FindLinkedOrMatchingRelationship(StoryBible bible, ConceptRelationshipCard src)
    {
        if (!string.IsNullOrWhiteSpace(src.LinkedStoryBibleId))
        {
            var byId = bible.Relationships.FirstOrDefault(r => string.Equals(r.Id, src.LinkedStoryBibleId, StringComparison.Ordinal));
            if (byId is not null) return byId;
        }
        return bible.Relationships.FirstOrDefault(r =>
            r.IsEnabled &&
            string.Equals(r.FromCharacterName.Trim(), src.FromCharacterName.Trim(), StringComparison.OrdinalIgnoreCase) &&
            string.Equals(r.ToCharacterName.Trim(), src.ToCharacterName.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    private static LoreEntry? FindLinkedOrMatchingLore(StoryBible bible, ConceptLoreCard src)
    {
        if (!string.IsNullOrWhiteSpace(src.LinkedStoryBibleId))
        {
            var byId = bible.LoreEntries.FirstOrDefault(l => string.Equals(l.Id, src.LinkedStoryBibleId, StringComparison.Ordinal));
            if (byId is not null) return byId;
        }
        return bible.LoreEntries.FirstOrDefault(l =>
            l.IsEnabled &&
            string.Equals(l.Name.Trim(), src.Name.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    private static ForeshadowingEntry? FindLinkedOrMatchingForeshadowing(StoryBible bible, ConceptForeshadowingCard src)
    {
        if (!string.IsNullOrWhiteSpace(src.LinkedStoryBibleId))
        {
            var byId = bible.Foreshadowings.FirstOrDefault(f => string.Equals(f.Id, src.LinkedStoryBibleId, StringComparison.Ordinal));
            if (byId is not null) return byId;
        }
        return bible.Foreshadowings.FirstOrDefault(f =>
            string.Equals(f.Title.Trim(), src.Title.Trim(), StringComparison.OrdinalIgnoreCase));
    }
}
