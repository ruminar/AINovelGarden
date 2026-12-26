using System.Text.Json.Serialization;

namespace AINovelGarden.Models;

public enum TextAiProviderKind
{
    AntigravityCli,
    Ollama,
    GeminiApi
}

public enum ImageAiProviderKind
{
    AntigravityCliNanoBanana,
    GeminiApiNanobanana,
    OfflinePlaceholder
}

public enum NovelFontFamilyKind
{
    Mincho,
    Gothic
}

public enum AppThemeMode
{
    Light,
    Dark,
    System
}

public enum ExportIndentMode
{
    AutoByFormat,
    Horizontal,
    Vertical,
    PreserveOriginal
}

public sealed class ParagraphIndentSettings
{
    public bool HorizontalIndentFirstChar { get; set; } = true;
    public bool HorizontalIndentDialogue { get; set; } = false;
    public bool VerticalIndentFirstChar { get; set; } = true;
    public bool VerticalIndentDialogue { get; set; } = false;

    public ParagraphIndentSettings Clone() => new()
    {
        HorizontalIndentFirstChar = HorizontalIndentFirstChar,
        HorizontalIndentDialogue = HorizontalIndentDialogue,
        VerticalIndentFirstChar = VerticalIndentFirstChar,
        VerticalIndentDialogue = VerticalIndentDialogue
    };
}

public sealed class PanelWidths
{
    public double? NovelExplorer { get; set; }
    public double? EditorAiPane { get; set; }
    public double? BibleCharactersList { get; set; }
    public double? BibleLoreList { get; set; }
    public double? BibleForeshadowingList { get; set; }
    public double? IllustrationList { get; set; }
    public double? IllustrationPreview { get; set; }
    public double? PreviewExportPane { get; set; }
    public double? ReferenceAssetDetails { get; set; }
    public double? ConsultationPane { get; set; }
    public double? ConsultationProposalsHeight { get; set; }
    public double? PlotGrowthPane { get; set; }
    public double? PlotGrowthChatHeight { get; set; }
    public double? RevisionRightPane { get; set; }
    public double? RevisionInstructionHeight { get; set; }
}

public sealed class TreeNavigationState
{
    public bool HasSavedState { get; set; }
    public List<string> HiddenNovelIds { get; set; } = [];
    public List<string> ExpandedNodeKeys { get; set; } = [];
    public List<string> NovelDisplayOrderIds { get; set; } = [];
    public Dictionary<string, string> LastEpisodeIdByNovel { get; set; } = [];
    public Dictionary<string, string> LastEpisodeIdByChapter { get; set; } = [];
    public string? LastStandaloneEpisodeId { get; set; }
    public string? SelectedNodeKey { get; set; }
    public string LastNovelScopeTab { get; set; } = "Consultation";
    public string LastEpisodeScopeTab { get; set; } = "Writing";
}

public sealed class AppSettings
{
    private PanelWidths _panelWidths = new();
    private ParagraphIndentSettings _paragraphIndent = new();
    private TreeNavigationState _treeNavigation = new();

    public PanelWidths PanelWidths
    {
        get => _panelWidths;
        set => _panelWidths = value ?? new();
    }

    public ParagraphIndentSettings ParagraphIndent
    {
        get => _paragraphIndent;
        set => _paragraphIndent = value ?? new();
    }

    public TreeNavigationState TreeNavigation
    {
        get => _treeNavigation;
        set => _treeNavigation = value ?? new();
    }

    [JsonConverter(typeof(JsonStringEnumConverter<ExportIndentMode>))]
    public ExportIndentMode ExportIndentMode { get; set; } = ExportIndentMode.AutoByFormat;

    public int SchemaVersion { get; set; } = 1;

    [JsonConverter(typeof(JsonStringEnumConverter<TextAiProviderKind>))]
    public TextAiProviderKind TextAiProvider { get; set; } = TextAiProviderKind.AntigravityCli;

    /// <summary>
    /// Executable name or full path for Antigravity CLI (default: "agy", auto-detects %LOCALAPPDATA%\agy\bin\agy.exe).
    /// </summary>
    public string AntigravityCliExecutable { get; set; } = "agy";

