# 📖 AINovelGarden

[![License: GPL-3.0-only](https://img.shields.io/badge/License-GPL--3.0--only-blue.svg)](LICENSE)
[![Platform: Windows x64](https://img.shields.io/badge/Platform-Windows%20x64-0078D6.svg)](#動作環境)
[![Runtime: .NET 10 Desktop](https://img.shields.io/badge/.NET-10%20Desktop%20Runtime-512BD4.svg)](#動作環境)

**AINovelGarden** は、AIと相談しながら物語や登場人物、世界観、挿絵を育てて長編・連載小説を共同執筆するための Windows x64 向けポータブルデスクトップアプリ（**.NET 10 / WPF**）です。

Google AI Pro サブスクリプション枠を利用する **Antigravity CLI（`agy`）** を標準バックエンドとして採用し、無断で従量課金 API へ切り替えない安全な設計と、独自データベースを使わない汎用ファイル保存・青空文庫形式を含む 4 形式エクスポート、署名検証付き自動アップデートを備えています。

## 主な機能

1. **複数作品・章・エピソード管理 & AI共同執筆**
   - 複数の小説作品を独立して管理し、章（Chapter）・エピソード（Episode）単位で長編・連載を整理できます。
   - 大まかな展開メモや箇条書き指示から、ブログ記事風ではなく小説として自然な地の文・会話文・情景描写を生成します。
   - 本文の手動編集、選択箇所の部分修正、本文全体の修正、続きの執筆、過去エピソードの修正に対応しています。
   - **AI相談室（チャット）** で作品の設定資料を踏まえながら今後の展開や伏線回収を相談し、提案された展開メモをワンクリックで反映できます。
2. **作品単位の設定資料（Story Bible）管理 & 矛盾チェック**
   - 世界観・舞台設定、文体ルール、登場人物（容姿・性格・口調・能力・変化）、人物間の関係、固有設定（地名・施設・組織・魔法・道具・文化）、過去エピソードのあらすじ、重要な出来事・年表、未回収の伏線を体系的に管理できます。
   - AIが執筆中に新しく考案した人物・設定・伏線を **「AI新設定候補」** として自動抽出し、ワンクリックで正式な設定資料へ取り込めます。
   - 人間が設定を変更すると以降の AI 執筆へ即座に反映され、**「設定変更と過去本文の矛盾チェック」** で過去エピソードとの食い違いを検出し該当話へ移動できます。
3. **承認フロー付き Nano Banana 挿絵生成**
   - 本文と設定資料をもとに AI が挿絵内容と挿入位置（`{{ILLUSTRATION:id}}`）を提案します。
   - 作画指示を確認・修正し **「✅ 作画指示を承認する」** を押してから Nano Banana（既定: Antigravity CLI サブスクリプション枠）で生成します。
   - 作品ごと・登場人物ごとの参考画像・キャラクターシートを複数枚渡して生成でき、生成履歴（`v1`, `v2`, ...）の保持・切替・再生成・ローカル差し替えに対応します。
4. **アプリ不要の汎用ファイル保存 & 4形式エクスポート**
   - 本文は UTF-8 テキスト（`body.txt`）、設定資料は Markdown（`story-bible.md`）、挿絵は `images/` 配下の画像ファイルとして保存され、アプリがなくてもそのまま利用できます。
   - 単話または作品全体（全章・全話）を以下の 4 形式で書き出せます：
     - **プレーンテキスト（UTF-8）**
     - **Markdown ＋ 画像ファイル**
     - **青空文庫形式 ＋ 画像ファイル**（正式なルビ `｜漢字《かんじ》`・傍点・見出し・改ページ・挿絵 `［＃説明（images/..., 横W×縦H）入る］`・`［＃キャプション］` 注記対応）
     - **HTML ＋ 画像ファイル**（ルビ・挿絵・横書き/縦書き切替対応）
5. **パネル幅のドラッグ調整 & 保存**
   - 作品・エピソード一覧、執筆画面の AI 補助欄、設定資料の各一覧、挿絵管理、プレビュー・出力パネルなどの仕切りをドラッグまたはキーボードで調整でき、`data/config/settings.json` に保存・復元されます。
6. **サブスクリプション枠保護 & 専用 CLI 作業領域**
   - 未ログイン・クォータ上限・エラー時も無断で従量課金 API へ切り替えず、子プロセスから API キー環境変数を除外します。
   - `agy` の作業領域は常に `data/cli-workspace/<job>/` に隔離されます。
7. **署名検証・起動確認・自動復旧付きの自動アップデート**
   - `ruminar/AINovelGarden` 専用の署名鍵（RSA-PSS / SHA-256）で検証し、`--probe` 起動確認失敗時は自動で旧バージョンへ復旧します。`data/` 配下のユーザーデータは一切上書き・削除されません。

## 動作環境

- **OS**: Windows 10 / 11 (x64)
- **.NET ランタイム**: **.NET 10 Windows Desktop Runtime (x64)**（ランタイム非同梱 / Framework-dependent）
- **WebView2 Runtime**: Windows 11 は標準搭載（Windows 10 では Microsoft Edge WebView2 Runtime が必要）
- **Antigravity CLI (`agy`)**: Google AI Pro サブスクリプション枠での小説執筆・Nano Banana 挿絵生成に必要

## ポータブルディレクトリ構成

```text
<展開先フォルダ>/
├── AINovelGarden.exe             # 単一ファイル起動窓口（ランチャー / ランタイム非同梱）
├── README.md
├── LICENSE
├── app/
│   ├── versions/<version>/       # WPFアプリ本体・依存DLL・.package-files.json
│   └── update/                   # 更新状態 (installation.json)・作業領域
└── data/                         # ユーザーデータ領域（アップデートで保持）
    ├── config/
    │   ├── settings.json         # アプリ設定・パネル幅・自動更新設定
    │   └── secrets.dat           # DPAPI暗号化認証情報（従量API明示利用時のみ）
    ├── cli-workspace/            # Antigravity CLI (agy) 隔離作業領域
    ├── assets/                   # 参考画像・キャラクターシート
    ├── novels/
    │   └── <作品フォルダ>/
    │       ├── novel.json        # 作品メタデータ・設定資料・相談履歴
    │       ├── story-bible.md    # 設定資料（汎用Markdown）
    │       ├── episodes/<話>/
    │       │   ├── body.txt      # 小説本文（UTF-8）
    │       │   ├── episode.json  # あらすじ・挿絵枠・新設定候補
    │       │   ├── preview.html  # 統合プレビュー
    │       │   └── images/       # 挿絵画像履歴
    │       └── exports/          # 4形式の出力先 (plain / markdown / aozora / html)
    ├── logs/                     # エラーログ (crash.log)
    └── webview2/                 # WebView2 ポータブルプロファイル
```

## 開発・テスト・ビルド手順

```powershell
# ユニットテスト実行
dotnet test AINovelGarden.Tests/AINovelGarden.Tests.csproj -m:1
dotnet test AINovelGarden.Update.Tests/AINovelGarden.Update.Tests.csproj -m:1

# ローカルポータブルビルド（未署名・ランタイム非同梱）
.\build.ps1

# AINovelGarden 専用署名証明書の作成（初回のみ）
.\scripts\new-signing-cert.ps1

# 署名付き正式リリースビルド
.\build.ps1 -Distribution Release -SigningCertificate <AINovelGarden専用証明書のサムプリント>
```

## ライセンス

Licensed under **GNU General Public License v3.0 only (`GPL-3.0-only`)**.  
詳細は [LICENSE](LICENSE) を参照してください。
