using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AINovelGarden.Models;

namespace AINovelGarden.Services;

public interface INovelAiService
{
    Task<EpisodeDraftResult> DraftEpisodeAsync(EpisodeDraftRequest request, AppSettings settings, CancellationToken ct = default);
    Task<EpisodeContinueResult> ContinueEpisodeAsync(EpisodeContinueRequest request, AppSettings settings, CancellationToken ct = default);
    Task<EpisodeRevisionResult> ReviseEpisodeAsync(EpisodeRevisionRequest request, AppSettings settings, CancellationToken ct = default);
    Task<ConsultationResult> ConsultStoryAsync(ConsultationRequest request, AppSettings settings, CancellationToken ct = default);
    Task<EpisodeAnalysisResult> AnalyzeEpisodeAndExtractSettingsAsync(NovelProject novel, NovelEpisode episode, AppSettings settings, CancellationToken ct = default);
    Task<ConsistencyCheckResult> CheckConsistencyAsync(NovelProject novel, IReadOnlyList<NovelEpisode> targetEpisodes, AppSettings settings, CancellationToken ct = default);
    Task<ConsistencyCheckResult> CheckConsistencyAsync(NovelProject novel, IReadOnlyList<NovelEpisode> targetEpisodes, IReadOnlyList<NovelEpisode>? precedingContextEpisodes, AppSettings settings, CancellationToken ct = default)
        => CheckConsistencyAsync(novel, targetEpisodes, settings, ct);
    Task<RedundancyCheckResult> CheckRedundancyAsync(RedundancyCheckRequest request, AppSettings settings, CancellationToken ct = default);
    Task<IllustrationProposalResult> ProposeIllustrationsAsync(NovelProject novel, NovelEpisode episode, IReadOnlyList<ReferenceAsset> availableAssets, AppSettings settings, CancellationToken ct = default);
    Task<string> GenerateComfyUiPromptAsync(NovelProject novel, NovelEpisode episode, IllustrationSlot slot, AppSettings settings, CancellationToken ct = default)
        => throw new NotSupportedException("ComfyUI prompt generation is not implemented by this AI service.");
    Task<BatchOutlineProposalResult> ProposeBatchOutlineAsync(BatchOutlineProposalRequest request, AppSettings settings, CancellationToken ct = default)
        => throw new NotSupportedException("Batch outline proposal is not implemented by this AI service.");
    Task<BatchSingleEpisodeReproposalResult> ReproposeBatchEpisodeAsync(BatchSingleEpisodeReproposalRequest request, AppSettings settings, CancellationToken ct = default)
        => throw new NotSupportedException("Single-episode reproposal is not implemented by this AI service.");
    Task<ConceptConsultationResult> ConsultConceptAsync(ConceptConsultationRequest request, AppSettings settings, CancellationToken ct = default)
        => throw new NotSupportedException("Concept consultation is not implemented by this AI service.");
    Task<ConceptExtractionResult> ExtractConceptUpdatesAsync(ConceptExtractionRequest request, AppSettings settings, CancellationToken ct = default)
        => throw new NotSupportedException("Concept extraction is not implemented by this AI service.");
    Task<ConsultationDigestResult> SummarizeConsultationHistoryAsync(ConsultationDigestRequest request, AppSettings settings, CancellationToken ct = default)
        => throw new NotSupportedException("Consultation history summarization is not implemented by this AI service.");
    Task<PlotGrowthConsultationResult> GrowPlotAsync(PlotGrowthConsultationRequest request, AppSettings settings, CancellationToken ct = default)
        => throw new NotSupportedException("Plot growth consultation is not implemented by this AI service.");
    Task<PlotSeedExpandResult> ExpandSeedPlotAsync(PlotSeedExpandRequest request, AppSettings settings, CancellationToken ct = default)
        => throw new NotSupportedException("Seed plot expansion is not implemented by this AI service.");
    Task<PlotOrganizeStructureResult> OrganizePlotIntoChaptersAsync(PlotOrganizeStructureRequest request, AppSettings settings, CancellationToken ct = default)
        => throw new NotSupportedException("Plot chapter organization is not implemented by this AI service.");
    Task<RevisionAiResponse> GenerateRevisionSlotsAsync(RevisionModeRequest request, AppSettings settings, CancellationToken ct = default)
        => throw new NotSupportedException("Revision mode slot generation is not implemented by this AI service.");
    Task<CharacterProfileCompletionResult> CompleteCharacterProfileAsync(CharacterProfileCompletionRequest request, AppSettings settings, CancellationToken ct = default)
        => throw new NotSupportedException("Character profile completion is not implemented by this AI service.");
}

public interface IAiGenerationStatusReporter
{
    string? LastGenerationWarning { get; }
    string? LastDoneReason { get; }
    event EventHandler<string>? GenerationStatusUpdated;
}

