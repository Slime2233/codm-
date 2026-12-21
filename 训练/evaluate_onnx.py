#!/usr/bin/env python
"""Offline evaluation for the exported two-class crosshair ONNX model.

The preprocessing/decoding mirrors CrosshairDetector.cs:
  * ROI image -> letterbox to 640x640 (padding 114), RGB, /255
  * raw YOLOv8/11 head [1,6,8400] -> top class score/box
  * boxes are mapped back to ROI pixels
Ground-truth labels are the fixed centre boxes in the dataset (one YOLO line
per positive image), so this measures presence, class and major localisation
errors of that annotation convention.

Outputs threshold sweep CSV, detailed JSON and a per-image CSV.
"""
from __future__ import annotations

import argparse
import csv
import json
import sys
from pathlib import Path

import cv2
import numpy as np
import onnxruntime as ort
import yaml


def parse_args() -> argparse.Namespace:
    p = argparse.ArgumentParser(description="Evaluate crosshair ONNX (frame-level, class + IoU)")
    p.add_argument("--model", required=True, help="crosshair.onnx path")
    p.add_argument("--data", required=True, help="dataset data.yaml")
    p.add_argument("--split", default="val", choices=["val", "test", "val+test", "train", "all"])
    p.add_argument("--imgsz", type=int, default=640)
    p.add_argument("--iou", type=float, default=0.5)
    p.add_argument("--conf-sweep", default="0.20:0.05:0.80", help="start:step:end")
    p.add_argument("--out-json", default="eval_result.json")
    p.add_argument("--out-csv", default="threshold_sweep.csv")
    p.add_argument("--out-details", default="eval_details.csv")
    return p.parse_args()


def letterbox(im: np.ndarray, size: int) -> tuple[np.ndarray, float, float, float]:
    h, w = im.shape[:2]
    scale = min(size / w, size / h)
    nw, nh = max(1, int(round(w * scale))), max(1, int(round(h * scale)))
    resized = cv2.resize(im, (nw, nh), interpolation=cv2.INTER_LINEAR)
    canvas = np.full((size, size, 3), 114, dtype=np.uint8)
    px, py = (size - nw) // 2, (size - nh) // 2
    canvas[py:py + nh, px:px + nw] = resized
    return canvas, scale, float(px), float(py)


def preprocess(im: np.ndarray, size: int) -> tuple[np.ndarray, float, float, float]:
    canvas, scale, px, py = letterbox(im, size)
    rgb = cv2.cvtColor(canvas, cv2.COLOR_BGR2RGB).astype(np.float32) / 255.0
    tensor = np.ascontiguousarray(rgb.transpose(2, 0, 1)[None, ...])
    return tensor, scale, px, py


def iou(a: np.ndarray, b: np.ndarray) -> float:
    x1 = max(a[0], b[0]); y1 = max(a[1], b[1]); x2 = min(a[2], b[2]); y2 = min(a[3], b[3])
    iw = max(0.0, x2 - x1); ih = max(0.0, y2 - y1)
    inter = iw * ih
    ua = max(0.0, a[2] - a[0]) * max(0.0, a[3] - a[1]) + max(0.0, b[2] - b[0]) * max(0.0, b[3] - b[1]) - inter
    return float(inter / ua) if ua > 0 else 0.0


def decode(raw: np.ndarray, scale: float, padx: float, pady: float, w: int, h: int):
    """Return (class_id, score, xyxy) of the highest-scoring anchor, or None."""
    if raw.ndim != 3 or raw.shape[0] != 1:
        raise ValueError(f"unexpected output shape {raw.shape}")
    if raw.shape[1] == 6:
        pred = raw[0].T   # [1,6,anchors] -> [anchors,6]
    elif raw.shape[2] == 6:
        pred = raw[0]     # already [anchors,6]
    else:
        raise ValueError(f"unexpected output shape {raw.shape}; expected 6 channels")
    # pred shape (anchors, 6): cx, cy, w, h, score_class0, score_class1
    scores = pred[:, 4:6]
    best_cls = scores.argmax(axis=1)
    best_score = scores[np.arange(scores.shape[0]), best_cls]
    i = int(best_score.argmax())
    conf = float(best_score[i])
    cls = int(best_cls[i])
    cx, cy, bw, bh = [float(x) for x in pred[i, 0:4]]
    x1 = (cx - bw / 2.0 - padx) / scale
    y1 = (cy - bh / 2.0 - pady) / scale
    x2 = (cx + bw / 2.0 - padx) / scale
    y2 = (cy + bh / 2.0 - pady) / scale
    x1 = max(0.0, min(w, x1)); y1 = max(0.0, min(h, y1))
    x2 = max(0.0, min(w, x2)); y2 = max(0.0, min(h, y2))
    if x2 <= x1 or y2 <= y1:
        return cls, conf, None
    return cls, conf, np.array([x1, y1, x2, y2], dtype=np.float32)


