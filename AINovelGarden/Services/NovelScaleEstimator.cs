using AINovelGarden.Models;

namespace AINovelGarden.Services;

/// <summary>
/// Estimates feasible novel scale (chars per episode & episode count) grounded in
/// OllamaClient.EstimateTokenCount and BatchContextBuilder (Pass 1 full fidelity vs Pass 2 compact).
/// Never blocks startup and safely falls back offline when Ollama is unreachable.
/// </summary>
public static class NovelScaleEstimator
{
    private const int CloudAssumedContextLength = 128000;
    private const int PromptFrameTokens = 550;
    private const int MinBibleBaselineTokens = 1000;
    private const int OutlineAndSpoilerGuardTokens = 450;
    private const int OutputEnvelopeTokens = 650;
    private const int MaxDefaultArcRecommendation = 20;

    public static PlotScaleEstimate Estimate(
        AppSettings settings,
        NovelProject novel,
        ConsultationSession? consultationSession = null,
        int? detectedOllamaContextLength = null,
        bool isOfflineFallback = false,
        int? requestedWordsPerEpisode = null,
        int? requestedEpisodeCount = null,
        string? languageCode = null)
    {
        var loc = LocalizationService.Instance;
        var lang = string.IsNullOrWhiteSpace(languageCode) ? loc.CurrentLanguageCode : languageCode;
        var tokensPerChar = IsCjkLanguage(lang) ? 1.1 : 0.35;

        int effectiveCtx;
        string engineSummary;
        if (settings.TextAiProvider == TextAiProviderKind.Ollama)
        {
            effectiveCtx = settings.OllamaContextLength is > 0
                ? settings.OllamaContextLength.Value
                : detectedOllamaContextLength is > 0
                    ? detectedOllamaContextLength.Value
                    : AppSettings.DefaultOllamaFallbackContextLength;

            var modelName = string.IsNullOrWhiteSpace(settings.OllamaModel)
                ? loc.Get("Common.Unset")
                : settings.OllamaModel;
            engineSummary = loc.Format("PlotGrowth.Scale.EngineOllama", modelName, effectiveCtx);
        }
        else if (settings.TextAiProvider == TextAiProviderKind.GeminiApi)
        {
            effectiveCtx = CloudAssumedContextLength;
            engineSummary = loc.Format("PlotGrowth.Scale.EngineCloud", loc.Get("Consult.Engine.GeminiApi"));
        }
        else
        {
            effectiveCtx = CloudAssumedContextLength;
            engineSummary = loc.Format("PlotGrowth.Scale.EngineCloud", loc.Get("Consult.Engine.Antigravity"));
        }

        // Measure actual Story Bible + confirmed consultation concept size (without loading prompt dictionaries)
        var bibleTokens = EstimateStoryBibleTokens(novel);
        if (consultationSession is not null)
        {
            var conceptExtras = EstimateConfirmedConceptExtraTokens(consultationSession.Concept);
            bibleTokens = Math.Max(bibleTokens, conceptExtras);
        }
        bibleTokens = Math.Max(MinBibleBaselineTokens, bibleTokens);

        // Recommended words per episode based on context length & optional OllamaMaxTokens
        var recWords = effectiveCtx switch
        {
            <= 4096 => 1500,
            <= 8192 => 2000,
            <= 16384 => 3000,
            _ => 3000
        };
        if (settings.TextAiProvider == TextAiProviderKind.Ollama &&
            settings.OllamaMaxTokens is > 0)
        {
            var maxByPredict = Math.Max(500, (int)Math.Floor((settings.OllamaMaxTokens.Value - OutputEnvelopeTokens) / tokensPerChar));
            // Round down to nearest 500
            maxByPredict = Math.Max(500, (maxByPredict / 500) * 500);
            recWords = Math.Min(recWords, maxByPredict);
        }

        var evalWords = Math.Clamp(requestedWordsPerEpisode ?? recWords, 300, 30000);

        // Compute Pass 1 (full fidelity) & Pass 2 (standard compact) episode limits at evalWords
        var (maxP1, maxP2, _) = ComputeEpisodeCapacity(effectiveCtx, bibleTokens, evalWords, tokensPerChar, settings);
        var (recMaxP1, recMaxP2, _) = ComputeEpisodeCapacity(effectiveCtx, bibleTokens, recWords, tokensPerChar, settings);

        var recEpisodes = effectiveCtx switch
        {
            <= 4096 => Math.Clamp(recMaxP2, 3, 5),
            <= 8192 => Math.Clamp(Math.Max(recMaxP1, recMaxP2), 6, 10),
            <= 16384 => Math.Clamp(recMaxP1, 8, 12),
            <= 32768 => Math.Clamp(recMaxP1, 10, 15),
            _ => Math.Clamp(recMaxP1, 12, MaxDefaultArcRecommendation)
        };
        recEpisodes = Math.Max(1, recEpisodes);

        var evalEpisodes = Math.Clamp(requestedEpisodeCount ?? recEpisodes, 1, 200);
        var estFinalTokens = EstimateFinalEpisodeTotalTokens(bibleTokens, evalWords, evalEpisodes, tokensPerChar);

        // Evaluate feasibility level for the user's chosen target
        ScaleFeasibilityLevel level;
        string feasibilityMsg;
        var outputTokens = (int)Math.Ceiling(evalWords * tokensPerChar) + OutputEnvelopeTokens;
        var outputExceedsPredict = settings.TextAiProvider == TextAiProviderKind.Ollama &&
                                   settings.OllamaMaxTokens is > 0 &&
                                   outputTokens > settings.OllamaMaxTokens.Value;
        var usableTotal = (int)Math.Floor(effectiveCtx * 0.85);

        if (outputExceedsPredict)
        {
            level = ScaleFeasibilityLevel.Overcrowded;
            feasibilityMsg = loc.Format("PlotGrowth.Scale.DiagPredictTooSmall", evalWords, settings.OllamaMaxTokens!.Value);
        }
        else if (evalEpisodes <= maxP1 && (PromptFrameTokens + bibleTokens + OutlineAndSpoilerGuardTokens + outputTokens) <= usableTotal)
        {
            level = ScaleFeasibilityLevel.Comfortable;
            feasibilityMsg = loc.Format("PlotGrowth.Scale.DiagComfortable", evalEpisodes, maxP1);
        }
        else if (evalEpisodes <= maxP2 && (PromptFrameTokens + bibleTokens + OutlineAndSpoilerGuardTokens + outputTokens) <= effectiveCtx)
        {
            level = ScaleFeasibilityLevel.Compact;
            feasibilityMsg = loc.Format("PlotGrowth.Scale.DiagCompact", evalEpisodes, maxP1, maxP2);
        }
        else
        {
            level = ScaleFeasibilityLevel.Overcrowded;
            feasibilityMsg = loc.Format("PlotGrowth.Scale.DiagOvercrowded", evalEpisodes, maxP2, effectiveCtx);
        }

        return new PlotScaleEstimate(
            EffectiveContextLength: effectiveCtx,
            IsOfflineFallback: isOfflineFallback,
            EngineSummary: engineSummary,
            RecommendedWordsPerEpisode: recWords,
            RecommendedEpisodeCount: recEpisodes,
            MaxEpisodesFullFidelity: maxP1,
            MaxEpisodesCompact: maxP2,
            EstimatedTokensAtFinalEpisode: estFinalTokens,
            FeasibilityLevel: level,
            FeasibilityMessage: feasibilityMsg);
    }

