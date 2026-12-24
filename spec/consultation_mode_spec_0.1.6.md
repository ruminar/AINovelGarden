# AINovelGarden 0.1.6 新機能「相談モード」設計仕様書（確定版）

- **対象バージョン**: `0.1.6`（ベース: `0.1.5` / `develop` ブランチ）
- **ステータス**: 実装完了・単体テスト全件合格（実機確認待ち）
- **対象範囲**: 短いプロットからAIと対話して長編小説の構想を育て、既存の執筆・設定資料・バッチ執筆機能へ引き渡す「相談モード」の設計
- **対象外**: 夜間バッチの拡張、推敲モード、ComfyUI連携（ただしこれらを阻害しないデータ構造・責務分離とする）

---

## 0. 既存コードベース調査の要点

現行の `0.1.5` 実装を踏まえ、以下を前提として再利用・整合を図ります。

- **ナビゲーションと遅延初期化**: `MainWindow.xaml` の上部タブは `1. 執筆・相談`〜`5. バッチ執筆`＋ユーティリティ（`参考画像`・`設定`）で構成され、`MainWindow.EnsureViewCreated` により初回表示時にのみ各ビューを生成する遅延初期化を維持している。
- **既存の「AIと相談」サイドタブ**: `WritingStudioView.xaml` 内の右ペインには、選択中の話の執筆中に軽く相談して `OutlineMemo` へ追記する軽量チャット（`NovelProject.ConsultationHistory`、`ConsultStoryAsync`）が存在する。IME安全な `Ctrl+Enter` 送信（`ConsultationInputHelper`）と `Ctrl+マウスホイール` ズーム（`ConsultationFontSize`）が実装済み。
- **新規作品作成（0.1.5仕様）**: 新規作品は「第一章・0話」で作成されるため、相談モードの起点として自然に扱える。
- **AI基盤と多言語対応**: `INovelAiService` / `NovelAiService` が `AntigravityCli`、`Ollama`（JSON Schema指定・`EstimateTokenCount`・`GetModelContextInfoAsync`・キャンセル対応）、明示選択時の `GeminiApi` を統一的に扱う。UI（967キー）・プロンプト（64キー）は10言語JSONで一元管理され、`LocalizationTests` で完全一致を検証している。
- **保存・排他・互換性**: 作品単位の補助状態は `data/novels/<folder>/batch-draft.json` のように `novel.json` と分離し、`AppJsonContext`（Source Generator）＋ `WorkspaceRepository.WriteTextAtomic` で原子保存している。複数ウィンドウ排他およびバッチ実行中ロックは `WindowWorkspaceCoordinator` で管理している。

---

## 1. 画面構成と操作フロー

### 1.1 画面の位置づけと既存「AIと相談」との棲み分け

| 機能 | 配置 | 役割 | スコープ |
|---|---|---|---|
| **新設「相談モード」** | 上部メインナビゲーションの先頭 **`0. 💬 相談モード`**（`0. 相談モード` → `1. 執筆・相談` → `2. 設定資料` → `3. 挿絵管理` → `4. プレビュー・出力` → `5. バッチ執筆`） | 短い種プロットから世界観・人物・関係・伏線・結末・章構成までを体系的に育て、確定して設定資料・バッチ執筆・作品ツリーへ引き渡す企画ワークスペース | **作品全体（1作品1セッション）** |
| 既存「AIと相談」（執筆画面の右ペイン） | `1. 執筆・相談` 右側サブタブ | いま執筆中の話の描写・言い回し・次の一手を素早く聞く補助チャット | **執筆中の話** |

既存の右ペイン「AIと相談」は用途が異なるため削除せず維持し、新規の「相談モード」は作品全体の構想づくりに特化させます。

### 1.2 画面レイアウト

左ペインの既存「作品ツリー」（`ExplorerTreeView`）は維持し、メイン領域に遅延生成される `ConsultationModeView` を表示します。メイン領域は `infra:SplitPanelGrid` で左右2ペインに分割し、ドラッグで幅を調整・保存（`AppSettings.PanelWidths.ConsultationPane`）できるようにします。

```
┌──────────────┬──────────────────────────────┬────────────────────────────────────────┐
│ 作品ツリー   │ [左ペイン] AIとの対話        │ [右ペイン] 現在の小説構想（編集・確定）│
│ (既存維持)   │                              │                                        │
│              │ ・起点プロット（折りたたみ可）│ [ツールバー]                           │
│ 📚 作品A     │ ・相談トピック選択チップ     │  既存設定を取込 | 構想へ反映 | 引き渡し│
│  ├─ 第一章   │   (全体/世界観/人物/展開/章) │                                        │
│  └─ ...      │                              │ [構想サブタブ]                         │
│              │ ┌──────────────────────────┐ │  ①基本・結末 ②世界観 ③人物 ④関係       │
│              │ │ 対話履歴 (ScrollViewer)  │ │  ⑤固有設定   ⑥伏線   ⑦章・話構成       │
│              │ │  [要約済みターン表示帯]  │ │                                        │
│              │ │  ✍ ユーザー / 🤖 AI      │ │  各項目に [🔓 相談中 / 🔒 確定済] 切替  │
│              │ │  (フォローアップ質問例)  │ │  ＋ 直接テキスト編集・カード追加/削除   │
│              │ └──────────────────────────┘ │                                        │
│              │                              │ ────────────────────────────────────── │
│              │ ┌──────────────────────────┐ │ [下段パネル] AIからの構想更新提案 (N件)│
│              │ │ 入力欄 (Ctrl+Enter送信)  │ │  ・変更対象 / 変更前→変更後 / 理由     │
│              │ │ [送信][停止][構想抽出]   │ │  ・🔒確定済みへの提案はブロック警告表示 │
│              │ └──────────────────────────┘ │  ・[承認] [却下] / [未確定を一括承認]  │
└──────────────┴──────────────────────────────┴────────────────────────────────────────┘
```

