using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using AINovelGarden.Models;

namespace AINovelGarden.Services;

public sealed class HtmlExtractedNovel
{
    public string Title { get; init; } = string.Empty;
    public string Author { get; init; } = string.Empty;
    public bool IsAozoraHtml { get; init; }
    /// <summary>
    /// Normalized intermediate text where headings are encoded as structural markers
    /// (## for chapters, ### for episodes when detected) and all ruby tags are converted
    /// to Aozora Bunko notation (｜base《rt》), ready for reuse by NovelImportService.
    /// </summary>
    public string IntermediateBody { get; init; } = string.Empty;
}

public sealed class FetchedUrlContent
{
    public required string FinalUrl { get; init; }
    public required string SuggestedFileName { get; init; }
    public required byte[] RawBytes { get; init; }
    public string? HttpCharset { get; init; }
    public string? ContentType { get; init; }
}

/// <summary>
/// Strictly static, non-executing HTML/XHTML parser and safe HTTP/HTTPS fetcher
/// tailored for Aozora Bunko XHTML (Shift_JIS / UTF-8, metadata/main_text/midashi/ruby/bibliographical exclusion)
/// as well as general HTML/XHTML novel pages.
/// </summary>
public static partial class NovelHtmlImportParser
{
    public const int MaxUrlDownloadBytes = 20 * 1024 * 1024; // 20 MB safety cap
    public const string ChapterSentinelPrefix = "@@HTML_CH@@ ";
    public const string EpisodeSentinelPrefix = "@@HTML_EP@@ ";

