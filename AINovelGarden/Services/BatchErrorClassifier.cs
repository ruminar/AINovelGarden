using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using AINovelGarden.Models;

namespace AINovelGarden.Services;

/// <summary>
/// Classifies batch execution errors into:
/// - GlobalHalt: infrastructure / environment errors that would fail every subsequent novel
///   (LLM server unreachable, API quota/rate limit exceeded, disk full / write permission error).
/// - NovelSpecific: errors isolated to a single novel/episode (generation failure, JSON parse failure,
///   context overflow, missing episode data), allowing multi-novel batch execution to continue to the next novel.
/// </summary>
public static class BatchErrorClassifier
{
    private const int HResultDiskFull = unchecked((int)0x80070070);
    private const int HResultHandleDiskFull = unchecked((int)0x80070027);

    public static BatchErrorSeverity Classify(Exception? exception, string? errorMessage = null)
    {
        if (exception is not null)
        {
            for (var cur = exception; cur is not null; cur = cur.InnerException)
            {
                if (cur is HttpRequestException or SocketException or UnauthorizedAccessException)
                {
                    return BatchErrorSeverity.GlobalHalt;
                }

                if (cur is IOException ioEx &&
                    (ioEx.HResult == HResultDiskFull || ioEx.HResult == HResultHandleDiskFull))
                {
                    return BatchErrorSeverity.GlobalHalt;
                }
            }
        }

        var text = string.IsNullOrWhiteSpace(errorMessage)
            ? (exception?.Message ?? string.Empty)
            : errorMessage;

        if (string.IsNullOrWhiteSpace(text))
        {
            return BatchErrorSeverity.NovelSpecific;
        }

        // 1. LLM server unreachable / connection refused / repeated connection failure
        if (ContainsAny(text,
            "connection refused",
            "actively refused",
            "no connection could be made",
            "host not found",
            "name or service not known",
            "接続できません",
            "接続に失敗",
            "接続エラー",
            "サーバーに接続",
            "unreachable"))
        {
            return BatchErrorSeverity.GlobalHalt;
        }

        // 2. API quota / rate limit exceeded
        if (ContainsAny(text,
            "429",
            "quota",
            "rate limit",
            "too many requests",
            "insufficient_quota",
            "resource_exhausted",
            "利用枠",
            "クォータ",
            "上限に達し"))
        {
            return BatchErrorSeverity.GlobalHalt;
        }

        // 3. Disk full / storage write failure
        if (ContainsAny(text,
            "disk full",
            "not enough space",
            "there is not enough space",
            "no space left",
            "空き容量",
            "容量が不足",
            "ディスク容量"))
        {
            return BatchErrorSeverity.GlobalHalt;
        }

        return BatchErrorSeverity.NovelSpecific;
    }

    private static bool ContainsAny(string text, params string[] needles)
    {
        foreach (var n in needles)
        {
            if (text.Contains(n, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }
}
