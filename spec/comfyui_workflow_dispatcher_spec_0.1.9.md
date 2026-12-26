# AINovelGarden 0.1.9「ComfyUI（WorkflowDispatcher）挿絵生成連携」設計書（案）

- **対象バージョン**: `0.1.9`（ベース: `0.1.8` / `develop` ブランチ）
- **ステータス**: 実装完了・単体テスト全件合格（実機確認待ち）
- **連携対象**: `ComfyUI-WorkflowDispatcher`（基本設計書 Rev.3 第5章・`instruction_queue.py` 準拠）

---

## 1. 目的と基本方針

ComfyUI 上で稼働する自作カスタムノード **Workflow Dispatcher**（＋直下保存・ファイル名指定対応 Image Saver）とファイルキュー経由で疎結合に連携し、AINovelGarden の挿絵管理画面から ComfyUI による挿絵生成を依頼・選別できるようにする。

### 基本原則

1. **画像生成エンジンは排他切替にしない**
   - 環境設定では各エンジン（Nano Banana / ComfyUI）の接続・連携設定のみを管理する。
   - 挿絵管理画面では、生成のたびに **「Nano Banana で生成」「ComfyUI で生成」「ローカル画像に差し替え」「画像フォルダから選ぶ」** を自由に使い分けられる。
2. **疎結合・非同期キュー投入（Fire-and-Forget ＋ 結果検出）**
   - AINovelGarden から ComfyUI の API 実行・起動確認・ワークフロー制御・完了待機は行わない。
   - 指示 JSON を `WorkflowDispatcher` の `data/` フォルダへ規定プロトコルで投入した時点で依頼完了とし、UI をブロックしない。
3. **責務分界の徹底**
   - 品質タグ（`masterpiece, best quality...` 等）、Checkpoint、LoRA、Seed、Steps、解像度、バッチ生成枚数などの画作り条件は **ComfyUI 側ワークフローの責務** とする。
   - JSON の `apply_lora` は **出力しない（省略）** ことで ComfyUI ノード UI の既定値に委ねる。
   - JSON の `direct_output` は常に **`true`** とし、対象話の `images/` フォルダ直下へ保存させる。
4. **既存資産・既存機能の完全保護と将来の再利用性**
   - 既存の Nano Banana 生成・承認フロー・生成履歴・挿入位置ドラッグ変更・4 形式エクスポート・作品複製・10 言語対応を維持する。
   - 生成済み画像は上書き・自動削除せず、話の `images/` フォルダへ蓄積し、履歴や画像フォルダ選択からいつでも選び直せる。
   - キュー発行・パス解決・結果スキャンは UI 非依存のサービス層として設計し、**次期バージョンでの作品全体一括投入・夜間バッチ執筆からの自動投入でそのまま再利用可能** とする。

---

## 2. 全体アーキテクチャと責務分界

```mermaid
flowchart LR
    subgraph AG["AINovelGarden (PC1)"]
        UI["挿絵管理画面<br/>(IllustrationsView)"]
        LLM["文章AI (Antigravity / Ollama / Gemini)<br/>ComfyUI用英語プロンプト生成"]
        SVC["ComfyUiDispatcherService<br/>(UI非依存・将来バッチ再利用)"]
        SCAN["EpisodeImageSyncService<br/>(images/ 検出・履歴登録)"]
        IMG["episodes/&lt;話&gt;/images/<br/>凍りつく視線_0001.jpg ..."]
    end

    subgraph CF["ComfyUI 環境 (PC1 ローカル または PC2 LAN)"]
        Q["WorkflowDispatcher/data/<br/>queue.lock / queue.seq / *.json"]
        WD["Workflow Dispatcher ノード"]
        WF["既存ワークフロー<br/>(品質タグ / LoRA / Sampler / Batch)"]
        SV["GM / Pillow Image Saver<br/>(直下保存・タイトル連番)"]
    end

    UI -->|"ComfyUI用プロンプト未作成時"| LLM
    UI -->|"単体 / 話内承認済み一括依頼"| SVC
    SVC -->|"FileStream.Lock(0,1) + 原子リネーム"| Q
    Q -.->|"FIFO 消費・削除"| WD
    WD --> WF --> SV
    SV -->|"output_folder (ローカル or LANパス置換)"| IMG
    IMG -->|"画面切替時・手動更新・フォルダ選択"| SCAN
    SCAN --> UI
```