#### UI・操作性のポイント
- **起点プロット（種アイデア）欄**: 対話ペイン最上部に「最初に思いついた短いプロット」を保持・表示（折りたたみ可能）。相談が進んでも原点を見失わないようにする。
- **相談フォーカス切替（任意）**: 「おまかせ（全体）」「世界観・舞台」「登場人物・関係」「展開・伏線・結末」「章・話構成」などのクイック切替を設け、AIの質問・提案の焦点を誘導できる（未選択でも自由対話可能）。
- **小説構想ペイン（右）**: 対話履歴とは明確に独立した構造化エディタ。ユーザーはいつでも任意の項目を直接編集でき、**項目ごと・カードごとに「確定（ロック）」ON/OFF** を切り替えられる。
- **AI構想更新提案パネル（右下・折りたたみ可）**: 既存の「冗長性・文章校正チェック」や「AI新設定候補」のUXパターンを踏襲し、変更前・変更後・理由を一覧表示して **個別承認・却下・一括承認** を行う。
- **既存操作感の継承**:
  - 入力欄は `ConsultationInputHelper` を再利用（`Ctrl+Enter` 送信、`Enter` 改行、IME変換確定の誤送信防止、送信中の重複送信防止）。
  - 対話ログ・構想テキスト領域で `Ctrl+マウスホイール` によるフォントサイズ拡大・縮小（`ConsultationFontSize` を共通利用、または相談モードでも即時連動）。
  - AI応答待ち中はUI全体をフリーズさせず、「中止」ボタンで `CancellationToken` によるキャンセルを可能にする。
  - 既存のライト／ダーク／システムテーマおよび10言語対応に完全準拠。

### 1.3 操作フロー

```mermaid
flowchart TD
    A["作品を選択（新規0話作品 or 既存作品）"] --> B["相談モードタブを開く"]
    B --> C{"保存済み相談セッションあり?"}
    C -- "あり" --> D["前回の対話履歴・構想・未処理提案を復元"]
    C -- "なし" --> E["新規セッション開始（既存作品なら任意で既存設定を参照/取込）"]
    D --> F["短いプロット入力 / AIと自由対話"]
    E --> F
    F --> G["AIが返答＋深掘り質問＋構想更新提案(構造化)を返却"]
    G --> H{"提案のレビュー"}
    H -- "承認（確定済みは保護）" --> I["小説構想へ反映＆自動保存"]
    H -- "却下 / 無視" --> J["構想は変更せず対話継続"]
    I --> K["ユーザーが構想を直接編集・確定(ロック)を設定"]
    J --> F
    K --> L{"中断 or 構想完成?"}
    L -- "アプリ終了/他タブ移動" --> M["consultation-session.json へ原子保存"]
    M -. "次回起動" .-> D
    L -- "完成・執筆へ進む" --> N["「既存機能へ引き渡す」ダイアログを開く"]
    N --> O["1) 設定資料(StoryBible)へ反映\n2) バッチ執筆下書き or 作品ツリーへ章・話構成を反映"]
```

---

## 2. データ構造と保存方式

### 2.1 ファイル配置と保存方針

`0.1.5` のバッチ執筆で確立した「作品フォルダ配下の独立JSONファイル＋原子保存」パターンを踏襲します。

```text
data/novels/<novel-folder>/
├── novel.json                  # 既存（変更なし：メタ情報・章・StoryBible・簡易相談履歴）
├── story-bible.md              # 既存（設定資料の人間可読Markdown）
├── batch-draft.json            # 既存（バッチ執筆の構成下書き）
├── batch-state.json            # 既存（バッチ執筆の実行状態）
├── consultation-session.json   # 【新規】相談モードのセッション（対話・構想・提案・要約）
├── consultation-concept.md     # 【新規】構想の人間可読Markdown（アプリなしでも閲覧可能）
└── episodes/
```

