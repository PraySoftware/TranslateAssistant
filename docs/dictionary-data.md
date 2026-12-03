# 离线词典数据与许可

TranslateAssistant 按查询语言分别获取和安装词库。第一次查询相应语言时，应用会从下列公开地址下载数据，在用户数据目录的 `TranslateAssistant/dictionary/v1` 下建立 SQLite 索引。词库完成后，查询直接读取本地索引。工程文件无需保存词库或任何下载信息。安装期间发出的下载请求只指向对应词库的公开地址，查询文字和 PDF 内容在本机处理。

| 词头与释义 | 来源和下载 | 数据许可 |
| --- | --- | --- |
| 简体及繁体中文 → 英文 | CC-CEDICT 贡献者，MDBG 分发。[项目及署名](https://cc-cedict.org/wiki/start#attribution) · [下载说明](https://www.mdbg.net/chinese/dictionary?page=cc-cedict) | [CC BY-SA 4.0](https://creativecommons.org/licenses/by-sa/4.0/) |
| 英文 → 中文 | ECDICT，Linwei。[项目](https://github.com/skywind3000/ECDICT) · [采用的 CSV 版本](https://github.com/skywind3000/ECDICT/blob/39cfb9672c0906b63569e0453c2e6abfb9ab182a/ecdict.csv) | [MIT](https://github.com/skywind3000/ECDICT/blob/39cfb9672c0906b63569e0453c2e6abfb9ab182a/LICENSE) |
| 日文 → 英文 | JMdict，Electronic Dictionary Research and Development Group（EDRDG）。[项目与格式](https://www.edrdg.org/dokuwiki/doku.php?id=start) · [JMdict_e.gz](https://ftp.edrdg.org/pub/Nihongo/JMdict_e.gz) | [EDRDG 词典许可](https://www.edrdg.org/edrdg/licence.html) · [CC BY-SA 4.0](https://creativecommons.org/licenses/by-sa/4.0/) |
| 韩文 → 简体中文 | 世界인이 누리는 한국어 학습사전（KRDICT），韩国国立国语院。使用 Lyroxide 提供的 [Yomitan 转换包 KO-ZH.KRDICT.No.Examples.zip](https://github.com/Lyroxide/yomitan-ko-dic/releases/tag/1.0.0) 的文本记录。[原词典](https://krdict.korean.go.kr/chn/mainAction) · [版权说明](https://krdict.korean.go.kr/chn/kboardPolicy/copyRightTermsInfo) | [CC BY-SA 2.0 KR](https://creativecommons.org/licenses/by-sa/2.0/kr/) |

应用从来源数据提取词头、读音和释义，并为异体、读音或屈折形式建立索引。这些 SQLite 文件是转换后的词库，各自沿用上表的数据许可。翻译和释义由上游项目提供。词库与 TranslateAssistant 的源代码许可分别适用。CC-CEDICT 和 JMdict 采用上游持续更新的下载地址，ECDICT 和 KRDICT 使用固定版本并在下载后核对 SHA-256。

如需离线部署，可从一台完成相应语言初始化的机器复制 `zh.sqlite3`、`en.sqlite3`、`ja.sqlite3` 或 `ko.sqlite3` 到目标机器的同一版本用户数据目录，并随词库附上对应许可及署名。也可将这些文件放入应用的 `dictionaries` 目录作为预装词库。

随应用提供的 EDRDG 文档副本包括 [JMdict 项目说明](EDRDG/JMdict-EDRDG-documentation.txt) 和 [EDRDG 词典许可](EDRDG/JMdict-EDRDG-licence.txt)。

## ECDICT MIT License

Copyright (c) 2025 Linwei

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
