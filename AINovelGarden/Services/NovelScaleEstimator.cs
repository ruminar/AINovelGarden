using System.Text;
using AINovelGarden.Models;

namespace AINovelGarden.Services;

/// <summary>
/// Estimates feasible novel scale (chars per episode & episode counts) using the exact same
/// effective context resolution (OllamaClient.ResolveEffectiveContextLength), model-family
/// token rates (OllamaClient.GetTokenRatesForModel), Story Bible field set
/// (StoryBibleService.BuildCoreBibleTextForTokenEstimate), and BatchContextBuilder Pass 1 / Pass 2
/// parameters used during real AI execution.
/// Never blocks startup and never mistakes a model's native context ceiling for Ollama's active num_ctx.
/// </summary>
public static class NovelScaleEstimator
{
    private const int CloudAssumedContextLength = 128000;
    private const int MinBibleBaselineTokens = 900;
    private const int OutlineAndSpoilerGuardTokens = 650;
    private const int OutputEnvelopeTokens = 650;
    private const int SingleCallCheckOutputReserveTokens = 1400;
    private const int MaxDefaultArcRecommendation = 20;

    public static PlotScaleEstimate Estimate(
        AppSettings settings,
        NovelProject novel,
        ConsultationSession? consultationSession = null,
        OllamaModelContextInfo? ollamaModelInfo = null,
        int? runningOllamaContextLength = null,
        bool isOfflineFallback = false,
        int? requestedWordsPerEpisode = null,
        int? requestedEpisodeCount = null,
        string? languageCode = null)
    {
        var loc = LocalizationService.Instance;
        var lang = string.IsNullOrWhiteSpace(languageCode) ? loc.CurrentLanguageCode : languageCode;

        string? activeModelName;
        int effectiveCtx;
        bool usedFallbackCtx = false;
        string engineSummary;

        if (settings.TextAiProvider == TextAiProviderKind.Ollama)
        {
            activeModelName = settings.OllamaModel;
            var resolved = OllamaClient.ResolveEffectiveContextLength(settings, ollamaModelInfo, runningOllamaContextLength);
            effectiveCtx = resolved.EffectiveContextLength;
            usedFallbackCtx = resolved.UsedFallbackDefault;

            var modelLabel = string.IsNullOrWhiteSpace(settings.OllamaModel)
                ? loc.Get("Common.Unset")
                : settings.OllamaModel;
            engineSummary = loc.Format("PlotGrowth.Scale.EngineOllama", modelLabel, effectiveCtx);
        }
        else if (settings.TextAiProvider == TextAiProviderKind.GeminiApi)
        {
            activeModelName = settings.GeminiApiTextModel;
            effectiveCtx = CloudAssumedContextLength;
            engineSummary = loc.Format("PlotGrowth.Scale.EngineCloud", loc.Get("Consult.Engine.GeminiApi"));
        }
        else
        {
            activeModelName = string.IsNullOrWhiteSpace(settings.AntigravityCliModel)
                ? "gemini"
                : settings.AntigravityCliModel;
            effectiveCtx = CloudAssumedContextLength;
            engineSummary = loc.Format("PlotGrowth.Scale.EngineCloud", loc.Get("Consult.Engine.Antigravity"));
        }

        var rates = OllamaClient.GetTokenRatesForModel(activeModelName);
        var tokensPerChar = IsCjkLanguage(lang) ? rates.CjkTokensPerChar : rates.LatinTokensPerChar;

        // Measure Story Bible using the shared field collector (counted ONCE, zero +64 duplication)
        // plus the 2nd StyleGuide insertion performed by Draft.Prompt.
        var bibleTokens = EstimateCoreBibleTokens(novel, consultationSession, activeModelName);
        bibleTokens = Math.Max(MinBibleBaselineTokens, bibleTokens);

        // Recommended words per episode based on effective context length & optional OllamaMaxTokens
        var recWords = effectiveCtx switch
        {
            <= 4096 => 1500,
            <= 8192 => 2000,
            _ => 3000
        };
        if (settings.TextAiProvider == TextAiProviderKind.Ollama &&
            settings.OllamaMaxTokens is > 0)
        {
            var maxByPredict = Math.Max(500, (int)Math.Floor((settings.OllamaMaxTokens.Value - OutputEnvelopeTokens) / tokensPerChar));
            maxByPredict = Math.Max(500, (maxByPredict / 500) * 500);
            recWords = Math.Min(recWords, maxByPredict);
        }

        var evalWords = Math.Clamp(requestedWordsPerEpisode ?? recWords, 300, 30000);

        var capEval = ComputeEpisodeCapacities(effectiveCtx, bibleTokens, evalWords, tokensPerChar, settings);
        var capRec = ComputeEpisodeCapacities(effectiveCtx, bibleTokens, recWords, tokensPerChar, settings);

        var recEpisodes = effectiveCtx switch
        {
            <= 4096 => Math.Clamp(capRec.MaxCompressed, 3, 5),
            <= 8192 => Math.Clamp(Math.Max(capRec.MaxAllSummaries, capRec.MaxCompressed), 6, 10),
            <= 16384 => Math.Clamp(capRec.MaxAllSummaries, 8, 12),
            <= 32768 => Math.Clamp(capRec.MaxAllSummaries, 10, 15),
            _ => Math.Clamp(capRec.MaxAllSummaries, 12, MaxDefaultArcRecommendation)
        };
        recEpisodes = Math.Max(1, recEpisodes);

        var evalEpisodes = Math.Clamp(requestedEpisodeCount ?? recEpisodes, 1, 200);
        var estFinalTokens = EstimateFinalEpisodeTotalTokens(bibleTokens, evalWords, evalEpisodes, tokensPerChar);

        // Always evaluate output-limit overflow against UNCAPPED requiredOutputTokens!
        var requiredOutputTokens = capEval.RequiredOutputTokens;
        var outputExceedsPredict = settings.TextAiProvider == TextAiProviderKind.Ollama &&
                                   settings.OllamaMaxTokens is > 0 &&
                                   requiredOutputTokens > settings.OllamaMaxTokens.Value;
        var baseFixed = OllamaClient.ChatFramingOverheadTokens + BatchContextBuilder.DraftPromptFrameTokens + bibleTokens + OutlineAndSpoilerGuardTokens;
        var usableTotal = (int)Math.Floor(effectiveCtx * 0.85);

        ScaleFeasibilityLevel level;
        string feasibilityMsg;
        if (outputExceedsPredict)
        {
            level = ScaleFeasibilityLevel.Overcrowded;
            feasibilityMsg = loc.Format("PlotGrowth.Scale.DiagPredictTooSmall", evalWords, settings.OllamaMaxTokens!.Value);
        }
        else if (evalEpisodes <= capEval.MaxAllSummaries && (baseFixed + requiredOutputTokens) <= usableTotal)
        {
            level = ScaleFeasibilityLevel.Comfortable;
            feasibilityMsg = loc.Format("PlotGrowth.Scale.DiagComfortable", evalEpisodes, capEval.MaxAllSummaries);
        }
        else if (evalEpisodes <= capEval.MaxCompressed && (baseFixed + requiredOutputTokens) <= effectiveCtx)
        {
            level = ScaleFeasibilityLevel.Compact;
            feasibilityMsg = loc.Format("PlotGrowth.Scale.DiagCompact", evalEpisodes, capEval.MaxAllSummaries, capEval.MaxCompressed);
        }
        else
        {
            level = ScaleFeasibilityLevel.Overcrowded;
            feasibilityMsg = loc.Format("PlotGrowth.Scale.DiagOvercrowded", evalEpisodes, capEval.MaxCompressed, effectiveCtx);
        }

        return new PlotScaleEstimate(
            EffectiveContextLength: effectiveCtx,
            IsOfflineFallback: isOfflineFallback,
            UsedFallbackContext: usedFallbackCtx,
            EngineSummary: engineSummary,
            RecommendedWordsPerEpisode: recWords,
            RecommendedEpisodeCount: recEpisodes,
            MaxEpisodesAllSummaries: capEval.MaxAllSummaries,
            MaxEpisodesCompressedSummaries: capEval.MaxCompressed,
            MaxEpisodesFullBodySingleCall: capEval.MaxFullBodySingleCall,
            RequiredOutputTokens: requiredOutputTokens,
            EstimatedTokensAtFinalEpisode: estFinalTokens,
            FeasibilityLevel: level,
            FeasibilityMessage: feasibilityMsg);
    }

