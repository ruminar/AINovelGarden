using System.Security.Cryptography;
using System.Text;
using AINovelGarden.Models;

namespace AINovelGarden.Services;

public sealed record ConceptProposalApplyBatchResult(
    int AppliedCount,
    int SkippedConfirmedCount,
    int SkippedStaleCount,
    int SkippedInvalidCount);

/// <summary>
/// Manages structured novel concept updates during Consultation Mode:
/// - Enforces code-level protection of user-confirmed (locked) scalar fields and cards.
/// - Stages AI proposals without mutating the concept until explicitly approved.
/// - Detects stale proposals when the user manually edited a target after proposal generation.
/// - Renders human-readable standalone Markdown (consultation-concept.md).
/// </summary>
public static class ConsultationConceptService
{
    public static List<ConceptUpdateProposal> StageProposals(
        NovelConceptDocument concept,
        IEnumerable<ConceptUpdateProposal> incoming,
        IList<ConceptUpdateProposal> existingPending,
        string? sourceTurnId = null)
    {
        concept.EnsureNonNullMembers();
        var added = new List<ConceptUpdateProposal>();

        foreach (var raw in incoming)
        {
            if (raw is null)
            {
                continue;
            }

            raw.Payload ??= new ConceptProposalPayload();
            if (!HasEffectivePayload(raw))
            {
                continue;
            }

            NormalizeTargetReference(concept, raw);
            raw.SourceTurnId ??= sourceTurnId;
            raw.Status = ConceptProposalStatus.Pending;
            raw.TargetsConfirmedItem = IsTargetConfirmed(concept, raw);
            raw.BeforePreview = BuildBeforePreview(concept, raw);
            raw.AfterPreview = BuildAfterPreview(raw);
            raw.TargetSnapshotFingerprint = ComputeTargetFingerprint(concept, raw);
            if (string.IsNullOrWhiteSpace(raw.TargetDisplayName))
            {
                raw.TargetDisplayName = ResolveDefaultDisplayName(raw);
            }

            // Skip exact duplicate pending proposal
            var duplicate = existingPending.Any(p =>
                p.Status == ConceptProposalStatus.Pending &&
                p.Section == raw.Section &&
                p.Operation == raw.Operation &&
                string.Equals(p.TargetItemId ?? string.Empty, raw.TargetItemId ?? string.Empty, StringComparison.Ordinal) &&
                string.Equals(p.AfterPreview, raw.AfterPreview, StringComparison.Ordinal));
            if (duplicate)
            {
                continue;
            }

            existingPending.Add(raw);
            added.Add(raw);
        }

        return added;
    }

    public static void ReevaluateProposalStates(
        NovelConceptDocument concept,
        IEnumerable<ConceptUpdateProposal> proposals)
    {
        concept.EnsureNonNullMembers();
        foreach (var proposal in proposals)
        {
            if (proposal.Status != ConceptProposalStatus.Pending)
            {
                continue;
            }

            NormalizeTargetReference(concept, proposal);
            proposal.TargetsConfirmedItem = IsTargetConfirmed(concept, proposal);
            proposal.BeforePreview = BuildBeforePreview(concept, proposal);
        }
    }

    public static bool IsTargetConfirmed(NovelConceptDocument concept, ConceptUpdateProposal proposal)
    {
        concept.EnsureNonNullMembers();

        if (NovelConceptDocument.IsScalarSection(proposal.Section))
        {
            return concept.GetScalarField(proposal.Section)?.IsConfirmed == true;
        }

        if (proposal.Operation == ConceptProposalOperation.AddItem)
        {
            // Adding a brand-new item does not overwrite a locked item unless it collides with an existing confirmed card of the exact same identity
            var existingMatch = FindMatchingCardConfirmedState(concept, proposal);
            return existingMatch == true;
        }

        return FindMatchingCardConfirmedState(concept, proposal) == true;
    }

    public static bool IsProposalStale(NovelConceptDocument concept, ConceptUpdateProposal proposal)
    {
        if (string.IsNullOrWhiteSpace(proposal.TargetSnapshotFingerprint))
        {
            return false;
        }

        var current = ComputeTargetFingerprint(concept, proposal);
        return !string.Equals(current, proposal.TargetSnapshotFingerprint, StringComparison.Ordinal);
    }

    public static bool TryApplyProposal(
        NovelConceptDocument concept,
        ConceptUpdateProposal proposal,
        out string? blockReason,
        bool allowStaleOverride = false)
    {
        blockReason = null;
        concept.EnsureNonNullMembers();

        if (proposal.Status != ConceptProposalStatus.Pending)
        {
            blockReason = LocalizationService.Instance.Get("Consult.Proposal.AlreadyProcessed");
            return false;
        }

        NormalizeTargetReference(concept, proposal);
        proposal.TargetsConfirmedItem = IsTargetConfirmed(concept, proposal);

        // Hard code-level guard: confirmed (locked) targets can NEVER be overwritten by AI proposals.
        if (proposal.TargetsConfirmedItem)
        {
            blockReason = LocalizationService.Instance.Format(
                "Consult.Proposal.BlockedConfirmed",
                proposal.TargetDisplayName);
            return false;
        }

        if (!allowStaleOverride && IsProposalStale(concept, proposal))
        {
            blockReason = LocalizationService.Instance.Format(
                "Consult.Proposal.BlockedStale",
                proposal.TargetDisplayName);
            return false;
        }

        if (!ApplyMutation(concept, proposal))
        {
            blockReason = LocalizationService.Instance.Get("Consult.Proposal.InvalidPayload");
            return false;
        }

        proposal.Status = ConceptProposalStatus.Applied;
        return true;
    }