    private static (int MaxPass1, int MaxPass2, int OutputTokens) ComputeEpisodeCapacity(
        int effectiveCtx,
        int bibleTokens,
        int wordsPerEpisode,
        double tokensPerChar,
        AppSettings settings)
    {
        var outputTokens = (int)Math.Ceiling(wordsPerEpisode * tokensPerChar) + OutputEnvelopeTokens;
        if (settings.TextAiProvider == TextAiProviderKind.Ollama &&
            settings.OllamaMaxTokens is > 0)
        {
            outputTokens = Math.Min(outputTokens, settings.OllamaMaxTokens.Value);
        }

        var inputBudget = (int)Math.Floor(effectiveCtx * 0.85) - outputTokens;
        var baseFixed = PromptFrameTokens + bibleTokens + OutlineAndSpoilerGuardTokens;

        // Pass 1: recent 5 summaries (~1500) + immediate tail 1200 chars + older 260 chars/ep
        var tailP1 = (int)Math.Ceiling(1200 * tokensPerChar);
        var recentP1 = (int)Math.Ceiling(1350 * tokensPerChar);
        var perOldP1 = Math.Max(60, (int)Math.Ceiling(260 * tokensPerChar));
        var remP1 = inputBudget - (baseFixed + tailP1 + recentP1);
        var maxP1 = remP1 >= 0
            ? Math.Min(200, 5 + (remP1 / perOldP1))
            : Math.Max(1, Math.Min(4, (inputBudget - baseFixed) / Math.Max(1, perOldP1 * 2)));

        // Pass 2: recent 2 summaries (~600) + immediate tail 500 chars + older 140 chars/ep
        var tailP2 = (int)Math.Ceiling(500 * tokensPerChar);
        var recentP2 = (int)Math.Ceiling(550 * tokensPerChar);
        var perOldP2 = Math.Max(40, (int)Math.Ceiling(140 * tokensPerChar));
        var remP2 = inputBudget - (baseFixed + tailP2 + recentP2);
        var maxP2 = remP2 >= 0
            ? Math.Min(300, 2 + (remP2 / perOldP2))
            : Math.Max(1, Math.Min(2, (inputBudget - baseFixed) / Math.Max(1, perOldP2 * 2)));

        maxP2 = Math.Max(maxP1, maxP2);
        return (Math.Max(1, maxP1), Math.Max(1, maxP2), outputTokens);
    }

