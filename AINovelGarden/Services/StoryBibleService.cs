using System.Text;
using AINovelGarden.Models;

namespace AINovelGarden.Services;

/// <summary>
/// Manages Story Bible serialization to human-readable Markdown, AI prompt context generation,
/// and adopting AI-extracted setting candidates cleanly into a NovelProject's StoryBible.
/// </summary>
public static class StoryBibleService
{
    public static string BuildPromptContext(
        NovelProject novel,
        IReadOnlyList<NovelEpisode>? previousEpisodes = null,
        bool includeResolvedForeshadowing = false)
    {
        var sb = new StringBuilder();
        var bible = novel.Bible;

        sb.AppendLine($"## 作品情報: {novel.DisplayTitle}");
        if (!string.IsNullOrWhiteSpace(novel.Author))
            sb.AppendLine($"- 著者: {novel.Author}");
        if (!string.IsNullOrWhiteSpace(novel.Genre))
            sb.AppendLine($"- ジャンル: {novel.Genre}");
        if (!string.IsNullOrWhiteSpace(novel.Synopsis))
            sb.AppendLine($"- 作品あらすじ・構想:\n{novel.Synopsis}");

        if (!string.IsNullOrWhiteSpace(bible.WorldSetting))
        {
            sb.AppendLine();
            sb.AppendLine("### 世界観・舞台設定");
            sb.AppendLine(bible.WorldSetting);
        }

        if (!string.IsNullOrWhiteSpace(bible.StyleGuide))
        {
            sb.AppendLine();
            sb.AppendLine("### 文体・語り口ルール（必ず厳守）");
            sb.AppendLine(bible.StyleGuide);
        }

        if (bible.Characters.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("### 登場人物（容姿・性格・口調・能力を厳守すること）");
            foreach (var c in bible.Characters)
            {
                var reading = string.IsNullOrWhiteSpace(c.Reading) ? string.Empty : $"（{c.Reading}）";
                sb.AppendLine($"- **{c.DisplayName}{reading}** [{c.Role}]");
                if (!string.IsNullOrWhiteSpace(c.Appearance)) sb.AppendLine($"  - 容姿: {c.Appearance}");
                if (!string.IsNullOrWhiteSpace(c.Personality)) sb.AppendLine($"  - 性格: {c.Personality}");
                if (!string.IsNullOrWhiteSpace(c.SpeechStyle)) sb.AppendLine($"  - 口調: {c.SpeechStyle}");
                if (!string.IsNullOrWhiteSpace(c.Abilities)) sb.AppendLine($"  - 能力・特技: {c.Abilities}");
                if (!string.IsNullOrWhiteSpace(c.CurrentStatusAndChanges)) sb.AppendLine($"  - 現在の状態・変化: {c.CurrentStatusAndChanges}");
            }
        }

        if (bible.Relationships.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("### 登場人物間の関係");
            foreach (var r in bible.Relationships)
            {
                sb.AppendLine($"- {r.FromCharacterName} ⇔ {r.ToCharacterName}（{r.RelationType}）: {r.Description}");
            }
        }

        if (bible.LoreEntries.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("### 固有設定（地名・施設・組織・魔法・道具等）");
            foreach (var l in bible.LoreEntries)
            {
                sb.AppendLine($"- [{l.CategoryDisplayName}] **{l.Name}**: {l.Summary}");
                if (!string.IsNullOrWhiteSpace(l.Details))
                    sb.AppendLine($"  - 詳細: {l.Details}");
            }
        }

        var foreshadowings = includeResolvedForeshadowing
            ? bible.Foreshadowings
            : bible.Foreshadowings.Where(f => f.Status != ForeshadowingStatus.Resolved).ToList();
        if (foreshadowings.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("### 伏線リスト");
            foreach (var f in foreshadowings)
            {
                var planted = string.IsNullOrWhiteSpace(f.PlantedInEpisode) ? "" : $" [設置: {f.PlantedInEpisode}]";
                sb.AppendLine($"- [{f.StatusDisplayName}]{planted} **{f.Title}**: {f.Description}");
                if (!string.IsNullOrWhiteSpace(f.ResolutionNotes))
                    sb.AppendLine($"  - 回収メモ: {f.ResolutionNotes}");
            }
        }

        if (bible.TimelineEvents.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("### 重要な出来事・人物の変化");
            foreach (var ev in bible.TimelineEvents)
            {
                var ep = string.IsNullOrWhiteSpace(ev.EpisodeLabel) ? "" : $"[{ev.EpisodeLabel}] ";
                sb.AppendLine($"- {ep}**{ev.Title}**: {ev.Description}");
                if (!string.IsNullOrWhiteSpace(ev.CharacterChanges))
                    sb.AppendLine($"  - 人物の変化: {ev.CharacterChanges}");
            }
        }

        if (previousEpisodes is { Count: > 0 })
        {
            sb.AppendLine();
            sb.AppendLine("### 過去エピソードのあらすじ（話の流れ・出来事を必ず引き継ぐこと）");
            foreach (var ep in previousEpisodes.OrderBy(e => e.EpisodeNumber).ThenBy(e => e.CreatedAt))
            {
                var summary = !string.IsNullOrWhiteSpace(ep.Summary)
                    ? ep.Summary
                    : Truncate(ep.BodyText, 240);
                sb.AppendLine($"- **{ep.EpisodeLabel}『{ep.DisplayTitle}』**: {summary}");
                if (!string.IsNullOrWhiteSpace(ep.KeyEventsAndChanges))
                    sb.AppendLine($"  - 重要な出来事・変化: {ep.KeyEventsAndChanges}");
            }
        }

        return sb.ToString().Trim();
    }