    public static ConceptProposalApplyBatchResult ApplyAllUnlockedPending(
        NovelConceptDocument concept,
        IList<ConceptUpdateProposal> proposals)
    {
        concept.EnsureNonNullMembers();
        var applied = 0;
        var skippedConfirmed = 0;
        var skippedStale = 0;
        var skippedInvalid = 0;

        foreach (var proposal in proposals.Where(p => p.Status == ConceptProposalStatus.Pending).ToList())
        {
            NormalizeTargetReference(concept, proposal);
            proposal.TargetsConfirmedItem = IsTargetConfirmed(concept, proposal);

            if (proposal.TargetsConfirmedItem)
            {
                skippedConfirmed++;
                continue;
            }

            if (IsProposalStale(concept, proposal))
            {
                skippedStale++;
                continue;
            }

            if (ApplyMutation(concept, proposal))
            {
                proposal.Status = ConceptProposalStatus.Applied;
                applied++;
            }
            else
            {
                skippedInvalid++;
            }
        }

        // Refresh lock/before snapshots for any remaining pending proposals
        ReevaluateProposalStates(concept, proposals);
        return new ConceptProposalApplyBatchResult(applied, skippedConfirmed, skippedStale, skippedInvalid);
    }

    public static void RejectProposal(ConceptUpdateProposal proposal)
    {
        if (proposal.Status == ConceptProposalStatus.Pending)
        {
            proposal.Status = ConceptProposalStatus.Rejected;
        }
    }

    public static void RejectAllPending(IEnumerable<ConceptUpdateProposal> proposals)
    {
        foreach (var proposal in proposals)
        {
            if (proposal.Status == ConceptProposalStatus.Pending)
            {
                proposal.Status = ConceptProposalStatus.Rejected;
            }
        }
    }

    public static string BuildStandaloneConceptMarkdown(NovelProject novel, ConsultationSession session)
    {
        session.EnsureNonNullMembers();
        var loc = LocalizationService.Instance;
        var concept = session.Concept;
        var sb = new StringBuilder();

        var title = !string.IsNullOrWhiteSpace(concept.Title.Value) ? concept.Title.Value.Trim() : novel.DisplayTitle;
        sb.AppendLine($"# {title} - {loc.Get("Consult.Md.HeaderSuffix")}");
        sb.AppendLine();
        sb.AppendLine($"- {loc.Get("Consult.Md.UpdatedAt")}: {session.UpdatedAt:yyyy/MM/dd HH:mm}");
        sb.AppendLine();

        if (!string.IsNullOrWhiteSpace(session.SeedPlot))
        {
            sb.AppendLine($"## {loc.Get("Consult.Md.SeedPlot")}");
            sb.AppendLine(session.SeedPlot.Trim());
            sb.AppendLine();
        }

        AppendScalarSection(sb, loc.Get("Consult.Section.Title"), concept.Title);
        AppendScalarSection(sb, loc.Get("Consult.Section.Genre"), concept.Genre);
        AppendScalarSection(sb, loc.Get("Consult.Section.ThemeAndHook"), concept.ThemeAndHook);
        AppendScalarSection(sb, loc.Get("Consult.Section.Synopsis"), concept.Synopsis);
        AppendScalarSection(sb, loc.Get("Consult.Section.EndingPlan"), concept.EndingPlan);
        AppendScalarSection(sb, loc.Get("Consult.Section.WorldSetting"), concept.WorldSetting);
        AppendScalarSection(sb, loc.Get("Consult.Section.StyleGuide"), concept.StyleGuide);
        AppendScalarSection(sb, loc.Get("Consult.Section.ArtStyleHint"), concept.ArtStyleHint);

        if (concept.Characters.Count > 0)
        {
            sb.AppendLine($"## {loc.Get("Consult.Section.Character")}");
            foreach (var c in concept.Characters)
            {
                var lockTag = c.IsConfirmed ? " 🔒" : string.Empty;
                var reading = string.IsNullOrWhiteSpace(c.Reading) ? string.Empty : $" ({c.Reading})";
                sb.AppendLine($"### {c.DisplayName}{reading}{lockTag}");
                if (!string.IsNullOrWhiteSpace(c.Role)) sb.AppendLine($"- {loc.Get("Bible.Char.RoleLabel")}: {c.Role}");
                if (!string.IsNullOrWhiteSpace(c.Appearance)) sb.AppendLine($"- {loc.Get("Bible.Char.AppearanceLabel")}: {c.Appearance}");
                if (!string.IsNullOrWhiteSpace(c.Personality)) sb.AppendLine($"- {loc.Get("Bible.Char.PersonalityLabel")}: {c.Personality}");
                if (!string.IsNullOrWhiteSpace(c.SpeechStyle)) sb.AppendLine($"- {loc.Get("Bible.Char.SpeechStyleLabel")}: {c.SpeechStyle}");
                if (!string.IsNullOrWhiteSpace(c.Abilities)) sb.AppendLine($"- {loc.Get("Bible.Char.AbilitiesLabel")}: {c.Abilities}");
                if (!string.IsNullOrWhiteSpace(c.Notes)) sb.AppendLine($"- {loc.Get("Consult.Char.NotesLabel")}: {c.Notes}");
                sb.AppendLine();
            }
        }

        if (concept.Relationships.Count > 0)
        {
            sb.AppendLine($"## {loc.Get("Consult.Section.Relationship")}");
            foreach (var r in concept.Relationships)
            {
                var lockTag = r.IsConfirmed ? " 🔒" : string.Empty;
                sb.AppendLine($"- **{r.FromCharacterName} ⇔ {r.ToCharacterName}** ({r.RelationType}){lockTag}: {r.Description}");
            }
            sb.AppendLine();
        }

        if (concept.LoreEntries.Count > 0)
        {
            sb.AppendLine($"## {loc.Get("Consult.Section.Lore")}");
            foreach (var l in concept.LoreEntries)
            {
                var lockTag = l.IsConfirmed ? " 🔒" : string.Empty;
                sb.AppendLine($"### {l.Name}{lockTag}");
                if (!string.IsNullOrWhiteSpace(l.Summary)) sb.AppendLine(l.Summary);
                if (!string.IsNullOrWhiteSpace(l.Details)) sb.AppendLine(l.Details);
                sb.AppendLine();
            }
        }

        if (concept.Foreshadowings.Count > 0)
        {
            sb.AppendLine($"## {loc.Get("Consult.Section.Foreshadowing")}");
            foreach (var f in concept.Foreshadowings)
            {
                var lockTag = f.IsConfirmed ? " 🔒" : string.Empty;
                sb.AppendLine($"- **{f.Title}**{lockTag}: {f.Description}");
                if (!string.IsNullOrWhiteSpace(f.PlannedPlantPoint)) sb.AppendLine($"  - {loc.Get("Consult.Foreshadowing.PlantLabel")}: {f.PlannedPlantPoint}");
                if (!string.IsNullOrWhiteSpace(f.PlannedPayoffPoint)) sb.AppendLine($"  - {loc.Get("Consult.Foreshadowing.PayoffLabel")}: {f.PlannedPayoffPoint}");
            }
            sb.AppendLine();
        }

        if (concept.ChapterPlans.Count > 0)
        {
            sb.AppendLine($"## {loc.Get("Consult.Section.ChapterPlan")}");
            foreach (var ch in concept.ChapterPlans.OrderBy(c => c.Order))
            {
                var lockTag = ch.IsConfirmed ? " 🔒" : string.Empty;
                sb.AppendLine($"### {ch.Title}{lockTag}");
                if (!string.IsNullOrWhiteSpace(ch.Summary)) sb.AppendLine(ch.Summary);
                foreach (var ep in ch.Episodes.OrderBy(e => e.Order))
                {
                    var epLock = ep.IsConfirmed ? " 🔒" : string.Empty;
                    sb.AppendLine($"- **{ep.Title}** ({ep.TargetWordCount}){epLock}: {ep.OutlineMemo}");
                }
                sb.AppendLine();
            }
        }

        return sb.ToString().TrimEnd() + Environment.NewLine;
    }

