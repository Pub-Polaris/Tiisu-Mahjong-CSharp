#!/usr/bin/env python3
"""Export Tiisu 7Neuu v4 JSON weights to FP32 safetensors.

The JSON file stays the human-readable compatibility format. The
safetensors file is the canonical distribution format: binary FP32
tensors without decimal text overhead.
"""
from __future__ import annotations

import argparse
import hashlib
import json
from pathlib import Path

import numpy as np
from safetensors.numpy import save_file


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--input", default="ml/policy_weights_v4.json")
    ap.add_argument("--output", default="ml/policy_weights_v4.safetensors")
    args = ap.parse_args()

    source = Path(args.input)
    payload = json.loads(source.read_text(encoding="utf-8"))
    if int(payload.get("features", 0)) != 339 or len(payload.get("layers", [])) < 3:
        raise SystemExit("not a v4 339-feature weight file")

    tensors: dict[str, np.ndarray] = {}
    for index, layer in enumerate(payload["layers"][:3], start=1):
        weight = np.asarray(layer["w"], dtype=np.float32)
        bias = np.asarray(layer["b"], dtype=np.float32)
        tensors[f"fc{index}.weight"] = weight
        tensors[f"fc{index}.bias"] = bias

    mean = np.asarray(payload.get("feature_mean") or [], dtype=np.float32)
    std = np.asarray(payload.get("feature_std") or [], dtype=np.float32)
    if mean.shape != (339,) or std.shape != (339,):
        raise SystemExit("feature_mean/feature_std must both be 339 floats")

    tensors["feature_mean"] = mean
    tensors["feature_std"] = std

    metadata = {
        "format": "tiisu-neural-v4",
        "source": "7Neuu v4 self-play policy",
        "features": "339",
        "hidden": str(int(payload.get("hidden", 128))),
        "version": str(int(payload.get("version", 4))),
        "val_top1": str(payload.get("val_top1", "")),
        "samples": str(payload.get("samples", "")),
    }

    output = Path(args.output)
    output.parent.mkdir(parents=True, exist_ok=True)
    save_file(tensors, str(output), metadata=metadata)

    digest = hashlib.sha256(output.read_bytes()).hexdigest().upper()
    print(f"safetensors: {output}")
    print(f"bytes: {output.stat().st_size}")
    print(f"sha256: {digest}")
    print("tensors:")
    for name in sorted(tensors):
        print(f"  {name}: {tensors[name].shape} {tensors[name].dtype}")


if __name__ == "__main__":
    main()