---

## 3. 画面構成と操作フロー

### 3.1 環境設定（「⚙ 設定」→「挿絵・認証」タブ）

既存の「Nano Banana 設定」カードの下に、独立した **「ComfyUI（WorkflowDispatcher）連携設定」** カードを追加する（Nano Banana の設定とは排他にならない）。

| 設定項目 | 説明 | 既定値 |
| --- | --- | --- |
| **WorkflowDispatcher 指示ファイル保存先** | `ComfyUI-WorkflowDispatcher` の `data` フォルダパス（ローカル絶対パス、または `\\COMFY-PC\DispatcherData` 等の UNC パス）＋「参照...」ボタン | 空欄 |
| **ComfyUI から見た AINovelGarden データフォルダ（任意）** | LAN 別 PC で ComfyUI を動かす場合、ComfyUI 側から見た本アプリの `data` フォルダパス（例：`\\NOVEL-PC\NovelData` や Linux マウント `/mnt/noveldata`）。空欄時はローカルの `data/` パスをそのまま使用 | 空欄 |
| **既定の依頼回数** | 1 回の「ComfyUI で生成」操作でキューに投入する指示 JSON の件数（`1`〜`20`）。※実際の生成枚数は ComfyUI 側ワークフローのバッチ設定等に依存する旨を注記 | `1` |
| **接続・パス確認ボタン** | 指示ファイル保存先の存在・書き込み権限・リパースポイント検査および `output_folder` 変換プレビューを表示する診断ボタン | — |

> [!NOTE]
> 既存の「Nano Banana 画像生成」ラジオボタン（Antigravity CLI / Gemini API / オフラインプレースホルダ）は、**「Nano Banana で生成」ボタンを押したときの動作方式** としてそのまま維持し、ラベルも「Nano Banana の実行方式」であることが明確に分かる表現へ整えます。

### 3.2 挿絵管理画面（`IllustrationsView`）

#### (A) 作画指示プロンプト領域（タブ切替）
ご提示のモックアップに合わせ、`作画指示プロンプト` 欄の上部に **`[ Nano Banana ]` `[ ComfyUI ]`** のピル切替タブを配置する。

- **`Nano Banana` タブ**：従来どおり `Slot.Prompt`（日本語などの作画指示）を表示・編集。
- **`ComfyUI` タブ**：
  - `Slot.ComfyUiPrompt`（英語の ComfyUI 向けプロンプト）を表示・編集。
  - タブ右上に **「✨ AIで作成（変換）」** ボタンを配置（`ComfyUiPrompt` が未作成・空のときだけでなく、既存指示の更新後に再変換したいときにも使用可能）。
  - 実行時は現在設定中の文章 AI エンジン（Antigravity CLI / Ollama / Gemini API）へ、既存の `Slot.Prompt`・タイトル・情景狙い・登場人物（有効カードのみ）の容姿／衣装・世界観・画風ヒントを渡し、**英語の ComfyUI 向けプロンプト（品質タグ接頭辞なし・文字／透かし禁止）** を構造化 JSON で生成して `Slot.ComfyUiPrompt` に反映する。

#### (B) 承認＆生成アクション領域（2×2 ボタングリッド）
モックアップの構成に沿って、承認ステータス／承認切替トグルの下に 2×2 のアクションボタンと ComfyUI 依頼回数（簡易指定・初期値は設定の既定値）を配置する。

