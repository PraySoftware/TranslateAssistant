import os
import sys
import unittest
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import Mock, patch

from ocr import worker


class PaddleWorkerTests(unittest.TestCase):
    def create_engine(self, environment, create_pipeline=dict, runtime=None):
        paddleocr = SimpleNamespace(PaddleOCR=create_pipeline)
        with (
            patch.dict(os.environ, environment, clear=True),
            patch.dict(sys.modules, {"paddleocr": paddleocr, "onnxruntime": runtime}),
        ):
            return worker.create_engine()

    def test_default_uses_server_models_on_cpu(self):
        options = self.create_engine({})

        self.assertEqual("cpu", options["device"])
        self.assertEqual("PP-OCRv5_server_det", options["text_detection_model_name"])
        self.assertEqual("PP-OCRv5_server_rec", options["text_recognition_model_name"])
        self.assertNotIn("text_detection_model_dir", options)
        self.assertNotIn("text_recognition_model_dir", options)

    def test_custom_model_root_loads_the_server_models(self):
        model_root = Path("local models")
        options = self.create_engine({"TRANSLATE_ASSISTANT_OCR_MODELS": str(model_root)})

        self.assertEqual(str(model_root / "PP-OCRv5_server_det"), options["text_detection_model_dir"])
        self.assertEqual(str(model_root / "PP-OCRv5_server_rec"), options["text_recognition_model_dir"])

    @staticmethod
    def directml_pipeline(detector_providers, recognizer_providers):
        detector = Mock()
        detector.get_providers.return_value = detector_providers
        recognizer = Mock()
        recognizer.get_providers.return_value = recognizer_providers
        return SimpleNamespace(paddlex_pipeline=SimpleNamespace(
            text_det_model=SimpleNamespace(runner=SimpleNamespace(session=detector)),
            text_rec_model=SimpleNamespace(runner=SimpleNamespace(session=recognizer)),
        ))

    def test_directml_uses_server_onnx_models(self):
        providers = ["DmlExecutionProvider", "CPUExecutionProvider"]
        runtime = SimpleNamespace(get_available_providers=lambda: providers)
        engine = self.directml_pipeline(providers, providers)
        create_pipeline = Mock(return_value=engine)
        model_root = Path("local models")

        with patch.object(worker.sys, "platform", "linux"):
            result = self.create_engine({
                "TRANSLATE_ASSISTANT_OCR_DEVICE": "dml",
                "TRANSLATE_ASSISTANT_OCR_MODELS": str(model_root),
            }, create_pipeline, runtime)

        self.assertIs(engine, result)
        options = create_pipeline.call_args.kwargs
        self.assertEqual("onnxruntime", options["engine"])
        self.assertEqual(providers, options["engine_config"]["providers"])
        self.assertEqual([{"device_id": 0}, {}], options["engine_config"]["provider_options"])
        self.assertFalse(options["engine_config"]["enable_mem_pattern"])
        self.assertEqual("sequential", options["engine_config"]["execution_mode"])
        self.assertEqual(str(model_root / "PP-OCRv5_server_det_onnx"), options["text_detection_model_dir"])
        self.assertEqual(str(model_root / "PP-OCRv5_server_rec_onnx"), options["text_recognition_model_dir"])
        engine.paddlex_pipeline.text_det_model.runner.session.disable_fallback.assert_called_once_with()
        engine.paddlex_pipeline.text_rec_model.runner.session.disable_fallback.assert_called_once_with()

    def test_directml_chooses_hardware_adapter_with_most_dedicated_memory(self):
        providers = ["DmlExecutionProvider", "CPUExecutionProvider"]
        runtime = SimpleNamespace(get_available_providers=lambda: providers)
        engine = self.directml_pipeline(providers, providers)
        create_pipeline = Mock(return_value=engine)
        # An integrated GPU, a software adapter, and two discrete GPUs.
        adapters = [(0, 256 << 20, False), (1, 64 << 30, True), (2, 8 << 30, False), (3, 4 << 30, False)]

        with patch.object(worker, "dxgi_adapters", return_value=adapters):
            self.create_engine({"TRANSLATE_ASSISTANT_OCR_DEVICE": "dml"}, create_pipeline, runtime)

        engine_config = create_pipeline.call_args.kwargs["engine_config"]
        self.assertEqual([{"device_id": 2}, {}], engine_config["provider_options"])

    def test_directml_defaults_to_adapter_zero_when_enumeration_fails(self):
        providers = ["DmlExecutionProvider", "CPUExecutionProvider"]
        runtime = SimpleNamespace(get_available_providers=lambda: providers)
        engine = self.directml_pipeline(providers, providers)
        create_pipeline = Mock(return_value=engine)

        with patch.object(worker, "dxgi_adapters", side_effect=OSError("DXGI failure")):
            self.create_engine({"TRANSLATE_ASSISTANT_OCR_DEVICE": "dml"}, create_pipeline, runtime)

        engine_config = create_pipeline.call_args.kwargs["engine_config"]
        self.assertEqual([{"device_id": 0}, {}], engine_config["provider_options"])

    def test_directml_provider_missing_fails_before_creating_models(self):
        runtime = SimpleNamespace(get_available_providers=lambda: ["CPUExecutionProvider"])
        create_pipeline = Mock()

        with self.assertRaisesRegex(RuntimeError, "DirectML"):
            self.create_engine({"TRANSLATE_ASSISTANT_OCR_DEVICE": "dml"}, create_pipeline, runtime)

        create_pipeline.assert_not_called()

    def test_directml_detects_when_a_model_session_falls_back_to_cpu(self):
        providers = ["DmlExecutionProvider", "CPUExecutionProvider"]
        runtime = SimpleNamespace(get_available_providers=lambda: providers)
        engine = self.directml_pipeline(providers, ["CPUExecutionProvider"])
        create_pipeline = Mock(return_value=engine)

        with self.assertRaisesRegex(RuntimeError, "DirectML"):
            self.create_engine({"TRANSLATE_ASSISTANT_OCR_DEVICE": "dml"}, create_pipeline, runtime)
