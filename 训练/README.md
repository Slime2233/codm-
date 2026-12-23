# 准星红叉 YOLO：数据、训练、导出与验收

> 本目录保留的是 YOLO11s 的历史训练、导出与离线评估资料；v2.6.4 仍默认使用 YOLO11s，v2.6.2 起另提供可切换的 YOLOv8n 模型。YOLOv8n 全量重训的素材/结果不在本仓库内。模型文件因 v2.6 的多模型布局重命名为 `models\crosshair_yolo11s.onnx`，本文和脚本中的路径已同步。

本目录是桌面程序 **红叉识别模型** 的训练/导出工具，不参与桌面程序运行。桌面程序只需要导出的 `models\crosshair_yolo11s.onnx`（ONNX Runtime C#）。

> 程序默认引擎为 `yolo`；模型缺失、ONNX Runtime 初始化失败或推理连续异常时，会写日志并自动回到 `legacy` 旧红叉算法。可用 `config.ini` 的 `[准星YOLO] 引擎=legacy` 强制走旧算法。

## 1. 识别目标与类别

只识别多人模式「击杀准星红叉」，不识别普通命中白叉、瞄准期红准星、粉/紫特效瞄准镜、红色墙/集装箱、爆炸、ID 名称文字或击杀播报栏。

模型固定 **2 类**，顺序不能改：

| 索引 | 名称 | 含义 |
| --- | --- | --- |
| 0 | `crosshair_normal` | 普通击杀红叉 |
| 1 | `crosshair_headshot` | 爆头击杀红叉（红叉 + 爆头环 / 100 等） |

输出的每个候选包含 `detected`、`confidence`、`class_id`、`class_name`、`bbox`（ROI 像素坐标）。程序发声门控只看 `detected/confidence`，但类别仍输出并参与日志，界面会计入普通/爆头。

