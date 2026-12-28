# AINovelGarden 0.1.10「複数作品対応バッチ執筆（バッチ準備／バッチ実行）」設計書

- **対象バージョン**: `0.1.10`（ベース: `0.1.9` / `develop` ブランチ）
- **ステータス**: 実装完了・単体テスト全件合格（実機確認待ち）
- **レイアウト方針**: **案 B（左側作品ツリー維持 ＋ バッチ実行画面内にバッチキュー一覧を配置）**

---

## 1. 目的と基本方針

0.1.5 で実装した「1 作品単位の夜間バッチ執筆」を拡張し、**複数作品をキューへ登録して一晩で順番に自動執筆・校正・挿絵提案・ComfyUI 依頼まで実行できる構成** にする。

### 基本原則

1. **「バッチ準備」と「バッチ実行」の 2 サブモード分離（案 B）**
   - 上部ナビゲーションの **「🌙 バッチ執筆」** タブ内に、相談モードと同様のサブタブ **`[ 📝 バッチ準備 ]`** と **`[ ▶ バッチ実行 (N件) ]`** を設ける。
   - **左側ツリー（作品・章・話）の役割は一切変更しない**（ナビゲーション専用を維持）。バッチ実行中も対象外の他作品を左ツリーから選んで通常編集・別ウィンドウ表示できる。
   - バッチキューは「バッチ実行」サブタブの画面内に横幅のある一覧表として配置し、順序・作品名・対象話数・完了数・状態・操作を見やすく管理する。
2. **「構成を確定」と「バッチ登録」の明確な分離**
   - 「構成を確定」は作品ツリーへ実際に章・話を反映する操作として従来どおり維持する。
   - 「📥 バッチ登録」は **未確定行を自動確定しない**。対象（チェック ON）に未確定行が残っている場合は「未確定の構成があります。構成を確定してからバッチ登録してください。」と案内して止める。
3. **既存データ・既存機能の再利用と安全性**
   - キュー（`data/config/batch-queue.json`）には **作品 ID・対象話 ID・順序・状態・実行条件** のみを保存し、小説本文や設定資料の複製は持たせない。
   - 既存本文がある話の上書き禁止、先取り防止境界、コンテキスト上限検査、推敲モードの **ロック済み段落の完全保護**、複数ウィンドウでの対象作品ロックを厳守する。
   - 汎用ジョブ管理エンジンは作らず、既存の `BatchWritingRunner`・`ComfyUiIllustrationService`・`ParagraphLockDocument` を順次呼び出すシンプルで堅牢なオーケストレータ（`MultiNovelBatchOrchestrator`）として実装する。

---

## 2. 画面構成と操作フロー

### 2.1 サブタブ切替（「🌙 バッチ執筆」上部バー）

`BatchWritingView` 最上部に 2 つのサブモード切替タブを配置する（相談モードの `[ 💬 構想・設定相談 ] [ 🌱 プロット育成 ]` と統一デザイン）：

- **`📝 バッチ準備`**（作品単位）：左ツリーで選んだ作品の構成案作成・あらすじ編集・構成確定・**バッチ登録** を行う。
- **`▶ バッチ実行`**（複数作品キュー・件数バッジ付き例：`▶ バッチ実行 (3)`）：登録済みキューの並べ替え・除外・実行条件設定・事前検査・実行／一時停止／再開／中止・進捗＆結果確認を行う。

---

### 2.2 「📝 バッチ準備」サブタブ

現在の `BatchWritingView` の上部（全体構想・章配置・AI構成提案・未執筆読込・行追加・構成確定）および中央（各話のあらすじ一覧・ドラッグ並べ替え・再提案・開く）をほぼそのまま維持する。

- **変更点（下部バーの整理）**：
  - 実行オプション（冗長チェック・矛盾チェック・挿絵等）と「バッチ執筆を開始／一時停止／再開／中止」は **「▶ バッチ実行」サブタブへ移設** する。
  - 下部バーには **「📥 バッチ登録」**（既にキューへ登録済みの作品なら **「🔄 バッチ登録を更新」** ＋ **「▶ バッチ実行画面へ」** ボタン）と、対象作品・確定済み対象話数のサマリーのみをすっきり配置する。
