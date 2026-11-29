# Affect Route Studio 开发交接

## 从哪里继续

当前工作集中在 Unity 的 **实录情绪混音**（CLI `layered`，导出版本 `arousal-valence-layered-v14`，素材目录格式 3）。这是面向 XR 自我干预研究的刺激制作工具。研究人员设置效价–唤醒度起点、可选途经点、终点和时长，生成共用播放时钟的声音、震动和视觉体验。实验可保存路线、场景、种子和音频，复用同一刺激或比较不同条件。

| 要继续的工作 | 入口 |
| --- | --- |
| 改底声、前景检索、密度、掩蔽或混音控制 | [LayeredRouteAudio.cs](Assets/Scripts/LayeredRouteAudio.cs) |
| 查 VA 插值、分模式渲染、震动波形和设备接口 | [AffectRouteRenderer.cs](Assets/Scripts/AffectRouteRenderer.cs) |
| 查系统种子、CLI、播放、音频输出和导出 | [AffectRouteStudio.cs](Assets/Scripts/AffectRouteStudio.cs) |
| 改编辑器面板、场景选择和主题名 | [AffectRoutePanel.cs](Assets/Scripts/AffectRoutePanel.cs)、[RouteSoundTheme.cs](Assets/Scripts/RouteSoundTheme.cs) |
| 改素材、校验、来源记录及本地资源打包 | [素材清单](Training/va_curve/unity-scene-sources.json)、[prepare_unity_layered.py](Training/va_curve/prepare_unity_layered.py) |
| 独立研究 A/B 到目标曲线、效价标注和不同基线 | [VA 分析脚本与命令](Training/va_curve/README.md)、[声学映射实验](Training/audio/README.md) |

## 这版怎么生成

1. 效价 `V(t)` 和唤醒度 `A(t)` 用同一个时钟分别作平滑插值。每隔最多 3 秒，用当时的 A 从 Emo-Soundscapes 的 345 条通过留出筛选的参考中找最接近的片段。把这些实录的相对 RMS 包络交叠、平滑，加上标定的强弱趋势，得到 50 Hz 的底声强弱目标与触觉强度。渲染用同一个场景的单一实录主声源，当前音频为 24 kHz 单声道。震动以 64 Hz 载波承载强度，并以 2,048 Hz 输出给设备或 WAV。
2. 前景先限场景和素材的激活度，再按事件时点的 `V(t)`、人工场景匹配分和尖锐度检索。默认「按背景选音源」还比较事件附近 800 毫秒底声的频带能量。效价分取自 35 段听者评分素材，NESSTI 13 段、Naturalistic 8 段、AAD 14 段。各数据集的量表各自换算至 `[-1,1]`。NESSTI 与 AAD 限唤醒度在量表中点及以下，Naturalistic 限惊吓程度至 5/10。跨数据集的听感标定仍缺失。
3. 「关、稀、标准、密、更密」每 30 秒安排 0、2、4、6、8 个候选时点。分数距离或同一素材的间隔约束可以让时点留空。短声间隔 12–18 秒，持续声间隔 16–24 秒。底声循环起点、前景时点偏移、近分候选加权选材和颗粒位置随种子变化。同版代码、素材包和输入下可以用固定种子复现。
4. 制作相对自然的混音时，先给短声和持续声合理的渐入渐出，按三个宽频带最多衰减底声 2.5 dB 以减轻掩蔽，再控制前景突出程度和完整混音的 600 毫秒 RMS。效价覆盖合格且误差 ≤0.045 的前景至少保留 82% 的基准振幅，补偿在误差接近 0.060 时逐渐撤掉。近匹配前景频带的抬升上限一般为 4.5 dB，尖锐素材为 2 dB。

| Unity 主题 / CLI | 单声源底材 | 前景候选数 |
| --- | --- | ---: |
| 月下海岸 / `coast` | 岸边水浪，Kudaka Island 实录 | 6 |
| 山间林地 / `forest` | 枝叶随风，Anya_Media 实录第 86–118 秒 | 14 |
| 街道 / `street` | 远处车流 | 10 |
| 车站 / `station` | 持续通风声 | 9 |

