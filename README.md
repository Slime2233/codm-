# CODM 击杀音效助手 · v2.7.1-performance（截图速率滑条 / 自适应抓屏 / DXGI / 后台日志 · 默认 YOLO11s · 轻量玻璃 HUD）

只做「截屏识别红叉 → 播放击杀/爆头音效」的 Windows 桌面工具。不读取游戏内存、不注入游戏进程、不修改游戏文件、不模拟键鼠操作。

![轻量玻璃小状态条](预览/小状态条_v2.6.4_深色.png)

## 下载

前往 [Releases](https://github.com/Slime2233/codm-/releases/latest) 下载最新的 v2.7.1-performance 完整便携包：

- `CODM-KillSound-Assistant-v2.7.1-performance-win-x64-portable.zip`（1,529,572,385 字节，约 1.53 GB）
- 同一 Release 附 `SHA256SUMS.txt`；ZIP 的 SHA-256 为 `8b0b504ab6d2b3a9c945a21cac8acd1b939d15f3b41a939b749a0faedba3af45`
- 解压到新目录后运行 `击杀音效助手.exe`，不要只复制 exe
- 源码仓库不包含 CUDA/DirectML 原生运行库和游戏音效；完整运行请使用 Release 便携包

**v2.7.1-performance 变更：** 识别页「检测开关」中的「低占用优先」开关改为「截图速率」：新增 0~240fps 自定义滑条，以及「不限 / 30 / 60 / 120fps」快捷按钮；0=不额外限制（沿用自适应抓屏），1~240 同时驱动 YOLO 抓屏节拍并限制送入 YOLO 管线的截图帧率。`config.ini` 使用 `[准星YOLO] 截图速率=0~240`；旧键 `低占用模式=1/0` 仍兼容（1→30fps，0→不限），写回时迁移为新键。拖动滑条即时生效，松开/点击按钮后保存；不改变模型、阈值、门控、后端选择或音效逻辑。

**v2.7.0-performance 历史变更（全部 8 项性能优化）：** 抓屏线程由固定 6ms 改为自适应采样：常态 16ms、无前台游戏 33ms，只在红叉/击杀栏/瞄准 HUD/YOLO 候选窗口升到快速间隔，并用 64 位帧指纹跳过未变化帧（线程优先级 AboveNormal）；移除全局 `timeBeginPeriod(1)`，改用进程内高分辨率可等待计时器；抓屏改为 DXGI Desktop Duplication，GDI 回退使用直接 `BitBlt(SourceCopy|CaptureBlt)`；热路径去掉 GDI+ `DrawImage`，一次锁定位图后直接最近邻/面积采样，YOLO ROI 拷贝复用同一把锁；瞄准 HUD 扫描与击杀栏计数/触发/配对移入抓屏线程，界面读取只读状态快照；音效库监视改为 FileSystemWatcher + 8 秒后台兜底，不再每秒在 UI 线程全量遍历；日志改为后台持久队列、8MB 轮转（保留 2 个备份），逐帧诊断日志默认关闭并可在「检测开关 → 调试日志」打开；去掉 UI 回调中的强制压缩 GC 与 `SetProcessWorkingSetSize`，空闲释放只在后台请求非阻塞回收。模型、输入尺寸、阈值、门控、CUDA/DirectML/CPU 选择、音效与 legacy 回退逻辑均保持不变。

**v2.6.4 历史变更：** 小状态条（左上角 HUD）重做为轻量玻璃胶囊：自动宽度、只显示击杀 / 爆头 / 推理耗时、小绿点表示检测状态，背景为真正逐像素透明的半透明玻璃，不再显示槽位调试信息，仍点击穿透。模型、后端和检测逻辑不变。

**v2.6.3 变更：** 根目录原来的 101 个托管 DLL 已通过 Costura.Fody 嵌入 `击杀音效助手.exe`，根目录不再出现 DLL。CUDA/DirectML 原生运行库仍在 `runtime\cuda`、`runtime\dml`；`击杀音效助手.exe.config` 因 .NET Framework 绑定重定向需要保留在根目录。

**v2.6.2 变更：首次启动/无 `config.ini` 时默认加载 YOLO11s（640 输入，0.700；模型 `models\crosshair_yolo11s.onnx`）；已有的 `config.ini` 不会被覆盖，识别页仍可随时切换 YOLOv8n。** 本次只改默认值，不改变模型切换、CUDA/DirectML/CPU 选择、阈值处理、门控或检测逻辑。`按需加载=1` 保持原样：首次启动默认显示 YOLO11s 并按需等待游戏窗口。

## 本版精简内容

v2.6.1 在 v2.6.0 基础上只优化发行体积，v2.6.2 在其基础上仅改默认模型为 YOLO11s，v2.6.3 仅把根目录托管 DLL 嵌入 exe，v2.6.4 仅重做小状态条外观，v2.7.0-performance 做抓屏与线程/日志/GC 性能优化，v2.7.1-performance 将低占用开关改为截图速率滑条；**没有改变模型切换、门控、阈值、后端选择或检测逻辑**：

- Release 精简包删除不参与运行的训练资料、历史模型、历史验收记录、预览图、运行日志。
- 删除当前 YOLOv8n/YOLO11s 模型不使用的 cuDNN advanced 与 NVRTC/NVJitLink 组件。
- 保留 cuDNN 预编译引擎、运行时引擎、heuristic、cuBLAS/cuBLASLt、cuFFT 和 ONNX Runtime；CUDA 自动选择、DirectML/CPU 回退、双模型切换均保留。
- 保留程序源码（`源码`，含新增的 `Capture` / `Runtime` 性能模块）和 `SOURCE.md`，用于构建与许可证对应关系。
- 根目录托管 DLL（含 `Microsoft.ML.OnnxRuntime.dll`、`System.*`、SharpDX 4.2.0 等）已嵌入 `击杀音效助手.exe`；程序运行文件只保留 `击杀音效助手.exe`、`击杀音效助手.exe.config`、`config.ini`、`方案.ini`，其余是模型、运行库、音效库、源码、文档和许可目录。
- 最终解压约 **2,134 MB（约 2.09 GB）**，其中 `runtime\cuda` 约 **2,029 MB（约 1.98 GiB）**；这是当前 CUDA 推理路径所需运行库，不能继续删除而不改变 CUDA 行为。`runtime\dml` 约 35 MB。
- Release 精简包不再包含 `config.example.ini`、独立构建日志/构建信息、运行库清单 JSON、独立验收/升级说明和预览图；源码仓库保留 `config.example.ini`、训练脚本与 v2.1.3 历史资料。

已在 RTX 3060 Ti（CUDA 12.8 / cuDNN 9.10.2 / ONNX Runtime 1.22.1）上验证：

| 模型 | 实际后端 | 输入/阈值 | 推理耗时（空画面，仅验证加载与卷积链路） |
| --- | --- | --- | --- |
| YOLO11s（默认） | CUDAExecutionProvider | 640 / 0.700 | 约 12.0 ms |
| YOLOv8n（识别页切换） | CUDAExecutionProvider | 640 / 0.250+0.250 | 约 9.6 ms |
| FastestDet（配置文件兼容） | CUDAExecutionProvider | 416 / 0.992+0.980 | 约 4.8 ms |

「空画面推理耗时」只说明运行库和卷积链路可用，不是检测召回率；模型精度仍以 v2.6.0 记录的历史训练/验收结果为准，该历史验收资料未随当前精简包保留。

额外测试：临时移走 `runtime\cuda` 后，`执行设备=auto` 仍自动回退到 `DmlExecutionProvider`，YOLOv8n 实际推理约 7.2 ms；DirectML/CPU 回退逻辑也未被破坏。

小状态条 HUD 的透明胶囊截图测试覆盖深色与浅色背景：背景可透出、文字可读、自动宽度约 210px、无槽位调试字符串；窗口使用逐像素透明和点击穿透。

**v2.7.1-performance 本机验证（未改模型/阈值/门控/后端）：**

- 配置解析通过：`截图速率`、旧键 `低占用模式` 兼容映射（1→30fps / 0→不限）、新键优先、0~240 范围限制、`AppendConfig` 只写新键、自适应抓屏节拍 override 测试全部通过。
- 界面验证：截图速率滑条与「不限 / 30 / 60 / 120fps」快捷按钮布局正常；点击 60fps 后按钮高亮、顶栏/参数文本、Toast 和配置均即时更新；滑条自定义位置可保存非预设值（测试 100fps）；测试后已恢复 `截图速率=0`。
- 打包后的 `击杀音效助手.exe --test --test-seconds=4` 启动/退出冒烟测试通过，日志打印 `截图速率=不限（自适应抓屏）`。
- 未重新跑 RTX 3060 Ti 模型推理/完整回放；模型、输入尺寸、阈值、门控、CUDA/DirectML/CPU 选择与 legacy 回退未改。

**v2.7.0-performance 本机验证（未改模型/阈值/门控）：**

- 构建通过，根目录 `*.dll = 0`；SharpDX 4.2.0 由 Costura 嵌入 exe。
- DXGI Desktop Duplication 与 GDI/CaptureBlt 输出对比一致；首帧全黑驱动帧已自动跳过；帧缩放（面积/最近邻）、64 位帧指纹、高精度等待与自适应采样测试全部通过。
- 异步日志落盘、8MB 轮转/备份、调试日志默认关闭时丢弃测试通过；音效库 FileSystemWatcher + 后台兜底回调测试通过。
- 打包后的 `击杀音效助手.exe --test --test-seconds=4` 启动/退出冒烟测试通过。
- 本版未重新跑 RTX 3060 Ti 的模型推理/完整游戏回放；上表为 v2.6.4 的历史推理链路验证，v2.7.0 未修改模型、阈值、门控或后端选择。

## 模型切换

识别页「检测模型」提供两个选项：

| 选项 | 模型文件 | 模型结构 | 输入 | 阈值 |
| --- | --- | --- | ---: | --- |
| YOLO11s（默认） | `models\crosshair_yolo11s.onnx` | `yolo11s` | 640 | 单一 0.700 |
| YOLOv8n | `models\crosshair_yolov8n.onnx` | `yolov8n` | 640 | 普通 0.250 / 爆头 0.250 |

切换会同步 `模型路径`、`模型结构`、`输入尺寸`、`置信度阈值`、`爆头置信度阈值`，写入 `config.ini`，重置检测状态并重载 ONNX 管线；无前台游戏窗口时仍按 `按需加载=1` 等待游戏窗口。`models\legacy\crosshair_fastestdet.onnx` 仅保留配置文件级兼容，不在界面开关中显示。

模型 SHA-256：

- YOLOv8n：`344A8DAAD50F2979FC851505CEFBDE00B309D81C81C6A75C3AD49E54B269B81D`
- YOLO11s：`1DB4D5D2456E4C7D035D7B0A6D56C85F502D6CC6FCEEF86DDA9C1E6E1F02B8AE`

## 运行要求

- Windows 10/11 x64，.NET Framework 4.8。
- NVIDIA 显卡及支持 CUDA 12.8 的驱动：使用随包 `runtime\cuda` 的 CUDA。
- 支持 DirectX 12 的 NVIDIA / AMD / Intel 显卡：使用 `runtime\dml` 的 DirectML。
- 无可用 GPU 时自动回退 CPU。
- 无需安装 Python、CUDA Toolkit 或 cuDNN；**不要只复制 exe**，必须保留同目录的 `击杀音效助手.exe.config`、`models`、`runtime`、`音效库`、`config.ini`。根目录已不再需要托管 `*.dll`。

完整操作说明见 [文档/使用说明.md](文档/使用说明.md)。启动后右上角设问图标可直接打开该说明。

## 目录结构

```text
击杀音效助手.exe           主程序（含 SharpDX 的托管 DLL 已内嵌）
击杀音效助手.exe.config    .NET Framework 绑定重定向（必须保留在根目录）
config.ini / 方案.ini      当前检测/音效配置
models/                    YOLOv8n、YOLO11s 与 legacy FastestDet 模型
runtime/cuda/              CUDA 原生运行库（当前模型不使用的高级/编译组件已删除）
runtime/dml/               DirectML 原生运行库
音效库/                    内置与自定义音效包
文档/使用说明.md           唯一保留的用户文档（界面帮助入口）
源码/                      可构建源码（AGPL 对应源码，含 FodyWeavers.xml）
训练/                      YOLO11s 历史训练/导出/评估脚本与元数据
验收报告.md / 验收记录/    v2.1.3 历史训练与验收证据
预览/                      界面截图（含 v2.6.4 小状态条）
config.example.ini         配置示例（源码仓库保留）
THIRD_PARTY_LICENSES/      第三方许可
LICENSE / NOTICE.md / SOURCE.md
```

根目录不包含 `*.dll`；托管依赖由 exe 内的 Costura 资源按需解析。`runtime` 下的原生 CUDA/DirectML 文件仍是外部文件，不能移动或删除。

`源码` 不参与程序运行，但保留用于构建和 AGPL 对应源码说明；`文档\使用说明.md` 是界面帮助按钮所需文件。

## 构建

在仓库根目录执行：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\源码\build.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File .\源码\build.ps1 -CheckOnly
```

构建需要 .NET SDK 8 或更高版本。工程通过 `FodyWeavers.xml` 中的 Costura 在构建时嵌入托管依赖（含 SharpDX 4.2.0）；`build.ps1` 只更新 exe、`击杀音效助手.exe.config` 和 `runtime\cuda` 的 ONNX Runtime 原生文件，不再向根目录复制托管 DLL，并会清理旧目录中遗留的根目录 DLL。不会生成 cuDNN/cuBLAS/cuFFT 等 NVIDIA 运行库，也不会覆盖 `config.ini`、`models`、`音效库`。源码重建会生成新的 `源码\构建日志.txt` 和 `构建信息.json`。

干净的源码仓库不包含 `runtime\cuda` 与 `runtime\dml` 的完整原生运行库。只构建 exe 可以直接运行；要在本机完整测试 GPU/CPU 路径，请从 Release 便携包复制 `runtime\cuda\` 和 `runtime\dml\` 到仓库根目录。模型、CUDA/DirectML/CPU 选择、阈值与门控逻辑不受构建方式影响。

## 历史资料

`训练/` 保留 YOLO11s 的训练、ONNX 导出和离线评估脚本；`验收报告.md`、`验收记录/`、`预览/` 与 `其他电脑运行要求.txt` 是 v2.1.3 时代的历史记录，不会被放进 v2.7.1-performance 精简包。v2.7.1 默认的 YOLO11s 模型与仓库中的 `models\crosshair_yolo11s.onnx` 相同（SHA-256 `1DB4D5D2456E4C7D035D7B0A6D56C85F502D6CC6FCEEF86DDA9C1E6E1F02B8AE`）。历史说明中旧模型名 `models\crosshair.onnx` 已重命名为 `models\crosshair_yolo11s.onnx`；训练脚本已同步这一路径。

## 许可证与声明

- 程序代码与 YOLOv8n/YOLO11s 模型：GNU AGPL v3.0，详见 [LICENSE](LICENSE)、[NOTICE.md](NOTICE.md)、[SOURCE.md](SOURCE.md)。
- SharpDX 4.2.0（抓屏用的托管 DirectX 封装）：MIT，详见 `THIRD_PARTY_LICENSES\SharpDX-LICENSE.txt`。
- FastestDet 兼容模型：BSD 3-Clause，详见 `THIRD_PARTY_LICENSES\FastestDet-LICENSE.txt`。
- Fody / Costura.Fody（托管 DLL 嵌入工具）：MIT，详见 `THIRD_PARTY_LICENSES\Fody-LICENSE.txt`、`THIRD_PARTY_LICENSES\Costura.Fody-LICENSE.txt`。
- 内置游戏音效与游戏名称/商标不属于 AGPL 授权，版权归各自权利人；分发或商用前请自行确认授权。
- 本项目与动视、腾讯、EA 等游戏公司无关联、无赞助或背书。
