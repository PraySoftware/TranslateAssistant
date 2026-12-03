import io
import json
import os
import subprocess
import sys
import textwrap
import unittest
from contextlib import redirect_stderr
from types import SimpleNamespace
from unittest.mock import patch

import torch

from ocr import surya_worker


DEVICE_ENV = "TRANSLATE_ASSISTANT_OCR_DEVICE"


def prepare_reply():
    request = io.TextIOWrapper(io.BytesIO(b'{"command":"prepare"}\n'))
    protocol = io.StringIO()
    with request, patch("sys.stdin", request):
        surya_worker.serve(protocol)
    return json.loads(protocol.getvalue())


class SuryaDeviceTests(unittest.TestCase):
    def test_prepare_failure_diagnostics_keep_stack_without_private_payload(self):
        stderr = io.StringIO()
        with (
            patch.object(surya_worker, "create_engine", side_effect=RuntimeError("private payload")),
            redirect_stderr(stderr),
        ):
            self.assertEqual({"error": "private payload"}, prepare_reply())
        event = json.loads(stderr.getvalue())
        self.assertEqual("Surya", event["engine"])
        self.assertEqual("prepare", event["stage"])
        self.assertEqual("RuntimeError", event["error_type"])
        self.assertIn("serve", event["frames"][0])
        self.assertNotIn("private payload", stderr.getvalue())

    def test_unavailable_accelerator_returns_prepare_error_before_downloads(self):
        for device, backend in (("cuda", torch.cuda), ("mps", torch.backends.mps)):
            with (
                self.subTest(device=device),
                patch.dict(os.environ, {DEVICE_ENV: device}),
                patch.object(backend, "is_available", return_value=False),
                patch.object(surya_worker, "prepare_s3_model", side_effect=RuntimeError("download started")) as download,
            ):
                reply = prepare_reply()
                self.assertIn(device.upper(), reply.get("error", ""))
                self.assertNotIn("ready", reply)
                download.assert_not_called()

    def test_cuda_driver_failure_returns_original_detail_for_cpu_retry(self):
        with (
            patch.dict(os.environ, {DEVICE_ENV: "cuda"}),
            patch.object(torch.cuda, "is_available", return_value=True),
            patch.object(torch, "ones", side_effect=RuntimeError("driver rejected kernel")),
            patch.object(surya_worker, "prepare_s3_model", side_effect=RuntimeError("download started")),
        ):
            reply = prepare_reply()
            self.assertIn("driver rejected kernel", reply.get("error", ""))

    def test_app_cpu_overrides_standalone_torch_device(self):
        with patch.dict(os.environ, {DEVICE_ENV: "cpu", "TORCH_DEVICE": "cuda"}):
            surya_worker.configure_device()
            self.assertEqual("cpu", os.environ["TORCH_DEVICE"])

    def test_standalone_torch_device_is_preserved(self):
        with patch.dict(os.environ, {"TORCH_DEVICE": "cuda:1"}):
            os.environ.pop(DEVICE_ENV, None)
            surya_worker.configure_device()
            self.assertEqual("cuda:1", os.environ["TORCH_DEVICE"])

    def test_cuda_batch_defaults_scale_for_four_and_eight_gib(self):
        ones = torch.ones
        for gib, detector, recognition, chunk in ((4, 2, 8, 2048), (8, 4, 16, 4096)):
            with (
                self.subTest(gib=gib),
                patch.dict(os.environ, {DEVICE_ENV: "cuda", "TORCH_DEVICE": "cpu"}),
                patch.object(torch.cuda, "is_available", return_value=True),
                patch.object(torch, "ones", side_effect=lambda *shape, **opts: ones(*shape, dtype=opts["dtype"])),
                patch.object(torch.cuda, "get_device_properties", return_value=SimpleNamespace(total_memory=gib * 1024**3)),
            ):
                self.assertEqual((detector, recognition, chunk), surya_worker.configure_device())
                self.assertEqual("cuda", os.environ["TORCH_DEVICE"])

    def test_mps_enables_cpu_fallback_before_first_gpu_operation(self):
        ones = torch.ones

        def allocate(*shape, device, dtype):
            self.assertEqual("mps", device)
            self.assertEqual("1", os.environ.get("PYTORCH_ENABLE_MPS_FALLBACK"))
            return ones(*shape, dtype=dtype)

        with (
            patch.dict(os.environ, {DEVICE_ENV: "mps"}),
            patch.object(torch.backends.mps, "is_available", return_value=True),
            patch.object(torch, "ones", side_effect=allocate),
        ):
            os.environ.pop("PYTORCH_ENABLE_MPS_FALLBACK", None)
            self.assertEqual((2, 8, 2048), surya_worker.configure_device())

    def test_predictors_capture_selected_device_before_loading_weights(self):
        script = textwrap.dedent("""
            import inspect
            from unittest.mock import patch

            import torch

            from ocr import surya_worker

            class WeightsSkipped(Exception):
                pass

            def inspect_predictors(*args):
                from surya.detection import DetectionPredictor
                from surya.recognition import RecognitionPredictor
                from surya.recognition.loader import RecognitionModelLoader
                from surya.settings import settings

                assert settings.TORCH_DEVICE_MODEL == "mps"
                assert DetectionPredictor.torch_dtype == torch.float16
                assert DetectionPredictor.batch_size == 2
                assert RecognitionPredictor.batch_size == 5
                assert settings.RECOGNITION_CHUNK_SIZE == 2048
                for predictor in (DetectionPredictor, RecognitionPredictor, RecognitionModelLoader.processor):
                    assert inspect.signature(predictor).parameters["device"].default == "mps"
                raise WeightsSkipped

            ones = torch.ones

            def allocate(*shape, **options):
                if options.get("device") == "mps":
                    options["device"] = "cpu"
                return ones(*shape, **options)

            try:
                with (patch.object(torch.backends.mps, "is_available", return_value=True),
                      patch.object(torch, "ones", side_effect=allocate),
                      patch.object(surya_worker, "prepare_s3_model", side_effect=inspect_predictors)):
                    surya_worker.create_engine()
            except WeightsSkipped:
                pass
            else:
                raise AssertionError("prepare did not reach weight loading")
        """)
        env = os.environ.copy()
        env.pop("DETECTOR_BATCH_SIZE", None)
        env.pop("RECOGNITION_CHUNK_SIZE", None)
        env.update({DEVICE_ENV: "mps", "TORCH_DEVICE": "cpu", "RECOGNITION_BATCH_SIZE": "5"})
        result = subprocess.run([sys.executable, "-c", script], env=env, capture_output=True, text=True, timeout=30)
        self.assertEqual(0, result.returncode, result.stderr)


if __name__ == "__main__":
    unittest.main()
