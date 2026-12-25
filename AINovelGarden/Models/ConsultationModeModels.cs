using System.Text.Json.Serialization;
using AINovelGarden.Services;

namespace AINovelGarden.Models;

public enum ConsultationFocusArea
{
    General,
    PremiseAndEnding,
    WorldAndStyle,
    Characters,
    PlotAndForeshadowing,
    ChapterStructure
}

public enum ConceptSectionKind
{
    Title,
    Genre,
    ThemeAndHook,
    Synopsis,
    EndingPlan,
    WorldSetting,
    StyleGuide,
    ArtStyleHint,
    Character,
    Relationship,
    Lore,
    Foreshadowing,
    ChapterPlan
}

public enum ConceptProposalOperation
{
    SetField,
    AddItem,
    UpdateItem,
    RemoveItem
}

public enum ConceptProposalStatus
{
    Pending,
    Applied,
    Rejected
}

public enum ConceptEditSource
{
    User,
    AiApproved,
    ImportedFromNovel
}

public enum ConceptFieldMergeMode
{
    KeepExisting,
    Append,
    Overwrite
}

public enum ConceptStructureHandoffTarget
{
    None,
    BatchDraft,
    NovelTree
}

public sealed class LockableTextField
{
    public string Value { get; set; } = string.Empty;
    public bool IsConfirmed { get; set; }

    [JsonConverter(typeof(JsonStringEnumConverter<ConceptEditSource>))]
    public ConceptEditSource UpdatedBy { get; set; } = ConceptEditSource.User;

    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;

    public LockableTextField Clone() => new()
    {
        Value = Value,
        IsConfirmed = IsConfirmed,
        UpdatedBy = UpdatedBy,
        UpdatedAt = UpdatedAt
    };
}

public sealed class ConceptCharacterCard
{
    public string Id { get; set; } = $"cchar-{Guid.NewGuid().ToString("N")[..8]}";
    public bool IsConfirmed { get; set; }
    public string? LinkedStoryBibleId { get; set; }

    public string Name { get; set; } = string.Empty;
    public string Reading { get; set; } = string.Empty;
    public string Role { get; set; } = string.Empty;
    public string Appearance { get; set; } = string.Empty;
    public string Personality { get; set; } = string.Empty;
    public string SpeechStyle { get; set; } = string.Empty;
    public string Abilities { get; set; } = string.Empty;
    public string Notes { get; set; } = string.Empty;

    [JsonIgnore]
    public string DisplayName => string.IsNullOrWhiteSpace(Name)
        ? LocalizationService.Instance.Get("Common.UnnamedCharacter")
        : Name.Trim();

    public ConceptCharacterCard Clone(bool newId = false) => new()
    {
        Id = newId ? $"cchar-{Guid.NewGuid().ToString("N")[..8]}" : Id,
        IsConfirmed = IsConfirmed,
        LinkedStoryBibleId = LinkedStoryBibleId,
        Name = Name,
        Reading = Reading,
        Role = Role,
        Appearance = Appearance,
        Personality = Personality,
        SpeechStyle = SpeechStyle,
        Abilities = Abilities,
        Notes = Notes
    };
}

public sealed class ConceptRelationshipCard
{
    public string Id { get; set; } = $"crel-{Guid.NewGuid().ToString("N")[..8]}";
    public bool IsConfirmed { get; set; }
    public string? LinkedStoryBibleId { get; set; }

    public string FromCharacterName { get; set; } = string.Empty;
    public string ToCharacterName { get; set; } = string.Empty;
    public string RelationType { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;

    [JsonIgnore]
    public string DisplayLabel => $"{FromCharacterName} ⇔ {ToCharacterName} ({RelationType})";

    public ConceptRelationshipCard Clone(bool newId = false) => new()
    {
        Id = newId ? $"crel-{Guid.NewGuid().ToString("N")[..8]}" : Id,
        IsConfirmed = IsConfirmed,
        LinkedStoryBibleId = LinkedStoryBibleId,
        FromCharacterName = FromCharacterName,
        ToCharacterName = ToCharacterName,
        RelationType = RelationType,
        Description = Description
    };
}

public sealed class ConceptLoreCard
{
    public string Id { get; set; } = $"clore-{Guid.NewGuid().ToString("N")[..8]}";
    public bool IsConfirmed { get; set; }
    public string? LinkedStoryBibleId { get; set; }

    public string Name { get; set; } = string.Empty;

