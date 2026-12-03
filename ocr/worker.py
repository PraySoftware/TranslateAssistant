import argparse
import json
import os
import sys
from pathlib import Path


def create_engine():
    os.environ.setdefault("PADDLE_PDX_DISABLE_MODEL_SOURCE_CHECK", "True")
    from paddleocr import PaddleOCR

    detection_name = "PP-OCRv5_mobile_det"
    recognition_name = "PP-OCRv5_mobile_rec"
    model_root = os.environ.get("TRANSLATE_ASSISTANT_OCR_MODELS")
    local_models = {}
    if model_root:
        local_models = {
            "text_detection_model_dir": str(Path(model_root) / detection_name),
            "text_recognition_model_dir": str(Path(model_root) / recognition_name),
        }

    return PaddleOCR(
        device="cpu",
        text_detection_model_name=detection_name,
        text_recognition_model_name=recognition_name,
        use_doc_orientation_classify=False,
        use_doc_unwarping=False,
        use_textline_orientation=False,
        enable_mkldnn=False,
        **local_models,
    )


def points(region):
    return [[float(x), float(y)] for x, y in region]


def recognize(engine, image_path):
    import cv2
    import numpy as np

    image = cv2.imdecode(np.fromfile(image_path, dtype=np.uint8), cv2.IMREAD_COLOR)
    if image is None:
        raise ValueError("无法读取待识别图像。")

    lines = []
    for result in engine.predict(image, return_word_box=True):
        texts = result["rec_texts"]
        word_texts = result.get("text_word", [[] for _ in texts])
        word_regions = result.get("text_word_region", [[] for _ in texts])
        for index, (text, score, poly) in enumerate(
            zip(texts, result["rec_scores"], result["rec_polys"], strict=True)
        ):
            words = []
            if index < len(word_texts) and index < len(word_regions):
                for word, region in zip(word_texts[index], word_regions[index]):
                    words.append({"text": str(word), "region": points(region)})
            lines.append({"text": text, "score": float(score), "region": points(poly), "words": words})
    return {"lines": lines}


def serve():
    # Keep native runtime diagnostics off the protocol stream, too.
    with os.fdopen(os.dup(sys.stdout.fileno()), "w", encoding="utf-8", buffering=1) as protocol:
        os.dup2(sys.stderr.fileno(), sys.stdout.fileno())
        engine = None
        for raw in sys.stdin:
            try:
                request = json.loads(raw)
                if engine is None:
                    engine = create_engine()
                reply = recognize(engine, request["path"])
            except Exception as error:
                reply = {"error": str(error) or type(error).__name__}
            print(json.dumps(reply, ensure_ascii=False, allow_nan=False), file=protocol, flush=True)


if __name__ == "__main__":
    options = argparse.ArgumentParser()
    options.add_argument("--warmup", action="store_true", help="Load and cache OCR models")
    if options.parse_args().warmup:
        create_engine()
    else:
        serve()
