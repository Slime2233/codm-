#!/usr/bin/env python
"""Train the two-class red-crosshair kill-marker detector with Ultralytics.

Dataset images must already be the same centre ROI crops that the app feeds to
the ONNX model (default: 360x360 at 1080p, 480x480 at 1440p). Class 0 is the
normal kill marker and class 1 is the headshot kill marker.

Example:
    python train_crosshair.py --data E:/DSHgkq/redx-yolo/dataset/data.yaml \
        --model yolo11s.pt --project E:/DSHgkq/redx-yolo/runs --name crosshair
"""
from __future__ import annotations

import argparse
import sys
from pathlib import Path

import yaml


def parse_args() -> argparse.Namespace:
    p = argparse.ArgumentParser(description="Train single-model, two-class crosshair YOLO")
    p.add_argument("--data", default="data.yaml", help="path to dataset data.yaml")
    p.add_argument("--model", default="yolo11s.pt", help="yolo11s.pt or yolov8s.pt")
    p.add_argument("--project", default="runs", help="Ultralytics project directory")
    p.add_argument("--name", default="crosshair", help="run name")
    p.add_argument("--device", default="", help="''=auto (GPU 0 if CUDA is available), '0', 'cpu', ...")
    p.add_argument("--workers", type=int, default=2, help="DataLoader workers; use 0 if a small page file causes spawn errors")
    p.add_argument("--batch", type=int, default=8, help="batch size; 8 is safe for 8 GB GPUs")
    p.add_argument("--epochs", type=int, default=150)
    p.add_argument("--lr0", type=float, default=0.0, help="optional initial LR (e.g. 0.002 when fine-tuning from an existing best.pt)")
    p.add_argument("--patience", type=int, default=30)
    p.add_argument("--seed", type=int, default=0)
    return p.parse_args()


def main() -> int:
    args = parse_args()
    data_path = Path(args.data).expanduser().resolve()
    if not data_path.is_file():
        print(f"ERROR: data.yaml not found: {data_path}", file=sys.stderr)
        return 2
    cfg = yaml.safe_load(data_path.read_text(encoding="utf-8"))
    names = cfg.get("names", {})
    if isinstance(names, list):
        names = {i: n for i, n in enumerate(names)}
    if len(names) != 2:
        print(f"ERROR: data.yaml must define exactly 2 classes, got {names!r}", file=sys.stderr)
        return 2
    print("class mapping (index -> name):", {int(k): v for k, v in sorted(names.items())})
    print("required mapping for the app: 0 = normal kill marker, 1 = headshot kill marker")

    import torch
    from ultralytics import YOLO

    if torch.cuda.is_available():
        print("CUDA available:", torch.cuda.get_device_name(0), "torch", torch.__version__)
        default_device = "0"
    else:
        print("CUDA NOT available: training will run on CPU (slow). torch", torch.__version__)
        default_device = "cpu"
    device = args.device or default_device
    model = YOLO(args.model)
    train_kwargs = dict(
        data=str(data_path),
        imgsz=640,
        epochs=args.epochs,
        patience=args.patience,
        batch=args.batch,
        mosaic=0.5,
        close_mosaic=20,
        mixup=0.0,
        degrees=0.0,
        fliplr=0.5,
        hsv_s=0.7,
        hsv_v=0.4,
        device=device,
        workers=args.workers,
        project=str(Path(args.project).expanduser().resolve()),
        name=args.name,
        seed=args.seed,
        exist_ok=True,
        plots=True,
    )
    if args.lr0 > 0:
        train_kwargs["lr0"] = args.lr0
    model.train(**train_kwargs)
    save_dir = Path(model.trainer.save_dir)
    best = save_dir / "weights" / "best.pt"
    print("TRAIN_DONE save_dir=", save_dir)
    print("BEST_WEIGHTS=", best)
    if not best.is_file():
        print("ERROR: best.pt was not produced", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