public sealed partial class NovelAiService : INovelAiService, IAiGenerationStatusReporter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private const string CandidateItemSchema = """
        {
          "type": "object",
          "properties": {
            "kind": { "type": "string", "enum": ["Character", "Relationship", "Lore", "Foreshadowing", "TimelineEvent"] },
            "name": { "type": "string" },
            "subCategory": { "type": "string" },
            "summary": { "type": "string" },
            "details": { "type": "string" },
            "extraField1": { "type": "string" },
            "extraField2": { "type": "string" },
            "extraField3": { "type": "string" },
            "extraField4": { "type": "string" }
          },
          "required": ["kind", "name", "subCategory", "summary", "details"]
        }
""";

    private const string DraftJsonSchema = $$"""
{
  "type": "object",
  "properties": {
    "title": { "type": "string" },
    "bodyText": { "type": "string" },
    "summary": { "type": "string" },
    "keyEventsAndChanges": { "type": "string" },
    "newSettingCandidates": {
      "type": "array",
      "items": {{CandidateItemSchema}}
    }
  },
  "required": ["title", "bodyText", "summary", "keyEventsAndChanges", "newSettingCandidates"]
}
""";

    private const string ContinueJsonSchema = """
{
  "type": "object",
  "properties": {
    "continuationText": { "type": "string" },
    "notes": { "type": "string" }
  },
  "required": ["continuationText", "notes"]
}
""";

    private const string RevisionJsonSchema = """
{
  "type": "object",
  "properties": {
    "title": { "type": "string" },
    "revisedText": { "type": "string" },
    "changeNotes": { "type": "string" }
  },
  "required": ["title", "revisedText", "changeNotes"]
}
""";

    private const string RevisionSlotsJsonSchema = """
{
  "type": "object",
  "properties": {
    "summary": { "type": "string" },
    "slots": {
      "type": "array",
      "items": {
        "type": "object",
        "properties": {
          "slotId": { "type": "string" },
          "text": { "type": "string" },
          "note": { "type": "string" }
        },
        "required": ["slotId", "text"]
      }
    }
  },
  "required": ["summary", "slots"]
}
""";

    private const string ConsultationJsonSchema = """
{
  "type": "object",
  "properties": {
    "reply": { "type": "string" },
    "suggestedOutlineSnippet": { "type": "string" }
  },
  "required": ["reply", "suggestedOutlineSnippet"]
}
""";

    private const string AnalysisJsonSchema = $$"""
{
  "type": "object",
  "properties": {
    "summary": { "type": "string" },
    "keyEventsAndChanges": { "type": "string" },
    "candidates": {
      "type": "array",
      "items": {{CandidateItemSchema}}
    }
  },
  "required": ["summary", "keyEventsAndChanges", "candidates"]
}
""";

    private const string ConsistencyJsonSchema = """
{
  "type": "object",
  "properties": {
    "summary": { "type": "string" },
    "issues": {
      "type": "array",
      "items": {
        "type": "object",
        "properties": {
          "episodeId": { "type": "string" },
          "episodeLabel": { "type": "string" },
          "category": { "type": "string" },
          "severity": { "type": "string", "enum": ["Low", "Medium", "High"] },
          "excerpt": { "type": "string" },
          "description": { "type": "string" },
          "suggestion": { "type": "string" }
        },
        "required": ["episodeId", "episodeLabel", "category", "severity", "excerpt", "description", "suggestion"]
      }
    }
  },
  "required": ["summary", "issues"]
}
""";

    private const string RedundancyJsonSchema = """
{
  "type": "object",
  "properties": {
    "summary": { "type": "string" },
    "suggestions": {
      "type": "array",
      "items": {
        "type": "object",
        "properties": {
          "category": { "type": "string", "enum": ["Appearance", "Scenery", "Psychology", "Exposition", "MeaningOrPlot", "ExcessiveModifier", "ForeignCharacter", "GarbledText", "Typo", "Grammar", "UnnaturalExpression", "Other"] },
          "beforeText": { "type": "string" },
          "afterText": { "type": "string" },
          "reason": { "type": "string" },
          "referenceNote": { "type": "string" }
        },
        "required": ["category", "beforeText", "afterText", "reason", "referenceNote"]
      }
    }
  },
  "required": ["summary", "suggestions"]
}
""";

    private const string IllustrationProposalJsonSchema = """
{
  "type": "object",
  "properties": {
    "proposals": {
      "type": "array",
      "items": {
        "type": "object",
        "properties": {
          "title": { "type": "string" },
          "isCoverOrFrontispiece": { "type": "boolean" },
          "placementDescription": { "type": "string" },
          "insertAfterLine": { "type": "string" },
          "purpose": { "type": "string" },
          "prompt": { "type": "string" },
          "caption": { "type": "string" },
          "aspectRatio": { "type": "string" },
          "suggestedReferenceAssetNames": { "type": "array", "items": { "type": "string" } }
        },
        "required": ["title", "isCoverOrFrontispiece", "placementDescription", "insertAfterLine", "purpose", "prompt", "caption", "aspectRatio", "suggestedReferenceAssetNames"]
      }
    }
  },
  "required": ["proposals"]
}
""";

    private const string IllustrationProposalWithComfyUiJsonSchema = """
{
  "type": "object",
  "properties": {
    "proposals": {
      "type": "array",
      "items": {
        "type": "object",
        "properties": {
          "title": { "type": "string" },
          "isCoverOrFrontispiece": { "type": "boolean" },
          "placementDescription": { "type": "string" },
          "insertAfterLine": { "type": "string" },
          "purpose": { "type": "string" },
          "prompt": { "type": "string" },
          "comfyUiPrompt": { "type": "string" },
          "caption": { "type": "string" },
          "aspectRatio": { "type": "string" },
          "suggestedReferenceAssetNames": { "type": "array", "items": { "type": "string" } }
        },
        "required": ["title", "isCoverOrFrontispiece", "placementDescription", "insertAfterLine", "purpose", "prompt", "comfyUiPrompt", "caption", "aspectRatio", "suggestedReferenceAssetNames"]
      }
    }
  },
  "required": ["proposals"]
}
""";

    private const string BatchOutlineProposalJsonSchema = """
{
  "type": "object",
  "properties": {
    "summary": { "type": "string" },
    "episodes": {
      "type": "array",
      "items": {
        "type": "object",
        "properties": {
          "chapterTitle": { "type": "string" },
          "title": { "type": "string" },
          "outlineMemo": { "type": "string" },
          "targetWordCount": { "type": "integer" }
        },
        "required": ["chapterTitle", "title", "outlineMemo", "targetWordCount"]
      }
    }
  },
  "required": ["summary", "episodes"]
}
""";

    private const string BatchSingleReproposalJsonSchema = """
{
  "type": "object",
  "properties": {
    "title": { "type": "string" },
    "outlineMemo": { "type": "string" },
    "targetWordCount": { "type": "integer" }
  },
  "required": ["title", "outlineMemo", "targetWordCount"]
}
""";

    private const string ConceptProposalItemSchema = """
        {
          "type": "object",
          "properties": {
            "section": { "type": "string", "enum": ["Title", "Genre", "ThemeAndHook", "Synopsis", "EndingPlan", "WorldSetting", "StyleGuide", "ArtStyleHint", "Character", "Relationship", "Lore", "Foreshadowing", "ChapterPlan"] },
            "operation": { "type": "string", "enum": ["SetField", "AddItem", "UpdateItem", "RemoveItem"] },
            "targetItemId": { "type": "string" },
            "targetName": { "type": "string" },
            "reason": { "type": "string" },
            "fieldValue": { "type": "string" },
            "character": {
              "type": "object",
              "properties": {
                "name": { "type": "string" },
                "reading": { "type": "string" },
                "role": { "type": "string" },
                "appearance": { "type": "string" },
                "personality": { "type": "string" },
                "speechStyle": { "type": "string" },
                "abilities": { "type": "string" },
                "notes": { "type": "string" }
              }
            },
            "relationship": {
              "type": "object",
              "properties": {
                "fromCharacterName": { "type": "string" },
                "toCharacterName": { "type": "string" },
                "relationType": { "type": "string" },
                "description": { "type": "string" }
              }
            },
            "lore": {
              "type": "object",
              "properties": {
                "name": { "type": "string" },
                "category": { "type": "string", "enum": ["Location", "Facility", "Organization", "MagicOrSystem", "Item", "CultureOrHistory", "Other"] },
                "summary": { "type": "string" },
                "details": { "type": "string" }
              }
            },
            "foreshadowing": {
              "type": "object",
              "properties": {
                "title": { "type": "string" },
                "description": { "type": "string" },
                "plannedPlantPoint": { "type": "string" },
                "plannedPayoffPoint": { "type": "string" }
              }
            },
            "chapterPlan": {
              "type": "object",
              "properties": {
                "title": { "type": "string" },
                "summary": { "type": "string" },
                "episodes": {
                  "type": "array",
                  "items": {
                    "type": "object",
                    "properties": {
                      "title": { "type": "string" },
                      "outlineMemo": { "type": "string" },
                      "targetWordCount": { "type": "integer" }
                    }
                  }
                }
              }
            }
          },
          "required": ["section", "operation", "targetName", "reason"]
        }
""";

    private const string ConceptConsultationJsonSchema = $$"""
{
  "type": "object",
  "properties": {
    "reply": { "type": "string" },
    "followUpQuestions": { "type": "array", "items": { "type": "string" } },
    "proposals": { "type": "array", "items": {{ConceptProposalItemSchema}} }
  },
  "required": ["reply", "followUpQuestions", "proposals"]
}
""";

    private const string ConceptExtractionJsonSchema = $$"""
{
  "type": "object",
  "properties": {
    "summary": { "type": "string" },
    "proposals": { "type": "array", "items": {{ConceptProposalItemSchema}} }
  },
  "required": ["summary", "proposals"]
}
""";

    private const string ConsultationDigestJsonSchema = """
{
  "type": "object",
  "properties": {
    "summaryText": { "type": "string" },
    "keyDecisions": { "type": "array", "items": { "type": "string" } },
    "openQuestions": { "type": "array", "items": { "type": "string" } }
  },
  "required": ["summaryText", "keyDecisions", "openQuestions"]
}
""";

    private const string PlotSeedExpandJsonSchema = """
{
  "type": "object",
  "properties": {
    "summary": { "type": "string" },
    "beats": {
      "type": "array",
      "items": {
        "type": "object",
        "properties": {
          "title": { "type": "string" },
          "arcStage": { "type": "string", "enum": ["Opening", "Development", "TurningPoint", "Climax", "Ending"] },
          "estimatedEpisodes": { "type": "number" },
          "summary": { "type": "string" },
          "storyValue": { "type": "string" },
          "involvedCharacters": { "type": "array", "items": { "type": "string" } }
        },
        "required": ["title", "arcStage", "estimatedEpisodes", "summary"]
      }
    },
    "characterProposals": {
      "type": "array",
      "items": {
        "type": "object",
        "properties": {
          "name": { "type": "string" },
          "reading": { "type": "string" },
          "role": { "type": "string" },
          "appearance": { "type": "string" },
          "personality": { "type": "string" },
          "speechStyle": { "type": "string" },
          "abilities": { "type": "string" },
          "storyImpact": { "type": "string" }
        },
        "required": ["name", "role"]
      }
    }
  },
  "required": ["beats"]
}
""";

    private const string PlotGrowthConsultationJsonSchema = """
{
  "type": "object",
  "properties": {
    "reply": { "type": "string" },
    "diagnosisNote": { "type": "string" },
    "creativeInvitations": { "type": "array", "items": { "type": "string" } },
    "proposals": {
      "type": "array",
      "items": {
        "type": "object",
        "properties": {
          "title": { "type": "string" },
          "angle": { "type": "string", "enum": ["FreeIdea", "Backstory", "EveOrPreparation", "JourneyIncident", "CharacterEncounter", "Aftermath", "MidpointConflict", "ForeshadowingAndMystery", "ClimaxAndResolution", "NewCharacterArc"] },
          "arcStage": { "type": "string", "enum": ["Opening", "Development", "TurningPoint", "Climax", "Ending"] },
          "insertAnchorBeatId": { "type": "string" },
          "insertPosition": { "type": "string", "enum": ["Before", "After", "End"] },
          "estimatedEpisodes": { "type": "number" },
          "summary": { "type": "string" },
          "storyValue": { "type": "string" },
          "involvedCharacters": { "type": "array", "items": { "type": "string" } }
        },
        "required": ["title", "angle", "arcStage", "estimatedEpisodes", "summary", "storyValue"]
      }
    },
    "characterProposals": {
      "type": "array",
      "items": {
        "type": "object",
        "properties": {
          "name": { "type": "string" },
          "reading": { "type": "string" },
          "role": { "type": "string" },
          "appearance": { "type": "string" },
          "personality": { "type": "string" },
          "speechStyle": { "type": "string" },
          "abilities": { "type": "string" },
          "storyImpact": { "type": "string" }
        },
        "required": ["name", "role", "personality", "storyImpact"]
      }
    }
  },
  "required": ["reply", "creativeInvitations", "proposals", "characterProposals"]
}
""";

    private const string PlotOrganizeStructureJsonSchema = """
{
  "type": "object",
  "properties": {
    "summary": { "type": "string" },
    "chapters": {
      "type": "array",
      "items": {
        "type": "object",
        "properties": {
          "title": { "type": "string" },
          "summary": { "type": "string" },
          "episodes": {
            "type": "array",
            "items": {
              "type": "object",
              "properties": {
                "title": { "type": "string" },
                "outlineMemo": { "type": "string" },
                "targetWordCount": { "type": "integer" }
              },
              "required": ["title", "outlineMemo", "targetWordCount"]
            }
          }
        },
        "required": ["title", "summary", "episodes"]
      }
    }
  },
  "required": ["summary", "chapters"]
}
""";

    private readonly AntigravityCliRunner _cliRunner;
    private readonly ISecretStore _secretStore;
    private readonly HttpClient _httpClient;
    private readonly IOllamaClient _ollamaClient;

    public string? LastGenerationWarning { get; private set; }
    public string? LastDoneReason { get; private set; }
    public event EventHandler<string>? GenerationStatusUpdated;

    public NovelAiService(
        AntigravityCliRunner cliRunner,
        ISecretStore secretStore,
        HttpClient? httpClient = null,
        IOllamaClient? ollamaClient = null)
    {
        _cliRunner = cliRunner;
        _secretStore = secretStore;
        _httpClient = httpClient ?? new HttpClient();
        _ollamaClient = ollamaClient ?? new OllamaClient();
    }

    public async Task<EpisodeDraftResult> DraftEpisodeAsync(EpisodeDraftRequest request, AppSettings settings, CancellationToken ct = default)
    {
        var prompt = BuildDraftPrompt(request);
        var raw = await InvokeTextAiAsync(prompt, DraftJsonSchema, settings, ct);
        return ParseDraftResult(raw, request.EpisodeTitleHint, request.EpisodeNumber, strictJson: settings.TextAiProvider == TextAiProviderKind.Ollama);
    }

    public async Task<EpisodeContinueResult> ContinueEpisodeAsync(EpisodeContinueRequest request, AppSettings settings, CancellationToken ct = default)
    {
        var prompt = BuildContinuePrompt(request);
        var raw = await InvokeTextAiAsync(prompt, ContinueJsonSchema, settings, ct);
        return ParseContinueResult(raw, strictJson: settings.TextAiProvider == TextAiProviderKind.Ollama);
    }

    public async Task<EpisodeRevisionResult> ReviseEpisodeAsync(EpisodeRevisionRequest request, AppSettings settings, CancellationToken ct = default)
    {
        var prompt = BuildRevisionPrompt(request);
        var raw = await InvokeTextAiAsync(prompt, RevisionJsonSchema, settings, ct);
        return ParseRevisionResult(raw, !string.IsNullOrWhiteSpace(request.SelectedExcerpt), request.Episode.Title, strictJson: settings.TextAiProvider == TextAiProviderKind.Ollama);
    }

    public async Task<ConsultationResult> ConsultStoryAsync(ConsultationRequest request, AppSettings settings, CancellationToken ct = default)
    {
        var prompt = BuildConsultationPrompt(request);
        var raw = await InvokeTextAiAsync(prompt, ConsultationJsonSchema, settings, ct);
        return ParseConsultationResult(raw, strictJson: settings.TextAiProvider == TextAiProviderKind.Ollama);
    }

    public async Task<EpisodeAnalysisResult> AnalyzeEpisodeAndExtractSettingsAsync(
        NovelProject novel,
        NovelEpisode episode,
        AppSettings settings,
        CancellationToken ct = default)
    {
        var prompt = BuildAnalysisPrompt(novel, episode);
        var raw = await InvokeTextAiAsync(prompt, AnalysisJsonSchema, settings, ct);
        return ParseAnalysisResult(raw, $"{episode.EpisodeLabel}『{episode.DisplayTitle}』", strictJson: settings.TextAiProvider == TextAiProviderKind.Ollama);
    }

    public Task<ConsistencyCheckResult> CheckConsistencyAsync(
        NovelProject novel,
        IReadOnlyList<NovelEpisode> targetEpisodes,
        AppSettings settings,
        CancellationToken ct = default)
        => CheckConsistencyAsync(novel, targetEpisodes, precedingContextEpisodes: null, settings, ct);

    public async Task<ConsistencyCheckResult> CheckConsistencyAsync(
        NovelProject novel,
        IReadOnlyList<NovelEpisode> targetEpisodes,
        IReadOnlyList<NovelEpisode>? precedingContextEpisodes,
        AppSettings settings,
        CancellationToken ct = default)
    {
        var prompt = BuildConsistencyCheckPrompt(novel, targetEpisodes, precedingContextEpisodes);
        var raw = await InvokeTextAiAsync(prompt, ConsistencyJsonSchema, settings, ct);
        return ParseConsistencyResult(raw, strictJson: settings.TextAiProvider == TextAiProviderKind.Ollama);
    }

    public async Task<RedundancyCheckResult> CheckRedundancyAsync(
        RedundancyCheckRequest request,
        AppSettings settings,
        CancellationToken ct = default)
    {
        var prompt = BuildRedundancyCheckPrompt(request);
        var raw = await InvokeTextAiAsync(prompt, RedundancyJsonSchema, settings, ct);
        return ParseRedundancyCheckResult(
            raw,
            request.CurrentEpisode.BodyText ?? string.Empty,
            strictJson: settings.TextAiProvider == TextAiProviderKind.Ollama);
    }

    private const string NanoBananaPromptOnlyJsonSchema = """
{
  "type": "object",
  "properties": {
    "prompt": { "type": "string" }
  },
  "required": ["prompt"]
}
""";

    public async Task<IllustrationProposalResult> ProposeIllustrationsAsync(
        NovelProject novel,
        NovelEpisode episode,
        IReadOnlyList<ReferenceAsset> availableAssets,
        AppSettings settings,
        CancellationToken ct = default)
    {
        var loc = LocalizationService.Instance;
        var includeComfyUi = settings.GenerateComfyUiPromptOnIllustrationProposal;
        var prompt = BuildIllustrationProposalPrompt(novel, episode, availableAssets, includeComfyUi);
        var schema = includeComfyUi ? IllustrationProposalWithComfyUiJsonSchema : IllustrationProposalJsonSchema;
        var raw = await InvokeTextAiAsync(prompt, schema, settings, ct);
        var result = ParseIllustrationProposalResult(raw);

        // Hybrid guard (Option 2): if writing language is non-English and a proposal's Nano Banana
        // `prompt` accidentally bled into English (e.g., pulled by the ComfyUI English addon),
        // automatically rewrite ONLY the affected slot(s) into natural prose in the writing language.
        var writingLang = loc.CurrentLanguageCode;
        var artStyle = !string.IsNullOrWhiteSpace(novel.Bible.ArtStyleHint)
            ? novel.Bible.ArtStyleHint.Trim()
            : loc.GetPrompt("Common.DefaultArtStyle");

        foreach (var item in result.Proposals)
        {
            if (ct.IsCancellationRequested) break;
            if (!IsLikelyEnglishLanguageBleed(item.Prompt, writingLang, item.ComfyUiPrompt))
            {
                continue;
            }

            // Preserve the English prompt into ComfyUiPrompt if ComfyUI was requested and left empty
            if (includeComfyUi && string.IsNullOrWhiteSpace(item.ComfyUiPrompt))
            {
                item.ComfyUiPrompt = item.Prompt;
            }

            try
            {
                var localizePrompt = loc.FormatPrompt(
                    "IllustrationProposal.LocalizeNanoBananaPrompt",
                    item.Title,
                    item.Purpose,
                    artStyle,
                    item.Prompt);
                var localizedRaw = await InvokeTextAiAsync(localizePrompt, NanoBananaPromptOnlyJsonSchema, settings, ct);
                var rewritten = ParseLocalizeNanoBananaPromptResult(localizedRaw);
                if (!string.IsNullOrWhiteSpace(rewritten) &&
                    !IsLikelyEnglishLanguageBleed(rewritten, writingLang, item.ComfyUiPrompt))
                {
                    item.Prompt = rewritten;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // Best-effort auto-correction: never fail the entire illustration proposal if rewrite fails
            }
        }

        return result;
    }

    /// <summary>
    /// Detects when a Nano Banana illustration prompt accidentally bled into English while the
    /// active writing language is non-English (e.g., cross-field language bleed from ComfyUI tags).
    /// </summary>
    public static bool IsLikelyEnglishLanguageBleed(
        string? promptText,
        string writingLanguageCode,
        string? comfyUiPrompt = null)
    {
        if (string.IsNullOrWhiteSpace(promptText) ||
            string.IsNullOrWhiteSpace(writingLanguageCode) ||
            writingLanguageCode.StartsWith("en", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var trimmed = promptText.Trim();
        var asciiLetters = 0;
        var targetScriptChars = 0;
        var nonAsciiLetters = 0;

        foreach (var ch in trimmed)
        {
            if ((ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z'))
            {
                asciiLetters++;
                continue;
            }

            if (char.IsLetter(ch) && ch > 127)
            {
                nonAsciiLetters++;
            }

            if (MatchesTargetNonLatinScript(ch, writingLanguageCode))
            {
                targetScriptChars++;
            }
        }

        // Non-Latin writing languages (ja, zh-CN, zh-TW, ko, ru): very high precision script check
        if (IsNonLatinWritingLanguage(writingLanguageCode))
        {
            if (targetScriptChars == 0 && asciiLetters >= 12)
            {
                return true;
            }

            var totalLetters = asciiLetters + targetScriptChars;
            return totalLetters >= 20 && targetScriptChars <= 2 && (double)asciiLetters / totalLetters >= 0.85;
        }

        // Latin-script non-English languages (fr, de, es, pt-BR):
        // Flag if identical/near-identical to comfyUiPrompt, or comma-separated ASCII English tag list
        if (!string.IsNullOrWhiteSpace(comfyUiPrompt) &&
            string.Equals(trimmed, comfyUiPrompt.Trim(), StringComparison.OrdinalIgnoreCase) &&
            asciiLetters >= 12)
        {
            return true;
        }

        var commaCount = trimmed.Count(c => c == ',');
        if (nonAsciiLetters == 0 && asciiLetters >= 25 && commaCount >= 3)
        {
            var lower = trimmed.ToLowerInvariant();
            if (lower.Contains("1girl") || lower.Contains("1boy") ||
                lower.Contains("looking at") || lower.Contains("standing") ||
                lower.Contains("wearing") || lower.Contains("lighting") ||
                lower.Contains("illustration style"))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsNonLatinWritingLanguage(string lang) =>
        lang.StartsWith("ja", StringComparison.OrdinalIgnoreCase) ||
        lang.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ||
        lang.StartsWith("ko", StringComparison.OrdinalIgnoreCase) ||
        lang.StartsWith("ru", StringComparison.OrdinalIgnoreCase);

    private static bool MatchesTargetNonLatinScript(char ch, string lang)
    {
        if (lang.StartsWith("ja", StringComparison.OrdinalIgnoreCase))
        {
            return (ch >= '\u3040' && ch <= '\u309F') // Hiragana
                || (ch >= '\u30A0' && ch <= '\u30FF') // Katakana
                || (ch >= '\u4E00' && ch <= '\u9FFF'); // CJK Unified Ideographs
        }
        if (lang.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
        {
            return ch >= '\u4E00' && ch <= '\u9FFF';
        }
        if (lang.StartsWith("ko", StringComparison.OrdinalIgnoreCase))
        {
            return (ch >= '\uAC00' && ch <= '\uD7AF') || (ch >= '\u1100' && ch <= '\u11FF');
        }
        if (lang.StartsWith("ru", StringComparison.OrdinalIgnoreCase))
        {
            return ch >= '\u0400' && ch <= '\u04FF';
        }
        return false;
    }

    public static string ParseLocalizeNanoBananaPromptResult(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var json = ExtractJsonBlock(raw);
        if (!string.IsNullOrWhiteSpace(json))
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    var p = TryGetStringProperty(doc.RootElement, "prompt")?.Trim();
                    if (!string.IsNullOrWhiteSpace(p)) return p;
                }
            }
            catch
            {
                // Fall back below
            }
        }
        return string.Empty;
    }

    private const string ComfyUiPromptJsonSchema = """
{
  "type": "object",
  "properties": {
    "comfyUiPrompt": { "type": "string" }
  },
  "required": ["comfyUiPrompt"]
}
""";

    public async Task<string> GenerateComfyUiPromptAsync(
        NovelProject novel,
        NovelEpisode episode,
        IllustrationSlot slot,
        AppSettings settings,
        CancellationToken ct = default)
    {
        var prompt = BuildComfyUiPromptConversionPrompt(novel, episode, slot);
        var raw = await InvokeTextAiAsync(prompt, ComfyUiPromptJsonSchema, settings, ct);
        return ParseComfyUiPromptResult(raw);
    }

    public async Task<BatchOutlineProposalResult> ProposeBatchOutlineAsync(
        BatchOutlineProposalRequest request,
        AppSettings settings,
        CancellationToken ct = default)
    {
        var prompt = BuildBatchOutlineProposalPrompt(request);
        var raw = await InvokeTextAiAsync(prompt, BatchOutlineProposalJsonSchema, settings, ct);
        return ParseBatchOutlineProposalResult(raw, request.EpisodeCountToAdd, request.DefaultTargetWordCount);
    }

    public async Task<BatchSingleEpisodeReproposalResult> ReproposeBatchEpisodeAsync(
        BatchSingleEpisodeReproposalRequest request,
        AppSettings settings,
        CancellationToken ct = default)
    {
        var prompt = BuildBatchSingleReproposalPrompt(request);
        var raw = await InvokeTextAiAsync(prompt, BatchSingleReproposalJsonSchema, settings, ct);
        var fallbackWords = request.TargetItemIndex >= 0 && request.TargetItemIndex < request.AllPlanItems.Count
            ? request.AllPlanItems[request.TargetItemIndex].TargetWordCount
            : 3000;
        return ParseBatchSingleReproposalResult(raw, fallbackWords);
    }

    public async Task<ConceptConsultationResult> ConsultConceptAsync(
        ConceptConsultationRequest request,
        AppSettings settings,
        CancellationToken ct = default)
    {
        var prompt = BuildConceptConsultationPrompt(request);
        var raw = await InvokeTextAiAsync(prompt, ConceptConsultationJsonSchema, settings, ct);
        return ParseConceptConsultationResult(raw, strictJson: settings.TextAiProvider == TextAiProviderKind.Ollama);
    }

    public async Task<ConceptExtractionResult> ExtractConceptUpdatesAsync(
        ConceptExtractionRequest request,
        AppSettings settings,
        CancellationToken ct = default)
    {
        var prompt = BuildConceptExtractionPrompt(request);
        var raw = await InvokeTextAiAsync(prompt, ConceptExtractionJsonSchema, settings, ct);
        return ParseConceptExtractionResult(raw);
    }

    public async Task<ConsultationDigestResult> SummarizeConsultationHistoryAsync(
        ConsultationDigestRequest request,
        AppSettings settings,
        CancellationToken ct = default)
    {
        var prompt = BuildConsultationDigestPrompt(request);
        var raw = await InvokeTextAiAsync(prompt, ConsultationDigestJsonSchema, settings, ct);
        return ParseConsultationDigestResult(raw);
    }

    public async Task<PlotGrowthConsultationResult> GrowPlotAsync(
        PlotGrowthConsultationRequest request,
        AppSettings settings,
        CancellationToken ct = default)
    {
        var prompt = BuildPlotGrowthConsultationPrompt(request);
        var raw = await InvokeTextAiAsync(prompt, PlotGrowthConsultationJsonSchema, settings, ct);
        return ParsePlotGrowthConsultationResult(raw, strictJson: settings.TextAiProvider == TextAiProviderKind.Ollama);
    }

    public async Task<PlotSeedExpandResult> ExpandSeedPlotAsync(
        PlotSeedExpandRequest request,
        AppSettings settings,
        CancellationToken ct = default)
    {
        var prompt = BuildPlotSeedExpandPrompt(request);
        var raw = await InvokeTextAiAsync(prompt, PlotSeedExpandJsonSchema, settings, ct);
        return ParsePlotSeedExpandResult(raw);
    }

    public async Task<PlotOrganizeStructureResult> OrganizePlotIntoChaptersAsync(
        PlotOrganizeStructureRequest request,
        AppSettings settings,
        CancellationToken ct = default)
    {
        var prompt = BuildPlotOrganizeStructurePrompt(request);
        var raw = await InvokeTextAiAsync(prompt, PlotOrganizeStructureJsonSchema, settings, ct);
        return ParsePlotOrganizeStructureResult(raw, request.TargetWordsPerEpisode);
    }

    private const string CharacterProfileCompletionJsonSchema = """
{
  "type": "object",
  "properties": {
    "reading": { "type": "string" },
    "role": { "type": "string" },
    "ageOrGeneration": { "type": "string" },
    "gender": { "type": "string" },
    "species": { "type": "string" },
    "appearance": { "type": "string" },
    "personality": { "type": "string" },
    "speechStyle": { "type": "string" },
    "abilities": { "type": "string" },
    "currentStatusAndChanges": { "type": "string" }
  }
}
""";

    public async Task<CharacterProfileCompletionResult> CompleteCharacterProfileAsync(
        CharacterProfileCompletionRequest request,
        AppSettings settings,
        CancellationToken ct = default)
    {
        var prompt = BuildCharacterProfileCompletionPrompt(request);
        var raw = await InvokeTextAiAsync(prompt, CharacterProfileCompletionJsonSchema, settings, ct);
        return ParseCharacterProfileCompletionResult(raw);
    }

    public static string BuildCharacterProfileCompletionPrompt(CharacterProfileCompletionRequest request)
    {
        var loc = LocalizationService.Instance;
        var bibleContext = StoryBibleService.BuildPromptContext(request.Novel, includeResolvedForeshadowing: false);
        var c = request.TargetCharacter;
        var emptyTag = loc.GetPrompt("Common.Unspecified");

        var currentProfile = new System.Text.StringBuilder();
        currentProfile.AppendLine($"- name: {(string.IsNullOrWhiteSpace(c.Name) ? emptyTag : c.Name)}");
        currentProfile.AppendLine($"- reading: {(string.IsNullOrWhiteSpace(c.Reading) ? emptyTag : c.Reading)}");
        currentProfile.AppendLine($"- role: {(string.IsNullOrWhiteSpace(c.Role) ? emptyTag : c.Role)}");
        currentProfile.AppendLine($"- ageOrGeneration: {(string.IsNullOrWhiteSpace(c.AgeOrGeneration) ? emptyTag : c.AgeOrGeneration)}");
        currentProfile.AppendLine($"- gender: {(string.IsNullOrWhiteSpace(c.Gender) ? emptyTag : c.Gender)}");
        currentProfile.AppendLine($"- species: {(string.IsNullOrWhiteSpace(c.Species) ? emptyTag : c.Species)}");
        currentProfile.AppendLine($"- appearance: {(string.IsNullOrWhiteSpace(c.Appearance) ? emptyTag : c.Appearance)}");
        currentProfile.AppendLine($"- personality: {(string.IsNullOrWhiteSpace(c.Personality) ? emptyTag : c.Personality)}");
        currentProfile.AppendLine($"- speechStyle: {(string.IsNullOrWhiteSpace(c.SpeechStyle) ? emptyTag : c.SpeechStyle)}");
        currentProfile.AppendLine($"- abilities: {(string.IsNullOrWhiteSpace(c.Abilities) ? emptyTag : c.Abilities)}");
        currentProfile.AppendLine($"- currentStatusAndChanges: {(string.IsNullOrWhiteSpace(c.CurrentStatusAndChanges) ? emptyTag : c.CurrentStatusAndChanges)}");

        var consultBlock = string.IsNullOrWhiteSpace(request.ConsultationContextSummary)
            ? emptyTag
            : request.ConsultationContextSummary.Trim();

        return loc.FormatPrompt(
            "Bible.CharacterComplete.Prompt",
            bibleContext,
            consultBlock,
            currentProfile.ToString().TrimEnd());
    }

    public static CharacterProfileCompletionResult ParseCharacterProfileCompletionResult(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            throw new InvalidOperationException(LocalizationService.Instance.Get("Service.AiInvalidStructuredResponse"));
        }

        var json = ExtractJsonBlock(raw);
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new InvalidOperationException(LocalizationService.Instance.Get("Service.AiInvalidStructuredResponse"));
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidOperationException(LocalizationService.Instance.Get("Service.AiInvalidStructuredResponse"));
            }

            var root = doc.RootElement;
            return new CharacterProfileCompletionResult
            {
                Reading = TryGetStringProperty(root, "reading")?.Trim() ?? string.Empty,
                Role = TryGetStringProperty(root, "role")?.Trim() ?? string.Empty,
                AgeOrGeneration = TryGetStringProperty(root, "ageOrGeneration")?.Trim() ?? string.Empty,
                Gender = TryGetStringProperty(root, "gender")?.Trim() ?? string.Empty,
                Species = TryGetStringProperty(root, "species")?.Trim() ?? string.Empty,
                Appearance = TryGetStringProperty(root, "appearance")?.Trim() ?? string.Empty,
                Personality = TryGetStringProperty(root, "personality")?.Trim() ?? string.Empty,
                SpeechStyle = TryGetStringProperty(root, "speechStyle")?.Trim() ?? string.Empty,
                Abilities = TryGetStringProperty(root, "abilities")?.Trim() ?? string.Empty,
                CurrentStatusAndChanges = TryGetStringProperty(root, "currentStatusAndChanges")?.Trim() ?? string.Empty
            };
        }
        catch (JsonException)
        {
            throw new InvalidOperationException(LocalizationService.Instance.Get("Service.AiInvalidStructuredResponse"));
        }
    }

    public async Task<RevisionAiResponse> GenerateRevisionSlotsAsync(
        RevisionModeRequest request,
        AppSettings settings,
        CancellationToken ct = default)
    {
        var (systemPrompt, userPrompt) = RevisionContextBuilder.BuildRevisionPrompts(
            request.Novel,
            request.Episode,
            request.PreviousEpisodes,
            request.Partition,
            request.Preset,
            request.UserInstruction,
            request.TargetWordCount);

        var combinedPrompt = string.IsNullOrWhiteSpace(systemPrompt)
            ? userPrompt
            : $"{systemPrompt}\n\n{userPrompt}";

        var raw = await InvokeTextAiAsync(combinedPrompt, RevisionSlotsJsonSchema, settings, ct);
        return ParseRevisionSlotsResponse(raw);
    }

    public static RevisionAiResponse ParseRevisionSlotsResponse(string raw)
    {
        var json = ExtractJsonBlock(raw);
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new InvalidOperationException(LocalizationService.Instance.Get("Service.AiInvalidStructuredResponse"));
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidOperationException(LocalizationService.Instance.Get("Service.AiInvalidStructuredResponse"));
            }

            var root = doc.RootElement;
            var summary = TryGetStringProperty(root, "summary")?.Trim() ?? string.Empty;

            if (!TryGetPropertyIgnoreCase(root, "slots", out var slotsEl) || slotsEl.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidOperationException(LocalizationService.Instance.Get("Service.AiInvalidStructuredResponse"));
            }

            var slots = new List<RevisionAiSlotOutput>();
            foreach (var item in slotsEl.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;

                var slotId = TryGetStringProperty(item, "slotId")?.Trim() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(slotId)) continue;

                var text = string.Empty;
                if (TryGetPropertyIgnoreCase(item, "text", out var textEl))
                {
                    if (textEl.ValueKind == JsonValueKind.String)
                    {
                        text = textEl.GetString() ?? string.Empty;
                    }
                    else if (textEl.ValueKind == JsonValueKind.Array)
                    {
                        text = string.Join("\n", textEl.EnumerateArray()
                            .Where(e => e.ValueKind == JsonValueKind.String)
                            .Select(e => e.GetString() ?? string.Empty));
                    }
                }
                else if (TryGetPropertyIgnoreCase(item, "paragraphs", out var paraEl) && paraEl.ValueKind == JsonValueKind.Array)
                {
                    text = string.Join("\n", paraEl.EnumerateArray()
                        .Where(e => e.ValueKind == JsonValueKind.String)
                        .Select(e => e.GetString() ?? string.Empty));
                }

                var note = TryGetStringProperty(item, "note")?.Trim() ?? string.Empty;
                slots.Add(new RevisionAiSlotOutput
                {
                    SlotId = slotId,
                    Text = text,
                    Note = note
                });
            }

            return new RevisionAiResponse
            {
                Summary = summary,
                Slots = slots,
                RawResponse = raw
            };
        }
        catch (InvalidOperationException)
        {
            throw;
        }
        catch
        {
            throw new InvalidOperationException(LocalizationService.Instance.Get("Service.AiInvalidStructuredResponse"));
        }
    }

    private async Task<string> InvokeTextAiAsync(string prompt, string jsonSchema, AppSettings settings, CancellationToken ct)
    {
        LastGenerationWarning = null;
        LastDoneReason = null;

        if (settings.TextAiProvider == TextAiProviderKind.Ollama)
        {
            // Strictly uses the configured Ollama server; NEVER silently falls back to Antigravity CLI or pay-as-you-go APIs.
            var progress = new Progress<OllamaGenerationProgress>(p =>
            {
                GenerationStatusUpdated?.Invoke(
                    this,
                    LocalizationService.Instance.Format("Status.OllamaGeneratingProgress", p.ModelName, p.GeneratedChars));
            });

            var res = await _ollamaClient.GenerateChatAsync(
                settings,
                new OllamaChatRequest
                {
                    Prompt = prompt,
                    JsonSchema = jsonSchema,
                    Progress = progress
                },
                ct);

            LastGenerationWarning = res.ContextWarning;
            LastDoneReason = res.DoneReason;
            return res.Content;
        }

        if (settings.TextAiProvider == TextAiProviderKind.AntigravityCli)
        {
            // Strictly uses Antigravity CLI subscription quota; NEVER silently falls back to pay-as-you-go API.
            var res = await _cliRunner.RunPromptAsync(
                settings,
                prompt,
                new AntigravityRunOptions
                {
                    JsonSchemaContent = jsonSchema,
                    TextOnlyStrictMode = true,
                    AllowImageGenerationTools = false
                },
                ct);

            if (!res.Success)
            {
                throw new InvalidOperationException(res.ErrorMessage ?? LocalizationService.Instance.Get("Service.CliNoResponse"));
            }

            return !string.IsNullOrWhiteSpace(res.StructuredOutputJson)
                ? res.StructuredOutputJson
                : res.ResponseText;
        }

        // Pay-as-you-go Gemini REST API — executed ONLY when explicitly selected by the user in Settings.
        var apiKey = _secretStore.GetSecret(SecretKeys.GeminiApiKey)
                     ?? Environment.GetEnvironmentVariable("GEMINI_API_KEY");
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new InvalidOperationException(LocalizationService.Instance.Get("Service.AiGeminiNoKey"));
        }

        var model = string.IsNullOrWhiteSpace(settings.GeminiApiTextModel)
            ? "gemini-2.5-flash"
            : settings.GeminiApiTextModel.Trim();

        var url = $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(model)}:generateContent";
        var payload = new
        {
            contents = new[]
            {
                new
                {
                    role = "user",
                    parts = new[] { new { text = prompt } }
                }
            },
            generationConfig = new
            {
                temperature = 0.85
            }
        };

        using var req = new HttpRequestMessage(HttpMethod.Post, url);
        req.Headers.Add("x-goog-api-key", apiKey);
        req.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(Math.Max(30, settings.AiTimeoutSeconds)));

        using var resp = await _httpClient.SendAsync(req, cts.Token);
        var body = await resp.Content.ReadAsStringAsync(cts.Token);
        if (!resp.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(LocalizationService.Instance.Format("Service.AiGeminiHttpError", (int)resp.StatusCode, Truncate(body, 400)));
        }

        using var doc = JsonDocument.Parse(body);
        var sb = new StringBuilder();
        if (doc.RootElement.TryGetProperty("candidates", out var candidates) && candidates.GetArrayLength() > 0)
        {
            var parts = candidates[0].GetProperty("content").GetProperty("parts");
            foreach (var part in parts.EnumerateArray())
            {
                if (part.TryGetProperty("text", out var t))
                {
                    sb.Append(t.GetString());
                }
            }
        }

        return sb.ToString();
    }

    public static string BuildDraftPrompt(EpisodeDraftRequest request)
    {
        var loc = LocalizationService.Instance;
        var style = !string.IsNullOrWhiteSpace(request.Novel.Bible.StyleGuide)
            ? request.Novel.Bible.StyleGuide.Trim()
            : loc.GetPrompt("Common.NaturalNovelStyle");
        var bibleContext = !string.IsNullOrWhiteSpace(request.OverrideBibleContext)
            ? request.OverrideBibleContext
            : StoryBibleService.BuildPromptContext(request.Novel, request.PreviousEpisodes);
        var chapterLabel = request.Chapter?.DisplayTitle ?? loc.GetPrompt("Common.Unspecified");
        var titleHint = string.IsNullOrWhiteSpace(request.EpisodeTitleHint)
            ? loc.GetPrompt("Common.Unspecified")
            : request.EpisodeTitleHint.Trim();

        var outlineBlock = string.IsNullOrWhiteSpace(request.AdditionalPromptGuidance)
            ? request.OutlineMemo
            : $"{request.OutlineMemo}\n\n{request.AdditionalPromptGuidance.Trim()}";

        return loc.FormatPrompt(
            "Draft.Prompt",
            request.TargetWordCount,
            request.TargetWordCount,
            style,
            bibleContext,
            chapterLabel,
            request.EpisodeNumber,
            titleHint,
            outlineBlock);
    }

    public static string BuildContinuePrompt(EpisodeContinueRequest request)
    {
        var loc = LocalizationService.Instance;
        var bibleContext = StoryBibleService.BuildPromptContext(request.Novel, request.PreviousEpisodes);
        var guidance = string.IsNullOrWhiteSpace(request.ContinuationGuidance)
            ? loc.GetPrompt("Continue.DefaultGuidance")
            : request.ContinuationGuidance.Trim();

        return loc.FormatPrompt(
            "Continue.Prompt",
            request.AdditionalWordCount,
            bibleContext,
            request.Episode.EpisodeLabel,
            request.Episode.DisplayTitle,
            request.Episode.BodyText,
            guidance);
    }

    public static string BuildRevisionPrompt(EpisodeRevisionRequest request)
    {
        var loc = LocalizationService.Instance;
        var bibleContext = StoryBibleService.BuildPromptContext(request.Novel, request.PreviousEpisodes);

        if (!string.IsNullOrWhiteSpace(request.SelectedExcerpt))
        {
            return loc.FormatPrompt(
                "Revise.Partial",
                bibleContext,
                request.Episode.BodyText,
                request.SelectedExcerpt,
                request.RevisionInstruction);
        }

        return loc.FormatPrompt(
            "Revise.Whole",
            bibleContext,
            request.Episode.Title,
            request.Episode.BodyText,
            request.RevisionInstruction);
    }

    public static string BuildConsultationPrompt(ConsultationRequest request)
    {
        var loc = LocalizationService.Instance;
        var bibleContext = StoryBibleService.BuildPromptContext(request.Novel, request.AllEpisodes, includeResolvedForeshadowing: true);

        var currentEpSection = string.Empty;
        if (request.CurrentEpisode is not null)
        {
            currentEpSection = loc.FormatPrompt(
                "Consult.CurrentEpisodeSection",
                request.CurrentEpisode.EpisodeLabel,
                request.CurrentEpisode.DisplayTitle,
                string.IsNullOrWhiteSpace(request.CurrentEpisode.OutlineMemo) ? loc.GetPrompt("Common.Unset") : request.CurrentEpisode.OutlineMemo,
                string.IsNullOrWhiteSpace(request.CurrentEpisode.BodyText) ? loc.GetPrompt("Common.Unset") : Truncate(request.CurrentEpisode.BodyText, 1200));
        }

        var historySection = string.Empty;
        if (request.Novel.ConsultationHistory.Count > 0)
        {
            var lines = new StringBuilder();
            var userLabel = loc.GetPrompt("Consult.RoleUser");
            var aiLabel = loc.GetPrompt("Consult.RoleAssistant");
            foreach (var msg in request.Novel.ConsultationHistory.TakeLast(10))
            {
                var role = msg.IsAssistant ? aiLabel : userLabel;
                lines.AppendLine($"- {role}: {Truncate(msg.Content, 500)}");
            }
            historySection = loc.FormatPrompt("Consult.HistorySection", lines.ToString().TrimEnd());
        }

        return loc.FormatPrompt(
            "Consult.Prompt",
            bibleContext,
            currentEpSection,
            historySection,
            request.UserMessage);
    }

    public static string BuildAnalysisPrompt(NovelProject novel, NovelEpisode episode)
    {
        var loc = LocalizationService.Instance;
        var bibleContext = StoryBibleService.BuildPromptContext(novel, includeResolvedForeshadowing: true);

        return loc.FormatPrompt(
            "Analyze.Prompt",
            bibleContext,
            episode.EpisodeLabel,
            episode.DisplayTitle,
            episode.BodyText);
    }

    public static string BuildConsistencyCheckPrompt(
        NovelProject novel,
        IReadOnlyList<NovelEpisode> targetEpisodes,
        IReadOnlyList<NovelEpisode>? precedingContextEpisodes = null)
    {
        var loc = LocalizationService.Instance;
        var bibleContext = StoryBibleService.BuildPromptContext(novel, precedingContextEpisodes, includeResolvedForeshadowing: true);
        var episodesSb = new StringBuilder();
        foreach (var ep in NovelStructureOrder.OrderEpisodes(novel, targetEpisodes))
        {
            episodesSb.AppendLine(loc.FormatPrompt("Consistency.EpisodeHeader", ep.Id, ep.EpisodeLabel, ep.DisplayTitle));
            episodesSb.AppendLine(ep.BodyText);
            episodesSb.AppendLine();
        }

        return loc.FormatPrompt(
            "Consistency.Prompt",
            bibleContext,
            episodesSb.ToString().TrimEnd());
    }

    public static string BuildRedundancyCheckPrompt(RedundancyCheckRequest request)
    {
        var loc = LocalizationService.Instance;
        var bibleContext = StoryBibleService.BuildPromptContext(request.Novel, includeResolvedForeshadowing: false);

        string recentEpisodesBlock;
        if (request.RecentPreviousEpisodes.Count > 0)
        {
            var sb = new StringBuilder();
            foreach (var prev in NovelStructureOrder.OrderEpisodes(request.Novel, request.RecentPreviousEpisodes))
            {
                if (string.IsNullOrWhiteSpace(prev.BodyText)) continue;
                sb.AppendLine(loc.FormatPrompt("Redundancy.PreviousEpisodeHeader", prev.EpisodeLabel, prev.DisplayTitle));
                sb.AppendLine(prev.BodyText);
                sb.AppendLine();
            }
            recentEpisodesBlock = sb.Length > 0
                ? sb.ToString().TrimEnd()
                : loc.GetPrompt("Redundancy.NoPreviousEpisodes");
        }
        else
        {
            recentEpisodesBlock = loc.GetPrompt("Redundancy.NoPreviousEpisodes");
        }

        return loc.FormatPrompt(
            "Redundancy.Prompt",
            bibleContext,
            recentEpisodesBlock,
            request.CurrentEpisode.EpisodeLabel,
            request.CurrentEpisode.DisplayTitle,
            request.CurrentEpisode.BodyText ?? string.Empty);
    }

    public static string BuildIllustrationProposalPrompt(
        NovelProject novel,
        NovelEpisode episode,
        IReadOnlyList<ReferenceAsset> availableAssets,
        bool includeComfyUiPrompt = false)
    {
        var loc = LocalizationService.Instance;
        var bibleContext = StoryBibleService.BuildPromptContext(novel, includeResolvedForeshadowing: false);
        var artStyle = !string.IsNullOrWhiteSpace(novel.Bible.ArtStyleHint)
            ? novel.Bible.ArtStyleHint.Trim()
            : loc.GetPrompt("Common.DefaultArtStyle");

        string assetsBlock;
        if (availableAssets.Count > 0)
        {
            var sb = new StringBuilder();
            foreach (var asset in availableAssets)
            {
                sb.AppendLine($"- {asset.Name} ({asset.CategoryDisplayName}): {asset.PromptHint} {asset.Description}".Trim());
            }
            assetsBlock = sb.ToString().TrimEnd();
        }
        else
        {
            assetsBlock = loc.GetPrompt("IllustrationProposal.NoAssets");
        }

        var basePrompt = loc.FormatPrompt(
            "IllustrationProposal.Prompt",
            bibleContext,
            artStyle,
            assetsBlock,
            episode.EpisodeLabel,
            episode.DisplayTitle,
            episode.BodyText);

        if (includeComfyUiPrompt)
        {
            basePrompt += "\n\n" + loc.GetPrompt("IllustrationProposal.ComfyUiAddon");
        }

        return basePrompt;
    }

    public static string BuildComfyUiPromptConversionPrompt(
        NovelProject novel,
        NovelEpisode episode,
        IllustrationSlot slot)
    {
        var loc = LocalizationService.Instance;
        var bibleContext = StoryBibleService.BuildPromptContext(novel, includeResolvedForeshadowing: false);
        var artStyle = !string.IsNullOrWhiteSpace(novel.Bible.ArtStyleHint)
            ? novel.Bible.ArtStyleHint.Trim()
            : loc.GetPrompt("Common.DefaultArtStyle");

        var bodyExcerpt = episode.BodyText ?? string.Empty;
        if (bodyExcerpt.Length > 2400)
        {
            bodyExcerpt = bodyExcerpt[..2400];
        }

        return loc.FormatPrompt(
            "Illustration.ComfyUiPromptConvert",
            bibleContext,
            artStyle,
            slot.Title ?? string.Empty,
            slot.PlacementDescription ?? string.Empty,
            slot.Purpose ?? string.Empty,
            slot.Prompt ?? string.Empty,
            slot.Caption ?? string.Empty,
            bodyExcerpt);
    }

    public static string ParseComfyUiPromptResult(string raw)
    {
        var json = ExtractJsonBlock(raw);
        if (!string.IsNullOrWhiteSpace(json))
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    foreach (var key in new[] { "comfyUiPrompt", "comfyui_prompt", "prompt" })
                    {
                        if (doc.RootElement.TryGetProperty(key, out var prop) && prop.ValueKind == JsonValueKind.String)
                        {
                            var val = prop.GetString()?.Trim();
                            if (!string.IsNullOrWhiteSpace(val))
                            {
                                return val;
                            }
                        }
                    }
                }
            }
            catch
            {
                // Fall back to cleaned raw text if non-JSON
            }
        }

        var fallback = (raw ?? string.Empty).Trim().Trim('`', '"', '\'').Trim();
        if (string.IsNullOrWhiteSpace(fallback))
        {
            throw new InvalidOperationException(LocalizationService.Instance.Get("ComfyUi.Error.PromptGenerateEmpty"));
        }

        return fallback;
    }

    public static EpisodeDraftResult ParseDraftResult(string raw, string fallbackTitle, int episodeNumber, bool strictJson = false)
    {
        var json = ExtractJsonBlock(raw);
        if (!string.IsNullOrWhiteSpace(json))
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<EpisodeDraftResult>(json, JsonOptions);
                if (parsed is not null && !string.IsNullOrWhiteSpace(parsed.BodyText))
                {
                    if (string.IsNullOrWhiteSpace(parsed.Title))
                        parsed.Title = string.IsNullOrWhiteSpace(fallbackTitle) ? LocalizationService.Instance.Format("Common.EpisodeNumberLabel", episodeNumber) : fallbackTitle;
                    parsed.NewSettingCandidates ??= [];
                    parsed.RawResponse = raw;
                    return parsed;
                }
            }
            catch
            {
                if (strictJson || LooksLikeStructuredPayload(raw))
                {
                    throw new InvalidOperationException(LocalizationService.Instance.Get("Service.AiInvalidStructuredResponse"));
                }
            }
        }

        if (strictJson || LooksLikeStructuredPayload(raw))
        {
            throw new InvalidOperationException(LocalizationService.Instance.Get("Service.AiInvalidStructuredResponse"));
        }

        return new EpisodeDraftResult
        {
            Title = string.IsNullOrWhiteSpace(fallbackTitle) ? LocalizationService.Instance.Format("Common.EpisodeNumberLabel", episodeNumber) : fallbackTitle,
            BodyText = raw.Trim(),
            RawResponse = raw
        };
    }

    public static EpisodeContinueResult ParseContinueResult(string raw, bool strictJson = false)
    {
        var json = ExtractJsonBlock(raw);
        if (!string.IsNullOrWhiteSpace(json))
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<EpisodeContinueResult>(json, JsonOptions);
                if (parsed is not null && !string.IsNullOrWhiteSpace(parsed.ContinuationText))
                {
                    return parsed;
                }
            }
            catch
            {
                if (strictJson || LooksLikeStructuredPayload(raw))
                {
                    throw new InvalidOperationException(LocalizationService.Instance.Get("Service.AiInvalidStructuredResponse"));
                }
            }
        }

        if (strictJson || LooksLikeStructuredPayload(raw))
        {
            throw new InvalidOperationException(LocalizationService.Instance.Get("Service.AiInvalidStructuredResponse"));
        }

        return new EpisodeContinueResult
        {
            ContinuationText = raw.Trim(),
            Notes = string.Empty
        };
    }

    public static EpisodeRevisionResult ParseRevisionResult(string raw, bool isPartial, string fallbackTitle, bool strictJson = false)
    {
        var json = ExtractJsonBlock(raw);
        if (!string.IsNullOrWhiteSpace(json))
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<EpisodeRevisionResult>(json, JsonOptions);
                if (parsed is not null && !string.IsNullOrWhiteSpace(parsed.RevisedText))
                {
                    if (string.IsNullOrWhiteSpace(parsed.Title))
                        parsed.Title = fallbackTitle;
                    parsed.IsPartialReplacement = isPartial;
                    return parsed;
                }
            }
            catch
            {
                if (strictJson || LooksLikeStructuredPayload(raw))
                {
                    throw new InvalidOperationException(LocalizationService.Instance.Get("Service.AiInvalidStructuredResponse"));
                }
            }
        }

        if (strictJson || LooksLikeStructuredPayload(raw))
        {
            throw new InvalidOperationException(LocalizationService.Instance.Get("Service.AiInvalidStructuredResponse"));
        }

        return new EpisodeRevisionResult
        {
            Title = fallbackTitle,
            RevisedText = raw.Trim(),
            IsPartialReplacement = isPartial,
            ChangeNotes = string.Empty
        };
    }

    public static ConsultationResult ParseConsultationResult(string raw, bool strictJson = false)
    {
        var json = ExtractJsonBlock(raw);
        if (!string.IsNullOrWhiteSpace(json))
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<ConsultationResult>(json, JsonOptions);
                if (parsed is not null && !string.IsNullOrWhiteSpace(parsed.Reply))
                {
                    return parsed;
                }
            }
            catch
            {
                if (strictJson || LooksLikeStructuredPayload(raw))
                {
                    throw new InvalidOperationException(LocalizationService.Instance.Get("Service.AiInvalidStructuredResponse"));
                }
            }
        }

        if (strictJson || LooksLikeStructuredPayload(raw))
        {
            throw new InvalidOperationException(LocalizationService.Instance.Get("Service.AiInvalidStructuredResponse"));
        }

        return new ConsultationResult
        {
            Reply = raw.Trim(),
            SuggestedOutlineSnippet = string.Empty
        };
    }

    public static EpisodeAnalysisResult ParseAnalysisResult(string raw, string sourceEpisodeTitle, bool strictJson = false)
    {
        var json = ExtractJsonBlock(raw);
        if (!string.IsNullOrWhiteSpace(json))
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<EpisodeAnalysisResult>(json, JsonOptions);
                if (parsed is not null)
                {
                    parsed.Candidates ??= [];
                    foreach (var c in parsed.Candidates)
                    {
                        c.SourceEpisodeTitle = sourceEpisodeTitle;
                    }
                    return parsed;
                }
            }
            catch
            {
                if (strictJson || LooksLikeStructuredPayload(raw))
                {
                    throw new InvalidOperationException(LocalizationService.Instance.Get("Service.AiInvalidStructuredResponse"));
                }
            }
        }

        if (strictJson || LooksLikeStructuredPayload(raw))
        {
            throw new InvalidOperationException(LocalizationService.Instance.Get("Service.AiInvalidStructuredResponse"));
        }

        return new EpisodeAnalysisResult
        {
            Summary = Truncate(raw.Trim(), 300),
            KeyEventsAndChanges = string.Empty,
            Candidates = []
        };
    }

    public static ConsistencyCheckResult ParseConsistencyResult(string raw, bool strictJson = false)
    {
        var json = ExtractJsonBlock(raw);
        if (!string.IsNullOrWhiteSpace(json))
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<ConsistencyCheckResult>(json, JsonOptions);
                if (parsed is not null)
                {
                    parsed.Issues ??= [];
                    return parsed;
                }
            }
            catch
            {
                if (strictJson || LooksLikeStructuredPayload(raw))
                {
                    throw new InvalidOperationException(LocalizationService.Instance.Get("Service.AiInvalidStructuredResponse"));
                }
            }
        }

        if (strictJson || LooksLikeStructuredPayload(raw))
        {
            throw new InvalidOperationException(LocalizationService.Instance.Get("Service.AiInvalidStructuredResponse"));
        }

        return new ConsistencyCheckResult
        {
            Summary = raw.Trim(),
            Issues = []
        };
    }

    public static RedundancyCheckResult ParseRedundancyCheckResult(
        string raw,
        string checkedBodySnapshot,
        bool strictJson = false)
    {
        var json = ExtractJsonBlock(raw);
        if (!string.IsNullOrWhiteSpace(json))
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    var root = doc.RootElement;
                    var summary = TryGetStringProperty(root, "summary") ?? string.Empty;
                    var suggestions = new List<RedundancySuggestion>();
                    var hasSuggestionsProp = TryGetPropertyIgnoreCase(root, "suggestions", out var suggestionsEl);

                    if (hasSuggestionsProp && suggestionsEl.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var item in suggestionsEl.EnumerateArray())
                        {
                            if (item.ValueKind != JsonValueKind.Object) continue;
                            var beforeText = TryGetStringProperty(item, "beforeText") ?? string.Empty;
                            var afterText = TryGetStringProperty(item, "afterText") ?? string.Empty;
                            var reason = (TryGetStringProperty(item, "reason") ?? string.Empty).Trim();
                            var referenceNote = (TryGetStringProperty(item, "referenceNote") ?? string.Empty).Trim();
                            var catRaw = TryGetStringProperty(item, "category");

                            if (string.IsNullOrWhiteSpace(beforeText)) continue;
                            if (string.Equals(beforeText, afterText, StringComparison.Ordinal)) continue;

                            // Enforce that every suggestion strictly targets an existing span in the current episode body
                            if (!string.IsNullOrEmpty(checkedBodySnapshot) &&
                                !RedundancyCheckApplier.TryLocateSpan(checkedBodySnapshot, beforeText, out _, out _))
                            {
                                continue;
                            }

                            suggestions.Add(new RedundancySuggestion
                            {
                                Category = ParseRedundancyCategory(catRaw),
                                BeforeText = beforeText,
                                AfterText = afterText,
                                Reason = reason,
                                ReferenceNote = referenceNote
                            });
                        }

                        return new RedundancyCheckResult
                        {
                            Summary = summary.Trim(),
                            Suggestions = suggestions,
                            CheckedBodySnapshot = checkedBodySnapshot
                        };
                    }
                }
            }
            catch
            {
                if (strictJson || LooksLikeStructuredPayload(raw))
                {
                    throw new InvalidOperationException(LocalizationService.Instance.Get("Service.AiInvalidStructuredResponse"));
                }
            }
        }

        if (strictJson || LooksLikeStructuredPayload(raw))
        {
            throw new InvalidOperationException(LocalizationService.Instance.Get("Service.AiInvalidStructuredResponse"));
        }

        return new RedundancyCheckResult
        {
            Summary = raw.Trim(),
            Suggestions = [],
            CheckedBodySnapshot = checkedBodySnapshot
        };
    }

    public static RedundancyCategory ParseRedundancyCategory(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return RedundancyCategory.Other;
        var trimmed = raw.Trim();
        if (Enum.TryParse<RedundancyCategory>(trimmed, ignoreCase: true, out var exact))
        {
            return exact;
        }

        var lower = trimmed.ToLowerInvariant();
        if (lower.Contains("foreign") || lower.Contains("cyrillic") || lower.Contains("異言語") || lower.Contains("混入") || lower.Contains("不自然な文字")) return RedundancyCategory.ForeignCharacter;
        if (lower.Contains("garbled") || lower.Contains("mojibake") || lower.Contains("corrupt") || lower.Contains("replacement") || lower.Contains("文字化け") || lower.Contains("不正な文字") || lower.Contains("置換文字")) return RedundancyCategory.GarbledText;
        if (lower.Contains("typo") || lower.Contains("spelling") || lower.Contains("誤字") || lower.Contains("脱字")) return RedundancyCategory.Typo;
        if (lower.Contains("grammar") || lower.Contains("syntax") || lower.Contains("文法")) return RedundancyCategory.Grammar;
        if (lower.Contains("unnatural") || lower.Contains("awkward") || lower.Contains("nonsense") || lower.Contains("意味が通じ") || lower.Contains("不自然")) return RedundancyCategory.UnnaturalExpression;
        if (lower.Contains("appearance") || lower.Contains("容姿") || lower.Contains("外見")) return RedundancyCategory.Appearance;
        if (lower.Contains("scenery") || lower.Contains("情景") || lower.Contains("風景") || lower.Contains("描写")) return RedundancyCategory.Scenery;
        if (lower.Contains("psych") || lower.Contains("心理") || lower.Contains("内面") || lower.Contains("感情")) return RedundancyCategory.Psychology;
        if (lower.Contains("expos") || lower.Contains("設定") || lower.Contains("説明")) return RedundancyCategory.Exposition;
        if (lower.Contains("meaning") || lower.Contains("plot") || lower.Contains("意味") || lower.Contains("展開")) return RedundancyCategory.MeaningOrPlot;
        if (lower.Contains("modifier") || lower.Contains("excessive") || lower.Contains("修飾") || lower.Contains("冗長")) return RedundancyCategory.ExcessiveModifier;
        return RedundancyCategory.Other;
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.TryGetProperty(name, out value)) return true;
        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }
        value = default;
        return false;
    }

    private static string? TryGetStringProperty(JsonElement obj, string name)
    {
        return TryGetPropertyIgnoreCase(obj, name, out var el) && el.ValueKind == JsonValueKind.String
            ? el.GetString()
            : null;
    }

    private static bool LooksLikeStructuredPayload(string raw)
    {
        var trimmed = (raw ?? string.Empty).TrimStart();
        return trimmed.StartsWith('{') ||
               trimmed.StartsWith('[') ||
               trimmed.StartsWith("```", StringComparison.Ordinal);
    }

    public static IllustrationProposalResult ParseIllustrationProposalResult(string raw)
    {
        var json = ExtractJsonBlock(raw);
        if (!string.IsNullOrWhiteSpace(json))
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<IllustrationProposalResult>(json, JsonOptions);
                if (parsed?.Proposals is not null && parsed.Proposals.Count > 0)
                {
                    parsed.RawResponse = raw;
                    return parsed;
                }

                var list = JsonSerializer.Deserialize<List<IllustrationProposalItem>>(json, JsonOptions);
                if (list is not null && list.Count > 0)
                {
                    return new IllustrationProposalResult
                    {
                        Proposals = list,
                        RawResponse = raw
                    };
                }
            }
            catch
            {
                // Fall through
            }
        }

        throw new InvalidOperationException(LocalizationService.Instance.Get("Service.AiNoJson"));
    }

    public static string BuildBatchOutlineProposalPrompt(BatchOutlineProposalRequest request)
    {
        var loc = LocalizationService.Instance;
        var writtenEpisodes = NovelStructureOrder.OrderEpisodes(request.Novel, request.ExistingEpisodes)
            .Where(e => !string.IsNullOrWhiteSpace(e.BodyText) || !string.IsNullOrWhiteSpace(e.Summary))
            .ToList();
        var bibleContext = StoryBibleService.BuildPromptContext(request.Novel, writtenEpisodes, includeResolvedForeshadowing: false);

        var chapterInstruction = request.TargetChapterMode switch
        {
            BatchTargetChapterMode.ExistingChapter when request.TargetChapter is not null =>
                loc.FormatPrompt("Batch.Outline.ChapterModeExisting", request.TargetChapter.DisplayTitle),
            BatchTargetChapterMode.NewChapter =>
                loc.FormatPrompt("Batch.Outline.ChapterModeNew",
                    string.IsNullOrWhiteSpace(request.NewChapterTitleHint)
                        ? loc.GetPrompt("Common.Unspecified")
                        : request.NewChapterTitleHint.Trim()),
            BatchTargetChapterMode.Uncategorized =>
                loc.GetPrompt("Batch.Outline.ChapterModeUncategorized"),
            _ =>
                loc.GetPrompt("Batch.Outline.ChapterModeAutoMulti")
        };

        return loc.FormatPrompt(
            "Batch.Outline.Prompt",
            request.EpisodeCountToAdd,
            request.DefaultTargetWordCount,
            chapterInstruction,
            bibleContext,
            request.OverallConceptAndEnding.Trim());
    }

    public static string BuildBatchSingleReproposalPrompt(BatchSingleEpisodeReproposalRequest request)
    {
        var loc = LocalizationService.Instance;
        var bibleContext = StoryBibleService.BuildPromptContext(request.Novel, request.ExistingWrittenEpisodes, includeResolvedForeshadowing: false);
        var planLines = new StringBuilder();
        for (var i = 0; i < request.AllPlanItems.Count; i++)
        {
            var item = request.AllPlanItems[i];
            var marker = i == request.TargetItemIndex ? "[TARGET]" : $"[{i + 1}]";
            var ch = string.IsNullOrWhiteSpace(item.ProposedChapterTitle) ? "-" : item.ProposedChapterTitle;
            planLines.AppendLine($"{marker} ({ch}) #{item.DisplayEpisodeNumber} \"{item.Title}\" (~{item.TargetWordCount}):");
            planLines.AppendLine(string.IsNullOrWhiteSpace(item.OutlineMemo) ? loc.GetPrompt("Common.Unset") : item.OutlineMemo.Trim());
            planLines.AppendLine();
        }

        var targetItem = request.AllPlanItems[request.TargetItemIndex];
        return loc.FormatPrompt(
            "Batch.Repropose.Prompt",
            targetItem.DisplayEpisodeNumber,
            targetItem.TargetWordCount,
            bibleContext,
            request.OverallConceptAndEnding.Trim(),
            planLines.ToString().TrimEnd());
    }

    public static BatchOutlineProposalResult ParseBatchOutlineProposalResult(string raw, int expectedCount, int fallbackWordCount)
    {
        var json = ExtractJsonBlock(raw);
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new InvalidOperationException(LocalizationService.Instance.Get("Service.AiInvalidStructuredResponse"));
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidOperationException(LocalizationService.Instance.Get("Service.AiInvalidStructuredResponse"));
            }

            var summary = TryGetStringProperty(root, "summary")?.Trim() ?? string.Empty;
            if (!TryGetPropertyIgnoreCase(root, "episodes", out var epsEl) || epsEl.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidOperationException(LocalizationService.Instance.Get("Service.AiInvalidStructuredResponse"));
            }

            var episodes = new List<BatchOutlineProposalEpisode>();
            foreach (var item in epsEl.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    throw new InvalidOperationException(LocalizationService.Instance.Get("Service.AiInvalidStructuredResponse"));
                }

                var chapterTitle = TryGetStringProperty(item, "chapterTitle")?.Trim() ?? string.Empty;
                var title = TryGetStringProperty(item, "title")?.Trim() ?? string.Empty;
                var outline = TryGetStringProperty(item, "outlineMemo")?.Trim() ?? string.Empty;
                var wordCount = fallbackWordCount;
                if (TryGetPropertyIgnoreCase(item, "targetWordCount", out var wcEl) &&
                    wcEl.ValueKind == JsonValueKind.Number &&
                    wcEl.TryGetInt32(out var parsedWc) &&
                    parsedWc >= 300 && parsedWc <= 30000)
                {
                    wordCount = parsedWc;
                }

                if (string.IsNullOrWhiteSpace(outline))
                {
                    throw new InvalidOperationException(LocalizationService.Instance.Get("Batch.Error.OutlineEmptyItem"));
                }

                episodes.Add(new BatchOutlineProposalEpisode
                {
                    ChapterTitle = chapterTitle,
                    Title = title,
                    OutlineMemo = outline,
                    TargetWordCount = wordCount
                });
            }

            if (episodes.Count == 0)
            {
                throw new InvalidOperationException(LocalizationService.Instance.Get("Batch.Error.OutlineEmptyList"));
            }

            if (expectedCount > 0 && episodes.Count != expectedCount)
            {
                throw new InvalidOperationException(
                    LocalizationService.Instance.Format("Batch.Error.OutlineCountMismatch", expectedCount, episodes.Count));
            }

            return new BatchOutlineProposalResult
            {
                Summary = summary,
                Episodes = episodes,
                RawResponse = raw
            };
        }
        catch (InvalidOperationException)
        {
            throw;
        }
        catch
        {
            throw new InvalidOperationException(LocalizationService.Instance.Get("Service.AiInvalidStructuredResponse"));
        }
    }

    public static BatchSingleEpisodeReproposalResult ParseBatchSingleReproposalResult(string raw, int fallbackWordCount)
    {
        var json = ExtractJsonBlock(raw);
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new InvalidOperationException(LocalizationService.Instance.Get("Service.AiInvalidStructuredResponse"));
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidOperationException(LocalizationService.Instance.Get("Service.AiInvalidStructuredResponse"));
            }

            var title = TryGetStringProperty(root, "title")?.Trim() ?? string.Empty;
            var outline = TryGetStringProperty(root, "outlineMemo")?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(outline))
            {
                throw new InvalidOperationException(LocalizationService.Instance.Get("Batch.Error.OutlineEmptyItem"));
            }

            var wordCount = fallbackWordCount;
            if (TryGetPropertyIgnoreCase(root, "targetWordCount", out var wcEl) &&
                wcEl.ValueKind == JsonValueKind.Number &&
                wcEl.TryGetInt32(out var parsedWc) &&
                parsedWc >= 300 && parsedWc <= 30000)
            {
                wordCount = parsedWc;
            }

            return new BatchSingleEpisodeReproposalResult
            {
                Title = title,
                OutlineMemo = outline,
                TargetWordCount = wordCount
            };
        }
        catch (InvalidOperationException)
        {
            throw;
        }
        catch
        {
            throw new InvalidOperationException(LocalizationService.Instance.Get("Service.AiInvalidStructuredResponse"));
        }
    }

    public static string BuildConceptConsultationPrompt(ConceptConsultationRequest request)
    {
        var loc = LocalizationService.Instance;
        var focusLabel = loc.GetPrompt($"Prompt.ConsultMode.Focus.{request.FocusArea}");
        return loc.FormatPrompt(
            "Prompt.ConsultMode.Chat",
            focusLabel,
            request.AssembledContext,
            request.UserMessage.Trim());
    }

    public static string BuildConceptExtractionPrompt(ConceptExtractionRequest request)
    {
        var loc = LocalizationService.Instance;
        var extra = string.IsNullOrWhiteSpace(request.AdditionalInstruction)
            ? loc.GetPrompt("Common.Unspecified")
            : request.AdditionalInstruction.Trim();
        return loc.FormatPrompt(
            "Prompt.ConsultMode.Extract",
            request.AssembledContext,
            extra);
    }

    public static string BuildConsultationDigestPrompt(ConsultationDigestRequest request)
    {
        var loc = LocalizationService.Instance;
        var prevDigest = request.ExistingDigest is not null && request.ExistingDigest.HasContent
            ? $"{request.ExistingDigest.SummaryText}\nDecisions: {string.Join("; ", request.ExistingDigest.KeyDecisions)}\nOpen: {string.Join("; ", request.ExistingDigest.OpenQuestions)}"
            : loc.GetPrompt("Common.Unset");

        var sb = new StringBuilder();
        foreach (var turn in request.TurnsToCompact)
        {
            var role = turn.IsAssistant ? "AI" : "User";
            sb.AppendLine($"[{role}] {turn.Content.Trim()}");
        }

        return loc.FormatPrompt(
            "Prompt.ConsultMode.Digest",
            prevDigest,
            sb.ToString().Trim());
    }

    public static ConceptConsultationResult ParseConceptConsultationResult(string raw, bool strictJson = false)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            throw new InvalidOperationException(LocalizationService.Instance.Get("Service.AiInvalidStructuredResponse"));
        }

        var json = ExtractJsonBlock(raw);
        if (!string.IsNullOrWhiteSpace(json))
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Object)
                {
                    var reply = TryGetStringProperty(root, "reply")?.Trim() ?? string.Empty;
                    var followUps = ParseStringArrayProperty(root, "followUpQuestions");
                    var (proposals, skippedCount) = ParseConceptProposalsArray(root, "proposals");

                    if (!string.IsNullOrWhiteSpace(reply) || proposals.Count > 0)
                    {
                        return new ConceptConsultationResult
                        {
                            Reply = string.IsNullOrWhiteSpace(reply)
                                ? LocalizationService.Instance.Get("Consult.Reply.ProposalsOnlyFallback")
                                : reply,
                            FollowUpQuestions = followUps,
                            Proposals = proposals,
                            ParseWarning = skippedCount > 0
                                ? LocalizationService.Instance.Format("Consult.Warning.PartialProposalsSkipped", skippedCount)
                                : null
                        };
                    }
                }
            }
            catch
            {
                // Fall through to plain-text salvage check
            }
        }

        if (LooksLikeStructuredPayload(raw))
        {
            throw new InvalidOperationException(LocalizationService.Instance.Get("Service.AiInvalidStructuredResponse"));
        }

        if (strictJson)
        {
            // Salvage plain-text conversational reply on Ollama rather than dropping the answer, but warn the user.
            return new ConceptConsultationResult
            {
                Reply = raw.Trim(),
                FollowUpQuestions = [],
                Proposals = [],
                ParseWarning = LocalizationService.Instance.Get("Consult.Warning.PlainTextFallback")
            };
        }

        return new ConceptConsultationResult
        {
            Reply = raw.Trim(),
            FollowUpQuestions = [],
            Proposals = []
        };
    }

    public static ConceptExtractionResult ParseConceptExtractionResult(string raw)
    {
        var json = ExtractJsonBlock(raw);
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new InvalidOperationException(LocalizationService.Instance.Get("Service.AiInvalidStructuredResponse"));
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidOperationException(LocalizationService.Instance.Get("Service.AiInvalidStructuredResponse"));
            }

            var summary = TryGetStringProperty(root, "summary")?.Trim() ?? string.Empty;
            var (proposals, skippedCount) = ParseConceptProposalsArray(root, "proposals");
            return new ConceptExtractionResult
            {
                Summary = summary,
                Proposals = proposals,
                ParseWarning = skippedCount > 0
                    ? LocalizationService.Instance.Format("Consult.Warning.PartialProposalsSkipped", skippedCount)
                    : null
            };
        }
        catch (InvalidOperationException)
        {
            throw;
        }
        catch
        {
            throw new InvalidOperationException(LocalizationService.Instance.Get("Service.AiInvalidStructuredResponse"));
        }
    }

    public static ConsultationDigestResult ParseConsultationDigestResult(string raw)
    {
        var json = ExtractJsonBlock(raw);
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new InvalidOperationException(LocalizationService.Instance.Get("Service.AiInvalidStructuredResponse"));
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidOperationException(LocalizationService.Instance.Get("Service.AiInvalidStructuredResponse"));
            }

            var summaryText = TryGetStringProperty(root, "summaryText")?.Trim() ?? string.Empty;
            var decisions = ParseStringArrayProperty(root, "keyDecisions");
            var openQuestions = ParseStringArrayProperty(root, "openQuestions");

            if (string.IsNullOrWhiteSpace(summaryText) && decisions.Count == 0 && openQuestions.Count == 0)
            {
                throw new InvalidOperationException(LocalizationService.Instance.Get("Service.AiInvalidStructuredResponse"));
            }

            return new ConsultationDigestResult
            {
                SummaryText = summaryText,
                KeyDecisions = decisions,
                OpenQuestions = openQuestions
            };
        }
        catch (InvalidOperationException)
        {
            throw;
        }
        catch
        {
            throw new InvalidOperationException(LocalizationService.Instance.Get("Service.AiInvalidStructuredResponse"));
        }
    }

    private static List<string> ParseStringArrayProperty(JsonElement obj, string propName)
    {
        var result = new List<string>();
        if (!TryGetPropertyIgnoreCase(obj, propName, out var arr) || arr.ValueKind != JsonValueKind.Array)
        {
            return result;
        }

        foreach (var item in arr.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                var s = item.GetString()?.Trim();
                if (!string.IsNullOrWhiteSpace(s))
                {
                    result.Add(s);
                }
            }
        }
        return result;
    }

    private static (List<ConceptUpdateProposal> Proposals, int SkippedCount) ParseConceptProposalsArray(JsonElement obj, string propName)
    {
        var list = new List<ConceptUpdateProposal>();
        var skipped = 0;

        if (!TryGetPropertyIgnoreCase(obj, propName, out var arr) || arr.ValueKind != JsonValueKind.Array)
        {
            return (list, skipped);
        }

        foreach (var item in arr.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                skipped++;
                continue;
            }

            try
            {
                var sectionStr = TryGetStringProperty(item, "section");
                if (string.IsNullOrWhiteSpace(sectionStr) || !Enum.TryParse<ConceptSectionKind>(sectionStr.Trim(), ignoreCase: true, out var section))
                {
                    skipped++;
                    continue;
                }

                var opStr = TryGetStringProperty(item, "operation");
                var op = NovelConceptDocument.IsScalarSection(section)
                    ? ConceptProposalOperation.SetField
                    : ConceptProposalOperation.AddItem;
                if (!string.IsNullOrWhiteSpace(opStr) && Enum.TryParse<ConceptProposalOperation>(opStr.Trim(), ignoreCase: true, out var parsedOp))
                {
                    op = parsedOp;
                }

                var rawTargetId = TryGetStringProperty(item, "targetItemId")?.Trim();
                var rawTargetName = TryGetStringProperty(item, "targetName")?.Trim() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(rawTargetId) && LooksLikeConceptCardId(rawTargetName))
                {
                    rawTargetId = rawTargetName;
                    rawTargetName = string.Empty;
                }

                var proposal = new ConceptUpdateProposal
                {
                    Section = section,
                    Operation = op,
                    TargetItemId = rawTargetId,
                    TargetDisplayName = rawTargetName,
                    Reason = TryGetStringProperty(item, "reason")?.Trim() ?? string.Empty,
                    Payload = new ConceptProposalPayload()
                };

                if (NovelConceptDocument.IsScalarSection(section))
                {
                    proposal.Payload.FieldValue = TryGetStringProperty(item, "fieldValue")?.Trim() ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(proposal.Payload.FieldValue))
                    {
                        skipped++;
                        continue;
                    }
                }
                else if (op != ConceptProposalOperation.RemoveItem)
                {
                    if (!TryParseCardPayload(item, section, proposal))
                    {
                        skipped++;
                        continue;
                    }
                }

                list.Add(proposal);
            }
            catch
            {
                skipped++;
            }
        }

        return (list, skipped);
    }

    private static bool TryParseCardPayload(JsonElement item, ConceptSectionKind section, ConceptUpdateProposal proposal)
    {
        switch (section)
        {
            case ConceptSectionKind.Character:
            {
                if (TryGetPropertyIgnoreCase(item, "character", out var el) && el.ValueKind == JsonValueKind.Object)
                {
                    var name = TryGetStringProperty(el, "name")?.Trim() ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(name) && !LooksLikeConceptCardId(proposal.TargetDisplayName))
                    {
                        name = proposal.TargetDisplayName;
                    }
                    var card = new ConceptCharacterCard
                    {
                        Name = name,
                        Reading = TryGetStringProperty(el, "reading")?.Trim() ?? string.Empty,
                        Role = TryGetStringProperty(el, "role")?.Trim() ?? string.Empty,
                        Appearance = TryGetStringProperty(el, "appearance")?.Trim() ?? string.Empty,
                        Personality = TryGetStringProperty(el, "personality")?.Trim() ?? string.Empty,
                        SpeechStyle = TryGetStringProperty(el, "speechStyle")?.Trim() ?? string.Empty,
                        Abilities = TryGetStringProperty(el, "abilities")?.Trim() ?? string.Empty,
                        Notes = TryGetStringProperty(el, "notes")?.Trim() ?? string.Empty
                    };
                    if (HasAnyCharacterContent(card, proposal.TargetItemId))
                    {
                        proposal.Payload.Character = card;
                        return true;
                    }
                }

                // Safe fallback when a local LLM puts character update text in fieldValue or misplaced description
                var fallbackText = TryExtractFallbackCardText(item);
                if (!string.IsNullOrWhiteSpace(fallbackText) &&
                    (!string.IsNullOrWhiteSpace(proposal.TargetItemId) || !string.IsNullOrWhiteSpace(proposal.TargetDisplayName)))
                {
                    proposal.Payload.Character = ParseCharacterCardFromFallbackText(
                        LooksLikeConceptCardId(proposal.TargetDisplayName) ? string.Empty : proposal.TargetDisplayName,
                        fallbackText);
                    return true;
                }
                return false;
            }
            case ConceptSectionKind.Relationship:
            {
                if (!TryGetPropertyIgnoreCase(item, "relationship", out var el) || el.ValueKind != JsonValueKind.Object)
                    return false;
                var from = TryGetStringProperty(el, "fromCharacterName")?.Trim() ?? string.Empty;
                var to = TryGetStringProperty(el, "toCharacterName")?.Trim() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(from) && string.IsNullOrWhiteSpace(to)) return false;
                proposal.Payload.Relationship = new ConceptRelationshipCard
                {
                    FromCharacterName = from,
                    ToCharacterName = to,
                    RelationType = TryGetStringProperty(el, "relationType")?.Trim() ?? string.Empty,
                    Description = TryGetStringProperty(el, "description")?.Trim() ?? string.Empty
                };
                return true;
            }
            case ConceptSectionKind.Lore:
            {
                if (TryGetPropertyIgnoreCase(item, "lore", out var el) && el.ValueKind == JsonValueKind.Object)
                {
                    var name = TryGetStringProperty(el, "name")?.Trim() ?? proposal.TargetDisplayName;
                    if (string.IsNullOrWhiteSpace(name) && string.IsNullOrWhiteSpace(proposal.TargetItemId)) return false;
                    var catStr = TryGetStringProperty(el, "category");
                    var cat = !string.IsNullOrWhiteSpace(catStr) && Enum.TryParse<LoreCategory>(catStr.Trim(), ignoreCase: true, out var parsedCat)
                        ? parsedCat
                        : LoreCategory.Other;
                    proposal.Payload.Lore = new ConceptLoreCard
                    {
                        Name = LooksLikeConceptCardId(name) ? string.Empty : name,
                        Category = cat,
                        Summary = TryGetStringProperty(el, "summary")?.Trim() ?? string.Empty,
                        Details = TryGetStringProperty(el, "details")?.Trim() ?? string.Empty
                    };
                    return true;
                }

                var fallbackText = TryExtractFallbackCardText(item);
                if (!string.IsNullOrWhiteSpace(fallbackText) &&
                    (!string.IsNullOrWhiteSpace(proposal.TargetItemId) || !string.IsNullOrWhiteSpace(proposal.TargetDisplayName)))
                {
                    proposal.Payload.Lore = new ConceptLoreCard
                    {
                        Name = LooksLikeConceptCardId(proposal.TargetDisplayName) ? string.Empty : proposal.TargetDisplayName,
                        Category = LoreCategory.Other,
                        Summary = fallbackText
                    };
                    return true;
                }
                return false;
            }
            case ConceptSectionKind.Foreshadowing:
            {
                if (TryGetPropertyIgnoreCase(item, "foreshadowing", out var el) && el.ValueKind == JsonValueKind.Object)
                {
                    var title = TryGetStringProperty(el, "title")?.Trim() ?? proposal.TargetDisplayName;
                    if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(proposal.TargetItemId)) return false;
                    proposal.Payload.Foreshadowing = new ConceptForeshadowingCard
                    {
                        Title = LooksLikeConceptCardId(title) ? string.Empty : title,
                        Description = TryGetStringProperty(el, "description")?.Trim() ?? string.Empty,
                        PlannedPlantPoint = TryGetStringProperty(el, "plannedPlantPoint")?.Trim() ?? string.Empty,
                        PlannedPayoffPoint = TryGetStringProperty(el, "plannedPayoffPoint")?.Trim() ?? string.Empty
                    };
                    return true;
                }

                var fallbackText = TryExtractFallbackCardText(item);
                if (!string.IsNullOrWhiteSpace(fallbackText) &&
                    (!string.IsNullOrWhiteSpace(proposal.TargetItemId) || !string.IsNullOrWhiteSpace(proposal.TargetDisplayName)))
                {
                    proposal.Payload.Foreshadowing = new ConceptForeshadowingCard
                    {
                        Title = LooksLikeConceptCardId(proposal.TargetDisplayName) ? string.Empty : proposal.TargetDisplayName,
                        Description = fallbackText
                    };
                    return true;
                }
                return false;
            }
            case ConceptSectionKind.ChapterPlan:
            {
                if (TryGetPropertyIgnoreCase(item, "chapterPlan", out var el) && el.ValueKind == JsonValueKind.Object)
                {
                    var title = TryGetStringProperty(el, "title")?.Trim() ?? proposal.TargetDisplayName;
                    var summary = TryGetStringProperty(el, "summary")?.Trim() ?? string.Empty;
                    var episodes = new List<ConceptEpisodeOutline>();
                    if (TryGetPropertyIgnoreCase(el, "episodes", out var epsEl) && epsEl.ValueKind == JsonValueKind.Array)
                    {
                        var idx = 0;
                        foreach (var epEl in epsEl.EnumerateArray())
                        {
                            if (epEl.ValueKind != JsonValueKind.Object) continue;
                            var epTitle = TryGetStringProperty(epEl, "title")?.Trim() ?? string.Empty;
                            var epOutline = TryGetStringProperty(epEl, "outlineMemo")?.Trim() ?? string.Empty;
                            if (string.IsNullOrWhiteSpace(epTitle) && string.IsNullOrWhiteSpace(epOutline)) continue;
                            var wc = 3000;
                            if (TryGetPropertyIgnoreCase(epEl, "targetWordCount", out var wcEl) &&
                                wcEl.ValueKind == JsonValueKind.Number &&
                                wcEl.TryGetInt32(out var parsedWc) &&
                                parsedWc >= 300 && parsedWc <= 30000)
                            {
                                wc = parsedWc;
                            }
                            episodes.Add(new ConceptEpisodeOutline
                            {
                                Order = idx++,
                                Title = epTitle,
                                OutlineMemo = epOutline,
                                TargetWordCount = wc
                            });
                        }
                    }
                    if (string.IsNullOrWhiteSpace(title) && episodes.Count == 0 && string.IsNullOrWhiteSpace(proposal.TargetItemId)) return false;
                    proposal.Payload.ChapterPlan = new ConceptChapterPlan
                    {
                        Title = LooksLikeConceptCardId(title) ? string.Empty : title,
                        Summary = summary,
                        Episodes = episodes
                    };
                    return true;
                }

                var fallbackText = TryExtractFallbackCardText(item);
                if (!string.IsNullOrWhiteSpace(fallbackText) &&
                    (!string.IsNullOrWhiteSpace(proposal.TargetItemId) || !string.IsNullOrWhiteSpace(proposal.TargetDisplayName)))
                {
                    proposal.Payload.ChapterPlan = new ConceptChapterPlan
                    {
                        Title = LooksLikeConceptCardId(proposal.TargetDisplayName) ? string.Empty : proposal.TargetDisplayName,
                        Summary = fallbackText,
                        Episodes = []
                    };
                    return true;
                }
                return false;
            }
            default:
                return false;
        }
    }

    internal static bool LooksLikeConceptCardId(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        var s = value.Trim();
        return s.StartsWith("cchar-", StringComparison.OrdinalIgnoreCase)
            || s.StartsWith("crel-", StringComparison.OrdinalIgnoreCase)
            || s.StartsWith("clore-", StringComparison.OrdinalIgnoreCase)
            || s.StartsWith("cfsh-", StringComparison.OrdinalIgnoreCase)
            || s.StartsWith("cch-", StringComparison.OrdinalIgnoreCase)
            || s.StartsWith("cep-", StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasAnyCharacterContent(ConceptCharacterCard c, string? targetItemId)
    {
        var hasDetail = !string.IsNullOrWhiteSpace(c.Reading)
                        || !string.IsNullOrWhiteSpace(c.Role)
                        || !string.IsNullOrWhiteSpace(c.Appearance)
                        || !string.IsNullOrWhiteSpace(c.Personality)
                        || !string.IsNullOrWhiteSpace(c.SpeechStyle)
                        || !string.IsNullOrWhiteSpace(c.Abilities)
                        || !string.IsNullOrWhiteSpace(c.Notes);
        if (!string.IsNullOrWhiteSpace(c.Name)) return true;
        return !string.IsNullOrWhiteSpace(targetItemId) && hasDetail;
    }

    private static string? TryExtractFallbackCardText(JsonElement item)
    {
        var fv = TryGetStringProperty(item, "fieldValue")?.Trim();
        if (!string.IsNullOrWhiteSpace(fv)) return fv;

        // If a local LLM accidentally placed a description inside another optional sub-object (e.g. relationship.description)
        foreach (var altProp in new[] { "relationship", "lore", "foreshadowing", "chapterPlan" })
        {
            if (TryGetPropertyIgnoreCase(item, altProp, out var altEl) && altEl.ValueKind == JsonValueKind.Object)
            {
                var text = TryGetStringProperty(altEl, "description")?.Trim()
                           ?? TryGetStringProperty(altEl, "details")?.Trim()
                           ?? TryGetStringProperty(altEl, "summary")?.Trim();
                if (!string.IsNullOrWhiteSpace(text))
                {
                    return text;
                }
            }
        }
        return null;
    }

    private static ConceptCharacterCard ParseCharacterCardFromFallbackText(string name, string fallbackText)
    {
        var card = new ConceptCharacterCard { Name = name };
        var matchedAnyLabel = false;
        var segments = fallbackText.Split(['|', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        foreach (var seg in segments)
        {
            var colonIdx = seg.IndexOf(':');
            if (colonIdx <= 0 || colonIdx > 20) continue;
            var key = seg[..colonIdx].Trim().ToLowerInvariant();
            var val = seg[(colonIdx + 1)..].Trim();
            if (string.IsNullOrWhiteSpace(val)) continue;

            switch (key)
            {
                case "name" or "名前":
                    if (string.IsNullOrWhiteSpace(card.Name)) card.Name = val;
                    matchedAnyLabel = true;
                    break;
                case "reading" or "読み":
                    card.Reading = val;
                    matchedAnyLabel = true;
                    break;
                case "role" or "役割":
                    card.Role = val;
                    matchedAnyLabel = true;
                    break;
                case "appearance" or "容姿":
                    card.Appearance = val;
                    matchedAnyLabel = true;
                    break;
                case "personality" or "性格":
                    card.Personality = val;
                    matchedAnyLabel = true;
                    break;
                case "speech" or "speechstyle" or "口調":
                    card.SpeechStyle = val;
                    matchedAnyLabel = true;
                    break;
                case "abilities" or "能力":
                    card.Abilities = val;
                    matchedAnyLabel = true;
                    break;
                case "notes" or "補足" or "メモ" or "description":
                    card.Notes = val;
                    matchedAnyLabel = true;
                    break;
            }
        }

        if (!matchedAnyLabel)
        {
            card.Notes = fallbackText.Trim();
        }
        return card;
    }

    public static string BuildPlotGrowthConsultationPrompt(PlotGrowthConsultationRequest request)
    {
        var loc = LocalizationService.Instance;
        var guidanceParts = new List<string>();
        if (request.RequestedAngle.HasValue)
        {
            var angleLabel = loc.Get($"PlotGrowth.Angle.{request.RequestedAngle.Value}");
            guidanceParts.Add(loc.FormatPrompt("Prompt.PlotGrowth.AngleGuideSelected", angleLabel));
        }
        if (request.RequestedArcStage.HasValue)
        {
            var stageLabel = loc.Get($"PlotGrowth.Arc.{request.RequestedArcStage.Value}");
            guidanceParts.Add(loc.FormatPrompt("Prompt.PlotGrowth.StageGuideSelected", stageLabel));
        }
        if (guidanceParts.Count == 0)
        {
            guidanceParts.Add(loc.GetPrompt("Prompt.PlotGrowth.AngleGuideNone"));
        }

        var userMsg = string.IsNullOrWhiteSpace(request.UserMessage)
            ? loc.GetPrompt("Common.Unspecified")
            : request.UserMessage.Trim();

        return loc.FormatPrompt(
            "Prompt.PlotGrowth.Consult",
            string.Join("\n", guidanceParts),
            request.AssembledContext,
            userMsg);
    }

    public static string BuildPlotSeedExpandPrompt(PlotSeedExpandRequest request)
    {
        var loc = LocalizationService.Instance;
        return loc.FormatPrompt(
            "Prompt.PlotGrowth.ExpandSeed",
            request.SeedPlot.Trim(),
            request.AssembledContext);
    }

    public static PlotSeedExpandResult ParsePlotSeedExpandResult(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            throw new InvalidOperationException(LocalizationService.Instance.Get("Service.AiInvalidStructuredResponse"));
        }

        var json = ExtractJsonBlock(raw);
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new InvalidOperationException(LocalizationService.Instance.Get("Service.AiInvalidStructuredResponse"));
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidOperationException(LocalizationService.Instance.Get("Service.AiInvalidStructuredResponse"));
            }

            var summary = TryGetStringProperty(root, "summary")?.Trim() ?? string.Empty;
            var beats = new List<PlotBeat>();

            if (TryGetPropertyIgnoreCase(root, "beats", out var beatsEl) && beatsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in beatsEl.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    var title = TryGetStringProperty(item, "title")?.Trim() ?? string.Empty;
                    var beatSummary = TryGetStringProperty(item, "summary")?.Trim() ?? string.Empty;
                    if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(beatSummary)) continue;

                    var stageText = TryGetStringProperty(item, "arcStage")?.Trim();
                    var stage = Enum.TryParse<PlotArcStage>(stageText, ignoreCase: true, out var parsedStage)
                        ? parsedStage
                        : PlotArcStage.Development;

                    var estEp = 1.0;
                    if (TryGetPropertyIgnoreCase(item, "estimatedEpisodes", out var epEl) &&
                        epEl.ValueKind == JsonValueKind.Number &&
                        epEl.TryGetDouble(out var parsedEp) &&
                        parsedEp > 0)
                    {
                        estEp = Math.Clamp(Math.Round(parsedEp * 2.0) / 2.0, 0.5, 5.0);
                    }

                    var storyValue = TryGetStringProperty(item, "storyValue")?.Trim() ?? string.Empty;
                    var involved = ParseStringArrayProperty(item, "involvedCharacters");

                    beats.Add(new PlotBeat
                    {
                        IsCoreSeed = true,
                        IsConfirmed = false,
                        Angle = PlotExpansionAngle.FreeIdea,
                        ArcStage = stage,
                        EstimatedEpisodes = estEp,
                        Title = string.IsNullOrWhiteSpace(title)
                            ? (beatSummary.Length > 32 ? beatSummary[..32] + "…" : beatSummary)
                            : title,
                        Summary = beatSummary,
                        StoryValue = storyValue,
                        InvolvedCharacters = involved,
                        Source = PlotBeatSource.Seed
                    });
                }
            }

            var (charProposals, _) = ParsePlotCharacterProposalsArray(root, "characterProposals");

            if (beats.Count == 0)
            {
                throw new InvalidOperationException(LocalizationService.Instance.Get("Service.AiInvalidStructuredResponse"));
            }

            return new PlotSeedExpandResult
            {
                Summary = summary,
                Beats = beats,
                CharacterProposals = charProposals
            };
        }
        catch (JsonException)
        {
            throw new InvalidOperationException(LocalizationService.Instance.Get("Service.AiInvalidStructuredResponse"));
        }
    }

    public static string BuildPlotOrganizeStructurePrompt(PlotOrganizeStructureRequest request)
    {
        var loc = LocalizationService.Instance;
        return loc.FormatPrompt(
            "Prompt.PlotGrowth.Organize",
            request.TargetEpisodeCount,
            request.TargetWordsPerEpisode,
            request.AssembledContext);
    }

    public static PlotGrowthConsultationResult ParsePlotGrowthConsultationResult(string raw, bool strictJson = false)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            throw new InvalidOperationException(LocalizationService.Instance.Get("Service.AiInvalidStructuredResponse"));
        }

        var json = ExtractJsonBlock(raw);
        if (!string.IsNullOrWhiteSpace(json))
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Object)
                {
                    var reply = TryGetStringProperty(root, "reply")?.Trim() ?? string.Empty;
                    var diag = TryGetStringProperty(root, "diagnosisNote")?.Trim() ?? string.Empty;
                    var invitations = ParseStringArrayProperty(root, "creativeInvitations");
                    var (proposals, skippedEp) = ParsePlotBeatProposalsArray(root, "proposals");
                    var (charProposals, skippedChar) = ParsePlotCharacterProposalsArray(root, "characterProposals");
                    var totalSkipped = skippedEp + skippedChar;

                    if (!string.IsNullOrWhiteSpace(reply) || proposals.Count > 0 || charProposals.Count > 0 || invitations.Count > 0)
                    {
                        return new PlotGrowthConsultationResult
                        {
                            Reply = string.IsNullOrWhiteSpace(reply)
                                ? LocalizationService.Instance.Get("PlotGrowth.Reply.ProposalsOnlyFallback")
                                : reply,
                            DiagnosisNote = diag,
                            CreativeInvitations = invitations,
                            Proposals = proposals,
                            CharacterProposals = charProposals,
                            ParseWarning = totalSkipped > 0
                                ? LocalizationService.Instance.Format("Consult.Warning.PartialProposalsSkipped", totalSkipped)
                                : null
                        };
                    }
                }
            }
            catch
            {
                // Fall through
            }
        }

        if (LooksLikeStructuredPayload(raw))
        {
            throw new InvalidOperationException(LocalizationService.Instance.Get("Service.AiInvalidStructuredResponse"));
        }

        return new PlotGrowthConsultationResult
        {
            Reply = raw.Trim(),
            ParseWarning = strictJson ? LocalizationService.Instance.Get("Consult.Warning.PlainTextFallback") : null
        };
    }

    public static PlotOrganizeStructureResult ParsePlotOrganizeStructureResult(string raw, int fallbackWordCount)
    {
        var json = ExtractJsonBlock(raw);
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new InvalidOperationException(LocalizationService.Instance.Get("Service.AiInvalidStructuredResponse"));
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidOperationException(LocalizationService.Instance.Get("Service.AiInvalidStructuredResponse"));
            }

            var summary = TryGetStringProperty(root, "summary")?.Trim() ?? string.Empty;
            if (!TryGetPropertyIgnoreCase(root, "chapters", out var chaptersEl) || chaptersEl.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidOperationException(LocalizationService.Instance.Get("Service.AiInvalidStructuredResponse"));
            }

            var chapters = new List<ConceptChapterPlan>();
            var chOrder = 0;
            foreach (var chEl in chaptersEl.EnumerateArray())
            {
                if (chEl.ValueKind != JsonValueKind.Object) continue;
                var chTitle = TryGetStringProperty(chEl, "title")?.Trim() ?? string.Empty;
                var chSummary = TryGetStringProperty(chEl, "summary")?.Trim() ?? string.Empty;
                var episodes = new List<ConceptEpisodeOutline>();

                if (TryGetPropertyIgnoreCase(chEl, "episodes", out var epsEl) && epsEl.ValueKind == JsonValueKind.Array)
                {
                    var epOrder = 0;
                    foreach (var epEl in epsEl.EnumerateArray())
                    {
                        if (epEl.ValueKind != JsonValueKind.Object) continue;
                        var epTitle = TryGetStringProperty(epEl, "title")?.Trim() ?? string.Empty;
                        var epOutline = TryGetStringProperty(epEl, "outlineMemo")?.Trim() ?? string.Empty;
                        if (string.IsNullOrWhiteSpace(epTitle) && string.IsNullOrWhiteSpace(epOutline)) continue;

                        var wc = Math.Clamp(fallbackWordCount <= 0 ? 3000 : fallbackWordCount, 300, 30000);
                        if (TryGetPropertyIgnoreCase(epEl, "targetWordCount", out var wcEl) &&
                            wcEl.ValueKind == JsonValueKind.Number &&
                            wcEl.TryGetInt32(out var parsedWc) &&
                            parsedWc >= 300 && parsedWc <= 30000)
                        {
                            wc = parsedWc;
                        }

                        episodes.Add(new ConceptEpisodeOutline
                        {
                            Order = epOrder++,
                            Title = string.IsNullOrWhiteSpace(epTitle)
                                ? LocalizationService.Instance.Format("Common.EpisodeNumberLabel", epOrder)
                                : epTitle,
                            OutlineMemo = epOutline,
                            TargetWordCount = wc
                        });
                    }
                }

                if (episodes.Count == 0 && string.IsNullOrWhiteSpace(chTitle)) continue;
                chapters.Add(new ConceptChapterPlan
                {
                    Order = chOrder++,
                    Title = string.IsNullOrWhiteSpace(chTitle)
                        ? LocalizationService.Instance.Format("Common.ChapterNumberLabel", chOrder)
                        : chTitle,
                    Summary = chSummary,
                    Episodes = episodes
                });
            }

            if (chapters.Count == 0 || chapters.Sum(c => c.Episodes.Count) == 0)
            {
                throw new InvalidOperationException(LocalizationService.Instance.Get("Service.AiInvalidStructuredResponse"));
            }

            return new PlotOrganizeStructureResult
            {
                Summary = summary,
                Chapters = chapters
            };
        }
        catch (InvalidOperationException)
        {
            throw;
        }
        catch
        {
            throw new InvalidOperationException(LocalizationService.Instance.Get("Service.AiInvalidStructuredResponse"));
        }
    }

    private static (List<PlotBeatProposal> Proposals, int Skipped) ParsePlotBeatProposalsArray(JsonElement root, string propName)
    {
        var list = new List<PlotBeatProposal>();
        var skipped = 0;
        if (!TryGetPropertyIgnoreCase(root, propName, out var arr) || arr.ValueKind != JsonValueKind.Array)
        {
            return (list, skipped);
        }

        foreach (var item in arr.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) { skipped++; continue; }
            try
            {
                var title = TryGetStringProperty(item, "title")?.Trim() ?? string.Empty;
                var summary = TryGetStringProperty(item, "summary")?.Trim() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(summary))
                {
                    skipped++;
                    continue;
                }

                var angleStr = TryGetStringProperty(item, "angle");
                var angle = !string.IsNullOrWhiteSpace(angleStr) && Enum.TryParse<PlotExpansionAngle>(angleStr.Trim(), ignoreCase: true, out var pa)
                    ? pa
                    : PlotExpansionAngle.FreeIdea;

                var stageStr = TryGetStringProperty(item, "arcStage");
                var stage = !string.IsNullOrWhiteSpace(stageStr) && Enum.TryParse<PlotArcStage>(stageStr.Trim(), ignoreCase: true, out var ps)
                    ? ps
                    : PlotArcStage.Development;

                var posStr = TryGetStringProperty(item, "insertPosition");
                var pos = !string.IsNullOrWhiteSpace(posStr) && Enum.TryParse<PlotInsertPosition>(posStr.Trim(), ignoreCase: true, out var pp)
                    ? pp
                    : PlotInsertPosition.End;

                var estEp = 1.0;
                if (TryGetPropertyIgnoreCase(item, "estimatedEpisodes", out var epEl) &&
                    epEl.ValueKind == JsonValueKind.Number &&
                    epEl.TryGetDouble(out var parsedEp) &&
                    double.IsFinite(parsedEp))
                {
                    estEp = Math.Clamp(Math.Round(parsedEp * 2.0) / 2.0, 0.5, 5.0);
                }

                list.Add(new PlotBeatProposal
                {
                    Title = title,
                    Angle = angle,
                    ArcStage = stage,
                    InsertAnchorBeatId = TryGetStringProperty(item, "insertAnchorBeatId")?.Trim(),
                    InsertPosition = pos,
                    EstimatedEpisodes = estEp,
                    Summary = summary,
                    StoryValue = TryGetStringProperty(item, "storyValue")?.Trim() ?? string.Empty,
                    InvolvedCharacters = ParseStringArrayProperty(item, "involvedCharacters")
                });
            }
            catch
            {
                skipped++;
            }
        }
        return (list, skipped);
    }

    private static (List<PlotCharacterProposal> Proposals, int Skipped) ParsePlotCharacterProposalsArray(JsonElement root, string propName)
    {
        var list = new List<PlotCharacterProposal>();
        var skipped = 0;
        if (!TryGetPropertyIgnoreCase(root, propName, out var arr) || arr.ValueKind != JsonValueKind.Array)
        {
            return (list, skipped);
        }

        foreach (var item in arr.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) { skipped++; continue; }
            try
            {
                var name = TryGetStringProperty(item, "name")?.Trim() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(name))
                {
                    skipped++;
                    continue;
                }

                list.Add(new PlotCharacterProposal
                {
                    Name = name,
                    Reading = TryGetStringProperty(item, "reading")?.Trim() ?? string.Empty,
                    Role = TryGetStringProperty(item, "role")?.Trim() ?? string.Empty,
                    Appearance = TryGetStringProperty(item, "appearance")?.Trim() ?? string.Empty,
                    Personality = TryGetStringProperty(item, "personality")?.Trim() ?? string.Empty,
                    SpeechStyle = TryGetStringProperty(item, "speechStyle")?.Trim() ?? string.Empty,
                    Abilities = TryGetStringProperty(item, "abilities")?.Trim() ?? string.Empty,
                    StoryImpact = TryGetStringProperty(item, "storyImpact")?.Trim() ?? string.Empty
                });
            }
            catch
            {
                skipped++;
            }
        }
        return (list, skipped);
    }

    public static string? ExtractJsonBlock(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        var fenceMatch = JsonFenceRegex().Match(text);
        if (fenceMatch.Success)
            return fenceMatch.Groups[1].Value.Trim();

        var firstObj = text.IndexOf('{');
        var lastObj = text.LastIndexOf('}');
        if (firstObj >= 0 && lastObj > firstObj)
            return text[firstObj..(lastObj + 1)].Trim();

        var firstArr = text.IndexOf('[');
        var lastArr = text.LastIndexOf(']');
        if (firstArr >= 0 && lastArr > firstArr)
            return text[firstArr..(lastArr + 1)].Trim();

        return null;
    }

    private static string Truncate(string s, int max) =>
        string.IsNullOrEmpty(s) || s.Length <= max ? s : s[..max] + "...";

    [GeneratedRegex(@"```(?:json)?\s*([\s\S]*?)\s*```", RegexOptions.IgnoreCase)]
    private static partial Regex JsonFenceRegex();
}