- **1作品につき1セッション**: 作品フォルダごとに単一の `consultation-session.json` を保持する。新章や続編の相談を行いたい場合は、そのままセッションを継続するか、確認ダイアログ付きで「構想を維持したまま対話履歴のみリセット」できるようにする。
- **ロック（確定）粒度**: スカラー項目（タイトル・ジャンル・テーマ・あらすじ・結末・世界観・文体・画風）は項目単位、リスト項目（登場人物・人物関係・固有設定・伏線・章案・話案）はカード単位で個別に確定（🔒）を切り替えられる。
- **起動速度の維持**: `consultation-session.json` は起動時には読み込まず、ユーザーが「0. 相談モード」タブを開いて対象作品を表示したタイミングでオンデマンド読み込みする。
- **原子保存と耐障害性**: `WorkspaceRepository.WriteTextAtomic` を使用し、保存途中の強制終了によるファイル破損を防止する。
- **後方互換性**: ファイルが存在しない `0.1.0`〜`0.1.5` の既存作品を開いた場合は空の初期セッションを生成し、初回編集・初回送信までは不要なファイルを書き込まない。
- **Source Generation**: 新規ルート型 `ConsultationSession` を `AppJsonContext` に `[JsonSerializable]` 登録し、すべての列挙型に `[JsonConverter(typeof(JsonStringEnumConverter<TEnum>))]` を付与する。
- **未所属の話の扱い**: 相談モードは作品単位の機能のため、未所属の話を選択中は「作品を選択または新規作成してください」の案内を表示する（`BatchWritingView` と統一）。

### 2.2 C# データモデル案（`Models/ConsultationModeModels.cs`）

```csharp
public enum ConsultationFocusArea
{
    General,          // 全体・おまかせ
    PremiseAndEnding, // テーマ・あらすじ・結末
    WorldAndStyle,    // 世界観・文体・画風
    Characters,       // 登場人物・人物関係
    PlotAndForeshadowing, // 展開・伏線
    ChapterStructure  // 章・話構成
}

public enum ConceptSectionKind
{
    Title,
    Genre,
    ThemeAndHook,
    Synopsis,
    EndingPlan,
    WorldSetting,
    StyleGuide,
    ArtStyleHint,
    Character,
    Relationship,
    Lore,
    Foreshadowing,
    ChapterPlan
}

public enum ConceptProposalOperation
{
    SetField,    // テキスト項目（世界観・結末など）の更新・追記
    AddItem,     // 人物・関係・固有設定・伏線・章案の新規追加
    UpdateItem,  // 既存カードの一部または全体の更新
    RemoveItem   // カードの削除提案（確定済みはブロック）
}

public enum ConceptProposalStatus
{
    Pending,
    Applied,
    Rejected
}

public enum ConceptEditSource
{
    User,
    AiApproved,
    ImportedFromNovel
}
```

#### 主要エンティティ構造

1. **`ConsultationSession`**（`consultation-session.json` のルート）
   - `int SchemaVersion = 1`
   - `string SessionId`（例: `csess-xxxxxxxx`）
   - `string NovelId`
   - `string SeedPlot`（最初にユーザーが入力した短いプロット）
   - `ConsultationFocusArea FocusArea`
   - `bool IncludeExistingNovelContext`（既存作品のStoryBible・執筆済みあらすじをAI参照に含めるか）
   - `NovelConceptDocument Concept`（現在の構造化構想）
   - `List<ConsultationTurn> Messages`（全対話履歴。UIには全文表示）
   - `List<ConceptUpdateProposal> PendingProposals`（承認待ちのAI構想更新提案）
   - `ConsultationContextDigest Digest`（長会話時の古いターン要約）
   - `DateTimeOffset? LastHandedOffAt`（最後に設定資料／バッチ等へ引き渡した日時）
   - `DateTimeOffset CreatedAt / UpdatedAt`

2. **`LockableTextField`**（スカラー項目の確定保護ラッパー）
   - `string Value`
   - `bool IsConfirmed`（`true` の場合、AIによる無断変更を禁止・提案もブロック警告）
   - `ConceptEditSource UpdatedBy`
   - `DateTimeOffset UpdatedAt`

3. **`NovelConceptDocument`**（構造化された現在の小説構想）
   - スカラー項目（すべて `LockableTextField`）:
     - `Title`, `Genre`, `ThemeAndHook`, `Synopsis`, `EndingPlan`, `WorldSetting`, `StyleGuide`, `ArtStyleHint`
   - カードリスト（各カードが `string Id`, `bool IsConfirmed`, `string? LinkedStoryBibleId` を持つ）:
     - `List<ConceptCharacterCard> Characters`（Name, Reading, Role, Appearance, Personality, SpeechStyle, Abilities, Notes）
     - `List<ConceptRelationshipCard> Relationships`（FromCharacterName, ToCharacterName, RelationType, Description）
     - `List<ConceptLoreCard> LoreEntries`（Name, Category, Summary, Details）
     - `List<ConceptForeshadowingCard> Foreshadowings`（Title, Description, PlannedPlantPoint, PlannedPayoffPoint）
     - `List<ConceptChapterPlan> ChapterPlans`（`Id`, `IsConfirmed`, `string? LinkedChapterId`, `Order`, `Title`, `Summary`, `List<ConceptEpisodeOutline> Episodes`）
   - **`ConceptEpisodeOutline`**:
     - `string Id`, `bool IsConfirmed`, `string? LinkedEpisodeId`, `int Order`, `string Title`, `string OutlineMemo`, `int TargetWordCount`