| 上段左 | 上段右 |
| --- | --- |
| **Nano Banana で生成**（Primary・承認済み時有効） | **ComfyUI で生成**（Primary・承認済み時有効）＋ 依頼回数スピン/選択（既定 `1`） |
| **ローカル画像に差し替え**（Secondary） | **画像フォルダから選ぶ**（Secondary） |

- **承認条件の緩和と明確化**：
  - 「✅ 作画指示を承認する」は、`Prompt`（Nano Banana 用）または `ComfyUiPrompt`（ComfyUI 用）の **どちらか一方でも入力されていれば承認可能** とする。
  - 「ComfyUI で生成」を押したとき：
    1. `WorkflowDispatcher 指示ファイル保存先` が未設定なら、設定タブの「挿絵・認証」で設定するよう分かりやすく案内する。
    2. `ComfyUiPrompt` が空の場合、既存の `Prompt` 等があれば **「ComfyUI 用プロンプトが未入力です。現在の作画指示から AI で生成してから依頼しますか？」** と確認ダイアログを出し、承認すれば自動生成→そのまま投入できる（`Prompt` も空の場合は入力を促す）。
    3. 規定の排他プロトコルで指定回数分の JSON を投入し、スロット状態を `Queued`（依頼済み・待機中、すでに画像選択済みの場合は選択画像を保持したまま依頼済み表示または履歴待ち通知）へ更新して即座に操作へ戻す。

#### (C) 上部ツールバー「承認済みを一括生成」のエンジン選択
- 既存の「承認済みを一括生成」ボタン押下時（またはドロップダウン／選択ダイアログ）で、**「Nano Banana で一括生成」** か **「ComfyUI へ一括依頼」** かを選択できるようにする。
- **ComfyUI 一括依頼ダイアログ（軽量）**：
  - 対象となる承認済みスロット一覧、各スロットの `ComfyUiPrompt` 入力有無、依頼回数（既定は設定値）を表示。
  - `ComfyUiPrompt` が未作成のスロットがある場合、**「未作成の ComfyUI プロンプトを AI で自動生成してから依頼する」** か **「未作成スロットはスキップする」** かを選べるようにする。
  - 投入は全対象スロットの指示 JSON を順次キュー投入して即完了する（待機でブロックしない）。

#### (D) 「画像フォルダから選ぶ」ダイアログ（`EpisodeImagePickerWindow`）
- その話の `images/` フォルダ内に保存されている全画像ファイル（`.jpg`, `.jpeg`, `.png`, `.webp`）をサムネイル付きカード一覧で表示する。
- **操作性の工夫**：
  - 選択中スロットのタイトル／依頼ファイル名（例：`凍りつく視線`）に前方一致する画像を **先頭に優先表示（推奨マーク付き）** しつつ、フォルダ内の他画像もすべて選べる。
  - 右側に拡大プレビュー・ファイル名・更新日時・解像度を表示。
  - **「🔄 再読み込み」** と **「📂 フォルダをエクスプローラーで開く」** ボタンを備え、ComfyUI が生成し終わった直後でもすぐ確認・選択できる。
  - 選択して「この画像を採用」を押すと、ファイルを重複コピーせず **そのまま `images/<既存ファイル名>` を相対パス参照** として `Slot.SelectedImageRelativePath` に設定し、未登録であれば `Slot.Versions` へ追加する（既存画像は一切削除しない）。

#### (E) 作品・章ツリー右クリックからの「挿絵を一括提案…」（`BulkIllustrationProposalWindow`）
- 左側ツリーの **作品ノード** および **章ノード** の右クリックメニューに **「🎨 挿絵を一括提案…」**（1 項目）を追加する。
- 実行前に確認ダイアログを開き、対象作品／章・新規提案対象話数・スキップ話数（既に挿絵あり／未執筆）・**「ComfyUI向けプロンプトも作成・補完する」** チェックボックス（ON 時は既存スロットの未設定 ComfyUI プロンプト補完件数も表示）を明示する。
- 「実行」押下後は **同一ダイアログ内でプログレスバー・逐次ログ・途中中止ボタン** を表示し、1 話／1 枠ごとに即時保存する（再実行しても冪等）。

