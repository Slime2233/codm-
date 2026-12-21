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