- **「📥 バッチ登録」押下時の挙動**：
  1. チェック ON（`IsIncluded == true`）の行が 0 件 → 対象話を選択するよう案内。
  2. チェック ON の行に未確定（`IsCommitted == false`）が 1 件でも含まれる → **自動確定はせず**「未確定の構成があります。構成を確定してからバッチ登録してください。」と案内。
  3. すべて確定済み → 対象作品 ID と確定済み対象話 ID 一覧（`NovelStructureOrder` 順）をキュー（`batch-queue.json`）へ登録（同一作品が既にキューにある場合は **既存キュー項目の対象話一覧・状態を更新** し、重複登録しない）。
  4. 登録完了をステータスバーへ通知（任意でそのまま別作品を左ツリーから選んで続けて準備・登録できる）。

---

### 2.3 「▶ バッチ実行」サブタブ

画面内を縦 3 ブロック（上部・中部・最下部）で構成する。

#### (1) 上部：バッチキュー一覧（横幅のある一覧＋結果展開）

| 列 | 内容 |
| --- | --- |
| ドラッグハンドル (`⠿`) + 順序 | `1`, `2`, `3`…（**ドラッグ＆ドロップで実行順序を変更可能**。実行中アイテムより後の待機アイテム同士、および停止中は全アイテムを並べ替え可能） |
| 作品名 | 作品タイトル（削除済み・見つからない場合は警告表示） |
| 対象話数 | 登録済みの確定対象話数（例：`8話`） |
| 完了 | `完了 / 対象`（例：`3 / 8`）＋実行中は現在の話と工程（例：`第4話 本文生成中`） |
| 状態 | バッジ表示（`待機中` / `実行中` / `一時停止` / `完了` / `完了（警告あり）` / `失敗` / `中止`） |
| 操作 | 「準備を開く」（その作品を左ツリーで選択しバッチ準備へ移動）・「除外 (`×`)」 |

- **キーボード・右クリック操作**：
  - **`Delete` キー** または **右クリックコンテキストメニュー（「キューから除外」「上へ移動」「下へ移動」「バッチ準備で開く」「状態を再実行可能にリセット」）** に対応。
  - キューから除外しても **作品データ・確定済みの章／話・`batch-draft.json` は一切削除しない**。再度「バッチ準備」からその作品を選んで「バッチ登録」すればいつでも戻せる。
  - 実行中（`Running`）の当該作品行のみ除外・並べ替えをロックする。
- **選択中キュー作品の詳細プレビュー（一覧下部の折りたたみ／連動パネル）**：
  - キュー上の作品をクリックすると、その作品の各対象話の進捗・エラー理由・警告件数と、既存の **「開く」「冗長確認」「矛盾確認」「挿絵確認」** ボタンを一覧表示し、翌朝にそのまま各話を開けるようにする。

#### (2) 中部：実行条件・追加処理設定（全作品共通・自動保存）

| グループ | チェックボックス／設定 | 初期値 | 備考 |
| --- | --- | --- | --- |
| **冗長性・文章校正** | ☑ **冗長性・文章校正チェックを実施する** | ON | 従来どおり直前数話との比較＋文章校正を実施し `LastRedundancyCheck` を保存 |
| | ☐ **修正候補を自動適用する** | **OFF** | チェック ON 時、検出候補を自動適用（**推敲モードでロック済みの段落に重なる候補は必ずスキップして完全保護**）。上位チェック OFF 時は無効化 |
| **設定資料整合** | ☑ **設定資料との矛盾チェックを実施する** | ON | 従来どおり `LastConsistencyCheck` を保存 |
| **挿絵・ComfyUI 連携** | ☑ **挿絵を提案する** | ON | 未承認の挿絵枠を提案（以下 3 項目は本チェック ON 時のみ有効） |
| | ☑ **ComfyUI 向けプロンプトを作成・補完する** | ON | 提案時の 1 回呼び出しで英語 `ComfyUiPrompt` を同時生成（既存枠の未設定分がある場合は補完も実施） |
| | ☐ **挿絵案を自動承認する** | OFF（※） | 提案した枠を `Approved` にし、本文へマーカーを挿入（※下の ComfyUI 投入を ON にする場合は必須のため連動案内） |
| | ☐ **ComfyUI への生成依頼を投入する** ＋ 依頼回数 (`1`〜`20`) | OFF（※） | 各話の追加処理の最終工程として `ComfyUI-WorkflowDispatcher` へキュー投入（今回生成・承認した枠だけでなく、**以前承認済みの未生成枠も対象**。スロット単位で投入済み状態を永続化し再開時の二重投入を防止） |

