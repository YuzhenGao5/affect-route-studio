# 从 VA 路线生成场景音景

默认启动器现使用 **实录引导扩散**。海岸、林地、街道和车站的新版试听采用两条反向路线，以及与旧 EzAudio 微调版的受控对照。[听新版](../../Builds/Example/Grounded/index.html) · [声源、频谱与模型说明](SCENE-EDIT.zh-CN.md)

[试听四个场景](../../Builds/Example/EzAudio/index.html) · [Unity 桌面版](../../Builds/AffectRoute-Desktop/AffectRoute.exe) · [PC VR 版](../../Builds/AffectRoute-PCVR/AffectRoute.exe)

## 开始体验

从 PowerShell 运行 `.\Open-EigenScapeStudio.ps1` 可一次启动本机模型服务和桌面播放器。默认打开海岸的 20 秒路线，用 `-Scene forest`、`-Scene street` 或 `-Scene station` 可直接进入其他场景，`-VR` 启动 PC VR 版。[启动脚本](Open-EigenScapeStudio.ps1)

1. 在这台电脑上，从本目录运行 `Start-EzAudio.ps1`。模型服务使用 `D:/AffectToolkitData/ez-route` 中的 Python、上游源码和约 6.87 GB 预训练权重。预训练资源保存在 D 盘，发布包中包含微调适配器。服务就绪时，`http://127.0.0.1:8766/v1/status` 返回 `"ready":true`。
2. 打开桌面播放器，或用 Unity 6000.2.9f1 打开工程。选择 **EzAudio 预训练** 或 **EigenScape 微调**，再选场景。海岸和林地带场景动画，街道与车站使用天空预览。
3. 选 VA 起点、终点和时长。可加入途经点，再用同一种子生成。播放和导出的两条轨道使用同一时钟，导出目录内有 `soundscape.wav`、`haptic.wav` 和 `route.json`。

命令行可直接指定场景、生成器、起终点、时长、种子和导出目录。例如在 Unity 项目目录运行：

```powershell
.\Builds\AffectRoute-Desktop\AffectRoute.exe -route-model eigenscape -route-theme forest -route-start "-0.35,0.72" -route-end "0.42,-0.65" -route-seconds 11 -route-seed 271828 -route-raw-audio -route-render-once -route-export-dir D:/AffectToolkitData/ez-route/my-render
```

## 数据如何进入体验

| 数据或输入 | 模块读取的内容 | 产生的结果 |
|---|---|---|
| 用户的 A、B，可选途经点 | Unity 计算平滑 VA(t)，各窗口用同一条时间线取样 | 该时刻想要创作的效价与唤醒度 |
| NESSTI 环境声 | 用原声音的听者自评平均 VA 找到最近参考，取 25 点相对 RMS 包络 | 5 秒内声音何时增强或减弱 |
| 场景选择 | 固定英语提示经 FLAN-T5 编码，原声的能量包络经 Energy ControlNet 编码 | EzAudio-L 在两组条件下生成潜变量，再由 VAE 解码为单声道 24 kHz 波形 |
| EigenScape Lite | 读取 Beach、Woodland、Busy Street、Train Station 实地录音的全向 W 通道，以场景提示和录音自身的包络作为条件 | 对 EzAudio-L 输出块注意力的 Q、V 投影训练共享的 rank-4 LoRA |
| 生成波形 | Unity 从 16 kHz 声音估计时间包络，为沿路线选择的触觉模式调幅，将多个窗口分别混合为两条轨道 | 连续音景与 2,048 Hz 单声道触觉波形 |

