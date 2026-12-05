#!/usr/bin/env python3
"""Download and extract a quantized Chinese streaming Sherpa-ONNX model into models/stt/."""
from __future__ import annotations

import argparse
from pathlib import Path
import shutil
import sys
import tarfile
import tempfile
import urllib.request

MODELS = {
    "paraformer": {
        "name": "sherpa-onnx-streaming-paraformer-bilingual-zh-en",
        "url": "https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/sherpa-onnx-streaming-paraformer-bilingual-zh-en.tar.bz2",
        "keep": ("tokens.txt", "encoder.int8.onnx", "decoder.int8.onnx"),
    },
    "zipformer": {
        "name": "sherpa-onnx-streaming-zipformer-zh-14M-2023-02-23",
        "url": "https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/sherpa-onnx-streaming-zipformer-zh-14M-2023-02-23.tar.bz2",
        "keep": ("tokens.txt", "encoder-epoch-99-avg-1.int8.onnx", "decoder-epoch-99-avg-1.int8.onnx", "joiner-epoch-99-avg-1.int8.onnx"),
    },
}


def main() -> int:
    parser = argparse.ArgumentParser(description="Download VTR Sherpa-ONNX Int8 streaming STT model.")
    parser.add_argument("--model", choices=tuple(MODELS.keys()), default="paraformer", help="Model preset to download")
    parser.add_argument("--dest", default="", help="Destination directory (default: <repo>/models/stt)")
    args = parser.parse_args()

    spec = MODELS[args.model]
    repo_root = Path(__file__).resolve().parents[1]
    dest = Path(args.dest).resolve() if args.dest else (repo_root / "models" / "stt")
    dest.mkdir(parents=True, exist_ok=True)

    print(f"[VTR STT] Downloading {spec['name']} ...")
    print(f"[VTR STT] URL:  {spec['url']}")
    print(f"[VTR STT] Dest: {dest}")

    with tempfile.TemporaryDirectory() as tmpdir:
        archive = Path(tmpdir) / f"{spec['name']}.tar.bz2"
        urllib.request.urlretrieve(spec["url"], archive)
        print("[VTR STT] Extracting model files ...")
        with tarfile.open(archive, "r:bz2") as tf:
            extracted = 0
            for member in tf.getmembers():
                if not member.isfile():
                    continue
                fname = Path(member.name).name
                if fname == "tokens.txt" or fname.endswith(".int8.onnx"):
                    target = dest / fname
                    src = tf.extractfile(member)
                    if src is not None:
                        with open(target, "wb") as out:
                            shutil.copyfileobj(src, out)
                        print(f"  -> {target.name} ({target.stat().st_size // 1024} KB)")
                        extracted += 1
        if extracted < 3:
            print("[VTR STT] WARNING: fewer than 3 files extracted; verify archive contents.", file=sys.stderr)
            return 1

    print("[VTR STT] Done! Start vtr_control.py to enable live subtitles.")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
