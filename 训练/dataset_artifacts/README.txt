本目录是从 E:\DSHgkq\redx-yolo 工作区复制来的关键标注元数据，供复核训练数据使用。

- positive_intervals.json: 每段视频的红叉可见正样本区间与类别（0=普通，1=爆头），为 v2 数据（含粉色/紫色瞄准镜素材的击杀窗口）。
- labels_manifest.csv: 最终 v2 数据集的帧级清单（split/clip/frame/kind/class/固定框宽高）；图像文件未包含在这里，位于 E:\DSHgkq\redx-yolo\dataset_v2\images。
- data.yaml: 数据集路径/类别；若移动图像目录需同步修改 path。
- split_clips.json: 按整段视频切分的 train/val/test 片段。

粉色/紫色瞄准镜素材 c59-c72 的击杀窗口按旧版触发候选与素材文件名标为普通击杀正样本；其非击杀帧仍作为困难负样本。c04 击杀播报未标正样本，只取远离旧触发帧的负样本。详见训练 README 与验收报告。
