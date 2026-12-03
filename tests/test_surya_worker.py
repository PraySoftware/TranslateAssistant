import io
import json
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path
from threading import Barrier
from unittest.mock import patch

from ocr import surya_worker


WORKER = Path(__file__).resolve().parents[1] / "ocr" / "surya_worker.py"


class SuryaWorkerTests(unittest.TestCase):
    def test_startup_resumes_missing_weight_ranges_without_refetching_completed_ranges(self):
        import numpy as np
        import requests
        from safetensors import safe_open
        from safetensors.numpy import save
        from surya.settings import settings

        chunk_size = 16 * 1024 * 1024
        valid = save({"test": np.full(chunk_size * 2, 31, dtype=np.uint8)})
        requested = []
        retry = False
        first_transfers = Barrier(3, timeout=5)

        def response_for(url, **options):
            response = requests.Response()
            response.url = url
            response.status_code = 200
            response.raw = io.BytesIO()
            if url.endswith("/manifest.json"):
                response.raw = io.BytesIO(b'{"files":["model.safetensors"]}')
                return response
            requested_range = options["headers"]["Range"]
            start, end = map(int, requested_range.removeprefix("bytes=").split("-"))
            requested.append((start, end))
            if requested_range != "bytes=0-0" and not retry:
                first_transfers.wait()
            if start == chunk_size and not retry:
                response.status_code = 503
                return response
            response.status_code = 206
            response.headers.update({"ETag": '"model-v1"', "Content-Range": f"bytes {start}-{end}/{len(valid)}"})
            response.raw = io.BytesIO(valid[start:end + 1])
            return response

        with tempfile.TemporaryDirectory() as directory:
            cache = Path(directory)
            weights = cache / "text_detection/v1/model.safetensors"

            def load():
                with safe_open(weights, framework="numpy") as tensors:
                    return tensors.get_tensor("test")[-1].item()

            with (
                patch.object(settings, "MODEL_CACHE_DIR", directory),
                patch.object(settings, "DETECTOR_MODEL_CHECKPOINT", "s3://text_detection/v1"),
                patch.object(settings, "RECOGNITION_MODEL_CHECKPOINT", "local-recognizer"),
                patch("surya.detection.DetectionPredictor", load),
                patch("surya.recognition.RecognitionPredictor", lambda: 42),
                patch("requests.get", side_effect=response_for),
            ):
                with self.assertRaisesRegex(RuntimeError, "Surya 模型"):
                    surya_worker.create_engine()
                self.assertFalse(weights.exists())
                self.assertIn((0, chunk_size - 1), requested)
                requested.clear()
                retry = True
                progress = []
                self.assertEqual((31, 42), surya_worker.create_engine(progress.append))
                self.assertEqual([(0, 0), (chunk_size, 2 * chunk_size - 1)], requested)
                self.assertIn("正在下载检测模型 · 16.0 / 32.0 MiB", progress)
                self.assertEqual("正在加载 Surya 模型…", progress[-1])
                self.assertEqual((31, 42), surya_worker.create_engine())
                self.assertEqual([(0, 0), (chunk_size, 2 * chunk_size - 1)], requested)
            self.assertEqual(valid, weights.read_bytes())

    def test_startup_replaces_truncated_weights_and_preserves_other_models(self):
        import numpy as np
        import requests
        from safetensors import safe_open
        from safetensors.numpy import save
        from surya.settings import settings

        valid = save({"test": np.array([42], dtype=np.int32)})
        with tempfile.TemporaryDirectory() as directory:
            cache = Path(directory)
            detector_path = cache / "text_detection/v1/model.safetensors"
            recognizer_path = cache / "text_recognition/v2/model.safetensors"
            for path, weights in ((detector_path, valid[:-1]), (recognizer_path, valid)):
                path.parent.mkdir(parents=True)
                path.write_bytes(weights)
                (path.parent / "manifest.json").write_text('{"files":["model.safetensors"]}', encoding="utf-8")
            def response_with(weights):
                response = requests.Response()
                response.status_code = 200
                response.raw = io.BytesIO(weights)
                return response

            def load(path):
                with safe_open(path, framework="numpy") as weights:
                    return weights.get_tensor("test").item()

            with (
                patch.object(settings, "MODEL_CACHE_DIR", directory),
                patch.object(settings, "DETECTOR_MODEL_CHECKPOINT", "s3://text_detection/v1"),
                patch.object(settings, "RECOGNITION_MODEL_CHECKPOINT", "s3://text_recognition/v2"),
                patch("surya.detection.DetectionPredictor", lambda: load(detector_path)),
                patch("surya.recognition.RecognitionPredictor", lambda: load(recognizer_path)),
                patch("requests.get", side_effect=[response_with(valid[:-1]), response_with(valid)]) as download,
            ):
                with self.assertRaisesRegex(RuntimeError, "Surya 模型权重修复失败"):
                    surya_worker.create_engine()
                self.assertEqual(valid[:-1], detector_path.read_bytes())
                self.assertFalse(detector_path.with_suffix(".part").exists())
                self.assertEqual((42, 42), surya_worker.create_engine())
                self.assertEqual((42, 42), surya_worker.create_engine())

            self.assertEqual(valid, detector_path.read_bytes())
            self.assertEqual(valid, recognizer_path.read_bytes())
            self.assertEqual(2, download.call_count)
            self.assertTrue(all(call.args[0].endswith("/text_detection/v1/model.safetensors") for call in download.call_args_list))

    def test_worker_recognizes_bitmap_and_preserves_word_positions(self):
        from PIL import Image, ImageDraw, ImageFont

        with tempfile.TemporaryDirectory() as directory:
            bitmap = Path(directory) / "样本.bmp"
            blank = Path(directory) / "空白.bmp"
            font = ImageFont.load_default(size=48)
            image = Image.new("RGB", (1000, 330), "white")
            image.save(blank)
            draw = ImageDraw.Draw(image)
            draw.text((55, 55), "First sentence. Second sentence.", fill="black", font=font)
            draw.text((55, 175), "Position is preserved.", fill="black", font=font)
            image.save(bitmap)

            requests = [
                "invalid JSON",
                json.dumps({"path": str(bitmap)}, ensure_ascii=False),
                json.dumps({"path": str(blank)}, ensure_ascii=False),
            ]
            worker = subprocess.run(
                [sys.executable, str(WORKER)],
                input="\n".join(requests) + "\n",
                capture_output=True,
                encoding="utf-8",
                timeout=300,
                check=True,
            )

        invalid, recognized, empty = map(json.loads, worker.stdout.splitlines())
        self.assertIn("error", invalid)
        self.assertEqual({"lines": []}, empty)
        lines = recognized["lines"]
        self.assertEqual(
            ["First sentence. Second sentence.", "Position is preserved."],
            [line["text"] for line in lines],
        )
        self.assertEqual(["First", "sentence.", "Second", "sentence."], [word["text"] for word in lines[0]["words"]])
        prefix = ""
        for word in lines[0]["words"]:
            self.assertEqual(4, len(word["region"]))
            center = sum(x for x, _ in word["region"]) / 4
            expected_center = 55 + font.getlength(prefix) + font.getlength(word["text"]) / 2
            self.assertAlmostEqual(expected_center, center, delta=24)
            prefix += word["text"] + " "


if __name__ == "__main__":
    unittest.main()
