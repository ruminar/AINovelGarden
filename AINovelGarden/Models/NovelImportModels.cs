namespace AINovelGarden.Models;

public enum ImportSourceFormat
{
    Auto,
    PlainText,
    AozoraBunko,
    Markdown,
    Html
}

public enum ImportEncodingOption
{
    Auto,
    Utf8,
    ShiftJis,
    Utf16Le,
    EucJp
}

public enum ImportSplitMode
{
    AutoChaptersAndEpisodes,
    AutoEpisodesSingleChapter,
    SingleEpisodeNoSplit,
    CustomDelimiter
}

public enum ImportDestinationKind
{
    NewNovel,
    ExistingNovel,
    ExistingChapter,
    ExistingNovelUncategorized,
    StandaloneEpisodes
}

/// <summary>
/// Captures the exact right-clicked Explorer Tree target used to initialize the import destination.
/// </summary>
public sealed class ImportDestinationContext
{
    public ImportDestinationKind Kind { get; init; } = ImportDestinationKind.NewNovel;
    public string? TargetNovelId { get; init; }
    public string? TargetChapterId { get; init; }
    public string TargetDisplayLabel { get; init; } = string.Empty;
}

public sealed class NovelImportOptions
{
    public ImportEncodingOption EncodingOption { get; set; } = ImportEncodingOption.Auto;
    public ImportSourceFormat FormatOption { get; set; } = ImportSourceFormat.Auto;
    public ImportSplitMode SplitMode { get; set; } = ImportSplitMode.AutoChaptersAndEpisodes;
    public string CustomDelimiter { get; set; } = string.Empty;
    public bool UseRegexDelimiter { get; set; }
    public bool StripAozoraHeaderAndFooter { get; set; } = true;
    public bool CleanAozoraLayoutNotes { get; set; } = true;
    public bool InitialLockAllParagraphs { get; set; } = true;
}

public sealed class ImportedEpisodeDraft
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public bool IsIncluded { get; set; } = true;
    public string ChapterTitle { get; set; } = string.Empty;
    public string EpisodeTitle { get; set; } = string.Empty;
    public string BodyText { get; set; } = string.Empty;
    public string SourceFileName { get; set; } = string.Empty;
    public int ReadableCharCount { get; set; }
    public int RubyCount { get; set; }
}

public sealed class NovelImportPreview
{
    public List<string> SourceFilePaths { get; init; } = [];
    public string? SourceUrl { get; set; }
    public bool IsMultiSource { get; set; }
    public bool IsMultiFileMode => IsMultiSource || SourceFilePaths.Count > 1;
    public string DetectedEncodingName { get; set; } = "UTF-8";
    public ImportSourceFormat DetectedFormat { get; set; } = ImportSourceFormat.PlainText;
    public string ExtractedTitle { get; set; } = string.Empty;
    public string ExtractedAuthor { get; set; } = string.Empty;
    public List<ImportedEpisodeDraft> Episodes { get; set; } = [];
    public List<string> Warnings { get; set; } = [];
}

public sealed class NovelImportExecutionResult
{
    public bool Success { get; init; }
    public ImportDestinationKind DestinationKind { get; init; }
    public NovelProject? TargetNovel { get; init; }
    public bool CreatedNewNovel { get; init; }
    public List<NovelChapter> AddedChapters { get; init; } = [];
    public List<NovelEpisode> ImportedEpisodes { get; init; } = [];
    public string? ErrorMessage { get; init; }

    public static NovelImportExecutionResult Failed(string error) => new()
    {
        Success = false,
        ErrorMessage = error
    };
}