> [!NOTE]
> ご提示の 4 項目（挿絵提案・ComfyUI プロンプト・自動承認・ComfyUI 投入）はすべてチェックボックスで自由に ON/OFF でき、変更内容は `batch-queue.json` へ記憶・復元されます。ComfyUI の `WorkflowDispatcher` 保存先が未設定の状態で「ComfyUI への生成依頼を投入する」を ON にした場合は事前検査で明示的に警告します（自動承認・ComfyUI 投入の初期値は安全側として OFF、または一度チェックすれば次回起動時も記憶されます）。

#### (3) 最下部：実行制御バー・全体進捗・エラー／警告ログ

- ボタン：**`🔍 事前検査`** / **`▶ バッチ実行`** / **`⏸ 一時停止`** / **`▶ 再開`** / **`⏹ 中止`** / **`🧹 完了済みをクリア`**
- 情報行：接続先 Ollama URL・使用モデル・執筆言語・キュー合計（例：`待機 3 作品 / 合計 26 話`）・ComfyUI 投入予定件数
- 2 段進捗表示（または統合プログレスバー＋テキスト）：
  - **全体進捗**：`作品 2 / 4 · 合計 11 / 31 話`
  - **現在の詳細**：対象作品名・話タイトル・現在の工程（本文生成 / 引き継ぎ抽出 / 冗長チェック / 自動修正適用 / 矛盾チェック / 挿絵提案 / ComfyUI 投入）

---

## 3. 実行フローと技術設計

### 3.1 全体実行フロー（1 話完結の直列処理）

```mermaid
flowchart TD
    Start["▶ バッチ実行 開始"] --> Pre["事前検査<br/>(Ollama接続・モデル・各作品の確定話・ComfyUI保存先)"]
    Pre -->|致命的NG| StopPre["開始せず問題一覧を表示"]
    Pre -->|OK| Loop{"待機中の次作品あり?"}

    Loop -->|あり| Lock["対象作品をロック<br/>(編集・別ウィンドウ・自動更新を保護)"]
    Lock --> RunNovel["既存 BatchWritingRunner で1話ずつ直列処理<br/>1. 本文生成 → 保存<br/>2. 引き継ぎ抽出 → 保存<br/>3. 冗長チェック (+ 任意でロック段落保護付き自動適用)<br/>4. 矛盾チェック<br/>5. 挿絵提案 (+ 任意でComfyUIプロンプト作成/補完・自動承認)<br/>6. ComfyUI制御ファイル投入 (1枠ごとに投入状態保存)"]
    RunNovel --> CheckErr{"エラー種別判定"}
    CheckErr -->|成功 / 警告あり| SaveOk["作品完了を保存・ロック解除"] --> Loop
    CheckErr -->|作品固有エラー<br/>生成失敗 / JSON解析失敗等| SaveFail["当該作品を Failed 記録・ロック解除<br/>(完了済み話の全工程結果は保持)"] --> Loop
    CheckErr -->|全体停止エラー<br/>接続不能 / 利用枠超過 / ディスク不足| AbortAll["バッチ全体を停止<br/>(失敗理由・再開位置を保存)"]

    Loop -->|全作品完了| Done["バッチ完了"]
```

バッチが途中で中断・中止されても、**処理が完了した話については本文生成から ComfyUI 制御ファイル投入まで全工程が完了している状態** を保証する。GPU 資源の競合回避（ComfyUI の起動・実行タイミング）はユーザー側で運用管理する前提とし、AINovelGarden 側での最終フェーズ分離は行わない。

### 3.2 冗長性・文章校正の「修正候補を自動適用する」安全性設計

推敲モードのロック済み段落を絶対に壊さないため、`RedundancyAutoApplyService`（純粋ロジック・単体テスト可能）を設ける：

1. 対象話の `EpisodeRevisionState`（`revision-state.json`）を読み込み、`ParagraphLockDocument.LoadAndSync(episode.BodyText, revState)` で **ロック済み段落の行インデックス集合** を確定する。
   - ※新規バッチ執筆直後の話はロック 0 件のため全候補が適用対象になり、既存本文やインポート済み原稿でロック段落がある場合は **ロック段落に 1 文字でも重なる候補を機械的に除外** する。
2. 候補の `BeforeText` を本文中で検索し、以下を安全にスキップする：
   - 本文に一致しない、または 2 箇所以上に曖昧一致する候補
   - マッチ範囲が **ロック済み段落** と重なる候補
   - 他の採用済み候補と文字範囲が重複する候補
   - `{{ILLUSTRATION:...}}` マーカーを改変・消失させる候補