---

## 4. WorkflowDispatcher 連携・プロトコル詳細設計

### 4.1 指示 JSON フォーマット

`ComfyUI-WorkflowDispatcher` 基本設計書 第5.3節・ご指定の 5 項目に完全準拠する。

```json
{
  "prompt": "1girl, school uniform, school entrance, backpack, surprised expression, trembling hands, cinematic lighting, close-up",
  "output_folder": "D:\\AINovelGarden\\data\\novels\\novel_xxx\\episodes\\ep001_xxx\\images",
  "filename": "凍りつく視線",
  "direct_output": true
}
```

| JSON 項目 | 出力内容 |
| --- | --- |
| `prompt` | `Slot.ComfyUiPrompt` をそのまま出力（品質タグの自動付与は行わない）。 |
| `output_folder` | 対象話の `images` フォルダの絶対パス（後述の LAN パス置換ルールを適用）。※`direct_output: true` を明示するため、先頭 `*` は付けない。 |
| `filename` | サニタイズ・重複回避済みの挿絵タイトル名（例：`凍りつく視線`）。 |
| `direct_output` | 常に `true`。 |
| `apply_lora` | **出力しない（JSON キー自体を省略）**。ComfyUI ノード UI の既定値に従う。 |

### 4.2 C#（.NET 10）での排他キュー発行手順（基本設計書 第5.4節・`instruction_queue.py` 完全互換）

`ComfyUiWorkflowDispatcherClient` として独立実装し、以下を厳密に実行する：

1. **ディレクトリ検証・準備**：
   - `dispatcherDataDir` が未存在なら作成を試みる。存在する場合は `FileAttributes.ReparsePoint`（シンボリックリンク／ジャンクション）でない通常ディレクトリであることを検証する。
2. **一時ファイル作成（ロック外）**：
   - `dispatcherDataDir` 内に一意な一時ファイル（`.tmp`）を作成し、UTF-8（BOM なし）で JSON を書き込み、フラッシュ＆クローズする。
3. **プロセス間排他ロック取得**：
   - `queue.lock` がリパースポイントでないことを確認し、`FileMode.OpenOrCreate`, `FileAccess.ReadWrite`, `FileShare.ReadWrite` で開く。
   - `FileStream.Lock(0, 1)` を取得する。ロック競合（`IOException`）時は 10〜25ms 間隔で **最大 5 秒** リトライし、超過時はタイムアウトエラーを返す（一時ファイルは `finally` で必ず削除）。
   - `queue.lock` ファイル自体は削除・置換しない。
4. **連番採番（`queue.seq`）**：
   - `queue.seq` が存在すれば ASCII テキストを読み取り、`^[0-9]{1,20}$` を検証して `previous` を取得。
   - `queue.seq` が存在しない場合、既に正式な指示ファイル（`[0-9]{20}_[0-9a-f]{32}.json`）が 1 件でも残っていれば仕様どおり異常として失敗させる。残っていなければ `previous = 0`。
   - `number = previous + 1`（`10^20` 未満チェック）を別の一時 `.tmp` ファイルへ ASCII 整数として書き出し、`File.Move(seqTmp, seqPath, overwrite: true)` で同一ディレクトリ内から原子置換する。
5. **指示 JSON の公開**：
   - 正式ファイル名 `{number:D20}_{Guid.NewGuid():N}.json`（20 桁ゼロ埋め＋32 桁小文字 16 進 UUID）を生成。
   - 同一ディレクトリ内で `File.Move(jsonTmp, targetPath, overwrite: false)` により上書き禁止でリネーム公開する。
6. **ロック解放**：
   - `FileStream.Unlock(0, 1)` およびハンドル解放（`finally` 保証）。採番後に公開失敗しても連番は欠番として扱い再利用しない。

### 4.3 `filename`（タイトルベース）の正規化・衝突対策

