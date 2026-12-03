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
    def setUp(self):
        self.stderr = self.enterContext(patch.object(sys, "stderr", io.StringIO()))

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

        def prepare_korean(*, korean, report):
            self.assertTrue(korean)
            report("正在检查模型文件…")
            report("正在加载模型…")
            return korean_engine

        with (
            io.TextIOWrapper(io.BytesIO(payload), encoding="utf-8") as stdin,
            patch.object(sys, "stdin", stdin),
            patch.object(worker, "create_engine", side_effect=prepare_korean) as create_korean,
            patch.object(worker, "recognize", return_value=expected) as recognize,
        ):
            worker.serve(protocol)

        self.assertEqual([
            {"progress": "正在检查模型文件…"}, {"progress": "正在加载模型…"},
            {"ready": True}, expected, expected,
        ], [json.loads(line) for line in protocol.getvalue().splitlines()])
        self.assertEqual(1, create_korean.call_count)
        self.assertEqual(2, recognize.call_count)
        recognize.assert_called_with(korean_engine, "한글.bmp")

    def test_korean_prepare_without_progress_only_replies_ready(self):
        protocol = io.StringIO()
        request = b'{"command":"prepare","korean":true}\n'
        with (
            io.TextIOWrapper(io.BytesIO(request), encoding="utf-8") as stdin,
            patch.object(sys, "stdin", stdin),
            patch.object(worker, "create_engine") as create_korean,
        ):
            worker.serve(protocol)

        self.assertEqual({"ready": True}, json.loads(protocol.getvalue()))
        create_korean.assert_called_once_with(korean=True, report=None)

    def test_korean_engine_uses_server_detector_and_compact_recognizer(self):
        model_root = Path("custom model root")
        paddleocr = SimpleNamespace(PaddleOCR=dict)
        runtime = SimpleNamespace(get_available_providers=lambda: ["CPUExecutionProvider"])
        with (
            patch.dict(sys.modules, {"paddleocr": paddleocr, "onnxruntime": runtime}),
            patch.dict(os.environ, {"TRANSLATE_ASSISTANT_OCR_MODELS": str(model_root)}, clear=True),
        ):
            options = worker.create_engine(korean=True)

        self.assertEqual("cpu", options.get("device"))
        self.assertEqual("PP-OCRv5_server_det", options.get("text_detection_model_name"))
        self.assertEqual("korean_PP-OCRv5_mobile_rec", options.get("text_recognition_model_name"))
        self.assertEqual(str(model_root / "PP-OCRv5_server_det"), options.get("text_detection_model_dir"))
        self.assertEqual(str(model_root / "korean_PP-OCRv5_mobile_rec"), options.get("text_recognition_model_dir"))
        self.assertEqual("max", options.get("text_det_limit_type"))
        self.assertEqual(1280, options.get("text_det_limit_side_len"))

        *_, ready = map(json.loads, self.stderr.getvalue().splitlines())
        self.assertEqual("ready", ready["stage"])
        self.assertEqual("korean", ready["language"])
        self.assertEqual("korean_PP-OCRv5_mobile_rec", ready["recognition_model"])
        self.assertEqual(["Paddle CPU"], ready["providers"])

    def test_korean_cpu_prefers_onnxruntime_when_available(self):
        providers = ["CPUExecutionProvider"]
        session = Mock()
        session.get_providers.return_value = providers
        model = SimpleNamespace(runner=SimpleNamespace(session=session))
        create_pipeline = Mock(return_value=SimpleNamespace(paddlex_pipeline=SimpleNamespace(
            text_det_model=model, text_rec_model=model)))
        modules = {
            "paddleocr": SimpleNamespace(PaddleOCR=create_pipeline),
            "onnxruntime": SimpleNamespace(get_available_providers=lambda: providers),
        }
        with patch.dict(os.environ, {}, clear=True), patch.dict(sys.modules, modules):
            worker.create_engine(korean=True)

        options = create_pipeline.call_args.kwargs
        self.assertEqual("onnxruntime", options["engine"])
        self.assertEqual(providers, options["engine_config"]["providers"])
        self.assertEqual(4, options["engine_config"]["intra_op_num_threads"])
        *_, ready = map(json.loads, self.stderr.getvalue().splitlines())
        self.assertEqual(providers, ready["providers"])

    @staticmethod
    def native_pair(root):
        models = (root / "PP-OCRv5_server_det", root / "korean_PP-OCRv5_mobile_rec")
        for model, graph in zip(models, ("inference.json", "inference.pdmodel"), strict=True):
            model.mkdir(parents=True)
            for filename in ("inference.yml", "inference.pdiparams", graph):
                (model / filename).write_text("native fixture", encoding="utf-8")
        return models

    def test_korean_cpu_offline_uses_the_complete_native_cache(self):
        with tempfile.TemporaryDirectory() as directory:
            cache = Path(directory) / "official_models"
            detector, recognizer = self.native_pair(cache)
            resolve = Mock(side_effect=OSError("private network failure"))
            create_pipeline = Mock(side_effect=dict)
            stages = []
            modules = {
                "paddleocr": SimpleNamespace(PaddleOCR=create_pipeline),
                "onnxruntime": SimpleNamespace(get_available_providers=lambda: ["CPUExecutionProvider"]),
                "paddlex.inference.utils.official_models": SimpleNamespace(
                    official_models=SimpleNamespace(get_model_path=resolve)),
                "paddlex.utils.cache": SimpleNamespace(CACHE_DIR=directory),
            }
            with patch.dict(os.environ, {}, clear=True), patch.dict(sys.modules, modules):
                options = worker.create_engine(korean=True, report=stages.append)

        resolve.assert_called_once_with("PP-OCRv5_server_det", model_formats=("onnx",))
        self.assertNotIn("engine", options)
        self.assertEqual(str(detector), options["text_detection_model_dir"])
        self.assertEqual(str(recognizer), options["text_recognition_model_dir"])
        self.assertTrue(any("已缓存" in stage for stage in stages))
        diagnostics = [json.loads(line) for line in self.stderr.getvalue().splitlines()]
        fallback = next(event for event in diagnostics if event["stage"] == "fallback")
        self.assertEqual("OSError", fallback["error_type"])
        self.assertNotIn("private network failure", self.stderr.getvalue())

    def test_korean_cpu_onnx_session_failure_reuses_native_override(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            detector, recognizer = self.native_pair(root)
            for name in ("PP-OCRv5_server_det_onnx", "korean_PP-OCRv5_mobile_rec_onnx"):
                (root / name).mkdir()
            broken_model = root / "korean_PP-OCRv5_mobile_rec_onnx" / "inference.onnx"
            broken_model.write_bytes(b"incomplete checkpoint")
            create_pipeline = Mock(side_effect=[RuntimeError("private model path"), {}])
            modules = {
                "paddleocr": SimpleNamespace(PaddleOCR=create_pipeline),
                "onnxruntime": SimpleNamespace(get_available_providers=lambda: ["CPUExecutionProvider"]),
            }
            environment = {"TRANSLATE_ASSISTANT_OCR_MODELS": directory}
            with patch.dict(os.environ, environment, clear=True), patch.dict(sys.modules, modules):
                worker.create_engine(korean=True)

            self.assertEqual(b"incomplete checkpoint", broken_model.read_bytes())
        primary, fallback = [call.kwargs for call in create_pipeline.call_args_list]
        self.assertEqual("onnxruntime", primary["engine"])
        self.assertNotIn("engine", fallback)
        self.assertEqual(str(detector), fallback["text_detection_model_dir"])
        self.assertEqual(str(recognizer), fallback["text_recognition_model_dir"])
        self.assertNotIn("private model path", self.stderr.getvalue())

    def test_korean_cpu_does_not_retry_with_an_incomplete_native_pair(self):
        with tempfile.TemporaryDirectory() as directory:
            _, recognizer = self.native_pair(Path(directory) / "official_models")
            (recognizer / "inference.pdiparams").write_bytes(b"")
            create_pipeline = Mock(side_effect=RuntimeError("ONNX session creation failed"))
            modules = {
                "paddleocr": SimpleNamespace(PaddleOCR=create_pipeline),
                "onnxruntime": SimpleNamespace(get_available_providers=lambda: ["CPUExecutionProvider"]),
                "paddlex.utils.cache": SimpleNamespace(CACHE_DIR=directory),
            }
            with patch.dict(os.environ, {}, clear=True), patch.dict(sys.modules, modules):
                with self.assertRaisesRegex(RuntimeError, "ONNX session creation failed"):
                    worker.create_engine(korean=True)

        create_pipeline.assert_called_once()
        self.assertNotIn('"stage": "fallback"', self.stderr.getvalue())

    def test_korean_directml_failure_leaves_the_cpu_retry_to_the_desktop(self):
        create_pipeline = Mock(side_effect=RuntimeError("DirectML session creation failed"))
        modules = {
            "paddleocr": SimpleNamespace(PaddleOCR=create_pipeline),
            "onnxruntime": SimpleNamespace(get_available_providers=lambda: ["DmlExecutionProvider"]),
        }
        with (
            patch.dict(os.environ, {"TRANSLATE_ASSISTANT_OCR_DEVICE": "dml"}, clear=True),
            patch.dict(sys.modules, modules),
            patch.object(worker, "cached_native_models") as native_models,
        ):
            with self.assertRaisesRegex(RuntimeError, "DirectML session creation failed"):
                worker.create_engine(korean=True)

        native_models.assert_not_called()

    def test_korean_directml_uses_matching_onnx_recognizer(self):
        model_root = Path("custom model root")
        providers = ["DmlExecutionProvider", "CPUExecutionProvider"]
        session = Mock()
        session.get_providers.return_value = providers
        model = SimpleNamespace(runner=SimpleNamespace(session=session))
        create_pipeline = Mock(return_value=SimpleNamespace(paddlex_pipeline=SimpleNamespace(
            text_det_model=model, text_rec_model=model)))
        environment = {
            "TRANSLATE_ASSISTANT_OCR_MODELS": str(model_root),
            "TRANSLATE_ASSISTANT_OCR_DEVICE": "dml",
        }
        modules = {
            "paddleocr": SimpleNamespace(PaddleOCR=create_pipeline),
            "onnxruntime": SimpleNamespace(get_available_providers=lambda: providers),
        }
        with (
            patch.dict(os.environ, environment, clear=True),
            patch.dict(sys.modules, modules),
            patch.object(worker, "preferred_directml_adapter", return_value=1),
        ):
            worker.create_engine(korean=True)

        options = create_pipeline.call_args.kwargs
        self.assertEqual("onnxruntime", options.get("engine"))
        self.assertEqual(str(model_root / "korean_PP-OCRv5_mobile_rec_onnx"), options.get("text_recognition_model_dir"))
        *_, ready = map(json.loads, self.stderr.getvalue().splitlines())
        self.assertEqual(providers, ready["providers"])
        self.assertEqual(1, ready["adapter_id"])

    def test_progress_distinguishes_fetching_official_weights_from_loading(self):
        for cached in (False, True):
            with self.subTest(cached=cached), tempfile.TemporaryDirectory() as directory:
                det_dir = Path(directory) / "official_models" / "PP-OCRv5_server_det"
                rec_dir = Path(directory) / "official_models" / "korean_PP-OCRv5_mobile_rec"
                if cached:
                    det_dir.mkdir(parents=True)
                    rec_dir.mkdir()
                events = []

                def resolve(name, *, model_formats):
                    events.append((name, model_formats))
                    return Path(directory) / "official_models" / name

                def load(**options):
                    events.append(Path(options["text_recognition_model_dir"]))

                modules = {
                    "paddleocr": SimpleNamespace(PaddleOCR=load),
                    "paddlex.inference.utils.official_models": SimpleNamespace(
                        official_models=SimpleNamespace(get_model_path=resolve)),
                    "paddlex.utils.cache": SimpleNamespace(CACHE_DIR=directory),
                    "onnxruntime": None,
                }
                with patch.dict(sys.modules, modules), patch.dict(os.environ, {}, clear=True):
                    worker.create_engine(korean=True, report=events.append)

                expected = ["正在检查 PaddleOCR 韩文模型文件…"]
                if not cached:
                    expected.append("正在获取 PaddleOCR 韩文模型文件…")
                expected.extend([
                    ("PP-OCRv5_server_det", None),
                    ("korean_PP-OCRv5_mobile_rec", None),
                    "正在加载 PaddleOCR 韩文模型到内存…",
                    rec_dir,
                ])
                self.assertEqual(expected, events)

    def test_progress_keeps_a_custom_checkpoint_local(self):
        with tempfile.TemporaryDirectory() as directory:
            model_dir = Path(directory) / "korean_PP-OCRv5_mobile_rec"
            model_dir.mkdir()
            (Path(directory) / "PP-OCRv5_server_det").mkdir()
            paddleocr = SimpleNamespace(PaddleOCR=dict)
            stages = []
            with (
                patch.dict(sys.modules, {"paddleocr": paddleocr, "paddlex.inference.utils.official_models": None}),
                patch.dict(os.environ, {"TRANSLATE_ASSISTANT_OCR_MODELS": directory}, clear=True),
            ):
                options = worker.create_engine(korean=True, report=stages.append)

        self.assertEqual(str(model_dir), options["text_recognition_model_dir"])
        self.assertEqual([
            "正在检查 PaddleOCR 韩文模型文件…",
            "正在加载 PaddleOCR 韩文模型到内存…",
        ], stages)

    def test_inference_diagnostics_exclude_private_exception_content(self):
        protocol = io.StringIO()
        request = b'{"path":"private-image.bmp","korean":true}\n'
        with (
            io.TextIOWrapper(io.BytesIO(request), encoding="utf-8") as stdin,
            patch.object(sys, "stdin", stdin),
            patch.object(worker, "create_engine"),
            patch.object(worker, "recognize", side_effect=ValueError("private recognition text")),
        ):
            worker.serve(protocol)

        self.assertEqual({"error": "private recognition text"}, json.loads(protocol.getvalue()))
        self.assertNotIn("private", self.stderr.getvalue())
        diagnostic = json.loads(self.stderr.getvalue())
        self.assertEqual("inference", diagnostic["stage"])
        self.assertEqual("ValueError", diagnostic["error_type"])
        self.assertTrue(all(set(frame) == {"function", "line"} for frame in diagnostic["frames"]))