3. 残った安全な候補を **後ろの文字位置から順に置換適用** し、本文を保存する。
4. `episode.LastRedundancyCheck` には適用済み（`Accepted`）・ロック保護スキップ等の状態を記録し、翌朝に確認できるようにする。
5. 自動適用後に `episode.BodyText` が変化した場合、続く矛盾チェック・挿絵提案は **自動適用後の最新本文** を入力とする。

### 3.3 挿絵案の自動承認とマーカー挿入の整合

- **自動承認が OFF の場合**：従来どおり未承認（`Proposed`）・`IsMarkerInserted = false`（`PendingInsertAfterLine` 保持）で保存し、手動の冗長チェック用本文オフセットを一切動かさない。
- **自動承認が ON の場合**：
  - 提案されたスロットを `Status = Approved`、`ApprovedAt = DateTimeOffset.Now` とし、`NovelExportService.InsertMarkerInBody` で本文へ `{{ILLUSTRATION:id}}` を挿入して `IsMarkerInserted = true` とする。
  - ※「冗長チェック ON ＋ 自動適用 OFF ＋ 挿絵自動承認 ON」の組み合わせでは、マーカー挿入後の本文で `LastRedundancyCheck.CheckedBodySnapshot` を同期（またはマーカー行を跨がない未適用候補のみ保持）することで、翌朝の個別承認が不要にブロックされないよう配慮する。

### 3.4 各話の最終工程としての ComfyUI 投入と二重投入防止

`BatchStage.DispatchingComfyUi` を各話の追加処理の最終工程（`ProposingIllustrations` の直後）として実行する。

1. **投入対象スロット（今回生成分＋既存の承認済み未生成分）**：
   - 今回バッチで新規提案・自動承認された枠に限定せず、**その話に属するすべての「承認済み・未生成・未投入」枠**（以前から承認済みだった未生成枠を含む）を対象とする。
   - 具体的には以下の条件をすべて満たすスロットを対象とする：
     - `slot.Status == IllustrationStatus.Approved`（すでに `Queued` または `Generated` の枠は対象外）
     - `!slot.HasImage`（すでに採用済み画像がある枠は対象外）
     - 今回のバッチ進捗 `epProg.ComfyUiDispatchedSlotIds` に未登録であること
   - なお、「ComfyUI 向けプロンプトを作成・補完する」が ON の場合は、上記対象枠のうち `ComfyUiPrompt` が空の既存承認済み枠についても、`GenerateComfyUiPromptAsync` で補完してから投入する（プロンプトが空のままの枠は安全にスキップ＋警告記録）。
2. **異常終了・再開時の二重投入防止（工程単位＋スロット単位の二層管理）**：
   - 本文執筆完了（`BodySaved` / `HandoverSaved`）とは完全に独立して、`BatchEpisodeProgress` に以下の投入状態を保持する：
     - `ComfyUiDispatchDone` (`bool`)
     - `ComfyUiDispatchFailed` (`bool`)
     - `ComfyUiDispatchError` (`string?`)
     - `ComfyUiDispatchedSlotIds` (`List<string>`：投入完了済みのスロット ID 一覧)
     - `ComfyUiDispatchedCount` (`int`：投入済み指示 JSON 件数)
   - **1 スロット投入するごとに即座に永続化**する：
     1. `ComfyUiIllustrationService.DispatchSlot(...)` で `WorkflowDispatcher/data/` へ指示 JSON を投入（依頼回数・`apply_lora` 省略・`direct_output: true`・タイトルベース `filename`）。
     2. 成功直後に `slot.Status = IllustrationStatus.Queued`・`slot.ComfyUiDispatchedFilename` を保存（`SaveEpisode`）し、同時に `epProg.ComfyUiDispatchedSlotIds.Add(slot.Id)` を `batch-state.json` へ原子的保存する。
   - **クラッシュ・途中中断からの再開時**：
     - `epProg.ComfyUiDispatchDone == true` の話は工程ごとスキップする。
     - 3 枠中 1 枠目の投入直後に異常終了した場合は、`epProg.ComfyUiDispatchDone == false` のまま再開され、1 枠目は `ComfyUiDispatchedSlotIds` および `slot.Status == Queued` により除外され、**未投入の 2・3 枠目だけが投入される（二重投入されない）**。
     - 対象全スロットの処理が正常終了した時点で `epProg.ComfyUiDispatchDone = true` を保存する。

### 3.5 エラー種別の分類と動作（ご指定表どおり）

