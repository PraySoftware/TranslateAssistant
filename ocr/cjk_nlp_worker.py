"""On-demand CJK tokenizer sidecar for TranslateAssistant.

Protocol: one JSON object per line on stdin/stdout. stdout is reserved for
responses; stderr is diagnostics. Token offsets are UTF-16 code units, matching
the .NET analysis IR.
"""

from __future__ import annotations

import json
import sys
from importlib.metadata import version as package_version

def _utf16(text: str, index: int) -> int:
    return len(text[:index].encode("utf-16-le")) // 2


UPOS_BY_ZH_FLAG = {
    "n": "NOUN", "ns": "PROPN", "nt": "PROPN", "nz": "PROPN",
    "nr": "PROPN", "nrt": "PROPN", "nrfg": "PROPN",
    "v": "VERB", "vn": "VERB", "vd": "VERB", "vg": "VERB",
    "a": "ADJ", "ad": "ADJ", "an": "ADJ", "ag": "ADJ",
    "d": "ADV", "df": "ADV", "dg": "ADV",
    "r": "PRON", "rr": "PRON", "rz": "PRON", "ry": "PRON",
    "p": "ADP", "c": "CCONJ", "cc": "CCONJ",
    "u": "PART", "ul": "PART", "uj": "PART", "ud": "PART",
    "ug": "PART", "uz": "PART", "uv": "PART", "y": "PART",
    "m": "NUM", "mq": "NUM", "q": "NOUN", "f": "NOUN",
    "s": "NOUN", "t": "NOUN", "e": "INTJ", "o": "SYM",
    "x": "PUNCT", "w": "PUNCT", "k": "PART", "h": "PART",
}


def zh_upos(flag: str) -> str:
    return UPOS_BY_ZH_FLAG.get(flag[:2], UPOS_BY_ZH_FLAG.get(flag[:1], "X"))


def ja_upos(parts: list[str]) -> str:
    first = parts[0] if parts else ""
    second = parts[1] if len(parts) > 1 else ""
    if first == "名詞":
        return "PROPN" if second == "固有名詞" else "NOUN"
    if first in ("動詞",):
        return "VERB"
    if first in ("形容詞", "形容動詞"):
        return "ADJ"
    if first in ("副詞",):
        return "ADV"
    if first in ("助詞",):
        return "ADP"
    if first in ("助動詞",):
        return "AUX"
    if first in ("接続詞",):
        return "CCONJ"
    if first in ("連体詞",):
        return "DET"
    if first in ("感動詞",):
        return "INTJ"
    if first in ("補助記号",):
        return "PUNCT"
    if first in ("記号",):
        return "SYM"
    return "X"


def ko_upos(tag: str) -> str:
    base = tag.split("-", 1)[0]
    if base in ("NNG", "NNB"):
        return "NOUN"
    if base == "NNP":
        return "PROPN"
    if base in ("NR",):
        return "NUM"
    if base in ("NP",):
        return "PRON"
    if base in ("VV", "XSV"):
        return "VERB"
    if base in ("VA", "XSA"):
        return "ADJ"
    if base in ("VX", "VCP", "VCN"):
        return "AUX"
    if base in ("MM",):
        return "DET"
    if base in ("MAG", "MAJ"):
        return "ADV"
    if base in ("IC",):
        return "INTJ"
    if base.startswith("J"):
        return "ADP"
    if base.startswith("E"):
        return "PART"
    if base.startswith("X"):
        return "PART"
    if base in ("SF", "SP", "SS", "SSO", "SSC", "SE", "SO", "SB"):
        return "PUNCT"
    if base in ("SW", "SL", "SH", "SN", "W_URL", "W_EMAIL", "W_HASHTAG", "W_MENTION", "W_SERIAL"):
        return "SYM" if base in ("SW", "SL", "SH") else "X"
    if base in ("W_EMOJI", "Z_CODA", "Z_SIOT"):
        return "SYM"
    return "X"


