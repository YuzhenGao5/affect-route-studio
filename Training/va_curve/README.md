# Valence and arousal target curves

The input is a starting and ending point in `(valence, arousal)` order, a duration in seconds, and an optional sampling density. Each coordinate uses the `[-1, 1]` scale. The output CSV has three columns named `seconds`, `valence`, and `arousal`.

Both axes use the same clock and interpolate independently with `s(u) = 3u² − 2u³` over normalized time `u`. This preserves both endpoints, makes the transition start and end with zero slope, and keeps each axis within its own endpoint range. The sample grid has `ceil(duration * sample_rate)` equal intervals and includes both endpoints. The default sampling density is 50 Hz.

Run from the project directory with standard Python.

```powershell
python Training/va_curve/plan_va_curve.py --start 0.43 -0.62 --end -0.43 0.74 `
    --duration 20 --output ../AffectRouteData/VA-Target-Curve-1127/curve.csv
python -m unittest discover -s Training/va_curve -p test_plan_va_curve.py
```

For direct use from Python, import `plan_curve` from `Training.va_curve.plan_va_curve` and consume the `(seconds, valence, arousal)` tuples. The interpolated channels represent the requested emotional trajectory on its original dimensionless scale.

## Learn a relative amplitude envelope

`nessti_envelopes.py` matches the official NESSTI WAVs to Study 1 ratings and extracts a 25-bin RMS envelope for each of the 110 recordings. Each recording is normalized to its own maximum RMS bin. This preserves within-recording amplitude shape on a comparable 0–1 scale. [NESSTI archive](https://data.imaging.org.au/Nessti/) · [Study](https://doi.org/10.1371/journal.pone.0073382)

`learn_envelope.py` uses Gaussian weights in the two-dimensional VA space to predict a local envelope at each trajectory point. Queries outside the convex hull of training ratings use the closest point on its boundary, while the CSV preserves the original VA request. The planner selects one-second windows about every half second and combines overlapping envelopes with complementary cosine windows. A Gaussian smoother with a 180 ms standard deviation attenuates the periodic variation introduced by the roughly 0.5 s frame spacing. The output is a relative RMS amplitude trajectory.

The validation report compares the joint VA model with valence-only, arousal-only and mean-envelope baselines on held-out recordings. The training clips within each fold determine kernel bandwidth. On the bundled example, the average 25-bin MAE is 0.2681 for the joint VA model and 0.2692 for the mean-envelope baseline. The comparison measures prediction of clip envelope shape. Acoustic realization and shifts in listener ratings are separate outcomes.

```powershell
python -m pip install numpy matplotlib
$example = '../AffectRouteData/VA-Target-Curve-1127/Learned-envelope'
python Training/va_curve/learn_envelope.py --archive ../AffectRouteData/nessti/NESSTI.zip `
    --start 0.43 -0.62 --end -0.43 0.74 --duration 20 --output $example
python Training/va_curve/plot_envelope.py --input $example --output (Join-Path $example 'target-envelope.png')
```

`local-envelopes.csv` contains the 25 predicted bins at each time point, requested and supported coordinates, and an indicator for training coverage. `target-envelope.csv` contains the assembled curve before and after smoothing. `validation.json` records the clip-level metrics and the support and assembly settings for the request.

## Emo-Soundscapes recording map