    private readonly record struct CapacityBreakdown(
        int MaxAllSummaries,
        int MaxCompressed,
        int MaxFullBodySingleCall,
        int RequiredOutputTokens);

    private static CapacityBreakdown ComputeEpisodeCapacities(
        int effectiveCtx,
        int bibleTokens,
        int wordsPerEpisode,
        double tokensPerChar,
        AppSettings settings)
    {
        // Preserve uncapped requiredOutputTokens so output-limit shortages are always detected
        var requiredOutputTokens = (int)Math.Ceiling(wordsPerEpisode * tokensPerChar) + OutputEnvelopeTokens;
        var effectiveOutputReservation = settings.TextAiProvider == TextAiProviderKind.Ollama &&
                                         settings.OllamaMaxTokens is > 0
            ? Math.Min(requiredOutputTokens, settings.OllamaMaxTokens.Value)
            : requiredOutputTokens;

        var usableTotal = (int)Math.Floor(effectiveCtx * 0.85);
        var inputBudget = usableTotal - effectiveOutputReservation;
        var baseFixed = OllamaClient.ChatFramingOverheadTokens
                        + BatchContextBuilder.DraftPromptFrameTokens
                        + bibleTokens
                        + OutlineAndSpoilerGuardTokens;

        // Pass 1 (all-episode summaries + recent 5 detailed summaries + 1200-char immediate tail)
        var recentCountP1 = BatchContextBuilder.DefaultRecentSummaryWindow;
        var tailP1 = (int)Math.Ceiling(BatchContextBuilder.DefaultImmediateTailChars * tokensPerChar);
        var recentP1 = (int)Math.Ceiling(recentCountP1 * 270 * tokensPerChar);
        var perOldP1 = Math.Max(45, (int)Math.Ceiling((BatchContextBuilder.DefaultOlderSummaryChars + 20) * tokensPerChar));
        var remP1 = inputBudget - (baseFixed + tailP1 + recentP1);
        var maxP1 = remP1 >= 0
            ? Math.Min(200, recentCountP1 + (remP1 / perOldP1))
            : Math.Max(1, Math.Min(recentCountP1 - 1, (inputBudget - baseFixed) / Math.Max(1, perOldP1 * 2)));

        // Pass 2 (compressed older summaries + recent 2 summaries + 500-char immediate tail)
        var recentCountP2 = BatchContextBuilder.CompactRecentSummaryWindow;
        var tailP2 = (int)Math.Ceiling(BatchContextBuilder.CompactImmediateTailChars * tokensPerChar);
        var recentP2 = (int)Math.Ceiling(recentCountP2 * 275 * tokensPerChar);
        var perOldP2 = Math.Max(30, (int)Math.Ceiling((BatchContextBuilder.CompactOldSummaryChars + 20) * tokensPerChar));
        var remP2 = inputBudget - (baseFixed + tailP2 + recentP2);
        var maxP2 = remP2 >= 0
            ? Math.Min(300, recentCountP2 + (remP2 / perOldP2))
            : Math.Max(1, Math.Min(recentCountP2, (inputBudget - baseFixed) / Math.Max(1, perOldP2 * 2)));

        maxP2 = Math.Max(maxP1, maxP2);

        // Single-call full-body capacity (e.g. All-Episodes Consistency Check where full prose of every episode is sent at once)
        var singleCallBase = OllamaClient.ChatFramingOverheadTokens
                             + BatchContextBuilder.DraftPromptFrameTokens
                             + bibleTokens
                             + SingleCallCheckOutputReserveTokens;
        var perFullBodyEp = Math.Max(100, (int)Math.Ceiling((wordsPerEpisode + 40) * tokensPerChar));
        var singleCallRem = usableTotal - singleCallBase;
        var maxFullBody = singleCallRem > 0
            ? Math.Clamp(singleCallRem / perFullBodyEp, 1, 200)
            : 1;

        return new CapacityBreakdown(
            MaxAllSummaries: Math.Max(1, maxP1),
            MaxCompressed: Math.Max(1, maxP2),
            MaxFullBodySingleCall: maxFullBody,
            RequiredOutputTokens: requiredOutputTokens);
    }