    /// <summary>
    /// Exports the Story Bible into a clean standalone UTF-8 Markdown document usable without the app.
    /// </summary>
    public static string BuildStandaloneBibleMarkdown(NovelProject novel, IReadOnlyList<NovelEpisode> episodes)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# {novel.DisplayTitle} — 設定資料（Story Bible）");
        sb.AppendLine();
        if (!string.IsNullOrWhiteSpace(novel.Author)) sb.AppendLine($"- 著者: {novel.Author}");
        if (!string.IsNullOrWhiteSpace(novel.Genre)) sb.AppendLine($"- ジャンル: {novel.Genre}");
        sb.AppendLine($"- 最終更新: {novel.UpdatedAt:yyyy/MM/dd HH:mm}");
        sb.AppendLine();

        if (!string.IsNullOrWhiteSpace(novel.Synopsis))
        {
            sb.AppendLine("## 作品概要・あらすじ");
            sb.AppendLine(novel.Synopsis);
            sb.AppendLine();
        }

        if (!string.IsNullOrWhiteSpace(novel.Bible.WorldSetting))
        {
            sb.AppendLine("## 世界観・舞台設定");
            sb.AppendLine(novel.Bible.WorldSetting);
            sb.AppendLine();
        }

        if (!string.IsNullOrWhiteSpace(novel.Bible.StyleGuide))
        {
            sb.AppendLine("## 文体・語り口ルール");
            sb.AppendLine(novel.Bible.StyleGuide);
            sb.AppendLine();
        }

        if (!string.IsNullOrWhiteSpace(novel.Bible.ArtStyleHint))
        {
            sb.AppendLine("## 挿絵の共通画風");
            sb.AppendLine(novel.Bible.ArtStyleHint);
            sb.AppendLine();
        }

        if (novel.Bible.Characters.Count > 0)
        {
            sb.AppendLine("## 登場人物");
            foreach (var c in novel.Bible.Characters)
            {
                var reading = string.IsNullOrWhiteSpace(c.Reading) ? "" : $"（{c.Reading}）";
                sb.AppendLine($"### {c.DisplayName}{reading}");
                if (!string.IsNullOrWhiteSpace(c.Role)) sb.AppendLine($"- **役割**: {c.Role}");
                if (!string.IsNullOrWhiteSpace(c.Appearance)) sb.AppendLine($"- **容姿**: {c.Appearance}");
                if (!string.IsNullOrWhiteSpace(c.Personality)) sb.AppendLine($"- **性格**: {c.Personality}");
                if (!string.IsNullOrWhiteSpace(c.SpeechStyle)) sb.AppendLine($"- **口調**: {c.SpeechStyle}");
                if (!string.IsNullOrWhiteSpace(c.Abilities)) sb.AppendLine($"- **能力・特技**: {c.Abilities}");
                if (!string.IsNullOrWhiteSpace(c.CurrentStatusAndChanges)) sb.AppendLine($"- **現在の状態・変化**: {c.CurrentStatusAndChanges}");
                sb.AppendLine();
            }
        }