4. **`ConceptUpdateProposal`**（AIから返された構想更新の候補）
   - `string ProposalId`
   - `ConceptSectionKind Section`
   - `ConceptProposalOperation Operation`
   - `string? TargetItemId`（既存カード更新・削除時）
   - `string TargetDisplayName`（UI表示用の対象名）
   - `string BeforePreview` / `string AfterPreview`（人間が比較しやすい要約）
   - `string Reason`（なぜこの更新を提案するか）
   - `ConceptProposalPayload Payload`（フィールド値またはカード各項目を型安全に保持）
   - `bool TargetsConfirmedItem`（生成・検証時にコード側で算出する保護フラグ）
   - `ConceptProposalStatus Status`
   - `string? SourceTurnId`

5. **`ConsultationContextDigest`**（コンテキスト圧縮用のローリング要約）
   - `string SummaryText`（過去の議論の経過）
   - `List<string> KeyDecisions`（議論で合意した方針・却下した案のメモ）
   - `List<string> OpenQuestions`（まだ結論が出ていない論点）
   - `string? CompactedUpToTurnId`
   - `int CompactedTurnCount`
   - `DateTimeOffset? UpdatedAt`

---

## 3. AIとの対話および構想更新の仕組み

### 3.1 対話と構想更新の2モード併用

ユーザー体験とローカルLLM（Ollama）の精度の両立を図るため、以下の2つの更新経路を設けます。

1. **対話ターン毎の同時提案（標準フロー）**
   - ユーザーがメッセージを送ると、AIは構造化JSONで「対話の返答（`reply`）」「次に深掘りするとよい質問案（`followUpQuestions`）」「今回の対話で具体化した構想更新提案（`proposals`）」を返す。
   - まだアイデア出し段階・雑談段階であれば `proposals` は空配列でよく、決まったことや具体化した要素だけを差分提案として受け取る。
2. **明示的「対話から構想を整理・抽出」アクション（補助フロー）**
   - 何往復か自由にブレストした後で「ここまでの話から登場人物や章構成を一気に整理して」と押せる専用ボタンを提供。
   - 特にコンテキストや推論力が限られる小型のOllamaモデルでは、自由対話ターンと構造化抽出ターンを分けられることで抽出品質が安定する。

### 3.2 構造化JSON応答スキーマ

既存の `NovelAiService` と同様に JSON Schema を定義し、Antigravity CLI・Ollama（`format` JSON Schema）・Gemini API で共通利用します。キー名や列挙値は固定英語キーとし、自然言語テキスト（返答・理由・構想内容）のみ `LocalizationService` の選択言語に従わせます。

```json
{
  "type": "object",
  "properties": {
    "reply": { "type": "string" },
    "followUpQuestions": {
      "type": "array",
      "items": { "type": "string" }
    },
    "proposals": {
      "type": "array",
      "items": {
        "type": "object",
        "properties": {
          "section": {
            "type": "string",
            "enum": ["Title", "Genre", "ThemeAndHook", "Synopsis", "EndingPlan", "WorldSetting", "StyleGuide", "ArtStyleHint", "Character", "Relationship", "Lore", "Foreshadowing", "ChapterPlan"]
          },
          "operation": {
            "type": "string",
            "enum": ["SetField", "AddItem", "UpdateItem", "RemoveItem"]
          },
          "targetItemId": { "type": "string" },
          "targetName": { "type": "string" },
          "reason": { "type": "string" },
          "fieldValue": { "type": "string" },
          "character": { "type": "object" },
          "relationship": { "type": "object" },
          "lore": { "type": "object" },
          "foreshadowing": { "type": "object" },
          "chapterPlan": { "type": "object" }
        },
        "required": ["section", "operation", "targetName", "reason"]
      }
    }
  },
  "required": ["reply", "followUpQuestions", "proposals"]
}
```

### 3.3 ユーザー確定済み構想の保護メカニズム（二層防御）

> [!IMPORTANT]
> AIは「確定（🔒ロック）」された構想を絶対に無断で変更できません。プロンプトの指示だけに頼らず、アプリケーションコード側で機械的に強制します。

1. **第1層：プロンプトによる明示制約**
   - AIへ渡す構想コンテキストを **「🔒 確定済み設定（変更禁止・前提条件として厳守）」** と **「🔓 検討中・未確定の設定（変更・肉付け・提案可能）」** に明確に分離して提示する。
   - 確定済み設定と矛盾する展開を思いついた場合は、設定を書き換えるのではなく `reply` 内でユーザーに確認・相談するようプロンプトで指示する。
