import json
import re
from concurrent.futures import ThreadPoolExecutor, as_completed
from pathlib import Path


MIB = 1024 * 1024
RANGE_BYTES = 16 * MIB
TIMEOUT = (20, 60)
REQUEST_HEADERS = {"Accept-Encoding": "identity", "Cache-Control": "no-cache"}
WEIGHTS = "model.safetensors"


def prepare_s3_model(checkpoint, label, report):
    from filelock import FileLock
    from safetensors import SafetensorError, safe_open
    from surya.common.s3 import S3DownloaderMixin, check_manifest, join_urls
    from surya.settings import settings

    if not checkpoint.startswith(S3DownloaderMixin.s3_prefix):
        return

    model_path = checkpoint.removeprefix(S3DownloaderMixin.s3_prefix)
    base_url = join_urls(settings.S3_BASE_URL, model_path)
    directory = Path(S3DownloaderMixin.get_local_path(checkpoint))
    manifest = directory / "manifest.json"
    weights = directory / WEIGHTS
    operation = "修复" if weights.is_file() else "下载"

    try:
        with FileLock(directory / ".translateassistant.lock"):
            complete = check_manifest(directory)
            if complete and not weights.is_file():
                # A custom checkpoint may use a different weight format.
                return

            with_weights = weights.is_file()
            if with_weights:
                try:
                    with safe_open(weights, framework="pt"):
                        pass
                except SafetensorError:
                    with_weights = False
            if complete and with_weights:
                return

            if not complete:
                pending_manifest = manifest.with_suffix(".json.part")
                fetch_file(f"{base_url}/manifest.json", pending_manifest)
                data = json.loads(pending_manifest.read_text(encoding="utf-8"))
                files = data.get("files") if isinstance(data, dict) else None
                if not isinstance(files, list) or any(not isinstance(name, str) or name in {".", "..", "manifest.json"} or
                        not re.fullmatch(r"[\w.-]+", name) for name in files):
                    raise ValueError("Invalid Surya model manifest")
                if WEIGHTS not in files:
                    return
                for name in files:
                    if name != WEIGHTS:
                        destination = directory / name
                        pending = directory / (name + ".part")
                        fetch_file(f"{base_url}/{name}", pending)
                        pending.replace(destination)

            if not with_weights:
                def progress(done, total):
                    if report is not None:
                        size = f" / {total / MIB:.1f} MiB" if total else " MiB"
                        report(f"正在下载{label}模型 · {done / MIB:.1f}{size}")

                fetch_weights(f"{base_url}/{WEIGHTS}", weights, progress)

            if not complete:
                pending_manifest.replace(manifest)
    except (OSError, ValueError, SafetensorError) as error:
        raise RuntimeError(f"Surya 模型权重{operation}失败，请检查网络连接和可用磁盘空间后重试。") from error


def fetch_file(url, destination):
    import requests

    with requests.get(url, stream=True, timeout=TIMEOUT, headers=REQUEST_HEADERS) as response:
        response.raise_for_status()
        write_response(response, destination, lambda *_: None)


def write_response(response, destination, progress):
    if response.status_code != 200:
        raise OSError("Incomplete Surya download")
    length = int(response.headers.get("Content-Length", 0))
    downloaded = 0
    last_report = 0
    progress(0, length)
    with destination.open("wb") as output:
        for chunk in response.iter_content(chunk_size=MIB):
            output.write(chunk)
            downloaded += len(chunk)
            if downloaded - last_report >= RANGE_BYTES:
                progress(downloaded, length)
                last_report = downloaded
    if length and downloaded != length:
        raise OSError("Incomplete Surya download")
    progress(downloaded, length)