    /// <summary>
    /// Optional model slug for Antigravity CLI (--model). Leave blank for CLI default.
    /// </summary>
    public string AntigravityCliModel { get; set; } = string.Empty;

    /// <summary>
    /// Optional reasoning effort for Antigravity CLI (--effort: low|medium|high|xhigh|max).
    /// </summary>
    public string AntigravityCliEffort { get; set; } = string.Empty;

    /// <summary>
    /// Optional extra CLI flags appended when invoking Antigravity CLI.
    /// </summary>
    public string AntigravityCliExtraArgs { get; set; } = string.Empty;

    /// <summary>
    /// Optional model slug for Antigravity CLI when invoking built-in Nano Banana image generation.
    /// </summary>
    public string AntigravityImageCliModel { get; set; } = string.Empty;

    /// <summary>
    /// Model name used ONLY when the user explicitly selects GeminiApi (pay-as-you-go).
    /// </summary>
    public string GeminiApiTextModel { get; set; } = "gemini-2.5-flash";

    public const string DefaultOllamaBaseUrl = "http://localhost:11434";
    public const int DefaultOllamaTimeoutSeconds = 300;
    public const int DefaultOllamaFallbackContextLength = 4096;

    /// <summary>
    /// Ollama server base URL (supports localhost and LAN hosts, e.g. http://192.168.1.50:11434).
    /// </summary>
    public string OllamaBaseUrl { get; set; } = DefaultOllamaBaseUrl;

    /// <summary>
    /// Selected Ollama model tag (e.g. qwen2.5:14b, gemma3:12b).
    /// </summary>
    public string OllamaModel { get; set; } = string.Empty;

    /// <summary>
    /// Optional context window size (num_ctx). Null uses the model/Ollama default.
    /// </summary>
    public int? OllamaContextLength { get; set; }

    /// <summary>
    /// Optional sampling temperature. Null uses the model default.
    /// </summary>
    public double? OllamaTemperature { get; set; }

    /// <summary>
    /// Optional nucleus sampling top_p. Null uses the model default.
    /// </summary>
    public double? OllamaTopP { get; set; }

    /// <summary>
    /// Optional max generated tokens (num_predict). Null uses the model default.
    /// </summary>
    public int? OllamaMaxTokens { get; set; }

    /// <summary>
    /// Optional timeout in seconds for Ollama requests. Null uses DefaultOllamaTimeoutSeconds (300s).
    /// </summary>
    public int? OllamaTimeoutSeconds { get; set; }

    /// <summary>
    /// Optional keep_alive duration sent to Ollama (e.g. "5m" or "0" to unload from VRAM). Null uses Ollama default.
    /// Also prepares for VRAM handoff in future batch/ComfyUI workflows.
    /// </summary>
    public string? OllamaKeepAlive { get; set; }

    public int AiTimeoutSeconds { get; set; } = 240;

    [JsonConverter(typeof(JsonStringEnumConverter<ImageAiProviderKind>))]
    public ImageAiProviderKind ImageAiProvider { get; set; } = ImageAiProviderKind.AntigravityCliNanoBanana;

    /// <summary>
    /// Nano Banana REST API model identifier used ONLY when the user explicitly selects GeminiApiNanobanana.
    /// </summary>
    public string NanoBananaApiModel { get; set; } = "gemini-3.1-flash-image-preview";

    /// <summary>
    /// Optional custom command template for advanced image generation workflows.
    /// Supported placeholders: {promptFile}, {outputDir}, {outputFile}, {aspectRatio}, {refArgs}.
    /// </summary>
    public string NanoBananaCustomCommandTemplate { get; set; } = string.Empty;

    /// <summary>
    /// Directory path to ComfyUI-WorkflowDispatcher's data folder (local absolute path or UNC path).
    /// Non-exclusive with Nano Banana; both engines can be used freely per illustration.
    /// </summary>
    public string ComfyUiDispatcherDataDirectory { get; set; } = string.Empty;

