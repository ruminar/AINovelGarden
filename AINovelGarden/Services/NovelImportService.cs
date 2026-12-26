using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using AINovelGarden.Models;

namespace AINovelGarden.Services;

/// <summary>
/// Read-only external novel parser and transactional importer supporting:
/// - Plain text (UTF-8 / Shift_JIS / CP932 / UTF-16 / EUC-JP)
/// - Aozora Bunko notation (header/footer stripping, heading &amp; page-break detection, ruby preservation)
/// - Markdown (YAML front matter, #/##/### heading hierarchy, HTML &lt;ruby&gt; -> Aozora ruby conversion)
/// - Single-file auto/custom splitting and multi-file (1 file = 1 episode) natural-order import
/// - Never writes to or modifies any source file.
/// </summary>
public static partial class NovelImportService
{
    private static readonly object EncodingRegistrationLock = new();
    private static bool _codePagesRegistered;

    static NovelImportService()
    {
        EnsureCodePagesRegistered();
    }

    public static void EnsureCodePagesRegistered()
    {
        if (_codePagesRegistered) return;
        lock (EncodingRegistrationLock)
        {
            if (!_codePagesRegistered)
            {
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                _codePagesRegistered = true;
            }
        }
    }

    // ──────────────────────────────────────────────
    //  Encoding Detection & Read-Only File Reading
    // ──────────────────────────────────────────────

    public static (string Text, string EncodingName) ReadFileReadOnly(
        string filePath,
        ImportEncodingOption encodingOption = ImportEncodingOption.Auto)
    {
        EnsureCodePagesRegistered();

        byte[] bytes;
        using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            bytes = new byte[fs.Length];
            var offset = 0;
            while (offset < bytes.Length)
            {
                var read = fs.Read(bytes, offset, bytes.Length - offset);
                if (read == 0) break;
                offset += read;
            }
        }

