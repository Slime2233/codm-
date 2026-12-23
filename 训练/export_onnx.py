#!/usr/bin/env python
"""Export the two-class crosshair YOLO checkpoint to ONNX for the C# app.

The app decodes the raw Ultralytics head itself, so NMS must stay disabled and
the input shape must stay static. The exported model is validated here with
ONNX Runtime before it is copied to the app's models directory.

Example:
    python export_onnx.py --weights E:/DSHgkq/redx-yolo/runs/crosshair/weights/best.pt \
        --out E:/Gj/codmyx/音效助手多人精简版/models/crosshair_yolo11s.onnx
"""
from __future__ import annotations

import argparse
import shutil
import sys
from pathlib import Path

import numpy as np


def parse_args() -> argparse.Namespace:
    p = argparse.ArgumentParser(description="Export crosshair YOLO to ONNX (opset 17, imgsz 640)")
    p.add_argument("--weights", default="runs/crosshair/weights/best.pt", help="best.pt path")
    p.add_argument("--out", default="models/crosshair_yolo11s.onnx", help="destination ONNX path")
    p.add_argument("--imgsz", type=int, default=640)
    p.add_argument("--opset", type=int, default=17)
    p.add_argument("--device", default="", help="''=auto, '0'=first CUDA GPU, 'cpu'")
    return p.parse_args()


def main() -> int:
    args = parse_args()
    weights = Path(args.weights).expanduser().resolve()
    if not weights.is_file():
        print(f"ERROR: weights not found: {weights}", file=sys.stderr)
        return 2
    out = Path(args.out).expanduser().resolve()
    out.parent.mkdir(parents=True, exist_ok=True)

    import torch
    from ultralytics import YOLO

    device = args.device or ("0" if torch.cuda.is_available() else "cpu")
    model = YOLO(str(weights))
    exported = model.export(
        format="onnx",
        imgsz=args.imgsz,
        opset=args.opset,
        simplify=True,
        dynamic=False,
        batch=1,
        nms=False,
        device=device,
    )
    # Ultralytics writes next to the checkpoint; copy to the requested output.
    src = Path(str(exported))
    if not src.is_file():
        print(f"ERROR: Ultralytics did not produce {src}", file=sys.stderr)
        return 1
    if src.resolve() != out.resolve():
        shutil.copy2(src, out)
    print("ONNX_SAVED=", out, "bytes=", out.stat().st_size)

    # Validate static shapes, opset and raw 2-class output with CPU ONNX Runtime.
    import onnx
    import onnxruntime as ort

    m = onnx.load(str(out))
    opsets = {o.domain or "ai.onnx": o.version for o in m.opset_import}
    print("opset:", opsets)
    if opsets.get("ai.onnx") != args.opset:
        print(f"ERROR: expected opset {args.opset}, got {opsets}", file=sys.stderr)
        return 1
    sess = ort.InferenceSession(str(out), providers=["CPUExecutionProvider"])
    ins = sess.get_inputs()
    outs = sess.get_outputs()
    print("inputs:", [(i.name, i.shape, i.type) for i in ins])
    print("outputs:", [(o.name, o.shape, o.type) for o in outs])
    if len(ins) != 1 or len(outs) != 1:
        print("ERROR: model must have exactly one input and one raw-head output", file=sys.stderr)
        return 1
    if list(ins[0].shape) != [1, 3, args.imgsz, args.imgsz]:
        print(f"ERROR: unexpected input shape {ins[0].shape}", file=sys.stderr)
        return 1
    shape = list(outs[0].shape)
    expected_anchors = (args.imgsz // 8) ** 2 + (args.imgsz // 16) ** 2 + (args.imgsz // 32) ** 2
    if shape not in ([1, 6, expected_anchors], [1, expected_anchors, 6]):
        print(f"ERROR: unexpected output shape {shape}; expected [1,6,{expected_anchors}] or transposed", file=sys.stderr)
        return 1
    x = np.zeros((1, 3, args.imgsz, args.imgsz), dtype=np.float32)
    y = sess.run([outs[0].name], {ins[0].name: x})[0]
    if y.shape != tuple(shape) or y.dtype != np.float32:
        print(f"ERROR: runtime output mismatch {y.shape} {y.dtype}", file=sys.stderr)
        return 1
    meta = sess.get_modelmeta().custom_metadata_map or {}
    print("metadata:", {k: (v[:180] + "..." if len(v) > 180 else v) for k, v in meta.items()})
    print("EXPORT_VALIDATED: input", list(ins[0].shape), "output", list(y.shape))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