def fetch_weights(url, weights, progress):
    import requests
    from safetensors import SafetensorError, safe_open

    partial = weights.with_suffix(".part")
    receipt = weights.with_suffix(".part.json")
    with requests.get(url, stream=True, timeout=TIMEOUT, headers={**REQUEST_HEADERS, "Range": "bytes=0-0"}) as response:
        response.raise_for_status()
        if response.status_code == 200:
            receipt.unlink(missing_ok=True)
            write_response(response, partial, progress)
            size, etag = 0, ""
        else:
            match = re.fullmatch(r"bytes 0-0/(\d+)", response.headers.get("Content-Range", ""))
            if response.status_code != 206 or match is None:
                raise OSError("Invalid Surya range probe")
            size = int(match[1])
            etag = response.headers.get("ETag", "")

    if size and re.fullmatch(r'"[^"\r\n]+"', etag):
        try:
            fetch_ranges(url, size, etag, partial, receipt, progress)
        except RangeIgnored:
            fetch_whole_weights(url, partial, receipt, progress)
    elif size:
        fetch_whole_weights(url, partial, receipt, progress)

    try:
        with safe_open(partial, framework="pt"):
            pass
    except SafetensorError:
        receipt.unlink(missing_ok=True)
        partial.unlink(missing_ok=True)
        raise
    partial.replace(weights)
    receipt.unlink(missing_ok=True)


def fetch_whole_weights(url, partial, receipt, progress):
    import requests

    receipt.unlink(missing_ok=True)
    with requests.get(url, stream=True, timeout=TIMEOUT, headers=REQUEST_HEADERS) as response:
        response.raise_for_status()
        write_response(response, partial, progress)


def fetch_ranges(url, size, etag, partial, receipt, progress):
    ranges = [(start, min(start + RANGE_BYTES, size) - 1) for start in range(0, size, RANGE_BYTES)]
    version = {"url": url, "size": size, "etag": etag, "rangeBytes": RANGE_BYTES}
    completed = set()
    if receipt.is_file() and partial.is_file() and partial.stat().st_size == size:
        try:
            saved = json.loads(receipt.read_text(encoding="utf-8"))
            if saved["version"] == version:
                completed = {index for index in saved["completed"] if type(index) is int and 0 <= index < len(ranges)}
        except (ValueError, TypeError, KeyError):
            pass
    if not completed:
        receipt.unlink(missing_ok=True)
        with partial.open("wb") as output:
            output.truncate(size)

    pending_receipt = receipt.with_suffix(".tmp")
    downloaded = sum(ranges[index][1] - ranges[index][0] + 1 for index in completed)
    progress(downloaded, size)
    failure = None
    with ThreadPoolExecutor(max_workers=4) as executor:
        pending = {
            executor.submit(fetch_range, url, partial, size, etag, start, end): index
            for index, (start, end) in enumerate(ranges) if index not in completed
        }
        for transfer in as_completed(pending):
            if transfer.cancelled():
                continue
            try:
                downloaded += transfer.result()
            except OSError as error:
                if failure is None or isinstance(error, RangeIgnored):
                    failure = error
                    for remaining in pending:
                        remaining.cancel()
                continue
            completed.add(pending[transfer])
            # Only record a range once the response is complete and its file handle is closed.
            pending_receipt.write_text(json.dumps({"version": version, "completed": sorted(completed)}), encoding="utf-8")
            pending_receipt.replace(receipt)
            progress(downloaded, size)
    if failure is not None:
        raise failure


def fetch_range(url, partial, size, etag, start, end):
    import requests

    headers = {**REQUEST_HEADERS, "Range": f"bytes={start}-{end}", "If-Range": etag}
    with requests.get(url, stream=True, timeout=TIMEOUT, headers=headers) as response:
        response.raise_for_status()
        if response.status_code == 200:
            raise RangeIgnored("Surya mirror ignored the requested range")
        if (response.status_code != 206 or response.headers.get("Content-Range") != f"bytes {start}-{end}/{size}"
                or response.headers.get("ETag", etag) != etag):
            raise OSError("The Surya weight source changed during download")

        length = end - start + 1
        downloaded = 0
        with partial.open("r+b") as output:
            output.seek(start)
            for chunk in response.iter_content(chunk_size=MIB):
                downloaded += len(chunk)
                if downloaded > length:
                    raise OSError("Oversized Surya download range")
                output.write(chunk)
        if downloaded != length:
            raise OSError("Incomplete Surya download range")
    return downloaded


class RangeIgnored(OSError):
    pass
