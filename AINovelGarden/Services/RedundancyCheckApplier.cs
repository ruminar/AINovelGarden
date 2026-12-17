using System.Text;
using System.Text.RegularExpressions;
using AINovelGarden.Models;

namespace AINovelGarden.Services;

public enum RedundancyApplyStatus
{
    Applied,
    BodyModifiedSinceCheck,
    NotFound,
    NoChange,
    UnsafeIllustrationChange,
    NoApplicableSuggestions
}

public sealed class RedundancyApplyResult
{
    public RedundancyApplyStatus Status { get; init; }
    public string UpdatedBody { get; init; } = string.Empty;
    public List<string> AppliedIds { get; init; } = [];
    public List<string> SkippedIds { get; init; } = [];
    public int AppliedCount => AppliedIds.Count;
    public int SkippedCount => SkippedIds.Count;
}

/// <summary>
/// Safely applies approved redundancy-check edits to the current episode body text
/// without regenerating the full text, rejecting any edit if the manuscript has been
/// modified since the check baseline or if an illustration marker would be removed.
/// </summary>
public static partial class RedundancyCheckApplier
{
    [GeneratedRegex(@"\{\{ILLUSTRATION:[^}]+\}\}", RegexOptions.CultureInvariant)]
    private static partial Regex IllustrationMarkerRegex();

    public static bool TryLocateSpan(string body, string beforeText, out int start, out int length)
    {
        start = -1;
        length = 0;

        if (string.IsNullOrEmpty(body) || string.IsNullOrEmpty(beforeText))
        {
            return false;
        }

        var directIdx = body.IndexOf(beforeText, StringComparison.Ordinal);
        if (directIdx >= 0)
        {
            start = directIdx;
            length = beforeText.Length;
            return true;
        }

        // Fallback: line-ending normalized exact search (\r\n / \r <-> \n) mapped back to original indices
        var normBefore = NormalizeToLf(beforeText);
        if (string.IsNullOrEmpty(normBefore))
        {
            return false;
        }

        var (normBody, mapToOriginal) = BuildNormalizedWithIndexMap(body);
        var normIdx = normBody.IndexOf(normBefore, StringComparison.Ordinal);
        if (normIdx < 0)
        {
            return false;
        }

        start = mapToOriginal[normIdx];
        var end = mapToOriginal[normIdx + normBefore.Length];
        length = end - start;
        return length > 0;
    }

    public static RedundancyApplyResult ApplySingle(
        string currentBody,
        string? expectedBaselineBody,
        RedundancySuggestion suggestion)
    {
        if (expectedBaselineBody is null || !string.Equals(currentBody, expectedBaselineBody, StringComparison.Ordinal))
        {
            return new RedundancyApplyResult
            {
                Status = RedundancyApplyStatus.BodyModifiedSinceCheck,
                UpdatedBody = currentBody,
                SkippedIds = [suggestion.Id]
            };
        }

        if (string.IsNullOrEmpty(suggestion.BeforeText))
        {
            return new RedundancyApplyResult
            {
                Status = RedundancyApplyStatus.NotFound,
                UpdatedBody = currentBody,
                SkippedIds = [suggestion.Id]
            };
        }

        if (string.Equals(NormalizeToLf(suggestion.BeforeText), NormalizeToLf(suggestion.AfterText), StringComparison.Ordinal))
        {
            return new RedundancyApplyResult
            {
                Status = RedundancyApplyStatus.NoChange,
                UpdatedBody = currentBody,
                SkippedIds = [suggestion.Id]
            };
        }

        if (!PreservesIllustrationMarkers(suggestion.BeforeText, suggestion.AfterText))
        {
            return new RedundancyApplyResult
            {
                Status = RedundancyApplyStatus.UnsafeIllustrationChange,
                UpdatedBody = currentBody,
                SkippedIds = [suggestion.Id]
            };
        }

        if (!TryLocateSpan(currentBody, suggestion.BeforeText, out var start, out var length))
        {
            return new RedundancyApplyResult
            {
                Status = RedundancyApplyStatus.NotFound,
                UpdatedBody = currentBody,
                SkippedIds = [suggestion.Id]
            };
        }

        var useCrLf = currentBody.Contains("\r\n", StringComparison.Ordinal);
        var (adjStart, adjEnd, replacement) = ComputeEffectiveReplacement(currentBody, start, start + length, suggestion.AfterText, useCrLf);
        var updated = currentBody[..adjStart] + replacement + currentBody[adjEnd..];

        return new RedundancyApplyResult
        {
            Status = RedundancyApplyStatus.Applied,
            UpdatedBody = updated,
            AppliedIds = [suggestion.Id]
        };
    }

