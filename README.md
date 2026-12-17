<div align="center">

<img src="src/TranslateAssistant.Desktop/Assets/AppIcon.png" width="96" height="96" alt="TranslateAssistant" />

# TranslateAssistant

**Cross-platform desktop workbench for PDF reading, dual-engine local OCR proofreading, document typesetting, terminology management, and multi-provider AI translation.**

**English** | [简体中文](README.zh-CN.md) | [日本語](README.ja.md) | [한국어](README.ko.md)

[![Release](https://img.shields.io/github/v/release/PraySoftware/TranslateAssistant?style=flat-square&label=Release)](https://github.com/PraySoftware/TranslateAssistant/releases)
[![Downloads](https://img.shields.io/github/downloads/PraySoftware/TranslateAssistant/total?style=flat-square&label=Downloads)](https://github.com/PraySoftware/TranslateAssistant/releases)
[![Platform](https://img.shields.io/badge/Platform-Windows%20%7C%20macOS%20%7C%20Linux-4a5568?style=flat-square)](#download-and-first-launch)
[![.NET](https://img.shields.io/badge/.NET-10.0-512bd4?style=flat-square)](https://dotnet.microsoft.com/)
[![Avalonia](https://img.shields.io/badge/Avalonia-12-8b44ac?style=flat-square)](https://avaloniaui.net/)
[![License](https://img.shields.io/github/license/PraySoftware/TranslateAssistant?style=flat-square&label=License)](LICENSE)

</div>

---

## Overview

TranslateAssistant is a cross-platform desktop application for reading, proofreading, translating, and typesetting scanned or text-based PDFs. It runs two local OCR engines side by side to highlight recognition discrepancies, links PDF regions bidirectionally with an editable sentence outline, and includes a split-pane document typesetting workspace capable of exporting reflowable EPUB 3 and print-ready PDF. Together with offline CJK/English dictionaries, multi-provider AI assistance, a batch-capable Pi Agent, six-view linguistic analysis, a project-wide glossary, and built-in Git collaboration, everything is packaged alongside the original PDF inside a single portable `.taproj` project file.

## Key Features

### Translation & Document Typesetting Workspaces
- **Dual Workspaces**: Switch seamlessly between **Translation** and **Typesetting** while preserving state in both. Toggle between side-by-side PDF reference and full-window editing with `F8`.
- **Direct PDF-to-Document Insertion & Batch Import**: In split typesetting mode, use the Text tool (`F2`) to hover-highlight PDF sentences—left-click inserts confirmed source text, right-click inserts confirmed translation (`F6` toggles the edge outline preview). Use the Image tool (`F3`) to drag-crop screenshots, or hold `Alt` (`Option` on macOS) and click to extract embedded PDF images directly. For long chapters, use **Batch import from outline** to insert confirmed translations or bilingual pairs by page range in a single undoable step.
- **DOCX, Project Documents & Presets**: Open and save `.docx` natively (reading and writing `.doc` / `.odt` uses a local LibreOffice Writer installation). Embed multiple document versions inside one `.taproj` project under **Typesetting -> Project documents** (up to 256 MiB per document, 512 MiB total locally), export any version without switching the active document, save **Layout presets** (fonts, paragraphs, page setup, columns), and use autosave, backups, and right-click editing/AI commands.
- **EPUB 3, PDF & Print Preview**: Export reflowable EPUB 3 (table of contents generated from heading styles, floating images anchored to body text), paginated PDF, or open Print Preview (`Ctrl+P` / `Command+P`; Windows uses the associated PDF viewer, macOS and Linux use system printing).

### Dual-Engine Local OCR & Native PDF Text Layer
- **Native Text Layer Extraction**: For text-based PDFs, extract the native text layer directly into the sentence outline in milliseconds without running OCR; scanned or garbled pages are detected automatically and left for OCR.
- **Cross-Comparison**: Runs two local OCR engines on demand for Chinese, Japanese, English, and Korean pages, keeping your files completely on-device with optional cross-comparison.
- **Discrepancy Visualization**: Marks mismatched words in red on the PDF page and shows character-level diffs (with dot markers for whitespace differences) in the sentence outline. Confirming source text clears the red highlight.
- **Whole-Document & Multi-Box Region OCR**: Prioritizes the current page and processes remaining pages in the background (300 / 600 DPI). Use **Region OCR** (`R`, up to 600 DPI) to draw multiple boxes on one page for missed lines or cross-line sentences, with one-click undo.

### Bidirectional Sentence Outline & Restructuring
- **Two-Way Navigation & Continuous Keyboard Flow**: Clicking a sentence on the PDF expands its outline entry and vice versa; cross-page sentences live on their starting page and remain clickable from continuation pages. The right-hand inspector width can be dragged and remembered across sessions; press `Ctrl+Shift+Enter` (`Command+Shift+Enter` on macOS), or enable auto-advance in Settings, to confirm a translation and jump straight to the next untranslated sentence.
- **Split & Merge**: Split confirmed sentences at the cursor, at periods, or via **Split with regex** with live preview (`S`); Ctrl/Command-click or marquee-select multiple (including non-adjacent) sentences to merge in reading order (`Shift+S`), with undo support (`Shift+Z`).
- **Review, Find & Replace, and Docked QA**: Tag entries, mark items for review, soft-delete and restore entries, toggle theme-reactive OCR bounding boxes (`B`) or hover translations (`H`), and filter pages from the thumbnail navigator (`G`). Press `Ctrl+F` (`Command+F` on macOS) for project-wide find and replace (supporting regex and single-step batch undo), or use the docked **QA** tab in the right-hand inspector (or **Tools -> Translation QA**) to check missing locked terms, empty translations, unresolved OCR discrepancies, missing numbers, and unbalanced brackets offline.

### Multi-Provider AI Assistance & Pi Agent
- **Prioritized AI Providers**: Configure and reorder **DeepSeek**, **Alibaba Cloud Bailian**, and custom **OpenAI-compatible** or **Anthropic** services in **Tools -> Settings -> AI providers**. Automatically loads available models into an editable dropdown, supports **Test connection**, falls back down the priority chain on failure, and skips image tasks for providers without **Allow sending images**. Remote endpoints require HTTPS; local loopback addresses allow HTTP.
- **Secure Credentials & Balance Check**: Stores API keys and provider ordering in your OS user credential store (DeepSeek also supports the `DEEPSEEK_API_KEY` environment variable). Check DeepSeek balance directly, or query Bailian account balance with dedicated Alibaba Cloud RAM AccessKeys ([QueryAccountBalance](https://help.aliyun.com/zh/user-center/developer-reference/api-bssopenapi-2017-12-14-queryaccountbalance)).
- **AI Review, AI Translation, Batch Pre-Translation & Reference Context**: **AI Review** (`F2`) sends cropped page images and both OCR outputs to verify source text; **AI Translation** (`F3`) provides at least two translation candidates with explanations (DeepSeek supports configurable thinking effort: `Off`, `Low`, `High`, `Max`, default `High`). Use **Tools -> Batch pre-translation (draft)** to generate unconfirmed **AI Draft** entries across a page range (with context and glossary terms) that you can review, confirm, or discard, or pick cross-page reference sentences (`C`) with full conversation history saved in the project.
- **Pi Agent**: Ready out of the box with no extra runtime installation required. Supports streaming/tool-calling models (by provider priority or manual choice), three permission levels (**Chat only**, **Read-only project**, **Review before edit**), multimodal attachments (images, PDF first page, UTF-8 text), and staged batch proposals reviewed before applying.

### Offline Dictionary, Linguistic Analysis & Terminology Workbench
- **Floating Lookup (`D`)**: Box-select words or phrases on the PDF using the text layer, existing OCR, or on-demand region OCR. Dictionaries download on first use and work fully offline afterward (`zh -> en`, `en -> zh`, `ja -> en`, `ko -> zh`).
- **Six-View Language Analysis (`F6`)**: Inspect Morphology (with Chinese meaning pinned to the top row), Constituency Syntax, Dependency, Semantics, Rhetoric, and Source-Target Alignment. Supports sense locking, alternative parse trees, and on-demand local CJK tokenization.
- **Project-Wide Terminology Workbench (`F5`)**: Full-bleed three-pane virtualized workspace for scanning Chinese, Japanese, Korean, and English terms across the whole book, current page, or custom page ranges (e.g., `1-5, 8`), with optional AI review and draft translation suggestions, highlighted occurrence excerpts with sentence jump, batch accept/lock/exclude/merge, custom classifications, **Translations by language** (`Ctrl+S`), JSON / CSV / TSV import & export, and one-click add-to-terminology from dictionary lookup or sentence context menus. Confirmed/locked terms automatically feed into AI Translation, Pi Agent, Language Analysis, and Korean tokenization.

### Portable Projects, Annotations & Git Collaboration
- **Portable `.taproj` Archive**: Packs the untouched original PDF (imported read-only), dual-engine OCR data, confirmed originals/translations, embedded Word documents, text/ink annotations, glossary, conversations, and view state into one portable file.
- **Project-Wide Undo & Multi-Format Export**: Press `Ctrl+Z` (`Command+Z` on macOS) to undo project edits in sequence; export confirmed translations by page range as plain text (`.txt`), bilingual text (`.txt`), bilingual Markdown (`.md`), or translation-only Markdown (`.md`), with optional page headings.
- **Built-In Git Workspace (`Y`)**: Manages a companion `<name>.taproj.git` repository with diffs, multi-line commits, local/remote branches, merges, and non-destructive history restore. Splits project data into per-page/per-entry JSON and stores embedded documents as individual DOCX files for independent merging (Git sync limits: 32 MiB per file, 384 MiB worktree). Supports attaching an HTTPS PDF URL and verifying SHA-256 fingerprints and page counts on **Import Project from Git**.

### Eye-Care Reading, Themes, Localization & Diagnostics
- **Global Eye-Care Paper Modes & Content-Aware Adaptive Dark Mode**: Choose between **Original**, **Sepia**, **Dimmed**, and **Night** paper appearance across the PDF reader, split-pane reference PDF, thumbnails, and typesetting editor (display-only, never altering source documents or exports). Night mode analyzes text, background, graphics, and photo regions locally without AI models, applying hue-preserving lightness mapping for comfortable dark reading while keeping illustrations and photos natural.
- **Reading Ergonomics & Interface Motion**: Supports edge-scroll page turning, top-bar unsaved status and book-wide translation progress indicators, and smooth directional page turns, workspace shared-axis transitions, and panel/overlay motion, with a **Reduce interface motion** toggle in Settings.
- **Customizable Themes & Searchable Settings**: Search features or shortcuts in **Tools -> Settings**; switch between Default, Jade, Iris, and Terracotta palettes, customize light and dark RGB/hex swatches, and save custom theme presets across both Translation and Typesetting workspaces.
- **Four Interface Languages**: Simplified Chinese, Japanese, Korean, English, or Follow System, with a built-in searchable offline **User Guide** (`F4`) and fully customizable shortcuts (`F1`).
- **Diagnostics & Updates**: Built-in **App Log** (trace IDs, local rotation, JSONL export; never logs text, prompts, API keys, or remote URLs) and **OCR Log** (TXT export). Reliable stable release checks with parallel SHA-256 verified downloads (in-app auto-installer on Windows; direct package download on macOS and Linux).

---

## Download and First Launch

[GitHub Releases](https://github.com/PraySoftware/TranslateAssistant/releases) offers two archives for each platform. Match the release tag (`<tag>`) and platform identifier (`<rid>`, listed below) in the filename, then verify the download against `SHA256SUMS.txt`.

- The **self-contained** archive (`TranslateAssistant-<tag>-<rid>.zip`) includes the .NET runtime. Extract it and launch the app.
- The **framework-dependent** archive (`TranslateAssistant-<tag>-<rid>-framework-dependent.zip`) is smaller. It requires a local installation of the .NET 10 Runtime that matches the app's architecture.

The in-app updater checks for a compatible runtime on your machine. If it finds one, it prefers the framework-dependent archive. Otherwise, it automatically downloads the self-contained archive.

| Platform | Entry Point | PaddleOCR Device | Surya OCR Device | Notes |
| --- | --- | --- | --- | --- |
| **Windows x64** (`win-x64`) | `TranslateAssistant.Desktop.exe` | CPU / DirectML (ONNX Runtime) | CPU | Choose a custom OCR data directory before setup; DirectML requires no separate CUDA install. |
| **macOS Apple Silicon** (`osx-arm64`) | `TranslateAssistant.app` | CPU | CPU / Metal | Signed and verified on Apple Silicon. If marked ad-hoc signed in release notes, verify `SHA256SUMS.txt` and follow [Apple's guide](https://support.apple.com/en-us/102445). |
| **Linux x64** (`linux-x64`) | `./TranslateAssistant.Desktop` | CPU | CPU | Verified on Ubuntu 24.04 x86_64 (glibc desktop via X11 or XWayland). Both archives include PDFium and Node.js for Pi Agent. |

### Instant Launch & On-Demand OCR Setup
- The application opens straight into the main workspace with an onboarding card and drag-and-drop support (`.pdf`, `.taproj`, `.docx`, `.doc`, `.odt`)—no upfront wait for OCR downloads.
- PaddleOCR (PP-OCRv5 server models plus a ~14 MB Korean recognition model) and Surya OCR are provisioned independently on demand in isolated Python 3.12 environments (via `uv`) the first time you run OCR or Surya comparison, and cached locally afterward.
- Surya model weights total approximately **1.71 GB** and support parallel segmented downloads with resume from cached segments after interruption.
- GPU acceleration can be enabled in **Settings** and falls back automatically to CPU if unavailable. Active devices (or on-demand status before first use) are shown in **Settings -> OCR Runtime**.
- Surya weights are governed by upstream license terms; see [Surya v0.14.7](https://github.com/datalab-to/surya/tree/v0.14.7).

---

## Quick Start Workflow

1. **Open a Document**: Click **Open** to load a `.pdf` or `.taproj` archive. Hold `Ctrl` (`Command` on macOS) + scroll wheel to zoom at the cursor, or press `G` for thumbnail navigation.
2. **Run OCR**: Configure OCR language, resolution (300 / 600 DPI), and Surya comparison in **Tools -> Settings -> OCR**, then click **Run OCR on PDF** or use **Region OCR** (`R`) for missed regions.
3. **Proofread & Restructure**: Click highlighted sentences on the PDF or **Sentence Outline**, compare both OCR candidates, split (`S`) or merge (`Shift+S`) as needed, and confirm source text (`Ctrl+Enter` / `Command+Enter`).
4. **Translate & Analyze**: Use **Look up** (`D`), **Language analysis** (`F6`), **Terminology Workbench**, **AI Review** (`F2`), **AI Translation** (`F3`), or **Pi Agent** (`A`) to draft and confirm translations.
5. **Typeset & Publish**: Switch to **Typesetting**, insert confirmed text (`F2`) and figures (`F3`) from the side-by-side PDF, save into **Project documents** or `.docx`, and export EPUB 3, paginated PDF, or UTF-8 text.
6. **Sync via Git**: Open **Tools -> Git Workspace** (`Y`) to commit, branch, and synchronize with a remote repository, or load a collaborator's work via **File -> Import Project from Git**.

For detailed offline walkthroughs, open **Help -> User Guide** (`F4`) inside the application.

<details>
<summary>Default Keyboard Shortcuts</summary>

| Action | Shortcut | Action | Shortcut |
| --- | --- | --- | --- |
| Browse mode | `V` | Split sentence | `S` |
| Region OCR | `R` | Merge sentences | `Shift+S` |
| Look up (dictionary) | `D` | Undo restructure | `Shift+Z` |
| Text annotation | `T` | Mark for review | `W` |
| Ink annotation | `P` | Delete entry | `X` |
| Quick confirm (outside editor) | `E` | Select AI context | `C` |
| Confirm active field | `Ctrl+Enter` / `Cmd+Enter` | Confirm & next untranslated | `Ctrl+Shift+Enter` / `Cmd+Shift+Enter` |
| Page navigation | `G` | Toggle OCR bounds | `B` |
| Toggle hover translation | `H` | AI Review / Typesetting Text tool | `F2` |
| AI Translation / Typesetting Image tool | `F3` | Conversation history | `J` |
| Pi Agent | `A` | Language analysis / Edge outline | `F6` |
| Full-window / Split typesetting | `F8` | Git Workspace | `Y` |
| Find & Replace (Reader) | `Ctrl+F` / `Cmd+F` | Translation QA | `Q` |
| Terminology Workbench | `F5` | Switch Translation / Typesetting | `F7` |
| Project undo | `Ctrl+Z` / `Cmd+Z` | Shortcuts reference | `F1` |
| User Guide | `F4` | Previous / Next page | `Page Up` / `Page Down` |

All shortcuts can be inspected, customized, cleared, or reset in **Help -> Shortcuts** (`F1`) or the status bar.

</details>

---

## Offline Data & Tokenizers

| Feature | Languages | Data Sources / Components | Details & Licenses |
| --- | --- | --- | --- |
| **Offline Dictionary** | `zh -> en`, `en -> zh`, `ja -> en`, `ko -> zh` | CC-CEDICT, ECDICT, JMdict (EDRDG), KRDICT | [docs/dictionary-data.md](docs/dictionary-data.md) |
| **Local CJK NLP** | Chinese, Japanese, Korean | `jieba`, `SudachiPy` + `SudachiDict core`, `kiwipiepy` | [docs/CJK-NLP.md](docs/CJK-NLP.md) |

Both dictionary packs (indexed locally in SQLite) and local CJK tokenizers are downloaded on demand on first use rather than bundled in the installer, and work offline once initialized.

---

## Build from Source

Built with .NET 10, Avalonia 12, PDFium, and ProEdit (`ProEdit.Word.Avalonia` / `ProEdit.OpenXml`), with Python OCR/NLP workers and a Node.js Pi Agent sidecar.

### Prerequisites
- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- [Node.js](https://nodejs.org/) `>= 22.19.0` (required only for installing Pi Agent dependencies under `agent/`)

### Test and Run

```sh
dotnet test TranslateAssistant.slnx
dotnet run --project src/TranslateAssistant.Desktop
```

To install Pi Agent Node dependencies locally:

```sh
npm ci --prefix agent --omit=dev
```

### Publish

Choose the command for your target platform. `--self-contained` bundles the .NET runtime with the app. `--no-self-contained` uses the runtime installed on the target machine.

```sh
# Self-contained
dotnet publish src/TranslateAssistant.Desktop -c Release -r win-x64 --self-contained -o artifacts/win-x64
dotnet publish src/TranslateAssistant.Desktop -c Release -r osx-arm64 --self-contained -o artifacts/osx-arm64
dotnet publish src/TranslateAssistant.Desktop -c Release -r linux-x64 --self-contained -o artifacts/linux-x64

# Framework-dependent
dotnet publish src/TranslateAssistant.Desktop -c Release -r win-x64 --no-self-contained -o artifacts/win-x64-framework-dependent
dotnet publish src/TranslateAssistant.Desktop -c Release -r osx-arm64 --no-self-contained -o artifacts/osx-arm64-framework-dependent
dotnet publish src/TranslateAssistant.Desktop -c Release -r linux-x64 --no-self-contained -o artifacts/linux-x64-framework-dependent
```

<details>
<summary>Development Environment Variables</summary>

| Variable | Purpose |
| --- | --- |
| `TRANSLATE_ASSISTANT_PYTHON` | Path to an existing Python interpreter for PaddleOCR. |
| `TRANSLATE_ASSISTANT_SURYA_PYTHON` | Path to an existing Python interpreter for Surya OCR. |
| `TRANSLATE_ASSISTANT_OCR_MODELS` | Directory containing local PaddleOCR models (`PP-OCRv5_server_det`, `PP-OCRv5_server_rec`, `korean_PP-OCRv5_mobile_rec`; append `_onnx` for ONNX models). |
| `MODEL_CACHE_DIR` | Custom cache directory for Surya OCR model weights. |
| `DEEPSEEK_API_KEY` | Fallback DeepSeek API key when no key is saved in AI provider settings. |

</details>

---

## Documentation & Licenses

- **Project License**: Licensed under the [GNU General Public License v3.0](LICENSE).
- **Embedded ProEdit Collaboration Module**: [third_party/ProEdit.Collaboration.Editor/LICENSE](third_party/ProEdit.Collaboration.Editor/LICENSE) (MIT License).
- **Offline Dictionary Data & Licenses**: [docs/dictionary-data.md](docs/dictionary-data.md) (including [EDRDG documentation](docs/EDRDG/JMdict-EDRDG-documentation.txt) and [EDRDG license](docs/EDRDG/JMdict-EDRDG-licence.txt)).
- **Local CJK NLP Components & Notices**: [docs/CJK-NLP.md](docs/CJK-NLP.md) and [ocr/CJK-NLP-NOTICES.txt](ocr/CJK-NLP-NOTICES.txt).
- **Upstream OCR Models**: [PaddleOCR PP-OCRv5](https://www.paddleocr.ai/latest/en/version3.x/pipeline_usage/OCR.html), [Korean PP-OCRv5 Mobile Recognition](https://huggingface.co/PaddlePaddle/korean_PP-OCRv5_mobile_rec), and [Surya v0.14.7](https://github.com/datalab-to/surya/tree/v0.14.7).