    /// <summary>
    /// Clears every unlocked scalar field, unlocked card, unlocked episode inside an unlocked chapter,
    /// and pending proposal across ALL tabs while strictly preserving all locked (IsConfirmed == true) items.
    /// </summary>
    public static int ClearUnlockedItems(NovelConceptDocument concept, IList<ConceptUpdateProposal> pendingProposals) =>
        ClearUnlockedItemsForSubTab(concept, pendingProposals, subTab: null);

    /// <summary>
    /// Clears unlocked items and matching pending proposals for a specific Consultation sub-tab
    /// ("Premise", "World", "Characters", "Relationships", "Lore", "Foreshadowing", "Chapters"),
    /// or across ALL tabs when <paramref name="subTab"/> is null/empty.
    /// Strictly preserves all locked (IsConfirmed == true) items.
    /// </summary>
    public static int ClearUnlockedItemsForSubTab(
        NovelConceptDocument concept,
        IList<ConceptUpdateProposal> pendingProposals,
        string? subTab)
    {
        concept.EnsureNonNullMembers();
        var clearAll = string.IsNullOrWhiteSpace(subTab);
        var cleared = 0;

        static int ClearScalarIfUnlocked(LockableTextField field)
        {
            if (field.IsConfirmed || string.IsNullOrEmpty(field.Value))
            {
                return 0;
            }
            field.Value = string.Empty;
            field.UpdatedBy = ConceptEditSource.User;
            field.UpdatedAt = DateTimeOffset.Now;
            return 1;
        }

        if (clearAll || string.Equals(subTab, "Premise", StringComparison.OrdinalIgnoreCase))
        {
            cleared += ClearScalarIfUnlocked(concept.Title);
            cleared += ClearScalarIfUnlocked(concept.Genre);
            cleared += ClearScalarIfUnlocked(concept.ThemeAndHook);
            cleared += ClearScalarIfUnlocked(concept.Synopsis);
            cleared += ClearScalarIfUnlocked(concept.EndingPlan);
        }

        if (clearAll || string.Equals(subTab, "World", StringComparison.OrdinalIgnoreCase))
        {
            cleared += ClearScalarIfUnlocked(concept.WorldSetting);
            cleared += ClearScalarIfUnlocked(concept.StyleGuide);
            cleared += ClearScalarIfUnlocked(concept.ArtStyleHint);
        }

        if (clearAll || string.Equals(subTab, "Characters", StringComparison.OrdinalIgnoreCase))
        {
            cleared += concept.Characters.RemoveAll(c => !c.IsConfirmed);
        }

        if (clearAll || string.Equals(subTab, "Relationships", StringComparison.OrdinalIgnoreCase))
        {
            cleared += concept.Relationships.RemoveAll(r => !r.IsConfirmed);
        }

        if (clearAll || string.Equals(subTab, "Lore", StringComparison.OrdinalIgnoreCase))
        {
            cleared += concept.LoreEntries.RemoveAll(l => !l.IsConfirmed);
        }

        if (clearAll || string.Equals(subTab, "Foreshadowing", StringComparison.OrdinalIgnoreCase))
        {
            cleared += concept.Foreshadowings.RemoveAll(f => !f.IsConfirmed);
        }

        if (clearAll || string.Equals(subTab, "Chapters", StringComparison.OrdinalIgnoreCase))
        {
            for (var i = concept.ChapterPlans.Count - 1; i >= 0; i--)
            {
                var ch = concept.ChapterPlans[i];
                if (ch.IsConfirmed)
                {
                    continue;
                }

                if (ch.Episodes.Any(e => e.IsConfirmed))
                {
                    cleared += ch.Episodes.RemoveAll(e => !e.IsConfirmed);
                    for (var epIdx = 0; epIdx < ch.Episodes.Count; epIdx++)
                    {
                        ch.Episodes[epIdx].Order = epIdx;
                    }
                }
                else
                {
                    concept.ChapterPlans.RemoveAt(i);
                    cleared++;
                }
            }
            for (var i = 0; i < concept.ChapterPlans.Count; i++)
            {
                concept.ChapterPlans[i].Order = i;
            }
        }

        for (var i = pendingProposals.Count - 1; i >= 0; i--)
        {
            var p = pendingProposals[i];
            if (p.Status != ConceptProposalStatus.Pending)
            {
                continue;
            }

            if (clearAll || DoesSectionBelongToSubTab(p.Section, subTab!))
            {
                pendingProposals.RemoveAt(i);
                cleared++;
            }
        }

        return cleared;
    }

