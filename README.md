# Affect Route Studio

研究人员在二维效价–唤醒度（VA）图上选择起点、可选途经点和终点。工作台根据路线生成连续音景与震动，在同一时间线上显示两条波形和实际混入的声段。实录模式支持检查声源评分、带上下文试听、移除单次事件和复现导出的刺激。

[运行随包桌面版](Open-Studio.cmd) · [在新电脑恢复 v18 实录工作台](HANDOFF.md#换电脑恢复) · [查看 v18 工作台截图](Builds/Example/layered-workbench.png)

## 在 Windows 上第一次打开

1. 克隆或解压**完整仓库**。新电脑可双击根目录的 [Open-Studio.cmd](Open-Studio.cmd)，使用随包的早期桌面版，通过本地纹理模型离线生成声音和震动。运行这个版本无需安装 Unity 或 Python。已在本机编译过完整实录研究版时，该脚本优先打开本机研究版。
2. 在 VA 图上设置起点和终点，选好主题后点击生成。波形准备好后点击播放。通过相同种子比较两条路线，或更换种子尝试另一种声音。若想先确认电脑能播放音频，可以直接在浏览器打开[四个主题的离线试听](Builds/Example/Solo/index.html)。
3. 有波形但听不到声音时，确认 Windows 的默认输出设备、耳机和“音量合成器”里的应用音量。运行 [Test-Playback.cmd](Test-Playback.cmd) 检查桌面播放器，并单独打开它导出的 `soundscape.wav`。在 Unity Editor 中运行时也要检查 **Game** 视图工具栏的静音按钮。`haptic.wav` 是给震动设备的控制波形。

桌面播放器位于 [Builds/AffectRoute-Desktop/AffectRoute.exe](Builds/AffectRoute-Desktop/AffectRoute.exe)。要使用头显，先在厂商软件中启用 OpenXR 运行时，再运行 [Builds/AffectRoute-PCVR/AffectRoute.exe](Builds/AffectRoute-PCVR/AffectRoute.exe)。移动播放器时复制对应的整个目录。

## 当前 Unity 工程的六种声音模式

| 模式 | 输入与生成方式 |
|---|---|
| 本地纹理模型 | 用随包模型和纹理参数在本地渲染，适合离线编辑与快速试听。 |
| EzAudio 预训练 | 场景文字和 VA 参考声的能量包络共同控制公开的音频扩散模型。 |
| EigenScape 微调 | 使用在实际场景录音上训练的 LoRA，按主题和参考包络生成音频。 |
| 实录引导扩散 | 从主题录音出发，随路线改变事件层、相对能量和频谱。 |
| 单声源情绪生成 | 每条路线确定一个声源类别，从噪声生成完整音轨。种子控制声源选择与具体演绎。 |
| 实录情绪混音 | 先按种子选聆听地点和实地底录音，在地点相容的真实声源中按效价检索事件。唤醒度驱动缓慢的声级变化和同步触觉。 |

EzAudio 预训练、EigenScape 微调、实录引导扩散和单声源情绪生成需要本地 EzAudio 服务。新电脑先安装 Git、64 位 Python 3.12 和兼容 CUDA 12.8 的 NVIDIA 驱动，在仓库根目录的 PowerShell 运行以下命令。基础模型通过 Git LFS 保存在仓库的 Models 目录，七个分片共 6.40 GiB。安装器从本地分片校验并恢复权重，首次安装还需要联网获取 Python、PyTorch 等依赖。若机器同时保留 Git 缓存、模型分片和解包后的运行环境，建议预留约 40 GB。[模型清单与离线恢复](Training/ezaudio/MODEL-PACK.zh-CN.md)

```powershell
git lfs install
git lfs pull
.\Training\ezaudio\Install-EzAudio.ps1
.\Training\ezaudio\Open-SoloStudio.cmd
```

有本地 D 盘时默认安装到 `D:\AffectToolkitData\ez-route`，其余电脑使用 `%LOCALAPPDATA%\AffectToolkitData\ez-route`。如需自选位置，在运行上述命令前设置 `$env:AFFECTROUTE_EZAUDIO_HOME`。在 Editor 中使用服务时，另开 PowerShell 运行 `Training/ezaudio/Start-EzAudio.ps1`。[安装说明](Training/ezaudio/README.zh-CN.md) · [单声源模型、数据与实验](Training/ezaudio/SOLO.zh-CN.md) · [训练与测试记录](Training/ezaudio/solo-training-report.json)

### 运行 v18 实录情绪混音

1. 按[换电脑恢复](HANDOFF.md#换电脑恢复)在本机取得来源录音和评分表，装配实录素材。完整研究配置有 14 段底声和 166 段前景。这个模式由 Unity 离线渲染，可独立于 EzAudio 运行。
2. 在 Unity Hub 用 **Unity 6000.2.9f1** 打开仓库根目录，在 **Affect Route Studio → Open Studio** 中按 Play，选「实录情绪混音」。
3. 需要独立播放器时，安装 Unity 的 **Windows Build Support (Mono)**，从 **Affect Route Studio → Build Windows Desktop** 构建。完整研究版写入 `Builds/ResearchLocal/AffectRoute-Desktop/`。此后双击 [Open-Layered-Studio.cmd](Open-Layered-Studio.cmd) 即可打开 60 秒林地示例。PC VR 使用同一菜单下的 **Build Windows PC VR**，并启动 `Builds/ResearchLocal/AffectRoute-PCVR/AffectRoute.exe`。

林地示例使用种子 319107311，前景默认占时三分之一。研究者可在 15%、33%、50% 之间切换，也可关闭前景作为对照。调整 A、B 或途经点，松开后会按新路线重新选声。点「效价分库」可查看当前地点从强负到强正五个区间各有哪些评分录音，也能看到空库。在时间轴点选声段可查看目标区间、实际来源和借库原因。面板显示实际前景秒数、占时和效价近似的声段数。前景音量可单独在 −12 至 +6 dB 范围内调节，界面每次调 3 dB。

每个主题有两个聆听地点。林间小径配风吹树枝或树林实录，溪畔湿地配实录溪水、湿生植物和相容的水岸前景。海岸区分内湾和外海，街道区分沿街车道和临街步道，车站区分候车厅和轨旁站台。在工作台点「换地点与种子」，相邻两次会切换地点并更换底录音，即使关闭前景也有区别。点「同种子生成」则复现当前条件。环境底录音可以包含远处的人声、鸟鸣或交通声，时间条展示另外混入且有评分的前景事件。

**方法依据。** ISO 12913-1 将音景定义为人在情境中感知、体验或理解的声环境。此工作台生成供人体验和评价的模拟声环境。它借鉴 Scaper 的环境底声、概率事件与实际事件清单，以及现场视听研究对地点和可见声源的匹配。公开的 VA 是设计输入和素材选取依据。工作台输出 24 kHz 单声道环境混音，场景是创作的聆听地点。[ISO 定义](https://www.iso.org/standard/52161.html) · [Scaper](https://www.justinsalamon.com/uploads/4/3/9/4/4394963/salamon_scaper_waspaa_2017.pdf) · [同地点公园实录与自然声混合](https://biblio.ugent.be/publication/8630672) · [水声、鸟鸣与视听情境实验](https://doi.org/10.1016/j.scs.2020.102475)

要在同一刺激上重复观察，导出后点击**载入上次实录**。也可以复制整个导出文件夹，在另一台电脑的当前版工作室运行 `AffectRoute.exe -route-replay "D:\Studies\trial01"`。工作室直接播放保存的两条 PCM 波形。`route.json` 包含 VA 路线、种子、背景录音来源、前景录音 ID、评分数据集和混入时间。`motion.json` 保存每条事件的 50 Hz 强弱包络、导出时的声源动作开关和位置。重播从路线开头使用这组场景条件。观察者在上次播放中途切换动作的操作历史不在存档中。`study.json` 包含四个数据文件的 SHA-256 校验值。每次导出都会新建文件夹。仅有双 WAV 和 `route.json` 的旧版实录混音（路线格式 9）可通过同一命令载入，动作默认关闭。

在**前景声段**一行点选录音，或用「上一段／下一段」定位。可核对起止时间、路线目标效价、素材听者评分、数据集与录音 ID。「试听此声段」播放该段在最终混音中的声音和同步触觉，首尾各带最多 0.6 秒上下文。「移除此声」生成一份只省略这一次事件的条件。相邻录音、进入时间、种子和触觉保持一致，混音器重新计算声音平衡。用「试听此处」听编辑后同一时段，再用「撤销移除」取回完整原轨。每次生成支持一处可撤销的省略。要保存一对条件，在移除前后各导出一次。载入存档后可以回听，要重新制作可点击「同种子生成」。

点击**进入场景**。海岸、林溪、街区和站台使用简化的立体场景。进场就能看见声源。播放时，生成器把选中录音的身份、混入时间和每 20 毫秒的声源强弱交给对应物体。重叠录音分别驱动各自的动作；同一处声源再次发声时复用原物体。结束或停止播放后，声源结束动作。已经移动的车辆停在当前位置。关闭**场景声源动作**或使用启动参数 `-route-no-foreground-visuals`，可在同一场景和同一音轨下比较有无事件动作。音景与震动继续使用同一播放时钟。

桌面端按住鼠标右键拖动即可环顾，Esc 返回编辑。播放时控制条会自动淡出。将鼠标移回或用头显注视控制条可重新显示它。

换电脑或继续开发时，从[项目交接](HANDOFF.md)开始，里面有当前版本、数据目录、复现参数和验证结果。

## 在 Unity 中开发

在 Unity Hub 添加**仓库根目录**，用 **Unity 6000.2.9f1** 打开。首次载入会打开 [AffectRouteStudio.unity](Assets/Scenes/AffectRouteStudio.unity)。也可在菜单 **Affect Route Studio → Open Studio** 打开后按 Play。构建 Windows 版需要 Unity 的 **Windows Build Support (Mono)** 模块，使用同一菜单下的 **Build Windows Desktop** 或 **Build Windows PC VR**。

震动导出为 2,048 Hz 的单声道有符号波形。接入物理设备时，在场景的 `Affect Route Studio` 对象或子对象上挂接实现 `IAffectWaveformOutput` 的组件。工作室通过 `Prepare` 提交波形、通过 `PlayScheduled` 传递 DSP 开始时间，并在停止时调用 `Stop`。[波形接口](Assets/Scripts/AffectRouteRenderer.cs) · [触觉模型](Training/haptic/README.md)

VA 路线表示创作者的设计目标。参考声的评分来自原始听者研究。新音景及其音触组合带给特定参与者的实际感受，需要单独测量。[原始声音与 VA 参考数据](Training/audio/README.md)