        if (novel.Bible.Relationships.Count > 0)
        {
            sb.AppendLine("## 登場人物間の関係");
            foreach (var r in novel.Bible.Relationships)
            {
                sb.AppendLine($"- **{r.FromCharacterName} ⇔ {r.ToCharacterName}**（{r.RelationType}）: {r.Description}");
            }
            sb.AppendLine();
        }

        if (novel.Bible.LoreEntries.Count > 0)
        {
            sb.AppendLine("## 固有設定（地名・施設・組織・魔法・道具等）");
            foreach (var l in novel.Bible.LoreEntries)
            {
                sb.AppendLine($"### [{l.CategoryDisplayName}] {l.Name}");
                if (!string.IsNullOrWhiteSpace(l.Summary)) sb.AppendLine(l.Summary);
                if (!string.IsNullOrWhiteSpace(l.Details))
                {
                    sb.AppendLine();
                    sb.AppendLine(l.Details);
                }
                sb.AppendLine();
            }
        }

        if (novel.Bible.Foreshadowings.Count > 0)
        {
            sb.AppendLine("## 伏線一覧");
            foreach (var f in novel.Bible.Foreshadowings)
            {
                sb.AppendLine($"- **[{f.StatusDisplayName}] {f.Title}**（設置: {f.PlantedInEpisode}）");
                if (!string.IsNullOrWhiteSpace(f.Description)) sb.AppendLine($"  - 内容: {f.Description}");
                if (!string.IsNullOrWhiteSpace(f.ResolutionNotes)) sb.AppendLine($"  - 回収予定・メモ: {f.ResolutionNotes}");
            }
            sb.AppendLine();
        }

        if (novel.Bible.TimelineEvents.Count > 0)
        {
            sb.AppendLine("## 重要な出来事・人物の変化");
            foreach (var ev in novel.Bible.TimelineEvents)
            {
                sb.AppendLine($"- **[{ev.EpisodeLabel}] {ev.Title}**: {ev.Description}");
                if (!string.IsNullOrWhiteSpace(ev.CharacterChanges))
                    sb.AppendLine($"  - 変化: {ev.CharacterChanges}");
            }
            sb.AppendLine();
        }

        if (episodes.Count > 0)
        {
            sb.AppendLine("## 各エピソードのあらすじ");
            foreach (var ep in episodes.OrderBy(e => e.EpisodeNumber))
            {
                sb.AppendLine($"### {ep.EpisodeLabel} {ep.DisplayTitle}");
                if (!string.IsNullOrWhiteSpace(ep.Summary)) sb.AppendLine(ep.Summary);
                if (!string.IsNullOrWhiteSpace(ep.KeyEventsAndChanges))
                    sb.AppendLine($"- 重要な出来事・変化: {ep.KeyEventsAndChanges}");
                sb.AppendLine();
            }
        }

