using System.Text.Json.Serialization;
using AINovelGarden.Services;

namespace AINovelGarden.Models;

public enum PlotExpansionAngle
{
    FreeIdea,
    Backstory,
    EveOrPreparation,
    JourneyIncident,
    CharacterEncounter,
    Aftermath,
    MidpointConflict,
    ForeshadowingAndMystery,
    ClimaxAndResolution,
    NewCharacterArc
}

public enum PlotArcStage
{
    Opening,
    Development,
    TurningPoint,
    Climax,
    Ending
}

public enum PlotInsertPosition
{
    Before,
    After,
    End
}

public enum ScaleFeasibilityLevel
{
    Comfortable,
    Compact,
    Overcrowded
}

public enum PlotProposalStatus
{
    Pending,
    Adopted,
    Rejected
}

public enum PlotBeatSource
{
    Seed,
    User,
    AiAdopted
}

public sealed class PlotScaleTarget
{
    public int TargetWordsPerEpisode { get; set; } = 3000;
    public int TargetEpisodeCount { get; set; } = 10;
    public bool IsUserCustomized { get; set; }
    public int? LastEstimatedContextLength { get; set; }
    public int LastRecommendedWordsPerEpisode { get; set; } = 3000;
    public int LastRecommendedEpisodeCount { get; set; } = 10;
}

public sealed record PlotScaleEstimate(
    int EffectiveContextLength,
    bool IsOfflineFallback,
    bool UsedFallbackContext,
    string EngineSummary,
    int RecommendedWordsPerEpisode,
    int RecommendedEpisodeCount,
    int MaxEpisodesAllSummaries,
    int MaxEpisodesCompressedSummaries,
    int MaxEpisodesFullBodySingleCall,
    int RequiredOutputTokens,
    int EstimatedTokensAtFinalEpisode,
    ScaleFeasibilityLevel FeasibilityLevel,
    string FeasibilityMessage);

public sealed class PlotBeat
{
    public string Id { get; set; } = $"pbeat-{Guid.NewGuid().ToString("N")[..8]}";
    public int Order { get; set; }
    public bool IsCoreSeed { get; set; }
    public bool IsConfirmed { get; set; }

    [JsonConverter(typeof(JsonStringEnumConverter<PlotExpansionAngle>))]
    public PlotExpansionAngle Angle { get; set; } = PlotExpansionAngle.FreeIdea;

    [JsonConverter(typeof(JsonStringEnumConverter<PlotArcStage>))]
    public PlotArcStage ArcStage { get; set; } = PlotArcStage.Development;

    public double EstimatedEpisodes { get; set; } = 1.0;
    public string Title { get; set; } = string.Empty;
    public string Summary { get; set; } = string.Empty;
    public string StoryValue { get; set; } = string.Empty;
    public List<string> InvolvedCharacters { get; set; } = [];

    [JsonConverter(typeof(JsonStringEnumConverter<PlotBeatSource>))]
    public PlotBeatSource Source { get; set; } = PlotBeatSource.User;

    public PlotBeat Clone(bool newId = false) => new()
    {
        Id = newId ? $"pbeat-{Guid.NewGuid().ToString("N")[..8]}" : Id,
        Order = Order,
        IsCoreSeed = IsCoreSeed,
        IsConfirmed = IsConfirmed,
        Angle = Angle,
        ArcStage = ArcStage,
        EstimatedEpisodes = EstimatedEpisodes,
        Title = Title,
        Summary = Summary,
        StoryValue = StoryValue,
        InvolvedCharacters = InvolvedCharacters.ToList(),
        Source = Source
    };
}

public sealed class PlotBeatProposal
{
    public string ProposalId { get; set; } = $"pprop-{Guid.NewGuid().ToString("N")[..8]}";
    public string Title { get; set; } = string.Empty;

    [JsonConverter(typeof(JsonStringEnumConverter<PlotExpansionAngle>))]
    public PlotExpansionAngle Angle { get; set; } = PlotExpansionAngle.FreeIdea;

    [JsonConverter(typeof(JsonStringEnumConverter<PlotArcStage>))]
    public PlotArcStage ArcStage { get; set; } = PlotArcStage.Development;

    public string? InsertAnchorBeatId { get; set; }