The map uses the 600 original six-second clips from Emo-Soundscapes. It pairs the WAVs with the published perceived valence and arousal ranks. Each clip supplies eight features and a 120-bin digital RMS envelope. Feature definitions and the associated recording IDs, archive members and source URLs are in `map.json`. The archive checksum is verified before analysis. [Emo-Soundscapes release](https://www.metacreation.net/projects/emo-soundscapes)

The forward ridge model predicts both affect dimensions from the eight features. The map places each recording at its predicted point and retains the published coordinates separately. By default, the fitted map is used for interpolation. When a route point is inside the map, up to three recordings supply barycentric weights. The weights are shared by the feature vectors and the 6 s RMS envelopes. When a point falls outside, the nearest location on the boundary is used and both coordinates are exported. The final envelope joins the local RMS templates with normalized cosine overlap, using a frame hop of at most 3 s, and applies 180 ms Gaussian smoothing.

Model validation holds out whole Freesound uploader groups. It compares the full model with level-only and mean baselines, and tests inverse envelope retrieval from held-out published coordinates. The affine round trip checks the interpolation. The clip labels are whole-recording judgments, so the exported local feature and amplitude control values do not provide a validation of time-varying perceived affect or of the eventual acoustic features.

```powershell
python -m pip install numpy scipy
$map = '../AffectRouteData/Emo-Soundscapes-VA-Map-1127'
python Training/va_curve/emo_soundscape_map.py --archive ../AffectRouteData/emo-soundscapes/Emo-Soundscapes.zip `
    --start 0.43 -0.62 --end -0.43 0.74 --duration 20 --output $map
python Training/va_curve/build_emo_explorer.py --map (Join-Path $map 'map.json') `
    --output (Join-Path $map 'explorer.html')
```

Open `explorer.html` locally to place A and B and download a target envelope. The page contains the map and can operate offline. The command-line `target-envelope.csv` also records every point's recording IDs, weights, weighted features and blended published labels. `validation.json` reports model and route measurements.

## Arousal-only background and haptic control

`arousal_mapping.py` reads the existing Emo-Soundscapes map and fits published human arousal scores to measured recording RMS levels. It pools adjacent arousal scores into 12 similarly sized groups, fits a nondecreasing calibration, and uses shape-preserving interpolation for a reference strength trend. A recording can supply a local shape if its absolute arousal error in a forward model is at most 0.25 on the normalized rank scale. The model that screens each recording is fitted without any clips uploaded by that user. The agreement check applies to the whole recording's arousal rating.

Each route frame selects the eligible recording with the closest human-rated arousal. The planner takes its six-second real RMS shape, normalizes it by the clip RMS, overlap-adds the shapes with cosine windows, applies the calibrated strength trend, and smooths the result with a Gaussian with 180 ms standard deviation. The final dimensionless haptic intensity follows the normalized arousal strength trend, with the smoothed recording shape adding a bounded variation inside the available headroom.

```powershell
$map = '../AffectRouteData/Emo-Soundscapes-VA-Map-1127/map.json'
python Training/va_curve/arousal_mapping.py --map $map `
    --start 0.43 -0.62 --end -0.43 0.74 --duration 20 `
    --output ../AffectRouteData/Arousal-Bed-Haptic-1127
```

`arousal-mapping.csv` provides the reference bed trend in dBFS and linear RMS, the stitched and smoothed RMS targets, the normalized haptic intensity, and a separate foreground valence target. `frame-references.csv` identifies the original recordings and their held-out arousal errors. A later renderer can scale the haptic level to the chosen actuator and use its carrier. A valence-only change keeps the recording choices, bed and haptic targets identical. `arousal-model.json` contains the calibration knots. `validation.json` contains the held-out scores and route checks.

## Foreground valence scoring and selection

**Prepare labeled clips.** `prepare_naturalistic_foreground.py` pairs the freely distributed Naturalistic WAVs with the author-cleaned first-person ratings and the author's sound categories. It groups clips by the credited Freesound uploader. Both original 0–10 rating scales use `(score − 5) / 5` in the manifest. `startlingness` remains a separate measurement from arousal. `prepare_nessti_foreground.py` prepares a separate supplemental manifest from official Study 1 NESSTI ratings, holding out entire categories because the release lacks consistent original source IDs. [Naturalistic release](https://osf.io/7wqnm/) · [NESSTI study](https://doi.org/10.1371/journal.pone.0073382)

**Measure the baselines and CLAP head.** `foreground_embeddings.py` uses the pinned frozen CLAP encoder to extract one feature vector per clip. `foreground_valence_model.py` compares category means, negated held-out activation predictions, and a CLAP ridge regressor. The semantic comparison uses valence adjusted to reference activation and digital RMS, with the adjustment estimated inside each training fold. Each matched ranking pair uses held-out clips from different sources in the same category and fold, with similar activation and RMS. Deployment uses the category prior unless CLAP improves both adjusted-error comparisons and beats chance on these matched pairs. [Model card](https://huggingface.co/laion/clap-htsat-unfused)

**Score and schedule.** Individually rated candidates retain their observed scores. For unrated candidates, the deployed score and an advisory CLAP score are exported alongside the separate activation estimate. `plan_foreground_valence.py` screens by activation and theme, finds the rated or predicted valence closest to each target, and only uses a seed to resolve ties. It preserves every input schedule field and marks out-of-range targets and missing eligible candidates. Use `--measured-activation-only` when the screen calls for individual ratings. The schedule's target level is available for the renderer to apply consistently across recordings.

```powershell
$work = '../AffectRouteData/Foreground-Valence-1127'
$clips = Join-Path $work 'prepared/naturalistic'
$clap = Join-Path $work 'clap-venv/Scripts/python.exe'
& $clap Training/va_curve/foreground_embeddings.py --manifest (Join-Path $clips 'manifest.csv') `
    --output (Join-Path $clips 'embeddings.npz') --cache-dir (Join-Path $work 'clap-embed-cache') `
    --model-dir (Join-Path $work 'clap-model-8fa0f1c')
python Training/va_curve/foreground_valence_model.py train --manifest (Join-Path $clips 'manifest.csv') `
    --embeddings (Join-Path $clips 'embeddings.npz') --activation-cutoff -.2 `
    --output (Join-Path $work 'results/naturalistic')
$demo = Join-Path $work 'selection-demo'
python Training/va_curve/foreground_valence_model.py score --model (Join-Path $work 'results/naturalistic/foreground-model.json') `
    --manifest (Join-Path $demo 'naturalistic-candidates.csv') --embeddings (Join-Path $clips 'embeddings.npz') `
    --output (Join-Path $demo 'naturalistic-scores.csv')
python Training/va_curve/plan_foreground_valence.py --scores (Join-Path $demo 'naturalistic-scores.csv') `
    --targets (Join-Path $demo 'valence-target.csv') --events (Join-Path $demo 'fixed-events.csv') `
    --theme coast --max-arousal -.2 --measured-activation-only --seed 417 `
    --output (Join-Path $demo 'coast-strict-plan.csv')
```

The Naturalistic cutoff `−0.2` corresponds to startlingness at or below 4 on the original 0–10 scale. Its candidate selection example and the NESSTI example keep their activation labels and thresholds separate. A scene-specific listening evaluation can measure whether the selected foregrounds change felt valence while the same background and schedule are used.

For new recordings, create a manifest with `clip_id`, `audio_path`, and `category`, plus `theme` for theme-based selection. Extract its embeddings with the same CLAP checkpoint and pass the manifest and its embedding cache to `score`. Add `valence`, `activation`, and `activation_kind` when individual ratings are available. The output identifies whether each score was observed or estimated.

## Sound rendering parameters

`plan_render_parameters.py` exports controls for an A/B pair and duration using the existing Emo-Soundscapes recording map. Arousal sets the background envelope and valence sets foreground preference on the same clock. `render-parameters.json` contains both tracks and any foreground assignments. `target-curves.csv`, `foreground-valence-path.csv` and `foreground-plan.csv` provide the corresponding tables. The control grid includes both endpoints. The planner accepts any theme in a supplied catalog, and the background uses the same arousal mapping for every theme.

```powershell
$map = '../AffectRouteData/Emo-Soundscapes-VA-Map-1127/map.json'
$out = '../AffectRouteData/Scene-Neutral-Render-Params-1127/route-only'
python Training/va_curve/plan_render_parameters.py --map $map `
    --start -0.25 -0.62 --end 0.35 0.74 --duration 20 --output $out
```

Use `background_gain_linear` as an amplitude multiplier. By default, unity gain corresponds to the median background target in this route. With `--bed-source-rms-dbfs`, the reference becomes the measured digital RMS of the chosen bed. The gain is the difference between the target RMS in dBFS and that reference, converted with `10^(gain_dB / 20)`. The RMS tracks are digital signal targets. Their realization depends on the chosen source level and envelope.

Supply `--scores` to choose the closest eligible clip at every control sample based on `foreground_target_valence`. `--theme` optionally restricts the catalog to one scene. Consecutive points with the same clip and range status are merged into recommendation intervals with inclusive first and last sample indices. The seed resolves equal distances consistently across the route. Targets outside the eligible range retain their requested valence and are marked with the closest available recommendation. The intervals are guidance for choosing foreground material. Playback timing and duration are renderer decisions.

```powershell
$demo = '../AffectRouteData/Scene-Neutral-Render-Params-1127'
python Training/va_curve/plan_render_parameters.py --map $map `
    --start -0.25 -0.62 --end 0.35 0.74 --duration 20 `
    --scores (Join-Path $demo 'inputs/candidates.csv') --theme forest `
    --max-arousal 0 --measured-activation-only --seed 417 --output (Join-Path $demo 'forest-valence')
```

An optional `--events` schedule uses an `event_seconds` column. It interpolates `foreground_target_valence` at each supplied time and applies the same closest-score rule when a catalog is available. The planner preserves schedule fields such as `target_rms_dbfs` and marks events without eligible clips. In JSON, event seconds and target RMS dBFS are numbers when those fields appear in the input. Relative audio paths are based on the catalog directory recorded as `candidate_path_base`.

## Unity 实录情绪混音

v18 保留四个主题、每个主题两个聆听地点。渲染器先选地点，再取该地点的连续实录和可能在这里听到的事件。Scaper 用背景、前景及事件时间和相对声级的概率规格生成带注释的场景。本工作借用这种编排方法，加入路线效价、唤醒度和视觉绑定。地点组合、声级及间隔是本项目的设计参数。原始实录里有时已经包含远处车声、鸟声或人群声；时间线上有独立标签的是额外混入的前景录音。[Scaper 原论文](https://sinc-lab.com/files/salamon2017scaper.pdf) · [实地公园中混入自然声的听者实验](https://biblio.ugent.be/publication/8630672)

| 主题 | 聆听地点 | 连续实录数 | 可叠加的事件举例 |
| --- | --- | ---: | --- |
| 海岸 | 内湾泊岸 / 外海潮线 | 1 / 2 | 内湾的船离岸、近处水声 / 开阔海岸的潮浪 |
| 林地 | 林间小径 / 溪畔湿地 | 2 / 2 | 树枝、鸟和脚步 / 蛙、虫和溪流 |
| 街道 | 沿街车道 / 临街步道 | 2 / 2 | 汽车、摩托车和自行车 / 店门、脚步和街鸽 |
| 车站 | 候车厅 / 轨旁站台 | 1 / 2 | 售货机、硬币和门 / 列车和站台脚步 |

**四套原始评分，166 段前景录音。** v18 本机研究版含 AAD 68 段、NESSTI 33 段、Naturalistic 25 段、Marcell 40 段，搭配 14 段 Freesound / EigenScape 实录底声。听者评分针对各库原始刺激。清单中的地点、可出现的声源类别和场景匹配分由本项目策展。同一声源可以有多段受评录音，同一段录音也可应用于多个地点。跨地点统计时按录音 ID 去重。[地点底声和前景索引](unity-scene-sources.json) · [AAD 地点清单](aad-site-foreground.json) · [NESSTI 与 Naturalistic 地点清单](natural-site-foreground.json) · [Marcell 地点清单](marcell-site-foreground.json)

在仓库根目录运行以下 PowerShell 命令。先按交接说明准备 Emo-Soundscapes 参考地图、NESSTI、Naturalistic 与底声缓存。AAD 和 Marcell 的恢复脚本校验下载的发布文件与原始 WAV。Marcell 录音仅限非营利科学及临床调查，使用时署名原作者，禁止将录音汇编后重新发布为测验或音效集合。原始包与派生 PCM 均保存在本机。[完整重建步骤](../../HANDOFF.md#换电脑恢复) · [Marcell 原作者条款](https://web.archive.org/web/20100611065607/http://marcellm.people.cofc.edu/confrontation%20sound%20naming/confront.htm)

```powershell
python -m pip install numpy scipy soundfile
$data = (Resolve-Path ../AffectRouteData).Path
python -m Training.va_curve.fetch_aad_foreground --data-root $data
python -m Training.va_curve.marcell_foreground --data-root $data
python -m Training.va_curve.prepare_unity_layered --data-root $data --with-marcell
```

控制台会报告资源数量。完整研究版生成的 24 kHz 单声道 PCM 位于 `Assets/Resources/AffectToolkit/Layered/`，桌面及 PCVR 构建写入 `Builds/ResearchLocal/`。只需前三个前景库时，可在干净工作副本中省略 Marcell 下载步骤和 `--with-marcell`，得到 126 段候选。

**路线如何影响声音。** 唤醒度决定底声的慢速声级变化。取 Emo-Soundscapes 声级曲线相对中性点偏移量的 60%，限制在 ±7 dB，混入 12% 有界参考包络并平滑变化。底材保留录音自身的呼吸与起伏。触觉沿用原参考包络和 64 Hz 载波。林地的底声目标及最终音频各下调 2 dB，底轨在混音平衡后再衰减 3 dB。原风吹枝叶录音另用约 950 Hz 的高架滤波压低强叶风，最大 8 dB。导出记录所用的底声、切入时刻、源网址和署名。

**路线如何选事件。** 在当前地点允许的前景中，按候选时刻的目标效价、原素材听者评分、场景匹配分、尖锐度和可选的背景频带匹配检索。原有前景保留低激活筛选。新增带地点标注的实录保留各自的激活评分，允许纳入有真实评分的高激活负效价声音。效价只参与选声，前景电平由研究者单独设置。

**量表方向。** NESSTI 的 1–9 评分以低分表示愉快，统一效价为 `(5 − V) / 4`。Marcell 的 2026 年评分以高分表示愉快，统一效价为 `(V − 5) / 4`。AAD 的 0–1 和 Naturalistic 的 0–10 评分均为高分较正，分别用 `2V − 1` 和 `(V − 5) / 5` 换算。Naturalistic 的第二维衡量惊吓程度，其余三库记录唤醒度。Marcell 研究的效价问声音让本人多愉快，唤醒题问声音听起来多舒缓或兴奋。源分数、量表和数据集保存在录音目录。每段混入底声、调整音量后，整段体验的实际效价和变化方向需由参与者另行评分。[NESSTI](https://doi.org/10.1371/journal.pone.0073382) · [Naturalistic](https://doi.org/10.1038/s41597-026-08034-0) · [AAD](https://doi.org/10.5281/zenodo.18922642) · [Marcell 录音的听者评分](https://doi.org/10.1371/journal.pone.0356295)

渲染器以路线总时长的 15%、三分之一（默认）或 50% 为前景时长预算，关可用作纯背景对照。每次按当前 A、B 及途经点重新比较多种排程，结合完整片段的时长、事件所在时刻的路线效价、地点相容性和近期同族声音来选取组合。前景原片段互不重叠。时长预算按直接录音时间计算，额外的反射尾音不计入。素材有自然起止，实际占时会与目标略有差异。跨区间借用、目标超出本地素材效价范围或某段的目标与素材效价相差超过 0.15 时，事件记为 `approximateValence`。素材不足时仍使用可容纳的同地点录音。导出的 `layeredForegroundCoverage` 记录目标与实际秒数、占比和近似匹配数。

**效价分库与重复。** 在每个聆听地点按原素材评分划分五个子库，区间为 `[−1, −0.6)`、`[−0.6, −0.2)`、`[−0.2, +0.2)`、`[+0.2, +0.6)` 和 `[+0.6, +1]`。这些是创作参数。排程在事件中点查询路线的效价，优先选本区间，并在区间内按连续评分误差、场景与背景相容性排序。跨区时保留地点约束。整条路线累计的重复次数、前后是否同一段录音、同类声音的间隔和完整录音时长都参与比较。导出记录 `siteValencePools`、`targetValenceBand`、`sourceValenceBand` 和 `valenceBandFallbackReason`。在工作台点击「效价分库」可核对各个区间的实录数量及内容。 本机研究版仍有较稀薄的区间。例如外海潮线的强负和强正各一段，两个街道地点、候车厅和轨旁站台的强正也各一段。固定地点且选用该区间时，换种子仍会遇到同一段录音。

**混音与视觉。** 研究者单独设置前景音量修整 `layeredForegroundLevelDb`（−12 至 +6 dB，默认 0）。该值应用于每段的混音基准，效价只用于选声与匹配误差报告。开放滨岸的早期反射弱，候车厅的早期反射较强。三频带底声让位、前景短时限幅与慢速共享增益控制掩蔽和突出的峰值。地点、录音身份、实际起止和每 20 毫秒的事件强弱供场景确定常驻声源及其动作。控制量及数字声级均是刺激元数据。[三频带掩蔽控制所参照的均衡研究](https://aes.org/publications/elibrary/elibrary-page/?id=17637)

**随机性与复现。** 在同版本、素材包和输入下，同一种子重现地点、底声录音与切入点、前景时序、选材和双轨。工作台「新种子生成」在完整地点素材包中切换到本主题另一地点，两地的背景录音集合彼此分开。手工指定的任意两个整数可能选中同一地点、同一底声或同一声源类别。前景关闭时只留下地点实录；目标条件相同的试次可以共享同一触觉轨。CLI 支持 `-route-model layered`、`-route-seed`、`-route-foreground-coverage 15|33|50|off`、`-route-foreground-level-db`，以及关闭背景频带匹配的 `-route-scene-only-foreground`。

在装有录音包的 Unity 项目副本中执行 `-batchmode -quit -executeMethod AffectRoute.Editor.LayeredCoverageSmoke.Run` 可验证八处地点的三档占时、独立响度、反转 A/B 和修改途经点后的选声。另用独立 Unity 项目副本运行 `-batchmode -nographics -quit -projectPath <项目副本> -executeMethod AffectRoute.Editor.LayeredSeedSmoke.Run -logFile <日志>`。检查生成四个主题 × 四个固定种子的 60 秒音轨，记录底声录音 ID、前景录音列表和浮点 PCM 哈希，并验证重生成、前景关闭、单事件移除及极端目标。通过标记为 `LAYERED_SEED_SMOKE PASS`。这些检查回答“刺激文件是否不同、是否能重建”。能否听出地点、觉得自然或感受到目标情绪，需要用最终刺激开展听辨或体验研究。
