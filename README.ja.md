<div align="center">

<img src="src/TranslateAssistant.Desktop/Assets/AppIcon.png" width="96" height="96" alt="TranslateAssistant" />

# TranslateAssistant

**PDF の閲覧、デュアルエンジンローカル OCR 校正、文書組版、用語管理、マルチプロバイダー AI 翻訳を一体化したクロスプラットフォームデスクトップワークベンチ。**

[English](README.md) | [简体中文](README.zh-CN.md) | **日本語** | [한국어](README.ko.md)

[![Release](https://img.shields.io/github/v/release/PraySoftware/TranslateAssistant?style=flat-square&label=Release)](https://github.com/PraySoftware/TranslateAssistant/releases)
[![Downloads](https://img.shields.io/github/downloads/PraySoftware/TranslateAssistant/total?style=flat-square&label=Downloads)](https://github.com/PraySoftware/TranslateAssistant/releases)
[![Platform](https://img.shields.io/badge/Platform-Windows%20%7C%20macOS%20%7C%20Linux-4a5568?style=flat-square)](#ダウンロードと初回起動)
[![.NET](https://img.shields.io/badge/.NET-10.0-512bd4?style=flat-square)](https://dotnet.microsoft.com/)
[![Avalonia](https://img.shields.io/badge/Avalonia-12-8b44ac?style=flat-square)](https://avaloniaui.net/)
[![License](https://img.shields.io/github/license/PraySoftware/TranslateAssistant?style=flat-square&label=License)](LICENSE)

</div>

---

## 概要

TranslateAssistant は、スキャン PDF やテキスト付き PDF の閲覧・OCR 校正・翻訳・組版をまとめて行えるクロスプラットフォームデスクトップツールです。ローカル環境で 2 つの OCR エンジンを並列実行して認識結果の差異を赤枠で可視化し、PDF ページと編集可能な文一覧を双方向に連動させます。原 PDF と分割表示で連携する文書組版ワークスペース（リフロー型 EPUB 3・ページ分割 PDF 出力対応）をはじめ、オフライン辞書（中・日・韓・英）、優先順位付きマルチプロバイダー AI 支援、一括処理対応の Pi Agent、6 ビュー言語分析、プロジェクト横断の用語ワークベンチ、内蔵 Git 連携を統合し、元の PDF とすべての作業データを持ち運び可能な `.taproj` ファイル 1 つに保存できます。

## 主な機能

### 翻訳・文書組版デュアルワークスペース
- **シームレスな作業切替**: 起動時は「翻訳」が開き、左上の「組版」から内蔵の文書組版ワークスペースへ各状態を保持したまま切り替えられます。`F8` で全画面編集と PDF 分割表示を切り替えます。
- **PDF からの直接挿入と一括取り込み**: 分割組版モードでは左側に原 PDF、右側に文書を表示します。テキストツール（`F2`）で PDF の文にホバーし、左クリックで確定済み原文、右クリックで確定済み訳文を挿入できます（`F6` で右端の文一覧プレビューを開閉）。画像ツール（`F3`）はドラッグで範囲スクリーンショットを挿入し、`Alt`（macOS は `Option`）を押しながらクリックすると PDF 内の独立画像を直接抽出します。長文の章は **文一覧から一括取り込み…** でページ範囲を指定し、訳文または対訳を 1 回の取り消し単位でまとめて挿入できます。
- **DOCX・プロジェクト文書・組版プリセット**: `.docx` を直接開閉できます（`.doc` / `.odt` の読み書きにはローカルの LibreOffice Writer が必要）。「組版 -> プロジェクト文書」で複数の文書を 1 つの `.taproj` プロジェクトに格納でき（ローカル上限: 1 文書 256 MiB、合計 512 MiB）、現在の文書を切り替えずに「選択した文書を出力」が可能です。フォント・段落・用紙・段組みを保存する **組版プリセット**、自動保存・バックアップ、右クリックからの編集／AI 補助にも対応しています。
- **EPUB 3・PDF 出力と印刷プレビュー**: リフロー型 EPUB 3（見出しスタイルから目次を自動生成、浮動画像は本文アンカーに追従）、ページ分割 PDF の出力、および印刷プレビュー（`Ctrl+P` / `Command+P`。Windows は関連付けられた PDF アプリ、macOS・Linux はシステム印刷を使用）に対応しています。

### デュアルエンジンローカル OCR と PDF テキスト層抽出
- **テキスト付き PDF の高速抽出**: テキスト層を持つ PDF は OCR を実行せず「テキスト層を抽出」で瞬時に文一覧を構築できます。スキャンページや文字化けページは自動判別され、OCR へ委ねられます。
- **クロス照合**: 中・日・英・韓の文書をローカルの 2 つの OCR エンジンでオンデマンド認識し、ページデータを外部に送信せず自動クロス照合を行えます。
- **差異の可視化**: 照合後に不一致の語句を PDF 上で赤枠強調し、文一覧で文字単位の差分（空白差は点記号で表示）を確認できます。原文を確定すると赤枠は消えます。
- **全体認識と複数枠の範囲 OCR**: 現在のページを優先してバックグラウンド処理する **PDF全体を認識**（300 / 600 DPI）と、認識漏れや行またぎの文を同一ページ上で複数枠まとめて認識する **範囲OCR**（`R`、最大 600 DPI、ワンクリック取り消し対応）を備えています。

### 双方向連動の文一覧と文の再構成
- **双方向ナビゲーションと連続キーボード翻訳**: PDF 上の文をクリックすると文一覧の該当項目が開き、文一覧からクリックすると PDF へ移動します。ページをまたぐ文は開始ページに属し、後続ページからクリックしても同じ項目を開きます。右側のインスペクターはドラッグで幅を調整・記憶でき、`Ctrl+Shift+Enter`（macOS は `Command+Shift+Enter`）または設定の自動移動により訳文確定と同時に次の未訳文へ移動できます。
- **分割と結合**: 原文確定済みの文はカーソル位置分割、句点分割、リアルタイムプレビュー付きの **正規表現で分割**（`S`）に対応。閲覧モードで `Ctrl`（macOS は `Command`）クリックまたはドラッグ範囲選択（非連続の文も選択可）をして Enter で読み順に結合（`Shift+S`）でき、再構成の取り消し（`Shift+Z`）も可能です。
- **レビュー・全文検索置換・サイドバー内蔵 QA チェック**: タグ付与、要確認マーク、削除と復元、テーマ配色に連動する OCR 枠表示（`B`）・ホバー訳文（`H`）・サムネイルフィルタ（`G`）に対応。`Ctrl+F`（macOS は `Command+F`）で全文の検索と一括置換（正規表現・一括アンドゥ対応）ができ、右サイドバーの **QA** タブまたは「ツール -> 翻訳 QA チェック…」からロック済み用語の未使用・未翻訳・未解消の OCR 差異・数値欠落・括弧／引用符の不一致をオフライン診断し、クリックで該当箇所へ移動できます。

### マルチプロバイダー AI 支援と Pi Agent
- **優先順位付き AI サービスと自動フォールバック**: 「ツール -> 設定… -> AI サービス」で **DeepSeek**、**Alibaba Cloud Bailian（百煉）**、カスタム **OpenAI 互換** または **Anthropic** サービスを追加・並び替えできます。エンドポイントと API キーを入力するとモデル一覧を自動取得して編集可能なドロップダウンに表示し、**接続テスト**にも対応。失敗時は優先順位に従って次のサービスへフォールバックし、**画像の送信を許可** がオフのサービスは画像タスクから除外されます（リモートは HTTPS 必須、ループバックは HTTP 可）。
- **資格情報保護と残高照会**: API キーと優先順位は OS のユーザー資格情報ストアに保存されます（DeepSeek は環境変数 `DEEPSEEK_API_KEY` も利用可）。「サービスを編集 -> 残高照会」から DeepSeek 残高を直接確認でき、百煉は専用の Alibaba Cloud RAM AccessKey でアカウント残高（[QueryAccountBalance](https://help.aliyun.com/zh/user-center/developer-reference/api-bssopenapi-2017-12-14-queryaccountbalance)）を照会できます。
- **AIで原文確認・AI翻訳・一括事前翻訳・参照コンテキスト**: **AIで原文確認**（`F2`）は選択範囲画像と 2 つの OCR 結果を送信して原文候補を提示し、**AI翻訳**（`F3`）は初回応答で 2 つ以上の訳案と解説を返します（DeepSeek は思考の深さをオフ・低・高・最高から設定可能、既定は高）。「ツール -> 一括事前翻訳（下書き）…」でページ範囲を指定し、文脈と用語集を踏まえた未確定の **AI 下書き** を生成して文一覧で精査・確定・破棄できます。ページ横断の参照コンテキスト（`C`）や会話履歴もプロジェクトに保存されます。
- **Pi Agent による一括処理**: 追加ランタイムの導入不要ですぐに利用できます。ストリーミングとツール呼び出し対応モデル（優先順または手動選択）、3 段階の権限モード（**チャットのみ**、**プロジェクト読み取り専用**、**レビュー後に編集**）、マルチモーダル添付（画像、PDF 1 ページ目、UTF-8 テキスト）に対応し、提案された一括変更をレビュー後に適用できます。

### オフライン辞書・言語分析・用語ワークベンチ
- **フローティング辞書検索（`D`）**: PDF 上の語句を囲んでテキスト層・既存 OCR・オンデマンド範囲 OCR で検索します。初回検索時に辞書データを取得し、以降はオフラインで利用可能です（中→英、英→中、日→英、韓→中）。
- **6 ビュー言語分析（`F6`）**: 形態素（語義詳細の先頭行に中国語訳を固定表示）・句構造・依存構造・意味・修辞・原文／訳文アライメントの 6 ビューを提供。語義ロック、代替構文木生成、オンデマンドのローカル CJK 分かち書きに対応します。
- **プロジェクト横断の用語ワークベンチ（`F5`）**: フルブリード 3 ペイン仮想化リストで全ページ・現在ページ・任意ページ範囲（例: `1-5, 8`）から中・日・韓・英の用語を抽出（AI 高度判定と訳語下書き生成に対応）。用例ハイライトと文単位ジャンプ、一括確定／ロック／除外／統合、カスタム **概念分類**、**言語別の訳語**（`Ctrl+S` で保存）、JSON / CSV / TSV インポート／エクスポートに加え、辞書検索や文の右クリックから即座に用語追加できます。確定・ロック済みの用語は AI翻訳・Pi Agent・言語分析・韓国語分かち書きと自動連携します。

### ポータブルプロジェクト、注釈、Git 連携
- **単一 `.taproj` アーカイブ**: 読み取り専用で取り込んだ元 PDF、デュアルエンジン OCR、確定済み原文・訳文、内蔵組版文書、テキスト・ペン注釈、用語集、AI 会話、表示状態を 1 つのポータブルファイルに保存します。
- **プロジェクト全体のアンドゥと多形式エクスポート**: `Ctrl+Z`（macOS は `Command+Z`）で操作順に元に戻せ、確定済み訳文をページ範囲指定で訳文 TXT・対訳 TXT・対訳 Markdown・訳文 Markdown（ページ見出し付き可）として出力できます。
- **内蔵 Gitワークスペース（`Y`）**: プロジェクト横の `<ファイル名>.taproj.git` リポジトリで差分表示・複数行コミット・ブランチ作成／切替／マージ・非破壊復元を行えます。ページ／項目単位の JSON と個別 DOCX に分けて保存するため重複しない変更は自動マージされます（Git 同期上限: 1 ファイル 32 MiB、作業ツリー 384 MiB）。HTTPS の PDF リンク添付と SHA-256 フィンガープリント検証付きの Git インポートに対応しています。

### アイケア閲覧、テーマ、多言語 UI、診断とアップデート
- **全体アイケア用紙モードとコンテンツ認識型アダプティブダークモード**: **オリジナル**・**セピア**・**ソフトダーク**・**ナイト**の 4 種類の用紙外観を PDF リーダー・分割対照 PDF・サムネイル・組版エディターに一括適用できます（表示専用のため元文書や出力結果には影響しません）。ナイトモードは AI モデルを使わずに文字・背景・図形・写真領域を自動判別し、色相を保った明度マッピングで落ち着いた暗色表示を行いつつ、挿絵や写真の自然な色彩と階調を保ちます。
- **快適な閲覧操作と画面モーション**: ページ端スクロールでの自動ページ送り、上部バーの未保存表示と全書翻訳進捗バー、方向連動のページ切り替え・ワークスペース共有軸遷移・パネル表示モーションを備え、設定から「画面のアニメーションを減らす」をいつでも切り替えられます。
- **テーマのカスタマイズと設定検索**: 「ツール -> 設定…」の左欄から機能やショートカットを検索可能。**テーマカラー** ではデフォルト・青玉・菖蒲・陶土のプリセットを切り替え、ライト／ダーク双方の RGB・16 進数色値を編集してプリセット保存でき、翻訳・組版の両ワークスペースに反映されます。
- **4 言語インターフェースとオフラインガイド**: 簡体字中国語・日本語・韓国語・英語・システム設定に追従を切り替え可能。検索可能なオフライン **ユーザーガイド**（`F4`）と全操作のショートカットカスタマイズ（`F1`）を備えています。
- **診断ログとアップデート**: **アプリログ**（トレース ID・ローカルローテーション・JSONL 出力。本文・プロンプト・API キー・リモート URL は記録しません）と **OCR ログ**（TXT 出力）を内蔵。安定版アップデートチェックと並列分割 SHA-256 検証ダウンロードに対応しています（Windows はアプリ内自動更新、macOS・Linux は直接ダウンロード）。

---

## ダウンロードと初回起動

[GitHub Releases](https://github.com/PraySoftware/TranslateAssistant/releases) では、各プラットフォーム向けに 2 種類のパッケージを提供しています。リリースタグ（`<tag>`）と下表のプラットフォーム識別子（`<rid>`）に合うファイルをダウンロードし、`SHA256SUMS.txt` で整合性を確認してください。

- **自己完結型**（`TranslateAssistant-<tag>-<rid>.zip`）は .NET ランタイムを同梱しているため、展開後すぐに起動できます。
- **フレームワーク依存型**（`TranslateAssistant-<tag>-<rid>-framework-dependent.zip`）はファイルサイズが小さく、アプリのアーキテクチャに対応する .NET 10 Runtime をあらかじめインストールしておく必要があります。

アプリ内の自動更新機能は、端末に互換性のあるランタイムがインストールされているか確認します。見つかった場合はフレームワーク依存型を優先してダウンロードし、見つからない場合は自己完結型を自動でダウンロードします。

| プラットフォーム | 起動ファイル | PaddleOCR デバイス | Surya OCR デバイス | 備考 |
| --- | --- | --- | --- | --- |
| **Windows x64**（`win-x64`） | `TranslateAssistant.Desktop.exe` | CPU / DirectML（ONNX Runtime） | CPU | 初回セットアップ前に OCR データ保存先を選択可能。DirectML に別途 CUDA 導入は不要です。 |
| **macOS Apple Silicon**（`osx-arm64`） | `TranslateAssistant.app` | CPU | CPU / Metal | Apple Silicon で署名・検証済み。リリースノートにアドホック署名とある場合は、`SHA256SUMS.txt` 確認後に [Apple の公式手順](https://support.apple.com/ja-jp/102445) を参照してください。 |
| **Linux x64**（`linux-x64`） | `./TranslateAssistant.Desktop` | CPU | CPU | Ubuntu 24.04 x86_64（glibc、X11 / XWayland）で検証済み。どちらのパッケージにも PDFium と Pi Agent 用の Node.js を同梱しています。 |

### 即時起動とオンデマンド OCR セットアップ
- 起動後は OCR のダウンロードを待たずにメインワークスペースへ即座に入れます。空の状態ではクイックガイドカードを表示し、`.pdf`・`.taproj`・`.docx`・`.doc`・`.odt` のドラッグ＆ドロップにも対応しています。
- PaddleOCR（PP-OCRv5 サーバーモデル＋約 14 MB 韓国語専用認識モデル）と Surya OCR はそれぞれ独立してオンデマンド構築され、初めて OCR または Surya 照合を実行した際に `uv` 経由で独立 Python 3.12 環境とモデルを準備・キャッシュします。
- Surya のモデル重みは合計約 **1.71 GB** で、並列分割ダウンロードと中断後のキャッシュ再開に対応しています。
- GPU アクセラレーションは**設定**で有効化でき、利用できない場合は自動で CPU にフォールバックします。各エンジンの状態は「設定 -> OCR ランタイム」で確認できます。
- Surya モデル重みには上流ライセンスが適用されます。詳細は [Surya v0.14.7](https://github.com/datalab-to/surya/tree/v0.14.7) を参照してください。

---

## 基本ワークフロー

1. **ドキュメントを開く**: **開く**から `.pdf` または `.taproj` を選択します。`Ctrl`（macOS は `Command`）+ ホイールでポインター位置を中心にズーム、`G` でサムネイルを開けます。
2. **OCR を実行**: 「ツール -> 設定… -> OCR」で言語・解像度（300 / 600 DPI）・Surya 照合を設定し、**PDF全体を認識**または **範囲OCR**（`R`）を実行します。
3. **校正と再構成**: PDF または **文一覧** の項目を選択し、2 つの OCR 候補を比較して修正します。必要に応じて **文を分割**（`S`）や結合（`Shift+S`）を行い、`Ctrl+Enter`（macOS は `Command+Enter`）で確定します。
4. **辞書・分析・翻訳**: **辞書検索**（`D`）、**言語分析**（`F6`）、**用語ワークベンチ**、**AIで原文確認**（`F2`）、**AI翻訳**（`F3`）、**Pi Agent**（`A`）で訳文を確定します。
5. **組版と出力**: **組版**ワークスペースへ切り替え、左側の PDF から確定済みテキスト（`F2`）や画像（`F3`）を挿入し、**プロジェクト文書**または DOCX に保存して EPUB 3・ページ分割 PDF・UTF-8 テキストを出力します。
6. **Git 同期**: 「ツール -> Gitワークスペース」（`Y`）でコミット・ブランチ管理・リモート同期を行い、共同作業者のプロジェクトは「ファイル -> Gitからプロジェクトをインポート…」で取り込みます。

手順付きのオフライン解説は、アプリ内の「ヘルプ -> ユーザーガイド」（`F4`）からいつでも参照できます。

<details>
<summary>主なデフォルトショートカット</summary>

| 操作 | ショートカット | 操作 | ショートカット |
| --- | --- | --- | --- |
| 閲覧モード | `V` | 文を分割 | `S` |
| 範囲OCR | `R` | 文を結合 | `Shift+S` |
| 辞書検索 | `D` | 再構成を取り消す | `Shift+Z` |
| テキスト注釈 | `T` | 要確認マーク | `W` |
| ペン注釈 | `P` | 項目を削除 | `X` |
| クイック確定（入力欄外） | `E` | AI コンテキスト選択 | `C` |
| 編集中の欄を確定 | `Ctrl+Enter` / `Cmd+Enter` | 確定して次の未訳文へ | `Ctrl+Shift+Enter` / `Cmd+Shift+Enter` |
| ページナビゲーション | `G` | OCR 枠の表示切替 | `B` |
| ホバー訳文の表示切替 | `H` | AIで原文確認 / 組版テキストツール | `F2` |
| AI翻訳 / 組版画像ツール | `F3` | AI 会話履歴 | `J` |
| Pi Agent | `A` | 言語分析 / 組版右端アウトライン | `F6` |
| 全画面編集 / PDF 分割切替 | `F8` | Gitワークスペース | `Y` |
| 検索と置換（リーダー） | `Ctrl+F` / `Cmd+F` | 翻訳 QA チェック | `Q` |
| 用語ワークベンチ | `F5` | 翻訳／組版ワークスペース切替 | `F7` |
| プロジェクトのアンドゥ | `Ctrl+Z` / `Cmd+Z` | ショートカット一覧 | `F1` |
| ユーザーガイド | `F4` | 前のページ / 次のページ | `Page Up` / `Page Down` |

すべてのショートカットは「ヘルプ -> ショートカット」（`F1`）またはステータスバーから確認・変更・初期化できます。

</details>

---

## オフライン辞書とローカル形態素解析

| 機能 | 対象言語 | データソース / コンポーネント | 詳細・ライセンス |
| --- | --- | --- | --- |
| **オフライン辞書** | 中→英、英→中、日→英、韓→中 | CC-CEDICT、ECDICT、JMdict（EDRDG）、KRDICT | [docs/dictionary-data.md](docs/dictionary-data.md) |
| **ローカル CJK 分かち書き** | 中国語、日本語、韓国語 | `jieba`、`SudachiPy` + `SudachiDict core`、`kiwipiepy` | [docs/CJK-NLP.md](docs/CJK-NLP.md) |

辞書パック（ローカル SQLite インデックスを構築）とローカル CJK 形態素解析ツールはインストーラーには同梱されず、初回利用時にオンデマンドで取得・キャッシュされ、以降はオフラインで動作します。

---

## ソースからのビルド

.NET 10、Avalonia 12、PDFium、ProEdit（`ProEdit.Word.Avalonia` / `ProEdit.OpenXml`）を基盤とし、独立した Python OCR/NLP ワーカーと Node.js Pi Agent サイドカーを組み合わせて構成されています。

### 前提条件
- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- [Node.js](https://nodejs.org/) `>= 22.19.0`（`agent/` の Pi Agent 依存関係をインストールする場合）

### テストと実行

```sh
dotnet test TranslateAssistant.slnx
dotnet run --project src/TranslateAssistant.Desktop
```

Pi Agent の Node 依存関係をローカルに導入する場合：

```sh
npm ci --prefix agent --omit=dev
```

### パッケージの発行

対象のプラットフォームに合うコマンドを選択してください。`--self-contained` は .NET ランタイムをアプリに同梱し、`--no-self-contained` は実行環境にインストール済みのランタイムを使用します。

```sh
# 自己完結型
dotnet publish src/TranslateAssistant.Desktop -c Release -r win-x64 --self-contained -o artifacts/win-x64
dotnet publish src/TranslateAssistant.Desktop -c Release -r osx-arm64 --self-contained -o artifacts/osx-arm64
dotnet publish src/TranslateAssistant.Desktop -c Release -r linux-x64 --self-contained -o artifacts/linux-x64

# フレームワーク依存型
dotnet publish src/TranslateAssistant.Desktop -c Release -r win-x64 --no-self-contained -o artifacts/win-x64-framework-dependent
dotnet publish src/TranslateAssistant.Desktop -c Release -r osx-arm64 --no-self-contained -o artifacts/osx-arm64-framework-dependent
dotnet publish src/TranslateAssistant.Desktop -c Release -r linux-x64 --no-self-contained -o artifacts/linux-x64-framework-dependent
```

<details>
<summary>開発用環境変数</summary>

| 環境変数 | 説明 |
| --- | --- |
| `TRANSLATE_ASSISTANT_PYTHON` | PaddleOCR で使用する既存の Python インタープリターパス。 |
| `TRANSLATE_ASSISTANT_SURYA_PYTHON` | Surya OCR で使用する既存の Python インタープリターパス。 |
| `TRANSLATE_ASSISTANT_OCR_MODELS` | ローカルの PaddleOCR モデル格納ディレクトリ（`PP-OCRv5_server_det`、`PP-OCRv5_server_rec`、`korean_PP-OCRv5_mobile_rec`。ONNX 版は末尾に `_onnx` を付与）。 |
| `MODEL_CACHE_DIR` | Surya OCR モデル重みのキャッシュディレクトリ。 |
| `DEEPSEEK_API_KEY` | AI サービス設定で DeepSeek キーが空の場合に使用される環境変数。 |

</details>

---

## ドキュメントとライセンス

- **プロジェクトライセンス**: [GNU General Public License v3.0](LICENSE) の下で公開されています。
- **内蔵 ProEdit コラボレーションモジュール**: [third_party/ProEdit.Collaboration.Editor/LICENSE](third_party/ProEdit.Collaboration.Editor/LICENSE)（MIT ライセンス）。
- **オフライン辞書データとライセンス**: [docs/dictionary-data.md](docs/dictionary-data.md)（[JMdict ドキュメント](docs/EDRDG/JMdict-EDRDG-documentation.txt) および [EDRDG ライセンス](docs/EDRDG/JMdict-EDRDG-licence.txt) を含む）。
- **ローカル CJK NLP コンポーネントと通知**: [docs/CJK-NLP.md](docs/CJK-NLP.md) および [ocr/CJK-NLP-NOTICES.txt](ocr/CJK-NLP-NOTICES.txt)。
- **上流 OCR モデル**: [PaddleOCR PP-OCRv5](https://www.paddleocr.ai/latest/en/version3.x/pipeline_usage/OCR.html)、[韓国語 PP-OCRv5 認識モデル](https://huggingface.co/PaddlePaddle/korean_PP-OCRv5_mobile_rec)、[Surya v0.14.7](https://github.com/datalab-to/surya/tree/v0.14.7)。