    private static bool DoesSectionBelongToSubTab(ConceptSectionKind section, string subTab) => subTab switch
    {
        "Premise" => section is ConceptSectionKind.Title or ConceptSectionKind.Genre or ConceptSectionKind.ThemeAndHook or ConceptSectionKind.Synopsis or ConceptSectionKind.EndingPlan,
        "World" => section is ConceptSectionKind.WorldSetting or ConceptSectionKind.StyleGuide or ConceptSectionKind.ArtStyleHint,
        "Characters" => section == ConceptSectionKind.Character,
        "Relationships" => section == ConceptSectionKind.Relationship,
        "Lore" => section == ConceptSectionKind.Lore,
        "Foreshadowing" => section == ConceptSectionKind.Foreshadowing,
        "Chapters" => section == ConceptSectionKind.ChapterPlan,
        _ => false
    };

    private static void AppendScalarSection(StringBuilder sb, string heading, LockableTextField field)
    {
        if (string.IsNullOrWhiteSpace(field.Value))
        {
            return;
        }

        var lockTag = field.IsConfirmed ? " 🔒" : string.Empty;
        sb.AppendLine($"## {heading}{lockTag}");
        sb.AppendLine(field.Value.Trim());
        sb.AppendLine();
    }

    private static bool HasEffectivePayload(ConceptUpdateProposal proposal)
    {
        if (proposal.Operation == ConceptProposalOperation.RemoveItem)
        {
            return !NovelConceptDocument.IsScalarSection(proposal.Section) &&
                   (!string.IsNullOrWhiteSpace(proposal.TargetItemId) || !string.IsNullOrWhiteSpace(proposal.TargetDisplayName));
        }

        if (NovelConceptDocument.IsScalarSection(proposal.Section))
        {
            return !string.IsNullOrWhiteSpace(proposal.Payload.FieldValue);
        }

        return proposal.Section switch
        {
            ConceptSectionKind.Character => proposal.Payload.Character is not null &&
                                            (!string.IsNullOrWhiteSpace(proposal.Payload.Character.Name) ||
                                             !string.IsNullOrWhiteSpace(proposal.TargetItemId)),
            ConceptSectionKind.Relationship => proposal.Payload.Relationship is not null &&
                                               (!string.IsNullOrWhiteSpace(proposal.Payload.Relationship.FromCharacterName) ||
                                                !string.IsNullOrWhiteSpace(proposal.Payload.Relationship.ToCharacterName)),
            ConceptSectionKind.Lore => proposal.Payload.Lore is not null &&
                                       (!string.IsNullOrWhiteSpace(proposal.Payload.Lore.Name) ||
                                        !string.IsNullOrWhiteSpace(proposal.TargetItemId)),
            ConceptSectionKind.Foreshadowing => proposal.Payload.Foreshadowing is not null &&
                                                (!string.IsNullOrWhiteSpace(proposal.Payload.Foreshadowing.Title) ||
                                                 !string.IsNullOrWhiteSpace(proposal.TargetItemId)),
            ConceptSectionKind.ChapterPlan => proposal.Payload.ChapterPlan is not null &&
                                              (!string.IsNullOrWhiteSpace(proposal.Payload.ChapterPlan.Title) ||
                                               proposal.Payload.ChapterPlan.Episodes.Count > 0 ||
                                               !string.IsNullOrWhiteSpace(proposal.TargetItemId)),
            _ => false
        };
    }

