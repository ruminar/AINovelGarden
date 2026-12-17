using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AINovelGarden.Models;

namespace AINovelGarden.Services;

public interface INovelAiService
{
    Task<EpisodeDraftResult> DraftEpisodeAsync(EpisodeDraftRequest request, AppSettings settings, CancellationToken ct = default);
    Task<EpisodeContinueResult> ContinueEpisodeAsync(EpisodeContinueRequest request, AppSettings settings, CancellationToken ct = default);
    Task<EpisodeRevisionResult> ReviseEpisodeAsync(EpisodeRevisionRequest request, AppSettings settings, CancellationToken ct = default);
    Task<ConsultationResult> ConsultStoryAsync(ConsultationRequest request, AppSettings settings, CancellationToken ct = default);
    Task<EpisodeAnalysisResult> AnalyzeEpisodeAndExtractSettingsAsync(NovelProject novel, NovelEpisode episode, AppSettings settings, CancellationToken ct = default);
    Task<ConsistencyCheckResult> CheckConsistencyAsync(NovelProject novel, IReadOnlyList<NovelEpisode> targetEpisodes, AppSettings settings, CancellationToken ct = default);
    Task<IllustrationProposalResult> ProposeIllustrationsAsync(NovelProject novel, NovelEpisode episode, IReadOnlyList<ReferenceAsset> availableAssets, AppSettings settings, CancellationToken ct = default);
}