        return sb.ToString().TrimEnd() + "\n";
    }

    /// <summary>
    /// Adopts an AI-extracted setting candidate into the novel's StoryBible (updating an existing matching entry or adding a new one).
    /// </summary>
    public static string AdoptCandidate(StoryBible bible, SettingCandidate candidate)
    {
        var name = candidate.Name.Trim();
        switch (candidate.Kind)
        {
            case SettingCandidateKind.Character:
                var existingChar = bible.Characters.FirstOrDefault(c =>
                    string.Equals(c.Name.Trim(), name, StringComparison.OrdinalIgnoreCase));
                if (existingChar is not null)
                {
                    if (!string.IsNullOrWhiteSpace(candidate.SubCategory) && string.IsNullOrWhiteSpace(existingChar.Role))
                        existingChar.Role = candidate.SubCategory.Trim();
                    existingChar.Appearance = MergeNote(existingChar.Appearance, candidate.ExtraField1);
                    existingChar.Personality = MergeNote(existingChar.Personality, candidate.ExtraField2);
                    existingChar.SpeechStyle = MergeNote(existingChar.SpeechStyle, candidate.ExtraField3);
                    existingChar.Abilities = MergeNote(existingChar.Abilities, candidate.ExtraField4);
                    existingChar.CurrentStatusAndChanges = MergeNote(existingChar.CurrentStatusAndChanges, candidate.Details);
                    candidate.IsAdopted = true;
                    bible.LastUpdatedAt = DateTimeOffset.Now;
                    return $"既存の登場人物「{existingChar.Name}」に情報を追記しました。";
                }
                else
                {
                    bible.Characters.Add(new CharacterProfile
                    {
                        Name = name,
                        Role = candidate.SubCategory.Trim(),
                        Appearance = candidate.ExtraField1.Trim(),
                        Personality = string.IsNullOrWhiteSpace(candidate.ExtraField2) ? candidate.Summary.Trim() : candidate.ExtraField2.Trim(),
                        SpeechStyle = candidate.ExtraField3.Trim(),
                        Abilities = candidate.ExtraField4.Trim(),
                        CurrentStatusAndChanges = candidate.Details.Trim()
                    });
                    candidate.IsAdopted = true;
                    bible.LastUpdatedAt = DateTimeOffset.Now;
                    return $"登場人物「{name}」を設定資料へ追加しました。";
                }

            case SettingCandidateKind.Relationship:
                var fromName = name;
                var toName = candidate.ExtraField1.Trim();
                var relType = string.IsNullOrWhiteSpace(candidate.ExtraField2) ? candidate.SubCategory.Trim() : candidate.ExtraField2.Trim();
                var desc = string.IsNullOrWhiteSpace(candidate.Details) ? candidate.Summary.Trim() : candidate.Details.Trim();
                var existingRel = bible.Relationships.FirstOrDefault(r =>
                    (string.Equals(r.FromCharacterName.Trim(), fromName, StringComparison.OrdinalIgnoreCase) &&
                     string.Equals(r.ToCharacterName.Trim(), toName, StringComparison.OrdinalIgnoreCase)) ||
                    (string.Equals(r.FromCharacterName.Trim(), toName, StringComparison.OrdinalIgnoreCase) &&
                     string.Equals(r.ToCharacterName.Trim(), fromName, StringComparison.OrdinalIgnoreCase)));
                if (existingRel is not null)
                {
                    if (!string.IsNullOrWhiteSpace(relType)) existingRel.RelationType = relType;
                    existingRel.Description = MergeNote(existingRel.Description, desc);
                }
                else
                {
                    bible.Relationships.Add(new CharacterRelationship
                    {
                        FromCharacterName = fromName,
                        ToCharacterName = toName,
                        RelationType = relType,
                        Description = desc
                    });
                }
                candidate.IsAdopted = true;
                bible.LastUpdatedAt = DateTimeOffset.Now;
                return $"人物関係「{fromName} ⇔ {toName}」を設定資料へ反映しました。";

            case SettingCandidateKind.Lore:
                var existingLore = bible.LoreEntries.FirstOrDefault(l =>
                    string.Equals(l.Name.Trim(), name, StringComparison.OrdinalIgnoreCase));
                if (existingLore is not null)
                {
                    existingLore.Summary = MergeNote(existingLore.Summary, candidate.Summary);
                    existingLore.Details = MergeNote(existingLore.Details, candidate.Details);
                }
                else
                {
                    bible.LoreEntries.Add(new LoreEntry
                    {
                        Name = name,
                        Category = ParseLoreCategory(candidate.SubCategory),
                        Summary = candidate.Summary.Trim(),
                        Details = candidate.Details.Trim()
                    });
                }
                candidate.IsAdopted = true;
                bible.LastUpdatedAt = DateTimeOffset.Now;
                return $"固有設定「{name}」を設定資料へ反映しました。";

            case SettingCandidateKind.Foreshadowing:
                var existingFsh = bible.Foreshadowings.FirstOrDefault(f =>
                    string.Equals(f.Title.Trim(), name, StringComparison.OrdinalIgnoreCase));
                if (existingFsh is not null)
                {
                    existingFsh.Description = MergeNote(existingFsh.Description, candidate.Summary);
                    existingFsh.ResolutionNotes = MergeNote(existingFsh.ResolutionNotes, candidate.Details);
                }
                else
                {
                    bible.Foreshadowings.Add(new ForeshadowingEntry
                    {
                        Title = name,
                        Description = string.IsNullOrWhiteSpace(candidate.Summary) ? candidate.Details.Trim() : candidate.Summary.Trim(),
                        PlantedInEpisode = string.IsNullOrWhiteSpace(candidate.ExtraField1) ? candidate.SourceEpisodeTitle : candidate.ExtraField1.Trim(),
                        Status = ForeshadowingStatus.Unresolved,
                        ResolutionNotes = candidate.Details.Trim()
                    });
                }
                candidate.IsAdopted = true;
                bible.LastUpdatedAt = DateTimeOffset.Now;
                return $"伏線「{name}」を設定資料へ追加しました。";

            case SettingCandidateKind.TimelineEvent:
                bible.TimelineEvents.Add(new TimelineEvent
                {
                    Title = name,
                    EpisodeLabel = string.IsNullOrWhiteSpace(candidate.ExtraField1) ? candidate.SourceEpisodeTitle : candidate.ExtraField1.Trim(),
                    Description = string.IsNullOrWhiteSpace(candidate.Summary) ? candidate.Details.Trim() : candidate.Summary.Trim(),
                    CharacterChanges = string.IsNullOrWhiteSpace(candidate.ExtraField2) ? candidate.Details.Trim() : candidate.ExtraField2.Trim()
                });
                candidate.IsAdopted = true;
                bible.LastUpdatedAt = DateTimeOffset.Now;
                return $"出来事「{name}」を物語年表へ追加しました。";

            default:
                candidate.IsAdopted = true;
                return "設定候補を反映しました。";
        }
    }

    public static LoreCategory ParseLoreCategory(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return LoreCategory.Other;
        var s = raw.Trim().ToLowerInvariant();
        if (s.Contains("地名") || s.Contains("場所") || s.Contains("location") || s.Contains("地理")) return LoreCategory.Location;
        if (s.Contains("施設") || s.Contains("建物") || s.Contains("facility") || s.Contains("店") || s.Contains("学校")) return LoreCategory.Facility;
        if (s.Contains("組織") || s.Contains("勢力") || s.Contains("ギルド") || s.Contains("organization") || s.Contains("国家")) return LoreCategory.Organization;
        if (s.Contains("魔法") || s.Contains("魔術") || s.Contains("スキル") || s.Contains("法則") || s.Contains("技術") || s.Contains("magic")) return LoreCategory.MagicOrSystem;
        if (s.Contains("道具") || s.Contains("アイテム") || s.Contains("遺物") || s.Contains("武器") || s.Contains("item")) return LoreCategory.Item;
        if (s.Contains("歴史") || s.Contains("文化") || s.Contains("風習") || s.Contains("culture") || s.Contains("history")) return LoreCategory.CultureOrHistory;
        return Enum.TryParse<LoreCategory>(raw, ignoreCase: true, out var parsed) ? parsed : LoreCategory.Other;
    }

    private static string MergeNote(string existing, string addition)
    {
        var add = addition.Trim();
        if (string.IsNullOrWhiteSpace(add)) return existing;
        if (string.IsNullOrWhiteSpace(existing)) return add;
        if (existing.Contains(add, StringComparison.OrdinalIgnoreCase)) return existing;
        return $"{existing.TrimEnd()}\n{add}";
    }

    private static string Truncate(string s, int max) =>
        string.IsNullOrEmpty(s) || s.Length <= max ? s : s[..max] + "...";
}