class Worker:
    def __init__(self) -> None:
        self.zh = None
        self.ja = None
        self.ko = None
        self._ko_user_words: tuple[str, ...] = ()
        self._ko_score: float | None = None

    def version(self, language: str) -> str:
        try:
            if language == "zh":
                return f"jieba {package_version('jieba')}"
            if language == "ja":
                return f"SudachiPy {package_version('SudachiPy')} / sudachidict_core {package_version('sudachidict_core')}"
            if language == "ko":
                return f"kiwipiepy {package_version('kiwipiepy')} / kiwipiepy-model {package_version('kiwipiepy-model')}"
        except Exception:
            pass
        return language

    def tokenize(self, language: str, text: str, user_words: list[str] | None = None) -> tuple[list[dict], list[dict], str, float | None]:
        if language == "zh":
            return self._zh(text), [], self.version("zh"), None
        if language == "ja":
            return self._ja(text), [], self.version("ja"), None
        if language == "ko":
            tokens = self._ko(text, user_words)
            return tokens, self._ko_morphemes, self.version("ko"), self._ko_score
        raise ValueError("unsupported language")

    def _zh(self, text: str) -> list[dict]:
        if self.zh is None:
            import jieba
            import jieba.posseg as pseg
            jieba.setLogLevel(60)
            self.zh = pseg
        tokens = []
        cursor = 0
        for item in self.zh.cut(text):
            surface = item.word
            if not surface:
                continue
            start = text.find(surface, cursor)
            if start < 0:
                start = cursor
            end = min(len(text), start + len(surface))
            if end <= start:
                continue
            tokens.append({
                "surface": surface,
                "lemma": surface,
                "upos": zh_upos(item.flag),
                "xpos": item.flag,
                "start": _utf16(text, start),
                "end": _utf16(text, end),
                "morphemes": [],
            })
            cursor = end
        return tokens

    def _ja(self, text: str) -> list[dict]:
        if self.ja is None:
            from sudachipy import Dictionary, SplitMode
            self.ja = (Dictionary().create(), SplitMode.C)
        tokenizer, mode = self.ja
        tokens = []
        for item in tokenizer.tokenize(text, mode):
            surface = item.surface()
            start = item.begin()
            end = item.end()
            if end <= start:
                continue
            parts = item.part_of_speech()
            tokens.append({
                "surface": surface,
                "lemma": item.dictionary_form(),
                "upos": ja_upos(parts),
                "xpos": ",".join(parts),
                "start": _utf16(text, start),
                "end": _utf16(text, end),
                "morphemes": [],
            })
        return tokens

    def _ko(self, text: str, user_words: list[str] | None = None) -> list[dict]:
        normalized_words = tuple(sorted({w.strip() for w in (user_words or []) if isinstance(w, str) and w.strip()}))
        if self.ko is None or normalized_words != self._ko_user_words:
            from kiwipiepy import Kiwi
            kiwi = Kiwi()
            for word in normalized_words:
                try:
                    kiwi.add_user_word(word, "NNP", 0.0)
                except Exception:
                    pass
            self.ko = kiwi
            self._ko_user_words = normalized_words

        self._ko_score = None
        analyzed = self.ko.analyze(text, top_n=1)
        if analyzed:
            raw, score = analyzed[0]
            try:
                self._ko_score = float(score)
            except Exception:
                self._ko_score = None
        else:
            raw = self.ko.tokenize(text)

        punct_tags = {"SF", "SP", "SS", "SSO", "SSC", "SE", "SO", "SW"}
        groups: list[list] = []
        for item in raw:
            base = item.tag.split("-", 1)[0]
            if base in punct_tags:
                groups.append([item])
                continue
            if (
                not groups
                or groups[-1][0].tag.split("-", 1)[0] in punct_tags
                or getattr(item, "word_position", None) != getattr(groups[-1][0], "word_position", None)
            ):
                groups.append([item])
            else:
                groups[-1].append(item)

        tokens = []
        self._ko_morphemes = []
        for group in groups:
            start = min(item.start for item in group)
            end = max(item.start + item.len for item in group)
            if end <= start:
                continue
            surface = text[start:end]
            lemma = None
            predicate = None
            for idx in range(len(group) - 1):
                left_base = group[idx].tag.split("-", 1)[0]
                right_base = group[idx + 1].tag.split("-", 1)[0]
                if left_base in ("NNG", "NNP", "XR") and right_base in ("XSV", "XSA"):
                    predicate = right_base
                    combined = group[idx].form + group[idx + 1].form
                    lemma = combined if combined.endswith("다") else combined + "다"
                    break
            content = next((item for item in group
                            if not item.tag.startswith(("J", "E", "S"))), group[0])
            content_tag = content.tag.split("-", 1)[0]
            if lemma is None:
                lemma = content.form
                if content_tag in ("VV", "VA", "VX", "VCP", "VCN", "XSV", "XSA") and not lemma.endswith("다"):
                    lemma += "다"
            morphemes = []
            for item in group:
                m_start = item.start
                m_end = item.start + item.len
                slice_text = text[m_start:m_end] if m_end > m_start else ""
                if m_end <= m_start:
                    mapping = "abstract"
                elif slice_text == item.form:
                    mapping = "exact"
                else:
                    mapping = "shared"
                morphemes.append({
                    "form": item.form,
                    "kind": item.tag,
                    "oov": bool(getattr(item, "oov", False)),
                    "score": float(item.score),
                    "mapping": mapping,
                    "start": _utf16(text, m_start),
                    "end": _utf16(text, m_end),
                })
            tokens.append({
                "surface": surface,
                "lemma": lemma,
                "upos": ko_upos(predicate or content.tag),
                "xpos": "+".join(item.tag for item in group),
                "start": _utf16(text, start),
                "end": _utf16(text, end),
                "morphemes": morphemes,
            })
        return tokens


def main() -> None:
    try:
        sys.stdout.reconfigure(encoding="utf-8", newline="\n")
        sys.stderr.reconfigure(encoding="utf-8", newline="\n")
    except Exception:
        pass
    worker = Worker()
    for line in sys.stdin:
        line = line.strip()
        if not line:
            continue
        request_id = None
        try:
            request = json.loads(line)
            request_id = request.get("id")
            language = request.get("language", "")
            text = request.get("text", "")
            user_words = request.get("userWords")
            if not isinstance(text, str) or not text:
                raise ValueError("empty text")
            tokens, morphemes, nlp_version, score = worker.tokenize(language, text, user_words)
            response = {"id": request_id, "ok": True, "version": nlp_version,
                        "tokens": tokens, "morphemes": morphemes}
            if score is not None:
                response["score"] = score
        except Exception as error:
            response = {"id": request_id, "ok": False, "error": f"{type(error).__name__}: {error}"}
        sys.stdout.write(json.dumps(response, ensure_ascii=False) + "\n")
        sys.stdout.flush()


if __name__ == "__main__":
    main()