    [JsonConverter(typeof(JsonStringEnumConverter<LoreCategory>))]
    public LoreCategory Category { get; set; } = LoreCategory.Location;

    public string Summary { get; set; } = string.Empty;
    public string Details { get; set; } = string.Empty;

    public ConceptLoreCard Clone(bool newId = false) => new()
    {
        Id = newId ? $"clore-{Guid.NewGuid().ToString("N")[..8]}" : Id,
        IsConfirmed = IsConfirmed,
        LinkedStoryBibleId = LinkedStoryBibleId,
        Name = Name,
        Category = Category,
        Summary = Summary,
        Details = Details
    };
}

public sealed class ConceptForeshadowingCard
{
    public string Id { get; set; } = $"cfsh-{Guid.NewGuid().ToString("N")[..8]}";
    public bool IsConfirmed { get; set; }
    public string? LinkedStoryBibleId { get; set; }

    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string PlannedPlantPoint { get; set; } = string.Empty;
    public string PlannedPayoffPoint { get; set; } = string.Empty;

    public ConceptForeshadowingCard Clone(bool newId = false) => new()
    {
        Id = newId ? $"cfsh-{Guid.NewGuid().ToString("N")[..8]}" : Id,
        IsConfirmed = IsConfirmed,
        LinkedStoryBibleId = LinkedStoryBibleId,
        Title = Title,
        Description = Description,
        PlannedPlantPoint = PlannedPlantPoint,
        PlannedPayoffPoint = PlannedPayoffPoint
    };
}

public sealed class ConceptEpisodeOutline
{
    public string Id { get; set; } = $"cep-{Guid.NewGuid().ToString("N")[..8]}";
    public bool IsConfirmed { get; set; }
    public string? LinkedEpisodeId { get; set; }

    public int Order { get; set; }
    public string Title { get; set; } = string.Empty;
    public string OutlineMemo { get; set; } = string.Empty;
    public int TargetWordCount { get; set; } = 3000;

    public ConceptEpisodeOutline Clone(bool newId = false) => new()
    {
        Id = newId ? $"cep-{Guid.NewGuid().ToString("N")[..8]}" : Id,
        IsConfirmed = IsConfirmed,
        LinkedEpisodeId = LinkedEpisodeId,
        Order = Order,
        Title = Title,
        OutlineMemo = OutlineMemo,
        TargetWordCount = TargetWordCount
    };
}

public sealed class ConceptChapterPlan
{
    public string Id { get; set; } = $"cch-{Guid.NewGuid().ToString("N")[..8]}";
    public bool IsConfirmed { get; set; }
    public string? LinkedChapterId { get; set; }

    public int Order { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Summary { get; set; } = string.Empty;
    public List<ConceptEpisodeOutline> Episodes { get; set; } = [];

    public ConceptChapterPlan Clone(bool newId = false) => new()
    {
        Id = newId ? $"cch-{Guid.NewGuid().ToString("N")[..8]}" : Id,
        IsConfirmed = IsConfirmed,
        LinkedChapterId = LinkedChapterId,
        Order = Order,
        Title = Title,
        Summary = Summary,
        Episodes = Episodes.Select(e => e.Clone(newId)).ToList()
    };
}

public sealed class NovelConceptDocument
{
    public LockableTextField Title { get; set; } = new();
    public LockableTextField Genre { get; set; } = new();
    public LockableTextField ThemeAndHook { get; set; } = new();
    public LockableTextField Synopsis { get; set; } = new();
    public LockableTextField EndingPlan { get; set; } = new();
    public LockableTextField WorldSetting { get; set; } = new();
    public LockableTextField StyleGuide { get; set; } = new();
    public LockableTextField ArtStyleHint { get; set; } = new();

    public List<ConceptCharacterCard> Characters { get; set; } = [];
    public List<ConceptRelationshipCard> Relationships { get; set; } = [];
    public List<ConceptLoreCard> LoreEntries { get; set; } = [];
    public List<ConceptForeshadowingCard> Foreshadowings { get; set; } = [];
    public List<ConceptChapterPlan> ChapterPlans { get; set; } = [];

    public LockableTextField? GetScalarField(ConceptSectionKind section) => section switch
    {
        ConceptSectionKind.Title => Title,
        ConceptSectionKind.Genre => Genre,
        ConceptSectionKind.ThemeAndHook => ThemeAndHook,
        ConceptSectionKind.Synopsis => Synopsis,
        ConceptSectionKind.EndingPlan => EndingPlan,
        ConceptSectionKind.WorldSetting => WorldSetting,
        ConceptSectionKind.StyleGuide => StyleGuide,
        ConceptSectionKind.ArtStyleHint => ArtStyleHint,
        _ => null
    };