    [JsonConverter(typeof(JsonStringEnumConverter<PlotInsertPosition>))]
    public PlotInsertPosition InsertPosition { get; set; } = PlotInsertPosition.End;

    public double EstimatedEpisodes { get; set; } = 1.0;
    public string Summary { get; set; } = string.Empty;
    public string StoryValue { get; set; } = string.Empty;
    public List<string> InvolvedCharacters { get; set; } = [];

    [JsonConverter(typeof(JsonStringEnumConverter<PlotProposalStatus>))]
    public PlotProposalStatus Status { get; set; } = PlotProposalStatus.Pending;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;

    public PlotBeatProposal Clone(bool newId = false) => new()
    {
        ProposalId = newId ? $"pprop-{Guid.NewGuid().ToString("N")[..8]}" : ProposalId,
        Title = Title,
        Angle = Angle,
        ArcStage = ArcStage,
        InsertAnchorBeatId = InsertAnchorBeatId,
        InsertPosition = InsertPosition,
        EstimatedEpisodes = EstimatedEpisodes,
        Summary = Summary,
        StoryValue = StoryValue,
        InvolvedCharacters = InvolvedCharacters.ToList(),
        Status = Status,
        CreatedAt = CreatedAt
    };
}

public sealed class PlotCharacterProposal
{
    public string ProposalId { get; set; } = $"pcprop-{Guid.NewGuid().ToString("N")[..8]}";
    public string Name { get; set; } = string.Empty;
    public string Reading { get; set; } = string.Empty;
    public string Role { get; set; } = string.Empty;
    public string Appearance { get; set; } = string.Empty;
    public string Personality { get; set; } = string.Empty;
    public string SpeechStyle { get; set; } = string.Empty;
    public string Abilities { get; set; } = string.Empty;
    public string StoryImpact { get; set; } = string.Empty;

    [JsonConverter(typeof(JsonStringEnumConverter<PlotProposalStatus>))]
    public PlotProposalStatus Status { get; set; } = PlotProposalStatus.Pending;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;

    public PlotCharacterProposal Clone(bool newId = false) => new()
    {
        ProposalId = newId ? $"pcprop-{Guid.NewGuid().ToString("N")[..8]}" : ProposalId,
        Name = Name,
        Reading = Reading,
        Role = Role,
        Appearance = Appearance,
        Personality = Personality,
        SpeechStyle = SpeechStyle,
        Abilities = Abilities,
        StoryImpact = StoryImpact,
        Status = Status,
        CreatedAt = CreatedAt
    };
}

public sealed class PlotGrowthCharacter
{
    public string Id { get; set; } = $"pchar-{Guid.NewGuid().ToString("N")[..8]}";
    public string? LinkedConceptCharacterId { get; set; }
    public string? LinkedStoryBibleId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Reading { get; set; } = string.Empty;
    public string Role { get; set; } = string.Empty;
    public string Appearance { get; set; } = string.Empty;
    public string Personality { get; set; } = string.Empty;
    public string SpeechStyle { get; set; } = string.Empty;
    public string Abilities { get; set; } = string.Empty;
    public string StoryImpact { get; set; } = string.Empty;

    public PlotGrowthCharacter Clone(bool newId = false) => new()
    {
        Id = newId ? $"pchar-{Guid.NewGuid().ToString("N")[..8]}" : Id,
        LinkedConceptCharacterId = LinkedConceptCharacterId,
        LinkedStoryBibleId = LinkedStoryBibleId,
        Name = Name,
        Reading = Reading,
        Role = Role,
        Appearance = Appearance,
        Personality = Personality,
        SpeechStyle = SpeechStyle,
        Abilities = Abilities,
        StoryImpact = StoryImpact
    };
}

public sealed class PlotChapterStructureDraft
{
    public string Summary { get; set; } = string.Empty;
    public List<ConceptChapterPlan> Chapters { get; set; } = [];
    public DateTimeOffset GeneratedAt { get; set; } = DateTimeOffset.Now;

    public PlotChapterStructureDraft Clone(bool newIds = false) => new()
    {
        Summary = Summary,
        Chapters = Chapters.Select(c => c.Clone(newIds)).ToList(),
        GeneratedAt = GeneratedAt
    };
}

