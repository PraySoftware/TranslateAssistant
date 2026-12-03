# TranslateAssistant

基于 .NET 10 和 Avalonia 的 PDF 阅读与批注工具。用本机 PaddleOCR 识别页面，可启用 Surya 对照并标红识别差异。句子大纲与 PDF 双向定位，可以校订原句并添加译文。工程会把识别数据、校订、译文和批注与原 PDF 一起压缩保存。

## Windows x64

解压发布包后，运行 `TranslateAssistant.Desktop.exe`。浏览 PDF、批注和工程保存可以直接使用。第一次使用 OCR 前，在发布目录打开 PowerShell，用 64 位 Python 3.12 安装推理依赖并缓存模型。

```powershell
py -3.12 -m venv .\ocr\.venv
.\ocr\.venv\Scripts\python.exe -m pip install -r .\ocr\requirements.txt
$env:PADDLE_PDX_MODEL_SOURCE = 'BOS'
.\ocr\.venv\Scripts\python.exe .\ocr\worker.py --warmup
```

模型下载完成后可离线识别。应用优先使用 `ocr/.venv` 中的 Python，也可以通过 `TRANSLATE_ASSISTANT_PYTHON` 指定现有解释器。已下载的模型文件可以放在同一个目录下，保留 `PP-OCRv5_mobile_det` 和 `PP-OCRv5_mobile_rec` 子目录，再将 `TRANSLATE_ASSISTANT_OCR_MODELS` 指向该目录。

### Surya 交叉比对

Surya 使用独立的 Python 3.12 环境。Windows x64 使用以下命令安装 CPU 依赖并缓存模型。首次下载约 1.7 GB。模型权重使用 Surya 上游的许可条款。[Surya 0.14.7 安装与许可说明](https://github.com/datalab-to/surya/tree/v0.14.7)

```powershell
py -3.12 -m venv .\ocr\.surya-venv
$suryaPython = '.\ocr\.surya-venv\Scripts\python.exe'
& $suryaPython -m pip install 'torch==2.7.1' --index-url https://download.pytorch.org/whl/cpu
& $suryaPython -m pip install -r .\ocr\surya-requirements.txt
& $suryaPython .\ocr\surya_worker.py --warmup
```

重新启动应用后可勾选「同时比对 Surya」。也可用「比对本页」补充已有 PaddleOCR 页面的对照结果。要使用其他 Surya 环境，可将 `TRANSLATE_ASSISTANT_SURYA_PYTHON` 指向它的解释器。Surya 的模型缓存目录可用 `MODEL_CACHE_DIR` 指定。

## 基本操作

1. 「打开」选择 PDF 或 `.taproj`。页码和缩放位于页面下方，也可以按住 Ctrl（macOS 上为 Command）并滚动，在指针位置缩放。右上角可收起或打开侧栏。
2. 右侧「识别整份 PDF」优先识别当前页，随后后台处理其余页。默认 300 DPI，可以切换到 600 DPI。开启 Surya 比对后，大纲和页面会标红两套 OCR 有差异的词。展开大纲条目可查看两个结果。
3. 大纲按阅读顺序展示本页句子。点击条目可定位到 PDF，点击 PDF 文字可跳到大纲并展开编辑。跨页的句子列在起始页，从续页点击也能定位到同一条。展开后可校订原文、复制原文并填写译文。修改后分别点击「确认原文」「确认译文」，已确认的内容可随工程保存。
4. 遇到漏识时，从左侧选择「框选 OCR」并拖出矩形。选区按 600 DPI 渲染，结果会直接显示。识别到文字后自动返回浏览，方便点击补识内容。
5. 「文本批注」点击放置文字框，可点击已有文字框再次编辑。「画笔」拖动绘制。右侧批注标签可以定位、编辑文本和删除批注。
6. 点击「保存工程」。`.taproj` 是 ZIP 压缩包，内附原 PDF 字节、双引擎识别结果、原句校订、译文、批注和浏览状态。原 PDF 以只读方式导入。工程复制到另一设备后可以独立打开。

使用 V、R、T、P 切换浏览、框选 OCR、文本批注和画笔，按 Esc 返回浏览。Page Up 和 Page Down 用于翻页。

## 从源码构建

需要 .NET 10 SDK。`dotnet test` 运行 PDFium、坐标、句子匹配和工程往返测试。

```sh
dotnet test TranslateAssistant.slnx
dotnet run --project src/TranslateAssistant.Desktop
```

使用已经安装 OCR 依赖的解释器启动开发版本时，设置 `TRANSLATE_ASSISTANT_PYTHON` 为其绝对路径。要发布含 .NET 运行时的 Windows 版本，运行以下命令。

```sh
dotnet publish src/TranslateAssistant.Desktop -c Release -r win-x64 --self-contained -o artifacts/win-x64
```

## macOS Apple Silicon 构建

在 macOS 终端发布并进入输出目录。OCR 环境使用原生 arm64 Python 3.12。

```sh
dotnet publish src/TranslateAssistant.Desktop -c Release -r osx-arm64 --self-contained -o artifacts/osx-arm64
cd artifacts/osx-arm64
python3.12 -m venv ocr/.venv
ocr/.venv/bin/python -m pip install -r ocr/requirements.txt
PADDLE_PDX_MODEL_SOURCE=BOS ocr/.venv/bin/python ocr/worker.py --warmup
./TranslateAssistant.Desktop
```

需要 Surya 对照时，在同一发布目录为 Surya 建立独立环境。

```sh
python3.12 -m venv ocr/.surya-venv
ocr/.surya-venv/bin/python -m pip install -r ocr/surya-requirements.txt
ocr/.surya-venv/bin/python ocr/surya_worker.py --warmup
```