    public static bool IsScalarSection(ConceptSectionKind section) => section is
        ConceptSectionKind.Title or
        ConceptSectionKind.Genre or
        ConceptSectionKind.ThemeAndHook or
        ConceptSectionKind.Synopsis or
        ConceptSectionKind.EndingPlan or
        ConceptSectionKind.WorldSetting or
        ConceptSectionKind.StyleGuide or
        ConceptSectionKind.ArtStyleHint;

    public bool HasAnyContent()
    {
        return !string.IsNullOrWhiteSpace(Title.Value)
            || !string.IsNullOrWhiteSpace(Genre.Value)
            || !string.IsNullOrWhiteSpace(ThemeAndHook.Value)
            || !string.IsNullOrWhiteSpace(Synopsis.Value)
            || !string.IsNullOrWhiteSpace(EndingPlan.Value)
            || !string.IsNullOrWhiteSpace(WorldSetting.Value)
            || !string.IsNullOrWhiteSpace(StyleGuide.Value)
            || !string.IsNullOrWhiteSpace(ArtStyleHint.Value)
            || Characters.Count > 0
            || Relationships.Count > 0
            || LoreEntries.Count > 0
            || Foreshadowings.Count > 0
            || ChapterPlans.Count > 0;
    }

    public void EnsureNonNullMembers()
    {
        Title ??= new();
        Genre ??= new();
        ThemeAndHook ??= new();
        Synopsis ??= new();
        EndingPlan ??= new();
        WorldSetting ??= new();
        StyleGuide ??= new();
        ArtStyleHint ??= new();
        Characters ??= [];
        Relationships ??= [];
        LoreEntries ??= [];
        Foreshadowings ??= [];
        ChapterPlans ??= [];
        foreach (var ch in ChapterPlans)
        {
            ch.Episodes ??= [];
        }
    }
}

public sealed class ConceptProposalPayload
{
    public string? FieldValue { get; set; }
    public ConceptCharacterCard? Character { get; set; }
    public ConceptRelationshipCard? Relationship { get; set; }
    public ConceptLoreCard? Lore { get; set; }
    public ConceptForeshadowingCard? Foreshadowing { get; set; }
    public ConceptChapterPlan? ChapterPlan { get; set; }

    public ConceptProposalPayload Clone(bool newIds = false) => new()
    {
        FieldValue = FieldValue,
        Character = Character?.Clone(newIds),
        Relationship = Relationship?.Clone(newIds),
        Lore = Lore?.Clone(newIds),
        Foreshadowing = Foreshadowing?.Clone(newIds),
        ChapterPlan = ChapterPlan?.Clone(newIds)
    };
}

public sealed class ConceptUpdateProposal
{
    public string ProposalId { get; set; } = $"cprop-{Guid.NewGuid().ToString("N")[..8]}";

    [JsonConverter(typeof(JsonStringEnumConverter<ConceptSectionKind>))]
    public ConceptSectionKind Section { get; set; } = ConceptSectionKind.Synopsis;

    [JsonConverter(typeof(JsonStringEnumConverter<ConceptProposalOperation>))]
    public ConceptProposalOperation Operation { get; set; } = ConceptProposalOperation.SetField;