public sealed class PlotGrowthSession
{
    public int SchemaVersion { get; set; } = 1;
    public string SessionId { get; set; } = $"pgrow-{Guid.NewGuid().ToString("N")[..10]}";
    public string NovelId { get; set; } = string.Empty;
    public string CoreSeedPlot { get; set; } = string.Empty;
    public PlotScaleTarget ScaleTarget { get; set; } = new();
    public bool IncludeExistingBibleAndConcept { get; set; } = true;

    public List<PlotBeat> Beats { get; set; } = [];
    public List<PlotBeatProposal> PendingProposals { get; set; } = [];
    public List<PlotCharacterProposal> PendingCharacterProposals { get; set; } = [];
    public List<PlotGrowthCharacter> AdoptedCharacters { get; set; } = [];
    public List<string> RejectedProposalNotes { get; set; } = [];
    public List<ConsultationTurn> Messages { get; set; } = [];
    public ConsultationContextDigest Digest { get; set; } = new();
    public PlotChapterStructureDraft? OrganizedStructure { get; set; }
    public DateTimeOffset? LastHandedOffAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;

    public bool HasAnyUserContent() =>
        !string.IsNullOrWhiteSpace(CoreSeedPlot)
        || Beats.Count > 0
        || PendingProposals.Count > 0
        || PendingCharacterProposals.Count > 0
        || AdoptedCharacters.Count > 0
        || Messages.Count > 0
        || OrganizedStructure is not null;

    public void EnsureNonNullMembers()
    {
        ScaleTarget ??= new();
        Beats ??= [];
        PendingProposals ??= [];
        PendingCharacterProposals ??= [];
        AdoptedCharacters ??= [];
        RejectedProposalNotes ??= [];
        Messages ??= [];
        Digest ??= new();
        Digest.KeyDecisions ??= [];
        Digest.OpenQuestions ??= [];
        foreach (var b in Beats) b.InvolvedCharacters ??= [];
        foreach (var p in PendingProposals) p.InvolvedCharacters ??= [];
        foreach (var m in Messages) m.FollowUpQuestions ??= [];
        if (OrganizedStructure is not null)
        {
            OrganizedStructure.Chapters ??= [];
            foreach (var ch in OrganizedStructure.Chapters) ch.Episodes ??= [];
        }
    }
}

// --- AI Request / Result DTOs for Plot Growth ---

public sealed class PlotGrowthConsultationRequest
{
    public required NovelProject Novel { get; set; }
    public required PlotGrowthSession Session { get; set; }
    public required string AssembledContext { get; set; }
    public string UserMessage { get; set; } = string.Empty;
    public PlotExpansionAngle? RequestedAngle { get; set; }
    public PlotArcStage? RequestedArcStage { get; set; }
}

public sealed class PlotGrowthConsultationResult
{
    public string Reply { get; set; } = string.Empty;
    public string DiagnosisNote { get; set; } = string.Empty;
    public List<string> CreativeInvitations { get; set; } = [];
    public List<PlotBeatProposal> Proposals { get; set; } = [];
    public List<PlotCharacterProposal> CharacterProposals { get; set; } = [];
    public string? ParseWarning { get; set; }
}

public sealed class PlotOrganizeStructureRequest
{
    public required NovelProject Novel { get; set; }
    public required PlotGrowthSession Session { get; set; }
    public required string AssembledContext { get; set; }
    public int TargetEpisodeCount { get; set; } = 10;
    public int TargetWordsPerEpisode { get; set; } = 3000;
}

public sealed class PlotOrganizeStructureResult
{
    public string Summary { get; set; } = string.Empty;
    public List<ConceptChapterPlan> Chapters { get; set; } = [];
}

public sealed class PlotSeedExpandRequest
{
    public required NovelProject Novel { get; set; }
    public required PlotGrowthSession Session { get; set; }
    public required string SeedPlot { get; set; }
    public required string AssembledContext { get; set; }
}

public sealed class PlotSeedExpandResult
{
    public string Summary { get; set; } = string.Empty;
    public List<PlotBeat> Beats { get; set; } = [];
    public List<PlotCharacterProposal> CharacterProposals { get; set; } = [];
}
