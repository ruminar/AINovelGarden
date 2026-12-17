using System.Buffers.Binary;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using AINovelGarden.Models;

namespace AINovelGarden.Services;

public sealed partial class NovelExportService
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private readonly PortablePathService _paths;

    public NovelExportService(PortablePathService paths)
    {
        _paths = paths;
    }

    public static string BuildMarker(string slotId) => $"{{{{ILLUSTRATION:{slotId}}}}}";

    public static string InsertMarkerInBody(string bodyText, string slotId, string? insertAfterLine, bool isFrontispiece = false)
    {
        var marker = BuildMarker(slotId);
        if ((bodyText ?? string.Empty).Contains(marker, StringComparison.Ordinal))
        {
            return bodyText ?? string.Empty;
        }

        var normalized = (bodyText ?? string.Empty).Replace("\r\n", "\n");
        if (isFrontispiece)
        {
            return $"{marker}\n\n{normalized.TrimStart()}";
        }

        var lines = normalized.Split('\n').ToList();
        if (!string.IsNullOrWhiteSpace(insertAfterLine))
        {
            var hintClean = insertAfterLine.Trim().TrimStart('　', ' ', '「').TrimEnd('」');
            for (var i = 0; i < lines.Count; i++)
            {
                var lineClean = lines[i].Trim().TrimStart('　', ' ', '「').TrimEnd('」');
                if (lineClean.Length > 0 &&
                    (lineClean.Contains(hintClean, StringComparison.OrdinalIgnoreCase) ||
                     (hintClean.Contains(lineClean, StringComparison.OrdinalIgnoreCase) && lineClean.Length >= 5)))
                {
                    var insertIdx = i + 1;
                    lines.Insert(insertIdx, string.Empty);
                    lines.Insert(insertIdx + 1, marker);
                    lines.Insert(insertIdx + 2, string.Empty);
                    return CollapseExtraBlankLines(string.Join("\n", lines));
                }
            }
        }

        return CollapseExtraBlankLines($"{normalized.TrimEnd()}\n\n{marker}\n");
    }

    public static string RemoveMarkerFromBody(string bodyText, string slotId)
    {
        var marker = BuildMarker(slotId);
        var normalized = (bodyText ?? string.Empty).Replace("\r\n", "\n");
        return CollapseExtraBlankLines(normalized.Replace(marker, string.Empty, StringComparison.Ordinal));
    }

    public static int CountReadableChars(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return 0;

        var s = MarkerRegex().Replace(text, string.Empty);
        // Strip ruby reading text 《...》 and pipe markers ｜ / | so character count reflects body text
        s = RubyReadingOnlyRegex().Replace(s, string.Empty);
        s = s.Replace("｜", string.Empty).Replace("|", string.Empty);
        s = s.Replace("《《", string.Empty).Replace("》》", string.Empty);
        s = WhitespaceRegex().Replace(s, string.Empty);
        return s.Length;
    }

    /// <summary>
    /// Refreshes the episode's preview.html inside its own portable folder for fast WebView2 viewing.
    /// Applies current in-app display preferences (font family, font size, theme) without affecting exported files.
    /// </summary>
    public string WriteEpisodePreviewHtml(
        NovelProject novel,
        NovelEpisode episode,
        bool verticalWriting = false,
        NovelFontFamilyKind bodyFont = NovelFontFamilyKind.Mincho,
        double previewFontSize = AppSettings.DefaultPreviewFontSize,
        bool isDarkTheme = false,
        ParagraphIndentSettings? indentSettings = null)
    {
        var epDir = _paths.GetEpisodeDirectory(novel.FolderName, episode.FolderName);
        Directory.CreateDirectory(epDir);

        var imageMap = new Dictionary<string, (string RelativePath, string AbsolutePath)>(StringComparer.OrdinalIgnoreCase);
        foreach (var slot in episode.Illustrations)
        {
            if (!string.IsNullOrWhiteSpace(slot.SelectedImageRelativePath))
            {
                var abs = _paths.ResolveEpisodeRelativePath(novel.FolderName, episode.FolderName, slot.SelectedImageRelativePath);
                if (File.Exists(abs))
                {
                    imageMap[slot.Id] = (slot.SelectedImageRelativePath.Replace('\\', '/'), abs);
                }
            }
        }

        var chapter = novel.Chapters.FirstOrDefault(c => c.Id == episode.ChapterId);
        var html = BuildHtmlDocument(
            novel,
            [(chapter, episode, imageMap)],
            isFullNovel: false,
            verticalWritingDefault: verticalWriting,
            showPlaceholdersForUngenerated: true,
            bodyFont: bodyFont,
            initialFontSize: previewFontSize,
            isDarkTheme: isDarkTheme,
            enableHostSync: true,
            indentSettings: indentSettings);

        var previewPath = Path.Combine(epDir, "preview.html");
        File.WriteAllText(previewPath, html, Utf8NoBom);
        return previewPath;
    }

    /// <summary>
    /// Exports either a single episode or an entire novel in the requested format into outputDirectory (or default exports folder).
    /// Copies all referenced images into an images/ subfolder alongside the output file.
    /// </summary>
    public ExportOutputResult Export(
        NovelProject novel,
        IReadOnlyList<NovelEpisode> episodes,
        ExportFormatKind format,
        bool isFullNovel,
        string? customOutputDirectory = null,
        ParagraphIndentSettings? indentSettings = null,
        ExportIndentMode exportIndentMode = ExportIndentMode.AutoByFormat)
    {
        if (episodes.Count == 0)
        {
            throw new InvalidOperationException(LocalizationService.Instance.Get("Service.ExportNoEpisodes"));
        }

        var ordered = OrderEpisodes(novel, episodes);
        var formatFolder = format switch
        {
            ExportFormatKind.PlainTextUtf8 => "plain",
            ExportFormatKind.MarkdownWithImages => "markdown",
            ExportFormatKind.AozoraBunkoWithImages => "aozora",
            ExportFormatKind.HtmlWithImages => "html",
            _ => "export"
        };

        var baseName = isFullNovel
            ? PortablePathService.SanitizePathSegment(novel.DisplayTitle, "novel")
            : PortablePathService.SanitizePathSegment($"{ordered[0].EpisodeLabel}_{ordered[0].DisplayTitle}", $"ep{ordered[0].EpisodeNumber:D3}");

        var outDir = string.IsNullOrWhiteSpace(customOutputDirectory)
            ? Path.Combine(_paths.GetExportsDirectory(novel.FolderName), formatFolder, baseName)
            : customOutputDirectory;

        Directory.CreateDirectory(outDir);

        var imagesDir = Path.Combine(outDir, "images");
        var copiedImages = 0;
        var prepared = new List<(NovelChapter? Chapter, NovelEpisode Episode, Dictionary<string, (string RelativePath, string AbsolutePath)> ImageMap)>();

        foreach (var ep in ordered)
        {
            var chapter = novel.Chapters.FirstOrDefault(c => c.Id == ep.ChapterId);
            var map = new Dictionary<string, (string RelativePath, string AbsolutePath)>(StringComparer.OrdinalIgnoreCase);

            if (format != ExportFormatKind.PlainTextUtf8)
            {
                foreach (var slot in ep.Illustrations)
                {
                    if (string.IsNullOrWhiteSpace(slot.SelectedImageRelativePath))
                        continue;

                    var srcAbs = _paths.ResolveEpisodeRelativePath(novel.FolderName, ep.FolderName, slot.SelectedImageRelativePath);
                    if (!File.Exists(srcAbs))
                        continue;

                    Directory.CreateDirectory(imagesDir);
                    var origFile = Path.GetFileName(srcAbs);
                    var destFileName = isFullNovel ? $"ep{ep.EpisodeNumber:D3}_{origFile}" : origFile;
                    var destAbs = Path.Combine(imagesDir, destFileName);
                    File.Copy(srcAbs, destAbs, overwrite: true);
                    copiedImages++;
                    map[slot.Id] = ($"images/{destFileName}", destAbs);
                }
            }

            prepared.Add((chapter, ep, map));
        }

        var (textIndentFirst, textIndentDialogue) = ResolveTextExportIndent(indentSettings, exportIndentMode, format);

        string mainPath;
        switch (format)
        {
            case ExportFormatKind.PlainTextUtf8:
                mainPath = Path.Combine(outDir, $"{baseName}.txt");
                File.WriteAllText(mainPath, BuildPlainText(novel, prepared, isFullNovel, textIndentFirst, textIndentDialogue), Utf8NoBom);
                break;

            case ExportFormatKind.MarkdownWithImages:
                mainPath = Path.Combine(outDir, $"{baseName}.md");
                File.WriteAllText(mainPath, BuildMarkdown(novel, prepared, isFullNovel), Utf8NoBom);
                break;

            case ExportFormatKind.AozoraBunkoWithImages:
                mainPath = Path.Combine(outDir, $"{baseName}_aozora.txt");
                File.WriteAllText(mainPath, BuildAozoraBunkoText(novel, prepared, isFullNovel, textIndentFirst, textIndentDialogue), Utf8NoBom);
                break;

            case ExportFormatKind.HtmlWithImages:
                mainPath = Path.Combine(outDir, $"{baseName}.html");
                File.WriteAllText(
                    mainPath,
                    BuildHtmlDocument(
                        novel,
                        prepared,
                        isFullNovel,
                        verticalWritingDefault: false,
                        showPlaceholdersForUngenerated: false,
                        indentSettings: indentSettings),
                    Utf8NoBom);
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(format));
        }

        return new ExportOutputResult(format, outDir, mainPath, copiedImages);
    }

    public static (bool? IndentFirstChar, bool IndentDialogue) ResolveTextExportIndent(
        ParagraphIndentSettings? settings,
        ExportIndentMode mode,
        ExportFormatKind format)
    {
        if (settings is null || mode == ExportIndentMode.PreserveOriginal)
        {
            return (null, false);
        }

        var useVertical = mode switch
        {
            ExportIndentMode.Vertical => true,
            ExportIndentMode.Horizontal => false,
            _ => format == ExportFormatKind.AozoraBunkoWithImages
        };

        return useVertical
            ? (settings.VerticalIndentFirstChar, settings.VerticalIndentDialogue)
            : (settings.HorizontalIndentFirstChar, settings.HorizontalIndentDialogue);
    }

    /// <summary>
    /// Formats a single logical paragraph line for plain text or Aozora Bunko output according to
    /// indentation settings without double-indenting already indented lines and while excluding
    /// blank lines, scene breaks, headings, illustrations, and captions.
    /// </summary>
    public static string FormatParagraphForTextOutput(string rawLine, bool? indentFirstChar, bool indentDialogue)
    {
        if (indentFirstChar is null)
        {
            return rawLine;
        }

        if (string.IsNullOrWhiteSpace(rawLine))
        {
            return string.Empty;
        }

        var trimmed = rawLine.Trim();
        if (IsNonIndentedSpecialLine(trimmed))
        {
            return trimmed;
        }

        var leadingFullWidthSpaces = CountLeadingFullWidthSpaces(rawLine);
        if (leadingFullWidthSpaces >= 2)
        {
            // Preserve intentional multi-character indentation; never double-indent
            return rawLine;
        }

        var core = leadingFullWidthSpaces == 1 ? rawLine[1..] : rawLine;
        if (IsNonIndentedSpecialLine(core.Trim()))
        {
            return core.Trim();
        }

        var isDialogue = core.StartsWith('「');
        var shouldIndent = indentFirstChar.Value && (!isDialogue || indentDialogue);
        return shouldIndent ? $"　{core}" : core;
    }

    private static (string DisplayText, string CssClass) InspectParagraphForHtml(string rawLine)
    {
        var leadingFullWidthSpaces = CountLeadingFullWidthSpaces(rawLine);
        if (leadingFullWidthSpaces >= 2)
        {
            return (rawLine, "prose pre-indented");
        }

        var normalized = leadingFullWidthSpaces == 1 ? rawLine[1..] : rawLine;
        var isDialogue = normalized.StartsWith('「');
        return (normalized, isDialogue ? "dialogue" : "prose");
    }

    private static int CountLeadingFullWidthSpaces(string line)
    {
        var count = 0;
        while (count < line.Length && line[count] == '　')
        {
            count++;
        }
        return count;
    }

    private static bool IsNonIndentedSpecialLine(string trimmed) =>
        string.IsNullOrEmpty(trimmed) ||
        trimmed is "---" or "***" or "───" or "━━━" or "＊　＊　＊" or "* * *" ||
        trimmed.StartsWith("［＃", StringComparison.Ordinal) ||
        trimmed.StartsWith("［挿絵：", StringComparison.Ordinal) ||
        trimmed.StartsWith("## ", StringComparison.Ordinal) ||
        trimmed.StartsWith("### ", StringComparison.Ordinal);

    public static string BuildPlainText(
        NovelProject novel,
        IReadOnlyList<(NovelChapter? Chapter, NovelEpisode Episode, Dictionary<string, (string RelativePath, string AbsolutePath)> ImageMap)> items,
        bool isFullNovel,
        bool? indentFirstChar = null,
        bool indentDialogue = false)
    {
        var sb = new StringBuilder();
        sb.AppendLine(novel.DisplayTitle);
        if (!string.IsNullOrWhiteSpace(novel.Author))
            sb.AppendLine(novel.Author);
        sb.AppendLine();

        string? lastChapterId = null;
        foreach (var (chapter, ep, _) in items)
        {
            if (isFullNovel && chapter is not null && chapter.Id != lastChapterId)
            {
                if (lastChapterId is not null) sb.AppendLine();
                sb.AppendLine($"━━ {chapter.DisplayTitle} ━━");
                sb.AppendLine();
                lastChapterId = chapter.Id;
            }

            sb.AppendLine($"{ep.EpisodeLabel}　{ep.DisplayTitle}");
            sb.AppendLine();

            var slotMap = ep.Illustrations.ToDictionary(s => s.Id, StringComparer.OrdinalIgnoreCase);
            var body = (ep.BodyText ?? string.Empty).Replace("\r\n", "\n");
            body = MarkerRegex().Replace(body, m =>
            {
                var id = m.Groups[1].Value;
                if (slotMap.TryGetValue(id, out var slot) && !string.IsNullOrWhiteSpace(slot.Caption))
                {
                    return LocalizationService.Instance.Format("Service.ExportPlainIllustration", slot.Caption);
                }
                return string.Empty;
            });

            body = ConvertRubyToPlainText(body);
            body = EmphasisDotRegex().Replace(body, "$1");
            var lines = CollapseExtraBlankLines(body).Trim().Split('\n');
            foreach (var rawLine in lines)
            {
                var trimmed = rawLine.Trim();
                if (trimmed.StartsWith("### ", StringComparison.Ordinal))
                {
                    sb.AppendLine(trimmed[4..].Trim());
                    continue;
                }
                if (trimmed.StartsWith("## ", StringComparison.Ordinal))
                {
                    sb.AppendLine(trimmed[3..].Trim());
                    continue;
                }
                sb.AppendLine(FormatParagraphForTextOutput(rawLine, indentFirstChar, indentDialogue));
            }
            sb.AppendLine();
        }

        return sb.ToString().TrimEnd() + "\r\n";
    }

    public static string BuildMarkdown(
        NovelProject novel,
        IReadOnlyList<(NovelChapter? Chapter, NovelEpisode Episode, Dictionary<string, (string RelativePath, string AbsolutePath)> ImageMap)> items,
        bool isFullNovel)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# {novel.DisplayTitle}");
        sb.AppendLine();
        if (!string.IsNullOrWhiteSpace(novel.Author))
        {
            sb.AppendLine(LocalizationService.Instance.Format("Service.ExportAuthorLine", novel.Author));
            sb.AppendLine();
        }

        string? lastChapterId = null;
        foreach (var (chapter, ep, imageMap) in items)
        {
            if (isFullNovel && chapter is not null && chapter.Id != lastChapterId)
            {
                sb.AppendLine($"## {chapter.DisplayTitle}");
                sb.AppendLine();
                lastChapterId = chapter.Id;
            }

            sb.AppendLine($"### {ep.EpisodeLabel} {ep.DisplayTitle}");
            sb.AppendLine();

            var slotMap = ep.Illustrations.ToDictionary(s => s.Id, StringComparer.OrdinalIgnoreCase);
            var referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var frontispiece = ep.Illustrations.FirstOrDefault(s => s.IsCoverOrFrontispiece);
            var body = (ep.BodyText ?? string.Empty).Replace("\r\n", "\n");
            var replaced = MarkerRegex().Replace(body, m =>
            {
                var id = m.Groups[1].Value;
                referenced.Add(id);
                if (!slotMap.TryGetValue(id, out var slot))
                    return string.Empty;

                return RenderMarkdownIllustration(slot, imageMap);
            });

            if (frontispiece is not null && !referenced.Contains(frontispiece.Id) && imageMap.ContainsKey(frontispiece.Id))
            {
                sb.AppendLine(RenderMarkdownIllustration(frontispiece, imageMap));
                sb.AppendLine();
                referenced.Add(frontispiece.Id);
            }

            var htmlRubyBody = ConvertRubyToHtmlTags(replaced);
            sb.AppendLine(CollapseExtraBlankLines(htmlRubyBody).Trim());
            sb.AppendLine();

            foreach (var orphan in ep.Illustrations.OrderBy(i => i.Order))
            {
                if (referenced.Contains(orphan.Id) || !imageMap.ContainsKey(orphan.Id))
                    continue;
                sb.AppendLine(RenderMarkdownIllustration(orphan, imageMap));
                sb.AppendLine();
            }
        }

        return sb.ToString().TrimEnd() + "\n";
    }

    /// <summary>
    /// Builds formal Aozora Bunko notation text (UTF-8, CRLF) with:
    /// - Header (Title & Author)
    /// - ［＃大見出し］ / ［＃中見出し］ / ［＃改ページ］ / ［＃区切り線］
    /// - Formal ruby: ｜親文字《ルビ》 and 漢字《ルビ》
    /// - Formal emphasis dots: ［＃傍点］...［＃傍点終わり］
    /// - Formal illustration annotation: ［＃説明（images/file.png、横W×縦H）入る］
    /// - Formal caption annotation: ［＃キャプション］...［＃キャプション終わり］
    /// </summary>
    public static string BuildAozoraBunkoText(
        NovelProject novel,
        IReadOnlyList<(NovelChapter? Chapter, NovelEpisode Episode, Dictionary<string, (string RelativePath, string AbsolutePath)> ImageMap)> items,
        bool isFullNovel,
        bool? indentFirstChar = null,
        bool indentDialogue = false)
    {
        var sb = new StringBuilder();
        sb.Append(novel.DisplayTitle).Append("\r\n");
        if (!string.IsNullOrWhiteSpace(novel.Author))
        {
            sb.Append(novel.Author).Append("\r\n");
        }
        sb.Append("\r\n");
        sb.Append("-------------------------------------------------------\r\n");
        sb.Append("【テキスト中に現れる記号について】\r\n");
        sb.Append("\r\n");
        sb.Append("《》：ルビ\r\n");
        sb.Append("（例）｜蒼穹《そうきゅう》\r\n");
        sb.Append("\r\n");
        sb.Append("｜：ルビの付く文字列の始まりを特定する記号\r\n");
        sb.Append("（例）｜紅蓮の炎《クリムゾン・フレイム》\r\n");
        sb.Append("\r\n");
        sb.Append("［＃］：入力者注　主に外字の説明や、傍点の位置、挿絵やキャプションの指定\r\n");
        sb.Append("（例）［＃挿絵（images/ill-01_v1.png、横1280×縦720）入る］\r\n");
        sb.Append("-------------------------------------------------------\r\n");
        sb.Append("\r\n");

        string? lastChapterId = null;
        var isFirstEpisode = true;

        foreach (var (chapter, ep, imageMap) in items)
        {
            if (!isFirstEpisode && isFullNovel)
            {
                sb.Append("［＃改ページ］\r\n\r\n");
            }
            isFirstEpisode = false;

            if (isFullNovel && chapter is not null && chapter.Id != lastChapterId)
            {
                sb.Append($"［＃大見出し］{NormalizeAozoraInline(chapter.DisplayTitle)}［＃大見出し終わり］\r\n\r\n");
                lastChapterId = chapter.Id;
            }

            sb.Append($"［＃中見出し］{ep.EpisodeLabel}　{NormalizeAozoraInline(ep.DisplayTitle)}［＃中見出し終わり］\r\n\r\n");

            var slotMap = ep.Illustrations.ToDictionary(s => s.Id, StringComparer.OrdinalIgnoreCase);
            var referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var frontispiece = ep.Illustrations.FirstOrDefault(s => s.IsCoverOrFrontispiece);
            var body = (ep.BodyText ?? string.Empty).Replace("\r\n", "\n");

            var replaced = MarkerRegex().Replace(body, m =>
            {
                var id = m.Groups[1].Value;
                referenced.Add(id);
                if (!slotMap.TryGetValue(id, out var slot))
                    return string.Empty;
                return RenderAozoraIllustration(slot, imageMap);
            });

            if (frontispiece is not null && !referenced.Contains(frontispiece.Id) && imageMap.ContainsKey(frontispiece.Id))
            {
                sb.Append(RenderAozoraIllustration(frontispiece, imageMap).Replace("\n", "\r\n")).Append("\r\n\r\n");
                referenced.Add(frontispiece.Id);
            }

            var lines = CollapseExtraBlankLines(replaced).Trim().Split('\n');
            foreach (var rawLine in lines)
            {
                var trimmed = rawLine.Trim();
                if (trimmed is "---" or "***" or "───" or "━━━")
                {
                    sb.Append("［＃区切り線］\r\n");
                    continue;
                }

                if (trimmed.StartsWith("### ", StringComparison.Ordinal))
                {
                    sb.Append($"［＃小見出し］{NormalizeAozoraInline(trimmed[4..].Trim())}［＃小見出し終わり］\r\n");
                    continue;
                }

                if (trimmed.StartsWith("## ", StringComparison.Ordinal))
                {
                    sb.Append($"［＃中見出し］{NormalizeAozoraInline(trimmed[3..].Trim())}［＃中見出し終わり］\r\n");
                    continue;
                }

                var formatted = FormatParagraphForTextOutput(rawLine, indentFirstChar, indentDialogue);
                sb.Append(NormalizeAozoraInline(formatted)).Append("\r\n");
            }

            foreach (var orphan in ep.Illustrations.OrderBy(i => i.Order))
            {
                if (referenced.Contains(orphan.Id) || !imageMap.ContainsKey(orphan.Id))
                    continue;
                sb.Append("\r\n").Append(RenderAozoraIllustration(orphan, imageMap).Replace("\n", "\r\n")).Append("\r\n");
            }

            sb.Append("\r\n");
        }

        return sb.ToString().TrimEnd() + "\r\n";
    }

    public static string BuildHtmlDocument(
        NovelProject novel,
        IReadOnlyList<(NovelChapter? Chapter, NovelEpisode Episode, Dictionary<string, (string RelativePath, string AbsolutePath)> ImageMap)> items,
        bool isFullNovel,
        bool verticalWritingDefault,
        bool showPlaceholdersForUngenerated,
        NovelFontFamilyKind bodyFont = NovelFontFamilyKind.Mincho,
        double initialFontSize = AppSettings.DefaultPreviewFontSize,
        bool isDarkTheme = false,
        bool enableHostSync = false,
        ParagraphIndentSettings? indentSettings = null)
    {
        var content = new StringBuilder();
        string? lastChapterId = null;
        var totalChars = 0;
        var totalGeneratedImages = 0;
        var totalSlots = 0;

        foreach (var (chapter, ep, imageMap) in items)
        {
            totalChars += CountReadableChars(ep.BodyText);
            totalSlots += ep.Illustrations.Count;
            totalGeneratedImages += ep.Illustrations.Count(s => s.HasImage);

            if (isFullNovel && chapter is not null && chapter.Id != lastChapterId)
            {
                content.AppendLine($"""<h2 class="chapter-heading">{WebUtility.HtmlEncode(chapter.DisplayTitle)}</h2>""");
                lastChapterId = chapter.Id;
            }

            content.AppendLine($"""<section class="episode-block">""");
            content.AppendLine($"""<h3 class="episode-heading"><span class="ep-num">{WebUtility.HtmlEncode(ep.EpisodeLabel)}</span> {RenderInlineHtml(ep.DisplayTitle)}</h3>""");

            var slotMap = ep.Illustrations.ToDictionary(s => s.Id, StringComparer.OrdinalIgnoreCase);
            var referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var frontispiece = ep.Illustrations.FirstOrDefault(s => s.IsCoverOrFrontispiece);

            var body = (ep.BodyText ?? string.Empty).Replace("\r\n", "\n");
            var bodyMatches = MarkerRegex().Matches(body);
            foreach (Match m in bodyMatches)
            {
                referenced.Add(m.Groups[1].Value);
            }

            if (frontispiece is not null && !referenced.Contains(frontispiece.Id))
            {
                var fig = RenderHtmlIllustration(frontispiece, imageMap, showPlaceholdersForUngenerated, isFrontispiece: true);
                if (!string.IsNullOrEmpty(fig))
                {
                    content.AppendLine(fig);
                    referenced.Add(frontispiece.Id);
                }
            }

            var lines = body.Split('\n');
            foreach (var rawLine in lines)
            {
                var trimmed = rawLine.Trim();
                if (string.IsNullOrEmpty(trimmed))
                {
                    content.AppendLine("""<p class="blank-line"><br /></p>""");
                    continue;
                }

                var markerMatch = StandaloneMarkerRegex().Match(trimmed);
                if (markerMatch.Success)
                {
                    var slotId = markerMatch.Groups[1].Value;
                    if (slotMap.TryGetValue(slotId, out var slot))
                    {
                        var fig = RenderHtmlIllustration(slot, imageMap, showPlaceholdersForUngenerated, slot.IsCoverOrFrontispiece);
                        if (!string.IsNullOrEmpty(fig))
                            content.AppendLine(fig);
                    }
                    else if (showPlaceholdersForUngenerated)
                    {
                        content.AppendLine($"""<div class="ill-missing">{WebUtility.HtmlEncode(LocalizationService.Instance.Format("Preview.HtmlMissingSlot", slotId))}</div>""");
                    }
                    continue;
                }

                if (trimmed is "---" or "***" or "───" or "━━━" or "＊　＊　＊" or "* * *")
                {
                    content.AppendLine("""<div class="scene-break">＊　＊　＊</div>""");
                    continue;
                }

                if (trimmed.StartsWith("### ", StringComparison.Ordinal))
                {
                    content.AppendLine($"""<h4 class="sub-heading">{RenderInlineHtml(trimmed[4..].Trim())}</h4>""");
                    continue;
                }

                if (trimmed.StartsWith("## ", StringComparison.Ordinal))
                {
                    content.AppendLine($"""<h4 class="sub-heading">{RenderInlineHtml(trimmed[3..].Trim())}</h4>""");
                    continue;
                }

                var (displayLine, cssClass) = InspectParagraphForHtml(rawLine);

                // Replace any inline marker if mixed inside a line
                var lineHtml = MarkerRegex().Replace(displayLine, m =>
                {
                    var id = m.Groups[1].Value;
                    return slotMap.TryGetValue(id, out var slot)
                        ? RenderHtmlIllustration(slot, imageMap, showPlaceholdersForUngenerated, slot.IsCoverOrFrontispiece)
                        : string.Empty;
                });

                content.AppendLine($"""<p class="{cssClass}">{RenderInlineHtml(lineHtml)}</p>""");
            }

            foreach (var orphan in ep.Illustrations.OrderBy(i => i.Order))
            {
                if (referenced.Contains(orphan.Id))
                    continue;
                var fig = RenderHtmlIllustration(orphan, imageMap, showPlaceholdersForUngenerated, orphan.IsCoverOrFrontispiece);
                if (!string.IsNullOrEmpty(fig))
                    content.AppendLine(fig);
            }

            content.AppendLine("</section>");
        }

        var bodyClass = verticalWritingDefault ? "vertical" : "horizontal";
        var themeAttr = isDarkTheme ? "dark" : "light";
        var indent = indentSettings ?? new ParagraphIndentSettings();
        var hIndentAttr = indent.HorizontalIndentFirstChar ? "1" : "0";
        var hDialogueAttr = indent.HorizontalIndentDialogue ? "1" : "0";
        var vIndentAttr = indent.VerticalIndentFirstChar ? "1" : "0";
        var vDialogueAttr = indent.VerticalIndentDialogue ? "1" : "0";
        var clampedFontSize = AppSettings.ClampFontSize(
            initialFontSize,
            AppSettings.MinPreviewFontSize,
            AppSettings.MaxPreviewFontSize,
            AppSettings.DefaultPreviewFontSize);
        var fontSizeText = clampedFontSize.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
        var minFontText = AppSettings.MinPreviewFontSize.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
        var maxFontText = AppSettings.MaxPreviewFontSize.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
        var bodyFontCss = ThemeService.ResolvePreviewCssFontFamily(bodyFont);
        var hostSyncFlag = enableHostSync ? "true" : "false";
        var authorHtml = string.IsNullOrWhiteSpace(novel.Author)
            ? string.Empty
            : $"""<div class="novel-author">{WebUtility.HtmlEncode(novel.Author)}</div>""";

        var loc = LocalizationService.Instance;
        var htmlLang = WebUtility.HtmlEncode(loc.CurrentLanguageCode);
        var toolbarStatsHtml = WebUtility.HtmlEncode(loc.Format("Preview.HtmlToolbarStats", totalChars, totalGeneratedImages, totalSlots));
        var btnHorizontalHtml = WebUtility.HtmlEncode(loc.Get("Preview.HtmlBtnHorizontal"));
        var btnVerticalHtml = WebUtility.HtmlEncode(loc.Get("Preview.HtmlBtnVertical"));

        return $$"""
<!DOCTYPE html>
<html lang="{{htmlLang}}" data-theme="{{themeAttr}}" data-h-indent="{{hIndentAttr}}" data-h-dialogue="{{hDialogueAttr}}" data-v-indent="{{vIndentAttr}}" data-v-dialogue="{{vDialogueAttr}}">
<head>
<meta charset="utf-8" />
<meta name="viewport" content="width=device-width, initial-scale=1" />
<title>{{WebUtility.HtmlEncode(novel.DisplayTitle)}}</title>
<style>
  :root {
    --page-bg: #f4f1ea;
    --paper-bg: #fffdf8;
    --toolbar-bg: rgba(255, 253, 248, 0.94);
    --btn-bg: #ffffff;
    --ink: #24211d;
    --muted: #6e675d;
    --ruby-color: #4b453c;
    --accent: #2d6a5b;
    --accent-soft: #e6f1ee;
    --border: #e5dfd3;
    --placeholder-bg: #faf7f0;
    --placeholder-border: #c8c1b4;
    --body-font: {{bodyFontCss}};
    --font-size: {{fontSizeText}}px;
  }
  :root[data-theme="dark"] {
    --page-bg: #15181c;
    --paper-bg: #1e2228;
    --toolbar-bg: rgba(25, 28, 33, 0.94);
    --btn-bg: #262b33;
    --ink: #e8ecf0;
    --muted: #9ba6b2;
    --ruby-color: #b4bec9;
    --accent: #4ba38b;
    --accent-soft: #1b352e;
    --border: #313844;
    --placeholder-bg: #242931;
    --placeholder-border: #3e4756;
  }
  * { box-sizing: border-box; }
  body {
    margin: 0;
    background: var(--page-bg);
    color: var(--ink);
    font-family: var(--body-font);
    font-size: var(--font-size);
    line-height: 2.0;
  }
  .toolbar {
    position: sticky;
    top: 0;
    z-index: 20;
    background: var(--toolbar-bg);
    backdrop-filter: blur(6px);
    border-bottom: 1px solid var(--border);
    padding: 8px 20px;
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 12px;
    font-family: "Yu Gothic UI", "Meiryo", sans-serif;
    font-size: 12.5px;
    color: var(--muted);
  }
  .toolbar-controls {
    display: flex;
    gap: 8px;
    align-items: center;
  }
  .toolbar button {
    border: 1px solid var(--border);
    background: var(--btn-bg);
    color: var(--ink);
    border-radius: 6px;
    padding: 4px 10px;
    cursor: pointer;
    font-family: inherit;
    font-size: 12px;
  }
  .toolbar button.active {
    background: var(--accent);
    color: #ffffff;
    border-color: var(--accent);
  }
  .book-shell {
    padding: 28px 20px 64px;
  }
  .book-page {
    max-width: 740px;
    margin: 0 auto;
    background: var(--paper-bg);
    border: 1px solid var(--border);
    border-radius: 12px;
    padding: 48px 56px 64px;
    box-shadow: 0 8px 28px rgba(36, 33, 29, 0.06);
  }
  body.vertical .book-shell {
    padding: 24px 32px;
    overflow-x: auto;
    height: calc(100vh - 46px);
  }
  body.vertical .book-page {
    writing-mode: vertical-rl;
    -webkit-writing-mode: vertical-rl;
    max-width: none;
    height: 100%;
    min-height: 520px;
    margin: 0;
    padding: 40px 48px;
    display: inline-block;
  }
  .title-block {
    margin-bottom: 36px;
    padding-bottom: 20px;
    border-bottom: 1px solid var(--border);
  }
  body.vertical .title-block {
    margin-bottom: 0;
    margin-left: 44px;
    padding-bottom: 0;
    padding-left: 24px;
    border-bottom: none;
    border-left: 1px solid var(--border);
  }
  h1.novel-title {
    margin: 0 0 8px;
    font-size: 28px;
    line-height: 1.45;
    font-weight: 700;
  }
  .novel-author {
    font-size: 15px;
    color: var(--muted);
  }
  h2.chapter-heading {
    margin: 40px 0 16px;
    font-size: 22px;
    color: var(--accent);
    border-bottom: 2px solid var(--accent-soft);
    padding-bottom: 6px;
  }
  body.vertical h2.chapter-heading {
    margin: 0 36px 0 18px;
    border-bottom: none;
    border-left: 2px solid var(--accent-soft);
    padding-bottom: 0;
    padding-left: 8px;
  }
  h3.episode-heading {
    margin: 24px 0 22px;
    font-size: 20px;
    font-weight: 700;
  }
  body.vertical h3.episode-heading {
    margin: 0 28px 0 22px;
  }
  .ep-num {
    color: var(--accent);
    margin-right: 6px;
  }
  h4.sub-heading {
    margin: 24px 0 12px;
    font-size: 17px;
    color: var(--accent);
  }
  p.prose, p.dialogue {
    margin: 0 0 0.45em;
    text-align: justify;
    text-indent: 0;
  }
  :root[data-h-indent="1"] body.horizontal p.prose {
    text-indent: 1em;
  }
  :root[data-h-indent="1"][data-h-dialogue="1"] body.horizontal p.dialogue {
    text-indent: 1em;
  }
  :root[data-v-indent="1"] body.vertical p.prose {
    text-indent: 1em;
  }
  :root[data-v-indent="1"][data-v-dialogue="1"] body.vertical p.dialogue {
    text-indent: 1em;
  }
  p.pre-indented {
    text-indent: 0 !important;
  }
  body.vertical p.prose, body.vertical p.dialogue {
    margin: 0 0 0 0.45em;
  }
  p.blank-line {
    margin: 0;
    height: 1em;
  }
  body.vertical p.blank-line {
    width: 1em;
    height: auto;
  }
  .scene-break {
    text-align: center;
    color: var(--muted);
    margin: 24px 0;
    letter-spacing: 0.4em;
  }
  body.vertical .scene-break {
    margin: 0 24px;
  }
  ruby rt {
    font-size: 0.56em;
    color: var(--ruby-color);
  }
  em.sesame {
    font-style: normal;
    text-emphasis: filled dot;
    -webkit-text-emphasis: filled dot;
  }
  figure.novel-figure {
    margin: 28px 0;
    text-align: center;
  }
  body.vertical figure.novel-figure {
    margin: 0 28px;
  }
  figure.novel-figure img {
    max-width: 100%;
    max-height: 76vh;
    height: auto;
    border-radius: 8px;
    box-shadow: 0 4px 18px rgba(36, 33, 29, 0.10);
    display: block;
    margin: 0 auto;
  }
  figure.novel-figure figcaption {
    margin-top: 8px;
    font-family: "Yu Gothic UI", "Meiryo", sans-serif;
    font-size: 13px;
    color: var(--muted);
  }
  .ill-placeholder {
    margin: 24px 0;
    padding: 18px 20px;
    border: 2px dashed var(--placeholder-border);
    border-radius: 10px;
    background: var(--placeholder-bg);
    font-family: "Yu Gothic UI", "Meiryo", sans-serif;
    font-size: 13px;
    color: var(--muted);
    writing-mode: horizontal-tb;
  }
  .ill-placeholder-title {
    font-weight: 700;
    color: var(--accent);
    margin-bottom: 4px;
  }
  .ill-missing {
    padding: 10px 14px;
    background: #fef2f2;
    color: #991b1b;
    border-radius: 8px;
    font-family: "Yu Gothic UI", sans-serif;
    font-size: 13px;
    writing-mode: horizontal-tb;
  }
</style>
</head>
<body class="{{bodyClass}}">
  <div class="toolbar">
    <div>{{toolbarStatsHtml}}</div>
    <div class="toolbar-controls">
      <button id="btn-h" onclick="setWritingMode('horizontal')">{{btnHorizontalHtml}}</button>
      <button id="btn-v" onclick="setWritingMode('vertical')">{{btnVerticalHtml}}</button>
      <button onclick="adjustFont(-1)">A-</button>
      <button onclick="adjustFont(1)">A+</button>
    </div>
  </div>
  <div class="book-shell" id="shell">
    <article class="book-page">
      <header class="title-block">
        <h1 class="novel-title">{{WebUtility.HtmlEncode(novel.DisplayTitle)}}</h1>
        {{authorHtml}}
      </header>
      {{content}}
    </article>
  </div>
  <script>
    const MIN_FONT = {{minFontText}};
    const MAX_FONT = {{maxFontText}};
    const HOST_SYNC = {{hostSyncFlag}};
    let currentSize = {{fontSizeText}};
    function setWritingMode(mode) {
      document.body.className = mode;
      document.getElementById('btn-h').classList.toggle('active', mode === 'horizontal');
      document.getElementById('btn-v').classList.toggle('active', mode === 'vertical');
    }
    function applyFontSize(size, notifyHost) {
      const clamped = Math.max(MIN_FONT, Math.min(MAX_FONT, Math.round(size * 10) / 10));
      currentSize = clamped;
      document.documentElement.style.setProperty('--font-size', currentSize + 'px');
      if (notifyHost && HOST_SYNC && window.chrome && window.chrome.webview) {
        window.chrome.webview.postMessage({ type: 'previewFontSizeChanged', size: currentSize });
      }
    }
    function adjustFont(delta) {
      applyFontSize(currentSize + delta, true);
    }
    window.ainovelApplyAppearance = function(fontCss, fontSizePx, isDark, hIndent, hDialogue, vIndent, vDialogue) {
      const root = document.documentElement;
      root.setAttribute('data-theme', isDark ? 'dark' : 'light');
      if (typeof hIndent === 'boolean') root.setAttribute('data-h-indent', hIndent ? '1' : '0');
      if (typeof hDialogue === 'boolean') root.setAttribute('data-h-dialogue', hDialogue ? '1' : '0');
      if (typeof vIndent === 'boolean') root.setAttribute('data-v-indent', vIndent ? '1' : '0');
      if (typeof vDialogue === 'boolean') root.setAttribute('data-v-dialogue', vDialogue ? '1' : '0');
      if (fontCss) {
        root.style.setProperty('--body-font', fontCss);
      }
      if (typeof fontSizePx === 'number' && !isNaN(fontSizePx)) {
        applyFontSize(fontSizePx, false);
      }
    };
    window.addEventListener('wheel', function(e) {
      if (e.ctrlKey) {
        e.preventDefault();
        if (e.deltaY !== 0) {
          adjustFont(e.deltaY < 0 ? 1 : -1);
        }
      }
    }, { passive: false });
    document.getElementById('shell').addEventListener('wheel', function(e) {
      if (!e.ctrlKey && document.body.classList.contains('vertical') && Math.abs(e.deltaY) > Math.abs(e.deltaX)) {
        this.scrollLeft -= e.deltaY;
        e.preventDefault();
      }
    }, { passive: false });
    setWritingMode('{{bodyClass}}');
  </script>
</body>
</html>
""";
    }

    private static string RenderMarkdownIllustration(
        IllustrationSlot slot,
        Dictionary<string, (string RelativePath, string AbsolutePath)> imageMap)
    {
        if (imageMap.TryGetValue(slot.Id, out var img))
        {
            var alt = string.IsNullOrWhiteSpace(slot.Caption) ? slot.Title : slot.Caption;
            var md = $"![{EscapeMarkdownAlt(alt)}]({img.RelativePath})";
            return string.IsNullOrWhiteSpace(slot.Caption) ? md : $"{md}\n*{slot.Caption}*";
        }
        return string.Empty;
    }

    private static string RenderAozoraIllustration(
        IllustrationSlot slot,
        Dictionary<string, (string RelativePath, string AbsolutePath)> imageMap)
    {
        if (!imageMap.TryGetValue(slot.Id, out var img))
        {
            return string.Empty;
        }

        var desc = string.IsNullOrWhiteSpace(slot.Title) ? "挿絵" : SanitizeAozoraNote(slot.Title);
        var dims = TryReadImageDimensions(img.AbsolutePath);
        var imgTag = dims.HasValue
            ? $"［＃{desc}（{img.RelativePath}、横{dims.Value.Width}×縦{dims.Value.Height}）入る］"
            : $"［＃{desc}（{img.RelativePath}）入る］";

        if (!string.IsNullOrWhiteSpace(slot.Caption))
        {
            return $"{imgTag}\n［＃キャプション］{NormalizeAozoraInline(slot.Caption.Trim())}［＃キャプション終わり］";
        }

        return imgTag;
    }

    private static string RenderHtmlIllustration(
        IllustrationSlot slot,
        Dictionary<string, (string RelativePath, string AbsolutePath)> imageMap,
        bool showPlaceholders,
        bool isFrontispiece)
    {
        if (imageMap.TryGetValue(slot.Id, out var img))
        {
            var captionHtml = string.IsNullOrWhiteSpace(slot.Caption)
                ? string.Empty
                : $"<figcaption>{RenderInlineHtml(slot.Caption)}</figcaption>";
            var css = isFrontispiece ? "novel-figure frontispiece" : "novel-figure";
            return $"""<figure class="{css}"><img src="{img.RelativePath}" alt="{WebUtility.HtmlEncode(slot.Title)}" />{captionHtml}</figure>""";
        }

        if (!showPlaceholders)
            return string.Empty;

        var loc = LocalizationService.Instance;
        return $"""
<div class="ill-placeholder">
  <div class="ill-placeholder-title">🎨 {WebUtility.HtmlEncode(loc.Format("Preview.HtmlPlaceholderTitle", slot.StatusDisplayName, slot.Title))}</div>
  <div>{WebUtility.HtmlEncode(loc.Format("Preview.HtmlPlaceholderPlacement", slot.PlacementDescription))}</div>
  <div>{WebUtility.HtmlEncode(loc.Format("Preview.HtmlPlaceholderPrompt", slot.Prompt))}</div>
</div>
""";
    }

    /// <summary>
    /// Normalizes inline text for formal Aozora Bunko notation:
    /// - HTML <ruby>漢字<rt>かんじ</rt></ruby> -> ｜漢字《かんじ》
    /// - Half-width |親文字《ルビ》 -> ｜親文字《ルビ》
    /// - 《《傍点》》 -> ［＃傍点］傍点［＃傍点終わり］
    /// - **太字** -> ［＃太字］太字［＃太字終わり］
    /// </summary>
    public static string NormalizeAozoraInline(string text)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;

        var s = HtmlRubyRegex().Replace(text, "｜$1《$2》");
        s = HalfWidthPipeRubyRegex().Replace(s, "｜$1《$2》");
        s = EmphasisDotRegex().Replace(s, "［＃傍点］$1［＃傍点終わり］");
        s = MarkdownBoldRegex().Replace(s, "［＃太字］$1［＃太字終わり］");
        return s;
    }

    public static string ConvertRubyToPlainText(string text)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;

        var s = HtmlRubyRegex().Replace(text, "$1（$2）");
        s = ExplicitPipeRubyRegex().Replace(s, "$1（$2）");
        s = KanjiAutoRubyRegex().Replace(s, "$1（$2）");
        return s;
    }

    public static string ConvertRubyToHtmlTags(string text)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;

        var s = ExplicitPipeRubyRegex().Replace(text, "<ruby>$1<rp>（</rp><rt>$2</rt><rp>）</rp></ruby>");
        s = KanjiAutoRubyRegex().Replace(s, "<ruby>$1<rp>（</rp><rt>$2</rt><rp>）</rp></ruby>");
        s = EmphasisDotRegex().Replace(s, "<em class=\"sesame\">$1</em>");
        return s;
    }

    public static string RenderInlineHtml(string text)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;

        // First convert any existing HTML <ruby> into Aozora syntax so encoding is safe
        var normalized = HtmlRubyRegex().Replace(text, "｜$1《$2》");
        var encoded = WebUtility.HtmlEncode(normalized);
        encoded = ExplicitPipeRubyRegex().Replace(encoded, "<ruby>$1<rp>（</rp><rt>$2</rt><rp>）</rp></ruby>");
        encoded = KanjiAutoRubyRegex().Replace(encoded, "<ruby>$1<rp>（</rp><rt>$2</rt><rp>）</rp></ruby>");
        encoded = EmphasisDotRegex().Replace(encoded, "<em class=\"sesame\">$1</em>");
        encoded = MarkdownBoldRegex().Replace(encoded, "<strong>$1</strong>");
        return encoded;
    }

    /// <summary>
    /// Reads image pixel dimensions (PNG, JPEG, GIF, WebP) directly from binary headers without UI thread dependencies.
    /// </summary>
    public static (int Width, int Height)? TryReadImageDimensions(string imagePath)
    {
        if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
            return null;

        try
        {
            using var fs = File.OpenRead(imagePath);
            Span<byte> header = stackalloc byte[32];
            var read = fs.Read(header);
            if (read < 10)
                return null;

            // PNG: 89 50 4E 47 0D 0A 1A 0A, IHDR width@16, height@20 (big-endian)
            if (read >= 24 && header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47)
            {
                var w = BinaryPrimitives.ReadInt32BigEndian(header[16..20]);
                var h = BinaryPrimitives.ReadInt32BigEndian(header[20..24]);
                return w > 0 && h > 0 ? (w, h) : null;
            }

            // GIF: GIF87a / GIF89a, width@6, height@8 (little-endian)
            if (header[0] == 'G' && header[1] == 'I' && header[2] == 'F')
            {
                var w = BinaryPrimitives.ReadUInt16LittleEndian(header[6..8]);
                var h = BinaryPrimitives.ReadUInt16LittleEndian(header[8..10]);
                return w > 0 && h > 0 ? (w, h) : null;
            }

            // WebP: RIFF....WEBP
            if (read >= 30 && header[0] == 'R' && header[1] == 'I' && header[2] == 'F' && header[3] == 'F' &&
                header[8] == 'W' && header[9] == 'E' && header[10] == 'B' && header[11] == 'P')
            {
                if (header[12] == 'V' && header[13] == 'P' && header[14] == '8' && header[15] == 'X')
                {
                    var w = 1 + (header[24] | (header[25] << 8) | (header[26] << 16));
                    var h = 1 + (header[27] | (header[28] << 8) | (header[29] << 16));
                    return (w, h);
                }
                if (header[12] == 'V' && header[13] == 'P' && header[14] == '8' && header[15] == ' ' && read >= 30)
                {
                    var w = BinaryPrimitives.ReadUInt16LittleEndian(header[26..28]) & 0x3FFF;
                    var h = BinaryPrimitives.ReadUInt16LittleEndian(header[28..30]) & 0x3FFF;
                    return w > 0 && h > 0 ? (w, h) : null;
                }
                if (header[12] == 'V' && header[13] == 'P' && header[14] == '8' && header[15] == 'L' && read >= 25)
                {
                    var bits = BinaryPrimitives.ReadUInt32LittleEndian(header[21..25]);
                    var w = (int)(bits & 0x3FFF) + 1;
                    var h = (int)((bits >> 14) & 0x3FFF) + 1;
                    return (w, h);
                }
            }

            // JPEG: FF D8 ... SOF0/SOF2 markers
            if (header[0] == 0xFF && header[1] == 0xD8)
            {
                fs.Position = 2;
                var b = new byte[9];
                while (fs.Position < fs.Length)
                {
                    var markerPrefix = fs.ReadByte();
                    if (markerPrefix != 0xFF)
                        break;

                    var marker = fs.ReadByte();
                    while (marker == 0xFF) marker = fs.ReadByte();
                    if (marker < 0 || marker == 0xD9 || marker == 0xDA)
                        break;

                    var lenHi = fs.ReadByte();
                    var lenLo = fs.ReadByte();
                    if (lenHi < 0 || lenLo < 0) break;
                    var segLen = (lenHi << 8) | lenLo;
                    if (segLen < 2) break;

                    if (marker is 0xC0 or 0xC1 or 0xC2 or 0xC3 or 0xC5 or 0xC6 or 0xC7 or 0xC9 or 0xCA or 0xCB or 0xCD or 0xCE or 0xCF)
                    {
                        if (fs.Read(b, 0, 5) == 5)
                        {
                            var h = (b[1] << 8) | b[2];
                            var w = (b[3] << 8) | b[4];
                            return w > 0 && h > 0 ? (w, h) : null;
                        }
                        break;
                    }

                    fs.Position += segLen - 2;
                }
            }
        }
        catch
        {
            // Ignore image dimension probe failures
        }

        return null;
    }

    private static List<NovelEpisode> OrderEpisodes(NovelProject novel, IReadOnlyList<NovelEpisode> episodes) =>
        NovelStructureOrder.OrderEpisodes(novel, episodes);

    private static string SanitizeAozoraNote(string s) =>
        s.Replace("［", "（").Replace("］", "）").Replace("（", "(").Replace("）", ")").Trim();

    private static string EscapeMarkdownAlt(string text) =>
        text.Replace("[", "\\[").Replace("]", "\\]").Replace("\r", " ").Replace("\n", " ");

    private static string CollapseExtraBlankLines(string text) =>
        ExtraBlankLinesRegex().Replace(text, "\n\n").Trim();

    [GeneratedRegex(@"\{\{ILLUSTRATION:([a-zA-Z0-9_\-]+)\}\}")]
    public static partial Regex MarkerRegex();

    [GeneratedRegex(@"^\{\{ILLUSTRATION:([a-zA-Z0-9_\-]+)\}\}$")]
    private static partial Regex StandaloneMarkerRegex();

    [GeneratedRegex(@"[｜|]([^｜|《》\r\n]+)《([^《》\r\n]+)》")]
    private static partial Regex ExplicitPipeRubyRegex();

    [GeneratedRegex(@"\|([^｜|《》\r\n]+)《([^《》\r\n]+)》")]
    private static partial Regex HalfWidthPipeRubyRegex();

    [GeneratedRegex(@"([\u4E00-\u9FFF々〆ヵヶ]+)《([^《》\r\n]+)》")]
    private static partial Regex KanjiAutoRubyRegex();

    [GeneratedRegex(@"<ruby>\s*([^<]+?)\s*(?:<rp>[^<]*</rp>)?\s*<rt>\s*([^<]+?)\s*</rt>\s*(?:<rp>[^<]*</rp>)?\s*</ruby>", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlRubyRegex();

    [GeneratedRegex(@"《([^《》\r\n]+)》")]
    private static partial Regex RubyReadingOnlyRegex();

    [GeneratedRegex(@"《《([^《》\r\n]+)》》")]
    private static partial Regex EmphasisDotRegex();

    [GeneratedRegex(@"\*\*([^\*\r\n]+)\*\*")]
    private static partial Regex MarkdownBoldRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex ExtraBlankLinesRegex();
}