2. **第2層：コード側ガード（`ConsultationConceptService`）**
   - **自動上書きの禁止**: AIが返した `proposals` はすべて `PendingProposals` に一旦ステージングされ、ユーザーの明示操作なしに `NovelConceptDocument` を書き換えない。
   - **確定済み対象の検知・遮断**:
     - スカラー項目の `IsConfirmed == true`、または対象カード（ID一致または同名一致）の `IsConfirmed == true` に該当する提案を受信した場合、コード側で `TargetsConfirmedItem = true` を設定する。
     - 「未確定の提案を一括承認」では `TargetsConfirmedItem == true` の提案を**確実にスキップ**する。
     - 個別カードでも「承認」ボタンを無効化（ロックアイコン＋理由ツールチップ表示）し、反映したい場合はユーザーが先に右ペインでロック解除するか、明示的な確認操作を行わない限り適用できない。
   - **古い提案の鮮度チェック**: 提案生成後にユーザーが手動で該当項目を編集・ロックした場合も、適用直前に再チェックして意図しない上書きを防ぐ（`RedundancyCheckApplier` と同等の安全思想）。

### 3.4 長時間の相談によるコンテキスト肥大化対策（3階層コンテキスト管理）

`BatchContextBuilder` で実績のあるトークン予算管理方式を応用し、**「構造化された現在の構想」を正（Canonical Source of Truth）** として扱うことで、数十〜数百ターンの長い相談でもコンテキストが破綻しない設計とします。

```text
[AIへ送るプロンプト構成（優先度順）]
┌──────────────────────────────────────────────────────────┐
│ Tier 1（必須・無断切り捨て禁止）                         │
│  ・システム指示・出力スキーマ・現在の相談フォーカス      │
│  ・起点プロット (SeedPlot)                               │
│  ・現在の NovelConceptDocument（🔒確定 / 🔓未確定 分離） │
│  ・今回のユーザー発言                                    │
├──────────────────────────────────────────────────────────┤
│ Tier 2（可変・ローリング要約）                           │
│  ・既存作品参照コンテキスト（ON時のみ・必要に応じ圧縮）  │
│  ・ConsultationContextDigest（古い対話の要約・合意事項） │
├──────────────────────────────────────────────────────────┤
│ Tier 3（可変・直近生ログ）                               │
│  ・直近 K ターンの対話原文（既定: 最大10ターン）         │
└──────────────────────────────────────────────────────────┘
```

#### 動作フロー
1. **通常時**: `Digest`（あれば）＋直近10ターン＋現在の構想を送る。
2. **自動ローリング圧縮トリガー**:
   - 未要約の対話が一定ターン数（例：12ターン）を超えた場合、または `OllamaClient.EstimateTokenCount` による推定トークン数がモデルの有効コンテキスト長（`num_ctx`）の **70%（出力余白除く）** を超えた場合、直近4〜6ターンを残してそれ以前のターンを `ConsultationContextDigest` に要約統合する（専用軽量プロンプト `SummarizeConsultationHistoryAsync`）。
   - **元履歴の非破壊**: UI上の `Messages` 配列からは削除せず、`IsCompactedIntoDigest = true` として視覚的に区切り線を表示するため、ユーザーは過去の全発言をいつでも遡って読める。
3. **要約失敗・限界超過時のフェイルセーフ**:
   - 要約処理に失敗してもユーザー入力や構想は失わず、直近ウィンドウを段階的に縮小（10→6→4→2ターン）して再計算する。
   - Tier 1（必須の構想データ＋今回発言）だけでコンテキスト上限を超える場合は、**無断切り捨てを行わず** `OllamaContextOverflowException` と同様の明確な警告と対処法（コンテキストサイズ `num_ctx` の引き上げ／不要項目の整理など）を表示して停止する。
   - ユーザー自身のタイミングで圧縮できる「対話履歴を要約圧縮」ボタンも提供する。

---

## 4. 既存機能との連携方式

### 4.1 既存作品からの参照・取り込み（続編・途中からの再構成にも対応）

新作（0話）だけでなく、すでに設定資料や執筆済み話がある既存作品でも相談モードを活用できます。

- **参照モード（既定ON・非破壊）**: 既存作品に `StoryBible` や執筆済み話がある場合、有効な設定カードと執筆済み話の `Summary` を読み取り専用コンテキストとしてAIに渡せる（無効カードや未執筆話の `OutlineMemo` は既成事実として混ぜない）。
- **構想シートへの初期取り込み（明示ボタン）**: 「既存の設定資料を構想シートへ読み込む」ボタンにより、`NovelProject` の `Title` / `Synopsis` / `Bible`（有効カード）および既存章を `NovelConceptDocument` へ複製インポートできる。インポートした項目には `LinkedStoryBibleId` / `LinkedChapterId` を記録し、必要に応じて最初から「確定（ロック）」状態にすることも可能。

### 4.2 既存機能への引き渡し（ハンドオフ）

構想がまとまったら、「既存機能へ引き渡す」アクションから **引き渡し確認ダイアログ（プレビュー＆対象選択）** を開き、ユーザーが選んだ項目だけを安全に反映します。

