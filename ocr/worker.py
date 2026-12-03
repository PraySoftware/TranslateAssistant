import argparse
import json
import os
import sys
from pathlib import Path


def configure_paddle_model_source():
    os.environ.setdefault("PADDLE_PDX_DISABLE_MODEL_SOURCE_CHECK", "True")
    os.environ.setdefault("PADDLE_PDX_MODEL_SOURCE", "BOS")


def create_engine():
    configure_paddle_model_source()
    directml = os.environ.get("TRANSLATE_ASSISTANT_OCR_DEVICE") == "dml"
    engine_options = {}
    if directml:
        import onnxruntime

        provider = "DmlExecutionProvider"
        if provider not in onnxruntime.get_available_providers():
            raise RuntimeError("当前 ONNX Runtime 安装不支持 DirectML。")
        engine_options = {
            "engine": "onnxruntime",
            "engine_config": {
                "providers": [provider, "CPUExecutionProvider"],
                "provider_options": [{"device_id": preferred_directml_adapter()}, {}],
                "enable_mem_pattern": False,
                "execution_mode": "sequential",
            },
        }

    from paddleocr import PaddleOCR

    detection_name = "PP-OCRv5_server_det"
    recognition_name = "PP-OCRv5_server_rec"
    model_root = os.environ.get("TRANSLATE_ASSISTANT_OCR_MODELS")
    local_models = {}
    if model_root:
        suffix = "_onnx" if directml else ""
        local_models = {
            "text_detection_model_dir": str(Path(model_root) / (detection_name + suffix)),
            "text_recognition_model_dir": str(Path(model_root) / (recognition_name + suffix)),
        }

    engine = PaddleOCR(
        # PaddleX's `gpu` device selects CUDA. ONNX Runtime selects DirectML via providers.
        device="cpu",
        text_detection_model_name=detection_name,
        text_recognition_model_name=recognition_name,
        use_doc_orientation_classify=False,
        use_doc_unwarping=False,
        use_textline_orientation=False,
        enable_mkldnn=False,
        **engine_options,
        **local_models,
    )
    if directml:
        pipeline = engine.paddlex_pipeline
        for model in (pipeline.text_det_model, pipeline.text_rec_model):
            session = model.runner.session
            if session.get_providers()[:1] != [provider]:
                raise RuntimeError("ONNX Runtime 无法为 OCR 模型启用 DirectML。")
            # Let the desktop retry on CPU if the GPU execution provider fails at runtime.
            session.disable_fallback()
    return engine


def create_korean_engine(report=None):
    configure_paddle_model_source()
    if report is not None:
        report("正在检查 PaddleOCR-VL 韩文模型文件…")
    from paddleocr import PaddleOCRVL

    model_root = os.environ.get("TRANSLATE_ASSISTANT_OCR_MODELS")
    model_directory = "PaddleOCR-VL-1.8"
    model_dir = Path(model_root) / model_directory if model_root else None
    if report is not None:
        if model_dir is None:
            from paddlex.inference.utils.official_models import official_models
            from paddlex.utils.cache import CACHE_DIR

            if not (Path(CACHE_DIR) / "official_models" / model_directory).exists():
                report("正在获取 PaddleOCR-VL 韩文模型（首次可能下载约 1.9 GB）…")
            # Match the PaddleX native engine's formats and keep its cache and model-source fallback.
            model_dir = official_models.get_model_path(
                "PaddleOCR-VL-1.8-0.9B", model_formats=("safetensors", "paddle_dyn")
            )
        elif not model_dir.exists():
            raise FileNotFoundError(f"{model_dir} does not exist!")
        report("正在加载 PaddleOCR-VL 韩文模型到内存…")
    return PaddleOCRVL(
        pipeline_version="v1.8",
        device="cpu",
        vl_rec_backend="native",
        vl_rec_model_dir=str(model_dir) if model_dir is not None else None,
        use_layout_detection=False,
        use_doc_orientation_classify=False,
        use_doc_unwarping=False,
    )


def preferred_directml_adapter():
    try:
        adapters = dxgi_adapters()
    except OSError:
        return 0
    hardware = ((index, memory) for index, memory, software in adapters if not software)
    index, _ = max(hardware, key=lambda adapter: adapter[1], default=(0, 0))
    return index


