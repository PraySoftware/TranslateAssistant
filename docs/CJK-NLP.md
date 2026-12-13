# 本地 CJK 分词

语言分析窗口会对中文、日文、韩文尝试本地分词。依赖**不随 TranslateAssistant 安装包分发**，首次使用时下载到应用数据目录的独立 Python 环境中；英文继续使用模型分词。

## 组件

| 语言 | 组件 | 版本 | 许可证 | 用途 |
| --- | --- | --- | --- | --- |
| 中文 | jieba | 0.42.1 | MIT | 词块边界、初始词性 |
| 日文 | SudachiPy + SudachiDict core | 0.6.10 + 20250515 | Apache-2.0 | 词块、词性、词典形 |
| 韩文 | kiwipiepy + model | 0.25.1 + 0.25.0 | Apache-2.0 | 语节、形态素、词性 |

依赖清单固定在 `ocr/cjk-nlp-requirements.txt`，运行时通过现有的 uv 管理 Python 3.12 创建独立 `CjkNlp` venv。安装体积约 420 MB（下载约 190 MB），只在第一次需要本地 CJK 分词时发生。

当前版本明确不使用 HanLP 的默认模型（CC BY-NC-SA 4.0）或 LTP（商业使用需付费）。

## 行为

- 中文：jieba 只提供词块边界；词性可能较粗，词义阶段会让 DeepSeek 修正 lemma、UPOS 和义项。
- 日文：Sudachi 的词块直接作为 token，助词保持独立。
- 韩文：Kiwi 的形态素按语节聚合成词块，形态素作为词块明细保留；例如 `숲이` 是一个词块，明细中包含 `숲/NNG + 이/JKS`。启用项目术语表时，会将匹配词条作为自定义用户词传给 Kiwi，避免专有名词被误切分。
- 目标语言为 CJK 时也使用本地分词，改善译文词块和原文/译文对齐粒度。
- 本地分词失败、下载失败或离线时回退模型分词，阶段状态和诊断会显示原因，不阻塞分析。
- 缓存键包含本地 NLP 版本及韩文用户词数量；升级组件或词表变化不会复用旧缓存。

## 文件

- `ocr/cjk_nlp_worker.py`：常驻 JSON Lines sidecar
- `ocr/cjk-nlp-requirements.txt`：固定版本
- `ocr/CJK-NLP-NOTICES.txt`：第三方组件和许可证
- `src/TranslateAssistant.Desktop/CjkNlpSegmenter.cs`：进程、安装和协议客户端
- `src/TranslateAssistant.Core/Analysis/CjkNlp.cs`：Core 适配接口

## 升级注意

- 锁定 `SudachiPy 0.6.x` 与匹配的 V0 `SudachiDict`；0.7 的词典格式和稳定性仍在变化。
- 不要使用 `kiwipiepy <= 0.23.2`，旧版本是 LGPL；当前锁定 0.25.1，代码和模型均为 Apache-2.0。
- 升级版本时必须同步更新 `CjkNlpSegmenter.ExpectedVersion` 和 requirements，使缓存失效。