    private static int EstimateFinalEpisodeTotalTokens(
        int bibleTokens,
        int wordsPerEpisode,
        int episodeCount,
        double tokensPerChar)
    {
        var outputTokens = (int)Math.Ceiling(wordsPerEpisode * tokensPerChar) + OutputEnvelopeTokens;
        var recentWindow = BatchContextBuilder.DefaultRecentSummaryWindow;
        var recentCount = Math.Min(recentWindow, Math.Max(0, episodeCount - 1));
        var olderCount = Math.Max(0, episodeCount - 1 - recentCount);
        var tail = episodeCount > 1 ? (int)Math.Ceiling(BatchContextBuilder.DefaultImmediateTailChars * tokensPerChar) : 0;
        var recent = (int)Math.Ceiling(recentCount * 270 * tokensPerChar);
        var older = (int)Math.Ceiling(olderCount * (BatchContextBuilder.DefaultOlderSummaryChars + 20) * tokensPerChar);
        return OllamaClient.ChatFramingOverheadTokens
               + BatchContextBuilder.DraftPromptFrameTokens
               + bibleTokens
               + OutlineAndSpoilerGuardTokens
               + tail
               + recent
               + older
               + outputTokens;
    }

    private static int EstimateCoreBibleTokens(
        NovelProject novel,
        ConsultationSession? consultationSession,
        string? modelName)
    {
        var bibleText = StoryBibleService.BuildCoreBibleTextForTokenEstimate(novel, includeResolvedForeshadowing: false);
        var bibleTokens = OllamaClient.EstimateRawTextTokenCount(bibleText, modelName);

        // Draft.Prompt includes StyleGuide a second time in the top writing rules block
        if (!string.IsNullOrWhiteSpace(novel.Bible.StyleGuide))
        {
            bibleTokens += OllamaClient.EstimateRawTextTokenCount(novel.Bible.StyleGuide, modelName);
        }

        if (consultationSession is not null)
        {
            var conceptText = BuildConfirmedConceptExtraText(consultationSession.Concept);
            var conceptTokens = OllamaClient.EstimateRawTextTokenCount(conceptText, modelName);
            bibleTokens = Math.Max(bibleTokens, conceptTokens);
        }

        return bibleTokens;
    }

