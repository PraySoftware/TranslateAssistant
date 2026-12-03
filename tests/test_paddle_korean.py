import io
import json
import os
import sys
import tempfile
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

        def prepare_korean(report):
            report("正在检查模型文件…")
            report("正在加载模型…")
            return korean_engine

        with (
            io.TextIOWrapper(io.BytesIO(payload), encoding="utf-8") as stdin,
            patch.object(sys, "stdin", stdin),
            patch.object(worker, "create_engine") as create_general,
            patch.object(worker, "create_korean_engine", side_effect=prepare_korean) as create_korean,
            patch.object(worker, "recognize_korean", return_value=expected) as recognize,
        ):
            worker.serve(protocol)

        self.assertEqual([
            {"progress": "正在检查模型文件…"}, {"progress": "正在加载模型…"},
            {"ready": True}, expected, expected,
        ], [json.loads(line) for line in protocol.getvalue().splitlines()])
        create_general.assert_not_called()
        self.assertEqual(1, create_korean.call_count)
        self.assertEqual(2, recognize.call_count)
        recognize.assert_called_with(korean_engine, "한글.bmp")

    def test_korean_prepare_without_progress_only_replies_ready(self):
        protocol = io.StringIO()
        request = b'{"command":"prepare","korean":true}\n'
        with (
            io.TextIOWrapper(io.BytesIO(request), encoding="utf-8") as stdin,
            patch.object(sys, "stdin", stdin),
            patch.object(worker, "create_korean_engine") as create_korean,
        ):
            worker.serve(protocol)

        self.assertEqual({"ready": True}, json.loads(protocol.getvalue()))
        create_korean.assert_called_once_with(None)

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

    def test_progress_distinguishes_fetching_official_weights_from_loading(self):
        for cached in (False, True):
            with self.subTest(cached=cached), tempfile.TemporaryDirectory() as directory:
                model_dir = Path(directory) / "official_models" / "PaddleOCR-VL-1.8"
                if cached:
                    model_dir.mkdir(parents=True)
                events = []

                def resolve(name, *, model_formats):
                    events.append((name, model_formats))
                    return model_dir

                def load(**options):
                    events.append(Path(options["vl_rec_model_dir"]))

                modules = {
                    "paddleocr": SimpleNamespace(PaddleOCRVL=load),
                    "paddlex.inference.utils.official_models": SimpleNamespace(
                        official_models=SimpleNamespace(get_model_path=resolve)),
                    "paddlex.utils.cache": SimpleNamespace(CACHE_DIR=directory),
                }
                with patch.dict(sys.modules, modules), patch.dict(os.environ, {}, clear=True):
                    worker.create_korean_engine(events.append)

                expected = ["正在检查 PaddleOCR-VL 韩文模型文件…"]
                if not cached:
                    expected.append("正在获取 PaddleOCR-VL 韩文模型（首次可能下载约 1.9 GB）…")
                expected.extend([
                    ("PaddleOCR-VL-1.8-0.9B", ("safetensors", "paddle_dyn")),
                    "正在加载 PaddleOCR-VL 韩文模型到内存…",
                    model_dir,
                ])
                self.assertEqual(expected, events)

    def test_progress_keeps_a_custom_checkpoint_local(self):
        with tempfile.TemporaryDirectory() as directory:
            model_dir = Path(directory) / "PaddleOCR-VL-1.8"
            model_dir.mkdir()
            paddleocr = SimpleNamespace(PaddleOCRVL=dict)
            stages = []
            with (
                patch.dict(sys.modules, {"paddleocr": paddleocr, "paddlex.inference.utils.official_models": None}),
                patch.dict(os.environ, {"TRANSLATE_ASSISTANT_OCR_MODELS": directory}, clear=True),
            ):
                options = worker.create_korean_engine(stages.append)

        self.assertEqual(str(model_dir), options["vl_rec_model_dir"])
        self.assertEqual([
            "正在检查 PaddleOCR-VL 韩文模型文件…",
            "正在加载 PaddleOCR-VL 韩文模型到内存…",
        ], stages)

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