    public string? TargetItemId { get; set; }
    public string TargetDisplayName { get; set; } = string.Empty;
    public string BeforePreview { get; set; } = string.Empty;
    public string AfterPreview { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
    public ConceptProposalPayload Payload { get; set; } = new();
    public bool TargetsConfirmedItem { get; set; }

    [JsonConverter(typeof(JsonStringEnumConverter<ConceptProposalStatus>))]
    public ConceptProposalStatus Status { get; set; } = ConceptProposalStatus.Pending;

    public string? SourceTurnId { get; set; }
    public string TargetSnapshotFingerprint { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
}

public sealed class ConsultationTurn
{
    public string Id { get; set; } = $"cturn-{Guid.NewGuid().ToString("N")[..8]}";
    public string Role { get; set; } = "user"; // "user" or "assistant"
    public string Content { get; set; } = string.Empty;
    public List<string> FollowUpQuestions { get; set; } = [];
    public bool IsCompactedIntoDigest { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;

    [JsonIgnore]
    public bool IsAssistant => string.Equals(Role, "assistant", StringComparison.OrdinalIgnoreCase);

    [JsonIgnore]
    public string RoleLabel => IsAssistant
        ? $"🤖 {LocalizationService.Instance.Get("Writing.Consult.RoleAi")}"
        : $"✍ {LocalizationService.Instance.Get("Writing.Consult.RoleUser")}";
}

public sealed class ConsultationContextDigest
{
    public string SummaryText { get; set; } = string.Empty;
    public List<string> KeyDecisions { get; set; } = [];
    public List<string> OpenQuestions { get; set; } = [];
    public string? CompactedUpToTurnId { get; set; }
    public int CompactedTurnCount { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }

    public bool HasContent => !string.IsNullOrWhiteSpace(SummaryText)
                              || KeyDecisions.Count > 0
                              || OpenQuestions.Count > 0;

    public ConsultationContextDigest Clone() => new()
    {
        SummaryText = SummaryText,
        KeyDecisions = KeyDecisions.ToList(),
        OpenQuestions = OpenQuestions.ToList(),
        CompactedUpToTurnId = CompactedUpToTurnId,
        CompactedTurnCount = CompactedTurnCount,
        UpdatedAt = UpdatedAt
    };
}

public sealed class ConsultationSession
{
    public int SchemaVersion { get; set; } = 1;
    public string SessionId { get; set; } = $"csess-{Guid.NewGuid().ToString("N")[..10]}";
    public string NovelId { get; set; } = string.Empty;
    public string SeedPlot { get; set; } = string.Empty;

    [JsonConverter(typeof(JsonStringEnumConverter<ConsultationFocusArea>))]
    public ConsultationFocusArea FocusArea { get; set; } = ConsultationFocusArea.General;

    public bool IncludeExistingNovelContext { get; set; } = true;
    public NovelConceptDocument Concept { get; set; } = new();
    public List<ConsultationTurn> Messages { get; set; } = [];
    public List<ConceptUpdateProposal> PendingProposals { get; set; } = [];
    public ConsultationContextDigest Digest { get; set; } = new();
    public DateTimeOffset? LastHandedOffAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;

    public bool HasAnyUserContent()
    {
        return !string.IsNullOrWhiteSpace(SeedPlot)
            || Messages.Count > 0
            || PendingProposals.Count > 0
            || Digest.HasContent
            || Concept.HasAnyContent();
    }

    public void EnsureNonNullMembers()
    {
        Concept ??= new();
        Concept.EnsureNonNullMembers();
        Messages ??= [];
        PendingProposals ??= [];
        Digest ??= new();
        Digest.KeyDecisions ??= [];
        Digest.OpenQuestions ??= [];
        foreach (var msg in Messages)
        {
            msg.FollowUpQuestions ??= [];
        }
        foreach (var prop in PendingProposals)
        {
            prop.Payload ??= new();
        }
    }
}

// --- AI Request / Response DTOs for Consultation Mode ---

public sealed class ConceptConsultationRequest
{
    public required NovelProject Novel { get; set; }
    public required ConsultationSession Session { get; set; }
    public required string UserMessage { get; set; }
    public required string AssembledContext { get; set; }
    public ConsultationFocusArea FocusArea { get; set; } = ConsultationFocusArea.General;
}

public sealed class ConceptConsultationResult
{
    public string Reply { get; set; } = string.Empty;
    public List<string> FollowUpQuestions { get; set; } = [];
    public List<ConceptUpdateProposal> Proposals { get; set; } = [];
    public string? ParseWarning { get; set; }
}

public sealed class ConceptExtractionRequest
{
    public required NovelProject Novel { get; set; }
    public required ConsultationSession Session { get; set; }
    public required string AssembledContext { get; set; }
    public string? AdditionalInstruction { get; set; }
}

public sealed class ConceptExtractionResult
{
    public string Summary { get; set; } = string.Empty;
    public List<ConceptUpdateProposal> Proposals { get; set; } = [];
    public string? ParseWarning { get; set; }
}

public sealed class ConsultationDigestRequest
{
    public required NovelProject Novel { get; set; }
    public ConsultationContextDigest? ExistingDigest { get; set; }
    public List<ConsultationTurn> TurnsToCompact { get; set; } = [];
}

public sealed class ConsultationDigestResult
{
    public string SummaryText { get; set; } = string.Empty;
    public List<string> KeyDecisions { get; set; } = [];
    public List<string> OpenQuestions { get; set; } = [];
}
