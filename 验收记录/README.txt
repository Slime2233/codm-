准星YOLO验收记录索引

训练/模型
- train_v1.log, train_v2.log: 两阶段训练日志。
- ultralytics_results_v1.csv, ultralytics_results_v2.csv: 各轮训练/验证指标。
- eval_val.json/csv/details, eval_test.json/csv/details: 自写帧级 ONNX 评估（阈值扫描）。
- export_v1.log, export_v2.log: ONNX 导出记录。

整机回放（VideoFast + 真实程序）
- replay_test_* / replay_val_*: 阈值 0.70 的选型回放（另含 .65/.45 对照）。
- cleanpath_test_* / cleanpath_val_*: 随包 CUDA、便携目录、PATH 仅 Windows 系统+FFmpeg、清除 CUDA/Python 环境变量后的最终完整回放（test 30/30；val 22/23）。
- bundle_test_*: 使用随包 CUDA、无外部 CUDA 目录的完整 test 回放（30/30，0 额外）。
- portable_c37_*: 从干净便携副本运行的单段 c37 回放。
- portable_clean_start.txt / portable_nogpu_fallback.txt: PATH 仅系统目录时 GPU 启动与模拟无 GPU 回退的模块/日志记录。
- moved_sound_paths.txt: 复制到新目录、旧绝对音效路径不存在时，自动解析到本目录音效库的记录。

稳定性
- soak_summary.json / soak_*.csv / soak_applog.txt: 加 CUDA 包之前的 10 分钟稳定性（历史）。
- bundle_soak_summary.json / bundle_soak_samples.csv / bundle_soak_applog.txt: 使用随包 CUDA 的最终 10 分钟稳定性（601.3 s）。

回退/其他
- auto_fallback_*, cpu_fallback_*: 加库前的 CPU 回退/强制 CPU 证据。
- missing_model_fallback_applog.txt: 模型缺失自动回退 legacy。
- legacy_mode_applog.txt: legacy 模式回归。
- gate_test.txt: 门控单元测试。

CUDA 运行库
- CUDA运行库清单.json（程序根目录）: 随包 25 个 DLL 的版本/大小/SHA-256。
- cuda_runtime_manifest.json: 同上，含来源包版本。
- cuda_wheels.json: 下载的官方 NVIDIA wheel 来源与 SHA-256。
- final_hashes.json: 最终 exe/model/config/CUDA 清单的 SHA-256。

YOLO 后界面精简（2026-12-22）
- ui_cleanup_tab0..3.png / ui_cleanup_preview.png: 精简后的四个页签与拼图预览。
- ui_cleanup_test_*: 最终 exe 的完整 test 回放（17 段 30 次，0 额外触发，CUDA）。
- ui_cleanup_c37_*: 最终 exe 的单段 c37 快速回归。
- ui_cleanup_legacy_applog.txt: 精简界面后 legacy 模式仍可正常触发。
- final_hashes.json 已更新为新 exe/config 的哈希。

v2.1 通用 GPU 版（2026-12-22，追加）
- v2.1_gpu_smoke.md: 实际 exe 的 CUDA / DirectML / CPU 启动选择、4 张 test 帧的三后端分类/置信度对比，以及 CUDA_VISIBLE_DEVICES=-1 回退说明。
- v2.1_final_hashes.json: v2.1.0 的 exe、config、运行库目录与清单哈希。
- v2.1_build_info.json: v2.1 源码、YOLO 源文件、csproj、exe 与构建脚本的 SHA-256。
- runtime\cuda 与 runtime\dml 分别提供 CUDA 与 DirectML 原生运行库；根目录不再放 onnxruntime*.dll。
- 上述 test 30/30、val 22/23、601.3 秒稳定性及界面回放均为 v2.0.0（CUDA）历史数据；v2.1.0 尚未重跑完整 17 段回放，AMD/Intel 的 DirectML 结果待朋友实机反馈。

v2.1.1 低占用模式（2026-12-22，追加）
- v2.1.1_low_usage.md: 本机 DirectML 下低延迟优先/低占用优先的 5 秒统计对比（约 82fps 对 28fps，队列 2/2 对 0/2），以及 UI 开关即时生效验证。
- v2.1.1_final_hashes.json: v2.1.1 的 exe、config、运行库清单与关键文件哈希。
- v2.1.1_build_info.json: v2.1.1 源码、YOLO 源文件、csproj、exe 与构建脚本的 SHA-256。
- v2.1.1 的新开关只限制 YOLO 推理喂帧；模型、阈值和 2/3 门控不变。Intel Arc B580 上 v2.1.1 的 GPU 占用对比仍待朋友反馈。

v2.1.2 内存优化（2026-12-22，追加）
- v2.1.2_memory.md: 去除每次推理约 201.6KB 输出张量复制、CUDA cuDNN 工作区/arena 策略和 DirectML memory pattern 关闭的代码说明，以及最终 exe 在强制 CUDA / DirectML 下的 9 秒冒烟测试（各推理约 139 次/5 秒，后端未回退，托管堆约 8–9MB）。
- v2.1.2_build_info.json: 最终 v2.1.2 源码、YOLO 源文件、csproj、exe 与构建脚本的 SHA-256。
- v2.1.2_final_hashes.json: v2.1.2 最终 exe、config、plan、模型与运行库清单的哈希。
- v2.1.2 未改变模型、输入尺寸、阈值、窗口、冷却或低占用开关；尚未在 Intel Arc B580 实机复测，也未重跑完整 17 段回放。

v2.1.3 按需加载与空闲释放（2026-12-22，追加）
- v2.1.3_memory.md: 无前台游戏时不加载 YOLO/原生运行库、空闲 30 秒后卸载并回收工作集的实现与验证；本机测试使用临时空闲阈值 3 秒和 UnityWndClass 假游戏窗口。
- v2.1.3_memory_run.txt: 测试日志摘录（无游戏启动、加载、空闲卸载、重新加载）。
- v2.1.3_build_info.json: 最终 v2.1.3 源码、YOLO 源文件、csproj、exe 与构建脚本的 SHA-256。
- v2.1.3_final_hashes.json: v2.1.3 最终 exe、config、模型与运行库清单的哈希。
- 默认 按需加载=1、空闲卸载秒=30；模型、输入、阈值、窗口、冷却、再次武装和低占用开关不变。游戏内 CUDA 工作集仍约 0.9GB，更在意游戏内内存可用 执行设备=dml。未重跑完整 17 段回放，未在 Intel Arc B580 上复测。
