# 📖 AINovelGarden

[日本語](#日本語) | [English](#english)

[![License: GPL-3.0-only](https://img.shields.io/badge/License-GPL--3.0--only-blue.svg)](LICENSE)
[![Platform: Windows x64](https://img.shields.io/badge/Platform-Windows%20x64-0078D6.svg)](#動作環境)
[![Runtime: .NET 10 Desktop](https://img.shields.io/badge/.NET-10%20Desktop%20Runtime-512BD4.svg)](#動作環境)

---

## 日本語

**AINovelGarden** は、AIと相談しながら物語や登場人物、世界観、挿絵を育てて長編・連載小説を共同執筆するための Windows x64 向けポータブルデスクトップアプリ（**.NET 10 / WPF**）です。

Google AI Pro サブスクリプション枠を利用する **Antigravity CLI（`agy`）** に加えて、ローカル／LAN 上の LLM サーバーと連携できる **Ollama** に対応し（サブスクリプション未契約でも小説執筆が可能）、無断で他のエンジンや従量課金 API へ切り替えない安全な設計、独自データベースを使わない汎用ファイル保存、青空文庫形式を含む 4 形式エクスポート、署名検証・起動確認・自動復旧付きの **自動アップデート** を備えています。

### 主な機能

1. **作品・章・話の3階層ツリー管理 & AI共同執筆**
   - 左ペインの3階層ツリービュー（**作品 → 章／未分類 → 話** および **未所属の話**）で長編・連載から単発原稿まで一元管理できます。
   - **作品表示管理ウインドウ**でツリーに表示する作品を選択でき（非表示でもデータは一切削除されません）、作品・章・話の**ドラッグ＆ドロップ並べ替え**（番号とは独立管理・保存復元）、**名称変更**、**所属変更・解除（未分類／未所属）**、**章番号・話番号の振り直し／番号順復元**、および「話」の右クリックメニューからの**新規話追加**に対応しています。
   - **複数ウィンドウ表示 & 多重起動防止**：アプリ自体の多重起動を防止しつつ、作品の右クリックメニュー **「別ウィンドウで開く」** から作品を独立したウィンドウで並べて編集できます（別ウィンドウ表示中は元ウィンドウのツリーから一時的に非表示となり同時編集を防止、閉じると保存完了後に元の表示順で元ウィンドウへ復帰。実ファイル移動や分離状態の永続化は行いません）。
   - **作品の丸ごと複製**：作品ツリーの右クリックメニュー **「作品を複製」** から、作品情報・章／話の階層と本文・全種類の設定カード（有効／無効・管理用名称含む）・相談履歴・抽出候補・参考画像（参照チェック ON/OFF 状態を含め全画像）・挿絵と生成履歴まで丸ごと独立した新作品（`作品名（コピー）`／同名時は連番）として複製できます。複製前に未保存データを保存し、失敗時は新規作成分のみ安全にロールバックします。
   - **相談モード（構想・設定相談 & プロット育成）**：上部ナビゲーションの **「💬 相談モード」** 内に、用途に応じた 2 つのサブモードを備えます。
     - **💬 構想・設定相談**：短い起点プロットをもとに AI と自由に対話しながら世界観・登場人物・人物関係・固有設定・伏線・結末・章／話構成を育てられます。対話履歴とは独立した構造化構想ペインで直接編集でき、**項目単位・カード単位の「🔒 確定（ロック）」** によりユーザーが確定した構想を AI が無断変更しない二層防御（プロンプト制約＋コード側強制ガード）を備えます。対話時のリアルタイム更新提案（承認待ちキュー・上部仕切りドラッグ調整対応）と手動「対話から構想抽出」を併用し、長時間の相談でも古い対話をローリング要約へ圧縮してコンテキスト肥大化を防止します（元履歴は画面上に全文保持、不要・誤誘導ターンの個別削除にも対応）。また、**「🧹 未確定をクリア」**（左クリックで表示中サブタブの未確定項目のみ消去、右クリックで全タブ未確定消去／完全初期化）を備えます。
     - **🌱 プロット育成（Plot Growth）**：短い起点プロットを冗長に引き延ばすのではなく、新たなエピソード・展開・登場人物を追加して目標作品規模に見合う物語へ育てるサブモードです。核プロット欄に入力したアイデアを **「✨ AIで核プロットを展開」** で 1〜複数のビート（5 幕分類・相当話数）へ構造化しつつ、核プロットに明示された主要人物を右ペインへ重複除外付きで提案できます（確定済みビートは再展開時も保護・各ビート入力欄はプレースホルダー付き）。使用中の LLM の実効コンテキスト容量（Ollama の設定 `num_ctx`・稼働中モデルの `/api/ps`・Modelfile など、AI 実行時と完全共通の取得ロジック）とモデル系列に応じたトークン換算係数、設定資料・バッチ執筆（Pass 1／Pass 2）の実消費見積もりに基づき、**推奨目安・全話要約保持での執筆目安・要約圧縮時の執筆目安・全話本文一括参照の目安**を明確に区別して自動算出します（いずれも概算目安・ユーザー自由変更・3段階診断対応）。8 種類の拡張切り口（補助ボタン）だけでなく AI からの自由な追加エピソード提案・**新規登場人物提案**・逆質問／アイデア呼びかけに対応し、採用した新キャラは構想・設定相談へ即座に同期できます（確定済カードは保護）。複数話相当ビートの分割展開にも対応し、**① 構想・設定相談・② バッチ執筆の下書き・③ 作品ツリー** の 3 ルート（複数選択可）へ安全に引き渡せます。不要ターンの個別削除や **「🧹 未確定をクリア」**（右クリックで完全初期化）にも対応します。
     - セッションは作品単位（`consultation-session.json` / `consultation-concept.md` および `plot-growth.json` / `plot-growth.md`）に保存され再起動後も再開でき、既存本文・無効カード・参考画像は保護されます。作品複製時は両セッションも ID 再採番・参照リマップのうえ独立複製されます。
   - **夜間バッチ執筆（複数作品キュー & 各話完結 ComfyUI 連携対応）**：専用画面 **「🌙 バッチ執筆」** を **「📝 バッチ準備」** と **「▶ バッチ実行 (N)」** の 2 つの内部サブタブで構成します（左側の作品ツリーはナビゲーションのまま維持）。
     - **バッチ準備**：作品ごとに全体構想・結末・章配置・話数・目標文字数を指定して AI 構成案を作成し（手入力や既存未執筆話の読み込みも可能）、隣の話と見比べながら直接編集・ドラッグ並べ替え・1話だけの再提案・下書き自動保存（`batch-draft.json`）を行ったうえで **「構成を確定」** し、**「📥 バッチ登録」** で実行キューへ追加できます（未確定行が残っている場合は自動確定せず案内を表示、同一作品の再登録は既存キュー項目を更新）。
     - **バッチ実行**：登録済みの複数作品を横幅のあるキュー一覧で管理し、**ドラッグ＆ドロップでの実行順序変更**・`Delete` キー／右クリックでのキュー除外（作品データや構成下書きは保持）・アプリ再起動時のキュー／実行条件／順序復元（自動実行はしない）に対応します。無人実行は設定済み **Ollama** で作品を 1 件ずつ直列執筆し、実際の本文に基づく引き継ぎ情報（あらすじ・重要な変化・新設定候補）を保存してから次話へ進みます（既存本文の保護、先取り防止、コンテキスト上限検査、一時停止・再開・工程単位復旧、作品固有エラー時の次作品自動進行／接続不能・利用枠超過・ディスク容量不足時の全体停止に対応）。
     - **実行条件と各話完結の追加処理**：全キュー作品共通のチェックボックスで、**冗長性・文章校正チェック**＋**修正候補の自動適用（初期値 OFF・推敲モードのロック段落は完全保護）**、**設定資料との矛盾チェック**、**挿絵提案**・**ComfyUI プロンプト作成／補完**・**挿絵案の自動承認**・**ComfyUI への生成依頼投入（以前承認した未生成枠も対象・1枠ごとの投入記録で異常終了後の再開時も二重投入を防止）** を選択でき、各話の最終工程として完結させます。
   - **既存小説インポート**：左側ツリーの右クリックメニュー（空白部分＝新規作品、作品上＝その作品、章上＝その章、未分類上＝未分類、未所属の話グループ上＝未所属の話として右クリック対象に応じて初期インポート先を自動決定）から、**プレーンテキスト（UTF-8 / Shift_JIS・CP932 / UTF-16 / EUC-JP 自動判定＆手動切替）・青空文庫形式・Markdown 形式・HTML / XHTML 形式（青空文庫 XHTML 含む）・ZIP 書庫（青空文庫ルビ付きテキスト ZIP 等をメモリ上で安全展開）** の既存小説を、クリック選択・ドラッグ＆ドロップ（複数ファイル・ブラウザからの URL ドロップ対応）・**URL 直接指定による静的取得（スクリプト非実行）** で取り込めます。作品名・著者名の自動抽出、章・話の自動検出（HTML の大見出し／中見出し／小見出し・`h1`〜`h4` 含む）とカスタム区切り／正規表現分割、青空文庫ヘッダ・底本・表記・図書カードフッタ除去および組版注記クリーン化、**ルビ（`｜漢字《かんじ》` および HTML/XHTML `<ruby><rb>…</rb><rp>…</rp><rt>…</rt></ruby>` の青空ルビ変換）の維持**、インポート前プレビュー上でのタイトル編集・対象選別・**任意行での手動分割／前の話との結合**、および推敲モード初期ロック（既定 ON・解除可）に対応し、**元ファイルは読み取り専用で一切変更しません**。
   - **推敲モード（段落ロック併用・AI反復共同執筆）**：話単位の専用タブ **「✨ 推敲」** で、左側に編集原稿、右側に AI 推敲案を並べて対比しながら執筆を磨き上げられます。改行区切りの論理行（段落・台詞1行含む）を最小単位としてロック・解除でき、**人間が直接入力・修正した段落は自動ロック**、**AI 生成案から反映した段落は未ロック**となります（空行は常に未ロックで、連続ロック段落の間に空行を挟むだけで AI 加筆スロットを作成可能）。単発のロック／解除・キーボードショートカット（`Ctrl+L` / `Ctrl+Shift+L` / `Ctrl+K`）・右クリックメニューに加え、上部の **「通常編集／連続ロック／連続解除」** モード切替により本文中の段落をクリック（またはドラッグ）するだけで次々にロック／解除でき（`Esc` またはボタン再押下で通常編集へ復帰）、Undo/Redo とも完全に整合します。AI 連携には **スロット充填方式** を採用し、アプリケーション側でロック段落の 1 文字一致・順序維持を 100% 保証します（Antigravity CLI / Ollama / Gemini API 全対応・小型ローカル LLM でも安定動作）。AI 生成だけでは既存本文（`body.txt`）を変更せず、右ペインで最大 10 件の生成履歴を「区間比較／通し読み」で見比べたうえで **全体反映・区間（スロット）単位の個別反映**、本文＋ロック一体の Undo/Redo（`Ctrl+Z` / `Ctrl+Y`）、および外部編集時の行単位 LCS ロック自動再整列（`revision-state.json` 遅延保存・作品複製対応）を利用できます。
   - **スコープ別のタブ構成と直近タブ記憶**：上部ナビゲーションを **作品単位（相談モード・設定資料・バッチ執筆）**／**話単位（執筆・相談・推敲・挿絵管理・プレビュー・出力）**／**全体（参考画像・設定）** に整理しつつ全タブを常時表示します。作品単位・話単位それぞれの最終表示タブと作品ごとの直近の話を記憶・保存し、左ツリーで作品・章を選ぶと作品単位の最終タブ（バッチ執筆の場合はその作品の「バッチ準備」）へ、話を選ぶと話単位の最終タブへ遷移し、作品選択後に手動で話単位タブへ切り替えたときはその作品の直近の話を復元します。展開状態の保存、変更追跡とキャッシュによる高速な起動・切り替えを備えています。
   - 大まかな展開メモや箇条書き指示から、ブログ記事風ではなく小説として自然な地の文・会話文・情景描写を生成し、本文の手動編集・選択箇所の部分修正・全体修正・続きの執筆・過去話の修正に対応します（未所属の話でも執筆・AI生成・挿絵生成・プレビュー・4形式出力が可能）。「AI執筆・修正」エリアおよび **AI相談室（チャット）** の入力欄すべてで `Ctrl＋Enter` 送信（`Enter` 単独で改行、日本語 IME 変換確定時の誤送信防止、応答待ち中の重複送信防止）に対応しています。
   - **冗長性・文章校正チェック機能（Antigravity / Ollama 両対応）**：現在の話と直前の数話を比較資料としてAIへ渡し、容姿・情景・心理・設定説明・意味／展開の重複や過剰な修飾に加え、執筆言語に照らして不自然な文字・異言語の混入（例：意図しないキリル文字混入）、文字化け・不正文字、誤字・脱字、文法誤り、不自然な表現を構造化データで検出します（外国語の固有名詞・人名・技術用語・外国語会話・意図的な反復や伏線・必要情報は保持）。変更前・変更後・変更理由を確認しながら**本文確認・個別承認・一括承認**でき、承認された箇所のみを本文全体を再生成せずに直接修正します（検査時点から本文が手動変更された場合は適用を安全にブロックします）。
2. **作品単位の設定資料（Story Bible）管理 & 矛盾チェック**
   - 世界観・舞台設定、**作品共通プロンプト（作風・執筆方針・文体・語り口ルール / AIへ常時伝達）**、登場人物（**年齢・年代・性別・種族**・容姿・性格・口調・能力・変化・専用参考画像）、人物間の関係、固有設定（地名・施設・組織・魔法・道具・文化）、過去エピソードのあらすじ、重要な出来事・年表、未回収の伏線を管理でき、追加可能な各一覧は**ドラッグ＆ドロップで並べ替え**できます。
   - **AI による人物設定補完 & キャラクターシート生成（Nano Banana） & クリップボード／D&D画像登録 & 拡大表示**：登場人物画面の **「✨ AIで人物設定を補完」** で入力済みの項目を保護したまま空欄のみを作品の構想・世界観に合わせて自動補完でき、**「🎨 キャラシートを生成」** から容姿・年齢・性別・種族・役割・作品共通画風をもとに編集可能な作画指示ダイアログ（追加指示・既存参考画像併用・任意で容姿欄への追記チェック付き）で Nano Banana キャラクターシートを生成して即座に参考画像（チェック ON）として登録できます。また、外部 AI やブラウザでコピーした画像・スクリーンショット・画像ファイルを **「📋 クリップボードから貼付」／`Ctrl+V`** または **ドラッグ＆ドロップ** で登場人物の参考画像・参考画像一覧・挿絵管理スロットへそのまま登録・差し替えでき、右クリックメニューから **「別ウィンドウで拡大表示」**（`Ctrl+ホイール` ズーム・画面合わせ・等倍表示対応）や **「この参考画像を削除」** も行えます。
   - 登場人物・固有設定・人物関係・出来事・年表は**複製・有効化・無効化・削除**に対応しており、物語の進行に伴う変化を別カードとして保持しながら、有効なカードのみを AI へ参照させられます（登場人物・固有設定では同名カード識別用の**管理用名称**も設定可能）。
   - **作品間の設定カードドラッグ＆ドロップコピー**：別ウィンドウで開いた異なる作品同士で、同じ種類の設定タブ（登場人物・人物関係・固有設定・出来事・年表・伏線管理）へカードをドラッグ＆ドロップして新規コピーできます（有効／無効状態や管理用名称を引き継ぎ、登場人物のチェック ON 参考画像はコピー先作品に同名ファイルがない場合のみ安全にコピーしてチェック ON、同名既存ファイルがある場合は上書きせずコピー先の既存画像を参照チェック ON にします）。
   - AIが執筆中に新しく考案した人物・設定・伏線を **「AI新設定候補」** として抽出し、ワンクリックで正式な設定資料へ取り込めます。
   - 人間が設定を変更すると以降の AI 執筆へ即座に反映され、**「設定変更と過去本文の矛盾チェック」** で過去エピソードとの食い違いを確認できます。
3. **承認フロー付き Nano Banana & ComfyUI（WorkflowDispatcher）挿絵生成**
   - 本文と設定資料をもとに AI が挿絵内容と挿入位置（`{{ILLUSTRATION:id}}`）を提案します。
   - **非排他な挿絵生成エンジン選択**：環境設定では Nano Banana と **ComfyUI（[ComfyUI-WorkflowDispatcher](https://github.com/ruminar/ComfyUI-WorkflowDispatcher) 連携）** の接続・パス設定をそれぞれ独立して保持し、挿絵管理画面から生成のたびに **「Nano Bananaで生成」「ComfyUIで生成」「ローカル画像に差し替え」「画像フォルダから選ぶ」**（および承認済み挿絵の一括生成エンジン選択）を自由に使い分けられます。
   - **独立プロンプト＆AI変換・作品／章単位の一括提案**：スロットごとに Nano Banana 用と ComfyUI 用（英語）のプロンプトをタブ切替で独立管理でき、ComfyUI 用プロンプトが未作成の場合は既存の作画指示・登場人物・世界観をもとに LLM で自動生成できます（品質タグ等は ComfyUI 側ワークフローの責務）。挿絵管理タブの「☑ ComfyUI用プロンプトも同時に作成」に加え、左側ツリーの **作品・章の右クリックメニュー「🎨 挿絵を一括提案…」** から、挿絵未設定の話への新規提案（挿絵あり・未執筆話は自動スキップ）および既存枠の未設定 ComfyUI プロンプト補完を、件数確認・進捗表示・1話ごとの自動保存・途中キャンセル付きでまとめて実行できます。
   - **疎結合・非同期キュー投入＆LAN対応**：`ComfyUI-WorkflowDispatcher` の `data/` フォルダへ規定の排他プロトコル（`queue.lock`・`queue.seq`・原子的リネーム、`apply_lora` 省略、`direct_output: true`、タイトルベース `filename`）で依頼回数分の指示 JSON を投入して即座に操作へ戻れます。**「ComfyUI から見た AINovelGarden データフォルダ」** を指定することで LAN 上の別 PC（Windows 共有 UNC パス / Linux マウントパス両対応）の ComfyUI とも連携でき、対象話の `images/` へ生成された JPEG は画面切替・手動更新で自動検出（未設定枠は最初の1枚を自動採用・選択済み枠は維持）され、既存画像を消さずに **生成履歴** や **画像フォルダ選択ギャラリー** からいつでも選び直せます。
   - 作品ごと・登場人物ごとの参考画像・キャラクターシートを複数枚渡して生成でき、生成履歴（`v1`, `v2`, ...）の保持・切替・個別再生成・ローカル画像差し替えに対応します。また、右ペインの **「プレビュー・生成履歴／挿入位置変更」** タブ切替により、本文全文と挿絵カードを並べて表示しながら **ドラッグ＆ドロップで挿入位置を視覚的に変更・初配置** できます。
4. **多言語対応（10言語・UIとAI執筆言語の同期） & 快適なカスタマイズ（再起動不要・自動保存）**
   - **表示言語・AI執筆言語の切替（10言語対応）**：日本語（`ja`）、英語（`en`）、中国語・簡体字（`zh-CN`）、中国語・繁体字（`zh-TW`）、韓国語（`ko`）、ドイツ語（`de`）、フランス語（`fr`）、スペイン語（`es`）、ポルトガル語・ブラジル（`pt-BR`）、ロシア語（`ru`）に対応しています。既定は「システムに従う」（未対応OS言語は英語へフォールバック）で、設定画面から再起動せずに即座に切り替えられます。変更後はAIによる本文執筆・相談・設定抽出・矛盾チェック・あらすじ・伏線・挿絵作画指示・キャプションの生成言語も同期して切り替わりますが、既存の原稿や設定資料などのユーザデータは変更・翻訳されません。青空文庫形式・縦書き・ルビ・段落の字下げなど日本語固有の機能も全言語でそのまま利用できます。
   - **本文フォント切替**：明朝体／ゴシック体を本文編集画面と完成プレビューの両方へ即座に反映します。
   - **テーマ切替**：ライトモード／ダークモード／システム設定に従う、の 3 種を再起動なしで切り替えられます。
   - **フォントサイズ調整**：本文編集・完成プレビュー・AI相談画面などの長文領域で `Ctrl＋マウスホイール` による拡大・縮小（適切な上下限付き）に対応しています。
   - **段落の字下げ設定**：横書き・縦書きそれぞれ独立して「段落を1字下げる」「『「』で始まる段落も1字下げる」を設定できます。原稿ファイル（`body.txt`）は書き換えず、二重字下げ防止および空行・見出し・挿絵・キャプション除外のうえプレビューへ即時反映され、青空文庫・プレーンテキスト出力時にも反映可能です。
   - **タブ整理された環境設定 & 作品初期値**：設定画面を 5 タブ（**表示・言語**／**作品初期値**／**文章AI**／**挿絵・認証**／**データ・更新**）に整理し、新規作品・新規話作成時の初期値（著者名・ジャンル・作品全体の構想・世界観・作品共通プロンプト・挿絵の共通画風・1話の目標文字数）を自由にカスタマイズして自動保存できます。
   - **パネル幅のドラッグ調整**：各領域の仕切りをドラッグ／キーボードで調整し、`data/config/settings.json` に保存・復元します。
5. **アプリ不要の汎用ファイル保存 & 4形式エクスポート**
   - 本文は UTF-8 テキスト（`body.txt`）、設定資料は Markdown（`story-bible.md`）、挿絵は `images/` 配下の画像ファイルとして保存されます。
   - 単話または作品全体（全章・全話）を以下の 4 形式で書き出せます：
     - **プレーンテキスト（UTF-8）**
     - **Markdown ＋ 画像ファイル**
     - **青空文庫形式 ＋ 画像ファイル**（正式なルビ `｜漢字《かんじ》`・傍点・大/中/小見出し・改ページ・区切り線・実寸付き挿絵 `［＃説明（images/..., 横W×縦H）入る］`・`［＃キャプション］` 注記対応）
     - **HTML ＋ 画像ファイル**（ルビ・挿絵・横書き/縦書き切替・文字サイズ調整対応）
6. **複数文章生成エンジン（Antigravity CLI / Ollama） & サブスクリプション枠保護**
   - 文章生成エンジンとして **Antigravity CLI（Google AI Pro サブスクリプション枠）** と **Ollama（ローカル／LAN LLM・サブスクリプション不要）** を自由に選択でき、挿絵生成方法（Nano Banana またはローカル画像差し替え）とは独立して管理できます。
   - 未ログイン・接続失敗・クォータ上限・エラー時も無断で他のエンジンや従量課金 API へ切り替えず、Antigravity CLI 子プロセスからは API キー環境変数を除外して `data/cli-workspace/<job>/` に隔離します。
7. **署名検証・起動確認・自動復旧付きの自動アップデート**
   - `ruminar/AINovelGarden` 専用の署名鍵（RSA-PSS / SHA-256）でマニフェストと ZIP を検証し、読み取り専用 `--probe` 起動確認に失敗した場合は自動で旧バージョンへ復旧します。**`data/` 配下の小説原稿・設定資料・挿絵・参考画像・設定・認証情報は一切消失しません。**

### 多言語対応と言語設定

AINovelGarden は以下の **10言語** に対応しています（設定画面では各言語自身の表記で表示されます）。

| 言語コード | 表示名 |
| --- | --- |
| `ja` | 日本語 |
| `en` | English |
| `zh-CN` | 简体中文 |
| `zh-TW` | 繁體中文 |
| `ko` | 한국어 |
| `de` | Deutsch |
| `fr` | Français |
| `es` | Español |
| `pt-BR` | Português (Brasil) |
| `ru` | Русский |

- **既定動作**：初回起動時は OS の表示言語に従います（未対応言語の場合は英語 `en` にフォールバックします）。
- **変更手順**：アプリ上部の **「設定」** → **「表示・言語」** タブ → **「表示言語・AI執筆言語」** から「システムに従う」または任意の言語を選択します。確認ダイアログで承認すると、アプリを再起動せずに即座に反映され `data/config/settings.json` へ保存されます。
- **AI執筆との同期と安全性**：言語変更後、AI が新たに生成する小説本文・執筆相談・新設定候補・矛盾チェック・あらすじ・挿絵作画指示・キャプションなども選択言語で生成されます。既存の原稿・登場人物・世界観・プロット・参考画像などのユーザデータは一切変更・翻訳されず、AI の生成処理中は誤変更を防ぐため言語切替が無効化されます。

### Ollama の接続・利用方法（Google AI サブスクリプション不要）

ローカル PC または LAN 内の別 PC で稼働する **Ollama** を文章生成エンジンとして利用できます（Antigravity CLI のインストールやログインは不要です）。

1. 利用する PC に [Ollama](https://ollama.com/) をインストールして起動し、任意のモデルをダウンロードしておきます。
   ```powershell
   ollama pull qwen2.5:14b
   ```
   - LAN 内の別 PC から接続する場合は、サーバー側 PC で環境変数 `OLLAMA_HOST=0.0.0.0:11434` を設定して Ollama を起動し、ファイアウォールでポート `11434` を許可してください。
2. AINovelGarden の **「設定」→「文章AI」** タブで **「Ollama（ローカル / LAN LLM・サブスクリプション不要）」** を選択します。
3. **接続先 URL**（既定: `http://localhost:11434`、LAN 接続時は例: `http://192.168.1.50:11434`）を入力し、**「接続確認」** または **「モデル一覧を再取得」** を押します。
4. 取得された一覧から使用する **モデル** を選択します。
5. 必要に応じて **生成パラメータ**（コンテキストサイズ `num_ctx` / Temperature / Top P / 最大生成トークン数 `num_predict` / タイムアウト）を設定し、**「設定を保存」** を押します。
   - 各パラメータは **空欄のままにするとモデル固有の既定値** が使用されます。
   - 長編小説では設定資料や過去の話を含むため、**コンテキストサイズ（`num_ctx`）を `8192`〜`32768` 以上** に設定することを推奨します（入力が上限を超える場合は設定資料や指示を無断で切り捨てず、警告を表示して中断します）。
6. 挿絵生成は文章生成エンジンとは独立しているため、Nano Banana の利用はもちろん、Nano Banana を使わない環境でも挿絵管理画面から **ローカル画像ファイルの選択・差し替え**、統合プレビュー、4 形式エクスポートをすべて利用できます。

### クイックスタート

1. [GitHub Releases](https://github.com/ruminar/AINovelGarden/releases) から最新の `AINovelGarden-<version>-win-x64.zip` をダウンロードし、任意のフォルダへ展開します（インストーラー不要）。
2. トップフォルダ直下の **`AINovelGarden.exe`** を実行します（`app/versions/<version>/AINovelGarden.exe` は直接起動しないでください）。
3. Antigravity CLI（`agy`）を未導入の場合は以下でセットアップします。
   ```powershell
   irm https://antigravity.google/cli/install.ps1 | iex
   agy login
   agy login --status
   ```
4. アプリ内の **「⚙ 設定」→「挿絵・認証」** タブの **「🔍 Antigravity CLI 接続・ログイン・クォータ診断」** で動作を確認できます。

### 動作環境

- **OS**: Windows 10 / 11 (x64)
- **.NET ランタイム**: **.NET 10 Windows Desktop Runtime (x64)**（Framework-dependent 方式のため配布 ZIP に .NET ランタイムは同梱しません）
- **WebView2 Runtime**: Windows 11 は標準搭載（Windows 10 で未導入の場合は Microsoft Edge WebView2 Runtime が必要）
- **Antigravity CLI (`agy`) または Ollama**: Google AI Pro サブスクリプション枠で利用する場合は Antigravity CLI、ローカル／LAN LLM で執筆する場合は Ollama が必要です（どちらか一方で利用可能）

### ポータブルディレクトリ構成

すべてのユーザーデータはトップフォルダ直下の `data/` 配下に相対パスで保存されます。フォルダごと移動・リネームしてもそのまま利用できます。

```text
<展開先フォルダ>/
├── AINovelGarden.exe             # 単一ファイル起動窓口（ランチャー / ランタイム非同梱）
├── app.ico                       # アプリアイコン（初回起動時に自動配置・ユーザー差し替え可能・自動更新で上書きしない）
├── README.md
├── LICENSE
├── app/
│   ├── versions/<version>/       # WPFアプリ本体・依存DLL・.package-files.json
│   └── update/                   # 更新状態 (installation.json)・一時作業領域・previous-launcher.exe
└── data/                         # ユーザーデータ領域（アップデートで一切上書き・削除されない）
    ├── config/
    │   ├── settings.json         # アプリ設定（テーマ・フォント・サイズ・字下げ・パネル幅・自動更新設定）
    │   ├── batch-queue.json      # 複数作品バッチ実行キュー・実行順序・実行条件
    │   └── secrets.dat           # DPAPI暗号化認証情報（従量API明示利用時のみ生成）
    ├── cli-workspace/            # Antigravity CLI (agy) 隔離作業領域
    ├── assets/                   # 参考画像・キャラクターシート
    ├── novels/
    │   └── <作品フォルダ>/
    │       ├── novel.json        # 作品メタデータ・設定資料・相談履歴
    │       ├── story-bible.md    # 設定資料（汎用Markdown）
    │       ├── consultation-session.json # 相談モードセッション（対話・構想・ロック・提案・要約）
    │       ├── consultation-concept.md   # 小説構想ノート（汎用Markdown）
    │       ├── plot-growth.json          # プロット育成セッション（目標規模・ビート・新キャラ・提案・構成案）
    │       ├── plot-growth.md            # プロット育成ノート（汎用Markdown）
    │       ├── batch-draft.json  # バッチ執筆の構成下書き
    │       ├── batch-state.json  # バッチ執筆の進捗・復旧状態
    │       ├── episodes/<話>/
    │       │   ├── body.txt      # 小説本文（UTF-8）
    │       │   ├── episode.json  # あらすじ・挿絵枠・新設定候補・並び順
    │       │   ├── revision-state.json # 推敲モードの段落ロック・AI推敲案履歴
    │       │   ├── preview.html  # 統合プレビュー
    │       │   └── images/       # 挿絵画像履歴
    │       └── exports/          # 4形式の出力先 (plain / markdown / aozora / html)
    ├── standalone-episodes/      # 未所属の話（独立原稿・挿絵・_exports/）
    ├── logs/                     # エラーログ (crash.log)
    └── webview2/                 # WebView2 ポータブルプロファイル
```

### アプリの自動アップデートと手動復旧

- **更新確認の設定**：署名付き正式リリース版では起動時に GitHub Releases（`ruminar/AINovelGarden` の最新安定リリース）を自動確認します。**「⚙ 設定」→「データ・更新」** タブの **「アプリの自動アップデート」** で起動時確認の ON/OFF や手動確認を行えます。
- **手動復旧手順**：電源断などで起動窓口の差し替えが中断した場合は、プロセス終了後に `app/update/previous-launcher.exe`（または `app/update/stage-*/launcher-backup.exe`）をトップフォルダの `AINovelGarden.exe` へ復元してください。復旧時も `data/` はそのまま保持してください。

### 開発・テスト・ビルド・署名手順

```powershell
# ユニットテスト実行
dotnet test AINovelGarden.Tests/AINovelGarden.Tests.csproj -m:1
dotnet test AINovelGarden.Update.Tests/AINovelGarden.Update.Tests.csproj -m:1

# ローカルポータブルビルド（未署名・ランタイム非同梱）
.\build.ps1

# AINovelGarden 専用署名証明書の作成（初回のみ・秘密鍵やPFXはリポジトリへ含めない）
.\scripts\new-signing-cert.ps1

# 署名付き正式リリースビルド（dist\release\<version>\ に ZIP・update-manifest.json・update-signatures.json を出力）
.\build.ps1 -Distribution Release -SigningCertificate <AINovelGarden専用証明書のサムプリント>
```

GitHub Releases 公開時は、`AINovelGarden-<version>-win-x64.zip`、`update-manifest.json`、`update-signatures.json` の 3 点を同じリリースへ添付します（タグ例：`0.1.0`）。

---

## English

**AINovelGarden** is a portable Windows x64 desktop application built with **.NET 10 / WPF** for co-writing long-form and serialized novels with AI—growing stories, characters, world-building, and illustrations together.

It uses **Antigravity CLI (`agy`)** by default on your Google AI Pro subscription quota (without silently falling back to pay-as-you-go APIs), stores manuscripts and Story Bibles in open, app-independent UTF-8 files (`body.txt`, `story-bible.md`, and `images/`), exports in 4 formats including formal Aozora Bunko notation, and supports signed, rollback-capable **automatic updates**.

### Key Features

- **3-Level Explorer Tree, Multi-Window, Whole-Novel Duplication & Co-Writing**: Manage Novels → Chapters / Uncategorized → Stories plus Standalone Stories in a fast, persistent tree view with drag-and-drop reordering (independent of numbers), novel visibility filtering, renumbering & restore-by-number, adding a new story directly from a story node's context menu, and last-worked story restoration. Right-clicking a novel also supports **"Duplicate Novel"** to clone the entire novel—chapters, stories, manuscripts, all Story Bible cards (including enabled states and management labels), consultation history, extracted candidates, all reference images with preserved check states, and illustration slots/version histories—into a completely independent novel (`Title (Copy)` with sequential numbering) with pre-copy save and transactional rollback on error. Enforces single-instance execution while letting you open individual novels side-by-side via **"Open in New Window"** (hiding detached novels from the main tree to prevent concurrent editing, saving safely before close, and restoring original tree order without moving files or persisting detachment). Draft natural literary prose from outlines, continue writing, revise excerpts or full stories, and brainstorm in the AI Consultation chat—with IME-safe, duplicate-send-guarded `Ctrl+Enter` submission across both AI Writing/Revision panels and Consultation chat.
- **Redundancy & Proofreading Check with Structured Patch Approval (Antigravity & Ollama)**: Compares the current story against recent preceding stories (read-only reference) to detect repeated appearance/scenery/psychology/exposition/plot details and excessive modifiers, as well as proofreading issues (unintended stray foreign characters, garbled/replacement characters, typos/missing characters, grammar errors, and unnatural phrasing) while preserving intentional repetition, foreshadowing, foreign proper nouns, technical terms, and foreign-language dialogue. Displays before/after/reason cards with locate, individual & bulk approval, directly patching only approved spans (no full-body regeneration) and safely blocking edits if the manuscript changed since the check.
- **Consultation Mode (Concept Consultation & Plot Growth)**: Open the **"Consultation"** tab in the novel-scope group and switch between two complementary sub-modes:
  - **Concept & Setting Consultation**: Turn a short seed plot into a full-length novel concept through free-form AI dialogue (Antigravity CLI, Ollama, or explicit Gemini API). A dedicated side-by-side structured concept pane lets you directly edit and **🔒 Lock / Confirm** individual fields and cards (premise, ending, world, style, characters, relationships, lore, foreshadowing, and chapter/episode plans) with two-layer protection so AI proposals never silently overwrite confirmed decisions, using rolling digests to prevent context bloat while preserving full chat history, individual turn deletion (`✕`), resizable proposal splitter, and tab-scoped **Clear Unlocked** / **Full Reset** controls.
  - **Plot Growth**: Expand a short seed plot into a full-scale story by adding meaningful new episodes, subplots, and new characters rather than padding prose. Click **"Expand Seed Plot with AI"** to structurally decompose your seed plot into 1 or more beats across the 5 acts (without forcing all 5 acts or overwriting confirmed beats) while extracting main characters explicitly mentioned in the seed plot as deduplicated character proposals; beat fields include helpful placeholders. Shares the exact same effective context resolver (`num_ctx`, running Ollama `/api/ps`, Modelfile) and model-family-aware token estimator as live AI calls, clearly separating **recommended scale**, **all-summary writing estimate**, **compressed writing estimate**, and **full-body single-call estimate** (marked as approximations, with manual overrides and live 3-level diagnostics). Combines optional expansion-angle guides with unrestricted AI episode proposals, **new character proposals** (syncing directly into Concept Consultation without overwriting locked cards), proactive AI creative invitations, multi-episode beat expansion, per-turn deletion, and safe 3-route handoff to **Concept Consultation**, **Batch Writing Draft (`batch-draft.json`)**, and **Novel Tree**.
  - Sessions persist per novel (`consultation-session.json` / `consultation-concept.md` and `plot-growth.json` / `plot-growth.md`) across restarts and clone independently with remapped IDs during whole-novel duplication, always protecting existing prose, disabled cards, and reference images.
- **Overnight Multi-Novel Batch Writing (Prepare / Execute Queue & Per-Episode ComfyUI Dispatch)**: The dedicated **"Batch Writing"** tab is organized into two internal sub-tabs—**Batch Prepare** and **Batch Execute (N)**—while keeping the left Explorer Tree unchanged as navigation. In **Batch Prepare**, plan per-novel arcs and outlines (AI proposal, manual editing, drag reordering, single-episode re-proposal, auto-saved `batch-draft.json`), explicitly **Commit Plan** into normal chapters/stories, and click **Register to Batch** (uncommitted rows are never auto-committed; re-registering updates the existing queue item). In **Batch Execute**, manage a persistent multi-novel queue (`data/config/batch-queue.json`) with drag-and-drop reordering, `Delete` key / context-menu removal (preserving novel data), and restart restoration without auto-execution. Unattended execution runs serially on your configured **Ollama** server with novel-specific errors advancing to the next novel while global failures (LLM unreachable, quota exceeded, disk full) halt safely. Shared execution checkboxes control **Redundancy & Proofreading** + optional **Auto-Apply** (default OFF; strictly protecting Revision-locked paragraphs), **Story Bible Consistency**, **Illustration Proposals**, **ComfyUI Prompt Generation/Backfill**, **Auto-Approve Illustrations**, and **Per-Episode ComfyUI Dispatch** (including previously approved ungenerated slots, persisted per slot to prevent duplicate dispatches on resume).
- **Existing Novel Import (Plain Text / Aozora Bunko / Markdown / HTML & XHTML / ZIP / Static URL)**: Right-click in the left Explorer Tree—blank space (New Novel), a Novel (into that novel), a Chapter (into that chapter), Uncategorized, or Standalone Stories—to launch the import preview initialized to the exact clicked target. Supports clickable drag-and-drop (single/multi-file, ZIP archives including Aozora Bunko ruby ZIPs unpacked safely in memory, and browser URL drops) plus **direct HTTP/HTTPS URL static import (strictly non-executing; no scripts run)** with automatic/manual encoding detection (UTF-8, Shift_JIS/CP932, UTF-16, EUC-JP, plus XML/HTML charset declarations), title/author extraction, automatic chapter/story detection (including Aozora XHTML `o-midashi` / `naka-midashi` / `ko-midashi` and HTML headings) plus custom delimiter/regex splitting, Aozora Bunko header/colophon/notation/card footer stripping & layout-note cleanup, ruby preservation (converting HTML/XHTML `<ruby>` variants into `｜漢字《かんじ》`), interactive pre-import preview with manual split-at-line & merge-with-previous, optional Revision Mode initial paragraph locking (checked by default), and strictly read-only source file access.
- **Revision Mode (Paragraph-Locked Iterative Co-Writing)**: Open the story-scope **"Revision"** tab to edit your manuscript on the left while comparing non-destructive AI proposals on the right. Locks operate on logical lines (paragraphs, including standalone dialogue lines): direct user typing/edits auto-lock while AI-applied paragraphs enter unlocked, and blank lines stay unlocked so pressing Enter between locked paragraphs creates an AI expansion slot. Uses **slot-filling structured generation** where the application mechanically stitches locked paragraphs back verbatim and in order—providing a 100% app-enforced guarantee across Antigravity CLI, Ollama (including small local LLMs), and Gemini API. Supports up to 10 stored proposal drafts, By-Slot comparison and Read-Through views, full or per-slot apply, atomic text+lock Undo/Redo (`Ctrl+Z`/`Ctrl+Y`), stale-edit protection, and line-level LCS lock realignment (`revision-state.json` sidecar; `body.txt` remains pure UTF-8 text).
- **Scope-Grouped Top Tabs & Remembered Tab Navigation**: Top tabs remain always visible and cleanly grouped by scope (**Novel**: Consultation, Story Bible, Batch Writing | **Story**: Write & Consult, Revision, Illustrations, Preview & Export | **Global**: Reference Images, Settings). Independently remembers your last Novel-scope tab and last Story-scope tab (plus per-novel recent story) across restarts: clicking a novel or chapter opens your remembered novel tab (opening **Batch Prepare** when Batch Writing is active) without auto-opening a story, clicking a story opens your remembered story tab, and manually switching to a story tab after selecting a novel restores that novel's most recent story.
- **Story Bible, Novel-Wide Prompt, Character AI Completion & Sheets, Clipboard Image Paste (`Ctrl+V`) & Consistency Checking**: Manage world settings, the **Novel-Wide Prompt** (style, writing policy, voice & narration rules always passed to AI), characters (including **Age/Generation**, **Gender**, and **Species**, plus **"Complete Profile with AI"** that fills only blank fields while strictly protecting user-entered fields, and **"Generate Sheet (Nano Banana)"** via an editable character-sheet dialog that auto-attaches the generated sheet as a checked reference image), relationships, lore entries, episode summaries, timeline events, and foreshadowing—all addable lists support drag-and-drop reordering. Paste images copied from external AI tools, browsers, screenshots, or Explorer directly via **`Ctrl+V` / "Paste Image"** (safely preserving normal text paste inside text boxes) or **Drag & Drop** across Character reference sheets, Reference Images, and Illustration slots, and right-click any image to **Open Enlarged in New Window** (zoomable viewer) or **Delete**. Characters, lore entries, relationships, and timeline events support duplication (starting disabled), enable/disable toggling (filtering AI context cleanly), and deletion, with optional management labels for distinguishing same-name character/lore cards. You can also drag-and-drop Story Bible cards across different windows/novels onto the matching tab to copy them as independent new cards (preserving enabled state and management labels, and selectively copying checked character reference images—or reusing and checking the target novel's existing same-name image without overwriting)—plus AI candidate extraction and Bible-vs-manuscript consistency checks.
- **Approval-Gated Nano Banana & ComfyUI (WorkflowDispatcher) Illustrations & Visual Placement**: AI illustration & placement suggestions (including optional simultaneous ComfyUI prompt generation and Novel/Chapter right-click **"Bulk Propose Illustrations..."** with pre-run counts, skipping stories that already have illustrations, optional backfill of missing ComfyUI prompts on existing slots, live progress, per-story auto-save, and cancellation), explicit approval gate, non-exclusive per-generation engine selection in the Illustrations tab (**Generate with Nano Banana**, **Generate with ComfyUI**, **Replace with Local Image**, **Pick from Image Folder**, plus engine choice on **Generate All Approved**), independent Nano Banana & English ComfyUI prompts with one-click LLM conversion, asynchronous file-queue dispatch compatible with `ComfyUI-WorkflowDispatcher` (strict `queue.lock`/`queue.seq` atomic protocol, title-based `filename`, `direct_output: true`, omitted `apply_lora`, optional LAN data-root mapping for Windows UNC and POSIX mounts), automatic detection & first-image adoption for unset slots without overwriting existing selections, unified version history, multi-reference image support, visual drag-and-drop placement directly inside full episode prose, and integrated WebView2 preview.
- **Flexible Text AI Engines (Antigravity CLI & Ollama)**: Choose between **Antigravity CLI** (Google AI Pro subscription) and **Ollama** (local or LAN LLM — no Google AI subscription or CLI login required) independently from illustration generation. Supports connection testing, model listing/refresh, optional generation parameters (`num_ctx`, `temperature`, `top_p`, `num_predict`, timeout — blank uses model defaults), streaming progress with cancellation, pre-flight context overflow warnings without silent truncation, strict JSON validation to protect existing manuscripts, and zero silent fallback to other engines or pay-as-you-go APIs.
- **Multi-Language UI & Synchronized AI Writing (10 Languages)**: Supports Japanese (`ja`), English (`en`), Simplified Chinese (`zh-CN`), Traditional Chinese (`zh-TW`), Korean (`ko`), German (`de`), French (`fr`), Spanish (`es`), Brazilian Portuguese (`pt-BR`), and Russian (`ru`). Defaults to your OS display language (falling back to English for unsupported locales) and switches live without restarting under **Settings → Display & Language → Display & AI Writing Language**. Future AI prose, consultations, setting extractions, consistency checks, and illustration prompts follow the selected language while existing user manuscripts and Story Bible data are never altered or translated; Japanese features (Aozora Bunko, vertical writing, ruby, paragraph indentation) remain available in all languages.
- **Tabbed Settings, Novel Defaults & Customizable Reading/Writing**: Organized 5-tab Settings (**Display & Language** / **Novel Defaults** / **Text AI** / **Illustrations & Auth** / **Data & Updates**) with configurable default metadata/prompts/word counts for new novels and stories, instant Light / Dark / System theme switching, Mincho / Gothic body font toggle, `Ctrl+MouseWheel` font zoom with safe bounds, independent horizontal/vertical paragraph indentation (non-destructive, no double-indentation, reflected in preview and exports), and saved resizable split panels.
- **4 Standalone Export Formats**: UTF-8 Plain Text, Markdown + Images, Aozora Bunko + Images (ruby, emphasis dots, headings, page breaks, dimensioned illustrations, captions), and HTML + Images (horizontal/vertical reading toggle).
- **Signed Auto-Updates**: RSA-PSS / SHA-256 verified GitHub Releases (`ruminar/AINovelGarden`) with read-only `--probe` validation and automatic rollback while preserving `data/`.

---

## License / ライセンス

Licensed under **GNU General Public License v3.0 only (`GPL-3.0-only`)**.  
本ソフトウェアは **GNU General Public License v3.0 only (`GPL-3.0-only`)** のもとで公開されています。詳細は [LICENSE](LICENSE) を参照してください。
