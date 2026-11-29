# Affect Route Studio

研究人员在二维效价–唤醒度（VA）图上选择起点、可选途经点和终点。工作室根据这条路线生成连续的音景与震动，显示震动的全程波形和播放位置附近的局部波形，并用同一个播放时钟驱动声音、视觉场景与外部震动接口。每次导出包含 `soundscape.wav`、`haptic.wav` 和记录输入、种子与模型的 `route.json`。

[查看 60 秒路线播放到第 33 秒时的 Unity 实测画面](Builds/Example/studio.png)

## 在 Windows 上第一次打开

1. 克隆或解压**完整仓库**。双击根目录的 [Open-Studio.cmd](Open-Studio.cmd)，用默认的**本地纹理模型**打开桌面工作室。预构建版可直接离线生成和播放，普通 Windows 电脑无需安装 Unity、Python 或单独的推理服务。
2. 在 VA 图上设置起点和终点，选好主题后点击生成。波形准备好后点击播放。通过相同种子比较两条路线，或更换种子尝试另一种声音。若想先确认电脑能播放音频，可以直接在浏览器打开[四个主题的离线试听](Builds/Example/Solo/index.html)。
3. 有波形但听不到声音时，确认 Windows 的默认输出设备、耳机和“音量合成器”里的应用音量。运行 [Test-Playback.cmd](Test-Playback.cmd) 检查桌面播放器，并单独打开它导出的 `soundscape.wav`。在 Unity Editor 中运行时也要检查 **Game** 视图工具栏的静音按钮。`haptic.wav` 是给震动设备的控制波形。

桌面播放器位于 [Builds/AffectRoute-Desktop/AffectRoute.exe](Builds/AffectRoute-Desktop/AffectRoute.exe)。要使用头显，先在厂商软件中启用 OpenXR 运行时，再运行 [Builds/AffectRoute-PCVR/AffectRoute.exe](Builds/AffectRoute-PCVR/AffectRoute.exe)。移动播放器时复制对应的整个目录。

## 六种声音模式

| 模式 | 输入与生成方式 |
|---|---|
| 本地纹理模型 | 用随包模型和纹理参数在本地渲染，适合离线编辑与快速试听。 |
| EzAudio 预训练 | 场景文字和 VA 参考声的能量包络共同控制公开的音频扩散模型。 |
| EigenScape 微调 | 使用在实际场景录音上训练的 LoRA，按主题和参考包络生成音频。 |
| 实录引导扩散 | 从主题录音出发，随路线改变事件层、相对能量和频谱。 |
| 单声源情绪生成 | 每条路线确定一个声源类别，从噪声生成完整音轨。种子控制声源选择与具体演绎。 |
| 实录情绪混音 | 用唤醒度控制实录底声包络，用效价匹配同场景前景素材。多个评分相近的候选可按种子随机选择。 |

EzAudio 预训练、EigenScape 微调、实录引导扩散和单声源情绪生成需要本地 EzAudio 服务。新电脑先安装 Git、64 位 Python 3.12 和兼容 CUDA 12.8 的 NVIDIA 驱动，在仓库根目录的 PowerShell 运行以下命令。基础模型通过 Git LFS 保存在仓库的 Models 目录，七个分片共 6.40 GiB。安装器从本地分片校验并恢复权重，首次安装还需要联网获取 Python、PyTorch 等依赖。若机器同时保留 Git 缓存、模型分片和解包后的运行环境，建议预留约 40 GB。[模型清单与离线恢复](Training/ezaudio/MODEL-PACK.zh-CN.md)

```powershell
git lfs install
git lfs pull
.\Training\ezaudio\Install-EzAudio.ps1
.\Training\ezaudio\Open-SoloStudio.cmd
```

有本地 D 盘时默认安装到 `D:\AffectToolkitData\ez-route`，其余电脑使用 `%LOCALAPPDATA%\AffectToolkitData\ez-route`。如需自选位置，在运行上述命令前设置 `$env:AFFECTROUTE_EZAUDIO_HOME`。在 Editor 中使用服务时，另开 PowerShell 运行 `Training/ezaudio/Start-EzAudio.ps1`。[安装说明](Training/ezaudio/README.zh-CN.md) · [单声源模型、数据与实验](Training/ezaudio/SOLO.zh-CN.md) · [训练与测试记录](Training/ezaudio/solo-training-report.json)

**实录情绪混音**在 Unity 内离线渲染，覆盖海岸、林地、街道和车站。已有本地资源时，点击编辑器顶部的模式按钮切换即可。新工作区先从 `AffectRouteData` 装配 [本地资源](Training/va_curve/README.md#unity-实录情绪混音)。同一种子和设置可重复生成，更换种子可改变固定底声的起点和多个近分候选中的前景选择。要在桌面播放器中使用该模式，请从当前 Unity 工程构建播放器。

换电脑或继续开发时，从[项目交接](HANDOFF.md)开始，里面有当前版本、数据目录、复现参数和验证结果。

## 在 Unity 中开发

在 Unity Hub 添加**仓库根目录**，用 **Unity 6000.2.9f1** 打开。首次载入会打开 [AffectRouteStudio.unity](Assets/Scenes/AffectRouteStudio.unity)。也可在菜单 **Affect Route Studio → Open Studio** 打开后按 Play。构建 Windows 版需要 Unity 的 **Windows Build Support (Mono)** 模块，使用同一菜单下的 **Build Windows Desktop** 或 **Build Windows PC VR**。

震动导出为 2,048 Hz 的单声道有符号波形。接入物理设备时，在场景的 `Affect Route Studio` 对象或子对象上挂接实现 `IAffectWaveformOutput` 的组件。工作室通过 `Prepare` 提交波形、通过 `PlayScheduled` 传递 DSP 开始时间，并在停止时调用 `Stop`。[波形接口](Assets/Scripts/AffectRouteRenderer.cs) · [触觉模型](Training/haptic/README.md)

VA 路线表示创作者的设计目标。参考声的评分来自原始听者研究。新音景及其音触组合带给特定参与者的实际感受，需要单独测量。[原始声音与 VA 参考数据](Training/audio/README.md)