1. **禁止文字のサニタイズ**：
   - Windows パス禁止文字（`\ / : * ? " < > |`）および制御文字（`< 0x20`）を `_` に置換。
   - 末尾の `.jpg` / `.jpeg`（大文字小文字問わず）は Image Saver 側仕様と同様に除去し、前後の空白・末尾の `.` をトリミング。
   - Windows 予約デバイス名（`CON`, `PRN`, `AUX`, `NUL`, `COM1`〜`LPT9`）に該当する場合は末尾に `_img` を付加。
   - 過度なパス長超過を防ぐため最大 80 文字程度で安全に切り詰め。
   - 正規化後に空文字になった場合はスロット ID（例：`ill-136f24`）へフォールバック。
2. **同一話内での同名タイトル対策**：
   - 同じ話の中に、同じ正規化名を持つ別スロットが存在する場合（例：「挿絵」が 2 件ある場合）、既存の他スロットが使用済み（または先頭側で予約済み）の正規化名と重複しないよう `_2`, `_3` を自動付与する。
3. **タイトル変更への耐性**：
   - 依頼時に確定した `filename` をスロットの `ComfyUiDispatchedFilename` に保存する。
   - 後からユーザーがスロットの `Title` を書き換えても、前回依頼分の画像検出（`images/<ComfyUiDispatchedFilename>_*.jpg`）を見失わない。

### 4.4 `output_folder` の LAN パス置換仕様

ローカルのエピソード挿絵フォルダ `localImagesDir`（例：`D:\AINovelGarden\data\novels\n1\episodes\ep001\images`）とローカルデータルート `Paths.DataDirectory`（例：`D:\AINovelGarden\data`）から相対パス（`novels/n1/episodes/ep001/images`）を取得する。

- **`ComfyUiRemoteDataRootPath` が空欄の場合**：
  - `Path.GetFullPath(localImagesDir)` をそのまま `output_folder` に設定する（ローカル実行）。