        return DecodeBytes(bytes, encodingOption);
    }

    public static (string Text, string EncodingName) DecodeBytes(
        byte[] bytes,
        ImportEncodingOption encodingOption = ImportEncodingOption.Auto,
        string? httpCharsetHint = null)
    {
        EnsureCodePagesRegistered();

        if (bytes.Length == 0)
        {
            return (string.Empty, "UTF-8");
        }

        if (encodingOption != ImportEncodingOption.Auto)
        {
            return encodingOption switch
            {
                ImportEncodingOption.Utf8 => (StripUtf8Bom(Encoding.UTF8.GetString(bytes)), "UTF-8"),
                ImportEncodingOption.ShiftJis => (Encoding.GetEncoding(932).GetString(bytes), "Shift_JIS (CP932)"),
                ImportEncodingOption.Utf16Le => (StripBomChar(Encoding.Unicode.GetString(bytes)), "UTF-16 LE"),
                ImportEncodingOption.EucJp => (Encoding.GetEncoding(51932).GetString(bytes), "EUC-JP"),
                _ => (StripUtf8Bom(Encoding.UTF8.GetString(bytes)), "UTF-8")
            };
        }

        // 1. Check BOMs
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            return (Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3), "UTF-8 (BOM)");
        }
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            return (Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2), "UTF-16 LE");
        }
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            return (Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2), "UTF-16 BE");
        }

        // 2. Inspect HTML/XML declared charset or HTTP Content-Type charset
        var declaredCharset = NovelHtmlImportParser.DetectDeclaredHtmlCharset(bytes, httpCharsetHint);

        // 3. Strict UTF-8 check (rejects any invalid UTF-8 byte sequence)
        string? validUtf8 = null;
        try
        {
            var strictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
            var candidate = strictUtf8.GetString(bytes);
            if (!candidate.Contains('\0'))
            {
                validUtf8 = candidate;
            }
        }
        catch (DecoderFallbackException)
        {
            // Not valid UTF-8
        }

        if (!string.IsNullOrWhiteSpace(declaredCharset) &&
            TryResolveDeclaredEncoding(declaredCharset, out var declaredEnc, out var declaredLabel))
        {
            var isDeclaredUtf8 = declaredEnc.CodePage == Encoding.UTF8.CodePage;
            if (isDeclaredUtf8 && validUtf8 is not null)
            {
                return (validUtf8, "UTF-8");
            }
            if (!isDeclaredUtf8)
            {
                var declaredText = declaredEnc.GetString(bytes);
                if (validUtf8 is null)
                {
                    return (declaredText, declaredLabel);
                }

                // If bytes happen to be valid UTF-8 (e.g., locally re-saved UTF-8 HTML with stale Shift_JIS header),
                // compare Japanese text scores to avoid mojibake.
                if (ScoreJapaneseDecodedText(declaredText) >= ScoreJapaneseDecodedText(validUtf8))
                {
                    return (declaredText, declaredLabel);
                }
            }
        }

        if (validUtf8 is not null)
        {
            return (validUtf8, "UTF-8");
        }

        // 4. Score Shift_JIS (CP932) vs EUC-JP
        var sjisEnc = Encoding.GetEncoding(932, EncoderFallback.ReplacementFallback, DecoderFallback.ReplacementFallback);
        var eucEnc = Encoding.GetEncoding(51932, EncoderFallback.ReplacementFallback, DecoderFallback.ReplacementFallback);
        var sjisText = sjisEnc.GetString(bytes);
        var eucText = eucEnc.GetString(bytes);

        var sjisScore = ScoreJapaneseDecodedText(sjisText);
        var eucScore = ScoreJapaneseDecodedText(eucText);

        return eucScore > sjisScore + 5
            ? (eucText, "EUC-JP")
            : (sjisText, "Shift_JIS (CP932)");
    }

    private static bool TryResolveDeclaredEncoding(string charsetName, out Encoding encoding, out string displayLabel)
    {
        var key = charsetName.Trim().ToLowerInvariant();
        switch (key)
        {
            case "utf-8":
            case "utf8":
                encoding = Encoding.UTF8;
                displayLabel = "UTF-8";
                return true;
            case "shift_jis":
            case "shift-jis":
            case "sjis":
            case "x-sjis":
            case "ms932":
            case "windows-31j":
            case "cp932":
                encoding = Encoding.GetEncoding(932, EncoderFallback.ReplacementFallback, DecoderFallback.ReplacementFallback);
                displayLabel = "Shift_JIS (CP932)";
                return true;
            case "euc-jp":
            case "euc_jp":
            case "x-euc-jp":
                encoding = Encoding.GetEncoding(51932, EncoderFallback.ReplacementFallback, DecoderFallback.ReplacementFallback);
                displayLabel = "EUC-JP";
                return true;
            case "utf-16":
            case "utf-16le":
                encoding = Encoding.Unicode;
                displayLabel = "UTF-16 LE";
                return true;
            case "utf-16be":
                encoding = Encoding.BigEndianUnicode;
                displayLabel = "UTF-16 BE";
                return true;
            default:
                try
                {
                    encoding = Encoding.GetEncoding(key);
                    displayLabel = charsetName.Trim();
                    return true;
                }
                catch
                {
                    encoding = Encoding.UTF8;
                    displayLabel = "UTF-8";
                    return false;
                }
        }
    }

    private static int ScoreJapaneseDecodedText(string text)
    {
        var score = 0;
        var limit = Math.Min(text.Length, 16000);
        for (var i = 0; i < limit; i++)
        {
            var ch = text[i];
            if (ch == '\uFFFD')
            {
                score -= 40;
            }
            else if (ch is >= '\u3040' and <= '\u309F') // Hiragana (strongest Japanese signal)
            {
                score += 4;
            }
            else if (ch is >= '\u30A0' and <= '\u30FF') // Katakana
            {
                score += 3;
            }
            else if (ch is '。' or '、' or '「' or '」' or '『' or '』' or '《' or '》' or '｜' or '　')
            {
                score += 4;
            }
            else if (ch is >= '\u4E00' and <= '\u9FFF') // Common CJK kanji
            {
                score += 2;
            }
            else if (ch < 0x20 && ch is not ('\r' or '\n' or '\t'))
            {
                score -= 20;
            }
            else if (ch is >= '\uFF61' and <= '\uFF9F') // Half-width katakana (often mojibake in EUC-JP)
            {
                score -= 2;
            }
        }
        return score;
    }

    private static string StripUtf8Bom(string s) => s.Length > 0 && s[0] == '\uFEFF' ? s[1..] : s;
    private static string StripBomChar(string s) => s.Length > 0 && s[0] == '\uFEFF' ? s[1..] : s;

    // ──────────────────────────────────────────────
    //  Format Detection & Preview Generation
    // ──────────────────────────────────────────────

    public static ImportSourceFormat DetectFormat(string filePath, string text)
    {
        if (NovelHtmlImportParser.LooksLikeHtmlDocument(filePath, text))
        {
            return ImportSourceFormat.Html;
        }

        var ext = Path.GetExtension(filePath);
        if (ext.Equals(".md", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".markdown", StringComparison.OrdinalIgnoreCase))
        {
            return ImportSourceFormat.Markdown;
        }

        var normalized = ParagraphLockDocument.NormalizeLineEndings(text);

        // Strong Aozora Bunko signals
        if (AozoraNoteRegex().IsMatch(normalized) ||
            AozoraDashBarRegex().IsMatch(normalized) ||
            AozoraColophonLineRegex().IsMatch(normalized))
        {
            return ImportSourceFormat.AozoraBunko;
        }

        // Strong Markdown signals
        if (normalized.StartsWith("---\n", StringComparison.Ordinal) ||
            MarkdownHeadingLineRegex().IsMatch(normalized) ||
            HtmlRubyRegex().IsMatch(normalized))
        {
            return ImportSourceFormat.Markdown;
        }

        return ImportSourceFormat.PlainText;
    }

    private const int MaxZipEntriesToScan = 200;
    private const long MaxZipSingleEntryBytes = 20L * 1024 * 1024;
    private const long MaxZipTotalUncompressedBytes = 50L * 1024 * 1024;

    private static readonly HashSet<string> SupportedZipEntryExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".markdown", ".html", ".htm", ".xhtml"
    };

    private sealed record InMemoryImportEntry(string FileName, byte[] RawBytes, string? HttpCharsetHint = null);

    public static bool IsZipArchiveBytes(byte[]? bytes) =>
        bytes is not null &&
        bytes.Length >= 4 &&
        bytes[0] == 0x50 &&
        bytes[1] == 0x4B &&
        (bytes[2] == 0x03 || bytes[2] == 0x05 || bytes[2] == 0x07) &&
        (bytes[3] == 0x04 || bytes[3] == 0x06 || bytes[3] == 0x08);

    public static bool IsZipFilePath(string? path) =>
        !string.IsNullOrWhiteSpace(path) &&
        Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase);

    private static byte[] ReadAllBytesReadOnly(string filePath)
    {
        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var bytes = new byte[fs.Length];
        var offset = 0;
        while (offset < bytes.Length)
        {
            var read = fs.Read(bytes, offset, bytes.Length - offset);
            if (read == 0) break;
            offset += read;
        }
        return bytes;
    }

    private static List<InMemoryImportEntry> ExtractSupportedEntriesFromZipBytes(byte[] zipBytes)
    {
        EnsureCodePagesRegistered();
        var loc = LocalizationService.Instance;

        using var ms = new MemoryStream(zipBytes, writable: false);
        // CP932 fallback is used by ZipArchive ONLY when the ZIP entry lacks the UTF-8 filename flag (common in Aozora/Windows ZIPs)
        using var archive = new ZipArchive(ms, ZipArchiveMode.Read, leaveOpen: false, entryNameEncoding: Encoding.GetEncoding(932));

        var entries = new List<InMemoryImportEntry>();
        long totalReadBytes = 0;
        var scannedCount = 0;

        foreach (var entry in archive.Entries)
        {
            if (++scannedCount > MaxZipEntriesToScan)
            {
                break;
            }

            // Skip directory entries and macOS resource fork metadata
            if (string.IsNullOrEmpty(entry.Name)) continue;
            var fullNameNormalized = entry.FullName.Replace('\\', '/');
            if (fullNameNormalized.StartsWith("__MACOSX/", StringComparison.OrdinalIgnoreCase) ||
                fullNameNormalized.Contains("/__MACOSX/", StringComparison.OrdinalIgnoreCase) ||
                entry.Name.StartsWith("._", StringComparison.Ordinal))
            {
                continue;
            }

            var ext = Path.GetExtension(entry.Name);
            if (!SupportedZipEntryExtensions.Contains(ext))
            {
                continue;
            }

            if (entry.Length > MaxZipSingleEntryBytes)
            {
                throw new InvalidOperationException(loc.Get("Import.Error.ZipTooLarge"));
            }

            using var entryStream = entry.Open();
            using var entryBuffer = new MemoryStream();
            var chunk = new byte[16384];
            int read;
            long entryReadBytes = 0;
            while ((read = entryStream.Read(chunk, 0, chunk.Length)) > 0)
            {
                entryReadBytes += read;
                totalReadBytes += read;
                if (entryReadBytes > MaxZipSingleEntryBytes || totalReadBytes > MaxZipTotalUncompressedBytes)
                {
                    throw new InvalidOperationException(loc.Get("Import.Error.ZipTooLarge"));
                }
                entryBuffer.Write(chunk, 0, read);
            }

            entries.Add(new InMemoryImportEntry(entry.Name, entryBuffer.ToArray()));
        }

        if (entries.Count == 0)
        {
            throw new InvalidOperationException(loc.Get("Import.Error.ZipNoSupportedFiles"));
        }

        return entries
            .OrderBy(e => e.FileName, NaturalStringComparer.Instance)
            .ToList();
    }

    private static NovelImportPreview BuildPreviewFromInMemoryEntries(
        IReadOnlyList<InMemoryImportEntry> entries,
        string containerFallbackTitle,
        NovelImportOptions options,
        string? sourceUrl = null)
    {
        var loc = LocalizationService.Instance;
        if (entries.Count == 0)
        {
            return new NovelImportPreview { SourceUrl = sourceUrl };
        }

        if (entries.Count == 1)
        {
            var only = entries[0];
            var (rawText, encName) = DecodeBytes(only.RawBytes, options.EncodingOption, only.HttpCharsetHint);
            var single = ParseSingleText(rawText, only.FileName, encName, options);
            single.SourceUrl = sourceUrl;
            single.IsMultiSource = false;
            return single;
        }

        var encodings = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var formats = new List<ImportSourceFormat>();
        var drafts = new List<ImportedEpisodeDraft>();
        var warnings = new List<string>();
        var extractedAuthor = string.Empty;

        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            var (rawText, encName) = DecodeBytes(entry.RawBytes, options.EncodingOption, entry.HttpCharsetHint);
            encodings.Add(encName);

            var fileOptions = new NovelImportOptions
            {
                EncodingOption = options.EncodingOption,
                FormatOption = options.FormatOption,
                SplitMode = ImportSplitMode.SingleEpisodeNoSplit,
                StripAozoraHeaderAndFooter = options.StripAozoraHeaderAndFooter,
                CleanAozoraLayoutNotes = options.CleanAozoraLayoutNotes,
                InitialLockAllParagraphs = options.InitialLockAllParagraphs
            };

            var single = ParseSingleText(rawText, entry.FileName, encName, fileOptions);
            formats.Add(single.DetectedFormat);

            if (string.IsNullOrWhiteSpace(extractedAuthor) && !string.IsNullOrWhiteSpace(single.ExtractedAuthor))
            {
                extractedAuthor = single.ExtractedAuthor;
            }

            var epTitle = !string.IsNullOrWhiteSpace(single.ExtractedTitle)
                ? single.ExtractedTitle
                : Path.GetFileNameWithoutExtension(entry.FileName);
            var body = single.Episodes.Count > 0 ? single.Episodes[0].BodyText : string.Empty;
            drafts.Add(CreateDraft(
                chapterTitle: string.Empty,
                episodeTitle: string.IsNullOrWhiteSpace(epTitle) ? loc.Format("Common.EpisodeNumberLabel", i + 1) : epTitle,
                bodyText: body,
                sourceFileName: entry.FileName));
        }

        var novelTitle = string.IsNullOrWhiteSpace(containerFallbackTitle)
            ? Path.GetFileNameWithoutExtension(entries[0].FileName)
            : containerFallbackTitle;

        return new NovelImportPreview
        {
            SourceUrl = sourceUrl,
            IsMultiSource = true,
            DetectedEncodingName = encodings.Count == 1 ? encodings.First() : string.Join(" / ", encodings),
            DetectedFormat = formats.GroupBy(f => f).OrderByDescending(g => g.Count()).First().Key,
            ExtractedTitle = novelTitle,
            ExtractedAuthor = extractedAuthor,
            Episodes = drafts,
            Warnings = warnings
        };
    }

    /// <summary>
    /// Decodes and parses raw bytes (e.g., fetched statically from an HTTP/HTTPS URL or read from disk),
    /// transparently unwrapping ZIP archives in memory (such as Aozora Bunko ruby ZIP packages).
    /// </summary>
    public static NovelImportPreview ParseBytes(
        byte[] rawBytes,
        string fileName,
        NovelImportOptions options,
        string? httpCharsetHint = null,
        string? sourceUrl = null)
    {
        if (IsZipFilePath(fileName) || IsZipArchiveBytes(rawBytes))
        {
            var zipEntries = ExtractSupportedEntriesFromZipBytes(rawBytes);
            var fallbackTitle = Path.GetFileNameWithoutExtension(fileName);
            return BuildPreviewFromInMemoryEntries(zipEntries, fallbackTitle, options, sourceUrl);
        }

        var (rawText, encName) = DecodeBytes(rawBytes, options.EncodingOption, httpCharsetHint);
        var preview = ParseSingleText(rawText, fileName, encName, options);
        preview.SourceUrl = sourceUrl;
        return preview;
    }

    public static NovelImportPreview BuildPreview(
        IReadOnlyList<string> filePaths,
        NovelImportOptions options)
    {
        if (filePaths.Count == 0)
        {
            return new NovelImportPreview();
        }

        var sortedPaths = filePaths
            .Where(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p))
            .OrderBy(p => Path.GetFileName(p), NaturalStringComparer.Instance)
            .ToList();

        if (sortedPaths.Count == 0)
        {
            return new NovelImportPreview();
        }

        if (sortedPaths.Any(IsZipFilePath))
        {
            var expandedEntries = new List<InMemoryImportEntry>();
            foreach (var path in sortedPaths)
            {
                var bytes = ReadAllBytesReadOnly(path);
                if (IsZipFilePath(path) || IsZipArchiveBytes(bytes))
                {
                    expandedEntries.AddRange(ExtractSupportedEntriesFromZipBytes(bytes));
                }
                else
                {
                    expandedEntries.Add(new InMemoryImportEntry(Path.GetFileName(path), bytes));
                }
            }

            var containerTitle = sortedPaths.Count == 1
                ? Path.GetFileNameWithoutExtension(sortedPaths[0])
                : (Path.GetFileName(Path.GetDirectoryName(sortedPaths[0]) ?? string.Empty) ?? string.Empty);

            var zipPreview = BuildPreviewFromInMemoryEntries(expandedEntries, containerTitle, options);
            zipPreview.SourceFilePaths.AddRange(sortedPaths);
            return zipPreview;
        }

        if (sortedPaths.Count == 1)
        {
            var path = sortedPaths[0];
            var bytes = ReadAllBytesReadOnly(path);
            if (IsZipArchiveBytes(bytes))
            {
                var zipEntries = ExtractSupportedEntriesFromZipBytes(bytes);
                var zipPreview = BuildPreviewFromInMemoryEntries(zipEntries, Path.GetFileNameWithoutExtension(path), options);
                zipPreview.SourceFilePaths.Add(path);
                return zipPreview;
            }

            var (rawText, encName) = DecodeBytes(bytes, options.EncodingOption);
            var preview = ParseSingleText(rawText, Path.GetFileName(path), encName, options);
            preview.SourceFilePaths.Add(path);
            return preview;
        }

        return BuildMultiFilePreview(sortedPaths, options);
    }

    /// <summary>
    /// Pure in-memory parser for a single text document (unit-testable without disk IO).
    /// </summary>
    public static NovelImportPreview ParseSingleText(
        string rawText,
        string fileName,
        string detectedEncodingName,
        NovelImportOptions options)
    {
        var loc = LocalizationService.Instance;
        var normalized = ParagraphLockDocument.NormalizeLineEndings(rawText);
        var effectiveFormat = options.FormatOption == ImportSourceFormat.Auto
            ? DetectFormat(fileName, normalized)
            : options.FormatOption;

        var fallbackTitle = Path.GetFileNameWithoutExtension(fileName);
        if (string.IsNullOrWhiteSpace(fallbackTitle))
        {
            fallbackTitle = loc.Get("Common.UntitledNovel");
        }

        var preview = new NovelImportPreview
        {
            DetectedEncodingName = detectedEncodingName,
            DetectedFormat = effectiveFormat,
            ExtractedTitle = fallbackTitle,
            ExtractedAuthor = string.Empty
        };

        string preparedBody;
        switch (effectiveFormat)
        {
            case ImportSourceFormat.Html:
            {
                var extracted = NovelHtmlImportParser.ParseHtml(
                    normalized,
                    fallbackTitle,
                    options.StripAozoraHeaderAndFooter);
                preview.ExtractedTitle = extracted.Title;
                preview.ExtractedAuthor = extracted.Author;
                preparedBody = extracted.IntermediateBody;
                break;
            }

            case ImportSourceFormat.AozoraBunko:
                (preview.ExtractedTitle, preview.ExtractedAuthor, preparedBody) =
                    ExtractAozoraMetadataAndBody(normalized, fallbackTitle, options);
                break;

            case ImportSourceFormat.Markdown:
                (preview.ExtractedTitle, preview.ExtractedAuthor, preparedBody) =
                    ExtractMarkdownMetadataAndBody(normalized, fallbackTitle);
                break;

            default:
                (preview.ExtractedTitle, preview.ExtractedAuthor, preparedBody) =
                    ExtractPlainTextMetadataAndBody(normalized, fallbackTitle);
                break;
        }

        preview.Episodes = SplitIntoEpisodes(
            preparedBody,
            effectiveFormat,
            options,
            fileName,
            preview.ExtractedTitle,
            preview.Warnings);

        if (preview.Episodes.Count == 0)
        {
            var body = preparedBody.Trim();
            preview.Episodes.Add(CreateDraft(
                chapterTitle: string.Empty,
                episodeTitle: loc.Format("Common.EpisodeNumberLabel", 1),
                bodyText: body,
                sourceFileName: fileName));
        }

        return preview;
    }

    private static NovelImportPreview BuildMultiFilePreview(
        List<string> sortedPaths,
        NovelImportOptions options)
    {
        var loc = LocalizationService.Instance;
        var encodings = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var formats = new List<ImportSourceFormat>();
        var drafts = new List<ImportedEpisodeDraft>();
        var warnings = new List<string>();
        var extractedAuthor = string.Empty;

        // Infer novel title from parent directory name
        var parentDirName = Path.GetFileName(Path.GetDirectoryName(sortedPaths[0]) ?? string.Empty);
        var novelTitle = string.IsNullOrWhiteSpace(parentDirName)
            ? Path.GetFileNameWithoutExtension(sortedPaths[0])
            : parentDirName;

        for (var i = 0; i < sortedPaths.Count; i++)
        {
            var path = sortedPaths[i];
            var fileName = Path.GetFileName(path);
            var (rawText, encName) = ReadFileReadOnly(path, options.EncodingOption);
            encodings.Add(encName);

            var fileOptions = new NovelImportOptions
            {
                EncodingOption = options.EncodingOption,
                FormatOption = options.FormatOption,
                SplitMode = ImportSplitMode.SingleEpisodeNoSplit,
                StripAozoraHeaderAndFooter = options.StripAozoraHeaderAndFooter,
                CleanAozoraLayoutNotes = options.CleanAozoraLayoutNotes,
                InitialLockAllParagraphs = options.InitialLockAllParagraphs
            };

            var single = ParseSingleText(rawText, fileName, encName, fileOptions);
            formats.Add(single.DetectedFormat);

            if (string.IsNullOrWhiteSpace(extractedAuthor) && !string.IsNullOrWhiteSpace(single.ExtractedAuthor))
            {
                extractedAuthor = single.ExtractedAuthor;
            }

            var epTitle = !string.IsNullOrWhiteSpace(single.ExtractedTitle)
                ? single.ExtractedTitle
                : Path.GetFileNameWithoutExtension(fileName);
            var body = single.Episodes.Count > 0 ? single.Episodes[0].BodyText : string.Empty;
            drafts.Add(CreateDraft(
                chapterTitle: string.Empty,
                episodeTitle: string.IsNullOrWhiteSpace(epTitle) ? loc.Format("Common.EpisodeNumberLabel", i + 1) : epTitle,
                bodyText: body,
                sourceFileName: fileName));
        }

        var preview = new NovelImportPreview
        {
            DetectedEncodingName = encodings.Count == 1 ? encodings.First() : string.Join(" / ", encodings),
            DetectedFormat = formats.GroupBy(f => f).OrderByDescending(g => g.Count()).First().Key,
            ExtractedTitle = novelTitle,
            ExtractedAuthor = extractedAuthor,
            Episodes = drafts,
            Warnings = warnings
        };
        preview.SourceFilePaths.AddRange(sortedPaths);
        return preview;
    }

    // ──────────────────────────────────────────────
    //  Aozora Bunko Parser
    // ──────────────────────────────────────────────

    private static (string Title, string Author, string Body) ExtractAozoraMetadataAndBody(
        string normalized,
        string fallbackTitle,
        NovelImportOptions options)
    {
        var lines = normalized.Split('\n').ToList();
        var title = fallbackTitle;
        var author = string.Empty;
        var bodyStartIdx = 0;

        // 1. Detect Aozora '-------' explanatory block near the top
        var firstDashIdx = -1;
        var secondDashIdx = -1;
        var searchLimit = Math.Min(lines.Count, 45);
        for (var i = 0; i < searchLimit; i++)
        {
            if (AozoraDashBarRegex().IsMatch(lines[i]))
            {
                if (firstDashIdx < 0) firstDashIdx = i;
                else { secondDashIdx = i; break; }
            }
        }

        if (firstDashIdx >= 0 && secondDashIdx > firstDashIdx)
        {
            var headerLines = lines.Take(firstDashIdx)
                .Select(l => StripAozoraInlineNotesForHeading(l).Trim())
                .Where(l => !string.IsNullOrWhiteSpace(l))
                .ToList();

            if (headerLines.Count >= 1) title = headerLines[0];
            if (headerLines.Count >= 2) author = headerLines[1];

            bodyStartIdx = options.StripAozoraHeaderAndFooter ? secondDashIdx + 1 : firstDashIdx;
        }
        else
        {
            // No dashed guide block: check if leading 2 short non-empty lines followed by blank line look like Title + Author
            var idx = 0;
            while (idx < lines.Count && string.IsNullOrWhiteSpace(lines[idx])) idx++;
            var topLines = new List<(int Index, string Text)>();
            while (idx < lines.Count && !string.IsNullOrWhiteSpace(lines[idx]) && topLines.Count < 4)
            {
                topLines.Add((idx, lines[idx].Trim()));
                idx++;
            }

            if (topLines.Count is 1 or 2 &&
                idx < lines.Count &&
                string.IsNullOrWhiteSpace(lines[idx]) &&
                IsPlausibleHeaderLine(topLines[0].Text) &&
                (topLines.Count == 1 || IsPlausibleAuthorLine(topLines[1].Text)))
            {
                title = StripAozoraInlineNotesForHeading(topLines[0].Text).Trim();
                if (topLines.Count == 2)
                {
                    author = StripAuthorPrefix(StripAozoraInlineNotesForHeading(topLines[1].Text).Trim());
                }
                bodyStartIdx = idx + 1;
            }
        }

        // 2. Detect Aozora footer ('底本：' near the end)
        var bodyEndExclusive = lines.Count;
        if (options.StripAozoraHeaderAndFooter)
        {
            var footerSearchStart = Math.Max(bodyStartIdx, lines.Count - 80);
            for (var i = footerSearchStart; i < lines.Count; i++)
            {
                if (AozoraColophonLineRegex().IsMatch(lines[i]))
                {
                    bodyEndExclusive = i;
                    break;
                }
            }
        }

        var bodySlice = lines.Skip(bodyStartIdx).Take(Math.Max(0, bodyEndExclusive - bodyStartIdx)).ToList();
        while (bodySlice.Count > 0 && string.IsNullOrWhiteSpace(bodySlice[0])) bodySlice.RemoveAt(0);
        while (bodySlice.Count > 0 && string.IsNullOrWhiteSpace(bodySlice[^1])) bodySlice.RemoveAt(bodySlice.Count - 1);

        return (title, author, string.Join("\n", bodySlice));
    }

    private static string CleanAozoraBodyText(string body, bool cleanLayoutNotes)
    {
        var lines = ParagraphLockDocument.NormalizeLineEndings(body).Split('\n');
        var result = new List<string>(lines.Length);

        foreach (var rawLine in lines)
        {
            var line = rawLine;
            if (cleanLayoutNotes)
            {
                // Preserve emphasis dot notes if desired, or strip pure layout/typesetting directives while keeping ruby (｜...《...》)
                if (AozoraStandalonePageBreakRegex().IsMatch(line))
                {
                    result.Add("───");
                    continue;
                }

                line = AozoraLayoutOnlyNoteRegex().Replace(line, string.Empty);
                // Strip remaining pure typesetting bracket notes ［＃...］ except emphasis dots ［＃「...」に傍点］
                line = AozoraNonEmphasisNoteRegex().Replace(line, string.Empty);

                if (string.IsNullOrWhiteSpace(line) && !string.IsNullOrWhiteSpace(rawLine))
                {
                    // Line contained only a layout directive (e.g. ［＃ここから２字下げ］) -> drop empty shell line
                    continue;
                }
            }

            result.Add(line.TrimEnd());
        }

        return CollapseExcessBlankLines(string.Join("\n", result)).Trim('\r', '\n', ' ', '\t');
    }

    // ──────────────────────────────────────────────
    //  Markdown Parser
    // ──────────────────────────────────────────────

    private static (string Title, string Author, string Body) ExtractMarkdownMetadataAndBody(
        string normalized,
        string fallbackTitle)
    {
        var title = fallbackTitle;
        var author = string.Empty;
        var body = normalized;

        // 1. Optional YAML front matter
        if (body.StartsWith("---\n", StringComparison.Ordinal))
        {
            var endIdx = body.IndexOf("\n---\n", 4, StringComparison.Ordinal);
            if (endIdx < 0 && body.EndsWith("\n---", StringComparison.Ordinal))
            {
                endIdx = body.Length - 4;
            }
            if (endIdx > 0)
            {
                var yaml = body[4..endIdx];
                foreach (var line in yaml.Split('\n'))
                {
                    var colon = line.IndexOf(':');
                    if (colon <= 0) continue;
                    var key = line[..colon].Trim().ToLowerInvariant();
                    var val = line[(colon + 1)..].Trim().Trim('"', '\'');
                    if (string.IsNullOrWhiteSpace(val)) continue;
                    if (key is "title" or "タイトル") title = val;
                    else if (key is "author" or "著者" or "作者") author = val;
                }
                body = endIdx + 5 <= body.Length ? body[(endIdx + 5)..] : string.Empty;
            }
        }

        // Convert HTML <ruby> tags into Aozora ruby notation ｜漢字《かんじ》
        body = ConvertHtmlRubyToAozora(body);

        // 2. Leading # Title and optional author line
        var lines = body.Split('\n').ToList();
        var i = 0;
        while (i < lines.Count && string.IsNullOrWhiteSpace(lines[i])) i++;

        if (i < lines.Count && lines[i].StartsWith("# ", StringComparison.Ordinal))
        {
            var h1 = lines[i][2..].Trim();
            if (!string.IsNullOrWhiteSpace(h1))
            {
                title = h1;
            }
            lines.RemoveAt(i);

            while (i < lines.Count && string.IsNullOrWhiteSpace(lines[i])) i++;
            if (i < lines.Count && AuthorLabelLineRegex().IsMatch(lines[i]))
            {
                author = StripAuthorPrefix(lines[i].Trim());
                lines.RemoveAt(i);
            }
        }

        return (title, author, string.Join("\n", lines).Trim());
    }

    public static string ConvertHtmlRubyToAozora(string text)
    {
        if (string.IsNullOrEmpty(text) || !text.Contains("<ruby", StringComparison.OrdinalIgnoreCase))
        {
            return text;
        }

        return HtmlRubyRegex().Replace(text, m =>
        {
            var baseText = Regex.Replace(m.Groups[1].Value, @"<rp>.*?</rp>", string.Empty, RegexOptions.IgnoreCase | RegexOptions.Singleline).Trim();
            var rtText = m.Groups[2].Value.Trim();
            if (string.IsNullOrEmpty(baseText) || string.IsNullOrEmpty(rtText))
            {
                return baseText;
            }
            return $"｜{baseText}《{rtText}》";
        });
    }

    // ──────────────────────────────────────────────
    //  Plain Text Metadata Parser
    // ──────────────────────────────────────────────

    private static (string Title, string Author, string Body) ExtractPlainTextMetadataAndBody(
        string normalized,
        string fallbackTitle)
    {
        var lines = normalized.Split('\n').ToList();
        var title = fallbackTitle;
        var author = string.Empty;
        var startIdx = 0;

        while (startIdx < lines.Count && string.IsNullOrWhiteSpace(lines[startIdx])) startIdx++;
        if (startIdx >= lines.Count)
        {
            return (title, author, string.Empty);
        }

        var firstLine = lines[startIdx].Trim();
        var secondLine = startIdx + 1 < lines.Count ? lines[startIdx + 1].Trim() : string.Empty;
        var thirdIsBlank = startIdx + 2 < lines.Count && string.IsNullOrWhiteSpace(lines[startIdx + 2]);
        var secondIsBlank = startIdx + 1 < lines.Count && string.IsNullOrWhiteSpace(lines[startIdx + 1]);

        // Case A: Explicit "著者：" / "作者：" / "Author:" on line 2
        if (IsPlausibleHeaderLine(firstLine) && AuthorLabelLineRegex().IsMatch(secondLine))
        {
            title = StripTitlePrefix(firstLine);
            author = StripAuthorPrefix(secondLine);
            startIdx += 2;
        }
        // Case B: Short title + short author followed by blank line (e.g. AINovelGarden plain text export!)
        else if (thirdIsBlank &&
                 IsPlausibleHeaderLine(firstLine) &&
                 !IsHeadingCandidate(firstLine) &&
                 IsPlausibleAuthorLine(secondLine) &&
                 !IsHeadingCandidate(secondLine))
        {
            title = StripTitlePrefix(firstLine);
            author = StripAuthorPrefix(secondLine);
            startIdx += 3;
        }
        // Case C: Explicit "タイトル：" / "作品名：" on line 1
        else if (TitleLabelLineRegex().IsMatch(firstLine))
        {
            title = StripTitlePrefix(firstLine);
            startIdx += 1;
            if (startIdx < lines.Count && AuthorLabelLineRegex().IsMatch(lines[startIdx].Trim()))
            {
                author = StripAuthorPrefix(lines[startIdx].Trim());
                startIdx += 1;
            }
        }
        // Case D: Single short title line followed by blank line + chapter/episode heading
        else if (secondIsBlank &&
                 IsPlausibleHeaderLine(firstLine) &&
                 !IsHeadingCandidate(firstLine) &&
                 startIdx + 2 < lines.Count &&
                 IsHeadingCandidate(lines[startIdx + 2].Trim()))
        {
            title = firstLine;
            startIdx += 2;
        }

        var body = string.Join("\n", lines.Skip(startIdx)).Trim();
        return (title, author, body);
    }

    // ──────────────────────────────────────────────
    //  Chapter / Episode Splitting
    // ──────────────────────────────────────────────

    private static List<ImportedEpisodeDraft> SplitIntoEpisodes(
        string body,
        ImportSourceFormat format,
        NovelImportOptions options,
        string fileName,
        string novelTitle,
        List<string> warnings)
    {
        var loc = LocalizationService.Instance;

        if (options.SplitMode == ImportSplitMode.SingleEpisodeNoSplit)
        {
            var cleaned = FinalizeEpisodeBody(body, format, options);
            return
            [
                CreateDraft(
                    chapterTitle: string.Empty,
                    episodeTitle: string.IsNullOrWhiteSpace(novelTitle) ? loc.Format("Common.EpisodeNumberLabel", 1) : novelTitle,
                    bodyText: cleaned,
                    sourceFileName: fileName)
            ];
        }

        if (options.SplitMode == ImportSplitMode.CustomDelimiter)
        {
            return SplitByCustomDelimiter(body, format, options, fileName, warnings);
        }

        var detectChapters = options.SplitMode == ImportSplitMode.AutoChaptersAndEpisodes;
        var lines = ParagraphLockDocument.NormalizeLineEndings(body).Split('\n');

        // For Markdown, inspect whether both ## and ### exist so ## maps to Chapter and ### maps to Episode
        var hasMdH2 = format == ImportSourceFormat.Markdown && lines.Any(l => l.StartsWith("## ", StringComparison.Ordinal));
        var hasMdH3 = format == ImportSourceFormat.Markdown && lines.Any(l => l.StartsWith("### ", StringComparison.Ordinal));

        var currentChapter = string.Empty;
        var currentEpisodeTitle = string.Empty;
        var currentBuffer = new List<string>();
        var drafts = new List<ImportedEpisodeDraft>();

        void FlushCurrent()
        {
            var rawSection = string.Join("\n", currentBuffer);
            var cleaned = FinalizeEpisodeBody(rawSection, format, options);
            currentBuffer.Clear();
            if (string.IsNullOrWhiteSpace(cleaned))
            {
                return;
            }

            var epTitle = !string.IsNullOrWhiteSpace(currentEpisodeTitle)
                ? currentEpisodeTitle
                : !string.IsNullOrWhiteSpace(currentChapter) && drafts.All(d => !string.Equals(d.ChapterTitle, currentChapter, StringComparison.Ordinal))
                    ? currentChapter
                    : loc.Format("Common.EpisodeNumberLabel", drafts.Count + 1);

            drafts.Add(CreateDraft(
                chapterTitle: detectChapters ? currentChapter : string.Empty,
                episodeTitle: epTitle,
                bodyText: cleaned,
                sourceFileName: fileName));
        }

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var trimmed = line.Trim();

            var prevBlank = i == 0 || string.IsNullOrWhiteSpace(lines[i - 1]);
            var nextBlank = i == lines.Length - 1 || string.IsNullOrWhiteSpace(lines[i + 1]);

            if (TryClassifyHeading(trimmed, format, hasMdH2, hasMdH3, prevBlank, nextBlank, out var kind, out var headingTitle))
            {
                if (kind == HeadingKind.Chapter)
                {
                    FlushCurrent();
                    if (detectChapters)
                    {
                        currentChapter = headingTitle;
                        currentEpisodeTitle = string.Empty;
                    }
                    else
                    {
                        currentEpisodeTitle = headingTitle;
                    }
                    continue;
                }

                if (kind == HeadingKind.Episode)
                {
                    FlushCurrent();
                    currentEpisodeTitle = headingTitle;
                    continue;
                }

                if (kind == HeadingKind.PageBreak)
                {
                    if (currentBuffer.Any(l => !string.IsNullOrWhiteSpace(l)))
                    {
                        FlushCurrent();
                        currentEpisodeTitle = string.Empty;
                    }
                    continue;
                }
            }

            currentBuffer.Add(line);
        }

        FlushCurrent();
        return drafts;
    }

    private static List<ImportedEpisodeDraft> SplitByCustomDelimiter(
        string body,
        ImportSourceFormat format,
        NovelImportOptions options,
        string fileName,
        List<string> warnings)
    {
        var loc = LocalizationService.Instance;
        var delimiter = options.CustomDelimiter ?? string.Empty;
        if (string.IsNullOrWhiteSpace(delimiter))
        {
            var cleaned = FinalizeEpisodeBody(body, format, options);
            return [CreateDraft(string.Empty, loc.Format("Common.EpisodeNumberLabel", 1), cleaned, fileName)];
        }

        Regex? regex = null;
        if (options.UseRegexDelimiter)
        {
            try
            {
                regex = new Regex(delimiter, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
            }
            catch (Exception ex)
            {
                warnings.Add(loc.Format("Import.Warning.InvalidRegex", ex.Message));
                var cleaned = FinalizeEpisodeBody(body, format, options);
                return [CreateDraft(string.Empty, loc.Format("Common.EpisodeNumberLabel", 1), cleaned, fileName)];
            }
        }

        var lines = ParagraphLockDocument.NormalizeLineEndings(body).Split('\n');
        var drafts = new List<ImportedEpisodeDraft>();
        var buffer = new List<string>();
        var currentTitle = string.Empty;

        void Flush()
        {
            var cleaned = FinalizeEpisodeBody(string.Join("\n", buffer), format, options);
            buffer.Clear();
            if (string.IsNullOrWhiteSpace(cleaned)) return;

            drafts.Add(CreateDraft(
                chapterTitle: string.Empty,
                episodeTitle: string.IsNullOrWhiteSpace(currentTitle)
                    ? loc.Format("Common.EpisodeNumberLabel", drafts.Count + 1)
                    : currentTitle,
                bodyText: cleaned,
                sourceFileName: fileName));
        }

        foreach (var line in lines)
        {
            var trimmed = line.Trim();
            var matched = regex is not null
                ? regex.IsMatch(trimmed)
                : string.Equals(trimmed, delimiter.Trim(), StringComparison.Ordinal) ||
                  trimmed.StartsWith(delimiter.Trim(), StringComparison.Ordinal);

            if (matched)
            {
                Flush();
                // If delimiter line has trailing heading text (e.g. "■ 第一話"), use it as episode title
                currentTitle = !options.UseRegexDelimiter && trimmed.Length > delimiter.Trim().Length
                    ? trimmed[delimiter.Trim().Length..].Trim()
                    : (options.UseRegexDelimiter && !IsPureSymbolLine(trimmed) ? trimmed : string.Empty);
                continue;
            }

            buffer.Add(line);
        }

        Flush();
        return drafts;
    }

    private enum HeadingKind { None, Chapter, Episode, PageBreak }

    private static bool TryClassifyHeading(
        string trimmed,
        ImportSourceFormat format,
        bool hasMdH2,
        bool hasMdH3,
        bool prevBlank,
        bool nextBlank,
        out HeadingKind kind,
        out string title)
    {
        kind = HeadingKind.None;
        title = string.Empty;
        if (string.IsNullOrEmpty(trimmed)) return false;

        // 0. Static HTML/XHTML structural heading sentinels
        if (format == ImportSourceFormat.Html)
        {
            if (trimmed.StartsWith(NovelHtmlImportParser.ChapterSentinelPrefix, StringComparison.Ordinal))
            {
                kind = HeadingKind.Chapter;
                title = trimmed[NovelHtmlImportParser.ChapterSentinelPrefix.Length..].Trim();
                return !string.IsNullOrWhiteSpace(title);
            }
            if (trimmed.StartsWith(NovelHtmlImportParser.EpisodeSentinelPrefix, StringComparison.Ordinal))
            {
                kind = HeadingKind.Episode;
                title = trimmed[NovelHtmlImportParser.EpisodeSentinelPrefix.Length..].Trim();
                return !string.IsNullOrWhiteSpace(title);
            }
        }

        // 1. Markdown headings
        if (format == ImportSourceFormat.Markdown)
        {
            if (trimmed.StartsWith("### ", StringComparison.Ordinal))
            {
                kind = HeadingKind.Episode;
                title = trimmed[4..].Trim();
                return !string.IsNullOrWhiteSpace(title);
            }
            if (trimmed.StartsWith("## ", StringComparison.Ordinal))
            {
                var h2 = trimmed[3..].Trim();
                if (string.IsNullOrWhiteSpace(h2)) return false;
                kind = (hasMdH3 || ChapterHeadingRegex().IsMatch(h2)) ? HeadingKind.Chapter : HeadingKind.Episode;
                title = h2;
                return true;
            }
        }

        // 2. Aozora Bunko explicit heading & page-break notes
        if (format == ImportSourceFormat.AozoraBunko)
        {
            var bigMatch = AozoraBigHeadingInlineRegex().Match(trimmed);
            if (bigMatch.Success)
            {
                kind = HeadingKind.Chapter;
                title = CleanHeadingTitle(bigMatch.Groups[1].Value);
                return !string.IsNullOrWhiteSpace(title);
            }

            var bigWrap = AozoraBigHeadingWrappedRegex().Match(trimmed);
            if (bigWrap.Success)
            {
                kind = HeadingKind.Chapter;
                title = CleanHeadingTitle(bigWrap.Groups[1].Value);
                return !string.IsNullOrWhiteSpace(title);
            }

            var medSmallMatch = AozoraMidOrSmallHeadingInlineRegex().Match(trimmed);
            if (medSmallMatch.Success)
            {
                kind = HeadingKind.Episode;
                title = CleanHeadingTitle(medSmallMatch.Groups[1].Value);
                return !string.IsNullOrWhiteSpace(title);
            }

            var medSmallWrap = AozoraMidOrSmallHeadingWrappedRegex().Match(trimmed);
            if (medSmallWrap.Success)
            {
                kind = HeadingKind.Episode;
                title = CleanHeadingTitle(medSmallWrap.Groups[1].Value);
                return !string.IsNullOrWhiteSpace(title);
            }

            if (AozoraStandalonePageBreakRegex().IsMatch(trimmed))
            {
                kind = HeadingKind.PageBreak;
                return true;
            }
        }

        // 3. Universal prose chapter/episode headings (short standalone lines)
        if (trimmed.Length <= 60 && !trimmed.StartsWith('「') && !trimmed.StartsWith('『'))
        {
            var cleaned = StripAozoraInlineNotesForHeading(trimmed).Trim();

            var barChapter = DecoratedChapterBarRegex().Match(cleaned);
            if (barChapter.Success)
            {
                kind = HeadingKind.Chapter;
                title = barChapter.Groups[1].Value.Trim();
                return !string.IsNullOrWhiteSpace(title);
            }

            if (ChapterHeadingRegex().IsMatch(cleaned))
            {
                kind = HeadingKind.Chapter;
                title = cleaned;
                return true;
            }

            if (EpisodeHeadingRegex().IsMatch(cleaned))
            {
                kind = HeadingKind.Episode;
                title = cleaned;
                return true;
            }

            // Standalone Kanji/Arabic numeral section header surrounded by blank lines (common in Japanese literature)
            if (prevBlank && nextBlank && StandaloneNumeralSectionRegex().IsMatch(cleaned))
            {
                kind = HeadingKind.Episode;
                title = cleaned;
                return true;
            }
        }

        return false;
    }

    private static string FinalizeEpisodeBody(string rawBody, ImportSourceFormat format, NovelImportOptions options)
    {
        var text = ParagraphLockDocument.NormalizeLineEndings(rawBody);
        if (format == ImportSourceFormat.Html)
        {
            // Never leak internal HTML heading sentinels when SingleEpisodeNoSplit / CustomDelimiter is selected
            text = StripHtmlHeadingSentinels(text);
            if (options.CleanAozoraLayoutNotes)
            {
                text = CleanAozoraBodyText(text, cleanLayoutNotes: true);
            }
            else
            {
                text = CollapseExcessBlankLines(text).Trim('\r', '\n', ' ', '\t');
            }
        }
        else if (format == ImportSourceFormat.AozoraBunko)
        {
            text = CleanAozoraBodyText(text, options.CleanAozoraLayoutNotes);
        }
        else if (format == ImportSourceFormat.Markdown)
        {
            text = ConvertHtmlRubyToAozora(text);
            text = CollapseExcessBlankLines(text).Trim('\r', '\n', ' ', '\t');
        }
        else
        {
            text = CollapseExcessBlankLines(text).Trim('\r', '\n', ' ', '\t');
        }

        return text;
    }

    private static string StripHtmlHeadingSentinels(string text)
    {
        if (!text.Contains(NovelHtmlImportParser.ChapterSentinelPrefix, StringComparison.Ordinal) &&
            !text.Contains(NovelHtmlImportParser.EpisodeSentinelPrefix, StringComparison.Ordinal))
        {
            return text;
        }

        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var t = lines[i].TrimStart();
            if (t.StartsWith(NovelHtmlImportParser.ChapterSentinelPrefix, StringComparison.Ordinal))
            {
                lines[i] = t[NovelHtmlImportParser.ChapterSentinelPrefix.Length..];
            }
            else if (t.StartsWith(NovelHtmlImportParser.EpisodeSentinelPrefix, StringComparison.Ordinal))
            {
                lines[i] = t[NovelHtmlImportParser.EpisodeSentinelPrefix.Length..];
            }
        }
        return string.Join("\n", lines);
    }

    // ──────────────────────────────────────────────
    //  Interactive Manual Split / Merge Helpers
    // ──────────────────────────────────────────────

    public static bool SplitEpisodeDraftAtLine(
        IList<ImportedEpisodeDraft> episodes,
        int episodeIndex,
        int splitBeforeLineIndex)
    {
        if (episodeIndex < 0 || episodeIndex >= episodes.Count) return false;
        var target = episodes[episodeIndex];
        var lines = ParagraphLockDocument.NormalizeLineEndings(target.BodyText).Split('\n');
        if (splitBeforeLineIndex <= 0 || splitBeforeLineIndex >= lines.Length) return false;

        var firstBody = string.Join("\n", lines.Take(splitBeforeLineIndex)).Trim('\r', '\n', ' ', '\t');
        var secondBody = string.Join("\n", lines.Skip(splitBeforeLineIndex)).Trim('\r', '\n', ' ', '\t');
        if (string.IsNullOrWhiteSpace(firstBody) || string.IsNullOrWhiteSpace(secondBody)) return false;

        target.BodyText = firstBody;
        target.ReadableCharCount = NovelExportService.CountReadableChars(firstBody);
        target.RubyCount = CountRubyOccurrences(firstBody);

        var secondTitle = LocalizationService.Instance.Format("Import.SplitEpisodeTitleFormat", target.EpisodeTitle);
        var secondDraft = CreateDraft(target.ChapterTitle, secondTitle, secondBody, target.SourceFileName);
        secondDraft.IsIncluded = target.IsIncluded;
        episodes.Insert(episodeIndex + 1, secondDraft);
        return true;
    }

    public static bool MergeEpisodeDraftWithPrevious(
        IList<ImportedEpisodeDraft> episodes,
        int episodeIndex)
    {
        if (episodeIndex <= 0 || episodeIndex >= episodes.Count) return false;
        var prev = episodes[episodeIndex - 1];
        var curr = episodes[episodeIndex];

        var combined = string.IsNullOrWhiteSpace(prev.BodyText)
            ? curr.BodyText
            : string.IsNullOrWhiteSpace(curr.BodyText)
                ? prev.BodyText
                : $"{prev.BodyText.TrimEnd()}\n\n{curr.BodyText.TrimStart()}";

        prev.BodyText = combined;
        prev.ReadableCharCount = NovelExportService.CountReadableChars(combined);
        prev.RubyCount = CountRubyOccurrences(combined);
        episodes.RemoveAt(episodeIndex);
        return true;
    }

    // ──────────────────────────────────────────────
    //  Transactional Workspace Commit
    // ──────────────────────────────────────────────

    public static NovelImportExecutionResult ExecuteImport(
        PortablePathService paths,
        WorkspaceRepository repository,
        AppSettings settings,
        ImportDestinationKind destinationKind,
        NovelProject? targetNovel,
        string? targetChapterId,
        string novelTitle,
        string author,
        IReadOnlyList<ImportedEpisodeDraft> drafts,
        bool initialLockAllParagraphs,
        IReadOnlyList<NovelEpisode>? existingTargetEpisodes = null)
    {
        var loc = LocalizationService.Instance;
        var included = drafts.Where(d => d.IsIncluded).ToList();
        if (included.Count == 0)
        {
            return NovelImportExecutionResult.Failed(loc.Get("Import.Error.NoEpisodesSelected"));
        }

        string? createdNovelDir = null;
        try
        {
            paths.EnsureDirectories();
            var now = DateTimeOffset.Now;

            if (destinationKind == ImportDestinationKind.StandaloneEpisodes)
            {
                var importedStandalone = new List<NovelEpisode>(included.Count);
                var nextNum = (existingTargetEpisodes?.Count > 0 ? existingTargetEpisodes.Max(e => e.EpisodeNumber) : 0) + 1;
                var nextSort = (existingTargetEpisodes?.Count > 0 ? existingTargetEpisodes.Max(e => e.SortOrder ?? 0) : -1) + 1;

                foreach (var draft in included)
                {
                    var ep = new NovelEpisode
                    {
                        NovelId = string.Empty,
                        ChapterId = string.Empty,
                        EpisodeNumber = nextNum++,
                        SortOrder = nextSort++,
                        Title = string.IsNullOrWhiteSpace(draft.EpisodeTitle)
                            ? loc.Format("Common.EpisodeNumberLabel", nextNum - 1)
                            : draft.EpisodeTitle.Trim(),
                        BodyText = draft.BodyText ?? string.Empty,
                        IsBodyLoaded = true,
                        CachedWordCount = NovelExportService.CountReadableChars(draft.BodyText),
                        TargetWordCount = Math.Clamp(Math.Max(settings.DefaultEpisodeWordCount, draft.ReadableCharCount), 300, 30000),
                        Status = EpisodeStatus.Drafting,
                        CreatedAt = now,
                        UpdatedAt = now
                    };
                    repository.SaveEpisode(null, ep);
                    SaveInitialRevisionLockStateIfRequested(repository, null, ep, initialLockAllParagraphs);
                    importedStandalone.Add(ep);
                }

                return new NovelImportExecutionResult
                {
                    Success = true,
                    DestinationKind = destinationKind,
                    ImportedEpisodes = importedStandalone
                };
            }

            NovelProject effectiveNovel;
            var createdNewNovel = false;
            var addedChapters = new List<NovelChapter>();

            if (destinationKind == ImportDestinationKind.NewNovel)
            {
                var title = string.IsNullOrWhiteSpace(novelTitle)
                    ? loc.Get("Common.UntitledNovel")
                    : novelTitle.Trim();

                effectiveNovel = new NovelProject
                {
                    Title = title,
                    Author = !string.IsNullOrWhiteSpace(author) ? author.Trim() : (settings.DefaultAuthor ?? string.Empty),
                    Genre = settings.DefaultGenre ?? string.Empty,
                    Synopsis = settings.DefaultSynopsis ?? string.Empty,
                    Chapters = [],
                    Bible = new StoryBible
                    {
                        WorldSetting = settings.DefaultWorldSetting ?? string.Empty,
                        StyleGuide = settings.DefaultNovelStyle ?? string.Empty,
                        ArtStyleHint = settings.DefaultArtStyleHint ?? string.Empty
                    },
                    CreatedAt = now,
                    UpdatedAt = now
                };

                // Build chapter list from drafts (always ensure at least 1 chapter for a new novel)
                var distinctChapterTitles = included
                    .Select(d => d.ChapterTitle?.Trim() ?? string.Empty)
                    .Where(t => !string.IsNullOrEmpty(t))
                    .Distinct(StringComparer.Ordinal)
                    .ToList();

                if (distinctChapterTitles.Count == 0)
                {
                    var ch1 = new NovelChapter { Order = 0, ChapterNumber = 1, Title = string.Empty };
                    effectiveNovel.Chapters.Add(ch1);
                    addedChapters.Add(ch1);
                }
                else
                {
                    for (var i = 0; i < distinctChapterTitles.Count; i++)
                    {
                        var ch = new NovelChapter
                        {
                            Order = i,
                            ChapterNumber = i + 1,
                            Title = distinctChapterTitles[i]
                        };
                        effectiveNovel.Chapters.Add(ch);
                        addedChapters.Add(ch);
                    }
                }

                repository.SaveNovel(effectiveNovel, []);
                createdNovelDir = paths.GetNovelDirectory(effectiveNovel.FolderName);
                createdNewNovel = true;
            }
            else
            {
                if (targetNovel is null)
                {
                    return NovelImportExecutionResult.Failed(loc.Get("Import.Error.TargetNovelMissing"));
                }
                effectiveNovel = targetNovel;
            }

            var existingEps = existingTargetEpisodes is not null
                ? existingTargetEpisodes.ToList()
                : (createdNewNovel ? new List<NovelEpisode>() : repository.LoadEpisodesForNovel(effectiveNovel, loadBodies: false));

            var nextEpNumber = existingEps.Count == 0 ? 1 : existingEps.Max(e => e.EpisodeNumber) + 1;
            var importedEpisodes = new List<NovelEpisode>(included.Count);

            foreach (var draft in included)
            {
                var resolvedChapterId = ResolveChapterIdForImport(
                    effectiveNovel,
                    destinationKind,
                    targetChapterId,
                    draft.ChapterTitle,
                    addedChapters);

                var sameGroup = existingEps.Concat(importedEpisodes)
                    .Where(e => string.Equals(e.ChapterId ?? string.Empty, resolvedChapterId, StringComparison.Ordinal))
                    .ToList();
                var nextSortOrder = sameGroup.Count == 0 ? 0 : sameGroup.Max(e => e.SortOrder ?? (sameGroup.Count - 1)) + 1;

                var ep = new NovelEpisode
                {
                    NovelId = effectiveNovel.Id,
                    ChapterId = resolvedChapterId,
                    EpisodeNumber = nextEpNumber++,
                    SortOrder = nextSortOrder,
                    Title = string.IsNullOrWhiteSpace(draft.EpisodeTitle)
                        ? loc.Format("Common.EpisodeNumberLabel", nextEpNumber - 1)
                        : draft.EpisodeTitle.Trim(),
                    BodyText = draft.BodyText ?? string.Empty,
                    IsBodyLoaded = true,
                    CachedWordCount = NovelExportService.CountReadableChars(draft.BodyText),
                    TargetWordCount = Math.Clamp(Math.Max(settings.DefaultEpisodeWordCount, draft.ReadableCharCount), 300, 30000),
                    Status = EpisodeStatus.Drafting,
                    CreatedAt = now,
                    UpdatedAt = now
                };

                repository.SaveEpisode(effectiveNovel, ep);
                SaveInitialRevisionLockStateIfRequested(repository, effectiveNovel, ep, initialLockAllParagraphs);
                importedEpisodes.Add(ep);
            }

            var allEpisodes = existingEps.Concat(importedEpisodes).ToList();
            repository.SaveNovel(effectiveNovel, allEpisodes);

            return new NovelImportExecutionResult
            {
                Success = true,
                DestinationKind = destinationKind,
                TargetNovel = effectiveNovel,
                CreatedNewNovel = createdNewNovel,
                AddedChapters = addedChapters,
                ImportedEpisodes = importedEpisodes
            };
        }
        catch (Exception ex)
        {
            if (!string.IsNullOrWhiteSpace(createdNovelDir))
            {
                try
                {
                    if (Directory.Exists(createdNovelDir))
                    {
                        Directory.Delete(createdNovelDir, recursive: true);
                    }
                }
                catch
                {
                    // Best-effort rollback of newly created novel folder only
                }
            }
            return NovelImportExecutionResult.Failed(ex.Message);
        }
    }

    private static string ResolveChapterIdForImport(
        NovelProject novel,
        ImportDestinationKind destinationKind,
        string? explicitTargetChapterId,
        string? draftChapterTitle,
        List<NovelChapter> addedChapters)
    {
        if (destinationKind == ImportDestinationKind.ExistingNovelUncategorized)
        {
            return string.Empty;
        }

        if (destinationKind == ImportDestinationKind.ExistingChapter &&
            !string.IsNullOrWhiteSpace(explicitTargetChapterId) &&
            novel.Chapters.Any(c => string.Equals(c.Id, explicitTargetChapterId, StringComparison.Ordinal)))
        {
            return explicitTargetChapterId;
        }

        var trimmedTitle = draftChapterTitle?.Trim() ?? string.Empty;
        if (!string.IsNullOrEmpty(trimmedTitle))
        {
            var existing = novel.Chapters.FirstOrDefault(
                c => string.Equals(c.Title?.Trim(), trimmedTitle, StringComparison.Ordinal));
            if (existing is not null)
            {
                return existing.Id;
            }

            NovelStructureOrder.EnsureChapterNumbersInitialized(novel);
            var nextNum = novel.Chapters.Count == 0 ? 1 : novel.Chapters.Max(c => c.EffectiveChapterNumber) + 1;
            var created = new NovelChapter
            {
                Order = novel.Chapters.Count,
                ChapterNumber = nextNum,
                Title = trimmedTitle
            };
            novel.Chapters.Add(created);
            addedChapters.Add(created);
            return created.Id;
        }

        // Default to first chapter if present, otherwise uncategorized
        return novel.Chapters.FirstOrDefault()?.Id ?? string.Empty;
    }

    private static void SaveInitialRevisionLockStateIfRequested(
        WorkspaceRepository repository,
        NovelProject? novel,
        NovelEpisode episode,
        bool initialLockAllParagraphs)
    {
        if (!initialLockAllParagraphs)
        {
            return;
        }

        var doc = ParagraphLockDocument.FromPlainText(episode.BodyText).Document;
        doc.SetAllLocked(true);
        if (doc.LockedParagraphCount == 0)
        {
            return;
        }

        var revState = new EpisodeRevisionState
        {
            EpisodeId = episode.Id,
            SyncedBodyHash = doc.ComputeCurrentBodyHash(),
            LockedParagraphs = doc.ExportAnchors(),
            TargetWordCountOverride = episode.TargetWordCount
        };
        repository.SaveEpisodeRevisionState(novel, episode, revState);
    }

    // ──────────────────────────────────────────────
    //  Helper Utilities & Regexes
    // ──────────────────────────────────────────────

    private static ImportedEpisodeDraft CreateDraft(
        string chapterTitle,
        string episodeTitle,
        string bodyText,
        string sourceFileName) => new()
        {
            IsIncluded = true,
            ChapterTitle = chapterTitle?.Trim() ?? string.Empty,
            EpisodeTitle = episodeTitle?.Trim() ?? string.Empty,
            BodyText = bodyText ?? string.Empty,
            SourceFileName = sourceFileName,
            ReadableCharCount = NovelExportService.CountReadableChars(bodyText),
            RubyCount = CountRubyOccurrences(bodyText)
        };

    public static int CountRubyOccurrences(string? text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        return RubyOccurrenceRegex().Matches(text).Count;
    }

    private static string CollapseExcessBlankLines(string text)
    {
        while (text.Contains("\n\n\n", StringComparison.Ordinal))
        {
            text = text.Replace("\n\n\n", "\n\n", StringComparison.Ordinal);
        }
        return text;
    }

    private static bool IsPlausibleHeaderLine(string line) =>
        !string.IsNullOrWhiteSpace(line) &&
        line.Length <= 60 &&
        !line.StartsWith('「') &&
        !line.StartsWith('『') &&
        !line.EndsWith('。');

    private static bool IsPlausibleAuthorLine(string line) =>
        !string.IsNullOrWhiteSpace(line) &&
        line.Length <= 40 &&
        !line.StartsWith('「') &&
        !line.StartsWith('『') &&
        !line.EndsWith('。') &&
        !line.EndsWith('！') &&
        !line.EndsWith('？');

    private static bool IsHeadingCandidate(string trimmed) =>
        ChapterHeadingRegex().IsMatch(trimmed) ||
        EpisodeHeadingRegex().IsMatch(trimmed) ||
        DecoratedChapterBarRegex().IsMatch(trimmed);

    private static bool IsPureSymbolLine(string trimmed) =>
        trimmed.All(c => char.IsPunctuation(c) || char.IsSymbol(c) || char.IsWhiteSpace(c));

    private static string StripTitlePrefix(string line) =>
        TitleLabelLineRegex().Replace(line, string.Empty).Trim();

    private static string StripAuthorPrefix(string line) =>
        AuthorLabelLineRegex().Replace(line, string.Empty).Trim();

    private static string StripAozoraInlineNotesForHeading(string line) =>
        AozoraNoteRegex().Replace(line, string.Empty).Trim();

    private static string CleanHeadingTitle(string raw) =>
        AozoraNoteRegex().Replace(raw, string.Empty).Trim();

    [GeneratedRegex(@"［＃[^］\r\n]+］", RegexOptions.CultureInvariant)]
    private static partial Regex AozoraNoteRegex();

    [GeneratedRegex(@"^-{10,}\s*$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex AozoraDashBarRegex();

    [GeneratedRegex(@"^\s*底本[：:]", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex AozoraColophonLineRegex();

    [GeneratedRegex(@"^\s*［＃(?:改ページ|改丁|改見開き)］\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex AozoraStandalonePageBreakRegex();

    [GeneratedRegex(@"^(.+?)\s*［＃「[^」]+」は大見出し］\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex AozoraBigHeadingInlineRegex();

    [GeneratedRegex(@"^\s*［＃大見出し］(.+?)［＃大見出し終わり］\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex AozoraBigHeadingWrappedRegex();

    [GeneratedRegex(@"^(.+?)\s*［＃「[^」]+」は(?:中見出し|小見出し)］\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex AozoraMidOrSmallHeadingInlineRegex();

    [GeneratedRegex(@"^\s*［＃(?:中見出し|小見出し)］(.+?)［＃(?:中見出し|小見出し)終わり］\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex AozoraMidOrSmallHeadingWrappedRegex();

    [GeneratedRegex(@"［＃(?:ここから|ここで|地から|地付き|ページの左右中央|字下げ|折り返して)[^］\r\n]*］", RegexOptions.CultureInvariant)]
    private static partial Regex AozoraLayoutOnlyNoteRegex();

    [GeneratedRegex(@"［＃(?!「[^」]+」に(?:傍点|白ゴマ傍点|丸傍点|二重丸傍点|黒三角傍点|白三角傍点|傍線))[^］\r\n]+］", RegexOptions.CultureInvariant)]
    private static partial Regex AozoraNonEmphasisNoteRegex();

    [GeneratedRegex(@"^#{1,3}\s+\S", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex MarkdownHeadingLineRegex();

    [GeneratedRegex(@"<ruby[^>]*>(.*?)<rt[^>]*>(.*?)</rt>.*?</ruby>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex HtmlRubyRegex();

    [GeneratedRegex(@"^\s*(?:著者|作者|著|Author)\s*[：:]\s*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AuthorLabelLineRegex();

    [GeneratedRegex(@"^\s*(?:タイトル|作品名|題名|Title)\s*[：:]\s*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TitleLabelLineRegex();

    [GeneratedRegex(@"^(?:━━|――|──|===|【)\s*(.+?)\s*(?:━━|――|──|===|】)$", RegexOptions.CultureInvariant)]
    private static partial Regex DecoratedChapterBarRegex();

    [GeneratedRegex(@"^(?:第[0-9０-９一二三四五六七八九十百千]+章(?:\s|　|$|：|:|・)|Chapter\s+\d+|プロローグ|エピローグ|序章|終章|幕間)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ChapterHeadingRegex();

    [GeneratedRegex(@"^(?:第[0-9０-９一二三四五六七八九十百千]+[話節回幕](?:\s|　|$|：|:|・)|Episode\s+\d+|Part\s+\d+|#\d+\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EpisodeHeadingRegex();

    [GeneratedRegex(@"^(?:[（(]?[一二三四五六七八九十百]+[）)]?|[0-9０-９]{1,3}|[ⅠⅡⅢⅣⅤⅥⅦⅧⅨⅩ]+)$", RegexOptions.CultureInvariant)]
    private static partial Regex StandaloneNumeralSectionRegex();

    [GeneratedRegex(@"[｜|]?[^｜|《》\r\n]+《[^《》\r\n]+》", RegexOptions.CultureInvariant)]
    private static partial Regex RubyOccurrenceRegex();
}

/// <summary>
/// Natural filename comparer so "ep2.txt" sorts before "ep10.txt".
/// </summary>
internal sealed class NaturalStringComparer : IComparer<string>
{
    public static NaturalStringComparer Instance { get; } = new();

    public int Compare(string? x, string? y)
    {
        if (ReferenceEquals(x, y)) return 0;
        if (x is null) return -1;
        if (y is null) return 1;

        int ix = 0, iy = 0;
        while (ix < x.Length && iy < y.Length)
        {
            if (char.IsDigit(x[ix]) && char.IsDigit(y[iy]))
            {
                var sx = ix;
                while (ix < x.Length && char.IsDigit(x[ix])) ix++;
                var sy = iy;
                while (iy < y.Length && char.IsDigit(y[iy])) iy++;

                var nx = x.AsSpan(sx, ix - sx).TrimStart('0');
                var ny = y.AsSpan(sy, iy - sy).TrimStart('0');
                var cmp = nx.Length != ny.Length ? nx.Length.CompareTo(ny.Length) : nx.CompareTo(ny, StringComparison.Ordinal);
                if (cmp != 0) return cmp;
            }
            else
            {
                var cmp = char.ToUpperInvariant(x[ix]).CompareTo(char.ToUpperInvariant(y[iy]));
                if (cmp != 0) return cmp;
                ix++;
                iy++;
            }
        }
        return x.Length.CompareTo(y.Length);
    }
}