def dxgi_adapters():
    if sys.platform != "win32":
        return []

    import ctypes as ct
    from uuid import UUID

    class DXGIAdapterDesc1(ct.Structure):
        _fields_ = [
            ("description", ct.c_uint16 * 128),
            ("vendor_id", ct.c_uint32),
            ("device_id", ct.c_uint32),
            ("subsystem_id", ct.c_uint32),
            ("revision", ct.c_uint32),
            ("dedicated_video_memory", ct.c_size_t),
            ("dedicated_system_memory", ct.c_size_t),
            ("shared_system_memory", ct.c_size_t),
            ("adapter_luid", ct.c_uint32 * 2),
            ("flags", ct.c_uint32),
        ]

    def com_method(pointer, slot, result, *arguments):
        vtable = ct.cast(pointer, ct.POINTER(ct.POINTER(ct.c_void_p))).contents
        return ct.WINFUNCTYPE(result, ct.c_void_p, *arguments)(vtable[slot])

    def check(result):
        if result < 0:
            raise ct.WinError(result)

    dxgi = ct.WinDLL("dxgi.dll")
    create_factory = dxgi.CreateDXGIFactory1
    create_factory.argtypes = (ct.c_void_p, ct.POINTER(ct.c_void_p))
    create_factory.restype = ct.c_int32
    factory_id = (ct.c_uint32 * 4).from_buffer_copy(UUID("770aae78-f26f-4dba-a829-253c83d1b387").bytes_le)
    factory = ct.c_void_p()
    check(create_factory(ct.byref(factory_id), ct.byref(factory)))
    adapters = []
    try:
        # DirectML uses the same IDXGIFactory1::EnumAdapters1 ordinal.
        enum_adapters = com_method(factory, 12, ct.c_int32, ct.c_uint32, ct.POINTER(ct.c_void_p))
        while True:
            index = len(adapters)
            adapter = ct.c_void_p()
            result = enum_adapters(factory, index, ct.byref(adapter))
            if result == ct.c_int32(0x887A0002).value:  # DXGI_ERROR_NOT_FOUND
                return adapters
            check(result)
            try:
                desc = DXGIAdapterDesc1()
                get_desc = com_method(adapter, 10, ct.c_int32, ct.POINTER(DXGIAdapterDesc1))
                check(get_desc(adapter, ct.byref(desc)))
                software = bool(desc.flags & 2)  # DXGI_ADAPTER_FLAG_SOFTWARE
                adapters.append((index, desc.dedicated_video_memory, software))
            finally:
                com_method(adapter, 2, ct.c_uint32)(adapter)  # IUnknown::Release
    finally:
        com_method(factory, 2, ct.c_uint32)(factory)


def points(region):
    return [[float(x), float(y)] for x, y in region]


def load_image(image_path):
    import cv2
    import numpy as np

    image = cv2.imdecode(np.fromfile(image_path, dtype=np.uint8), cv2.IMREAD_COLOR)
    if image is None:
        raise ValueError("无法读取待识别图像。")
    return image


def recognize(engine, image_path):
    lines = []
    for result in engine.predict(load_image(image_path), return_word_box=True):
        texts = result["rec_texts"]
        word_texts = result.get("text_word", [[] for _ in texts])
        word_regions = result.get("text_word_region", [[] for _ in texts])
        for index, (text, score, poly) in enumerate(
            zip(texts, result["rec_scores"], result["rec_polys"], strict=True)
        ):
            words = []
            if index < len(word_texts) and index < len(word_regions):
                for word, region in zip(word_texts[index], word_regions[index]):
                    words.append({"text": str(word), "region": points(region)})
            lines.append({"text": text, "score": float(score), "region": points(poly), "words": words})
    return {"lines": lines}


def recognize_korean(engine, image_path):
    lines = []
    for result in engine.predict(load_image(image_path), prompt_label="spotting"):
        spotting = result.get("spotting_res") or {}
        texts = spotting.get("rec_texts", [])
        regions = spotting.get("rec_polys", [])
        for text, region in zip(texts, regions, strict=True):
            text = text.strip()
            if text:
                # The VL spotting result has a polygon per text region and no word geometry or confidence.
                lines.append({"text": text, "region": points(region), "score": 0.0, "words": []})
    return {"lines": lines}


def serve(protocol):
    def report(stage):
        print(json.dumps({"progress": stage}, ensure_ascii=False), file=protocol, flush=True)

    engines = {}
    for raw in sys.stdin.buffer:
        try:
            request = json.loads(raw)
            prepare = request.get("command") == "prepare"
            korean = request.get("korean") is True
            if not prepare:
                image_path = request["path"]
                if not isinstance(image_path, str) or not image_path:
                    raise ValueError("path must be a non-empty string")
            if korean not in engines:
                if korean:
                    report_stage = report if prepare and request.get("reportProgress") is True else None
                    engines[korean] = create_korean_engine(report_stage)
                else:
                    engines[korean] = create_engine()
            run_ocr = recognize_korean if korean else recognize
            reply = {"ready": True} if prepare else run_ocr(engines[korean], image_path)
            response = json.dumps(reply, ensure_ascii=False, allow_nan=False)
        except Exception as error:
            response = json.dumps({"error": str(error) or type(error).__name__}, ensure_ascii=False)
        print(response, file=protocol, flush=True)


def main():
    options = argparse.ArgumentParser()
    options.add_argument("--warmup", action="store_true", help="Load and cache OCR models")
    warmup = options.parse_args().warmup
    # Keep native runtime diagnostics off the protocol stream, too.
    with os.fdopen(
        os.dup(sys.stdout.fileno()), "w", encoding="utf-8", errors="backslashreplace"
    ) as protocol:
        os.dup2(sys.stderr.fileno(), sys.stdout.fileno())
        if warmup:
            create_engine()
        else:
            serve(protocol)


if __name__ == "__main__":
    main()
