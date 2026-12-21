# CODM 击杀音效助手

一个只做“**看画面 → 识别击杀 → 播放音效**”的 Windows 桌面小工具，适用于在安卓高清模拟器中运行的《使命召唤手游》多人模式画面。

它通过截屏识别准星处的击杀红叉（YOLO，默认）或旧版颜色 / 形状算法（legacy 回退），判定为普通击杀或爆头后，播放你指定的本地音效。

> **不读取游戏内存、不注入游戏进程、不修改游戏文件、不模拟任何键鼠操作。**
> 本项目仅用于学习交流、视觉识别实践和桌面小工具开发，不提供自瞄、透视或其他作弊功能。

![界面预览](预览/界面预览.png)

## 下载使用

请前往 [Releases](https://github.com/19963308844/codm-/releases/latest) 下载最新便携版：

- 文件名：`CODM-KillSound-Assistant-v2.0.0-win-x64-portable.zip`（约 1.7 GB）
- 校验值同时发布在 Release 的 `SHA256SUMS.txt` 附件中
- 解压后运行 `击杀音效助手.exe`，不要只复制 exe

### 运行要求

| 项目 | 要求 |
| --- | --- |
| 系统 | Windows 10 / 11 x64 |
| 运行时 | .NET Framework 4.8 |
| GPU（可选） | NVIDIA 显卡 + 支持 CUDA 12.8 的驱动；没有时自动回退 CPU，延迟会升高 |
| 其他 | 便携包已自带 CUDA 12.8 / cuDNN 9.10.2 / VC++ x64 运行库，无需安装 Python 或 CUDA Toolkit |

使用前请先启动游戏并保持游戏窗口在前台。详细步骤、常见问题和验收证据见 [使用说明.md](使用说明.md)、[其他电脑运行要求.txt](其他电脑运行要求.txt) 与 [验收报告.md](验收报告.md)。

## 功能特性

- **两种识别结果**：`crosshair_normal`（普通击杀红叉）和 `crosshair_headshot`（爆头红叉）
- **YOLO 主识别路径**：ONNX Runtime GPU，有界输入队列、独立推理线程、连续帧门控、冷却与再武装
- **legacy 自动回退**：模型缺失、ONNX 会话初始化失败或连续推理异常时，自动回退到旧版红叉算法
- **声音方案**：保存多组音效 / 音量方案，左侧列表单击切换
- **音效库**：内置游戏包与自定义包统一展示；自定义音频放进 `音效库\` 即可热加载
- **低延迟播放**：WASAPI 常驻输出、预载音效、静音裁剪；非 WAV 格式走 MediaPlayer
- **界面与交互**：M HUB 风格浅色界面、托盘运行、开机自启动、检测框叠加、60fps 打开动画
- **GPU / CPU 自动选择**：`执行设备=auto` 时先尝试 CUDA，失败写日志并回退 CPU，不崩溃

更完整的界面、配置和算法说明见 [使用说明.md](使用说明.md)。

## 仓库与 Release 的区别

| 内容 | 源码仓库 | Release 便携包 |
| --- | --- | --- |
| 桌面程序源码、训练脚本、模型 | ✅ | 编译后的 exe + 模型 |
| CUDA / cuDNN / VC++ 运行库（约 2.1 GB） | ❌ | ✅ |
| 内置游戏音效包（16 包 / 78 个 WAV） | ❌ | ✅ |
| 验收记录、使用说明、第三方许可证 | ✅ | ✅ |

> **关于内置音效**：Release 便携包内置的游戏音效来自多款商业游戏，仅作为现有便携发行版的组成部分保留，**不属于本项目 AGPL-3.0 许可证的授权范围**，相关版权归各游戏权利方所有。源码仓库不包含这些音频；如果你需要重新分发或商用，请自行确认素材授权，或换成你有权使用的音效（例如自己录制 / 购买的音效）。详见 [NOTICE.md](NOTICE.md)。

## 从源码构建

需要 **.NET SDK 8.0 或更高版本**。运行时需要 Windows x64 + .NET Framework 4.8。

```powershell
git clone https://github.com/19963308844/codm-.git
cd codm-
.\源码\build.ps1
```

`build.ps1` 会执行 `dotnet build`（`net462` / `x64`），并把编译出的 exe 与 ONNX Runtime 依赖复制到仓库根目录；不会覆盖 `config.ini`、`方案.ini` 和 `models\`。

仅检查编译输入：

```powershell
.\源码\build.ps1 -CheckOnly
```

说明：

- 构建所需 NuGet 包为 `Microsoft.ML.OnnxRuntime.Gpu 1.22.1`，首次构建需要联网还原。
- 干净源码副本不包含 CUDA / cuDNN / VC++ 运行库。仅做功能调试时可直接运行（ONNX Runtime 会自动回退 CPU）；需要 GPU 时，可从 Release 便携包复制同名运行库，或自行安装匹配的 CUDA 12.8 / cuDNN 9.10.2 运行库。文件清单和来源见 [验收记录/cuda_runtime_manifest.json](验收记录/cuda_runtime_manifest.json) 与 [THIRD_PARTY_LICENSES](THIRD_PARTY_LICENSES/)。
- 若程序正在运行，请先从托盘退出，否则 `build.ps1` 无法覆盖 exe。
- 第一次运行前可复制 [config.example.ini](config.example.ini) 为 `config.ini`；不提供该文件时程序会使用内置默认值并自动生成。
- 源码仓库没有内置音效库。把音频放在 `音效库\<包名>\01_普通击杀\` 和 `音效库\<包名>\02_爆头击杀\` 下即可使用，支持 WAV / MP3 / M4A / WMA / AAC / FLAC / OGG。也可直接从 Release 便携包取得内置音效库。

## 识别模型与训练

`models/crosshair.onnx` 是随项目发布的 YOLO11s 两类别模型：

- 输入：`[1, 3, 640, 640]`
- 输出：`[1, 6, 8400]`（类别 0 = 普通击杀，类别 1 = 爆头）
- 训练、导出、离线评估脚本与数据要求：[训练/README.md](训练/README.md)
- 训练 / 回放 / 稳定性验收结果：[验收报告.md](验收报告.md)、[验收记录/](验收记录/)

训练数据（76 段 1920×1080@60fps 实机素材）因体积和版权原因**未随仓库发布**，仓库只保留数据切分、标注清单等元数据。模型目前主要在两张地图上验证，第三张地图的覆盖仍是已知缺口。

模型使用 [Ultralytics](https://github.com/ultralytics/ultralytics) YOLO11 训练。根据 Ultralytics 的许可要求，本项目整体（包括模型权重和训练脚本）以 **AGPL-3.0** 发布；如要在闭源 / 商业产品中使用而不履行 AGPL-3.0 义务，需要另行取得 Ultralytics 的商业许可。

## 工作流程

```text
抓屏线程（4/6/8/10 ms 或配置节拍）
  └─ 裁出准星中心 ROI（2560×1440 参考坐标，支持偏移）
       └─ 有界队列（容量可配，满时丢最旧帧）
            └─ 独立 YOLO 推理线程（ONNX Runtime，CUDA / CPU）
                 └─ 连续窗口门控 + 冷却 + 再武装
                      └─ 触发事件 → 选择音效 → WASAPI 预载播放 → UI 计数 / 日志
```

- 抓屏线程不等待推理；队列满时丢最旧帧，不阻塞截屏节拍。
- 识别逻辑在 `源码/Yolo/`：`CrosshairDetector`、`CrosshairTriggerGate`、`YoloFrameQueue`、`YoloMarkerPipeline` 等。
- 模型不可用时自动回退 legacy，旧算法参数与触发链路仍保留。
- 所有参数（ROI、阈值、窗口、冷却、队列、设备等）在 `config.ini` 的 `[准星YOLO]` 中。

## 目录结构

```text
.
├─ 源码/                     C# 桌面程序（net462 / x64）
│  ├─ 击杀音效助手.cs         主界面、抓屏、音频、legacy 识别
│  └─ Yolo/                  YOLO 配置、检测、门控、队列、管线
├─ 训练/                     YOLO 训练、ONNX 导出、离线评估脚本与元数据
├─ models/crosshair.onnx     随项目发布的 YOLO11s 两类别模型（约 36 MB）
├─ 音效库/                   自定义音效放置说明（仓库不内置游戏音效）
├─ 预览/                     界面与动画预览图
├─ 验收报告.md               训练 / 回放 / 稳定性验收汇总
├─ 验收记录/                 原始日志、CSV、JSON 与截图
├─ 使用说明.md               完整使用与配置文档
├─ 其他电脑运行要求.txt      便携包环境检查清单
├─ THIRD_PARTY_LICENSES/     CUDA / cuDNN / VC++ / zlib 等第三方许可
├─ config.example.ini        配置示例
├─ NOTICE.md                 第三方组件与素材版权声明
├─ SOURCE.md                 二进制发行版对应源码说明
└─ LICENSE                   GNU AGPL v3.0
```

## 验证概览

- v2 模型离线验证：验证集 mAP50-95 = 0.995（普通 0.990 / 爆头 1.000）
- 整机回放（测试集）：30 / 30 次触发，0 次额外触发
- 整机回放（验证集）：22 / 23 次触发，1 次语义争议的提前触发（详见验收报告）
- 最终界面版本：17 段测试素材 30 次触发，0 次额外触发（CUDA）
- 10 分钟稳定性回放：601.3 秒通过

以上均为作者本机环境结果；不同显卡 / 驱动、无 NVIDIA 显卡、独占全屏和不同游戏分辨率仍可能带来差异。详见 [验收报告.md](验收报告.md)。

## 许可证与声明

- 本项目代码、训练脚本与模型权重：**[GNU AGPL v3.0](LICENSE)**。
- 第三方依赖及其许可证：[NOTICE.md](NOTICE.md)、[THIRD_PARTY_LICENSES/](THIRD_PARTY_LICENSES/)。
- Release 便携包中的游戏音效、游戏名称与商标**不在 AGPL 授权范围内**，版权归各自权利人所有；详见 [NOTICE.md](NOTICE.md)。
- 本项目与动视、腾讯、EA、育碧、暴雪、Embark 等游戏公司没有任何关联，也未获得其背书。
- 本项目按“现状”提供，不附带任何明示或暗示担保。使用前请自行确认所在游戏平台的规则以及当地法律法规；因使用本工具产生的任何账号、版权或其它风险由使用者自行承担。

欢迎提交 Issue 和 Pull Request。提交代码即表示你同意以 AGPL-3.0 许可贡献。