def read_labels(label_path: Path, w: int, h: int):
    if not label_path.is_file():
        return []
    out = []
    for line in label_path.read_text(encoding="utf-8").splitlines():
        parts = line.split()
        if len(parts) < 5:
            continue
        cls = int(float(parts[0])); cx = float(parts[1]) * w; cy = float(parts[2]) * h
        bw = float(parts[3]) * w; bh = float(parts[4]) * h
        out.append((cls, np.array([cx - bw / 2, cy - bh / 2, cx + bw / 2, cy + bh / 2], dtype=np.float32)))
    return out


def thresholds(spec: str) -> list[float]:
    if ":" not in spec:
        return [float(x) for x in spec.split(",") if x.strip()]
    start, step, end = [float(x) for x in spec.split(":")]
    vals = []
    v = start
    while v <= end + 1e-9:
        vals.append(round(v, 4)); v += step
    return vals


def main() -> int:
    args = parse_args()
    data_path = Path(args.data).resolve()
    cfg = yaml.safe_load(data_path.read_text(encoding="utf-8"))
    base = Path(cfg.get("path", data_path.parent)).resolve()
    names = cfg.get("names", {})
    if isinstance(names, list):
        names = {i: n for i, n in enumerate(names)}
    if len(names) != 2:
        print(f"ERROR: expected 2 classes, got {names!r}", file=sys.stderr)
        return 2
    splits = ["val", "test"] if args.split == "val+test" else (["train", "val", "test"] if args.split == "all" else [args.split])
    providers = ["CPUExecutionProvider"]
    sess = ort.InferenceSession(str(Path(args.model).resolve()), providers=providers)
    input_name = sess.get_inputs()[0].name
    output_name = sess.get_outputs()[0].name
    in_shape = sess.get_inputs()[0].shape
    if list(in_shape) != [1, 3, args.imgsz, args.imgsz]:
        print(f"ERROR: model input shape {in_shape} does not match {args.imgsz}", file=sys.stderr)
        return 2

    samples = []
    for split in splits:
        idir = base / str(cfg[split])
        # Ultralytics image dirs usually contain a sibling labels dir; support both layouts.
        candidates = [base / "labels" / split, idir.parent.parent / "labels" / split, idir.parent / "labels"]
        ldir = next((p for p in candidates if p.is_dir()), None)
        if ldir is None:
            print(f"ERROR: labels dir not found for split {split}", file=sys.stderr)
            return 2
        for img_path in sorted(idir.glob("*.jpg")):
            label_path = ldir / (img_path.stem + ".txt")
            samples.append((split, img_path, label_path))
    if not samples:
        print("ERROR: no images found", file=sys.stderr)
        return 2
    print(f"model={args.model} providers={providers} split={args.split} images={len(samples)}")
    print(f"classes={names}")

    records = []
    for idx, (split, img_path, label_path) in enumerate(samples):
        im = cv2.imread(str(img_path))
        if im is None:
            print(f"WARN: cannot read {img_path}", file=sys.stderr); continue
        h, w = im.shape[:2]
        tensor, scale, padx, pady = preprocess(im, args.imgsz)
        raw = sess.run([output_name], {input_name: tensor})[0]
        pred_cls, conf, pred_box = decode(raw, scale, padx, pady, w, h)
        gts = read_labels(label_path, w, h)
        rec = {
            "split": split, "image": img_path.name, "width": w, "height": h,
            "gt_count": len(gts), "gt_cls": gts[0][0] if gts else -1,
            "gt_box": gts[0][1].tolist() if gts else None,
            "pred_cls": pred_cls, "conf": conf if pred_box is not None else 0.0,
            "pred_box": pred_box.tolist() if pred_box is not None else None,
            "iou": iou(pred_box, gts[0][1]) if (gts and pred_box is not None) else 0.0,
        }
        records.append(rec)
        if (idx + 1) % 100 == 0:
            print(f"  processed {idx + 1}/{len(samples)}")

    out_dir = Path(args.out_json).resolve().parent
    out_dir.mkdir(parents=True, exist_ok=True)
    sweep = thresholds(args.conf_sweep)
    sweep_rows = []
    for thr in sweep:
        # Per-class, class-aware, IoU-constrained detection counts (one GT max per image).
        tp_cls = {0: 0, 1: 0}; pred_cls_cnt = {0: 0, 1: 0}; gt_cls_cnt = {0: 0, 1: 0}
        neg_fp = 0; wrong_cls = 0; iou_fail = 0; presence_tp = presence_fp = presence_fn = presence_tn = 0
        for r in records:
            has_gt = r["gt_count"] > 0
            if has_gt:
                gt_cls_cnt[r["gt_cls"]] += 1
            if r["conf"] >= thr:
                pred_cls_cnt[r["pred_cls"]] += 1
                ok = has_gt and r["pred_cls"] == r["gt_cls"] and r["iou"] >= args.iou
                if ok:
                    tp_cls[r["gt_cls"]] += 1
                if has_gt:
                    if r["pred_cls"] != r["gt_cls"]:
                        wrong_cls += 1
                    elif r["iou"] < args.iou:
                        iou_fail += 1
                else:
                    neg_fp += 1
                if has_gt:
                    presence_tp += 1
                else:
                    presence_fp += 1
            else:
                if has_gt:
                    presence_fn += 1
                else:
                    presence_tn += 1
        tp = tp_cls[0] + tp_cls[1]
        pred_total = pred_cls_cnt[0] + pred_cls_cnt[1]
        gt_total = gt_cls_cnt[0] + gt_cls_cnt[1]
        precision = tp / pred_total if pred_total else 0.0
        recall = tp / gt_total if gt_total else 0.0
        f1 = 2 * precision * recall / (precision + recall) if (precision + recall) else 0.0
        pres_precision = presence_tp / (presence_tp + presence_fp) if (presence_tp + presence_fp) else 0.0
        pres_recall = presence_tp / (presence_tp + presence_fn) if (presence_tp + presence_fn) else 0.0
        pres_f1 = 2 * pres_precision * pres_recall / (pres_precision + pres_recall) if (pres_precision + pres_recall) else 0.0
        rec_cls = {}
        prec_cls = {}
        for c in (0, 1):
            rec_cls[c] = tp_cls[c] / gt_cls_cnt[c] if gt_cls_cnt[c] else 0.0
            prec_cls[c] = tp_cls[c] / pred_cls_cnt[c] if pred_cls_cnt[c] else 0.0
        row = {
            "threshold": thr, "gt": gt_total, "tp": tp, "pred": pred_total,
            "precision": precision, "recall": recall, "f1": f1,
            "recall_c0": rec_cls[0], "recall_c1": rec_cls[1],
            "precision_c0": prec_cls[0], "precision_c1": prec_cls[1],
            "neg_fp": neg_fp, "wrong_cls": wrong_cls, "iou_fail": iou_fail,
            "presence_precision": pres_precision, "presence_recall": pres_recall, "presence_f1": pres_f1,
        }
        sweep_rows.append(row)
        print("thr={threshold:.2f} P={precision:.3f} R={recall:.3f} F1={f1:.3f} "
              "R0={recall_c0:.3f} R1={recall_c1:.3f} negFP={neg_fp} wrongCls={wrong_cls} iouFail={iou_fail}".format(**row))

    with open(args.out_csv, "w", newline="", encoding="utf-8") as fp:
        wr = csv.DictWriter(fp, fieldnames=list(sweep_rows[0].keys()))
        wr.writeheader(); wr.writerows(sweep_rows)
    details_path = Path(args.out_details)
    with open(details_path, "w", newline="", encoding="utf-8") as fp:
        fields = ["split", "image", "gt_count", "gt_cls", "pred_cls", "conf", "iou", "gt_box", "pred_box"]
        wr = csv.DictWriter(fp, fieldnames=fields, extrasaction="ignore")
        wr.writeheader()
        for r in records:
            row = dict(r)
            row["gt_box"] = json.dumps(row["gt_box"])
            row["pred_box"] = json.dumps(row["pred_box"])
            wr.writerow(row)
    summary = {
        "model": str(Path(args.model).resolve()), "data": str(data_path), "split": args.split,
        "iou_threshold": args.iou, "classes": names, "images": len(records),
        "sweep": sweep_rows,
        "notes": "One GT box per positive image. Precision counts all frames; per-class recall uses class- and IoU-matched predictions. "
                 "This dataset uses fixed centre-box labels; localisation is not a tight-object benchmark.",
    }
    Path(args.out_json).write_text(json.dumps(summary, ensure_ascii=False, indent=2), encoding="utf-8")
    print("WROTE", args.out_json, args.out_csv, args.out_details)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