桌面程序中的独立检测模块 API（`源码\Yolo\`）：

- `CrosshairDetector.Detect(CrosshairFrame)` → `CrosshairDetection`（`Detected`、`Confidence`、`ClassId`、`ClassName`、`BBox`）。
- `CrosshairDetectionAdapter.Detect(CrosshairFrame)` → `bool`，供仍按旧布尔结果调用的位置使用；`DetectDetailed` 仍返回完整结果，不会重复推理。
- 检测器只做 top-1 解码（无额外 NMS / 多阶段后处理）；门控、队列和线程由 `CrosshairTriggerGate`、`YoloFrameQueue`、`YoloMarkerPipeline` 负责。

## 2. 数据要求（关键）

训练图片必须是 **桌面程序实际送入模型的同一块 ROI 画面**，不要用 1920×1080 全图训练：

- 程序在 2560×1440 参考坐标下 `ROI宽=ROI高=480`，按游戏画面高度缩放：1080p 实际 **360×360**、1440p **480×480**。默认以校准后的准星中心为中心，不二次裁剪。
- 截图/录屏帧率 ≥60fps，ROI 中心与 `config.ini` 的实际 ROI 对齐；不要缩放、裁边、加滤镜或改色彩空间（JPEG 压缩可接受）。
- 正样本：红叉出现期间的核心帧；红叉通常持续 8–25 帧。只在红叉清晰可见的帧标正样本，边界半遮挡/半淡出帧宁可不标，也不要标成负样本。
- 负样本必须覆盖：普通命中白叉、粉色/紫色瞄准镜环和红 X 瞄准准星（未击杀）、红色集装箱/红墙/红名/血条、爆炸与白闪、枪口特效、击杀播报 HUD 区域、纯背景。负样本比例建议 ≥ 正样本的 30%，本项目实际约 80%。
- **类别 1 必须只标爆头击杀红叉**；看不清普通/爆头的特效帧不要硬分，留给 `legacy` 或人工复核。
- 本项目的 76 段原始素材来自 `E:\DSHgkq\redx-samples`（约 10,982 帧，1920×1080@60fps）。所有帧先按中心裁出 360×360 ROI，人工/工具筛选出红叉可见窗口，再训练。
- **不足素材/场景**：这 76 段实际只有两张地图（码头/练习场、室内训练场）。至少第三张地图的 60fps 素材尚未纳入；详见 `..\验收报告.md` 中的覆盖缺口。

### 本项目标注规范（固定居中框）

击杀红叉始终围绕准星中心，且任务只做「有没有红叉 / 普通还是爆头」，因此本项目的标注框采用**固定屏幕中心框**，不强行拟合像素级边缘：

- 普通击杀：360×360 ROI 中心 `200×200` → YOLO 归一化 `0.5 0.5 0.555556 0.555556`（类 0）
- 爆头击杀：360×360 ROI 中心 `260×260` → `0.5 0.5 0.722222 0.722222`（类 1）

所有正样本只标 1 个框；复现训练时请保持同一框尺寸。评估 IoU 时按此固定框计算，因此本项目的 IoU 不是紧致轮廓 benchmark；它主要衡量是否存在红叉、类别是否正确和粗定位是否明显跑偏。

### 数据切分与规模

- 按 **整段视频** 切分，同一视频的帧不会跨 train/val/test，避免泄漏。
- 最终 v2 数据集（含粉/紫瞄准镜击杀窗口）共有 71 段素材、114 个正样本事件、1481 个窗口帧。
- 训练集：43 段、61 个事件、779 正帧 + 623 负帧 = 1402 帧；爆头类做过 3 个确定性增强副本（水平翻转 / 轻微亮度 / 翻转+亮度）后，**总 1690 帧（正样本 1067 = 普通 683 + 爆头 384，负样本 623）**。
- 验证集：16 段、23 事件、305 正帧 + 244 负帧 = 549 帧（普通 270 / 爆头 35）。
- 测试集：17 段、30 事件、397 正帧 + 318 负帧 = 715 帧（普通 351 / 爆头 46）。
- 负样本约 60% 来自无红叉素材（命中/枪口特效/红底/误触发素材）及粉/紫瞄准镜的非击杀帧，40% 来自正样本视频的非事件帧（与正区间至少隔 10 帧）；与正样本没有重复或冲突标签。
- **标注修订记录**：初版（v1）把 c59–c72 的粉/紫瞄准镜片段全部当困难负样本（因为肉眼看红叉被染色/遮挡，不够清晰），只用 57 段、90 个“清晰红叉”事件训练。初版模型在整机回放中对 c59–c72 多段素材产生了高置信检测，且帧位与旧版触发的击杀时刻、素材文件名标注的击杀数高度对应（例如 c65 7 连、c70 双杀）。因此 v2 将 c59–c71 的旧版候选窗口、以及 c72 的第二段窗口（70–89；第 37 帧的单帧候选是假的）重新标为**普通击杀正样本**，其余粉/紫帧仍保留为困难负样本。v2 最终使用该修订数据。
- `c04`（击杀播报，2617 帧）另有一批未逐帧定类的击杀；仍未标正样本，只在远离旧触发帧处取负样本，避免把未知类型（普通/爆头）硬标错。

## 3. 目录结构与命令

```
训练\
  train_crosshair.py      Ultralytics 训练（yolo11s、640、150 epochs 等）
  export_onnx.py          ONNX 导出（opset 17、nms=False、dynamic=False）+ CPU 校验
  evaluate_onnx.py        ONNX 帧级评估、阈值扫描、按类别召回
  requirements.txt        Python 训练/导出依赖
  data.example.yaml       data.yaml 示例
  README.md               本文件
```

本工作区使用的完整 v2 数据集位于 `E:\DSHgkq\redx-yolo\dataset_v2\`（含 `images/train|val|test`、`labels/...`、`data.yaml`、`labels_manifest.csv`、`positive_intervals.json`）；初版 v1 仍在 `dataset\`。你也可以按同样结构准备自己的数据。`训练\dataset_artifacts\` 保存了 v2 的清单与切分元数据。

### 环境

```powershell
python -m venv .venv
.\.venv\Scripts\python.exe -m pip install --upgrade pip
# 先按 PyTorch 官网装与本机 CUDA 匹配的 torch/torchvision；本项目实际使用 torch 2.8.0+cu128
.\.venv\Scripts\python.exe -m pip install -r requirements.txt
```

- 需要 Python 3.10–3.12、Ultralytics（本项目 8.4.251）、ONNX/ONNX Runtime（CPU 版即可做导出和离线评估）。
- 训练必须用正确 CUDA 版本的 PyTorch；无 GPU 时脚本会退回 CPU，但会非常慢。
- Windows 如果报「页面文件太小」或 DataLoader worker 加载 CUDA DLL 失败，改用 `--workers 0` 并适当减小 `--batch`（本项目最终用 `batch=8, workers=0`）。

### 训练

```powershell
cd 训练
python train_crosshair.py `
  --data E:\DSHgkq\redx-yolo\dataset\data.yaml `
  --model E:\DSHgkq\redx-yolo\weights\yolo11s.pt `
  --project E:\DSHgkq\redx-yolo\runs --name crosshair `
  --epochs 150 --batch 8 --workers 0
