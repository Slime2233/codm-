# CODM 击杀音效助手

一个只做“**看画面 → 识别击杀 → 播放音效**”的 Windows 桌面小工具，适用于在安卓高清模拟器中运行的《使命召唤手游》多人模式画面。

它通过截屏识别准星处的击杀红叉（YOLO，默认）或旧版颜色 / 形状算法（legacy 回退），判定为普通击杀或爆头后，播放你指定的本地音效。

> **不读取游戏内存、不注入游戏进程、不修改游戏文件、不模拟任何键鼠操作。**
> 本项目仅用于学习交流、视觉识别实践和桌面小工具开发，不提供自瞄、透视或其他作弊功能。

![界面预览](预览/界面预览.png)

## 下载使用

请前往 [Releases](https://github.com/19963308844/codm-/releases/latest) 下载最新便携版：

- 文件名：`CODM-KillSound-Assistant-v2.1.3-win-x64-portable.zip`（大小以 Release 为准）
- 校验值同时发布在 Release 的 `SHA256SUMS.txt` 附件中
- 解压后运行 `击杀音效助手.exe`，不要只复制 exe
- v2.1.3 沿用 v2.1 的原生运行库目录结构：请解压到**新文件夹**，不要覆盖 v2.0.0。旧版根目录中的 `onnxruntime*.dll` 会优先于 `runtime` 子目录加载。已使用 v2.1.0～v2.1.2 的用户可改用 `CODM-KillSound-Assistant-v2.1.3-update-only.zip`，覆盖 exe 和文档即可，不需要替换 `runtime\`、`models\`、`音效库\` 或 `config.ini`。

### 运行要求

| 项目 | 要求 |
| --- | --- |
| 系统 | Windows 10 / 11 x64 |
| 运行时 | .NET Framework 4.8 |
| GPU（可选） | NVIDIA + 支持 CUDA 12.8 的驱动时使用 CUDA；支持 DirectX 12 的 NVIDIA / AMD / Intel 显卡可使用 DirectML；都不满足时回退 CPU，延迟会升高 |
| 通用 GPU 运行库 | 便携包已自带 CUDA 12.8 / cuDNN 9.10.2 / VC++ x64（NVIDIA CUDA 路径）和 DirectML 1.15.4（DirectX 12 通用路径）；无需安装 Python、CUDA Toolkit 或 DirectML |
| 其他 | 没有显卡或旧显卡不支持 DirectX 12 时仍可用 CPU |

使用前请先启动游戏并保持游戏窗口在前台。详细步骤、常见问题和验收证据见 [使用说明.md](使用说明.md)、[其他电脑运行要求.txt](其他电脑运行要求.txt) 与 [验收报告.md](验收报告.md)。

## 功能特性

- **两种识别结果**：`crosshair_normal`（普通击杀红叉）和 `crosshair_headshot`（爆头红叉）
- **YOLO 主识别路径**：ONNX Runtime GPU，有界输入队列、独立推理线程、连续帧门控、冷却与再武装
- **legacy 自动回退**：模型缺失、ONNX 会话初始化失败或连续推理异常时，自动回退到旧版红叉算法
- **声音方案**：保存多组音效 / 音量方案，左侧列表单击切换
- **音效库**：内置游戏包与自定义包统一展示；自定义音频放进 `音效库\` 即可热加载
- **低延迟播放**：WASAPI 常驻输出、预载音效、静音裁剪；非 WAV 格式走 MediaPlayer
- **界面与交互**：M HUB 风格浅色界面、托盘运行、开机自启动、检测框叠加、60fps 打开动画
- **通用 GPU 后端**：`执行设备=auto` 时优先 CUDA（NVIDIA），否则尝试 DirectML（DirectX 12），最后回退 CPU；CUDA、DirectML、CPU 实际生效后显示在顶栏与日志中
- **GPU 占用开关**：识别页「低占用优先」开启时 YOLO 最高 30fps，降低显卡占用；关闭时不限推理帧率，低延迟优先。切换即时生效，不改变模型和阈值
- **内存占用优化（v2.1.2）**：YOLO 输出张量直接从原生输出读取，不再每次推理把约 201.6 KB 复制到托管大对象堆；输入包装数组复用。NVIDIA CUDA 默认限制 cuDNN 卷积工作区并让显存按需扩容（`CUDA内存优化=1`，可设 0 恢复 ORT 默认策略）；DirectML 关闭其不支持的 memory pattern。模型、输入尺寸、阈值和触发门控不变，不降低检测质量
- **按需加载与空闲释放（v2.1.3）**：默认 `按需加载=1`、`空闲卸载秒=30`。没有前台游戏窗口时不加载 YOLO 会话与 CUDA/DirectML/CPU 原生运行库，游戏窗口激活后自动加载；游戏窗口离开前台超过 30 秒后停掉 YOLO 管线、释放会话并回收工作集，再次激活时自动重新加载。模型、输入尺寸、阈值、窗口/命中数、冷却和再次武装均未改。代价是首次激活/空闲释放后约 1~2 秒的重新加载时间（期间红叉通道暂停）；设 `按需加载=0` 可恢复启动即加载并常驻。该功能主要降低空闲/待机工作集；游戏内 CUDA/cuDNN 运行库仍有约 0.9 GB 工作集，若需游戏内更低可改用 `执行设备=dml`

更完整的界面、配置和算法说明见 [使用说明.md](使用说明.md)。

## 仓库与 Release 的区别

| 内容 | 源码仓库 | Release 便携包 |
| --- | --- | --- |
| 桌面程序源码、训练脚本、模型 | ✅ | 编译后的 exe + 模型 |
| CUDA / cuDNN / DirectML / ONNX Runtime / VC++ 运行库（解压约 2.5 GB） | ❌ | ✅ |
| 内置游戏音效包（16 包 / 79 个 WAV） | ❌ | ✅ |
| 验收记录、使用说明、第三方许可证 | ✅ | ✅ |

> **关于内置音效**：Release 便携包内置的游戏音效来自多款商业游戏，仅作为现有便携发行版的组成部分保留，**不属于本项目 AGPL-3.0 许可证的授权范围**，相关版权归各游戏权利方所有。源码仓库不包含这些音频；如果你需要重新分发或商用，请自行确认素材授权，或换成你有权使用的音效（例如自己录制 / 购买的音效）。详见 [NOTICE.md](NOTICE.md)。

## 从源码构建

需要 **.NET SDK 8.0 或更高版本**。运行时需要 Windows x64 + .NET Framework 4.8。

```powershell
git clone https://github.com/19963308844/codm-.git
cd codm-
.\源码\build.ps1
```

`build.ps1` 会执行 `dotnet build`（`net462` / `x64`），把托管文件复制到仓库根目录，并把构建包生成的 CUDA ONNX Runtime 原生文件放入 `runtime\cuda\`；不会覆盖 `config.ini`、`方案.ini` 和 `models\`。根目录不再放原生 `onnxruntime*.dll`，否则会优先于 `runtime` 子目录加载。

仅检查编译输入：

```powershell
.\源码\build.ps1 -CheckOnly
```

说明：

- 构建所需 NuGet 包为 `Microsoft.ML.OnnxRuntime.Gpu 1.22.1`（托管封装与 CUDA 原生库），首次构建需要联网还原。
- 干净源码副本不包含 NVIDIA 的 CUDA/cuDNN 分发文件，也不包含 `runtime\dml`。`build.ps1` 会更新 `runtime\cuda` 中原生 ONNX Runtime 文件，但不会生成 CUDA/cuDNN 运行库或 DirectML 运行库；测试 GPU 时，请从 Release 便携包复制 `runtime\cuda\` 与 `runtime\dml\`，或自行补齐匹配的 CUDA 12.8 / cuDNN 9.10.2 文件和 DirectML 1.15.4。文件清单和来源见 [验收记录/cuda_runtime_manifest.json](验收记录/cuda_runtime_manifest.json) 与 [THIRD_PARTY_LICENSES](THIRD_PARTY_LICENSES/)。
- 只有至少一个 `runtime\*\onnxruntime.dll` 存在时才能用 YOLO 的 CPU 路径；一个原生目录都没有时 YOLO 初始化失败并回退 legacy。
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
       └─ 低占用优先时最多每 33ms 喂一帧（最高 30fps）
            └─ 有界队列（容量可配，满时丢最旧帧）
            └─ 独立 YOLO 推理线程（ONNX Runtime，CUDA / DirectML / CPU）
                 └─ 连续窗口门控 + 冷却 + 再武装
                      └─ 触发事件 → 选择音效 → WASAPI 预载播放 → UI 计数 / 日志
```

- 抓屏线程不等待推理；队列满时丢最旧帧，不阻塞截屏节拍。
- 识别逻辑在 `源码/Yolo/`：`CrosshairDetector`、`CrosshairTriggerGate`、`YoloFrameQueue`、`YoloMarkerPipeline` 等。
- 模型不可用时自动回退 legacy，旧算法参数与触发链路仍保留。
- 所有参数（ROI、阈值、窗口、冷却、队列、设备、低占用模式等）在 `config.ini` 的 `[准星YOLO]` 中。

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
├─ runtime/                  （构建/Release 生成，不提交）原生运行库：cuda/ 与 dml/
├─ 使用说明.md               完整使用与配置文档
├─ 其他电脑运行要求.txt      便携包环境检查清单
├─ THIRD_PARTY_LICENSES/     CUDA / cuDNN / DirectML / VC++ / zlib 等第三方许可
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
- v2.1.0 通用 GPU 版：在 RTX 3060 Ti 上分别验证了 CUDA、DirectML、CPU 三条路径能正确选择，4 张 test 帧的类别和置信度一致；显式禁用 CUDA（`CUDA_VISIBLE_DEVICES=-1`）时自动回退 CPU。
- v2.1.1 低占用模式：RTX 3060 Ti / DirectML 下，低延迟优先（不限帧率）5 秒推理 409 次（约 82fps），开启低占用优先后 5 秒 140 次（约 28fps），推理队列从 2/2 常满变为 0/2。界面开关可即时切换并写入 `低占用模式=0/1`。Intel Arc B580 等非 NVIDIA 实体机上的低占用效果仍待朋友反馈。
- v2.1.2 内存优化：本机 RTX 3060 Ti 分别强制 CUDA 与 DirectML 冒烟测试，均加载成功并完成约 139 次推理/5 秒（低占用 30fps 档）；DirectML 工作集约 344 MB、托管堆 8 MB，CUDA 路径工作集约 960 MB（大头为 CUDA/cuDNN 运行库模块）。模型、输入尺寸、阈值、门控未变；没有重跑完整 17 段回放，内存降幅与真实触发表现仍待朋友在 Intel Arc B580 上反馈。
- v2.1.3 按需加载/空闲释放：本机 RTX 3060 Ti 无前台游戏窗口启动时工作集约 43 MB、未加载模型；UnityWndClass 前台测试窗口触发后 CUDA 模型加载并正常推理；窗口关闭且空闲超过测试设置的 3 秒后自动卸载并回收，工作集约 7 MB；再次激活窗口后可重新加载并继续推理。默认空闲阈值为 30 秒。未重跑完整 17 段回放。

以上均为作者本机环境结果；不同显卡 / 驱动、无 NVIDIA 显卡、独占全屏和不同游戏分辨率仍可能带来差异。详见 [验收报告.md](验收报告.md)。

## 许可证与声明

- 本项目代码、训练脚本与模型权重：**[GNU AGPL v3.0](LICENSE)**。
- 第三方依赖及其许可证：[NOTICE.md](NOTICE.md)、[THIRD_PARTY_LICENSES/](THIRD_PARTY_LICENSES/)。
- Release 便携包中的游戏音效、游戏名称与商标**不在 AGPL 授权范围内**，版权归各自权利人所有；详见 [NOTICE.md](NOTICE.md)。
- 本项目与动视、腾讯、EA、育碧、暴雪、Embark 等游戏公司没有任何关联，也未获得其背书。
- 本项目按“现状”提供，不附带任何明示或暗示担保。使用前请自行确认所在游戏平台的规则以及当地法律法规；因使用本工具产生的任何账号、版权或其它风险由使用者自行承担。
- DirectML 运行时与 DirectML.dll 的版权及许可文本归 Microsoft 所有，见 `THIRD_PARTY_LICENSES/`。

欢迎提交 Issue 和 Pull Request。提交代码即表示你同意以 AGPL-3.0 许可贡献。
