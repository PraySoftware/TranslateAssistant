import io
import json
import os
import sys
import unittest
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import Mock, patch

from ocr import worker


class KoreanPaddleWorkerTests(unittest.TestCase):
    def test_korean_request_loads_only_the_korean_engine_and_keeps_it_ready(self):
        requests = [
            {"command": "prepare", "korean": True, "reportProgress": True},
            {"path": "한글.bmp", "korean": True},
            {"path": "한글.bmp", "korean": True},
        ]
        payload = "".join(json.dumps(request) + "\n" for request in requests).encode("utf-8")
        protocol = io.StringIO()
        korean_engine = object()
        expected = {"lines": [{"text": "한글"}]}
        with (
            io.TextIOWrapper(io.BytesIO(payload), encoding="utf-8") as stdin,
            patch.object(sys, "stdin", stdin),
            patch.object(worker, "create_engine") as create_general,
            patch.object(worker, "create_korean_engine", return_value=korean_engine) as create_korean,
            patch.object(worker, "recognize_korean", return_value=expected) as recognize,
        ):
            worker.serve(protocol)

        progress, *replies = [json.loads(line) for line in protocol.getvalue().splitlines()]
        self.assertIn("PaddleOCR-VL", progress["progress"])
        self.assertEqual([{"ready": True}, expected, expected], replies)
        create_general.assert_not_called()
        create_korean.assert_called_once_with()
        self.assertEqual(2, recognize.call_count)
        recognize.assert_called_with(korean_engine, "한글.bmp")

    def test_korean_engine_uses_official_vl_checkpoint_and_cpu(self):
        model_root = Path("custom model root")
        paddleocr = SimpleNamespace(PaddleOCRVL=dict)
        with (
            patch.dict(sys.modules, {"paddleocr": paddleocr}),
            patch.dict(os.environ, {"TRANSLATE_ASSISTANT_OCR_MODELS": str(model_root)}, clear=True),
        ):
            options = worker.create_korean_engine()

        self.assertEqual("v1.8", options.get("pipeline_version"))
        self.assertEqual("cpu", options.get("device"))
        self.assertEqual("native", options.get("vl_rec_backend"))
        self.assertIs(False, options.get("use_layout_detection"))
        self.assertEqual(str(model_root / "PaddleOCR-VL-1.8"), options.get("vl_rec_model_dir"))

    def test_spotting_returns_model_text_geometry_and_empty_word_lists(self):
        image = object()
        quad = [[11, 12], [45, 10], [44, 25], [10, 24]]
        engine = Mock()
        engine.predict.return_value = [{"spotting_res": {
            "rec_texts": ["한글 인식", ""],
            "rec_polys": [quad, quad],
        }}]
        with patch.object(worker, "load_image", return_value=image):
            result = worker.recognize_korean(engine, "한글.bmp")

        self.assertEqual({"lines": [{"text": "한글 인식", "region": quad, "score": 0.0, "words": []}]}, result)
        engine.predict.assert_called_once_with(image, prompt_label="spotting")
