import argparse
import json
import os
import re
import sys
from pathlib import Path
from tempfile import TemporaryDirectory


FORMATTING_TAGS = re.compile(r"</?(?:b|i|u|del|mark|sub|sup|small|code)>|<br\s*/?>")


def create_engine():
    os.environ.setdefault("TORCH_DEVICE", "cpu")
    os.environ.setdefault("DISABLE_TQDM", "true")
    from surya.detection import DetectionPredictor
    from surya.recognition import RecognitionPredictor
    from surya.settings import settings

    return (
        load_predictor(DetectionPredictor, settings.DETECTOR_MODEL_CHECKPOINT),
        load_predictor(RecognitionPredictor, settings.RECOGNITION_MODEL_CHECKPOINT),
    )


def load_predictor(predictor, checkpoint):
    from safetensors import SafetensorError, safe_open
    from surya.common.s3 import S3DownloaderMixin, join_urls
    from surya.settings import settings

    try:
        return predictor()
    except SafetensorError:
        if not checkpoint.startswith(S3DownloaderMixin.s3_prefix):
            raise

        weights = Path(S3DownloaderMixin.get_local_path(checkpoint)) / "model.safetensors"
        if not weights.is_file():
            raise

        # Surya 0.14 accepts a cached model if its manifest lists existing files.
        # A failed load can leave the same truncated weights in use on every retry.
        try:
            with safe_open(weights, framework="pt"):
                pass
        except SafetensorError:
            model_path = checkpoint.removeprefix(S3DownloaderMixin.s3_prefix)
            url = join_urls(settings.S3_BASE_URL, f"{model_path}/{weights.name}")
            try:
                replace_damaged_weights(weights, url)
            except (OSError, SafetensorError) as error:
                raise RuntimeError("Surya 模型权重修复失败，请检查网络连接和可用磁盘空间后重试。") from error

    return predictor()


def replace_damaged_weights(weights, url):
    import requests
    from safetensors import safe_open

    with TemporaryDirectory(prefix=".repair-", dir=weights.parent) as directory:
        download = Path(directory) / weights.name
        with requests.get(url, stream=True, timeout=(20, 60), headers={"Cache-Control": "no-cache"}) as response:
            response.raise_for_status()
            if response.status_code != 200:
                raise OSError(f"Incomplete model download (HTTP {response.status_code})")
            with download.open("wb") as output:
                for chunk in response.iter_content(chunk_size=1024 * 1024):
                    output.write(chunk)

        with safe_open(download, framework="pt"):
            pass
        try:
            download.replace(weights)
        except PermissionError:
            # On Windows another worker may have repaired and opened the file first.
            with safe_open(weights, framework="pt"):
                pass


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