    private static string BuildConfirmedConceptExtraText(NovelConceptDocument concept)
    {
        var sb = new StringBuilder();
        if (concept.WorldSetting.IsConfirmed && !string.IsNullOrWhiteSpace(concept.WorldSetting.Value))
            sb.AppendLine(concept.WorldSetting.Value);
        if (concept.StyleGuide.IsConfirmed && !string.IsNullOrWhiteSpace(concept.StyleGuide.Value))
            sb.AppendLine(concept.StyleGuide.Value);
        if (concept.Synopsis.IsConfirmed && !string.IsNullOrWhiteSpace(concept.Synopsis.Value))
            sb.AppendLine(concept.Synopsis.Value);
        if (concept.EndingPlan.IsConfirmed && !string.IsNullOrWhiteSpace(concept.EndingPlan.Value))
            sb.AppendLine(concept.EndingPlan.Value);
        foreach (var c in concept.Characters.Where(x => x.IsConfirmed))
            sb.AppendLine($"{c.Name} {c.Role} {c.Appearance} {c.Personality} {c.SpeechStyle} {c.Abilities} {c.Notes}");
        foreach (var l in concept.LoreEntries.Where(x => x.IsConfirmed))
            sb.AppendLine($"{l.Name} {l.Summary} {l.Details}");
        foreach (var f in concept.Foreshadowings.Where(x => x.IsConfirmed))
            sb.AppendLine($"{f.Title} {f.Description} {f.PlannedPayoffPoint}");
        return sb.ToString();
    }

    private static bool IsCjkLanguage(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return true;
        return code.StartsWith("ja", StringComparison.OrdinalIgnoreCase)
               || code.StartsWith("zh", StringComparison.OrdinalIgnoreCase)
               || code.StartsWith("ko", StringComparison.OrdinalIgnoreCase);
    }
}