#### ① 作品基本情報・設定資料（`2. 設定資料` / `StoryBible`）への反映
- **作品基本情報**（`Title`, `Genre`, `Synopsis`, `WorldSetting`, `StyleGuide`, `ArtStyleHint`）:
  - 反映先が空ならそのまま設定。
  - 反映先に既存テキストがある場合は、項目ごとに **「維持（スキップ）」「末尾に追記」「上書き」** を選択可能（デフォルトは既存保護の「維持」または「追記」）。
- **設定カード**（登場人物・人物関係・固有設定・伏線）:
  - `LinkedStoryBibleId` が一致する既存カードがある場合：差分更新するか新規カードとして追加するかを選択可能。既存の `ReferenceAssetIds` や `ManagementLabel`、`IsEnabled` は保持する。
  - 新規カードの場合：`StoryBible` へ `IsEnabled = true` で追加し、採番されたIDを構想側の `LinkedStoryBibleId` に書き戻して再引き渡し時の重複追加を防ぐ。
  - 無効化されている既存設定カードや参考画像には一切手を触れない。
- 反映後は `WorkspaceRepository.SaveNovel` で `novel.json` と `story-bible.md` を更新する。

#### ② 章・話構成の引き渡し（2つのルートを選択可能）

| 引き渡しルート | 反映先 | 特徴・推奨ユースケース |
|---|---|---|
| **ルートA：バッチ執筆の下書きへ渡す（推奨）** | `5. バッチ執筆` の `BatchPlanDraft`（`batch-draft.json`） | `OverallConceptAndEnding` に構想のあらすじ・結末を反映し、章・話構成を `BatchPlanItem` 群として登録。作品ツリーを即座に変更せず、バッチ画面で文字数や話数を微調整してから確定・夜間バッチ執筆へ進める。 |
| **ルートB：作品ツリーへ直接登録する** | `NovelProject.Chapters` ＋ 未執筆 `NovelEpisode` | 手動執筆・1話ずつAI執筆したい方向け。新規章と本文未執筆の話（`Title`・`OutlineMemo`・`TargetWordCount` のみ設定）をツリーへ登録する。 |

- **既存本文の絶対保護**: ルートA・Bいずれでも、`IsBodyLoaded` や保存済み `body.txt` を確認し、**既に本文が存在する話の上書き・削除は一切行わない**。
- **冪等性**: 再引き渡し時に `LinkedChapterId` / `LinkedEpisodeId` を照合し、同じ章・話を重複作成しない。

### 4.3 作品丸ごと複製（`NovelDuplicationService`）との連携

`NovelDuplicationService` による作品丸ごと複製において、相談モードのデータも独立した複製対象に含めます。

- **複製対象**: 元作品フォルダに `consultation-session.json` が存在する場合は複製先へ独立コピーする（`consultation-concept.md` も整合した内容で出力）。
- **IDの再採番と参照リマップ**:
  - `SessionId`・`NovelId`・各構想カードID・`ProposalId`・`TurnId` を新規発行する。
  - `LinkedStoryBibleId`・`LinkedChapterId`・`LinkedEpisodeId` は、複製時に生成された新しい設定カードID・章ID・話IDへリマップする（複製元IDが残らないようにする）。
  - 確定（ロック）状態、起点プロット、対話履歴、未処理提案、ローリング要約はそのまま複製先へ引き継ぐ。
- **独立性とロールバック**: 複製先の相談セッションを編集・リセット・引き渡ししても元作品には一切影響しない。複製途中で失敗した場合は、既存のトランザクション後処理で新規作成したディレクトリごと安全に破棄する。

### 4.4 将来機能（夜間バッチ拡張・推敲モード・ComfyUI連携）への配慮

- **夜間バッチ執筆**: `BatchPlanDraft` との直接連携インターフェースをサービス層（`ConsultationHandoffService`）に分離しているため、将来のバッチ拡張時にも疎結合のまま追従可能。
- **推敲モード（将来）**: `consultation-session.json` 内の `ThemeAndHook` / `EndingPlan` / 確定済み構想を「作品本来の設計意図」として読み取り参照できる構造にしておく。
- **ComfyUI連携（将来）**: `ArtStyleHint` と各キャラクターの `Appearance` がそのまま `StoryBible` へ引き継がれるため、将来の画像バッチ生成パイプラインと完全に整合する。

---

## 5. 変更が必要となる既存機能と影響範囲

