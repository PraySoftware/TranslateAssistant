import argparse
import json
import os
import re
import sys
import traceback

if __package__:
    from .surya_model_cache import prepare_s3_model
else:
    from surya_model_cache import prepare_s3_model


FORMATTING_TAGS = re.compile(r"</?(?:b|i|u|del|mark|sub|sup|small|code)>|<br\s*/?>")


def configure_device() -> tuple[int, int, int] | None:
    device = os.environ.get("TRANSLATE_ASSISTANT_OCR_DEVICE")
    if device is None:
        os.environ.setdefault("TORCH_DEVICE", "cpu")
        return None
    if device not in ("cpu", "cuda", "mps"):
        raise ValueError(f"Unsupported Surya device: {device!r}")

    os.environ["TORCH_DEVICE"] = device
    if device == "cpu":
        return None
    if device == "mps":
        os.environ.setdefault("PYTORCH_ENABLE_MPS_FALLBACK", "1")

    import torch

    backend = torch.cuda if device == "cuda" else torch.backends.mps
    if not backend.is_available():
        raise RuntimeError(f"Surya {device.upper()} is unavailable")
    try:
        # A successful device query alone does not verify kernel execution.
        sample = torch.ones(1, device=device, dtype=torch.float16)
        if sample.add_(1).item() != 2:
            raise RuntimeError("device returned an unexpected test value")
        if (
            device == "cuda"
            and torch.cuda.get_device_properties(device).total_memory > 4 * 1024**3
        ):
            return 4, 16, 4096
        return 2, 8, 2048
    except Exception as error:
        raise RuntimeError(f"Surya {device.upper()} initialization failed: {error}") from error


def create_engine(report=None):
    limits = configure_device()
    os.environ.setdefault("DISABLE_TQDM", "true")
    from surya.settings import settings

    if limits is not None:
        # Surya 0.14.7 captures device and predictor batch defaults at import.
        # Limit GPU memory used for detection batches and recognition attention.
        names = ("DETECTOR_BATCH_SIZE", "RECOGNITION_BATCH_SIZE", "RECOGNITION_CHUNK_SIZE")
        for name, limit in zip(names, limits):
            if getattr(settings, name) is None:
                setattr(settings, name, limit)

    from surya.detection import DetectionPredictor
    from surya.recognition import RecognitionPredictor

    prepare_s3_model(settings.DETECTOR_MODEL_CHECKPOINT, "检测", report)
    prepare_s3_model(settings.RECOGNITION_MODEL_CHECKPOINT, "识别", report)
    if report is not None:
        report("正在加载 Surya 模型…")
    engine = DetectionPredictor(), RecognitionPredictor()
    print(json.dumps({"engine": "Surya", "event": "model_ready", "device": settings.TORCH_DEVICE_MODEL}),
          file=sys.stderr, flush=True)
    return engine


def recognize(engine, image_path, *, selection=False):
    from PIL import Image

    detector, recognizer = engine
    with Image.open(image_path) as source, source.convert("RGB") as image:
        source_boxes = {"bboxes": [[[0, 0, image.width, image.height]]]} if selection else {"det_predictor": detector}
        results = recognizer(
            [image],
            **source_boxes,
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
        stage = "request"
        try:
            request = json.loads(raw)
            prepare = request.get("command") == "prepare"
            if not prepare:
                image_path = request["path"]
                if not isinstance(image_path, str) or not image_path:
                    raise ValueError("path must be a non-empty string")
            if engine is None:
                stage = "prepare"
                if prepare and request.get("reportProgress") is True:
                    def report(message):
                        print(json.dumps({"progress": message}, ensure_ascii=False), file=protocol, flush=True)
                    engine = create_engine(report)
                else:
                    engine = create_engine()
            stage = "prepare" if prepare else "recognize"
            if prepare:
                reply = {"ready": True}
            elif request.get("selection") is True:
                reply = recognize(engine, image_path, selection=True)
            else:
                reply = recognize(engine, image_path)
            response = json.dumps(reply, ensure_ascii=False, allow_nan=False)
        except Exception as error:
            print(json.dumps({
                "engine": "Surya",
                "event": "error",
                "stage": stage,
                "error_type": type(error).__name__,
                "frames": [f"{os.path.basename(frame.filename)}:{frame.lineno} {frame.name}"
                           for frame in traceback.extract_tb(error.__traceback__)[-8:]],
            }), file=sys.stderr, flush=True)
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