- **`ComfyUiRemoteDataRootPath` が設定されている場合**：
  - 相対パスが `Paths.DataDirectory` 配下であることを確認（配下外への逸脱防止）。
  - 設定値の先頭が `/` の場合（ComfyUI が Linux 等の POSIX 環境）：末尾の `/` を整え、`/` 区切りで連結（例：`/mnt/noveldata/novels/n1/episodes/ep001/images`）。
  - 設定値が Windows 絶対パスまたは UNC パス（`\\HOST\Share` / `Z:\...`）の場合：末尾の `\` を整え、`\` 区切りで連結（例：`\\NOVEL-PC\NovelData\novels\n1\episodes\ep001\images`）。
  - 設定値が空でないのに絶対パス形式（Windows ドライブ文字・UNC `\\...`・POSIX `/...`）のいずれにも該当しない場合は、発行前に分かりやすい設定エラーを返す。

---

## 5. データ構造・互換性・未生成画像の自動検出設計

### 5.1 モデル拡張（既存データ完全互換）

すべて既存 JSON（`episode.json` / `settings.json`）へ **オプショナル項目として追加** するのみで、既存 0.1.0〜0.1.8 データとの互換性を完全に維持する。

#### `IllustrationStatus`（[IllustrationSlot.cs](file:///D:/develop/workspace/AINovelGarden/AINovelGarden/Models/IllustrationSlot.cs)）
- 既存：`Proposed`, `Approved`, `Generating`, `Generated`, `Error`
- 追加：**`Queued`**（「ComfyUI 依頼済み（待機中）」）
  - `IsApproved` プロパティに `IllustrationStatus.Queued` を含める（依頼済みでも追加依頼や Nano Banana 切替が可能）。

#### `IllustrationSlot`（[IllustrationSlot.cs](file:///D:/develop/workspace/AINovelGarden/AINovelGarden/Models/IllustrationSlot.cs)）
| 新規プロパティ | 型 | 既定値 | 用途 |
| --- | --- | --- | --- |
| `ComfyUiPrompt` | `string` | `""` | ComfyUI 向けの英語作画指示プロンプト（`Prompt` と独立保持） |
| `ComfyUiDispatchedFilename` | `string?` | `null` | 直近の ComfyUI 依頼で使用した正規化済み `filename`（タイトル変更耐性・自動検出キー） |
| `ComfyUiLastDispatchedAt` | `DateTimeOffset?` | `null` | 直近の ComfyUI キュー投入日時 |
| `ComfyUiDispatchTotalCount` | `int` | `0` | 累計依頼回数（UI の補助情報用・任意） |

#### `AppSettings`（[AppSettings.cs](file:///D:/develop/workspace/AINovelGarden/AINovelGarden/Models/AppSettings.cs)）
| 新規プロパティ | 型 | 既定値 | 用途 |
| --- | --- | --- | --- |
| `ComfyUiDispatcherDataDirectory` | `string` | `""` | `ComfyUI-WorkflowDispatcher/data` のパス（ローカル or UNC） |
| `ComfyUiRemoteDataRootPath` | `string` | `""` | ComfyUI 側から見た `data/` フォルダパス（任意・LAN 別 PC 用） |
| `ComfyUiDefaultDispatchCount` | `int` | `1` | 既定の依頼回数（`1`〜`20` でクランプ） |

### 5.2 生成画像の自動検出・初期採用・履歴統合ルール

`EpisodeImageSyncService.SyncSlotImagesFromFolder(...)` として実装し、**エピソード読み込み時・挿絵タブ／プレビュータブへの切替時・手動更新時** に軽量に実行する（`FileSystemWatcher` の常時大量監視によるファイルロック競合や高負荷を避け、画面切替・タブ切替・明示的更新のタイミングで安全に同期する）。

1. **対象ファイルの探索**：
   - 話の `images/` フォルダが存在する場合、ファイル一覧を取得。
   - 各スロットの検出キー候補（優先順位：`ComfyUiDispatchedFilename`、未設定なら現在の正規化済み `Title`）に対し、`<key>_<4桁以上の数字>.(jpg|jpeg|png|webp)`（大文字小文字無視）に一致するファイルを **連番昇順** で抽出する。
   - ファイルサイズ 0 バイトまたは現在書き込みロック中のファイルはスキップし、次回の確認時に再検出する（ComfyUI 保存途中の破損読み込みを防止）。
2. **生成履歴（`Slot.Versions`）への統合**：
   - 見つかったファイルのうち、まだ `Slot.Versions` に同じ `RelativeImagePath` が登録されていないものを追加登録する（`Source = "ComfyUI"`、`PromptUsed = Slot.ComfyUiPrompt`、`CreatedAt = ファイル最終更新日時`）。
   - Nano Banana やローカル差し替えで作られた既存バージョンは一切削除・変更しない。
3. **既定採用ルール（ご要望どおり）**：
   - **`SelectedImageRelativePath` が未設定（空）の場合**：検出された最初の既存画像（例：`凍りつく視線_0001.jpg`）を自動的に `SelectedImageRelativePath` に設定し、`Status = IllustrationStatus.Generated` へ更新する。
   - **まだ 1 枚もファイルが存在しない場合**：`SelectedImageRelativePath` は空のまま（未生成扱い・プレビューにリンク切れを出さない）とし、`Queued` 状態を維持する。
   - **既に画像を選択済みの場合**：ユーザーの選択（`SelectedImageRelativePath`）を **絶対に上書きしない**。新規生成ファイルは履歴一覧と「画像フォルダから選ぶ」に候補として追加されるだけとする。
4. **作品複製（`NovelDuplicationService`）との整合**：
   - 作品複製時は `ComfyUiPrompt`・`ComfyUiDispatchedFilename` を複製し、`Status == Queued` かつ未生成だった場合は複製先では `Approved`（待機状態をリセット）へ正規化する。

---

## 6. 将来拡張（複数話一括投入・夜間バッチ連携）に向けた再利用設計

今回新設するサービス層を明確に分離し、ViewModel / WPF に一切依存しない設計とする：

| 新規クラス | 層 | 責務 | 将来の再利用先 |
| --- | --- | --- | --- |
| `ComfyUiWorkflowDispatcherClient` | Service | 第5.4節プロトコル（`queue.lock`・`queue.seq`・原子公開・リパース検証・パス診断） | 全 ComfyUI 連携の共通基盤 |
| `ComfyUiIllustrationService` | Service | `output_folder` パス置換、`filename` 正規化・衝突回避、単体／複数スロットのキュー投入（依頼回数対応）、LLM による `ComfyUiPrompt` 生成呼び出し | **次期バージョンの作品全体一括投入・夜間バッチ自動投入** からそのまま呼び出し可能 |
| `EpisodeImageSyncService` | Service | `images/` 内の生成済み画像スキャン、書き込み中ファイル回避、履歴統合、未設定スロットの初回自動採用、フォルダ内画像一覧提供 | 挿絵画面・プレビュー画面・夜間バッチ結果画面 |

---

## 7. 既存ファイルへの影響範囲

| 対象ファイル | 変更内容 |
| --- | --- |
| `Models/IllustrationSlot.cs` | `IllustrationStatus.Queued`、および `ComfyUiPrompt` / `ComfyUiDispatchedFilename` / `ComfyUiLastDispatchedAt` / `ComfyUiDispatchTotalCount` 追加 |
| `Models/AppSettings.cs` | `ComfyUiDispatcherDataDirectory` / `ComfyUiRemoteDataRootPath` / `ComfyUiDefaultDispatchCount` 追加 |
| `Services/ComfyUiWorkflowDispatcherClient.cs`（新規） | `ComfyUI-WorkflowDispatcher` 互換の排他キュー発行＆設定診断クライアント |
| `Services/ComfyUiIllustrationService.cs`（新規） | 指示組み立て・パス置換・ファイル名衝突回避・単体／一括投入・LLM プロンプト変換 |
| `Services/EpisodeImageSyncService.cs`（新規） | `images/` スキャン・履歴統合・未設定スロット初期採用・画像フォルダ一覧 |
| `Services/NovelAiService.cs` | `GenerateComfyUiPromptAsync`（既存作画指示＋設定資料→英語 ComfyUI プロンプト JSON 生成）追加 |
| `Services/NovelDuplicationService.cs` | 作品複製時の `ComfyUiPrompt` 等の引き継ぎ＆`Queued` 状態正規化 |
| `ViewModels/ItemViewModels.cs` | `IllustrationSlotViewModel` へ `ComfyUiPrompt`・`ActivePromptTab`・依頼ステータス表示等を追加 |
| `ViewModels/MainViewModel.cs` / `MainViewModel.Ai.cs` / `MainViewModel.ComfyUi.cs`（新規） | ComfyUI 生成・一括投入・プロンプト変換・画像フォルダ選択・画面切替時同期・設定診断コマンド |
| `Views/IllustrationsView.xaml` | プロンプト `[Nano Banana / ComfyUI]` タブ切替、2×2 アクションボタン、依頼回数指定、一括生成エンジン選択 |
| `Views/EpisodeImagePickerWindow.xaml(.cs)`（新規） | 「画像フォルダから選ぶ」サムネイルギャラリー＆プレビューダイアログ |
| `Views/SettingsView.xaml` | 「挿絵・認証」タブへ ComfyUI（WorkflowDispatcher）連携設定カードを追加 |
| `Infrastructure/Converters.cs` | `IllustrationStatus.Queued` のステータスバッジ色を追加 |
| `Localization/ui/*.json`（全10言語） & `Localization/prompts/*.json`（全10言語） | 新規 UI 文字列・エラー文言・ComfyUI 英語プロンプト生成用 LLM プロンプトテンプレート追加 |
| `AINovelGarden.csproj` 等 | バージョン番号 `0.1.9` 更新（実装時） |
| `README.md` & `spec/` | 0.1.9 ComfyUI（WorkflowDispatcher）連携の説明・仕様書反映 |

---

## 8. 技術的な注意点と対策

| 観点 | リスク | 対策 |
| --- | --- | --- |
| **Python 側とのロック互換性** | C# と Python (`msvcrt.locking`) の排他ロックが噛み合わないと `queue.seq` が競合する | 設計書第5.4節指定の `FileShare.ReadWrite` ＋ `FileStream.Lock(0, 1)` を使用し、5 秒リトライ＋**実 Python (`instruction_queue.py`) との相互運用テスト**を実施 |
| **LAN 共有・権限エラー** | `\\COMFY-PC\DispatcherData` への接続断・書込権限不足 | 例外を捕捉し既存原稿・設定を一切壊さず明瞭なエラー通知。設定画面に事前診断ボタンを配置 |
| **保存途中の JPEG 読み込み** | ComfyUI の Image Saver が書き込み中のファイルを読むと例外・破損サムネイルになる | 0 バイト・共有ロック中ファイルは同期時に安全にスキップし、次回同期で再取得 |
| **既存 Nano Banana 履歴との共存** | Nano Banana の `ill-xxx_v1.png` と ComfyUI の `タイトル_0001.jpg` が同一フォルダに混在 | `RelativeImagePath` で完全一意管理。両方を削除せず履歴とフォルダ選択へ統合 |
| **非対応文字・長いタイトル** | タイトルに `?` `:` `/` や極端な長文が含まれると保存失敗 | 禁止文字サニタイズ・予約語回避・最大長制限・同一話内の同名重複サフィックス付与 |
| **ComfyUI 未利用環境への影響** | ComfyUI を設定していないユーザーで起動遅延やエラーが出る | 起動時の接続・フォルダ確認は一切行わず、未設定でも通常起動・Nano Banana・ローカル差し替えが完全動作 |

---

## 9. テスト方針

1. **キュー発行プロトコル単体テスト**
   - 初回発行（`queue.seq` 未存在→`1` 採番・20 桁ゼロ埋め＋32 桁小文字 UUID ファイル名）、連続発行（FIFO 順序）、`apply_lora` キー非出力、`direct_output: true`、UTF-8（BOM なし）JSON 検証。
   - `queue.seq` 欠損かつ保留 JSON 存在時のフェイルセーフエラー、`queue.lock` 排他競合時のリトライ／タイムアウト、リパースポイント拒否。
   - 可能であれば `d:\develop\workspace\ComfyUI-WorkflowDispatcher\instruction_queue.py` の `snapshot()` / `read_instruction()` で C# 発行 JSON が正常消費できる実連携テストを実行。
2. **パス置換・ファイル名正規化テスト**
   - ローカルパス、Windows UNC パス（`\\NOVEL-PC\NovelData`）、POSIX パス（`/mnt/noveldata`）、不正パス拒否。
   - 禁止文字・予約語・空タイトル・同一話内の同名タイトル重複回避。
3. **画像同期・初期採用・非上書きテスト**
   - 未生成時は `SelectedImageRelativePath == null`（未生成維持）→ `_0001.jpg` 出現後の同期で自動採用＋履歴登録。
   - 既に Nano Banana や手動選択済みの画像がある場合は選択を維持しつつ新規候補を履歴へ追加。
   - タイトル変更後も `ComfyUiDispatchedFilename` により検出できること。
4. **LLM プロンプト変換・UI スモーク・多言語・回帰テスト**
   - ComfyUI 英語プロンプト生成のモックテスト、設定の保存・復元テスト、`IllustrationsView` / `EpisodeImagePickerWindow` の STA スモークテスト。
   - 全 10 言語の UI／プロンプトリソース欠損・プレースホルダー整合テスト、既存全テスト（`--blame-hang-timeout 60s`）の回帰実行。

---

上記設計内容をご確認いただき、修正・追加のご要望があればお知らせください。ご承認をいただき次第、0.1.9 の実装に着手します。