| 対象ファイル / 領域 | 変更種別 | 変更内容・影響 |
|---|---|---|
| `Models/ConsultationModeModels.cs` | 新規 | 相談セッション、ロック可能構想モデル、更新提案、ローリング要約の定義 |
| `Services/ConsultationConceptService.cs` | 新規 | 確定済み項目保護ガード、提案検証・適用・却下、Markdown生成 |
| `Services/ConsultationContextBuilder.cs` | 新規 | 3階層コンテキスト構築、トークン予算計算、自動圧縮判定 |
| `Services/ConsultationHandoffService.cs` | 新規 | 既存作品からの取込、StoryBible・BatchPlanDraft・作品ツリーへの非破壊引き渡し |
| `ViewModels/ConsultationViewModels.cs` | 新規 | 相談画面用の項目VM・提案カードVM・引き渡しプレビューVM |
| `ViewModels/MainViewModel.ConsultationMode.cs` | 新規 | 相談モードのコマンド、オンデマンド読込・自動保存、AI呼び出し、排他制御 |
| `Views/ConsultationModeView.xaml(.cs)` | 新規 | 相談モードの専用画面（`SplitPanelGrid`、`Ctrl+Enter`、`Ctrl+Wheel`） |
| `Views/ConsultationHandoffWindow.xaml(.cs)` | 新規 | 設定資料・バッチ執筆・作品ツリーへの引き渡し確認ダイアログ |
| `Models/AppJsonContext.cs` | 変更 | `[JsonSerializable(typeof(ConsultationSession))]` の追加 |
| `Models/AppSettings.cs` | 変更 | `PanelWidths.ConsultationPane` の追加（Nullable・完全後方互換） |
| `Services/PortablePathService.cs` | 変更 | `GetNovelConsultationSessionFilePath` / `GetNovelConsultationConceptMarkdownPath` 追加 |
| `Services/WorkspaceRepository.cs` | 変更 | `LoadConsultationSession` / `SaveConsultationSession`（原子保存）追加 |
| `Services/NovelAiService.cs` | 変更 | `INovelAiService` に `ConsultConceptAsync`、`ExtractConceptUpdatesAsync`、`SummarizeConsultationHistoryAsync` をデフォルト実装付きで追加（既存テストモックの破壊を防止） |
| `MainWindow.xaml` / `MainWindow.xaml.cs` | 変更 | 先頭タブ `0. 💬 相談モード` の追加、`ConsultationHost` の遅延生成追加、終了時保存フック接続 |
| `ViewModels/MainViewModel.cs` / `.Explorer.cs` / `.MultiWindow.cs` / `.Batch.cs` | 変更 | 作品切替時の相談セッション保存・切替、バッチ実行中ロック連動、引き渡し後のバッチ画面・ツリー同期 |
| `Services/WindowWorkspaceCoordinator.cs` | 変更 | `IsAnyWindowBusy` に相談モードAI処理中フラグを反映（言語変更・終了保護） |
| `Services/NovelDuplicationService.cs` | 変更 | `consultation-session.json` / `consultation-concept.md` の独立複製、内部ID再採番および `LinkedStoryBibleId` / `LinkedChapterId` / `LinkedEpisodeId` のリマップを追加 |
| `Localization/ui/*.json`（10言語） | 変更 | 相談モードUI・ダイアログ・エラー文言を全10言語へ追加 |
| `Localization/prompts/*.json`（10言語） | 変更 | 相談対話・構想抽出・履歴要約プロンプトを全10言語へ追加 |
| `README.md` / `README.en.md` / `.csproj` | 変更 | 機能説明の追記およびバージョン `0.1.6` への更新 |

> [!NOTE]
> 既存の `NovelProject` / `NovelEpisode` / `BatchPlanDraft` / `BatchRunState` のJSONスキーマには破壊的変更を加えません。

---

## 6. 技術的な課題とその対策

| 課題 | リスク | 対策 |
|---|---|---|
| **ローカルLLM（Ollama）の構造化JSON破綻** | 小〜中規模モデルで複雑なネストJSONが崩れ、会話返答まで失われる | ① 既存 `NovelAiService` のJSON抽出・修復パーサを再利用。② `proposals` 部分が不正でも `reply` が有効なら会話応答を救済し、不正な提案だけを安全に破棄して警告表示。③ 自由対話と構造化抽出を分離できる「対話から構想抽出」ボタンを併用。 |
| **長時間対話によるコンテキスト長超過** | Ollamaの `num_ctx` 超過でエラーまたは暗黙切り捨てによる設定忘れ | 3階層コンテキスト管理＋`OllamaClient.EstimateTokenCount` による事前予算検査。古いターンを `ConsultationContextDigest` へローリング圧縮し、Tier 1（確定済み構想＋最新発言）は絶対に無断切り捨てせず明確なエラー・対処案内を表示。 |
| **確定済み構想のAIによる無断変更** | プロンプト指示だけではLLMが確定設定を書き換える提案を混ぜる場合がある | プロンプトでの分離明示に加え、`ConsultationConceptService` で全提案をコード検証し、確定済み項目への提案は一括承認から除外・個別適用もブロックする二層防御を実装。 |
| **複数ウィンドウ・バッチ執筆との競合** | 夜間バッチ実行中の作品へ相談モードから設定資料や章を上書きして不整合が起きる | `WindowWorkspaceCoordinator.IsNovelLockedByBatch(novelId)` を監視し、バッチ実行中の作品では「引き渡し」と構想変更をロック（閲覧のみ許可）。他ウィンドウで開いた別作品の相談は妨げない。 |
| **起動速度・メモリ消費への悪影響** | 相談ログや構想UIをアプリ起動時に読み込むと0.1.1の高速化が後退する | `ConsultationModeView` は初回タブ遷移時まで生成しない（`ConsultationHost`）。`consultation-session.json` も作品選択＋相談タブ表示時にのみ遅延読み込みし、他作品切替時は変更がある場合のみ保存。 |
| **WPF UIのバインディング・入力不具合** | IME変換確定時の誤送信、コンボボックスの `Clear()` による選択喪失、長文履歴のスクロール重さ | 既存 `ConsultationInputHelper` を再利用。リスト更新はインプレース更新パターンを徹底。AI処理中は `IsConsultationModeBusy` で二重送信防止＋キャンセルボタン有効化。 |