    private static int EstimateFinalEpisodeTotalTokens(
        int bibleTokens,
        int wordsPerEpisode,
        int episodeCount,
        double tokensPerChar)
    {
        var outputTokens = (int)Math.Ceiling(wordsPerEpisode * tokensPerChar) + OutputEnvelopeTokens;
        var recentCount = Math.Min(5, Math.Max(0, episodeCount - 1));
        var olderCount = Math.Max(0, episodeCount - 1 - recentCount);
        var tail = episodeCount > 1 ? (int)Math.Ceiling(1200 * tokensPerChar) : 0;
        var recent = (int)Math.Ceiling(recentCount * 270 * tokensPerChar);
        var older = (int)Math.Ceiling(olderCount * 260 * tokensPerChar);
        return PromptFrameTokens + bibleTokens + OutlineAndSpoilerGuardTokens + tail + recent + older + outputTokens;
    }

    private static int EstimateStoryBibleTokens(NovelProject novel)
    {
        var total = OllamaClient.EstimateTokenCount($"{novel.Title} {novel.Genre} {novel.Synopsis}");
        total += OllamaClient.EstimateTokenCount(novel.Bible.WorldSetting);
        total += OllamaClient.EstimateTokenCount(novel.Bible.StyleGuide);
        foreach (var c in novel.Bible.Characters.Where(x => x.IsEnabled))
        {
            total += OllamaClient.EstimateTokenCount($"{c.Name} {c.Role} {c.Appearance} {c.Personality} {c.SpeechStyle} {c.Abilities} {c.CurrentStatusAndChanges}");
        }
        foreach (var r in novel.Bible.Relationships.Where(x => x.IsEnabled))
        {
            total += OllamaClient.EstimateTokenCount($"{r.FromCharacterName} {r.ToCharacterName} {r.RelationType} {r.Description}");
        }
        foreach (var l in novel.Bible.LoreEntries.Where(x => x.IsEnabled))
        {
            total += OllamaClient.EstimateTokenCount($"{l.Name} {l.Summary} {l.Details}");
        }
        foreach (var f in novel.Bible.Foreshadowings.Where(x => x.Status == ForeshadowingStatus.Unresolved))
        {
            total += OllamaClient.EstimateTokenCount($"{f.Title} {f.Description}");
        }
        return total;
    }

    private static int EstimateConfirmedConceptExtraTokens(NovelConceptDocument concept)
    {
        var total = 0;
        if (concept.WorldSetting.IsConfirmed) total += OllamaClient.EstimateTokenCount(concept.WorldSetting.Value);
        if (concept.Synopsis.IsConfirmed) total += OllamaClient.EstimateTokenCount(concept.Synopsis.Value);
        if (concept.EndingPlan.IsConfirmed) total += OllamaClient.EstimateTokenCount(concept.EndingPlan.Value);
        foreach (var c in concept.Characters.Where(x => x.IsConfirmed))
        {
            total += OllamaClient.EstimateTokenCount($"{c.Name} {c.Role} {c.Appearance} {c.Personality} {c.SpeechStyle} {c.Notes}");
        }
        return total;
    }

    private static bool IsCjkLanguage(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return true;
        return code.StartsWith("ja", StringComparison.OrdinalIgnoreCase)
               || code.StartsWith("zh", StringComparison.OrdinalIgnoreCase)
               || code.StartsWith("ko", StringComparison.OrdinalIgnoreCase);
    }
}
