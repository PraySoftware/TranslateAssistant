"""Open and render a PDF from the packaged Linux executable under Xvfb."""

import json
import os
from pathlib import Path
import subprocess
import sys
from tempfile import TemporaryDirectory
from time import monotonic, sleep


def write_pdf(path):
    pdf = bytearray(b"%PDF-1.4\n")
    drawing = b"0 0 1 rg 10 10 90 90 re f\n"
    objects = [
        b"<< /Type /Catalog /Pages 2 0 R >>",
        b"<< /Type /Pages /Count 1 /Kids [3 0 R] >>",
        b"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 120 120] /Contents 4 0 R >>",
        f"<< /Length {len(drawing)} >>\nstream\n".encode() + drawing + b"endstream",
    ]
    offsets = []
    for number, body in enumerate(objects, start=1):
        offsets.append(len(pdf))
        pdf.extend(f"{number} 0 obj\n".encode() + body + b"\nendobj\n")
    xref = len(pdf)
    pdf.extend(b"xref\n0 5\n0000000000 65535 f \n")
    pdf.extend("".join(f"{offset:010d} 00000 n \n" for offset in offsets).encode())
    pdf.extend(f"trailer\n<< /Size 5 /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n".encode())
    path.write_bytes(pdf)


def application_events(profile):
    for log in (profile / "TranslateAssistant/logs").glob("app-*.jsonl"):
        for line in log.read_text(encoding="utf-8").splitlines():
            try:
                yield json.loads(line)
            except json.JSONDecodeError:
                continue


def verify_archive(archive):
    with TemporaryDirectory(prefix="translateassistant-linux-") as directory:
        root = Path(directory)
        package = root / "extracted release"
        subprocess.run(["unzip", "-q", archive, "-d", package], check=True)
        pdf = root / "sample document.pdf"
        write_pdf(pdf)
        # Opening a PDF must never start either OCR runtime.
        worker = root / "smoke-python"
        worker_started = root / "ocr-started"
        worker.write_text(
            "#!/usr/bin/env python3\n"
            f"from pathlib import Path\nPath({str(worker_started)!r}).touch()\n"
            "raise SystemExit('OCR must not run during startup')\n",
            encoding="utf-8",
        )
        worker.chmod(0o700)
        profile = root / "profile"
        profile.mkdir()
        environment = dict(
            os.environ, XDG_DATA_HOME=str(profile), XDG_CONFIG_HOME=str(profile),
            TRANSLATE_ASSISTANT_PYTHON=str(worker), TRANSLATE_ASSISTANT_SURYA_PYTHON=str(worker),
        )
        output = root / "launch.log"
        with output.open("w", encoding="utf-8") as log:
            process = subprocess.Popen(
                [package / "TranslateAssistant.Desktop", pdf], env=environment,
                stdout=log, stderr=subprocess.STDOUT, cwd=root,
            )
            try:
                deadline = monotonic() + 30
                while process.poll() is None and monotonic() < deadline:
                    events = list(application_events(profile))
                    if any(event["action"] == "渲染页面" and event["result"] == "失败" for event in events):
                        break
                    if any(event["action"] == "打开文件" and event["result"] == "完成" for event in events):
                        if worker_started.exists():
                            raise SystemExit("Opening a PDF unexpectedly started an OCR worker.")
                        print("The extracted Linux archive started and rendered a PDF under Xvfb.")
                        return
                    sleep(0.25)
                print(output.read_text(encoding="utf-8"), file=sys.stderr)
                print(list(application_events(profile)), file=sys.stderr)
                raise SystemExit("The packaged Linux app did not open and render the test PDF.")
            finally:
                if process.poll() is None:
                    process.terminate()
                    try:
                        process.wait(timeout=5)
                    except subprocess.TimeoutExpired:
                        process.kill()
                        process.wait()


if __name__ == "__main__":
    verify_archive(Path(sys.argv[1]).resolve())