```

关键参数（脚本已内置，可在 `train_crosshair.py` 调整）：yolo11s、`imgsz=640`、`epochs=150`、`patience=30`、`mosaic=0.5`、`close_mosaic=20`、`mixup=0.0`、`degrees=0.0`、`fliplr=0.5`、`hsv_s=0.7`、`hsv_v=0.4`。

产物：

- `runs\crosshair\weights\best.pt`（脚本结束会打印 `BEST_WEIGHTS=`）
- `runs\crosshair\results.csv`、混淆矩阵、PR 曲线等

### 导出

```powershell
python export_onnx.py `
  --weights E:\DSHgkq\redx-yolo\runs\crosshair\weights\best.pt `
  --out ..\models\crosshair_yolo11s.onnx
```

`export_onnx.py` 固定 `nms=False / dynamic=False / batch=1 / opset=17 / simplify=True`，随后用 ONNX Runtime CPU 校验：输入必须是 `[1,3,640,640]`，输出必须是 `[1,6,8400]`（或 `[1,8400,6]`），并实际跑一次推理。桌面程序的 C# 解码器会拒绝不匹配的模型。

### 离线评估

```powershell
python evaluate_onnx.py --model ..\models\crosshair_yolo11s.onnx --data E:\DSHgkq\redx-yolo\dataset\data.yaml --split val --out-json ..\logs\eval_val.json --out-csv ..\logs\eval_val_thresholds.csv --out-details ..\logs\eval_val_details.csv
python evaluate_onnx.py --model ..\models\crosshair_yolo11s.onnx --data E:\DSHgkq\redx-yolo\dataset\data.yaml --split test --out-json ..\logs\eval_test.json --out-csv ..\logs\eval_test_thresholds.csv --out-details ..\logs\eval_test_details.csv
```

评估口径：

- 每张正样本图最多一个真实框；`precision = 正确类别且 IoU≥阈值 的预测数 / 阈值以上预测总数`，`recall = 上述正确检出 / 全部真实框`。
- 同时输出类 0/类 1 召回、负样本假阳性数、类别错误数、IoU 错误数、阈值扫描 CSV 和逐图明细。
- 注意：本项目用固定中心框标注，IoU 只用于检查框是否明显跑偏；**真实发声验收以整机回放（C# + 真实视频 + 音效提交日志）为准**。

### 部署到桌面程序

把导出的 ONNX 放到程序根目录 `models\crosshair_yolo11s.onnx`（或修改 `config.ini` 的 `[准星YOLO] 模型路径`）。程序启动日志应打印：

- `识别引擎配置：yolo ... 模型=...`
- `YOLO 模型加载成功：... 后端=CUDAExecutionProvider/CPUExecutionProvider ...`
- 每 5 秒 `[YOLO] 统计: 入队=... 丢弃=... 推理=... 检出=... 触发=... 队列=... 推理ms(...) ...`

## 4. 本工作区实际训练记录

1. **v1（仅清晰红叉样本）**：`yolo11s.pt` 从零训练，`imgsz=640, batch=8, workers=0, epochs=150`、早停 patience=30；实际在第 103 轮早停，最佳权重为第 73 轮。验证集 P=0.966、R=0.994、mAP50=0.992、mAP50-95=0.991；分类别 mAP50-95：普通 0.982、爆头 1.000。该模型用于发现粉/紫瞄准镜素材上的标注缺口。
2. **v2（加入粉/紫瞄准镜击杀正样本）**：以上一步 `best.pt` 为初始权重，在 `dataset_v2` 上微调：`epochs=50, lr0=0.003, batch=8, workers=0, patience=20`；实际 45 轮早停，最佳第 25 轮。验证集 P=0.978、R=0.989、mAP50=0.997、mAP50-95=0.995；分类别 mAP50-95：普通 0.990、爆头 1.000。最终交付 `models\crosshair_yolo11s.onnx` 来自此 v2 模型。
3. **阈值**：程序初始默认值保持 `0.45`；按整机回放验证结果将随包 `config.ini` 调为 `0.70`（见验收报告）。
4. 训练日志、ONNX 和两类评估脚本输出见 `E:\DSHgkq\redx-yolo\logs\`；更完整的整机回放与 10 分钟稳定性结果见上级目录 `验收报告.md`。训练脚本不修改桌面程序配置，也不自动覆盖 `models\crosshair_yolo11s.onnx`；请人工确认后再替换。

## 5. 复现实验索引

数据标注、整机回放与稳定性证据的汇总见 `..\验收报告.md`。
