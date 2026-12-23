# NOTICE / 第三方组件与素材声明

本项目桌面程序源码、文档与随包 YOLO 模型 `models/crosshair_yolov8n.onnx`、`models/crosshair_yolo11s.onnx` 依据 **GNU Affero General Public License v3.0（AGPL-3.0）** 发布，完整许可证见 [LICENSE](LICENSE)；YOLOv8n/YOLO11s 模型经 Ultralytics 训练/导出，商业闭源使用需另行取得 Ultralytics 商业许可。**例外**：归档的 FastestDet 兼容模型 `models/legacy/crosshair_fastestdet.onnx` 依据 **BSD 3-Clause** 发布，详见第 2 节，许可证文本见 `THIRD_PARTY_LICENSES/FastestDet-LICENSE.txt`。

以下组件、工具和素材的版权归各自权利人所有。它们不受本项目 AGPL-3.0 许可证的重新授权，也不属于本项目所有。

## 1. Ultralytics YOLO（YOLOv8n / YOLO11s）

- 用途：当前默认模型 `models/crosshair_yolo11s.onnx` 使用 Ultralytics YOLO11s 训练得到（640 输入）；识别页可切换的 `models/crosshair_yolov8n.onnx` 使用 Ultralytics 8.4.251 训练/导出（YOLOv8n，640 输入；v2.5.0 在 c01–c105 全部可用 104 段数据上完成最终重训）。Release 精简包不包含训练数据、检查点、日志与训练脚本；源码仓库的 `训练/` 另保留 YOLO11s 的训练脚本与元数据。
- 许可证：AGPL-3.0（商业闭源使用需另行取得 Ultralytics Enterprise License）。
- 项目地址：<https://github.com/ultralytics/ultralytics>
- 许可说明：<https://www.ultralytics.com/license>
- 说明：Ultralytics 明确要求使用其代码、训练流程或训练/微调所得模型的项目以 AGPL-3.0 开源，或取得商业许可。本项目据此选择 AGPL-3.0。

## 2. FastestDet

- 用途：归档的 FastestDet 兼容模型 `models/legacy/crosshair_fastestdet.onnx` 基于 `dog-qiuqiu/FastestDet`（commit `50473cd155cb088aa4a99e64ff6a4b3c24fa07e1`）的 ShuffleNetV2 单尺度 anchor-free 结构训练/导出。本精简包不包含 FastestDet 上游源码；上游项目地址见下。
- 许可证：BSD 3-Clause（Copyright (c) 2022, xuehao.ma）；完整文本见 `THIRD_PARTY_LICENSES/FastestDet-LICENSE.txt`。
- 项目地址：<https://github.com/dog-qiuqiu/FastestDet>
- 说明：该模型权重不走 Ultralytics YOLO 的许可；YOLOv8n 与 YOLO11s 模型按 AGPL-3.0 处理。使用时请分别遵守各模型各自的许可与依赖声明。

## 3. 桌面运行时依赖

| 组件 | 版本 / 来源 | 许可证 / 说明 |
| --- | --- | --- |
| ONNX Runtime（`Microsoft.ML.OnnxRuntime.Gpu` / `Microsoft.ML.OnnxRuntime.DirectML`） | 1.22.1，NuGet | MIT；<https://github.com/microsoft/onnxruntime> |
| Microsoft DirectML（`DirectML.dll`） | 1.15.4，NuGet | Microsoft DirectML 可分发代码许可；仅随 Release 便携包分发，见 `THIRD_PARTY_LICENSES/` |
| .NET Framework 4.8 / WPF / Windows Forms | Windows 系统组件 | Microsoft 软件许可条款 |
| NVIDIA CUDA Runtime / cuBLAS / cuDNN / cuFFT | 12.8 / 9.10.2 / 11.3.3.83 等 | NVIDIA 许可条款；仅随 Release 便携包分发，见 `THIRD_PARTY_LICENSES/` |
| zlib（`zlibwapi.dll`） | 1.3.x 兼容构建 | zlib License；见 `THIRD_PARTY_LICENSES/zlib-license.txt` |
| Microsoft Visual C++ 2015–2022 x64 运行库 | 14.52.37025.0 | Microsoft 可分发代码条款；见 `THIRD_PARTY_LICENSES/Microsoft-VC-Runtime.txt` |
| Fody / Costura.Fody | 6.9.3 / 6.2.0，NuGet | MIT；构建时把托管 DLL 嵌入 exe，Costura 运行时代码已随 exe 分发；声明见 `THIRD_PARTY_LICENSES/Fody-LICENSE.txt`、`THIRD_PARTY_LICENSES/Costura.Fody-LICENSE.txt` |

Release 便携包中第三方运行库的完整许可文本位于包内 `THIRD_PARTY_LICENSES/` 目录；CUDA 运行库位于 `runtime\cuda\`，DirectML 运行库位于 `runtime\dml\`。当前两个 YOLO 模型不使用的 cuDNN advanced 与 NVRTC/NVJitLink 组件未随本精简包提供。

## 4. 训练依赖

Release 精简包不包含训练资料、训练脚本或检查点；源码仓库的 `训练/` 保留了 YOLO11s 的训练、导出与离线评估脚本及元数据。训练/开发资料中的 Python 包（Ultralytics、ONNX、ONNX Runtime、NumPy、OpenCV、PyTorch 等）分别遵循其自身许可证。训练数据与检查点中可能涉及的第三方权利由使用者自行确认。

## 5. 游戏音效与商标

- Release 便携包内置的“音效库”包含来自《使命召唤》《战地》《守望先锋》《三角洲行动》《穿越火线》《终极角逐》等商业游戏的音效素材（16 个游戏包，79 个 WAV）。
- 这些音效、游戏名称、图标和商标的版权 / 商标权归各游戏开发商、发行商或其他权利人所有。
- **本项目不拥有这些音频的版权，也未获得任何游戏公司的授权或背书。这些音频不属于 AGPL-3.0 的授权范围，不应被视为本项目“开源”内容的一部分。**
- 源码仓库不包含上述游戏音效；Release 中的内置音效仅为保留现有便携发行版的完整性而随包提供。
- 如果你重新分发、公开传播或商业使用这些音效，请自行确认并取得所需授权。若你是权利人并认为本发行包中的内容侵犯了你的权利，请通过 GitHub Issue 联系维护者，我们会在核实后移除相关内容。
- 建议用户优先使用自己制作、购买或明确获得授权的音效，按 `文档\使用说明.md` 中“自定义音效”的格式放入 `音效库\`。

## 6. 截图与验收素材

Release 精简包不包含历史截图、验收记录与预览图；源码仓库保留了 v2.1.3 的 `验收报告.md`、`验收记录/` 与 `预览/` 作为历史资料。原始训练视频素材未随仓库或发行包发布。

## 7. 无关联声明

本项目与 Activision、腾讯、EA、Ubisoft、Blizzard、Embark Studios 等游戏公司不存在任何关联、赞助或背书关系。所有游戏名称与商标仅用于说明兼容对象和素材来源。