    private static void NormalizeTargetReference(NovelConceptDocument concept, ConceptUpdateProposal proposal)
    {
        if (NovelConceptDocument.IsScalarSection(proposal.Section))
        {
            proposal.Operation = ConceptProposalOperation.SetField;
            proposal.TargetItemId = null;
            return;
        }

        // Resolve existing card by ID or natural name key so Update/Remove/Duplicate-Add accurately detect locks
        switch (proposal.Section)
        {
            case ConceptSectionKind.Character:
            {
                var name = proposal.Payload.Character?.Name ?? proposal.TargetDisplayName;
                var match = FindCharacter(concept, proposal.TargetItemId, name);
                if (match is not null)
                {
                    proposal.TargetItemId = match.Id;
                    if (string.IsNullOrWhiteSpace(proposal.TargetDisplayName) || NovelAiService.LooksLikeConceptCardId(proposal.TargetDisplayName))
                    {
                        proposal.TargetDisplayName = match.DisplayName;
                    }
                    if (proposal.Payload.Character is not null &&
                        (string.IsNullOrWhiteSpace(proposal.Payload.Character.Name) || NovelAiService.LooksLikeConceptCardId(proposal.Payload.Character.Name)))
                    {
                        proposal.Payload.Character.Name = match.Name;
                    }
                    if (proposal.Operation == ConceptProposalOperation.AddItem &&
                        string.Equals(match.Name.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        proposal.Operation = ConceptProposalOperation.UpdateItem;
                    }
                }
                break;
            }
            case ConceptSectionKind.Relationship:
            {
                var rel = proposal.Payload.Relationship;
                var match = FindRelationship(concept, proposal.TargetItemId, rel?.FromCharacterName, rel?.ToCharacterName, proposal.TargetDisplayName);
                if (match is not null)
                {
                    proposal.TargetItemId = match.Id;
                    if (proposal.Operation == ConceptProposalOperation.AddItem)
                    {
                        proposal.Operation = ConceptProposalOperation.UpdateItem;
                    }
                }
                break;
            }
            case ConceptSectionKind.Lore:
            {
                var name = proposal.Payload.Lore?.Name ?? proposal.TargetDisplayName;
                var match = FindLore(concept, proposal.TargetItemId, name);
                if (match is not null)
                {
                    proposal.TargetItemId = match.Id;
                    if (proposal.Operation == ConceptProposalOperation.AddItem &&
                        string.Equals(match.Name.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        proposal.Operation = ConceptProposalOperation.UpdateItem;
                    }
                }
                break;
            }
            case ConceptSectionKind.Foreshadowing:
            {
                var title = proposal.Payload.Foreshadowing?.Title ?? proposal.TargetDisplayName;
                var match = FindForeshadowing(concept, proposal.TargetItemId, title);
                if (match is not null)
                {
                    proposal.TargetItemId = match.Id;
                    if (proposal.Operation == ConceptProposalOperation.AddItem &&
                        string.Equals(match.Title.Trim(), title.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        proposal.Operation = ConceptProposalOperation.UpdateItem;
                    }
                }
                break;
            }
            case ConceptSectionKind.ChapterPlan:
            {
                var title = proposal.Payload.ChapterPlan?.Title ?? proposal.TargetDisplayName;
                var match = FindChapterPlan(concept, proposal.TargetItemId, title);
                if (match is not null)
                {
                    proposal.TargetItemId = match.Id;
                    if (proposal.Operation == ConceptProposalOperation.AddItem &&
                        string.Equals(match.Title.Trim(), title.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        proposal.Operation = ConceptProposalOperation.UpdateItem;
                    }
                }
                break;
            }
        }
    }

    private static bool? FindMatchingCardConfirmedState(NovelConceptDocument concept, ConceptUpdateProposal proposal)
    {
        return proposal.Section switch
        {
            ConceptSectionKind.Character => FindCharacter(concept, proposal.TargetItemId, proposal.Payload.Character?.Name ?? proposal.TargetDisplayName)?.IsConfirmed,
            ConceptSectionKind.Relationship => FindRelationship(concept, proposal.TargetItemId, proposal.Payload.Relationship?.FromCharacterName, proposal.Payload.Relationship?.ToCharacterName, proposal.TargetDisplayName)?.IsConfirmed,
            ConceptSectionKind.Lore => FindLore(concept, proposal.TargetItemId, proposal.Payload.Lore?.Name ?? proposal.TargetDisplayName)?.IsConfirmed,
            ConceptSectionKind.Foreshadowing => FindForeshadowing(concept, proposal.TargetItemId, proposal.Payload.Foreshadowing?.Title ?? proposal.TargetDisplayName)?.IsConfirmed,
            ConceptSectionKind.ChapterPlan => IsChapterOrAnyEpisodeConfirmed(FindChapterPlan(concept, proposal.TargetItemId, proposal.Payload.ChapterPlan?.Title ?? proposal.TargetDisplayName)),
            _ => null
        };
    }

    private static bool? IsChapterOrAnyEpisodeConfirmed(ConceptChapterPlan? chapter)
    {
        if (chapter is null)
        {
            return null;
        }

        return chapter.IsConfirmed || chapter.Episodes.Any(e => e.IsConfirmed);
    }

    private static bool ApplyMutation(NovelConceptDocument concept, ConceptUpdateProposal proposal)
    {
        if (NovelConceptDocument.IsScalarSection(proposal.Section))
        {
            var field = concept.GetScalarField(proposal.Section);
            if (field is null || string.IsNullOrWhiteSpace(proposal.Payload.FieldValue))
            {
                return false;
            }

            field.Value = proposal.Payload.FieldValue.Trim();
            field.UpdatedBy = ConceptEditSource.AiApproved;
            field.UpdatedAt = DateTimeOffset.Now;
            return true;
        }

        return proposal.Section switch
        {
            ConceptSectionKind.Character => ApplyCharacterMutation(concept, proposal),
            ConceptSectionKind.Relationship => ApplyRelationshipMutation(concept, proposal),
            ConceptSectionKind.Lore => ApplyLoreMutation(concept, proposal),
            ConceptSectionKind.Foreshadowing => ApplyForeshadowingMutation(concept, proposal),
            ConceptSectionKind.ChapterPlan => ApplyChapterPlanMutation(concept, proposal),
            _ => false
        };
    }

    private static bool ApplyCharacterMutation(NovelConceptDocument concept, ConceptUpdateProposal proposal)
    {
        var existing = FindCharacter(concept, proposal.TargetItemId, proposal.Payload.Character?.Name ?? proposal.TargetDisplayName);
        if (proposal.Operation == ConceptProposalOperation.RemoveItem)
        {
            return existing is not null && concept.Characters.Remove(existing);
        }

        var src = proposal.Payload.Character;
        if (src is null)
        {
            return false;
        }

        if (existing is not null)
        {
            if (!string.IsNullOrWhiteSpace(src.Name) && !NovelAiService.LooksLikeConceptCardId(src.Name))
            {
                existing.Name = src.Name.Trim();
            }
            if (!string.IsNullOrWhiteSpace(src.Reading)) existing.Reading = src.Reading.Trim();
            if (!string.IsNullOrWhiteSpace(src.Role)) existing.Role = src.Role.Trim();
            if (!string.IsNullOrWhiteSpace(src.Appearance)) existing.Appearance = src.Appearance.Trim();
            if (!string.IsNullOrWhiteSpace(src.Personality)) existing.Personality = src.Personality.Trim();
            if (!string.IsNullOrWhiteSpace(src.SpeechStyle)) existing.SpeechStyle = src.SpeechStyle.Trim();
            if (!string.IsNullOrWhiteSpace(src.Abilities)) existing.Abilities = src.Abilities.Trim();
            if (!string.IsNullOrWhiteSpace(src.Notes)) existing.Notes = src.Notes.Trim();
            return true;
        }

        if (string.IsNullOrWhiteSpace(src.Name) || NovelAiService.LooksLikeConceptCardId(src.Name))
        {
            return false;
        }

        var added = src.Clone(newId: true);
        added.IsConfirmed = false;
        added.Name = added.Name.Trim();
        concept.Characters.Add(added);
        proposal.TargetItemId = added.Id;
        return true;
    }

    private static bool ApplyRelationshipMutation(NovelConceptDocument concept, ConceptUpdateProposal proposal)
    {
        var src = proposal.Payload.Relationship;
        var existing = FindRelationship(concept, proposal.TargetItemId, src?.FromCharacterName, src?.ToCharacterName, proposal.TargetDisplayName);
        if (proposal.Operation == ConceptProposalOperation.RemoveItem)
        {
            return existing is not null && concept.Relationships.Remove(existing);
        }

        if (src is null || (string.IsNullOrWhiteSpace(src.FromCharacterName) && string.IsNullOrWhiteSpace(src.ToCharacterName)))
        {
            return false;
        }

        if (existing is not null)
        {
            if (!string.IsNullOrWhiteSpace(src.FromCharacterName)) existing.FromCharacterName = src.FromCharacterName.Trim();
            if (!string.IsNullOrWhiteSpace(src.ToCharacterName)) existing.ToCharacterName = src.ToCharacterName.Trim();
            if (!string.IsNullOrWhiteSpace(src.RelationType)) existing.RelationType = src.RelationType.Trim();
            if (!string.IsNullOrWhiteSpace(src.Description)) existing.Description = src.Description.Trim();
            return true;
        }

        var added = src.Clone(newId: true);
        added.IsConfirmed = false;
        concept.Relationships.Add(added);
        proposal.TargetItemId = added.Id;
        return true;
    }

    private static bool ApplyLoreMutation(NovelConceptDocument concept, ConceptUpdateProposal proposal)
    {
        var src = proposal.Payload.Lore;
        var existing = FindLore(concept, proposal.TargetItemId, src?.Name ?? proposal.TargetDisplayName);
        if (proposal.Operation == ConceptProposalOperation.RemoveItem)
        {
            return existing is not null && concept.LoreEntries.Remove(existing);
        }

        if (src is null)
        {
            return false;
        }

        if (existing is not null)
        {
            if (!string.IsNullOrWhiteSpace(src.Name) && !NovelAiService.LooksLikeConceptCardId(src.Name))
            {
                existing.Name = src.Name.Trim();
            }
            if (src.Category != LoreCategory.Other) existing.Category = src.Category;
            if (!string.IsNullOrWhiteSpace(src.Summary)) existing.Summary = src.Summary.Trim();
            if (!string.IsNullOrWhiteSpace(src.Details)) existing.Details = src.Details.Trim();
            return true;
        }

        if (string.IsNullOrWhiteSpace(src.Name) || NovelAiService.LooksLikeConceptCardId(src.Name))
        {
            return false;
        }

        var added = src.Clone(newId: true);
        added.IsConfirmed = false;
        added.Name = added.Name.Trim();
        concept.LoreEntries.Add(added);
        proposal.TargetItemId = added.Id;
        return true;
    }

    private static bool ApplyForeshadowingMutation(NovelConceptDocument concept, ConceptUpdateProposal proposal)
    {
        var src = proposal.Payload.Foreshadowing;
        var existing = FindForeshadowing(concept, proposal.TargetItemId, src?.Title ?? proposal.TargetDisplayName);
        if (proposal.Operation == ConceptProposalOperation.RemoveItem)
        {
            return existing is not null && concept.Foreshadowings.Remove(existing);
        }

        if (src is null)
        {
            return false;
        }

        if (existing is not null)
        {
            if (!string.IsNullOrWhiteSpace(src.Title) && !NovelAiService.LooksLikeConceptCardId(src.Title))
            {
                existing.Title = src.Title.Trim();
            }
            if (!string.IsNullOrWhiteSpace(src.Description)) existing.Description = src.Description.Trim();
            if (!string.IsNullOrWhiteSpace(src.PlannedPlantPoint)) existing.PlannedPlantPoint = src.PlannedPlantPoint.Trim();
            if (!string.IsNullOrWhiteSpace(src.PlannedPayoffPoint)) existing.PlannedPayoffPoint = src.PlannedPayoffPoint.Trim();
            return true;
        }

        if (string.IsNullOrWhiteSpace(src.Title) || NovelAiService.LooksLikeConceptCardId(src.Title))
        {
            return false;
        }

        var added = src.Clone(newId: true);
        added.IsConfirmed = false;
        added.Title = added.Title.Trim();
        concept.Foreshadowings.Add(added);
        proposal.TargetItemId = added.Id;
        return true;
    }

    private static bool ApplyChapterPlanMutation(NovelConceptDocument concept, ConceptUpdateProposal proposal)
    {
        var src = proposal.Payload.ChapterPlan;
        var existing = FindChapterPlan(concept, proposal.TargetItemId, src?.Title ?? proposal.TargetDisplayName);
        if (proposal.Operation == ConceptProposalOperation.RemoveItem)
        {
            return existing is not null && concept.ChapterPlans.Remove(existing);
        }

        if (src is null || (string.IsNullOrWhiteSpace(src.Title) && src.Episodes.Count == 0))
        {
            return false;
        }

        if (existing is not null)
        {
            if (!string.IsNullOrWhiteSpace(src.Title)) existing.Title = src.Title.Trim();
            if (!string.IsNullOrWhiteSpace(src.Summary)) existing.Summary = src.Summary.Trim();
            if (src.Episodes.Count > 0)
            {
                existing.Episodes = src.Episodes.Select((ep, idx) => new ConceptEpisodeOutline
                {
                    Id = $"cep-{Guid.NewGuid().ToString("N")[..8]}",
                    IsConfirmed = false,
                    Order = idx,
                    Title = ep.Title.Trim(),
                    OutlineMemo = ep.OutlineMemo.Trim(),
                    TargetWordCount = Math.Clamp(ep.TargetWordCount <= 0 ? 3000 : ep.TargetWordCount, 300, 30000)
                }).ToList();
            }
            return true;
        }

        var added = src.Clone(newId: true);
        added.IsConfirmed = false;
        added.Order = concept.ChapterPlans.Count;
        added.Title = string.IsNullOrWhiteSpace(added.Title)
            ? LocalizationService.Instance.Format("Common.ChapterNumberLabel", concept.ChapterPlans.Count + 1)
            : added.Title.Trim();
        for (var i = 0; i < added.Episodes.Count; i++)
        {
            added.Episodes[i].IsConfirmed = false;
            added.Episodes[i].Order = i;
            added.Episodes[i].TargetWordCount = Math.Clamp(
                added.Episodes[i].TargetWordCount <= 0 ? 3000 : added.Episodes[i].TargetWordCount,
                300,
                30000);
        }
        concept.ChapterPlans.Add(added);
        proposal.TargetItemId = added.Id;
        return true;
    }

    private static string BuildBeforePreview(NovelConceptDocument concept, ConceptUpdateProposal proposal)
    {
        var emptyLabel = LocalizationService.Instance.Get("Consult.Proposal.EmptyBefore");
        if (NovelConceptDocument.IsScalarSection(proposal.Section))
        {
            var val = concept.GetScalarField(proposal.Section)?.Value;
            return string.IsNullOrWhiteSpace(val) ? emptyLabel : Truncate(val.Trim(), 240);
        }

        return proposal.Section switch
        {
            ConceptSectionKind.Character => FormatCharacterSummary(FindCharacter(concept, proposal.TargetItemId, proposal.Payload.Character?.Name ?? proposal.TargetDisplayName), emptyLabel),
            ConceptSectionKind.Relationship => FormatRelationshipSummary(FindRelationship(concept, proposal.TargetItemId, proposal.Payload.Relationship?.FromCharacterName, proposal.Payload.Relationship?.ToCharacterName, proposal.TargetDisplayName), emptyLabel),
            ConceptSectionKind.Lore => FormatLoreSummary(FindLore(concept, proposal.TargetItemId, proposal.Payload.Lore?.Name ?? proposal.TargetDisplayName), emptyLabel),
            ConceptSectionKind.Foreshadowing => FormatForeshadowingSummary(FindForeshadowing(concept, proposal.TargetItemId, proposal.Payload.Foreshadowing?.Title ?? proposal.TargetDisplayName), emptyLabel),
            ConceptSectionKind.ChapterPlan => FormatChapterSummary(FindChapterPlan(concept, proposal.TargetItemId, proposal.Payload.ChapterPlan?.Title ?? proposal.TargetDisplayName), emptyLabel),
            _ => emptyLabel
        };
    }

    private static string BuildAfterPreview(ConceptUpdateProposal proposal)
    {
        if (proposal.Operation == ConceptProposalOperation.RemoveItem)
        {
            return LocalizationService.Instance.Get("Consult.Proposal.RemoveAfter");
        }

        if (NovelConceptDocument.IsScalarSection(proposal.Section))
        {
            return Truncate((proposal.Payload.FieldValue ?? string.Empty).Trim(), 260);
        }

        return proposal.Section switch
        {
            ConceptSectionKind.Character => FormatCharacterSummary(proposal.Payload.Character, string.Empty),
            ConceptSectionKind.Relationship => FormatRelationshipSummary(proposal.Payload.Relationship, string.Empty),
            ConceptSectionKind.Lore => FormatLoreSummary(proposal.Payload.Lore, string.Empty),
            ConceptSectionKind.Foreshadowing => FormatForeshadowingSummary(proposal.Payload.Foreshadowing, string.Empty),
            ConceptSectionKind.ChapterPlan => FormatChapterSummary(proposal.Payload.ChapterPlan, string.Empty),
            _ => string.Empty
        };
    }

    public static string ComputeTargetFingerprint(NovelConceptDocument concept, ConceptUpdateProposal proposal)
    {
        string raw;
        if (NovelConceptDocument.IsScalarSection(proposal.Section))
        {
            var field = concept.GetScalarField(proposal.Section);
            raw = $"{proposal.Section}|{field?.Value}";
        }
        else
        {
            raw = proposal.Section switch
            {
                ConceptSectionKind.Character => SerializeCharacterFingerprint(FindCharacter(concept, proposal.TargetItemId, proposal.Payload.Character?.Name ?? proposal.TargetDisplayName)),
                ConceptSectionKind.Relationship => SerializeRelationshipFingerprint(FindRelationship(concept, proposal.TargetItemId, proposal.Payload.Relationship?.FromCharacterName, proposal.Payload.Relationship?.ToCharacterName, proposal.TargetDisplayName)),
                ConceptSectionKind.Lore => SerializeLoreFingerprint(FindLore(concept, proposal.TargetItemId, proposal.Payload.Lore?.Name ?? proposal.TargetDisplayName)),
                ConceptSectionKind.Foreshadowing => SerializeForeshadowingFingerprint(FindForeshadowing(concept, proposal.TargetItemId, proposal.Payload.Foreshadowing?.Title ?? proposal.TargetDisplayName)),
                ConceptSectionKind.ChapterPlan => SerializeChapterFingerprint(FindChapterPlan(concept, proposal.TargetItemId, proposal.Payload.ChapterPlan?.Title ?? proposal.TargetDisplayName)),
                _ => string.Empty
            };
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
        return Convert.ToHexString(hash)[..16];
    }

    private static string SerializeCharacterFingerprint(ConceptCharacterCard? c) => c is null
        ? "NONE"
        : $"{c.Id}|{c.Name}|{c.Reading}|{c.Role}|{c.Appearance}|{c.Personality}|{c.SpeechStyle}|{c.Abilities}|{c.Notes}";

    private static string SerializeRelationshipFingerprint(ConceptRelationshipCard? r) => r is null
        ? "NONE"
        : $"{r.Id}|{r.FromCharacterName}|{r.ToCharacterName}|{r.RelationType}|{r.Description}";

    private static string SerializeLoreFingerprint(ConceptLoreCard? l) => l is null
        ? "NONE"
        : $"{l.Id}|{l.Name}|{l.Category}|{l.Summary}|{l.Details}";

    private static string SerializeForeshadowingFingerprint(ConceptForeshadowingCard? f) => f is null
        ? "NONE"
        : $"{f.Id}|{f.Title}|{f.Description}|{f.PlannedPlantPoint}|{f.PlannedPayoffPoint}";

    private static string SerializeChapterFingerprint(ConceptChapterPlan? ch) => ch is null
        ? "NONE"
        : $"{ch.Id}|{ch.Title}|{ch.Summary}|{string.Join(";", ch.Episodes.Select(e => $"{e.Id}:{e.Title}:{e.OutlineMemo}:{e.TargetWordCount}"))}";

    private static string ResolveDefaultDisplayName(ConceptUpdateProposal proposal)
    {
        if (NovelConceptDocument.IsScalarSection(proposal.Section))
        {
            return LocalizationService.Instance.Get($"Consult.Section.{proposal.Section}");
        }

        return proposal.Section switch
        {
            ConceptSectionKind.Character => proposal.Payload.Character?.Name ?? LocalizationService.Instance.Get("Consult.Section.Character"),
            ConceptSectionKind.Relationship => proposal.Payload.Relationship?.DisplayLabel ?? LocalizationService.Instance.Get("Consult.Section.Relationship"),
            ConceptSectionKind.Lore => proposal.Payload.Lore?.Name ?? LocalizationService.Instance.Get("Consult.Section.Lore"),
            ConceptSectionKind.Foreshadowing => proposal.Payload.Foreshadowing?.Title ?? LocalizationService.Instance.Get("Consult.Section.Foreshadowing"),
            ConceptSectionKind.ChapterPlan => proposal.Payload.ChapterPlan?.Title ?? LocalizationService.Instance.Get("Consult.Section.ChapterPlan"),
            _ => proposal.Section.ToString()
        };
    }

    private static ConceptCharacterCard? FindCharacter(NovelConceptDocument concept, string? id, string? name)
    {
        if (!string.IsNullOrWhiteSpace(id))
        {
            var byId = concept.Characters.FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.Ordinal));
            if (byId is not null) return byId;
        }
        if (!string.IsNullOrWhiteSpace(name))
        {
            return concept.Characters.FirstOrDefault(c => string.Equals(c.Name.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase));
        }
        return null;
    }

    private static ConceptRelationshipCard? FindRelationship(NovelConceptDocument concept, string? id, string? fromName, string? toName, string? displayName)
    {
        if (!string.IsNullOrWhiteSpace(id))
        {
            var byId = concept.Relationships.FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.Ordinal));
            if (byId is not null) return byId;
        }
        if (!string.IsNullOrWhiteSpace(fromName) && !string.IsNullOrWhiteSpace(toName))
        {
            return concept.Relationships.FirstOrDefault(r =>
                string.Equals(r.FromCharacterName.Trim(), fromName.Trim(), StringComparison.OrdinalIgnoreCase) &&
                string.Equals(r.ToCharacterName.Trim(), toName.Trim(), StringComparison.OrdinalIgnoreCase));
        }
        if (!string.IsNullOrWhiteSpace(displayName))
        {
            return concept.Relationships.FirstOrDefault(r =>
                string.Equals(r.DisplayLabel, displayName.Trim(), StringComparison.OrdinalIgnoreCase));
        }
        return null;
    }

    private static ConceptLoreCard? FindLore(NovelConceptDocument concept, string? id, string? name)
    {
        if (!string.IsNullOrWhiteSpace(id))
        {
            var byId = concept.LoreEntries.FirstOrDefault(l => string.Equals(l.Id, id, StringComparison.Ordinal));
            if (byId is not null) return byId;
        }
        if (!string.IsNullOrWhiteSpace(name))
        {
            return concept.LoreEntries.FirstOrDefault(l => string.Equals(l.Name.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase));
        }
        return null;
    }

    private static ConceptForeshadowingCard? FindForeshadowing(NovelConceptDocument concept, string? id, string? title)
    {
        if (!string.IsNullOrWhiteSpace(id))
        {
            var byId = concept.Foreshadowings.FirstOrDefault(f => string.Equals(f.Id, id, StringComparison.Ordinal));
            if (byId is not null) return byId;
        }
        if (!string.IsNullOrWhiteSpace(title))
        {
            return concept.Foreshadowings.FirstOrDefault(f => string.Equals(f.Title.Trim(), title.Trim(), StringComparison.OrdinalIgnoreCase));
        }
        return null;
    }

    private static ConceptChapterPlan? FindChapterPlan(NovelConceptDocument concept, string? id, string? title)
    {
        if (!string.IsNullOrWhiteSpace(id))
        {
            var byId = concept.ChapterPlans.FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.Ordinal));
            if (byId is not null) return byId;
        }
        if (!string.IsNullOrWhiteSpace(title))
        {
            return concept.ChapterPlans.FirstOrDefault(c => string.Equals(c.Title.Trim(), title.Trim(), StringComparison.OrdinalIgnoreCase));
        }
        return null;
    }

    private static string FormatCharacterSummary(ConceptCharacterCard? c, string fallback)
    {
        if (c is null) return fallback;
        var parts = new List<string> { c.DisplayName };
        if (!string.IsNullOrWhiteSpace(c.Role)) parts.Add($"[{c.Role}]");
        if (!string.IsNullOrWhiteSpace(c.Personality)) parts.Add(Truncate(c.Personality, 80));
        if (!string.IsNullOrWhiteSpace(c.Appearance)) parts.Add(Truncate(c.Appearance, 80));
        return string.Join(" / ", parts);
    }

    private static string FormatRelationshipSummary(ConceptRelationshipCard? r, string fallback)
    {
        if (r is null) return fallback;
        return Truncate($"{r.FromCharacterName} ⇔ {r.ToCharacterName} ({r.RelationType}): {r.Description}", 220);
    }

    private static string FormatLoreSummary(ConceptLoreCard? l, string fallback)
    {
        if (l is null) return fallback;
        return Truncate($"[{l.Category}] {l.Name}: {l.Summary}", 220);
    }

    private static string FormatForeshadowingSummary(ConceptForeshadowingCard? f, string fallback)
    {
        if (f is null) return fallback;
        return Truncate($"{f.Title}: {f.Description}", 220);
    }

    private static string FormatChapterSummary(ConceptChapterPlan? ch, string fallback)
    {
        if (ch is null) return fallback;
        var epPreview = ch.Episodes.Count > 0
            ? $" ({ch.Episodes.Count}: {string.Join(", ", ch.Episodes.Take(3).Select(e => e.Title))})"
            : string.Empty;
        return Truncate($"{ch.Title}{epPreview} - {ch.Summary}", 240);
    }

    private static string Truncate(string text, int maxLen)
    {
        if (string.IsNullOrEmpty(text) || text.Length <= maxLen) return text;
        return text[..maxLen] + "…";
    }
}
