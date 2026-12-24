# 对应源码说明 / Corresponding Source

本文件随二进制发行版（精简便携包）一并提供，用于说明该二进制对应的源代码位置。

- 项目：CODM 击杀音效助手（CODM Kill Sound Assistant）
- 版本：v2.7.1-performance
- 桌面程序对应源码：`源码\`（`击杀音效助手.cs`、`Capture\`、`Runtime\`、`Yolo\`、`击杀音效助手.csproj`、`build.ps1` 等）；Release 便携包内位于 `开发资料\源码\`
- 模型文件：`models\crosshair_yolov8n.onnx`、`models\crosshair_yolo11s.onnx`；FastestDet 兼容模型 `models\legacy\crosshair_fastestdet.onnx`
- 历史训练/验收资料：Release 精简包不包含训练数据、训练检查点、训练日志和 v2.3–v2.6 历史验收记录；源码仓库另保留 `训练\`（YOLO11s 训练/导出/评估脚本）以及 v2.1.3 的 `验收报告.md`、`验收记录\`、`预览\` 等历史资料。
- 历史公网源码（v2.1.3）：<https://github.com/Slime2233/codm-/tree/v2.1.3>
- 许可证：
  - 桌面程序、YOLOv8n 模型（`models\crosshair_yolov8n.onnx`）及 YOLO11s（`models\crosshair_yolo11s.onnx`）相关内容：GNU Affero General Public License v3.0（见随包 `LICENSE` 与 `NOTICE.md`）；YOLOv8n 使用 Ultralytics 训练/权重，商业闭源使用需另行取得 Ultralytics 商业许可；
  - 归档的 FastestDet 兼容模型（`models\legacy\crosshair_fastestdet.onnx`）：BSD 3-Clause（完整文本见 `THIRD_PARTY_LICENSES\FastestDet-LICENSE.txt`）。

二进制精简包是在 `源码\` 的基础上使用 .NET SDK 8 构建的，并附带预编译的 ONNX Runtime（CUDA 与 DirectML 原生运行库）、CUDA / cuDNN / DirectML / VC++ 运行库、模型和示例音效库。构建入口为 `源码\build.ps1`。

本精简包删除的内容：训练素材、YOLO 训练检查点与日志、历史实验模型、历史验收记录、界面预览、运行日志，以及当前 YOLOv8n/YOLO11s 模型不使用的 cuDNN advanced 与 NVRTC/NVJitLink 组件。根目录的托管 DLL（含 SharpDX 4.2.0）在构建时通过 Costura.Fody 嵌入 `击杀音效助手.exe`（`源码\FodyWeavers.xml`），原生 CUDA/DirectML 运行库仍在 `runtime\cuda`、`runtime\dml`。程序仍保留模型切换、CUDA/DirectML/CPU 选择、门控、冷却、再武装、音效和回退逻辑；v2.7.1-performance 的截图速率、抓屏、日志、音效库监视模块源码位于 `源码\`、`源码\Capture\` 与 `源码\Runtime\`。

---

This file identifies the corresponding source code for the binary release. The desktop application source is in this repository's `源码\` directory and in `开发资料\源码\` inside the portable release package. The YOLOv8n/YOLO11s models are included; training data, training checkpoints/logs, historical experiment models and historical acceptance records are not included in this slim runtime package. The root managed dependencies, including SharpDX 4.2.0 (MIT, see `THIRD_PARTY_LICENSES/SharpDX-LICENSE.txt`), are embedded into `击杀音效助手.exe` at build time using Costura.Fody (`源码\FodyWeavers.xml`), while native CUDA/DirectML runtime files remain in `runtime\cuda` and `runtime\dml`. The application code and the YOLOv8n/YOLO11s models remain under AGPL-3.0 (YOLOv8n/YOLO11s via Ultralytics; commercial closed-source use requires an Ultralytics license); the archived FastestDet model is under BSD 3-Clause (see `THIRD_PARTY_LICENSES/FastestDet-LICENSE.txt`).