    private static readonly HttpClient SharedHttpClient = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 5,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli
        };
        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(20)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("AINovelGarden/0.1.8 (Static Novel Importer)");
        client.DefaultRequestHeaders.Accept.ParseAdd("text/html,application/xhtml+xml,text/plain;q=0.9,*/*;q=0.8");
        return client;
    }

    /// <summary>
    /// Extracts the first valid http:// or https:// URL from dropped browser text/URL payload
    /// (supports single-line URLs, Firefox multi-line "URL\nTitle" payloads, and null-terminated buffers).
    /// </summary>
    public static bool TryExtractHttpUrlFromDropText(string? raw, out string url)
    {
        url = string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var cleaned = raw.Replace("\0", string.Empty);
        foreach (var rawLine in cleaned.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = rawLine.Trim();
            if (candidate.Length == 0) continue;

            if (Uri.TryCreate(candidate, UriKind.Absolute, out var uri) &&
                (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            {
                url = uri.AbsoluteUri;
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Reads a Windows Internet Shortcut (.url) file read-only and extracts its http(s) URL if present.
    /// </summary>
    public static bool TryExtractUrlFromInternetShortcutFile(string filePath, out string url)
    {
        url = string.Empty;
        if (string.IsNullOrWhiteSpace(filePath) ||
            !filePath.EndsWith(".url", StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(filePath))
        {
            return false;
        }

        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            string? line;
            var linesRead = 0;
            while ((line = reader.ReadLine()) is not null && linesRead++ < 64)
            {
                var trimmed = line.Trim();
                if (trimmed.StartsWith("URL=", StringComparison.OrdinalIgnoreCase))
                {
                    return TryExtractHttpUrlFromDropText(trimmed[4..], out url);
                }
            }
        }
        catch
        {
            // Ignore unreadable shortcut files
        }

        return false;
    }

    /// <summary>
    /// Downloads raw bytes from an HTTP/HTTPS URL statically without executing any script or rendering HTML.
    /// </summary>
    public static async Task<FetchedUrlContent> FetchUrlStaticAsync(
        string url,
        CancellationToken ct = default,
        HttpClient? httpClientOverride = null)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            throw new ArgumentException(LocalizationService.Instance.Get("Import.Error.InvalidUrl"), nameof(url));
        }

        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException(LocalizationService.Instance.Get("Import.Error.UnsupportedUrlScheme"));
        }

        var client = httpClientOverride ?? SharedHttpClient;
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();

        if (response.Content.Headers.ContentLength is > MaxUrlDownloadBytes)
        {
            throw new InvalidOperationException(LocalizationService.Instance.Get("Import.Error.UrlTooLarge"));
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var ms = new MemoryStream();
        var buffer = new byte[16384];
        int read;
        while ((read = await stream.ReadAsync(buffer, ct)) > 0)
        {
            if (ms.Length + read > MaxUrlDownloadBytes)
            {
                throw new InvalidOperationException(LocalizationService.Instance.Get("Import.Error.UrlTooLarge"));
            }
            ms.Write(buffer, 0, read);
        }

        var finalUri = response.RequestMessage?.RequestUri ?? uri;
        var suggestedName = Path.GetFileName(finalUri.AbsolutePath);
        if (string.IsNullOrWhiteSpace(suggestedName))
        {
            suggestedName = "imported.html";
        }
        else if (!Path.HasExtension(suggestedName))
        {
            var mediaType = response.Content.Headers.ContentType?.MediaType ?? string.Empty;
            suggestedName += mediaType.Contains("html", StringComparison.OrdinalIgnoreCase) ? ".html" : ".txt";
        }

        return new FetchedUrlContent
        {
            FinalUrl = finalUri.AbsoluteUri,
            SuggestedFileName = suggestedName,
            RawBytes = ms.ToArray(),
            HttpCharset = response.Content.Headers.ContentType?.CharSet?.Trim('"', '\'', ' '),
            ContentType = response.Content.Headers.ContentType?.MediaType
        };
    }

    /// <summary>
    /// Inspects ASCII header bytes of HTML/XHTML for explicit encoding declarations
    /// (&lt;?xml ... encoding="..."?&gt; or &lt;meta ... charset=...&gt;).
    /// </summary>
    public static string? DetectDeclaredHtmlCharset(byte[] bytes, string? httpCharset = null)
    {
        if (bytes.Length > 0)
        {
            var headLen = Math.Min(bytes.Length, 4096);
            var asciiHead = Encoding.ASCII.GetString(bytes, 0, headLen);

            var xmlMatch = XmlEncodingDeclRegex().Match(asciiHead);
            if (xmlMatch.Success)
            {
                var enc = xmlMatch.Groups[1].Value.Trim();
                if (!string.IsNullOrEmpty(enc)) return enc;
            }

            var metaMatch = HtmlMetaCharsetRegex().Match(asciiHead);
            if (metaMatch.Success)
            {
                var enc = metaMatch.Groups[1].Value.Trim();
                if (!string.IsNullOrEmpty(enc)) return enc;
            }
        }

        return string.IsNullOrWhiteSpace(httpCharset) ? null : httpCharset.Trim();
    }

    public static bool LooksLikeHtmlDocument(string fileName, string text)
    {
        var ext = Path.GetExtension(fileName);
        if (ext.Equals(".html", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".htm", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".xhtml", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var head = text.Length > 2048 ? text[..2048] : text;
        return HtmlDocumentSniffRegex().IsMatch(head);
    }

    /// <summary>
    /// Statically extracts title, author, chapter/section headings, paragraphs, and Aozora-formatted ruby
    /// from an HTML or XHTML document without executing any script.
    /// </summary>
    public static HtmlExtractedNovel ParseHtml(string html, string fallbackTitle, bool stripAozoraFooterAndMeta = true)
    {
        var normalized = ParagraphLockDocument.NormalizeLineEndings(html);

        // 1. Remove non-content active/style/comment elements strictly first
        var safeHtml = HtmlCommentRegex().Replace(normalized, string.Empty);
        safeHtml = ScriptStyleTagRegex().Replace(safeHtml, string.Empty);

        // 2. Extract metadata (Title / Author) from Aozora classes, Dublin Core <meta>, and generic HTML tags
        var isAozora = AozoraHtmlSignalRegex().IsMatch(safeHtml);
        var title = ExtractTitle(safeHtml, fallbackTitle);
        var author = ExtractAuthor(safeHtml);

        // 3. Isolate main novel body container
        var bodyHtml = ExtractMainBodyFragment(safeHtml, isAozora, stripAozoraFooterAndMeta);

        // 4. Convert ruby tags (XHTML <ruby><rb>..</rb><rp>..</rp><rt>..</rt><rp>..</rp></ruby> and HTML5 <ruby>base<rt>rt</rt></ruby>)
        //    strictly into Aozora Bunko notation: ｜base《rt》
        bodyHtml = ConvertAllHtmlRubyToAozora(bodyHtml);

        // 5. Preserve Aozora gaiji <img class="gaiji" alt="※(...)" /> text before stripping tags
        bodyHtml = GaijiImageTagRegex().Replace(bodyHtml, m => WebUtility.HtmlDecode(m.Groups[1].Value));

        // 6. Determine heading level mapping (o-midashi / naka-midashi / ko-midashi or h2 / h3 / h4)
        var hasOMidashi = AozoraOMidashiRegex().IsMatch(bodyHtml);
        var hasNakaMidashi = AozoraNakaMidashiRegex().IsMatch(bodyHtml);
        var hasKoMidashi = AozoraKoMidashiRegex().IsMatch(bodyHtml);

        var hasGenericH2 = GenericH2Regex().IsMatch(bodyHtml);
        var hasGenericH3 = GenericH3Regex().IsMatch(bodyHtml);

        // Replace headings with structural sentinel lines so NovelImportService's splitter reuses all modes cleanly
        bodyHtml = HtmlHeadingElementRegex().Replace(bodyHtml, m =>
        {
            var tagName = m.Groups[1].Value.ToLowerInvariant(); // h1..h6
            var attrs = m.Groups[2].Value;
            var innerRaw = m.Groups[3].Value;
            var innerText = CleanInlineHtmlToPlainText(innerRaw).Trim();
            if (string.IsNullOrWhiteSpace(innerText))
            {
                return "\n";
            }

            // Skip duplicate H1 matching the extracted document title at top of body
            if (tagName == "h1" && string.Equals(innerText, title, StringComparison.Ordinal))
            {
                return "\n";
            }

            bool isChapter;
            if (attrs.Contains("o-midashi", StringComparison.OrdinalIgnoreCase))
            {
                isChapter = true;
            }
            else if (attrs.Contains("naka-midashi", StringComparison.OrdinalIgnoreCase))
            {
                isChapter = !hasOMidashi && hasKoMidashi;
            }
            else if (attrs.Contains("ko-midashi", StringComparison.OrdinalIgnoreCase))
            {
                isChapter = false;
            }
            else if (tagName is "h1" or "h2")
            {
                isChapter = hasGenericH3 || (tagName == "h1" && hasGenericH2);
            }
            else
            {
                isChapter = false;
            }

            var prefix = isChapter ? ChapterSentinelPrefix : EpisodeSentinelPrefix;
            return $"\n\n{prefix}{innerText}\n\n";
        });

        // 7. Convert horizontal rules and structural line/paragraph breaks without doubling source newlines
        bodyHtml = HrTagRegex().Replace(bodyHtml, "\n\n───\n\n");
        bodyHtml = BrTagRegex().Replace(bodyHtml, "\n");
        bodyHtml = BlockCloseTagRegex().Replace(bodyHtml, "\n");
        bodyHtml = BlockOpenTagRegex().Replace(bodyHtml, m =>
            m.Index > 0 && bodyHtml[m.Index - 1] == '\n' ? string.Empty : "\n");

        // 8. Strip all remaining HTML tags and decode entities
        var plain = AnyHtmlTagRegex().Replace(bodyHtml, string.Empty);
        plain = WebUtility.HtmlDecode(plain);

        // Normalize whitespace per line while preserving intentional leading full-width Japanese indent '　'
        var rawLines = ParagraphLockDocument.NormalizeLineEndings(plain).Split('\n');
        var cleanedLines = new List<string>(rawLines.Length);
        foreach (var rawLine in rawLines)
        {
            var line = rawLine.Replace('\u00A0', ' ').TrimEnd(' ', '\t');
            // Trim ASCII spaces/tabs at line start (HTML source indentation) but preserve full-width '　'
            line = line.TrimStart(' ', '\t');
            cleanedLines.Add(line);
        }

        var intermediate = CollapseMultiBlankLines(string.Join("\n", cleanedLines)).Trim('\r', '\n', ' ', '\t');

        return new HtmlExtractedNovel
        {
            Title = title,
            Author = author,
            IsAozoraHtml = isAozora,
            IntermediateBody = intermediate
        };
    }

    public static string ConvertAllHtmlRubyToAozora(string html)
    {
        if (string.IsNullOrEmpty(html) || !html.Contains("<ruby", StringComparison.OrdinalIgnoreCase))
        {
            return html;
        }

        return FullRubyBlockRegex().Replace(html, m =>
        {
            var inner = m.Groups[1].Value;
            // Remove <rp>...</rp> fallback parentheses completely
            inner = RpTagRegex().Replace(inner, string.Empty);

            // Handle sequential <rb>...</rb><rt>...</rt> pairs or plain text + <rt>...</rt> pairs
            var sb = new StringBuilder();
            var rtMatches = RtTagRegex().Matches(inner);
            if (rtMatches.Count == 0)
            {
                return CleanInlineHtmlToPlainText(inner);
            }

            var cursor = 0;
            foreach (Match rt in rtMatches)
            {
                var beforeSegment = inner[cursor..rt.Index];
                var baseText = CleanInlineHtmlToPlainText(beforeSegment).Trim();
                var rtText = CleanInlineHtmlToPlainText(rt.Groups[1].Value).Trim();

                if (!string.IsNullOrEmpty(baseText) && !string.IsNullOrEmpty(rtText))
                {
                    sb.Append('｜').Append(baseText).Append('《').Append(rtText).Append('》');
                }
                else
                {
                    sb.Append(baseText);
                }

                cursor = rt.Index + rt.Length;
            }

            if (cursor < inner.Length)
            {
                sb.Append(CleanInlineHtmlToPlainText(inner[cursor..]));
            }

            return sb.ToString();
        });
    }

    private static string ExtractTitle(string safeHtml, string fallbackTitle)
    {
        // Priority 1: Aozora <h1 class="title">...</h1>
        var h1Title = AozoraTitleElementRegex().Match(safeHtml);
        if (h1Title.Success)
        {
            var t = CleanInlineHtmlToPlainText(h1Title.Groups[1].Value).Trim();
            if (!string.IsNullOrWhiteSpace(t)) return t;
        }

        // Priority 2: Dublin Core <meta name="DC.Title" content="..." />
        var dcTitle = MetaDcTitleRegex().Match(safeHtml);
        if (dcTitle.Success)
        {
            var t = WebUtility.HtmlDecode(dcTitle.Groups[1].Value).Trim();
            if (!string.IsNullOrWhiteSpace(t)) return t;
        }

        // Priority 3: First <h1>...</h1>
        var h1Any = FirstH1Regex().Match(safeHtml);
        if (h1Any.Success)
        {
            var t = CleanInlineHtmlToPlainText(h1Any.Groups[1].Value).Trim();
            if (!string.IsNullOrWhiteSpace(t)) return t;
        }

        // Priority 4: <title>...</title>
        var titleTag = HtmlTitleTagRegex().Match(safeHtml);
        if (titleTag.Success)
        {
            var t = CleanInlineHtmlToPlainText(titleTag.Groups[1].Value).Trim();
            if (!string.IsNullOrWhiteSpace(t)) return t;
        }

        return fallbackTitle;
    }

    private static string ExtractAuthor(string safeHtml)
    {
        // Priority 1: Aozora <h2 class="author">...</h2>
        var aozoraAuthor = AozoraAuthorElementRegex().Match(safeHtml);
        if (aozoraAuthor.Success)
        {
            var a = CleanInlineHtmlToPlainText(aozoraAuthor.Groups[1].Value).Trim();
            if (!string.IsNullOrWhiteSpace(a)) return a;
        }

        // Priority 2: Dublin Core <meta name="DC.Creator" content="..." /> or <meta name="author" content="..." />
        var dcCreator = MetaAuthorRegex().Match(safeHtml);
        if (dcCreator.Success)
        {
            var a = WebUtility.HtmlDecode(dcCreator.Groups[1].Value).Trim();
            if (!string.IsNullOrWhiteSpace(a)) return a;
        }

        return string.Empty;
    }

    private static string ExtractMainBodyFragment(string safeHtml, bool isAozora, bool stripAozoraFooterAndMeta)
    {
        // If Aozora Bunko <div class="main_text"> exists, extract its exact balanced inner HTML!
        // This guarantees <div class="metadata">, <div class="bibliographical_information">,
        // <div class="notation_notes">, <div class="after_text">, and <div id="card"> NEVER leak into prose.
        var mainTextMatch = AozoraMainTextOpenDivRegex().Match(safeHtml);
        if (mainTextMatch.Success)
        {
            var inner = ExtractBalancedTagInnerHtml(safeHtml, mainTextMatch.Index, mainTextMatch.Length, "div");
            if (!string.IsNullOrEmpty(inner))
            {
                return inner;
            }
        }

        // Generic HTML: prefer <body>, then <article> / <main> if present
        var bodyMatch = HtmlBodyElementRegex().Match(safeHtml);
        var fragment = bodyMatch.Success ? bodyMatch.Groups[1].Value : safeHtml;

        var articleMatch = ArticleOrMainOpenTagRegex().Match(fragment);
        if (articleMatch.Success)
        {
            var tagName = articleMatch.Groups[1].Value.ToLowerInvariant();
            var inner = ExtractBalancedTagInnerHtml(fragment, articleMatch.Index, articleMatch.Length, tagName);
            if (!string.IsNullOrWhiteSpace(inner))
            {
                fragment = inner;
            }
        }

        // Remove excluded non-story blocks (metadata, colophon/bibliographical, notation_notes, card, nav, header, footer, aside)
        if (stripAozoraFooterAndMeta || isAozora)
        {
            fragment = StripBalancedDivsByPredicate(fragment, AozoraExcludedDivOpenRegex());
        }
        fragment = GenericNonBodyElementsRegex().Replace(fragment, string.Empty);

        return fragment;
    }

    private static string StripBalancedDivsByPredicate(string html, Regex openDivRegex)
    {
        var result = html;
        var guard = 0;
        while (guard++ < 32)
        {
            var m = openDivRegex.Match(result);
            if (!m.Success) break;
            var endIdx = FindBalancedTagEndExclusive(result, m.Index, m.Length, "div");
            if (endIdx <= m.Index) break;
            result = result[..m.Index] + result[endIdx..];
        }
        return result;
    }

    private static string ExtractBalancedTagInnerHtml(string html, int openStart, int openLength, string tagName)
    {
        var contentStart = openStart + openLength;
        var endExclusive = FindBalancedTagEndExclusive(html, openStart, openLength, tagName);
        if (endExclusive <= contentStart) return string.Empty;

        var closeTagLen = $"</{tagName}>".Length;
        var contentEnd = Math.Max(contentStart, endExclusive - closeTagLen);
        return html[contentStart..contentEnd];
    }

    private static int FindBalancedTagEndExclusive(string html, int openStart, int openLength, string tagName)
    {
        var tagPattern = new Regex($@"<(/?){Regex.Escape(tagName)}(?:\s[^>]*)?(/?)>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var depth = 1;
        var pos = openStart + openLength;

        while (pos < html.Length)
        {
            var m = tagPattern.Match(html, pos);
            if (!m.Success)
            {
                return html.Length;
            }

            var isClosing = m.Groups[1].Value == "/";
            var isSelfClosing = m.Groups[2].Value == "/";
            if (!isSelfClosing)
            {
                depth += isClosing ? -1 : 1;
                if (depth == 0)
                {
                    return m.Index + m.Length;
                }
            }

            pos = m.Index + m.Length;
        }

        return html.Length;
    }

    private static string CleanInlineHtmlToPlainText(string fragment)
    {
        if (string.IsNullOrEmpty(fragment)) return string.Empty;
        var s = AnyHtmlTagRegex().Replace(fragment, string.Empty);
        s = WebUtility.HtmlDecode(s);
        return s.Replace('\r', ' ').Replace('\n', ' ');
    }

    private static string CollapseMultiBlankLines(string text)
    {
        while (text.Contains("\n\n\n", StringComparison.Ordinal))
        {
            text = text.Replace("\n\n\n", "\n\n", StringComparison.Ordinal);
        }
        return text;
    }

    [GeneratedRegex(@"<\?xml[^>]+encoding\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex XmlEncodingDeclRegex();

    [GeneratedRegex(@"<meta[^>]+charset\s*=\s*[""']?\s*([A-Za-z0-9_\-]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HtmlMetaCharsetRegex();

    [GeneratedRegex(@"^\s*(?:<\?xml|<!DOCTYPE\s+html|<html\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HtmlDocumentSniffRegex();

    [GeneratedRegex(@"<!--[\s\S]*?-->", RegexOptions.CultureInvariant)]
    private static partial Regex HtmlCommentRegex();

    [GeneratedRegex(@"<(script|style|noscript)\b[^>]*>[\s\S]*?</\1>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ScriptStyleTagRegex();

    [GeneratedRegex(@"class\s*=\s*[""'][^""']*(?:main_text|bibliographical_information|o-midashi|naka-midashi|ko-midashi)[^""']*[""']|青空文庫", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AozoraHtmlSignalRegex();

    [GeneratedRegex(@"<h1[^>]*class\s*=\s*[""'][^""']*\btitle\b[^""']*[""'][^>]*>([\s\S]*?)</h1>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AozoraTitleElementRegex();

    [GeneratedRegex(@"<h2[^>]*class\s*=\s*[""'][^""']*\bauthor\b[^""']*[""'][^>]*>([\s\S]*?)</h2>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AozoraAuthorElementRegex();

    [GeneratedRegex(@"<meta[^>]+name\s*=\s*[""']DC\.Title[""'][^>]+content\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MetaDcTitleRegex();

    [GeneratedRegex(@"<meta[^>]+name\s*=\s*[""'](?:DC\.Creator|author)[""'][^>]+content\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MetaAuthorRegex();

    [GeneratedRegex(@"<h1\b[^>]*>([\s\S]*?)</h1>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FirstH1Regex();

    [GeneratedRegex(@"<title\b[^>]*>([\s\S]*?)</title>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HtmlTitleTagRegex();

    [GeneratedRegex(@"<div[^>]*class\s*=\s*[""'][^""']*\bmain_text\b[^""']*[""'][^>]*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AozoraMainTextOpenDivRegex();

    [GeneratedRegex(@"<body\b[^>]*>([\s\S]*?)</body>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HtmlBodyElementRegex();

    [GeneratedRegex(@"<(article|main)\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ArticleOrMainOpenTagRegex();

    [GeneratedRegex(@"<div[^>]*(?:class\s*=\s*[""'][^""']*\b(?:metadata|bibliographical_information|notation_notes|after_text)\b[^""']*[""']|id\s*=\s*[""'](?:card|contents)[""'])[^>]*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AozoraExcludedDivOpenRegex();

    [GeneratedRegex(@"<(nav|header|footer|aside)\b[^>]*>[\s\S]*?</\1>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GenericNonBodyElementsRegex();

    [GeneratedRegex(@"<ruby\b[^>]*>([\s\S]*?)</ruby>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FullRubyBlockRegex();

    [GeneratedRegex(@"<rp\b[^>]*>[\s\S]*?</rp>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RpTagRegex();

    [GeneratedRegex(@"<rt\b[^>]*>([\s\S]*?)</rt>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RtTagRegex();

    [GeneratedRegex(@"<img[^>]*alt\s*=\s*[""']([^""']*)[""'][^>]*/?>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GaijiImageTagRegex();

    [GeneratedRegex(@"class\s*=\s*[""'][^""']*o-midashi[^""']*[""']", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AozoraOMidashiRegex();

    [GeneratedRegex(@"class\s*=\s*[""'][^""']*naka-midashi[^""']*[""']", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AozoraNakaMidashiRegex();

    [GeneratedRegex(@"class\s*=\s*[""'][^""']*ko-midashi[^""']*[""']", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AozoraKoMidashiRegex();

    [GeneratedRegex(@"<h2\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GenericH2Regex();

    [GeneratedRegex(@"<h3\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GenericH3Regex();

    [GeneratedRegex(@"<(h[1-6])\b([^>]*)>([\s\S]*?)</\1>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HtmlHeadingElementRegex();

    [GeneratedRegex(@"<hr\b[^>]*/?>[ \t]*\n?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HrTagRegex();

    [GeneratedRegex(@"<br\b[^>]*/?>[ \t]*\n?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BrTagRegex();

    [GeneratedRegex(@"</(?:p|div|section|article|li|blockquote|tr|dt|dd)>[ \t]*\n?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BlockCloseTagRegex();

    [GeneratedRegex(@"<(?:p|div|section|article|li|blockquote|tr|dt|dd)\b[^>]*>[ \t]*\n?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BlockOpenTagRegex();

    [GeneratedRegex(@"<[^>]+>", RegexOptions.CultureInvariant)]
    private static partial Regex AnyHtmlTagRegex();
}