    public static RedundancyApplyResult ApplyBatch(
        string currentBody,
        string? expectedBaselineBody,
        IReadOnlyList<RedundancySuggestion> suggestions)
    {
        if (expectedBaselineBody is null || !string.Equals(currentBody, expectedBaselineBody, StringComparison.Ordinal))
        {
            return new RedundancyApplyResult
            {
                Status = RedundancyApplyStatus.BodyModifiedSinceCheck,
                UpdatedBody = currentBody,
                SkippedIds = suggestions.Select(s => s.Id).ToList()
            };
        }

        if (suggestions.Count == 0)
        {
            return new RedundancyApplyResult
            {
                Status = RedundancyApplyStatus.NoApplicableSuggestions,
                UpdatedBody = currentBody
            };
        }

        var useCrLf = currentBody.Contains("\r\n", StringComparison.Ordinal);
        var candidates = new List<(int Start, int End, string Replacement, string Id, int Order)>();
        var skippedIds = new List<string>();

        for (var i = 0; i < suggestions.Count; i++)
        {
            var s = suggestions[i];
            if (string.IsNullOrEmpty(s.BeforeText) ||
                string.Equals(NormalizeToLf(s.BeforeText), NormalizeToLf(s.AfterText), StringComparison.Ordinal) ||
                !PreservesIllustrationMarkers(s.BeforeText, s.AfterText) ||
                !TryLocateSpan(currentBody, s.BeforeText, out var start, out var length))
            {
                skippedIds.Add(s.Id);
                continue;
            }

            var (adjStart, adjEnd, replacement) = ComputeEffectiveReplacement(currentBody, start, start + length, s.AfterText, useCrLf);
            candidates.Add((adjStart, adjEnd, replacement, s.Id, i));
        }

        if (candidates.Count == 0)
        {
            return new RedundancyApplyResult
            {
                Status = RedundancyApplyStatus.NoApplicableSuggestions,
                UpdatedBody = currentBody,
                SkippedIds = skippedIds
            };
        }

        // Select non-overlapping spans in document order
        var ordered = candidates.OrderBy(c => c.Start).ThenBy(c => c.Order).ToList();
        var selected = new List<(int Start, int End, string Replacement, string Id)>();
        var lastEnd = -1;
        foreach (var item in ordered)
        {
            if (item.Start < lastEnd)
            {
                skippedIds.Add(item.Id);
                continue;
            }
            selected.Add((item.Start, item.End, item.Replacement, item.Id));
            lastEnd = item.End;
        }

        // Apply from back to front so earlier indices stay valid
        var sb = new StringBuilder(currentBody);
        for (var i = selected.Count - 1; i >= 0; i--)
        {
            var span = selected[i];
            sb.Remove(span.Start, span.End - span.Start);
            if (!string.IsNullOrEmpty(span.Replacement))
            {
                sb.Insert(span.Start, span.Replacement);
            }
        }

        return new RedundancyApplyResult
        {
            Status = RedundancyApplyStatus.Applied,
            UpdatedBody = sb.ToString(),
            AppliedIds = selected.Select(s => s.Id).ToList(),
            SkippedIds = skippedIds
        };
    }

    private static (int Start, int End, string Replacement) ComputeEffectiveReplacement(
        string body,
        int start,
        int end,
        string afterText,
        bool useCrLf)
    {
        if (string.IsNullOrEmpty(afterText))
        {
            // If deleting an entire standalone line, remove one adjacent line break cleanly.
            var atLineStart = start == 0 || body[start - 1] == '\n';
            var atLineEnd = end == body.Length || body[end] == '\r' || body[end] == '\n';
            if (atLineStart && atLineEnd)
            {
                if (end < body.Length)
                {
                    if (body[end] == '\r' && end + 1 < body.Length && body[end + 1] == '\n')
                    {
                        end += 2;
                    }
                    else if (body[end] == '\n' || body[end] == '\r')
                    {
                        end += 1;
                    }
                }
                else if (start > 0)
                {
                    if (start >= 2 && body[start - 2] == '\r' && body[start - 1] == '\n')
                    {
                        start -= 2;
                    }
                    else if (body[start - 1] == '\n' || body[start - 1] == '\r')
                    {
                        start -= 1;
                    }
                }
            }
            return (start, end, string.Empty);
        }

        var normalizedAfter = NormalizeToLf(afterText);
        var styledAfter = useCrLf ? normalizedAfter.Replace("\n", "\r\n", StringComparison.Ordinal) : normalizedAfter;
        return (start, end, styledAfter);
    }

    private static bool PreservesIllustrationMarkers(string beforeText, string afterText)
    {
        var beforeMatches = IllustrationMarkerRegex().Matches(beforeText);
        if (beforeMatches.Count == 0)
        {
            return true;
        }

        var afterCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (Match m in IllustrationMarkerRegex().Matches(afterText ?? string.Empty))
        {
            afterCounts[m.Value] = afterCounts.TryGetValue(m.Value, out var c) ? c + 1 : 1;
        }

        foreach (Match m in beforeMatches)
        {
            if (!afterCounts.TryGetValue(m.Value, out var count) || count <= 0)
            {
                return false;
            }
            afterCounts[m.Value] = count - 1;
        }

        return true;
    }

    private static string NormalizeToLf(string text)
        => string.IsNullOrEmpty(text)
            ? string.Empty
            : text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\r", "\n", StringComparison.Ordinal);

    private static (string Normalized, int[] MapToOriginal) BuildNormalizedWithIndexMap(string text)
    {
        var sb = new StringBuilder(text.Length);
        var map = new List<int>(text.Length + 1);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\r')
            {
                map.Add(i);
                sb.Append('\n');
                if (i + 1 < text.Length && text[i + 1] == '\n')
                {
                    i++;
                }
            }
            else
            {
                map.Add(i);
                sb.Append(text[i]);
            }
        }
        map.Add(text.Length);
        return (sb.ToString(), map.ToArray());
    }
}
