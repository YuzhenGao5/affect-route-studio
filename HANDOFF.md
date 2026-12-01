# Affect Route Studio 开发交接

## 从哪里继续

当前工作集中在 Unity 的 **实录情绪混音**（CLI `layered`，导出版本 `arousal-valence-layered-v18`，素材目录格式 3）。这是面向 XR 自我干预研究的刺激制作工具。研究人员设置效价–唤醒度起点、可选途经点、终点和时长，生成共用播放时钟的声音、震动和视觉体验。实验可保存路线、场景、种子和音频，复用同一刺激或比较不同条件。

| 要继续的工作 | 入口 |
| --- | --- |
| 改底声、前景检索、密度、掩蔽或混音控制 | [LayeredRouteAudio.cs](Assets/Scripts/LayeredRouteAudio.cs) |
| 查 VA 插值、分模式渲染、震动波形和设备接口 | [AffectRouteRenderer.cs](Assets/Scripts/AffectRouteRenderer.cs) |
| 查系统种子、CLI、播放、音频输出和导出 | [AffectRouteStudio.cs](Assets/Scripts/AffectRouteStudio.cs) |
| 改编辑器面板、场景选择和主题名 | [AffectRoutePanel.cs](Assets/Scripts/AffectRoutePanel.cs)、[RouteSoundTheme.cs](Assets/Scripts/RouteSoundTheme.cs) |
| 改场景与声音出现的位置 | [场景切换与 VA 驱动](Assets/Scripts/AffectRouteEnvironment.cs)、[林溪](Assets/Scripts/NaturalWoodland.cs)、[海湾](Assets/Scripts/RouteCoastGeometry.cs)、[街道与站台坐标](Assets/Scripts/UrbanRouteEnvironment.cs)、[前景动作与时间](Assets/Scripts/ForegroundCuePlayer.cs) |
| 改素材、校验、来源记录及本地资源打包 | [素材清单](Training/va_curve/unity-scene-sources.json)、[prepare_unity_layered.py](Training/va_curve/prepare_unity_layered.py) |
| 独立研究 A/B 到目标曲线、效价标注和不同基线 | [VA 分析脚本与命令](Training/va_curve/README.md)、[声学映射实验](Training/audio/README.md) |

Unity 编辑器的回归检查覆盖「实录情绪混音」生成、Play 中重载脚本以及重载后的音频播放。使用装好实录素材包的独立项目副本，向 Unity 编辑器传入 `-batchmode -projectPath <项目副本> -executeMethod AffectRoute.Editor.LayeredEditorSmoke.Run -route-model layered -route-theme forest -route-seed 319107311 -route-foreground-coverage 33 -logFile <日志路径>`。检查自行退出，成功标记为 `LAYERED_EDITOR_SMOKE PASS`。

### 检查研究者制作与对照流程