同一录音可以属于多个场景。现有场景允许的评分范围由库内素材决定。扩库时检查来源和评分量表、逐项标注场景、从同一背景下试听，再比较各主题的覆盖和重复频率。林地内的蛙声、鸟声等事件来自前景层。

### v14 林地响度调整

林地启用柔和包络，保留参考包络调制的 15%，以 0.7 秒淡入，混音目标与最终输出各降低 2 dB。较强的叶风会平滑削减约 950 Hz 以上频率，最多 8 dB。两轨在削高频时可共同补偿最多 0.75 dB。v14 在共享声级修正之后额外对林地**底轨**降低 **3 dB**，同步更新底声参考与混音目标。100 毫秒前景相对电平上限为林地 +4 dB、其余场景 +2 dB。震动保持原 A 包络。所有这些 dB 值都是数字混音参数。具体评分和参考依据见 [实录情绪混音说明](Training/va_curve/README.md#unity-实录情绪混音)。

## 换电脑恢复

用 Git 克隆当前项目。已有 `AffectRouteData` 时，优先复制下表所需的已核验缓存，放在仓库旁边或用 `--data-root` 指向实际目录。生成的 Unity PCM、个人导出、原始数据和 Unity 本地缓存均保留在本机。AAD 的 BBC 录音另有[源素材条款](https://sound-effects.bbcrewind.co.uk/licensing)。

只开发源码和实录混音时，可在克隆前设置 PowerShell 环境变量 `$env:GIT_LFS_SKIP_SMUDGE = '1'`，保留 EzAudio 权重的 Git LFS 指针，稍后需要 EzAudio 时清除此变量并运行 `git lfs pull`。实录混音仍需下表中的独立数据缓存。

| 输入 | `AffectRouteData` 中的路径与核验 | 来源 |
| --- | --- | --- |
| Emo-Soundscapes | `emo-soundscapes/Emo-Soundscapes.zip`，600 条带感知评分的原始 6 秒片段。重建 `Emo-Soundscapes-VA-Map-1127/map.json` | [项目发布页](https://www.metacreation.net/projects/emo-soundscapes)、[下载](https://drive.google.com/file/d/1cfMgMssDc-ytedcITvM18nzWcBLeoZFz/view?usp=sharing) |
| NESSTI Study 1 | `nessti/NESSTI.zip`，110 个评分与 WAV 一一对应。解包后的原始 WAV 和最终 `manifest.csv` 放入 `Foreground-Valence-1127/datasets/nessti/` 下的 `audio/` 与同级清单 | [官方发布](https://data.imaging.org.au/Nessti/)、[原始 ZIP](https://data.imaging.org.au/uploads/Nessti/NESSTI.zip) |
| Naturalistic | `Foreground-Valence-1127/datasets/naturalistic/` 下放 `Sounds.zip`、`Meta_Data/Meta_Data.xlsx`、`Author_Analysis/Author_Rating_Means.csv`。均值表可从官方分析包重建 | [OSF 项目](https://osf.io/7wqnm/)、[声音](https://osf.io/v5k3r)、[元数据](https://osf.io/7wqnm/files/f5xps)、[作者分析包](https://osf.io/bgvxs) |
| AAD rev1 | `Affective-Audio-Dataset-18922642/AAD Full Dataset rev1.csv`。把官方 `AAD Sounds.zip` 中清单列出的 14 个 `AAD Sounds/<ID>.wav` 解到 `Affective-Audio-Dataset-18922642/shortlist-audio/<ID>.wav` | [Zenodo 版本](https://doi.org/10.5281/zenodo.18922642) |
| 四个场景底声 | `Single-Source-Beds-1129/{coast,forest,street,station}/` 下各一个 WAV。素材清单含预览下载、裁切、预期文件路径及 SHA-256 | [四段来源和哈希](Training/va_curve/unity-scene-sources.json) |

在仓库根目录的 PowerShell 执行以下命令。已有校验通过的地图、均值表和 NESSTI 清单时可以直接打包。

```powershell
$data = (Resolve-Path ../AffectRouteData).Path
py -3.12 -m venv (Join-Path $data 'va-venv')
$py = Join-Path $data 'va-venv/Scripts/python.exe'
& $py -m pip install numpy scipy
& $py -m unittest discover -s Training/va_curve -p 'test_*.py'

& $py -m Training.va_curve.emo_soundscape_map `
    --archive (Join-Path $data 'emo-soundscapes/Emo-Soundscapes.zip') `
    --output (Join-Path $data 'Emo-Soundscapes-VA-Map-1127')

# 先展开作者分析包，保留 Data/File_Order.mat 与 Results/Ratings_Results.mat。
& $py -m Training.va_curve.rebuild_naturalistic_ratings `
    --analysis-dir (Join-Path $data 'Foreground-Valence-1127/datasets/naturalistic/Author_Analysis')
```

如需从 NESSTI 的 ZIP 重建清单，用以下命令把 110 个原始 WAV 解到清单同级 `audio/`，并关联评分。然后装配 Unity 资源。

```powershell
& $py -m Training.va_curve.prepare_nessti_foreground `
    --archive (Join-Path $data 'nessti/NESSTI.zip') `
    --output (Join-Path $data 'Foreground-Valence-1127/datasets/nessti/manifest.csv')

& $py -m Training.va_curve.prepare_unity_layered --data-root $data
```

打包产物在 `Assets/Resources/AffectToolkit/Layered/`。预期 4 段底声、35 段前景和 345 条唤醒度包络。遇到哈希不符时按清单恢复对应输入，再重新打包。比对四段底声 WAV 时可在 PowerShell 使用 `Get-FileHash -Algorithm SHA256`。

### 从公开预览恢复四段底声

下载素材清单中各场景的 `download_url`，按下表写入同一条目的 `path`。以下转换在 Windows 与缓存文件逐字节对照通过。海岸与林地使用 `soundfile==0.14.0`，海岸用 `numpy==2.5.2` 和 `scipy==1.18.1`。街道与车站用 `imageio-ffmpeg==0.8.1` 自带的 FFmpeg 9.0.2 Windows 版，可用 `imageio_ffmpeg.get_ffmpeg_exe()` 定位。输出 WAV 的 SHA-256 必须与清单一致。素材包从这些 WAV 再按清单的 `start_seconds`、`duration_seconds` 裁切。[素材清单](Training/va_curve/unity-scene-sources.json)

| 场景 | 还原入库 WAV |
| --- | --- |
| 海岸 | `audio, rate = soundfile.read(source)`，用 `audio.mean(axis=1)` 转单声道，按 `Fraction(24000, rate)` 的分子和分母调用 `scipy.signal.resample_poly`。用 `soundfile.write` 写 24 kHz、`subtype='PCM_16'` 的完整预览。 |
| 林地 | `audio, rate = soundfile.read(source)`，取 `audio[86 * rate:118 * rate]`。用 `soundfile.write` 写 `subtype='PCM_16'`，保留原生 48 kHz 双声道。 |
| 街道 | 保存预览 MP3 的前 2,050,000 字节，可用 `curl.exe -L -r 0-2049999` 请求。用 `ffmpeg -ss 9 -i input.mp3 -t 64 -ac 1 -ar 24000 -c:a pcm_s16le output.wav`。 |
| 车站 | 下载完整预览 MP3。用 `ffmpeg -ss 2 -i input.mp3 -t 55 -ac 1 -ar 24000 -c:a pcm_s16le output.wav`。 |

### 打开与导出

在 Unity Hub 打开仓库根目录，用 Unity 6000.2.9f1 载入，打开场景并运行。切到「实录情绪混音」。该模式打包后在 Unity 内运行。仓库随附的 Windows 播放器属于早期版本。需要当前播放器时安装 Windows Build Support (Mono)，使用 Unity 菜单 **Affect Route Studio → Build Windows Desktop** 或 **Build Windows PC VR**。PC VR 需要厂商软件配置的 OpenXR 运行时。桌面构建可能令本机的 Unity XR 配置出现差异，提交前检查相应资产。[项目操作说明](README.md) · [Unity 版本](ProjectSettings/ProjectVersion.txt) · [场景](Assets/Scenes/AffectRouteStudio.unity) · [构建脚本](Assets/Editor/StudioProject.cs)

最新林地复测用 60 秒、`extra-dense`、种子 `319107311`、A `(-0.35,+0.72)`、B `(+0.42,-0.65)`。在新构建后从仓库根目录运行。

```powershell
& './Builds/AffectRoute-Desktop/AffectRoute.exe' `
    -route-model layered -route-theme forest -route-seed 319107311 `
    -route-start '-0.35,0.72' -route-end '0.42,-0.65' -route-seconds 60 `
    -route-foreground-density extra-dense -route-render-once `
    -route-export-dir (Join-Path $data 'smoke-v14')
```

导出应包含 `soundscape.wav`、`haptic.wav` 和 `route.json`。查 JSON 里的版本、`layeredBedMixTrimDb`、实际事件、目标与素材效价、覆盖缺口、`bedRms100Ms` / `foregroundRms100Ms`、底声与前景增益及混音声级。将密度改为 `-route-foreground-density off` 可单独听底声。加 `-route-scene-only-foreground` 可比较关闭背景匹配的效果。Unity Editor 可查看 Game 视图静音，Windows 可查看默认播放设备与应用音量。[CLI 与导出代码](Assets/Scripts/AffectRouteStudio.cs)

## 验证与待做

- 这轮 41 项 Python 测试通过，`Training/va_curve` 有 35 项，`Training/audio` 有 6 项。Windows 桌面 v14 林地复测在 16 个候选时点中放置了 9 个前景事件，v13/v14 的素材、事件时刻和震动相同。底声单独测得差值 −3.00 dB，混音内的底轨差值 −2.99 dB。约 21 秒的鸽声由低于底声 1.15 dB 提升到高于底声 1.85 dB。600 毫秒 RMS 对各版本自身目标的 MAE 从 0.635 dB 变为 0.850 dB，Spearman ρ 从 0.9966 变为 0.9890。这组数值适用于该路线和种子。
- 继续改混音时，固定种子和路线导出有前景与纯底声的版本，对照原录音和平均电平对齐后的音频。逐一抽听海岸、林地、街道和车站的高 A、低 A 与效价覆盖偏窄的路线。已有自动检查衡量数字信号和选材行为。最终混音的可辨识度、听到的情绪变化、跨场景泛化、参与者舒适度与实体触觉硬件仍需实测。
- 论文可以把此工作定位为为 XR 自我干预实验制作可控且可复现的音景和触觉刺激。现有证据覆盖原始听者评分、刺激选材、目标包络与数字输出。Pilot 可用同场景/同种子、前景开关和路线方向对照检查前景识别、转场自然度和情绪变化，再由后续实验测实际干预效果。
- 当前 v14 本地生成依赖上表的实录、评分和地图。64 Hz 触觉载波的 FeelMusic 参数已有随仓库保存的 Unity 资产。EzAudio、ESC-50、EigenScape、FeelMusic 与 Sound2Hap 的原始训练数据和复训分别按各自说明操作。EzAudio 权重恢复需 Git LFS 和对应运行环境。申请访问的补充数据可在获得授权后用于后续分析。[EzAudio](Training/ezaudio/README.zh-CN.md) · [ESC-50 和 EigenScape](Training/ezaudio/SOLO.zh-CN.md) · [FeelMusic](Training/haptic/README.md) · [当前触觉参数](Assets/Resources/AffectToolkit/haptic_model.json) · [Sound2Hap](Training/matching/README.md)
