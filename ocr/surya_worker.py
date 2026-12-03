import argparse
import json
import os
import re
import sys


FORMATTING_TAGS = re.compile(r"</?(?:b|i|u|del|mark|sub|sup|small|code)>|<br\s*/?>")


def create_engine():
    os.environ.setdefault("TORCH_DEVICE", "cpu")
    os.environ.setdefault("DISABLE_TQDM", "true")
    from surya.detection import DetectionPredictor
    from surya.recognition import RecognitionPredictor

    return DetectionPredictor(), RecognitionPredictor()


def recognize(engine, image_path):
    from PIL import Image

    detector, recognizer = engine
    with Image.open(image_path) as source, source.convert("RGB") as image:
        results = recognizer(
            [image],
            det_predictor=detector,
            sort_lines=True,
            math_mode=False,
            return_words=True,
        )

    # Surya 0.14 returns no result object when its detector finds no text.
    if not results:
        return {"lines": []}
    (result,) = results
    lines = []
    for line in result.text_lines:
        text = FORMATTING_TAGS.sub("", line.text).strip()
        if text:
            lines.append({
                "text": text,
                "score": line.confidence,
                "region": line.polygon,
                "words": [
                    {"text": word.text, "region": word.polygon}
                    for word in line.words or []
                    if word.bbox_valid and word.text.strip()
                ],
            })
    return {"lines": lines}


def serve(protocol):
    engine = None
    for raw in sys.stdin.buffer:
        try:
            request = json.loads(raw)
            prepare = request.get("command") == "prepare"
            if not prepare:
                image_path = request["path"]
                if not isinstance(image_path, str) or not image_path:
                    raise ValueError("path must be a non-empty string")
            if engine is None:
                engine = create_engine()
            reply = {"ready": True} if prepare else recognize(engine, image_path)
            response = json.dumps(reply, ensure_ascii=False, allow_nan=False)
        except Exception as error:
            response = json.dumps({"error": str(error) or type(error).__name__}, ensure_ascii=False)
        print(response, file=protocol, flush=True)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--warmup", action="store_true", help="Load and cache OCR models")
    options = parser.parse_args()
    # Reserve the original stdout for JSON before native OCR libraries are loaded.
    with os.fdopen(
        os.dup(sys.stdout.fileno()), "w", encoding="utf-8", errors="backslashreplace"
    ) as protocol:
        os.dup2(sys.stderr.fileno(), sys.stdout.fileno())
        if options.warmup:
            create_engine()
        else:
            serve(protocol)


if __name__ == "__main__":
    main()
