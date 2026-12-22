# 对应源码说明 / Corresponding Source

本文件随二进制发行版（Release 便携包）一并提供，用于说明该二进制对应的源代码位置。

- 项目：CODM 击杀音效助手（CODM Kill Sound Assistant）
- 版本：v2.1.3
- 对应源码：<https://github.com/19963308844/codm-/tree/v2.1.3>
- 完整仓库：<https://github.com/19963308844/codm->
- 许可证：GNU Affero General Public License v3.0（见随包 `LICENSE`）
- 构建脚本与工程：源码仓库中的 `源码/` 目录，入口为 `源码/build.ps1` 与 `源码/击杀音效助手.csproj`

桌面程序源码、YOLO 模块、训练 / 导出 / 评估脚本、模型 `models/crosshair.onnx`、文档与全部验收记录均在该源码仓库中公开。二进制便携包是在该源码基础上使用 .NET SDK 8 构建，并附带预编译的 ONNX Runtime（CUDA 与 DirectML 原生运行库）、CUDA / cuDNN / DirectML / VC++ 运行库和示例音效库。

如果你从其他渠道获得了本程序的二进制文件，可凭上述地址获取对应源码。

---

This file accompanies the binary release and identifies the corresponding source code under the GNU Affero General Public License v3.0.