public sealed partial class NovelAiService : INovelAiService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private const string CandidateItemSchema = """
        {
          "type": "object",
          "properties": {
            "kind": { "type": "string", "enum": ["Character", "Relationship", "Lore", "Foreshadowing", "TimelineEvent"] },
            "name": { "type": "string" },
            "subCategory": { "type": "string" },
            "summary": { "type": "string" },
            "details": { "type": "string" },
            "extraField1": { "type": "string" },
            "extraField2": { "type": "string" },
            "extraField3": { "type": "string" },
            "extraField4": { "type": "string" }
          },
          "required": ["kind", "name", "subCategory", "summary", "details"]
        }
""";

    private const string DraftJsonSchema = $$"""
{
  "type": "object",
  "properties": {
    "title": { "type": "string" },
    "bodyText": { "type": "string" },
    "summary": { "type": "string" },
    "keyEventsAndChanges": { "type": "string" },
    "newSettingCandidates": {
      "type": "array",
      "items": {{CandidateItemSchema}}
    }
  },
  "required": ["title", "bodyText", "summary", "keyEventsAndChanges", "newSettingCandidates"]
}
""";

    private const string ContinueJsonSchema = """
{
  "type": "object",
  "properties": {
    "continuationText": { "type": "string" },
    "notes": { "type": "string" }
  },
  "required": ["continuationText", "notes"]
}
""";

    private const string RevisionJsonSchema = """
{
  "type": "object",
  "properties": {
    "title": { "type": "string" },
    "revisedText": { "type": "string" },
    "changeNotes": { "type": "string" }
  },
  "required": ["title", "revisedText", "changeNotes"]
}
""";

    private const string ConsultationJsonSchema = """
{
  "type": "object",
  "properties": {
    "reply": { "type": "string" },
    "suggestedOutlineSnippet": { "type": "string" }
  },
  "required": ["reply", "suggestedOutlineSnippet"]
}
""";

    private const string AnalysisJsonSchema = $$"""
{
  "type": "object",
  "properties": {
    "summary": { "type": "string" },
    "keyEventsAndChanges": { "type": "string" },
    "candidates": {
      "type": "array",
      "items": {{CandidateItemSchema}}
    }
  },
  "required": ["summary", "keyEventsAndChanges", "candidates"]
}
""";

    private const string ConsistencyJsonSchema = """
{
  "type": "object",
  "properties": {
    "summary": { "type": "string" },
    "issues": {
      "type": "array",
      "items": {
        "type": "object",
        "properties": {
          "episodeId": { "type": "string" },
          "episodeLabel": { "type": "string" },
          "category": { "type": "string" },
          "severity": { "type": "string", "enum": ["Low", "Medium", "High"] },
          "excerpt": { "type": "string" },
          "description": { "type": "string" },
          "suggestion": { "type": "string" }
        },
        "required": ["episodeId", "episodeLabel", "category", "severity", "excerpt", "description", "suggestion"]
      }
    }
  },
  "required": ["summary", "issues"]
}
""";

    private const string IllustrationProposalJsonSchema = """
{
  "type": "object",
  "properties": {
    "proposals": {
      "type": "array",
      "items": {
        "type": "object",
        "properties": {
          "title": { "type": "string" },
          "isCoverOrFrontispiece": { "type": "boolean" },
          "placementDescription": { "type": "string" },
          "insertAfterLine": { "type": "string" },
          "purpose": { "type": "string" },
          "prompt": { "type": "string" },
          "caption": { "type": "string" },
          "aspectRatio": { "type": "string" },
          "suggestedReferenceAssetNames": { "type": "array", "items": { "type": "string" } }
        },
        "required": ["title", "isCoverOrFrontispiece", "placementDescription", "insertAfterLine", "purpose", "prompt", "caption", "aspectRatio", "suggestedReferenceAssetNames"]
      }
    }
  },
  "required": ["proposals"]
}
""";

    private readonly AntigravityCliRunner _cliRunner;
    private readonly ISecretStore _secretStore;
    private readonly HttpClient _httpClient;

    public NovelAiService(AntigravityCliRunner cliRunner, ISecretStore secretStore, HttpClient? httpClient = null)
    {
        _cliRunner = cliRunner;
        _secretStore = secretStore;
        _httpClient = httpClient ?? new HttpClient();
    }

    public async Task<EpisodeDraftResult> DraftEpisodeAsync(EpisodeDraftRequest request, AppSettings settings, CancellationToken ct = default)
    {
        var prompt = BuildDraftPrompt(request);
        var raw = await InvokeTextAiAsync(prompt, DraftJsonSchema, settings, ct);
        return ParseDraftResult(raw, request.EpisodeTitleHint, request.EpisodeNumber);
    }

    public async Task<EpisodeContinueResult> ContinueEpisodeAsync(EpisodeContinueRequest request, AppSettings settings, CancellationToken ct = default)
    {
        var prompt = BuildContinuePrompt(request);
        var raw = await InvokeTextAiAsync(prompt, ContinueJsonSchema, settings, ct);
        return ParseContinueResult(raw);
    }

    public async Task<EpisodeRevisionResult> ReviseEpisodeAsync(EpisodeRevisionRequest request, AppSettings settings, CancellationToken ct = default)
    {
        var prompt = BuildRevisionPrompt(request);
        var raw = await InvokeTextAiAsync(prompt, RevisionJsonSchema, settings, ct);
        return ParseRevisionResult(raw, !string.IsNullOrWhiteSpace(request.SelectedExcerpt), request.Episode.Title);
    }

    public async Task<ConsultationResult> ConsultStoryAsync(ConsultationRequest request, AppSettings settings, CancellationToken ct = default)
    {
        var prompt = BuildConsultationPrompt(request);
        var raw = await InvokeTextAiAsync(prompt, ConsultationJsonSchema, settings, ct);
        return ParseConsultationResult(raw);
    }

    public async Task<EpisodeAnalysisResult> AnalyzeEpisodeAndExtractSettingsAsync(
        NovelProject novel,
        NovelEpisode episode,
        AppSettings settings,
        CancellationToken ct = default)
    {
        var prompt = BuildAnalysisPrompt(novel, episode);
        var raw = await InvokeTextAiAsync(prompt, AnalysisJsonSchema, settings, ct);
        return ParseAnalysisResult(raw, $"{episode.EpisodeLabel}『{episode.DisplayTitle}』");
    }

    public async Task<ConsistencyCheckResult> CheckConsistencyAsync(
        NovelProject novel,
        IReadOnlyList<NovelEpisode> targetEpisodes,
        AppSettings settings,
        CancellationToken ct = default)
    {
        var prompt = BuildConsistencyCheckPrompt(novel, targetEpisodes);
        var raw = await InvokeTextAiAsync(prompt, ConsistencyJsonSchema, settings, ct);
        return ParseConsistencyResult(raw);
    }

    public async Task<IllustrationProposalResult> ProposeIllustrationsAsync(
        NovelProject novel,
        NovelEpisode episode,
        IReadOnlyList<ReferenceAsset> availableAssets,
        AppSettings settings,
        CancellationToken ct = default)
    {
        var prompt = BuildIllustrationProposalPrompt(novel, episode, availableAssets);
        var raw = await InvokeTextAiAsync(prompt, IllustrationProposalJsonSchema, settings, ct);
        return ParseIllustrationProposalResult(raw);
    }

    private async Task<string> InvokeTextAiAsync(string prompt, string jsonSchema, AppSettings settings, CancellationToken ct)
    {
        if (settings.TextAiProvider == TextAiProviderKind.AntigravityCli)
        {
            // Strictly uses Antigravity CLI subscription quota; NEVER silently falls back to pay-as-you-go API.
            var res = await _cliRunner.RunPromptAsync(
                settings,
                prompt,
                new AntigravityRunOptions
                {
                    JsonSchemaContent = jsonSchema,
                    TextOnlyStrictMode = true,
                    AllowImageGenerationTools = false
                },
                ct);

            if (!res.Success)
            {
                throw new InvalidOperationException(res.ErrorMessage ?? "Antigravity CLI の呼び出しに失敗しました（従量課金APIへの自動切替は行いません）。");
            }

            return !string.IsNullOrWhiteSpace(res.StructuredOutputJson)
                ? res.StructuredOutputJson
                : res.ResponseText;
        }

        // Pay-as-you-go Gemini REST API — executed ONLY when explicitly selected by the user in Settings.
        var apiKey = _secretStore.GetSecret(SecretKeys.GeminiApiKey)
                     ?? Environment.GetEnvironmentVariable("GEMINI_API_KEY");
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new InvalidOperationException("Gemini API キーが未設定です。設定画面でAPIキーを登録するか、Antigravity CLI（Google AI Pro サブスクリプション枠）に切り替えてください。");
        }

        var model = string.IsNullOrWhiteSpace(settings.GeminiApiTextModel)
            ? "gemini-2.5-flash"
            : settings.GeminiApiTextModel.Trim();

        var url = $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(model)}:generateContent";
        var payload = new
        {
            contents = new[]
            {
                new
                {
                    role = "user",
                    parts = new[] { new { text = prompt } }
                }
            },
            generationConfig = new
            {
                temperature = 0.85
            }
        };

        using var req = new HttpRequestMessage(HttpMethod.Post, url);
        req.Headers.Add("x-goog-api-key", apiKey);
        req.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(Math.Max(30, settings.AiTimeoutSeconds)));

        using var resp = await _httpClient.SendAsync(req, cts.Token);
        var body = await resp.Content.ReadAsStringAsync(cts.Token);
        if (!resp.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"Gemini API エラー ({(int)resp.StatusCode}): {Truncate(body, 400)}");
        }

        using var doc = JsonDocument.Parse(body);
        var sb = new StringBuilder();
        if (doc.RootElement.TryGetProperty("candidates", out var candidates) && candidates.GetArrayLength() > 0)
        {
            var parts = candidates[0].GetProperty("content").GetProperty("parts");
            foreach (var part in parts.EnumerateArray())
            {
                if (part.TryGetProperty("text", out var t))
                {
                    sb.Append(t.GetString());
                }
            }
        }

        return sb.ToString();
    }

    public static string BuildDraftPrompt(EpisodeDraftRequest request)
    {
        var sb = new StringBuilder();
        sb.AppendLine("あなたは日本語の小説家兼共同執筆パートナーです。ツールやファイル操作は一切使わず、指定スキーマのJSONのみを返してください。");
        sb.AppendLine("ブログ記事風・解説文風・箇条書き風の文章は絶対に書かず、小説として自然な「地の文」「会話文」「情景描写」「心理描写」で物語を描写してください。");
        sb.AppendLine();
        sb.AppendLine("## 小説執筆ルール");
        sb.AppendLine("- 本文中に `# 見出し` や `- 箇条書き` や「まとめ」のようなブログ的構造は入れないこと。");
        sb.AppendLine("- 地の文の段落冒頭は全角スペース（　）で字下げし、会話文「……」は行頭から始める自然な日本語小説の体裁にすること。");
        sb.AppendLine("- 場面転換には空行または `＊　＊　＊` を用いること。");
        sb.AppendLine("- 造語や難読語にルビを振る場合は、青空文庫形式（`｜親文字《ルビ》` または `漢字《ルビ》`）を自然に用いること。");
        sb.AppendLine($"- 目安文字数: 約{request.TargetWordCount}文字");
        if (request.Chapter is not null)
            sb.AppendLine($"- 所属章: {request.Chapter.DisplayTitle}");
        sb.AppendLine($"- 話数: 第{request.EpisodeNumber}話");
        if (!string.IsNullOrWhiteSpace(request.EpisodeTitleHint))
            sb.AppendLine($"- 仮タイトル案: {request.EpisodeTitleHint}");

        sb.AppendLine();
        sb.AppendLine("## 今回の展開メモ・執筆指示");
        sb.AppendLine(request.OutlineMemo);

        sb.AppendLine();
        sb.AppendLine("## 作品の設定資料（必ず一貫性を保つこと）");
        sb.AppendLine(StoryBibleService.BuildPromptContext(request.Novel, request.PreviousEpisodes));

        sb.AppendLine();
        sb.AppendLine("## 新設定候補（newSettingCandidates）の抽出方針");
        sb.AppendLine("今回の執筆でAIが新たに考案した人物・関係性・地名/施設/組織/魔法・伏線・重要な出来事があれば `newSettingCandidates` に含めてください。既存の設定資料に既に載っているものは重複して入れないでください。");
        sb.AppendLine("各候補の extraField の使い方:");
        sb.AppendLine("- Character: subCategory=役割, extraField1=容姿, extraField2=性格, extraField3=口調, extraField4=能力");
        sb.AppendLine("- Relationship: name=人物A, extraField1=人物B, extraField2=関係種別, details=関係の詳細");
        sb.AppendLine("- Lore: subCategory=地名/施設/組織/魔法/道具/文化/その他, summary=概要, details=詳細");
        sb.AppendLine("- Foreshadowing: name=伏線名, summary=内容, extraField1=設置話, details=回収の方向性メモ");
        sb.AppendLine("- TimelineEvent: name=出来事名, extraField1=話数, summary=内容, extraField2=人物の変化");

        sb.AppendLine();
        sb.AppendLine("## 出力形式（必ずJSONのみ）");
        sb.AppendLine("""
```json
{
  "title": "エピソードのタイトル",
  "bodyText": "小説本文（改行は \\n で表現）",
  "summary": "200文字以内の簡潔なあらすじ",
  "keyEventsAndChanges": "今回起きた重要な出来事・人物の変化・新たに張った伏線など",
  "newSettingCandidates": []
}
```
""");
        return sb.ToString();
    }

    public static string BuildContinuePrompt(EpisodeContinueRequest request)
    {
        var sb = new StringBuilder();
        sb.AppendLine("あなたは日本語の小説家兼共同執筆パートナーです。ツールやファイル操作は一切使わず、指定スキーマのJSONのみを返してください。");
        sb.AppendLine("以下の執筆中エピソードの『直後』から、文体・視点・テンポ・キャラの口調を完全に維持して自然な続きの本文のみを書いてください。");
        sb.AppendLine("既存本文の繰り返しや、ブログ的な見出し・箇条書きは絶対に書かないでください。");
        sb.AppendLine($"- 追加する目安文字数: 約{request.AdditionalWordCount}文字");
        if (!string.IsNullOrWhiteSpace(request.ContinuationGuidance))
        {
            sb.AppendLine();
            sb.AppendLine("## 続きの展開・演出指示");
            sb.AppendLine(request.ContinuationGuidance);
        }

        sb.AppendLine();
        sb.AppendLine("## 作品の設定資料");
        sb.AppendLine(StoryBibleService.BuildPromptContext(request.Novel, request.PreviousEpisodes));

        sb.AppendLine();
        sb.AppendLine($"## 執筆中のエピソード: {request.Episode.EpisodeLabel}『{request.Episode.DisplayTitle}』");
        if (!string.IsNullOrWhiteSpace(request.Episode.OutlineMemo))
        {
            sb.AppendLine($"### 全体の展開メモ\n{request.Episode.OutlineMemo}");
            sb.AppendLine();
        }
        sb.AppendLine("### ここまでの本文");
        sb.AppendLine(request.Episode.BodyText);

        sb.AppendLine();
        sb.AppendLine("""
## 出力形式（必ずJSONのみ）
```json
{
  "continuationText": "ここまでの本文の直後に自然につながる続きの小説本文",
  "notes": "執筆上の狙いや次回への引き継ぎメモ"
}
```
""");
        return sb.ToString();
    }

    public static string BuildRevisionPrompt(EpisodeRevisionRequest request)
    {
        var sb = new StringBuilder();
        sb.AppendLine("あなたは日本語の小説編集者兼共同執筆者です。ツールやファイル操作は一切使わず、指定スキーマのJSONのみを返してください。");
        sb.AppendLine("小説として自然な地の文・会話文を保ちつつ、以下の修正指示を反映してください。");
        sb.AppendLine("本文中に `{{ILLUSTRATION:xxxx}}` のような挿絵マーカーがある場合は、明示的な削除指示がない限り絶対に壊さず残してください。");
        sb.AppendLine();
        sb.AppendLine($"## 現在のタイトル\n{request.Episode.Title}");
        sb.AppendLine();
        sb.AppendLine($"## 修正指示\n{request.RevisionInstruction}");
        sb.AppendLine();
        sb.AppendLine("## 作品の設定資料（最新の設定を必ず反映すること）");
        sb.AppendLine(StoryBibleService.BuildPromptContext(request.Novel, request.PreviousEpisodes));
        sb.AppendLine();

        if (!string.IsNullOrWhiteSpace(request.SelectedExcerpt))
        {
            sb.AppendLine("## 修正対象の抜粋箇所（この抜粋と差し替える文章のみを revisedText へ出力すること）");
            sb.AppendLine(request.SelectedExcerpt);
            sb.AppendLine();
            sb.AppendLine("## 参考: エピソード全文");
            sb.AppendLine(request.Episode.BodyText);
        }
        else
        {
            sb.AppendLine("## 修正対象のエピソード本文全文");
            sb.AppendLine(request.Episode.BodyText);
        }

        sb.AppendLine();
        sb.AppendLine("""
## 出力形式（必ずJSONのみ）
```json
{
  "title": "タイトル（変更不要なら元のタイトルをそのまま）",
  "revisedText": "修正後の小説テキスト",
  "changeNotes": "変更点の短い説明"
}
```
""");
        return sb.ToString();
    }

    public static string BuildConsultationPrompt(ConsultationRequest request)
    {
        var sb = new StringBuilder();
        sb.AppendLine("あなたは小説執筆を一緒に楽しむ創作パートナー兼編集者です。ツールやファイル操作は一切使わず、指定スキーマのJSONのみを返してください。");
        sb.AppendLine("作者の意図や作品の空気感を大切にしながら、今後の展開案・キャラクターの掘り下げ・伏線の回収アイデア・世界観の広がりなどを楽しく具体的に提案してください。");
        sb.AppendLine();
        sb.AppendLine("## 作品の設定資料とこれまでのあらすじ");
        sb.AppendLine(StoryBibleService.BuildPromptContext(request.Novel, request.AllEpisodes, includeResolvedForeshadowing: true));

        if (request.CurrentEpisode is not null)
        {
            sb.AppendLine();
            sb.AppendLine($"## 現在開いているエピソード: {request.CurrentEpisode.EpisodeLabel}『{request.CurrentEpisode.DisplayTitle}』");
            if (!string.IsNullOrWhiteSpace(request.CurrentEpisode.OutlineMemo))
                sb.AppendLine($"展開メモ:\n{request.CurrentEpisode.OutlineMemo}");
            if (!string.IsNullOrWhiteSpace(request.CurrentEpisode.BodyText))
                sb.AppendLine($"本文抜粋:\n{Truncate(request.CurrentEpisode.BodyText, 1200)}");
        }

        if (request.Novel.ConsultationHistory.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("## これまでの相談履歴（直近）");
            foreach (var msg in request.Novel.ConsultationHistory.TakeLast(10))
            {
                sb.AppendLine($"- {msg.RoleLabel}: {Truncate(msg.Content, 500)}");
            }
        }

        sb.AppendLine();
        sb.AppendLine("## 作者からの相談・質問");
        sb.AppendLine(request.UserMessage);
        sb.AppendLine();
        sb.AppendLine("""
## 出力形式（必ずJSONのみ）
```json
{
  "reply": "作者への温かく具体的な返答・提案（複数案や掘り下げ質問も歓迎）",
  "suggestedOutlineSnippet": "もし展開案があれば、そのままエピソードの展開メモへ追記できる箇条書きテキスト（不要なら空文字）"
}
```
""");
        return sb.ToString();
    }

    public static string BuildAnalysisPrompt(NovelProject novel, NovelEpisode episode)
    {
        var sb = new StringBuilder();
        sb.AppendLine("あなたは長編小説の設定管理アシスタントです。ツールやファイル操作は一切使わず、指定スキーマのJSONのみを返してください。");
        sb.AppendLine("以下のエピソード本文を読み、(1) 次回以降に引き継ぐあらすじ、(2) 重要な出来事や人物の変化、(3) 既存の設定資料にまだ登録されていない（または追記すべき）新人物・人物関係・固有設定・伏線・重要出来事の追加候補 を抽出してください。");
        sb.AppendLine();
        sb.AppendLine("## 現在の設定資料");
        sb.AppendLine(StoryBibleService.BuildPromptContext(novel, includeResolvedForeshadowing: true));
        sb.AppendLine();
        sb.AppendLine($"## 解析対象エピソード: {episode.EpisodeLabel}『{episode.DisplayTitle}』");
        sb.AppendLine(episode.BodyText);
        sb.AppendLine();
        sb.AppendLine("各候補の extraField の使い方:");
        sb.AppendLine("- Character: subCategory=役割, extraField1=容姿, extraField2=性格, extraField3=口調, extraField4=能力");
        sb.AppendLine("- Relationship: name=人物A, extraField1=人物B, extraField2=関係種別, details=関係の詳細");
        sb.AppendLine("- Lore: subCategory=地名/施設/組織/魔法/道具/文化/その他, summary=概要, details=詳細");
        sb.AppendLine("- Foreshadowing: name=伏線名, summary=内容, extraField1=設置話, details=回収の方向性メモ");
        sb.AppendLine("- TimelineEvent: name=出来事名, extraField1=話数, summary=内容, extraField2=人物の変化");
        sb.AppendLine();
        sb.AppendLine("""
## 出力形式（必ずJSONのみ）
```json
{
  "summary": "200文字以内の簡潔なあらすじ",
  "keyEventsAndChanges": "重要な出来事・人物の心理や立場の変化・判明した事実など",
  "candidates": []
}
```
""");
        return sb.ToString();
    }

    public static string BuildConsistencyCheckPrompt(NovelProject novel, IReadOnlyList<NovelEpisode> targetEpisodes)
    {
        var sb = new StringBuilder();
        sb.AppendLine("あなたは長編小説の校閲・設定整合性チェッカーです。ツールやファイル操作は一切使わず、指定スキーマのJSONのみを返してください。");
        sb.AppendLine("現在の『最新の設定資料（Story Bible）』を正として、対象エピソード本文の中に設定との矛盾・食い違い（人物の容姿/口調/能力/名前/関係性、世界観・地名・組織・魔法ルールの逸脱、時系列の破綻、伏線との不整合など）がないか丁寧に検査してください。");
        sb.AppendLine("矛盾がない場合は issues を空配列にし、summary に問題なかった旨を記載してください。");
        sb.AppendLine();
        sb.AppendLine("## 現在の最新設定資料（正とする基準）");
        sb.AppendLine(StoryBibleService.BuildPromptContext(novel, includeResolvedForeshadowing: true));
        sb.AppendLine();
        sb.AppendLine("## 検査対象のエピソード本文");
        foreach (var ep in NovelStructureOrder.OrderEpisodes(novel, targetEpisodes))
        {
            sb.AppendLine($"### [episodeId={ep.Id}] {ep.EpisodeLabel}『{ep.DisplayTitle}』");
            sb.AppendLine(ep.BodyText);
            sb.AppendLine();
        }
        sb.AppendLine("""
## 出力形式（必ずJSONのみ）
```json
{
  "summary": "全体的な整合性チェックの総評",
  "issues": [
    {
      "episodeId": "対象エピソードのepisodeId",
      "episodeLabel": "第1話『タイトル』",
      "category": "人物容姿・口調 / 関係性 / 固有設定 / 時系列 / 伏線 など",
      "severity": "High | Medium | Low",
      "excerpt": "本文中の該当箇所の短い引用",
      "description": "現在の設定資料とどのように矛盾しているかの具体的な説明",
      "suggestion": "自然な修正案"
    }
  ]
}
```
""");
        return sb.ToString();
    }

    public static string BuildIllustrationProposalPrompt(
        NovelProject novel,
        NovelEpisode episode,
        IReadOnlyList<ReferenceAsset> availableAssets)
    {
        var sb = new StringBuilder();
        sb.AppendLine("あなたは小説の装丁・挿絵アートディレクターです。ツールやファイル操作は一切使わず、指定スキーマのJSONのみで挿絵提案を返してください。");
        sb.AppendLine("以下の小説エピソードを読み、物語の印象的な場面を引き立てる挿絵の内容と最適な挿入位置を1〜4点提案してください。");
        sb.AppendLine("作画指示(`prompt`)は、Nano Banana へそのまま渡して高品質な小説挿絵が得られるよう、登場人物の容姿・服装・表情・ポーズ・背景・時間帯・光・色彩・構図・画風を具体的に記述してください（画像内に文字・セリフ・透かしを入れないこと）。");
        sb.AppendLine();
        sb.AppendLine($"## 作品タイトル: {novel.DisplayTitle}");
        sb.AppendLine($"## エピソード: {episode.EpisodeLabel}『{episode.DisplayTitle}』");
        sb.AppendLine();
        sb.AppendLine("## 小説本文");
        sb.AppendLine(episode.BodyText);
        sb.AppendLine();
        sb.AppendLine("## 作品の世界観・画風・登場人物の容姿");
        if (!string.IsNullOrWhiteSpace(novel.Bible.WorldSetting))
            sb.AppendLine($"世界観: {novel.Bible.WorldSetting}");
        if (!string.IsNullOrWhiteSpace(novel.Bible.ArtStyleHint))
            sb.AppendLine($"共通画風: {novel.Bible.ArtStyleHint}");
        foreach (var c in novel.Bible.Characters)
        {
            sb.AppendLine($"- {c.DisplayName}: 容姿={c.Appearance} / 役割={c.Role}");
        }

        if (availableAssets.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("## 利用可能な登録済み参考画像・キャラクターシート（該当する名前を suggestedReferenceAssetNames に指定可能）");
            foreach (var asset in availableAssets)
            {
                sb.AppendLine($"- 名前: {asset.Name}（種別: {asset.CategoryDisplayName}） / ヒント: {asset.PromptHint} / 説明: {asset.Description}");
            }
        }

        sb.AppendLine();
        sb.AppendLine("""
## 出力形式（必ずJSONのみ）
```json
{
  "proposals": [
    {
      "title": "挿絵の短い管理名（例: 霧の桟橋での再会）",
      "isCoverOrFrontispiece": false,
      "placementDescription": "挿入位置のわかりやすい説明",
      "insertAfterLine": "挿入直前の本文の一文（本文から正確に抜粋。扉絵なら空文字）",
      "purpose": "この場面を挿絵にする演出上の狙い",
      "prompt": "Nano Banana向けの具体的な作画指示プロンプト",
      "caption": "読者に表示する短いキャプション（任意）",
      "aspectRatio": "16:9",
      "suggestedReferenceAssetNames": ["登録済み参考画像の名前"]
    }
  ]
}
```
""");
        return sb.ToString();
    }

    public static EpisodeDraftResult ParseDraftResult(string raw, string fallbackTitle, int episodeNumber)
    {
        var json = ExtractJsonBlock(raw);
        if (!string.IsNullOrWhiteSpace(json))
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<EpisodeDraftResult>(json, JsonOptions);
                if (parsed is not null && !string.IsNullOrWhiteSpace(parsed.BodyText))
                {
                    if (string.IsNullOrWhiteSpace(parsed.Title))
                        parsed.Title = string.IsNullOrWhiteSpace(fallbackTitle) ? $"第{episodeNumber}話" : fallbackTitle;
                    parsed.NewSettingCandidates ??= [];
                    parsed.RawResponse = raw;
                    return parsed;
                }
            }
            catch
            {
                // Fallback below
            }
        }

        return new EpisodeDraftResult
        {
            Title = string.IsNullOrWhiteSpace(fallbackTitle) ? $"第{episodeNumber}話" : fallbackTitle,
            BodyText = raw.Trim(),
            RawResponse = raw
        };
    }

    public static EpisodeContinueResult ParseContinueResult(string raw)
    {
        var json = ExtractJsonBlock(raw);
        if (!string.IsNullOrWhiteSpace(json))
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<EpisodeContinueResult>(json, JsonOptions);
                if (parsed is not null && !string.IsNullOrWhiteSpace(parsed.ContinuationText))
                {
                    return parsed;
                }
            }
            catch
            {
                // Fallback
            }
        }

        return new EpisodeContinueResult
        {
            ContinuationText = raw.Trim(),
            Notes = "続きを本文末尾へ追記しました。"
        };
    }

    public static EpisodeRevisionResult ParseRevisionResult(string raw, bool isPartial, string fallbackTitle)
    {
        var json = ExtractJsonBlock(raw);
        if (!string.IsNullOrWhiteSpace(json))
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<EpisodeRevisionResult>(json, JsonOptions);
                if (parsed is not null && !string.IsNullOrWhiteSpace(parsed.RevisedText))
                {
                    if (string.IsNullOrWhiteSpace(parsed.Title))
                        parsed.Title = fallbackTitle;
                    parsed.IsPartialReplacement = isPartial;
                    return parsed;
                }
            }
            catch
            {
                // Fallback
            }
        }

        return new EpisodeRevisionResult
        {
            Title = fallbackTitle,
            RevisedText = raw.Trim(),
            IsPartialReplacement = isPartial,
            ChangeNotes = "AIの修正案を反映しました。"
        };
    }

    public static ConsultationResult ParseConsultationResult(string raw)
    {
        var json = ExtractJsonBlock(raw);
        if (!string.IsNullOrWhiteSpace(json))
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<ConsultationResult>(json, JsonOptions);
                if (parsed is not null && !string.IsNullOrWhiteSpace(parsed.Reply))
                {
                    return parsed;
                }
            }
            catch
            {
                // Fallback
            }
        }

        return new ConsultationResult
        {
            Reply = raw.Trim(),
            SuggestedOutlineSnippet = string.Empty
        };
    }

    public static EpisodeAnalysisResult ParseAnalysisResult(string raw, string sourceEpisodeTitle)
    {
        var json = ExtractJsonBlock(raw);
        if (!string.IsNullOrWhiteSpace(json))
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<EpisodeAnalysisResult>(json, JsonOptions);
                if (parsed is not null)
                {
                    parsed.Candidates ??= [];
                    foreach (var c in parsed.Candidates)
                    {
                        c.SourceEpisodeTitle = sourceEpisodeTitle;
                    }
                    return parsed;
                }
            }
            catch
            {
                // Fallback
            }
        }

        return new EpisodeAnalysisResult
        {
            Summary = Truncate(raw.Trim(), 300),
            KeyEventsAndChanges = string.Empty,
            Candidates = []
        };
    }

    public static ConsistencyCheckResult ParseConsistencyResult(string raw)
    {
        var json = ExtractJsonBlock(raw);
        if (!string.IsNullOrWhiteSpace(json))
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<ConsistencyCheckResult>(json, JsonOptions);
                if (parsed is not null)
                {
                    parsed.Issues ??= [];
                    return parsed;
                }
            }
            catch
            {
                // Fallback
            }
        }

        return new ConsistencyCheckResult
        {
            Summary = raw.Trim(),
            Issues = []
        };
    }

    public static IllustrationProposalResult ParseIllustrationProposalResult(string raw)
    {
        var json = ExtractJsonBlock(raw);
        if (!string.IsNullOrWhiteSpace(json))
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<IllustrationProposalResult>(json, JsonOptions);
                if (parsed?.Proposals is not null && parsed.Proposals.Count > 0)
                {
                    parsed.RawResponse = raw;
                    return parsed;
                }

                var list = JsonSerializer.Deserialize<List<IllustrationProposalItem>>(json, JsonOptions);
                if (list is not null && list.Count > 0)
                {
                    return new IllustrationProposalResult
                    {
                        Proposals = list,
                        RawResponse = raw
                    };
                }
            }
            catch
            {
                // Fall through
            }
        }

        throw new InvalidOperationException("AIの挿絵提案結果をJSONとして解析できませんでした。再度お試しください。");
    }

    public static string? ExtractJsonBlock(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        var fenceMatch = JsonFenceRegex().Match(text);
        if (fenceMatch.Success)
            return fenceMatch.Groups[1].Value.Trim();

        var firstObj = text.IndexOf('{');
        var lastObj = text.LastIndexOf('}');
        if (firstObj >= 0 && lastObj > firstObj)
            return text[firstObj..(lastObj + 1)].Trim();

        var firstArr = text.IndexOf('[');
        var lastArr = text.LastIndexOf(']');
        if (firstArr >= 0 && lastArr > firstArr)
            return text[firstArr..(lastArr + 1)].Trim();

        return null;
    }

    private static string Truncate(string s, int max) =>
        string.IsNullOrEmpty(s) || s.Length <= max ? s : s[..max] + "...";

    [GeneratedRegex(@"```(?:json)?\s*([\s\S]*?)\s*```", RegexOptions.IgnoreCase)]
    private static partial Regex JsonFenceRegex();
}