    /// <summary>
    /// Optional AINovelGarden data root path as seen from the ComfyUI host (e.g. \\NOVEL-PC\NovelData or /mnt/noveldata).
    /// Leave blank when ComfyUI runs on the same PC as AINovelGarden.
    /// </summary>
    public string ComfyUiRemoteDataRootPath { get; set; } = string.Empty;

    private int _comfyUiDefaultDispatchCount = 1;
    /// <summary>
    /// Default number of WorkflowDispatcher instruction files enqueued per ComfyUI dispatch action (1-20).
    /// Actual generated image count per instruction depends on the ComfyUI workflow's batch settings.
    /// </summary>
    public int ComfyUiDefaultDispatchCount
    {
        get => _comfyUiDefaultDispatchCount;
        set => _comfyUiDefaultDispatchCount = Math.Clamp(value, 1, 20);
    }

    /// <summary>
    /// When true, "Propose Illustrations" asks the LLM to also output an English comfyUiPrompt per proposal in the same call.
    /// </summary>
    public bool GenerateComfyUiPromptOnIllustrationProposal { get; set; }

    public string DefaultAuthor { get; set; } = string.Empty;

    public string DefaultGenre { get; set; } = string.Empty;

    public string DefaultSynopsis { get; set; } = string.Empty;

    public string DefaultWorldSetting { get; set; } = string.Empty;

    public string DefaultNovelStyle { get; set; } = "三人称一元視点・情景描写と心理描写を大切にした自然な小説文体";

    private int _defaultEpisodeWordCount = 3000;
    public int DefaultEpisodeWordCount
    {
        get => _defaultEpisodeWordCount;
        set => _defaultEpisodeWordCount = Math.Clamp(value, 300, 30000);
    }

    public string DefaultArtStyleHint { get; set; } = "繊細な光と色彩のライトノベル・文芸挿絵風、豊かな背景描写、物語の情緒が伝わる構図";

    public const double MinEditorFontSize = 10.0;
    public const double MaxEditorFontSize = 36.0;
    public const double DefaultEditorFontSize = 15.0;

    public const double MinPreviewFontSize = 11.0;
    public const double MaxPreviewFontSize = 36.0;
    public const double DefaultPreviewFontSize = 17.0;

    public const double MinConsultationFontSize = 10.0;
    public const double MaxConsultationFontSize = 28.0;
    public const double DefaultConsultationFontSize = 13.0;

    private double _editorFontSize = DefaultEditorFontSize;
    private double _previewFontSize = DefaultPreviewFontSize;
    private double _consultationFontSize = DefaultConsultationFontSize;

    [JsonConverter(typeof(JsonStringEnumConverter<NovelFontFamilyKind>))]
    public NovelFontFamilyKind BodyFontFamily { get; set; } = NovelFontFamilyKind.Mincho;

    [JsonConverter(typeof(JsonStringEnumConverter<AppThemeMode>))]
    public AppThemeMode ThemeMode { get; set; } = AppThemeMode.System;

    /// <summary>
    /// UI and synchronized AI generation language setting ("system" or a supported language code such as "ja", "en", "zh-CN").
    /// </summary>
    public string UiLanguage { get; set; } = "system";

    public double EditorFontSize
    {
        get => _editorFontSize;
        set => _editorFontSize = ClampFontSize(value, MinEditorFontSize, MaxEditorFontSize, DefaultEditorFontSize);
    }

    public double PreviewFontSize
    {
        get => _previewFontSize;
        set => _previewFontSize = ClampFontSize(value, MinPreviewFontSize, MaxPreviewFontSize, DefaultPreviewFontSize);
    }

    public double ConsultationFontSize
    {
        get => _consultationFontSize;
        set => _consultationFontSize = ClampFontSize(value, MinConsultationFontSize, MaxConsultationFontSize, DefaultConsultationFontSize);
    }

    public static double ClampFontSize(double value, double min, double max, double fallback) =>
        double.IsFinite(value) ? Math.Round(Math.Clamp(value, min, max), 1) : fallback;

    public bool AutoExportPreviewOnSave { get; set; } = true;

    public bool PreviewVerticalWriting { get; set; }

    public bool CheckUpdatesOnStartup { get; set; } = true;
}
