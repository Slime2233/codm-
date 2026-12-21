# NOTICE / 第三方组件与素材声明

本项目整体（桌面程序源码、训练脚本、文档与 `models/crosshair.onnx` 模型权重）依据 **GNU Affero General Public License v3.0（AGPL-3.0）** 发布，完整许可证见 [LICENSE](LICENSE)。

以下组件、工具和素材的版权归各自权利人所有。它们不受本项目 AGPL-3.0 许可证的重新授权，也不属于本项目所有。

## 1. Ultralytics YOLO11

- 用途：`models/crosshair.onnx` 使用 Ultralytics YOLO11s 训练得到；`训练/` 中的训练与导出脚本依赖 `ultralytics` 包。
- 许可证：AGPL-3.0（商业闭源使用需另行取得 Ultralytics Enterprise License）。
- 项目地址：<https://github.com/ultralytics/ultralytics>
- 许可说明：<https://www.ultralytics.com/license>
- 说明：Ultralytics 明确要求使用其代码、训练流程或训练/微调所得模型的项目以 AGPL-3.0 开源，或取得商业许可。本项目据此选择 AGPL-3.0。

## 2. 桌面运行时依赖

| 组件 | 版本 / 来源 | 许可证 / 说明 |
| --- | --- | --- |
| ONNX Runtime（`Microsoft.ML.OnnxRuntime.Gpu`） | 1.22.1，NuGet | MIT；<https://github.com/microsoft/onnxruntime> |
| .NET Framework 4.8 / WPF / Windows Forms | Windows 系统组件 | Microsoft 软件许可条款 |
| NVIDIA CUDA Runtime / cuBLAS / cuDNN / cuFFT / NVRTC / NVJitLink | 12.8 / 9.10.2 / 11.3.3.83 等 | NVIDIA 许可条款；仅随 Release 便携包分发，见 `THIRD_PARTY_LICENSES/` |
| zlib（`zlibwapi.dll`） | 1.3.x 兼容构建 | zlib License；见 `THIRD_PARTY_LICENSES/zlib-license.txt` |
| Microsoft Visual C++ 2015–2022 x64 运行库 | 14.52.37025.0 | Microsoft 可分发代码条款；见 `THIRD_PARTY_LICENSES/Microsoft-VC-Runtime.txt` |

Release 便携包中第三方运行库的完整许可文本位于包内 `THIRD_PARTY_LICENSES/` 目录，DLL 版本与 SHA-256 清单见包内 `CUDA运行库清单.json` 和 `验收记录/cuda_runtime_manifest.json`。

## 3. 训练依赖

`训练/requirements.txt` 中的 Python 包（Ultralytics、ONNX、onnxslim、ONNX Runtime、PyYAML、NumPy、OpenCV、Pillow）分别遵循其自身许可证。训练数据与检查点中可能涉及的第三方权利由使用者自行确认。

## 4. 游戏音效与商标

- Release 便携包内置的“音效库”包含来自《使命召唤》《战地》《守望先锋》《三角洲行动》《穿越火线》《终极角逐》等商业游戏的音效素材（16 个游戏包，78 个 WAV）。
- 这些音效、游戏名称、图标和商标的版权 / 商标权归各游戏开发商、发行商或其他权利人所有。
- **本项目不拥有这些音频的版权，也未获得任何游戏公司的授权或背书。这些音频不属于 AGPL-3.0 的授权范围，不应被视为本项目“开源”内容的一部分。**
- 源码仓库不包含上述游戏音效；Release 中的内置音效仅为保留现有便携发行版的完整性而随包提供。
- 如果你重新分发、公开传播或商业使用这些音效，请自行确认并取得所需授权。若你是权利人并认为本发行包中的内容侵犯了你的权利，请通过 GitHub Issue 联系维护者，我们会在核实后移除相关内容。
- 建议用户优先使用自己制作、购买或明确获得授权的音效，按 `使用说明.md` 中“自定义音效”的格式放入 `音效库\`。

## 5. 截图与验收素材

`预览/` 与 `验收记录/` 中的截图、日志来自本项目的实际运行和测试画面，用于说明功能与验证结果。画面中的游戏内容、UI 与商标仍归对应游戏权利人所有。原始训练视频素材未随仓库发布。

## 6. 无关联声明

本项目与 Activision、腾讯、EA、Ubisoft、Blizzard、Embark Studios 等游戏公司不存在任何关联、赞助或背书关系。所有游戏名称与商标仅用于说明兼容对象和素材来源。
