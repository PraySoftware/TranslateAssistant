# TranslateAssistant

基于 .NET 10 和 Avalonia 的 PDF 阅读与批注工具。用本机 PaddleOCR 识别页面后，点击文字查看对应句子。批注与识别结果可以和原 PDF 一起保存成压缩工程。

## Windows x64

解压发布包后，运行 `TranslateAssistant.Desktop.exe`。浏览 PDF、批注和工程保存可以直接使用。第一次使用 OCR 前，在发布目录打开 PowerShell，用 64 位 Python 3.12 安装推理依赖并缓存模型。

```powershell
py -3.12 -m venv .\ocr\.venv
.\ocr\.venv\Scripts\python.exe -m pip install -r .\ocr\requirements.txt
$env:PADDLE_PDX_MODEL_SOURCE = 'BOS'
.\ocr\.venv\Scripts\python.exe .\ocr\worker.py --warmup
```

模型下载完成后可离线识别。应用优先使用 `ocr/.venv` 中的 Python，也可以通过 `TRANSLATE_ASSISTANT_PYTHON` 指定现有解释器。已下载的模型文件可以放在同一个目录下，保留 `PP-OCRv5_mobile_det` 和 `PP-OCRv5_mobile_rec` 子目录，再将 `TRANSLATE_ASSISTANT_OCR_MODELS` 指向该目录。

## 基本操作

1. 「打开」选择 PDF 或 `.taproj`。页码和缩放位于页面下方，也可以按住 Ctrl（macOS 上为 Command）并滚动，在指针位置缩放。右上角可收起或打开侧栏。
2. 右侧「识别整份 PDF」优先识别当前页，随后后台处理其余页。默认 300 DPI，可以切换到 600 DPI。用「浏览」点击已识别的文字，页面高亮对应句子，右侧可以复制结果。
3. 遇到漏识时，从左侧选择「框选 OCR」并拖出矩形。选区按 600 DPI 渲染，结果会直接显示。识别到文字后自动返回浏览，方便点击补识内容。
4. 「文本批注」点击放置文字框，可点击已有文字框再次编辑。「画笔」拖动绘制。右侧列表可以定位、编辑文本和删除批注。
5. 点击「保存工程」。`.taproj` 是 ZIP 压缩包，内附原 PDF 字节及 OCR、批注和浏览状态。原 PDF 以只读方式导入。工程复制到另一设备后可以独立打开。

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