---

## 7. テスト方針

自動テストでは**制御可能なモックAI（`INovelAiService` のテストダブル）**を使用し、実機でのAntigravity CLI / Ollama動作確認とは明確に分離します。実行時は常にハングタイムアウト（`--blame-hang-timeout 15s`）を設定します。

### 新規追加する主なテストケース（`AINovelGarden.Tests`）

1. **永続化・中断・再開テスト**
   - `ConsultationSession` の保存・再読み込み（`AppJsonContext` ラウンドトリップ）で、対話履歴・構想各項目・確定（ロック）状態・未処理提案・ローリング要約が欠落なく復元されること。
   - 原子保存失敗時に既存ファイルが破損しないこと。
   - `0.1.5` 形式（`consultation-session.json` 未存在）の作品をエラーなく開けること。
2. **確定済み構想保護テスト**
   - `IsConfirmed == true` のスカラー項目（世界観・結末等）および各カード（人物・関係・固有設定・伏線・章案）に対するAI提案が `TargetsConfirmedItem = true` と判定され、一括承認・通常適用で一切書き換わらないこと。
   - ロック解除後は正常に適用でき、手動編集も常に可能であること。
   - 提案生成後にユーザーが手動編集・ロックした項目への古い提案が安全にブロックされること。
3. **コンテキスト肥大化対策テスト**
   - ターン数・推定トークン数が閾値を超えた際に古いターンが `ConsultationContextDigest` に要約されつつ、UI用の `Messages` 全文は失われないこと。
   - Tier 1 必須構想のみでコンテキスト上限を超える場合、無断切り捨てせず `OllamaContextOverflowException` 相当の明確なエラーとなること。
4. **既存機能への引き渡しテスト**
   - `StoryBible` への引き渡しで、既存カード・無効カード・参考画像紐付けを壊さずに追加・更新でき、再引き渡しで重複カードが作られないこと。
   - `BatchPlanDraft` への引き渡しで、`OverallConceptAndEnding` と各話の `BatchPlanItem` が正しく生成されること。
   - 作品ツリーへの直接登録で、既に本文（`body.txt`）が存在する話（未読み込み含む）が絶対に上書きされないこと。
5. **エラー耐性・キャンセル・排他テスト**
   - 不正JSON・通信失敗・キャンセル時に既存の構想データや対話履歴が破壊されないこと。
   - バッチ実行中の作品に対する引き渡し・変更が `WindowWorkspaceCoordinator` のロックで防止されること。
6. **作品複製テスト（`NovelDuplicationService`）**
   - `consultation-session.json` を持つ作品を複製した際、対話履歴・構想・確定（ロック）状態・未処理提案が独立複製されること。
   - `SessionId`・カードIDが新規発行され、`LinkedStoryBibleId` / `LinkedChapterId` / `LinkedEpisodeId` が複製先IDに正しくリマップされること。
   - 複製先の相談セッション編集や削除がコピー元に一切影響しないこと。
7. **多言語・回帰テスト**
   - 既存の `LocalizationTests` により、新規追加した全UIキーおよび全プロンプトキーの10言語完全一致・プレースホルダー一致を検証。
   - 既存テスト全件（`AINovelGarden.Tests`・`AINovelGarden.Update.Tests`）のパスを確認。

---

## 8. 確定した設計方針（決定事項一覧）

レビューにより確定した設計方針は以下のとおりです。

| 項目 | 決定内容 |
|---|---|
| **タブ配置** | 上部ナビゲーションの先頭に `0. 💬 相談モード` を配置。既存 `1. 執筆・相談` 右ペインの簡易「AIと相談」は話単位の補助チャットとして維持する。 |
| **構想更新** | 対話時のリアルタイム提案（承認待ちキュー）と、明示的な手動「対話から構想を抽出」ボタンを併用する。AIによる自動上書きは行わない。 |
| **ロック粒度** | 項目単位（基本情報・世界観・結末など）＋カード単位（登場人物・人物関係・固有設定・伏線・章/話案）の両方で確定（🔒）を切り替え可能とする。 |
| **セッション数** | 1作品につき1セッション（`consultation-session.json`）。必要時は「構想を維持したまま対話履歴のみリセット」を提供する。 |
| **引き渡し先** | 設定資料（`StoryBible`）への反映に加え、章・話構成は「バッチ執筆の下書き（`batch-draft.json`）」と「作品ツリーへの直接登録」の両方に対応する。 |
| **作品複製** | `NovelDuplicationService` での作品丸ごと複製時、相談セッション（`consultation-session.json` / `consultation-concept.md`）もID再採番・参照リマップのうえ独立複製する。 |