`BatchErrorClassifier` として明確に分類する：

| 分類 | 具体的な例外・条件 | 動作 |
| --- | --- | --- |
| **全体停止（Global Halt）** | ・LLM サーバー（Ollama）への接続不能・連続接続断（`HttpRequestException` / `SocketException` / タイムアウト連続）<br/>・API 利用枠超過 / レート制限（HTTP 429 / quota 超過メッセージ）<br/>・ディスク容量不足 / 書き込み権限エラー（`IOException` の `ERROR_DISK_FULL` / `UnauthorizedAccessException` / 保存失敗） | **バッチ全体を即停止**し、失敗理由・発生作品・発生話を記録。既に保存済みの話・作品はすべて保持する。 |
| **作品スキップ（Skip to Next Novel）** | ・特定作品の生成失敗（本文空・途中切れ・コンテキスト上限超過など作品固有の条件）<br/>・特定作品の JSON 解析失敗（リトライ上限超過）<br/>・特定作品のデータ不整合・ファイル欠落 | 当該作品を `Failed`（失敗理由を保持）としてマークしロックを解除したうえで、**自動的に次の待機作品へ進む**。 |

---

## 4. データ構造と永続化

### 4.1 永続化ファイル：`data/config/batch-queue.json`

アプリ共通のバッチキュー状態を保存する（作品フォルダ内の既存 `batch-draft.json` / `batch-state.json` は従来どおり維持し互換性を保つ）。

```json
{
  "schemaVersion": 1,
  "options": {
    "runRedundancyCheck": true,
    "autoApplyRedundancySuggestions": false,
    "runConsistencyCheck": true,
    "runIllustrationProposal": true,
    "generateComfyUiPrompt": true,
    "autoApproveIllustrations": false,
    "dispatchToComfyUi": false,
    "comfyUiDispatchCount": 1,
    "maxRetriesPerStep": 2
  },
  "items": [
    {
      "queueItemId": "bq-a1b2c3d4",
      "novelId": "novel-xxxx",
      "novelTitleSnapshot": "新しい小説 10",
      "episodeIds": ["ep-001", "ep-002", "..."],
      "orderIndex": 0,
      "status": "Completed",
      "completedEpisodeCount": 8,
      "totalEpisodeCount": 8,
      "warningCount": 0,
      "errorMessage": null,
      "comfyUiDispatchedCount": 0,
      "enqueuedAt": "2026-12-28T22:00:00+09:00",
      "completedAt": "2026-12-28T23:15:00+09:00"
    }
  ],
  "runStatus": "Idle",
  "activeQueueItemId": null,
  "lastGlobalError": null,
  "updatedAt": "2026-12-28T23:15:00+09:00"
}
```

### 4.2 再起動時の復元ルール

- アプリ起動時・バッチタブ初回表示時に `data/config/batch-queue.json` を読み込む。
- キューの順序・登録済み作品・実行条件・各作品の進捗はすべて復元する。
- **アプリ再起動時の自動実行は絶対に行わない**。もし前回が異常終了で `Running` のまま残っていた場合は `Paused`（再開可能）へ安全に正規化する。
- キュー登録済みの作品がその後削除されていた場合は、クラッシュさせず「作品が見つかりません」表示とし、除外またはスキップ可能にする。

### 4.3 `BatchExecutionOptions` の拡張（既存データ完全互換）

既存の `BatchExecutionOptions` に以下を追加（すべて既定値付きで 0.1.5〜0.1.9 の `batch-draft.json` / `batch-state.json` をそのまま読み込める）：

- `AutoApplyRedundancySuggestions` (`bool = false`)
- `GenerateComfyUiPrompt` (`bool = true`)
- `AutoApproveIllustrations` (`bool = false`)
- `DispatchToComfyUi` (`bool = false`)
- `ComfyUiDispatchCount` (`int = 1`, `1..20`)

---

## 5. 複数ウィンドウ・ロック・既存機能との整合

- **実行中ロック**：
  - バッチ実行中は **現在処理中の 1 作品** を `WindowWorkspaceCoordinator` 経由でロックする（既存の `IsNovelLockedByBatch` 機構をそのまま活用）。
  - さらに、別ウィンドウで開かれている作品がキューの順番に来た場合、未保存編集との競合を防ぐため、事前検査および作品切替時に「別ウィンドウで開いている作品は閉じないと実行不可（または安全にスキップ／警告）」として整合を守る。
