import io
import json
import unittest
from unittest.mock import patch

from ocr import surya_worker, worker


class WorkerPreparationTests(unittest.TestCase):
    def test_repeated_prepare_and_recognition_use_one_engine(self):
        for module in (worker, surya_worker):
            with self.subTest(worker=module.__name__):
                engine = object()
                lines = {"lines": [{"text": "Café"}]}
                with patch.object(module, "create_engine", return_value=engine) as create:
                    with patch.object(module, "recognize", return_value=lines) as recognize:
                        replies = self.serve(module, {"command": "prepare"}, {"command": "prepare"}, {"path": "café.bmp"})

                self.assertEqual([{"ready": True}, {"ready": True}, lines], replies)
                create.assert_called_once_with()
                recognize.assert_called_once_with(engine, "café.bmp")

    def test_failed_preparation_reports_the_error_and_can_retry(self):
        for module in (worker, surya_worker):
            with self.subTest(worker=module.__name__):
                with patch.object(module, "create_engine", side_effect=[RuntimeError("models unavailable"), object()]):
                    replies = self.serve(module, {"command": "prepare"}, {"command": "prepare"})

                self.assertEqual([{"error": "models unavailable"}, {"ready": True}], replies)

    @staticmethod
    def serve(module, *requests):
        payload = "".join(json.dumps(request, ensure_ascii=False) + "\n" for request in requests)
        with io.TextIOWrapper(io.BytesIO(payload.encode("utf-8")), encoding="utf-8") as stdin:
            with patch.object(module.sys, "stdin", stdin):
                protocol = io.StringIO()
                module.serve(protocol)
        return [json.loads(line) for line in protocol.getvalue().splitlines()]
