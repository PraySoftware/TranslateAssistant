import argparse
import json
import os
import sys
import traceback
from pathlib import Path


def configure_paddle_model_source():
    os.environ.setdefault("PADDLE_PDX_DISABLE_MODEL_SOURCE_CHECK", "True")
    os.environ.setdefault("PADDLE_PDX_MODEL_SOURCE", "BOS")


def diagnostic(event, **fields):
    print(json.dumps({"engine": "PaddleOCR", "event": event, **fields}), file=sys.stderr, flush=True)


def cached_native_models(model_names, model_root):
    if model_root:
        root = Path(model_root)
    else:
        from paddlex.utils.cache import CACHE_DIR

        root = Path(CACHE_DIR) / "official_models"

    models = {}
    try:
        for key, name in model_names.items():
            directory = root / name
            graph = directory / "inference.json"
            if not graph.exists():
                graph = directory / "inference.pdmodel"
            files = (graph, directory / "inference.pdiparams", directory / "inference.yml")
            if not all(path.is_file() and path.stat().st_size > 0 for path in files):
                return None
            models[key] = str(directory)
    except OSError:
        return None
    return models


def create_engine(*, korean=False, report=None):
    configure_paddle_model_source()
    directml = os.environ.get("TRANSLATE_ASSISTANT_OCR_DEVICE") == "dml"
    detection_name = "PP-OCRv5_server_det"
    recognition_name = "korean_PP-OCRv5_mobile_rec" if korean else "PP-OCRv5_server_rec"
    model_names = {
        "text_detection_model_dir": detection_name,
        "text_recognition_model_dir": recognition_name,
    }
    model_root = os.environ.get("TRANSLATE_ASSISTANT_OCR_MODELS")
    metadata = {
        "language": "korean" if korean else "general",
        "detection_model": detection_name,
        "recognition_model": recognition_name,
        "requested_device": "dml" if directml else "cpu",
    }
    model_label = "PaddleOCR 韩文模型" if korean else "PaddleOCR 模型"

    def stage(name, message=None, **fields):
        diagnostic("model_preparation", stage=name, **metadata, **fields)
        if report is not None and message is not None:
            report(message)

    stage("checking", f"正在检查 {model_label}文件…")
    use_onnx = directml
    if directml:
        import onnxruntime

        provider = "DmlExecutionProvider"
        if provider not in onnxruntime.get_available_providers():
            raise RuntimeError("当前 ONNX Runtime 安装不支持 DirectML。")
        metadata["adapter_id"] = preferred_directml_adapter()
    elif korean and (
        not model_root or all((Path(model_root) / (name + "_onnx")).is_dir() for name in model_names.values())
    ):
        try:
            import onnxruntime
        except (ImportError, OSError):
            pass  # An external interpreter can supply just the native Paddle runtime.
        else:
            use_onnx = "CPUExecutionProvider" in onnxruntime.get_available_providers()

    from paddleocr import PaddleOCR

    def resolve_models(onnx):
        suffix = "_onnx" if onnx else ""
        if model_root:
            paths = {key: str(Path(model_root) / (name + suffix)) for key, name in model_names.items()}
            if korean and report is not None:
                for path in paths.values():
                    if not Path(path).exists():
                        raise FileNotFoundError(f"{path} does not exist!")
            return paths
        if korean and report is not None:
            from paddlex.inference.utils.official_models import official_models
            from paddlex.utils.cache import CACHE_DIR

            cache = Path(CACHE_DIR) / "official_models"
            if any(not (cache / (name + suffix)).exists() for name in model_names.values()):
                stage("fetching", f"正在获取 {model_label}文件…")
            formats = ("onnx",) if onnx else None
            return {
                key: str(official_models.get_model_path(name, model_formats=formats))
                for key, name in model_names.items()
            }
        return {}

    def initialize(onnx, local_models=None):
        engine_options = {}
        if korean:
            # Bound detector memory while preserving the source image and coordinates for recognition.
            engine_options.update(text_det_limit_type="max", text_det_limit_side_len=1280)
        if onnx:
            engine_config = {"enable_mem_pattern": False, "execution_mode": "sequential"}
            if directml:
                engine_config.update(
                    providers=[provider, "CPUExecutionProvider"],
                    provider_options=[{"device_id": metadata["adapter_id"]}, {}],
                )
            else:
                engine_config.update(providers=["CPUExecutionProvider"], intra_op_num_threads=4)
            engine_options.update(engine="onnxruntime", engine_config=engine_config)

        if local_models is None:
            local_models = resolve_models(onnx)
        if local_models:
            stage("loading", f"正在加载 {model_label}到内存…")
        else:
            stage("initializing", f"正在初始化 {model_label}…")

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
        providers = ["Paddle CPU"]
        if onnx:
            providers = []
            pipeline = engine.paddlex_pipeline
            for model in (pipeline.text_det_model, pipeline.text_rec_model):
                session = model.runner.session
                active_providers = session.get_providers()
                providers.extend(active_providers)
                if directml:
                    if active_providers[:1] != [provider]:
                        raise RuntimeError("ONNX Runtime 无法为 OCR 模型启用 DirectML。")
                    # Let the desktop retry on CPU if the GPU execution provider fails at runtime.
                    session.disable_fallback()
        stage("ready", providers=list(dict.fromkeys(providers)))
        return engine

    try:
        return initialize(use_onnx)
    except Exception as error:
        if not (korean and use_onnx) or directml:
            raise
        native_models = cached_native_models(model_names, model_root)
        if native_models is None:
            raise
        stage("fallback", "正在改用已缓存的 PaddleOCR 韩文模型…",
              requested_provider="CPUExecutionProvider", fallback_provider="Paddle CPU",
              error_type=type(error).__name__)
    return initialize(False, native_models)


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