- **自動アップデート・言語切替**：
  - 複数作品キュー実行中（`IsAnyBatchRunning == true`）は、従来どおり自動アップデート再起動・UI 言語切替を禁止する。
- **既存プロット育成／相談モードからの引き渡し**：
  - 相談モード・プロット育成から「バッチ執筆の下書きへ引き渡す」を押した際は、従来どおり対象作品の `バッチ準備` サブタブを開くため、既存フローを一切壊さない。

---

## 6. 変更・新規追加ファイルの見通し

| ファイル | 役割 |
| --- | --- |
| `Models/BatchWritingModels.cs` | `BatchExecutionOptions` 拡張、`BatchQueueItem`・`BatchQueueState`・`BatchQueueItemStatus` 追加 |
| `Services/PortablePathService.cs` / `WorkspaceRepository.cs` | `data/config/batch-queue.json` の原子的読み書き（`LoadBatchQueue` / `SaveBatchQueue`） |
| `Services/RedundancyAutoApplyService.cs`（新規） | 推敲モードロック段落完全保護付きの冗長・校正候補自動適用サービス |
| `Services/BatchErrorClassifier.cs`（新規） | 全体停止エラー（接続不能・利用枠超過・ディスク不足） vs 作品スキップエラーの判定 |
| `Services/BatchWritingRunner.cs` | `AutoApplyRedundancySuggestions`・`GenerateComfyUiPrompt`・`AutoApproveIllustrations`・各話最終工程の `DispatchingComfyUi`（既存承認済み未生成枠の包含＋スロット単位の二重投入防止保存）対応、エラー分類連携 |
| `Services/MultiNovelBatchOrchestrator.cs`（新規） | キュー管理・全作品直列実行・一時停止／再開／中止・エラー分岐（作品スキップ vs 全体停止） |
| `ViewModels/MainViewModel.Batch.cs` / `MainViewModel.BatchQueue.cs`（新規） | サブタブ切替（準備／実行）、バッチ登録（未確定チェック）、キュー並べ替え・除外・復元・事前検査・実行制御 |
| `Views/BatchWritingView.xaml(.cs)` | 上部サブタブ `[ 📝 バッチ準備 ] [ ▶ バッチ実行 ]`、準備画面の「📥 バッチ登録」、実行画面のキュー一覧（ドラッグ並べ替え・`Delete`・右クリックメニュー）・オプション・進捗 UI |
| `Localization/ui/*.json`（全 10 言語） | 新規 UI・警告・エラー・ステータス文言を全 10 言語へ追加 |
| `AINovelGarden.csproj` 等 | バージョン番号 `0.1.10` 更新（実装時） |
| `README.md` & `spec/multi_novel_batch_spec_0.1.10.md` | 0.1.10 仕様・操作手順を反映 |

---

## 7. テスト方針

1. **キュー永続化・操作テスト**：登録・同一作品の再登録（上書き更新・重複なし）・未確定行を含む場合の登録拒否・ドラッグ順序変更・除外（元作品／下書き非削除）・再起動復元（自動実行しない・異常終了 `Running` → `Paused` 正規化）。
2. **エラー分類＆継続／停止テスト**：作品固有エラー（生成失敗・JSON 解析失敗）で次作品へ進むこと、全体停止エラー（接続不能・利用枠超過・ディスク容量不足）で即停止し完了済み作品を保持すること。
3. **冗長チェック自動適用＆ロック段落保護テスト**：未ロック段落のみ自動修正され、推敲モードでロックされた段落に重なる候補は 100% スキップされること、`{{ILLUSTRATION:...}}` マーカーを壊さないこと。
4. **各話最終工程 ComfyUI 投入＆二重投入防止テスト**：各話の最終工程として新規承認枠＋既存の承認済み未生成枠の双方が `WorkflowDispatcher/data/` へ投入されること（依頼回数・`apply_lora` 省略・`direct_output: true`）、さらに 1 枠目投入後に中断・異常終了して再開した場合に 1 枠目が二重投入されず未投入の残り枠のみが投入されること。
5. **UI スモーク・10 言語整合・全回帰テスト**：`BatchWritingView`（準備／実行サブタブ切替）の STA スモークテスト、全 10 言語キー一致・プレースホルダー検証、既存全テスト（`--blame-hang-timeout 60s`）＋ポータブルビルド＆`--probe` 確認。

---

上記設計書をご確認いただき、修正・追加のご要望があればお知らせください。ご承認をいただき次第、`spec/` へ格納のうえ `0.1.10` の実装に着手します。