新电脑先按[换电脑恢复](#换电脑恢复)装配完整录音包，并在 Unity 编译本机研究版。之后用 [Open-Layered-Studio.cmd](Open-Layered-Studio.cmd) 打开 60 秒林地示例。点选任一前景声段可核对所用录音的听者评分，在成品中回听、移除这一声、回听同一区间并撤销。实录渲染先按原种子完成全套选材，再跳过选中事件的混音。路线 JSON 用 `omittedForegroundId` 和 `omittedForegroundCenterSample` 记录此次省略。原始条件和编辑后条件可分别导出，以相同的震动轨配不同的声音与声源动作。

在独立项目副本中运行上述批处理，将入口换为 `AffectRoute.Editor.LayeredAuthoringSmoke.Run` 并保留林地、60 秒、种子及前景密度。此项检查使用 Unity 鼠标输入选择时间条、核对出处、试听、取消编辑、移除、撤销、导出和重开，并校对触觉截取区间与音频 DSP 调度。可选 `-authoring-capture <截图目录>`，通过标记为 `AUTHORING_SMOKE PASS`。离线归档读写由 `AffectRoute.Editor.LayeredReplaySmoke.Run` 检查。

## 这版怎么生成

v18 在四个场景的八个地点分别测试两条 60 秒路线，前景占时设为三分之一，v17/v18 配对使用同一地点、种子、背景原录音、起播位置与触觉 WAV。跨效价区间取声从 137/169 段降到 2/86 段，按前景实际播放时间从 219.11/317.99 秒降到 7.47/319.16 秒。余下两次都在外海潮线的强负至偏负路线。扩库和排程一同更新，这个比较衡量两项更改的合计效果。目录有 166 段，八处地点可用 165 段，原有车厢内车门录音 aad-218 仍不列入站台。[本机配对试听和数据表](Exports/foreground-library-v18/index.html)

v15 的历史审计：固定 A(−0.35,+0.72) → B(+0.42,−0.65)、60 秒、标准前景密度，在四主题各连续渲染 32 个种子。每主题 32 条 PCM16 均不同。按“底录音 ID 和不计时序的前景 ID 集合”计，海岸 8 种，林地 15 种，街道 18 种，车站 11 种。这些统计描述该条路线。在当前版本复测种子分布可用独立 Unity 编辑器运行 `-batchmode -quit -executeMethod AffectRoute.Editor.LayeredSeedSmoke.Run -route-seed-check-count 32` 复测，另传项目路径和日志路径。

1. 效价 `V(t)` 和唤醒度 `A(t)` 用同一个时钟分别作平滑插值。每隔最多 3 秒，用当时的 A 从 Emo-Soundscapes 的 345 条通过留出筛选的参考中找最接近的片段。把这些实录的相对 RMS 包络交叠、平滑，加上标定的强弱趋势，得到 50 Hz 的底声强弱目标与触觉强度。种子决定聆听地点和一段当地环境底录音，缓慢改变响度并保留录音内部的自然起伏。当前音频为 24 kHz 单声道。震动以 64 Hz 载波承载强度，并以 2,048 Hz 输出给设备或 WAV。
2. 八处聆听地点各有前景清单。团队按该地点可能听到的声源策展，效价使用原研究听者对每段录音的评分。v18 本机研究版含 166 段不同刺激录音，来自 AAD 68 段、NESSTI 33 段、Naturalistic 25 段、Marcell 40 段。同一种声音可能有多段录音，同一录音也可适用多个地点。事件按当时的 `V(t)`、原录音评分、地点匹配和尖锐度选取。默认「按背景选音源」还比较附近 800 毫秒底声的频带能量。
3. 默认三分之一的前景占时，可选 15%、50% 或关。改变覆盖率或 A、B、途经点后，重新按路线计算声源和出现位置。优化器尝试不同声段数目和完整片段组合，兼顾占时、效价匹配、重复间隔和各段路线。先按地点与素材效价分为五个区间，分界为 −0.6、−0.2、+0.2、+0.6。优先从目标子库取声，借库时记录实际子库与原因。排程同时计入同一录音在整条路线的使用次数和相邻重复，避免具体事件反复充当不同效价的线索。
4. 前景电平由独立音量设置控制，范围为 −12 至 +6 dB，默认 0。混音器对不同素材估计背景掩蔽，设置渐入渐出、短时限幅和共享增益。界面与导出同时呈现目标及实际前景覆盖，按直接录音的时段计算。

| 主题 | 两个聆听地点 | 底录音数 | 本机研究版中两个地点合并去重的前景录音数 |
| --- | --- | ---: | ---: |
| 月下海岸 | 内湾泊岸、外海潮线 | 3 | 46 |
| 山间林地 | 林间小径、溪畔湿地 | 4 | 59 |
| 街道 | 沿街车道、临街步道 | 4 | 61 |
| 车站 | 候车厅、轨旁站台 | 3 | 48 |

外海潮线的强负和强正，以及两个街道地点和两个车站地点的强正，各只有一段候选。换种子时，这些格子仍可能重复。地点关联由研究团队标注。实验报告应分别记录听者对孤立录音的评分、场景关联和参与者对完整混音的复评。量表方向和分库方式见[实录混音说明](Training/va_curve/README.md#unity-实录情绪混音)。

「换地点与种子」切换到另一地点，并抽取该地点自己的底录音。手动给定的种子可以共享同一地点、录音或前景种类。固定路线、种子、版本和素材包可重复生成同一组双轨。生成后按实际选中的声源布景，单次省略则保留原布景作为对照。旧版文件夹可从已归档的音轨和动作数据回放。

### v14 林地响度调整

林地启用柔和包络，保留参考包络调制的 15%，以 0.7 秒淡入，混音目标与最终输出各降低 2 dB。较强的叶风会平滑削减约 950 Hz 以上频率，最多 8 dB。两轨在削高频时可共同补偿最多 0.75 dB。v14 在共享声级修正之后额外对林地**底轨**降低 **3 dB**，同步更新底声参考与混音目标。100 毫秒前景相对电平上限为林地 +4 dB、其余场景 +2 dB。震动保持原 A 包络。所有这些 dB 值都是数字混音参数。具体评分和参考依据见 [实录情绪混音说明](Training/va_curve/README.md#unity-实录情绪混音)。

## 换电脑恢复

克隆项目后，将已有校验缓存放在仓库旁的 `AffectRouteData`，或用 `--data-root` 指向实际目录。Git 保存选材清单、脚本、来源和哈希。原始研究数据包、生成的 Unity PCM 及包含 Marcell 录音的研究播放器保留在本机。AAD 的 BBC 录音另有源素材条款。[BBC 使用条款](https://sound-effects.bbcrewind.co.uk/licensing) · [Marcell 原作者使用条款](https://web.archive.org/web/20100611065607/http://marcellm.people.cofc.edu/confrontation%20sound%20naming/confront.htm)

只开发源码和实录混音时，可在克隆前设置 PowerShell 环境变量 `$env:GIT_LFS_SKIP_SMUDGE = '1'`，保留 EzAudio 权重的 Git LFS 指针，稍后需要 EzAudio 时清除此变量并运行 `git lfs pull`。实录混音仍需下表中的独立数据缓存。

| 输入 | `AffectRouteData` 中的路径与核验 | 来源 |
| --- | --- | --- |
| Emo-Soundscapes | `emo-soundscapes/Emo-Soundscapes.zip`，600 条带感知评分的原始 6 秒片段。重建 `Emo-Soundscapes-VA-Map-1127/map.json` | [项目发布页](https://www.metacreation.net/projects/emo-soundscapes)、[下载](https://drive.google.com/file/d/1cfMgMssDc-ytedcITvM18nzWcBLeoZFz/view?usp=sharing) |
| NESSTI Study 1 | `nessti/NESSTI.zip`，110 个评分与 WAV 一一对应。解包后的原始 WAV 和最终 `manifest.csv` 放入 `Foreground-Valence-1127/datasets/nessti/` 下的 `audio/` 与同级清单 | [官方发布](https://data.imaging.org.au/Nessti/)、[原始 ZIP](https://data.imaging.org.au/uploads/Nessti/NESSTI.zip) |
| Naturalistic | `Foreground-Valence-1127/datasets/naturalistic/` 下放 `Sounds.zip`、`Meta_Data/Meta_Data.xlsx`、`Author_Analysis/Author_Rating_Means.csv`。均值表可从官方分析包重建 | [OSF 项目](https://osf.io/7wqnm/)、[声音](https://osf.io/v5k3r)、[元数据](https://osf.io/7wqnm/files/f5xps)、[作者分析包](https://osf.io/bgvxs) |
| AAD rev1 | `fetch_aad_foreground.py` 核验发布的评分 CSV，从官方 ZIP 提取 68 个完整受评 WAV 并校验 SHA-256。已有全量缓存时可加 `--offline` | [Zenodo 版本](https://doi.org/10.5281/zenodo.18922642) |
| Marcell 研究录音与 Lelic & Marmel 评分 | `marcell_foreground.py` 获取三份原始录音 ZIP 和 `AnonymizedData.xlsx` 到 `Marcell-Lelic-2026/`，按文件名关联个体评分。限非营利科研与临床调查，使用时署名原作者，禁止汇集并再发布为测验或音效集合 | [原作者条款](https://web.archive.org/web/20100611065607/http://marcellm.people.cofc.edu/confrontation%20sound%20naming/confront.htm) · [评分数据](https://doi.org/10.5281/zenodo.20541419) |
| 四个场景底声 | `Single-Source-Beds-1129/{coast,forest,street,station}/` 下各一个 WAV。素材清单含预览下载、裁切、预期文件路径及 SHA-256 | [四段来源和哈希](Training/va_curve/unity-scene-sources.json) |

在仓库根目录的 PowerShell 执行以下命令。已有校验通过的地图、均值表和 NESSTI 清单时可以直接打包。

```powershell
$data = (Resolve-Path ../AffectRouteData).Path
py -3.12 -m venv (Join-Path $data 'va-venv')
$py = Join-Path $data 'va-venv/Scripts/python.exe'
& $py -m pip install numpy scipy soundfile
& $py -m unittest discover -s Training/va_curve -p 'test_*.py'

& $py -m Training.va_curve.emo_soundscape_map `
    --archive (Join-Path $data 'emo-soundscapes/Emo-Soundscapes.zip') `
    --output (Join-Path $data 'Emo-Soundscapes-VA-Map-1127')

# 先展开作者分析包，保留 Data/File_Order.mat 与 Results/Ratings_Results.mat。
& $py -m Training.va_curve.rebuild_naturalistic_ratings `
    --analysis-dir (Join-Path $data 'Foreground-Valence-1127/datasets/naturalistic/Author_Analysis')
```

另外十条场地录音来自仓库内的 `Training/ezaudio/grounded_bank`（六条 EigenScape 派生录音）与 `Training/va_curve/site_recordings`（四条 CC0 林溪与街区录音）。装配环境需有 `soundfile` 以读取 FLAC。清单记录来源、截取区间和哈希。

如需从 NESSTI 的 ZIP 重建清单，用以下命令把 110 个原始 WAV 解到清单同级 `audio/`，并关联评分。然后装配 Unity 资源。

```powershell
& $py -m Training.va_curve.prepare_nessti_foreground `
    --archive (Join-Path $data 'nessti/NESSTI.zip') `
    --output (Join-Path $data 'Foreground-Valence-1127/datasets/nessti/manifest.csv')

& $py -m Training.va_curve.fetch_aad_foreground --data-root $data
& $py -m Training.va_curve.marcell_foreground --data-root $data
& $py -m Training.va_curve.prepare_unity_layered --data-root $data --with-marcell
```

本机研究素材装入 `Assets/Resources/AffectToolkit/Layered/`，完整清单含 14 段底声、166 段前景和 345 条唤醒度参考包络。哈希不符时按清单恢复对应输入。若只装配 AAD、NESSTI 与 Naturalistic，可在全新工作副本中运行装配命令并省略 `--with-marcell`，得到 126 段前景。Unity 会收集 Resources 目录中遗留的素材，因此切换套件时应从空的目标素材目录重建。

### 从公开预览恢复四段底声

原有四条底声需下载素材清单中各自的 `download_url`，按下表写入同一条目的 `path`。以下转换在 Windows 与缓存文件逐字节对照通过。海岸与林地使用 `soundfile==0.14.0`，海岸用 `numpy==2.5.2` 和 `scipy==1.18.1`。街道与车站用 `imageio-ffmpeg==0.8.1` 自带的 FFmpeg 9.0.2 Windows 版，可用 `imageio_ffmpeg.get_ffmpeg_exe()` 定位。输出 WAV 的 SHA-256 必须与清单一致。素材包从这些 WAV 再按清单的 `start_seconds`、`duration_seconds` 裁切。[素材清单](Training/va_curve/unity-scene-sources.json)

| 场景 | 还原入库 WAV |
| --- | --- |
| 海岸 | `audio, rate = soundfile.read(source)`，用 `audio.mean(axis=1)` 转单声道，按 `Fraction(24000, rate)` 的分子和分母调用 `scipy.signal.resample_poly`。用 `soundfile.write` 写 24 kHz、`subtype='PCM_16'` 的完整预览。 |
| 林地 | `audio, rate = soundfile.read(source)`，取 `audio[86 * rate:118 * rate]`。用 `soundfile.write` 写 `subtype='PCM_16'`，保留原生 48 kHz 双声道。 |
| 街道 | 保存预览 MP3 的前 2,050,000 字节，可用 `curl.exe -L -r 0-2049999` 请求。用 `ffmpeg -ss 9 -i input.mp3 -t 64 -ac 1 -ar 24000 -c:a pcm_s16le output.wav`。 |
| 车站 | 下载完整预览 MP3。用 `ffmpeg -ss 2 -i input.mp3 -t 55 -ac 1 -ar 24000 -c:a pcm_s16le output.wav`。 |

### 打开与导出

用 Unity Hub 和 Unity 6000.2.9f1 打开仓库根目录，载入场景，运行并切换到「实录情绪混音」。安装 Windows Build Support (Mono) 后，使用菜单 **Affect Route Studio → Build Windows Desktop** 或 **Build Windows PC VR**。带本机研究录音的桌面和 PCVR 播放器分别生成在 `Builds/ResearchLocal/AffectRoute-Desktop/` 和 `Builds/ResearchLocal/AffectRoute-PCVR/`，每个目录的入口均为 `AffectRoute.exe`。PCVR 需要厂商配置的 OpenXR 运行时。[操作说明](README.md) · [场景](Assets/Scenes/AffectRouteStudio.unity) · [构建脚本](Assets/Editor/StudioProject.cs)

林地覆盖率对照用 60 秒、种子 `319107311`、A `(-0.35,+0.72)`、B `(+0.42,-0.65)`、前景音量修整 0 dB。分别以 15、33、50 运行可复现三种条件。

```powershell
& './Builds/ResearchLocal/AffectRoute-Desktop/AffectRoute.exe' `
    -route-model layered -route-theme forest -route-seed 319107311 `
    -route-start '-0.35,0.72' -route-end '0.42,-0.65' -route-seconds 60 `
    -route-foreground-coverage 33 -route-foreground-level-db 0 -route-render-once `
    -route-export-dir (Join-Path $data 'smoke-v18')
```

导出应包含 `soundscape.wav`、`haptic.wav` 和 `route.json`。查 JSON 里的版本、`layeredBedMixTrimDb`、实际事件、目标与素材效价、覆盖缺口、`bedRms100Ms` / `foregroundRms100Ms`、底声与前景增益及混音声级。将密度改为 `-route-foreground-density off` 可单独听底声。加 `-route-scene-only-foreground` 可比较关闭背景匹配的效果。Unity Editor 可查看 Game 视图静音，Windows 可查看默认播放设备与应用音量。[CLI 与导出代码](Assets/Scripts/AffectRouteStudio.cs)

## 验证与待做

- 这轮 41 项 Python 测试通过，`Training/va_curve` 有 35 项，`Training/audio` 有 6 项。Windows 桌面 v14 林地复测在 16 个候选时点中放置了 9 个前景事件，v13/v14 的素材、事件时刻和震动相同。底声单独测得差值 −3.00 dB，混音内的底轨差值 −2.99 dB。约 21 秒的鸽声由低于底声 1.15 dB 提升到高于底声 1.85 dB。600 毫秒 RMS 对各版本自身目标的 MAE 从 0.635 dB 变为 0.850 dB，Spearman ρ 从 0.9966 变为 0.9890。这组数值适用于该路线和种子。
- 继续改混音时，固定种子和路线导出有前景与纯底声的版本，对照原录音和平均电平对齐后的音频。逐一抽听海岸、林地、街道和车站的高 A、低 A 与效价覆盖偏窄的路线。已有自动检查衡量数字信号和选材行为。最终混音的可辨识度、听到的情绪变化、跨场景泛化、参与者舒适度与实体触觉硬件仍需实测。
- 论文可以把此工作定位为为 XR 自我干预实验制作可控且可复现的音景和触觉刺激。现有证据覆盖原始听者评分、刺激选材、目标包络与数字输出。Pilot 可用同场景/同种子、前景开关和路线方向对照检查前景识别、转场自然度和情绪变化，再由后续实验测实际干预效果。
- 当前本地生成依赖上表的实录、评分和地图。64 Hz 触觉载波的 FeelMusic 参数已有随仓库保存的 Unity 资产。EzAudio、ESC-50、EigenScape、FeelMusic 与 Sound2Hap 的原始训练数据和复训分别按各自说明操作。EzAudio 权重恢复需 Git LFS 和对应运行环境。申请访问的补充数据可在获得授权后用于后续分析。[EzAudio](Training/ezaudio/README.zh-CN.md) · [ESC-50 和 EigenScape](Training/ezaudio/SOLO.zh-CN.md) · [FeelMusic](Training/haptic/README.md) · [当前触觉参数](Assets/Resources/AffectToolkit/haptic_model.json) · [Sound2Hap](Training/matching/README.md)