def recognize_selection(engine, image_path):
    import numpy as np
    from paddlex.inference.pipelines.components import cal_ocr_word_box

    image = load_image(image_path)
    height, width = image.shape[:2]
    region = np.array([[0, 0], [width, 0], [width, height], [0, height]], dtype=np.float32)
    lines = []
    for result in engine.paddlex_pipeline.text_rec_model([image], return_word_box=True):
        text, word_info = result["rec_text"]
        if not text.strip():
            continue
        word_texts, word_boxes = cal_ocr_word_box(text, region, word_info)
        words = [{"text": str(word), "region": points(polygon)}
                 for word, polygon in zip(word_texts, word_boxes, strict=True)]
        lines.append({"text": text, "score": float(result["rec_score"]), "region": points(region), "words": words})
    return {"lines": lines}

def serve(protocol):
    def report(stage):
        print(json.dumps({"progress": stage}, ensure_ascii=False), file=protocol, flush=True)

    engine = None
    engine_is_korean = False
    for raw in sys.stdin.buffer:
        stage = "request"
        try:
            request = json.loads(raw)
            prepare = request.get("command") == "prepare"
            korean = request.get("korean") is True
            if not prepare:
                image_path = request["path"]
                if not isinstance(image_path, str) or not image_path:
                    raise ValueError("path must be a non-empty string")
            if engine is None or engine_is_korean != korean:
                stage = "preparation"
                engine = None
                report_stage = report if prepare and request.get("reportProgress") is True else None
                if korean or report_stage is not None:
                    engine = create_engine(korean=korean, report=report_stage)
                else:
                    engine = create_engine()
                engine_is_korean = korean
            stage = "preparation" if prepare else "inference"
            if prepare:
                reply = {"ready": True}
            elif request.get("selection") is True:
                reply = recognize_selection(engine, image_path)
            else:
                reply = recognize(engine, image_path)
            response = json.dumps(reply, ensure_ascii=False, allow_nan=False)
        except Exception as error:
            frames = [{"function": frame.f_code.co_name, "line": line}
                      for frame, line in traceback.walk_tb(error.__traceback__)]
            diagnostic("ocr_error", stage=stage, error_type=type(error).__name__, frames=frames[-8:])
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