NESSTI 的 felt-VA 来自听者对参考原声的自评。EigenScape 提供真实场景和录音，支持学习声学特征。新音景的 felt-VA 以及音触组合能否帮助参与者达到终点，需要另外收集听者评分。[NESSTI 论文](https://doi.org/10.1371/journal.pone.0073382) · [EigenScape v3，Marc Ciufo Green 与 Damian Murphy，CC BY 4.0](https://doi.org/10.5281/zenodo.2628463) · [EzAudio](https://github.com/haidog-yaqub/EzAudio) · [Energy ControlNet](https://audio-controlnet.github.io/)

## 本次训练结果

从四类场景各取 8 个地点，每段使用录音开头 30 秒。按地点分配 20 个训练、4 个验证、8 个测试地点，得到 120 / 24 / 48 个互不重叠的 5 秒窗。训练音频共 10 分钟，验证与测试另有 6 分钟。切分单位为录音地点，同一城市可以有多个地点。[录音来源与 SHA-256](eigenscape-subset.json)

在本机 RTX 5070 Ti Laptop 上，AdamW 以学习率 0.00035、批量 1 执行 120 次更新，共训练 393,216 个参数。按验证集从第 40、80、120 步选择权重，第 120 步胜出。固定噪声与时间步的扩散速度预测 MSE，在验证集从 0.935413 降至 0.921743，在独立测试集从 0.851973 降至 0.842445。训练程序耗时 69.9 秒，包含模型准备、编码和评估。PyTorch 记录的峰值 GPU 张量分配为 2.19 GiB。[实测训练报告](training-report.json) · [适配器](checkpoints/eigenscape-lora.pt)

| 独立录音地点测试 | 预训练 MSE | 微调 MSE |
|---|---:|---:|
| 海岸 | 0.896803 | 0.883933 |
| 林地 | 0.746675 | 0.741535 |
| 城市街道 | 0.934234 | 0.926729 |
| 火车站 | 0.830181 | 0.817586 |

声音起伏的跟随程度取决于具体参考。对照中的 8 个单窗，去除直流偏置后每 200 毫秒计算一次 RMS，与目标包络取 dB 尺度的 Pearson 相关。林地的 firealarm 包络从 0.799 升至 0.915，musicbox 包络从 0.673 降至 0.495。海岸两条参考的微调后相关性分别为 0.979 和 0.969。可在试听页切换参考并核对原始音频。[每个窗口的原始分数](../../Builds/Example/EzAudio/comparison.json)

## 如何比较两个模型

- **连续路线**包含 11 秒的三个 5 秒窗口，从第 0、3、6 秒进入。下降路线从 (−0.35, +0.72) 走到 (+0.42, −0.65)，上升路线将端点互换。四个场景共享参考选择和逐窗种子。播放器关闭可选降噪，微调前后通过同一管线导出。触觉根据各自实际生成的音景重新配对。[逐窗参数与两轨校验](../../Builds/Example/EzAudio/routes/comparison.json)
- **单段对照**在四种场景中分别使用原声 firealarm 和 musicbox 的能量包络。种子为 271828，两组权重共享提示、步数、解码器和曲线。原始导出为 24 kHz，每段 5 秒。每个文件夹的 `before.wav`、`after.wav` 保留单独原声，`AB.wav` 为响度匹配的顺序试听文件。[逐段对照与包络指标](../../Builds/Example/EzAudio/comparison.json)
- VAE 的原始波形在部分片段含直流偏置。两版试听在 24 kHz 上使用同一组 20 Hz 二阶 Butterworth 高通前后向滤波，Unity 服务同样在重采样、声音分析和触觉调幅之前执行这一步。单段包络相关性在滤波后计算，独立的 24 kHz WAV 保存解码原声。每组对照通过固定增益匹配综合响度，目标为 −22 LUFS，并为采样峰值预留至少 1 dB 余量。两版间留 0.7 秒，从 11.7 秒或 5.7 秒开始可以听到微调版。试听顺序公开，适合制作比较演示。若用这些音频开展盲听，请从独立原声制作响度匹配、随机呈现的刺激。

## 复现

生成器依赖官方 EzAudio 源码版本 `86f18268117dde73bb274401c610e639e4a8fae1`、EzAudio-L s3 主干、s3-l-energy 权重、1m VAE 和 google/flan-t5-large 文本编码器。权重下载脚本检查 SHA-256。单窗通过 35 步 DDIM 采样。服务仅监听回环地址，同时只执行一个 GPU 渲染任务，相同请求可重用最近一次的波形。[官方预训练权重](https://huggingface.co/OpenSound/EzAudio) · [能量条件与采样](engine.py) · [数据校验与采样率](runtime.py)

以下脚本在本目录执行。在新的 64 位 Windows 工作站上先安装 Git、64 位 Python 3.12，以及支持 PyTorch CUDA 12.8 的 NVIDIA 驱动，再运行 `Install-EzAudio.ps1`。安装器下载并校验模型和分词器。安装完成后，在已放入 Windows 播放器的项目中运行 `Open-SoloStudio.cmd`。如果通过 Git 只取得 Unity 工程源码，可在 Unity 中打开 `Assets/Scenes/AffectRouteStudio.unity`，通过 `Start-EzAudio.ps1` 启动模型服务，再进入 Play 模式。[环境安装脚本](Install-EzAudio.ps1) · [启动服务](Start-EzAudio.ps1)

安装器和两个启动器使用相同的数据目录规则。有本地 D 盘时默认使用 `D:\AffectToolkitData\ez-route`，其余 Windows 电脑默认使用 `%LOCALAPPDATA%\AffectToolkitData\ez-route`。要改位置，可向安装器和启动器分别传入 `-DataDirectory "E:\Audio Models"`，也可在同一 PowerShell 窗口先设置 `$env:AFFECTROUTE_EZAUDIO_HOME = 'E:\Audio Models'`。从 Git 克隆的单声源模式运行时会读取随仓库提供的适配器、分类器、VA 参考表和调制参数。原始 ESC-50 样本仅在重新训练时下载。[单声源模型](SOLO.zh-CN.md)

```powershell
$ezRoot = 'D:/AffectToolkitData/ez-route'
$py = Join-Path $ezRoot 'venv/Scripts/python.exe'
$ffmpegExe = 'D:/AffectToolkitData/theme-preview-tools/imageio_ffmpeg/binaries/ffmpeg-win-x86_64-v9.0.2.exe'
& $py prepare_eigenscape.py --root $ezRoot --seconds 30 --ffmpeg $ffmpegExe
& $py audition.py pretrained --root $ezRoot
& $py train_eigenscape.py --root $ezRoot
& $py audition.py eigenscape --root $ezRoot
& $py compare.py --root $ezRoot --ffmpeg $ffmpegExe
```

生成 Unity 试听路线时，先从另一个 PowerShell 终端启动模型服务，再在本目录运行以下两条命令：

```powershell
& $py render_routes.py
& $py publish_routes.py --ffmpeg $ffmpegExe
```
