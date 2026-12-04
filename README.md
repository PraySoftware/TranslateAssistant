# TranslateAssistant

基于 .NET 10 和 Avalonia 的 PDF 阅读与批注工具。用本机 PaddleOCR 识别页面，可启用 Surya 对照并标红识别差异。句子大纲与 PDF 双向定位，可以校订原句并添加译文。工程会把识别数据、校订、译文和批注与原 PDF 一起压缩保存。

## 启动与 OCR 安装

解压发布包后，Windows x64 打开 `TranslateAssistant.Desktop.exe`，macOS Apple Silicon 打开 `TranslateAssistant.app`。启动页会自动准备 PaddleOCR 和 Surya 的独立 Python 3.12 环境，安装依赖并加载模型。两个引擎都就绪后才进入主界面。启动页会显示各自的进度，准备失败时可以直接重试。

首次准备需要联网下载依赖和模型，后续启动使用本机缓存。Surya 的两份模型权重合计约 1.71 GB，启动页会显示已下载的大小。官方来源支持并行分段下载，断网或退出后重新启动可沿用已下载的分段。Surya 模型权重适用上游许可条款。[Surya 0.14.7 安装与许可说明](https://github.com/datalab-to/surya/tree/v0.14.7)

Windows 在准备 OCR 前可以选择存放目录，例如 `D:\TranslateAssistant-OCR`。Python 环境、安装缓存、模型、OCR 临时文件和诊断日志会使用该目录。在设置页也可更改，重启后切换。新版会在新位置准备运行环境，之前的数据由用户自行保管。

可在设置或 Windows 启动页启用 GPU 加速。Windows x64 上，PaddleOCR 的全部语言配置均可使用 ONNX Runtime 和 DirectML，无需单独安装 CUDA。Apple Silicon 可用 Metal 加速 Surya。Windows 上的 Surya 使用 CPU。GPU 加速不可用时会自动切回 CPU，设置页会显示每个 OCR 引擎的当前设备。

## 基本操作

1. 「打开」选择 PDF 或 `.taproj`。页码和缩放位于页面下方，也可以按住 Ctrl（macOS 上为 Command）并滚动，在指针位置缩放。右上角可收起或打开侧栏。
2. 右侧「识别整份 PDF」优先识别当前页，随后后台处理其余页。整页分辨率和 Surya 自动比对可在顶部「设置」中调整。开启比对后，两个引擎各自处理下一页，已完成的识别先显示。比对完成后，页面会标红有差异的词。展开大纲条目可查看两个结果中的逐字差异，点号标出不一致的空格。
3. 大纲按阅读顺序展示本页句子。点击条目可定位到 PDF，点击 PDF 文字可跳到大纲并展开编辑。选中的整句会显示紫色边框，识别差异仍以红色标出。跨页的句子列在起始页，从续页点击也能定位到同一条。点击 OCR 结果可填入原文。修改后分别点击「确认原文」「确认译文」，已确认的内容随工程保存。
4. 遇到漏识时，从左侧选择「框选 OCR」，可以在同一页连续框选多处。按 Enter 或点击底部的识别按钮后，各框分别裁图，结果按阅读顺序合成一个大纲条目。可撤回最后一框，按 Esc 清空所有框。识别完成后，可在本次打开工程期间点击底部「撤销框选 OCR」恢复本页上一次框选前的 OCR 结果。
5. 「文本批注」点击放置文字框，可点击已有文字框再次编辑。「画笔」拖动绘制。右侧批注标签可以定位、编辑文本和删除批注。
6. 点击「保存工程」。`.taproj` 是 ZIP 压缩包，内附原 PDF 字节、双引擎识别结果、原句校订、译文、批注和浏览状态。原 PDF 以只读方式导入。工程复制到另一设备后可以独立打开。
7. 点击「导出译文」，可将整份文档中已确认的译文按阅读顺序保存为 UTF-8 文本文件。

点击左侧「页面」可打开缩略图导航，点选即可跳页。每页显示待修正、待确认、未翻译、笔记和画笔批注的数量，可按任一状态筛选。待修正是双引擎识别有差异且原文尚未确认的条目，待确认是其余尚未确认原文的条目。跨页句按大纲归在起始页。

展开大纲条目即可添加标签、标为「待复查」或删除条目。在大纲顶部切换筛选，可以查看全书中带指定标签的句子，或从「已删除」恢复条目。确认原文后，该句的红色差异框会消失。标签、删除记录和确认状态会随工程保存。

中、日、英使用 PaddleOCR 的 PP-OCRv5 服务器档模型。韩文复用服务器档文字检测器和同一 Python 环境，使用约 14 MB 的韩文专用识别模型。韩文文档可在「设置 → OCR 识别语言」选择「韩文」，再点「比对本页」用 PaddleOCR 和 Surya 重新比对已有结果。整份识别和框选同样运行两个引擎。[PP-OCRv5 模型说明](https://www.paddleocr.ai/latest/en/version3.x/pipeline_usage/OCR.html) · [韩文识别模型](https://huggingface.co/PaddlePaddle/korean_PP-OCRv5_mobile_rec)

底栏会根据当前工具和输入焦点显示快捷键，点击底栏「快捷键」或按 F1 可查看完整列表。V、R、D、T、P 用于切换浏览、框选 OCR、框选查词、文本批注和画笔。Page Up 和 Page Down 用于翻页。编辑原文或译文时，Ctrl+Enter（macOS 上为 Command+Enter）确认当前字段，Enter 插入换行。

## 设置

顶部「设置」集中管理整页与框选 OCR 分辨率、默认 Surya 比对、默认查词语言，以及打开文档时的缩放和侧栏。默认值随当前用户账户保存。已保存的工程继续使用各自的整页 OCR 分辨率和缩放，可在打开工程后调整「当前文档整页分辨率」。

## OCR 日志

在启动页点击「查看 OCR 日志」，或在右侧文字识别面板点击「日志」。日志记录引擎准备、模型、设备、页码、分块耗时和错误。点击「刷新」查看最新记录，或「导出日志」保存为 TXT。日志保存在 OCR 数据目录的 `logs` 文件夹，应用会定期轮换。

## DeepSeek 辅助判断与翻译

在「设置 → DeepSeek 辅助」填写 API 密钥，并编辑目标语言及两种任务的系统提示词。默认使用 DeepSeek-V4.1-Flash，目标语言为简体中文。密钥仅供本次运行使用，也可通过 `DEEPSEEK_API_KEY` 环境变量配置。

- **辅助判断**。从 PDF 点选句子或展开大纲条目，完成双引擎比对后点击原文标题栏的「辅助判断」。新对话会立即发送选区图片和两份 OCR 结果，回复提供原文候选与判断理由。
- **辅助翻译**。点选 PDF 中的句子后点击译文旁的「辅助翻译」。也可先在原文编辑框内选中部分文字。新对话立即开始翻译，首轮回复提供至少两种译法及各自的解释。
- **参考上下文**。在大纲里点击「选上下文」，再点击大纲条目或 PDF 中已识别的句子，可跨页多选。选好后点击「完成选择」，再选待处理的句子，发起辅助判断或翻译时会自动附带参考句。对话内可展开查看所用的上下文，保存工程后仍可追问。

两个模式均可连续追问。对话与选区坐标随工程保存，可以从对话窗口切换历史记录。采用候选后仍可在编辑框内修改，再确认原文或译文。

## 框选查词

打开 PDF 后，点击左侧「框选查词」或按 D，然后框选单词或短语。词条会出现在选区附近的浮动面板，可以拖动面板标题、修改查询文字或手动指定中日韩英。词典优先读取 PDF 的文本层，扫描件优先使用已有 OCR 结果，必要时临时识别选区。查词不会写入 PDF 或工程。

第一次查询某种语言时，应用会下载词库并建立本地索引，完成后可离线查询。面板会显示释义语言、数据来源和许可。当前支持中译英、日译英、韩译中、英译中。[词库来源与许可](docs/dictionary-data.md)

## 从源码构建

需要 .NET 10 SDK。`dotnet test` 运行 PDFium、坐标、句子匹配和工程往返测试。

```sh
dotnet test TranslateAssistant.slnx
dotnet run --project src/TranslateAssistant.Desktop
```

开发时也可通过 `TRANSLATE_ASSISTANT_PYTHON` 和 `TRANSLATE_ASSISTANT_SURYA_PYTHON` 指定已有的解释器。`TRANSLATE_ASSISTANT_OCR_MODELS` 可指向包含自备 PaddleOCR 模型的目录。使用的模型名称为 `PP-OCRv5_server_det`、`PP-OCRv5_server_rec` 和 `korean_PP-OCRv5_mobile_rec`，ONNX 版模型目录名加 `_onnx` 后缀。Surya 的模型缓存目录可通过 `MODEL_CACHE_DIR` 指定。

使用以下命令发布自包含应用。

```sh
dotnet publish src/TranslateAssistant.Desktop -c Release -r win-x64 --self-contained -o artifacts/win-x64
dotnet publish src/TranslateAssistant.Desktop -c Release -r osx-arm64 --self-contained -o artifacts/osx-arm64
```
