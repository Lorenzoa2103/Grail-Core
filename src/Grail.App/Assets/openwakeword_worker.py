"""
Grail local-only openWakeWord stdio worker.
Reads length-prefixed (uint32 little-endian) PCM 16 kHz, 16-bit mono chunks from stdin
and prints one JSON line per chunk: {"score": 0.0, "model": "..."}.
No network calls, no audio files written to disk.
"""
import argparse
import json
import struct
import sys

import numpy as np
from openwakeword.model import Model


def read_exact(stream, size: int) -> bytes:
    buf = bytearray()
    while len(buf) < size:
        chunk = stream.read(size - len(buf))
        if not chunk:
            return b""
        buf.extend(chunk)
    return bytes(buf)


def main() -> int:
    parser = argparse.ArgumentParser(description="Grail local openWakeWord worker")
    parser.add_argument("--model", default="", help="Optional .onnx model path or built-in model name")
    args = parser.parse_args()

    model_kwargs = {}
    if args.model:
        model_kwargs["wakeword_models"] = [args.model]

    model = Model(**model_kwargs)
    sys.stdout.write(json.dumps({"ready": True, "models": list(model.models.keys())}) + "\n")
    sys.stdout.flush()

    stdin = sys.stdin.buffer
    stdout = sys.stdout

    while True:
        header = read_exact(stdin, 4)
        if not header:
            break
        (length,) = struct.unpack("<I", header)
        if length == 0:
            model.reset()
            stdout.write(json.dumps({"score": 0.0, "model": ""}) + "\n")
            stdout.flush()
            continue
        if length > 320_000:
            # Safety cap: reject oversized frames (>10s)
            break

        payload = read_exact(stdin, length)
        if not payload:
            break

        audio = np.frombuffer(payload, dtype=np.int16)
        preds = model.predict(audio)
        best_model = ""
        best_score = 0.0
        for name, val in preds.items():
            score = float(val)
            if score > best_score:
                best_score = score
                best_model = str(name)

        stdout.write(json.dumps({"score": round(best_score, 4), "model": best_model}) + "\n")
        stdout.flush()

    return 0


if __name__ == "__main__":
    raise SystemExit(main())
