import json
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path


WORKER = Path(__file__).resolve().parents[1] / "ocr" / "surya_worker.py"


class SuryaWorkerTests(unittest.TestCase):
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
