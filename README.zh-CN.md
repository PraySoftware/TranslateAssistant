<div align="center">

<img src="src/TranslateAssistant.Desktop/Assets/AppIcon.png" width="96" height="96" alt="TranslateAssistant" />

# TranslateAssistant

**面向 PDF 阅读、双引擎本地 OCR 校订、文档排版、术语管理与多服务商 AI 翻译的跨平台桌面工作台。**

[English](README.md) | **简体中文** | [日本語](README.ja.md) | [한국어](README.ko.md)

[![Release](https://img.shields.io/github/v/release/PraySoftware/TranslateAssistant?style=flat-square&label=Release)](https://github.com/PraySoftware/TranslateAssistant/releases)
[![Downloads](https://img.shields.io/github/downloads/PraySoftware/TranslateAssistant/total?style=flat-square&label=Downloads)](https://github.com/PraySoftware/TranslateAssistant/releases)
[![Platform](https://img.shields.io/badge/Platform-Windows%20%7C%20macOS%20%7C%20Linux-4a5568?style=flat-square)](#下载与首次启动)
[![.NET](https://img.shields.io/badge/.NET-10.0-512bd4?style=flat-square)](https://dotnet.microsoft.com/)
[![Avalonia](https://img.shields.io/badge/Avalonia-12-8b44ac?style=flat-square)](https://avaloniaui.net/)
[![License](https://img.shields.io/github/license/PraySoftware/TranslateAssistant?style=flat-square&label=License)](LICENSE)

</div>

---

## 简介

TranslateAssistant 是一款跨平台 PDF 翻译与文档排版桌面工具，支持扫描版与文字版 PDF 的阅读、校订、翻译与成书排版。软件在本机并行运行双引擎 OCR 进行交叉比对并标红差异，将 PDF 页面与可编辑句子大纲双向联动，内置与原 PDF 分栏对照的文档排版工作区（支持导出可重排 EPUB 3 与分页 PDF），同时集成离线中日韩英查词、支持多服务商优先级回退的 AI 辅助与 Pi Agent、六视图语言分析、全局术语工作台与内置 Git 协作，并将全部工作成果与原 PDF 一起打包为便携 `.taproj` 工程文件。

## 核心特性

### 翻译与文档排版双工作区
- **双工作区无缝切换**：启动默认进入「翻译」，点击左上角「排版」即可切换至内置文档排版工作区并保留各自状态；按 `F8` 在全窗编辑与 PDF 分栏对照间切换。
- **PDF 原文、译文、插图直插与批量导入**：分栏排版模式下左侧显示原 PDF、右侧编辑文档。使用文字工具（`F2`）悬停高亮 PDF 句子，左键插入已确认原文，右键插入已确认译文（按 `F6` 展开或收起 PDF 右缘大纲预览）；图片工具（`F3`）默认拖框截图，按住 `Alt`（macOS 为 `Option`）可点击直接提取独立图片。长章节还可通过**从大纲批量导入…**按页码范围一键插入纯译文或双语对照（整批支持一步撤销）。
- **DOCX、工程文档与排版预设**：直接打开与保存 DOCX（读写 DOC/ODT 需本机安装 LibreOffice Writer）。在「排版 -> 工程文档」可将多份文档嵌入同一 `.taproj` 工程（本机单文档最大 256 MiB、全部合计最大 512 MiB），支持不切换当前文档直接「导出所选文档」、保存字体/段落/纸张/分栏等「排版预设」、自动保存与备份以及编辑器右键快捷编辑与 AI 辅助命令。
- **EPUB 3、分页 PDF 与打印预览**：支持导出可重排 EPUB 3（按标题样式自动生成目录，浮动图片跟随正文锚点）、分页 PDF，以及打印预览（`Ctrl+P` / `Command+P`；Windows 使用关联 PDF 程序打印，macOS 与 Linux 使用系统打印）。

### 双引擎本地 OCR 与原生文本层提取
- **原生 PDF 文本层快车道**：针对文字版 PDF，无需运行 OCR，点击「提取文本层」即可毫秒级提取原生文字层并建立句子大纲；扫描页或乱码页自动识别并留给 OCR 处理。
- **双引擎交叉比对**：按需在本机运行两套 OCR 引擎识别中、日、英、韩文档，页面数据保留在本地，可开启自动交叉比对。
- **可视化差异定位**：比对完成后在 PDF 页面标红差异字词，展开大纲条目查看逐字差异（点号标出不一致的空格），确认原文后红框自动消失。
- **整页与多框补识**：「识别整份 PDF」优先处理当前页并后台推进其余页（300 / 600 DPI）；漏识或跨行句可使用**框选 OCR**（`R`，最高 600 DPI）同页连续多框识别，并支持一键撤销框选 OCR。

### 双向联动句子大纲与重组
- **双向定位与连续键盘流**：点击 PDF 文字跳到大纲展开编辑，点击大纲条目定位到 PDF；跨页句归属起始页，从续页点击同样定位到同一条。右侧大纲检查器支持拖拽调节宽度并自动记忆；按 `Ctrl+Shift+Enter`（macOS 为 `Command+Shift+Enter`）或开启设置中的自动推进，可在确认译文后自动跳至下一条待译句。
- **拆分与合并**：已确认原文的句子支持在光标处拆分、按句号拆分，或通过**正则分割**（`S`）查看实时预览后批量分割；浏览模式下按住 `Ctrl`（macOS 为 `Command`）点选或拖框多选（允许不相邻句子）后按 Enter 合并（`Shift+S`），并支持撤销重组（`Shift+Z`）。
- **复查、全书搜替与侧栏内置体检（QA）**：支持标签、待复查、软删除与恢复、页面叠加随主题适配配色的 OCR 边界框（`B`）与悬停译文（`H`）及缩略图筛选（`G`）。按 `Ctrl+F`（macOS 为 `Command+F`）打开全书查找与替换（支持正则与整批替换一步撤销）；可直接在右侧检查器「体检」页签或「工具 -> 译文体检（QA）…」离线扫描锁定术语漏用、未填译文、未消解 OCR 差异、数字缺失及括号/引号不配对，点击直达对应页与条目。

### 多服务商 AI 辅助与 Pi Agent
- **多端点优先级与自动回退**：在「工具 -> 设置… -> AI 服务」管理并排序 **DeepSeek**、**阿里云百炼**以及自定义 **OpenAI 兼容**或 **Anthropic** 服务。填写地址与密钥后自动加载可编辑模型下拉列表并支持「测试连接」；请求失败时按顺序回退至下一服务，图像任务自动跳过未勾选「允许发送图片」的服务。远程地址强制 HTTPS，本机回环地址允许 HTTP。
- **安全凭据与余额查询**：密钥与排序保存在系统级用户凭据中（DeepSeek 留空可回退使用环境变量 `DEEPSEEK_API_KEY`）。在「编辑服务 -> 查询余额」可直接查询 DeepSeek 余额，或通过独立阿里云 RAM AccessKey 查询百炼账户可用额度（[QueryAccountBalance](https://help.aliyun.com/zh/user-center/developer-reference/api-bssopenapi-2017-12-14-queryaccountbalance)）。
- **辅助判断、辅助翻译、批量预翻译与参考上下文**：**辅助判断**（`F2`）发送选区图像与双引擎 OCR 结果辅助校订；**辅助翻译**（`F3`）首轮提供至少两种译法及解释（DeepSeek 支持分别设置思考强度：关闭、低、高、最高，默认高）。通过「工具 -> 批量预翻译（草稿）…」可按页码范围结合上下文与术语表生成未确认的 **AI 草稿**，在大纲内逐句审校确认或丢弃；也支持跨页勾选参考上下文（`C`）并随工程保留完整对话历史。
- **Pi Agent 批量处理**：开箱即用，无需额外安装运行环境。支持具备流式输出与工具调用能力的模型（按优先级运行或手动指定）、三种权限模式（**仅对话**、**只读工程**、**审核后修改**）与多模态附件（图片、PDF 首页、UTF-8 文本），批量暂存修改经人工复核后再应用。

### 离线词典、语言分析与术语工作台
- **框选查词（`D`）**：浮动面板优先读取 PDF 文本层或已有 OCR（必要时临时识别选区），首次查询时自动下载词库，之后完全离线查询（支持中译英、英译中、日译英、韩译中）。
- **六视图语言分析（`F6`）**：独立窗口展示词法（首行固定中文释义）、句法、依存、语义、修辞与原译文对齐；支持锁定词义、生成备选树及按需启用本地 CJK 分词。
- **全局术语工作台（`F5`）**：满幅三栏虚拟化列表，支持按全书、当前页或指定页码范围（如 `1-5, 8`）扫描中日韩英术语（支持可选 AI 高级判断与建议译名草稿），内置例句高亮与精准跳句、批量确认/锁定/排除/合并、自定义概念分类、多语言译名（`Ctrl+S` 保存）、JSON / CSV / TSV 导入导出，并可从查词弹窗或句子右键菜单一键加入术语库；已确认/锁定译名自动联动辅助翻译、Pi Agent、语言分析与韩文分词。

### 便携工程、批注与 Git 协作
- **便携 `.taproj` 工程**：将只读导入的原 PDF 字节、双引擎 OCR、校订与译文、内置排版文档、文本与画笔批注、术语表、AI 对话与浏览状态打包为单个便携文件，跨设备直接打开。
- **工程级撤销与多格式导出**：按 `Ctrl+Z`（macOS 为 `Command+Z`）按操作顺序撤回工程修改；支持按页码范围导出纯译文 TXT、双语对照 TXT、双语对照 Markdown 或纯译文 Markdown（可选页码标题）。
- **内置 Git 工作区（`Y`）**：维护工程旁的 `<文件名>.taproj.git` 仓库，支持差异查看、多行提交说明、分支创建/切换/合并与非破坏性恢复。工程数据按页与条目拆分为 JSON，内置文档以独立 DOCX 与校验信息保存以便分别合并（Git 同步单文件最大 32 MiB、工作树最大 384 MiB）；支持附加 HTTPS PDF 直链并在「从 Git 导入工程」时校验 SHA-256 指纹与页数。

### 护眼阅读、主题配色、多语言与诊断更新
- **全局纸张护眼与内容感知自适应深色模式**：提供**原色**、**暖纸**、**柔暗**、**夜间**四种纸张外观，同步覆盖 PDF 阅读器、分栏对照 PDF、页面缩略图与文档排版视图（仅影响屏幕显示，不改动原文档与导出文件）。夜间模式在不依赖 AI 模型的前提下自动区分文字、背景、图形与照片区域，以保色相明度映射转为柔和深色底，并适度保留插图与照片的色彩及光影层次。
- **阅读交互与界面动效**：支持滚轮到达页边时自动翻页、顶栏未保存提醒与全书翻译进度条，以及方向感知翻页、工作区共享轴切换、侧栏与浮层入场等过渡动效；可在设置中随时开启「减少界面动画」。
- **自定义主题配色与设置搜索**：「工具 -> 设置…」左侧支持搜索功能与快捷键；「主题颜色」提供默认、青玉、鸢尾、陶土预设，可分别编辑浅色与深色 RGB/十六进制色值并保存为自定义预设，同步应用于翻译与排版工作区。
- **四语界面与离线手册**：支持简体中文、日本語、한국어、English 与跟随系统，内置可搜索的离线**功能手册**（`F4`）和全部可自定义的快捷键（`F1`）。
- **日志与更新**：内置**应用日志**（追踪编号串联操作与耗时，不记录正文/提示词/密钥/远程地址，支持导出 JSONL）与 **OCR 日志**（支持导出 TXT）；稳定版更新检查配合并行分段 SHA-256 校验下载（Windows 自动安装更新，macOS 与 Linux 直接下载新包）。

---

## 下载与首次启动

[GitHub Releases](https://github.com/PraySoftware/TranslateAssistant/releases) 为每个平台提供两种压缩包。请根据版本标签（`<tag>`）和下表中的平台标识（`<rid>`）选择对应的文件，下载后对照 `SHA256SUMS.txt` 校验。

- **自包含版**（`TranslateAssistant-<tag>-<rid>.zip`）内置 .NET 运行时，解压即可运行。
- **依赖框架版**（`TranslateAssistant-<tag>-<rid>-framework-dependent.zip`）体积更小，需在本机预先安装与应用架构匹配的 .NET 10 Runtime。

应用内自动更新会检测本机运行环境。若检测到兼容的运行时，应用会优先下载依赖框架版，否则自动下载自包含版。

| 平台 | 启动入口 | PaddleOCR 设备 | Surya OCR 设备 | 说明 |
| --- | --- | --- | --- | --- |
| **Windows x64**（`win-x64`） | `TranslateAssistant.Desktop.exe` | CPU / DirectML（ONNX Runtime） | CPU | 首次准备前可自选 OCR 数据目录；启用 DirectML 无需单独安装 CUDA。 |
| **macOS Apple Silicon**（`osx-arm64`） | `TranslateAssistant.app` | CPU | CPU / Metal | 在 Apple Silicon 上打包签名并验证；若发布说明标为「临时签名」，核对 `SHA256SUMS.txt` 后按 [Apple 官方说明](https://support.apple.com/zh-cn/102445) 处理提示。 |
| **Linux x64**（`linux-x64`） | `./TranslateAssistant.Desktop` | CPU | CPU | 在 Ubuntu 24.04 x86_64（glibc、X11 / XWayland）上验证。两种版本均内置 PDFium 与 Pi Agent 所需的 Node.js。 |

### 秒进主界面与按需 OCR 环境准备
- 应用启动后直接进入主工作区，空白状态提供快捷引导卡片并支持直接拖入 `.pdf`、`.taproj`、`.docx`、`.doc`、`.odt` 文件打开，无需在启动页等待 OCR 下载。
- PaddleOCR（PP-OCRv5 服务器档模型及约 14 MB 韩文专用识别模型）与 Surya OCR 各自独立按需准备：仅在首次触发文字识别或 Surya 比对时，才通过 `uv` 自动配置独立 Python 3.12 环境并下载对应模型，之后使用本机缓存。
- Surya 的两份模型权重合计约 **1.71 GB**，支持并行分段下载，中断或退出后重启可沿用已缓存分段。
- 可在**设置**开启 GPU 加速，不可用时自动回退 CPU；每个引擎当前设备或按需状态可在「设置 -> OCR 运行环境」查看。
- Surya 模型权重适用上游许可条款，详见 [Surya 0.14.7 说明](https://github.com/datalab-to/surya/tree/v0.14.7)。

---

## 使用概览

1. **打开文档**：点击**打开**选择 `.pdf` 或 `.taproj` 工程。按住 `Ctrl`（macOS 为 `Command`）配合滚轮在指针处缩放，按 `G` 打开页面缩略图导航。
2. **识别文字**：在「工具 -> 设置… -> 文字识别」选好语言、分辨率（300 / 600 DPI）与 Surya 比对开关，点击**识别整份 PDF**，或用**框选 OCR**（`R`）补识局部。
3. **校订与编排**：点选 PDF 或**句子大纲**条目，对照双引擎候选修改原文，按需**拆分句子**（`S`）或**合并**（`Shift+S`），按 `Ctrl+Enter`（macOS 为 `Command+Enter`）确认。
4. **查词、分析与翻译**：配合**框选查词**（`D`）、**语言分析**（`F6`）、**术语工作台**、**辅助判断**（`F2`）、**辅助翻译**（`F3`）与 **Pi Agent**（`A`）完成译文确认。
5. **排版与发布**：切换至「排版」工作区，从左侧 PDF 直接插入已确认文字（`F2`）与插图（`F3`），保存到「工程文档」或 DOCX，并导出 EPUB 3、分页 PDF 或 UTF-8 纯文本。
6. **Git 同步**：打开「工具 -> Git 工作区」（`Y`）管理本地提交与分支、同步远程，或通过「文件 -> 从 Git 导入工程…」接手协作者工程。

应用内「帮助 -> 功能手册」（`F4`）提供带步骤的离线说明，首次准备 OCR 时也可直接从启动页打开。

<details>
<summary>常用默认快捷键</summary>

| 功能 | 快捷键 | 功能 | 快捷键 |
| --- | --- | --- | --- |
| 浏览模式 | `V` | 拆分句子 | `S` |
| 框选 OCR | `R` | 合并句子 | `Shift+S` |
| 框选查词 | `D` | 撤销重组 | `Shift+Z` |
| 文本批注 | `T` | 标为待复查 | `W` |
| 画笔批注 | `P` | 删除条目 | `X` |
| 快速确认（编辑框外） | `E` | 选择 AI 上下文 | `C` |
| 确认当前字段 | `Ctrl+Enter` / `Cmd+Enter` | 确认并跳至下一待译句 | `Ctrl+Shift+Enter` / `Cmd+Shift+Enter` |
| 页面缩略图导航 | `G` | 切换 OCR 边界框 | `B` |
| 切换悬停译文 | `H` | 辅助判断 / 排版文字工具 | `F2` |
| 辅助翻译 / 排版图片工具 | `F3` | AI 对话历史 | `J` |
| Pi Agent | `A` | 语言分析 / 排版右缘大纲 | `F6` |
| 全窗编辑 / PDF 分栏切换 | `F8` | Git 工作区 | `Y` |
| 查找与替换（阅读器） | `Ctrl+F` / `Cmd+F` | 译文体检（QA） | `Q` |
| 术语工作台 | `F5` | 切换翻译与排版 | `F7` |
| 工程级撤销 | `Ctrl+Z` / `Cmd+Z` | 快捷键表 | `F1` |
| 功能手册 | `F4` | 上一页 / 下一页 | `Page Up` / `Page Down` |

所有动作均可在「帮助 -> 快捷键」（`F1`）或底栏快捷键入口中查看、改键、清除或还原默认。

</details>

---

## 离线词库与本地分词

| 模块 | 支持语言 | 数据来源 / 组件 | 详细说明与许可 |
| --- | --- | --- | --- |
| **离线词典** | 中译英、英译中、日译英、韩译中 | CC-CEDICT、ECDICT、JMdict（EDRDG）、KRDICT | [docs/dictionary-data.md](docs/dictionary-data.md) |
| **本地 CJK 分词** | 中文、日文、韩文 | `jieba`、`SudachiPy` + `SudachiDict core`、`kiwipiepy` | [docs/CJK-NLP.md](docs/CJK-NLP.md) |

词库（本机建立 SQLite 索引）与本地 CJK 分词依赖均不随安装包分发，首次需要时按需下载并缓存至本机，完成后即可离线使用。

---

## 从源码构建

项目基于 .NET 10、Avalonia 12、PDFium 与 ProEdit（`ProEdit.Word.Avalonia` / `ProEdit.OpenXml`）构建，配合独立 Python OCR/分词子进程与 Node.js Pi Agent 进程。

### 环境要求
- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- [Node.js](https://nodejs.org/) `>= 22.19.0`（仅安装 `agent/` 下 Pi Agent 依赖时需要）

### 运行测试与启动开发版

```sh
dotnet test TranslateAssistant.slnx
dotnet run --project src/TranslateAssistant.Desktop
```

本地安装 Pi Agent 依赖：

```sh
npm ci --prefix agent --omit=dev
```

### 发布

按目标平台选择发布命令。`--self-contained` 将 .NET 运行时打包到应用中，`--no-self-contained` 使用目标机器上已安装的运行时。

```sh
# 自包含版
dotnet publish src/TranslateAssistant.Desktop -c Release -r win-x64 --self-contained -o artifacts/win-x64
dotnet publish src/TranslateAssistant.Desktop -c Release -r osx-arm64 --self-contained -o artifacts/osx-arm64
dotnet publish src/TranslateAssistant.Desktop -c Release -r linux-x64 --self-contained -o artifacts/linux-x64

# 依赖框架版
dotnet publish src/TranslateAssistant.Desktop -c Release -r win-x64 --no-self-contained -o artifacts/win-x64-framework-dependent
dotnet publish src/TranslateAssistant.Desktop -c Release -r osx-arm64 --no-self-contained -o artifacts/osx-arm64-framework-dependent
dotnet publish src/TranslateAssistant.Desktop -c Release -r linux-x64 --no-self-contained -o artifacts/linux-x64-framework-dependent
```

<details>
<summary>开发环境变量</summary>

| 环境变量 | 说明 |
| --- | --- |
| `TRANSLATE_ASSISTANT_PYTHON` | 指定用于 PaddleOCR 的已有 Python 解释器路径。 |
| `TRANSLATE_ASSISTANT_SURYA_PYTHON` | 指定用于 Surya OCR 的已有 Python 解释器路径。 |
| `TRANSLATE_ASSISTANT_OCR_MODELS` | 指向包含自备 PaddleOCR 模型的目录（`PP-OCRv5_server_det`、`PP-OCRv5_server_rec`、`korean_PP-OCRv5_mobile_rec`，ONNX 版目录名加 `_onnx` 后缀）。 |
| `MODEL_CACHE_DIR` | 自定义 Surya OCR 模型权重的缓存目录。 |
| `DEEPSEEK_API_KEY` | AI 服务中 DeepSeek 密钥留空时回退使用的环境变量。 |

</details>

---

## 文档与许可

- **项目许可**：基于 [GNU General Public License v3.0](LICENSE) 发布。
- **内置 ProEdit 协作模块**：[third_party/ProEdit.Collaboration.Editor/LICENSE](third_party/ProEdit.Collaboration.Editor/LICENSE)（MIT 许可）。
- **离线词典数据与许可**：[docs/dictionary-data.md](docs/dictionary-data.md)（附 [JMdict 项目说明](docs/EDRDG/JMdict-EDRDG-documentation.txt) 与 [EDRDG 词典许可](docs/EDRDG/JMdict-EDRDG-licence.txt)）。
- **本地 CJK 分词与第三方声明**：[docs/CJK-NLP.md](docs/CJK-NLP.md) 与 [ocr/CJK-NLP-NOTICES.txt](ocr/CJK-NLP-NOTICES.txt)。
- **上游 OCR 模型**：[PaddleOCR PP-OCRv5](https://www.paddleocr.ai/latest/en/version3.x/pipeline_usage/OCR.html)、[韩文 PP-OCRv5 识别模型](https://huggingface.co/PaddlePaddle/korean_PP-OCRv5_mobile_rec) 与 [Surya v0.14.7](https://github.com/datalab-to/surya/tree/v0.14.7)。
