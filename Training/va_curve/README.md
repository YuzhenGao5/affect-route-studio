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

从已准备好的 `AffectRouteData` 装配本地资源。每个场景固定一段单一主声源的底材。月下海岸用岸边水浪，山间林地用风吹枝叶，街道用远处车流，车站用持续通风声。前景共享库包含 35 段听者评分素材，其中 NESSTI 13 段、Naturalistic Sound Dataset 8 段、Affective Audio Dataset（AAD）14 段。脚本还把 Emo-Soundscapes 的唤醒度标定和通过留出检验的 RMS 包络转换为 Unity 数据。[素材来源及校验值](unity-scene-sources.json)

```powershell
python -m pip install numpy scipy
python -m Training.va_curve.prepare_unity_layered --data-root ../AffectRouteData
```

音频和目录由本机生成到 `Assets/Resources/AffectToolkit/Layered`。若数据存放在其他位置，用 `--data-root` 指定目录。四段底声来自 Freesound 的 CC0 录音，由公开预览解码为 WAV 后存放在 `Single-Source-Beds-1129`。清单保留作者、源链接、裁切位置和校验值。林地使用 Anya_Media 的风吹枝叶实录第 86–118 秒。AAD 官方 `AAD Sounds.zip` 中 `AAD Sounds/<ID>.wav` 的前缀目录在解包时去掉，选中的 WAV 放到 `Affective-Audio-Dataset-18922642/shortlist-audio`，`AAD Full Dataset rev1.csv` 放到其上一级。Naturalistic 直接读取本地 `Sounds.zip`，按原 ID 关联作者清理后的均值表和原始素材署名。AAD 录音源自 BBC，当前资源包用于本地非商业研究，原始音频和生成的 PCM 保留在本地。[AAD 官方发布](https://doi.org/10.5281/zenodo.18922642) · [BBC 音效条款](https://sound-effects.bbcrewind.co.uk/licensing) · [Naturalistic 官方发布](https://osf.io/7wqnm/)

素材包使用 24 kHz 单声道 PCM。打包时对底声做 25 Hz 低频清理和整段增益。Unity 保留一部分短时响度起伏，再平滑施加路线包络。播放和 WAV 导出使用素材包的采样率，已有 16 kHz 素材包仍可加载。

实录底材以连续的主声源为选择标准，裁切时用自动声音分类辅助排查鸟鸣、人声和突兀事件。底声强弱跟随唤醒度，鸟叫、脚步、门响和列车进出等事件由前景层按效价选取。林地启用柔和包络，保留参考包络对声级基线的 15% 调制，平滑后将混音目标下调 2 dB，并用 0.7 秒的开头淡入。峰值处理完成后再对林地音频做 2 dB 输出衰减。触觉目标仍采用原参考包络。减轻声级的快速起伏可以缓和听到的颤动，具体参数是本工具的工程设置。[振幅调制与波动感知实验](https://pubmed.ncbi.nlm.nih.gov/7142033/)

林地还对放大的叶风做电平相关的音色补偿。以中性唤醒度的底声目标为参考，增益较高时，通过转折频率约 950 Hz 的高架滤波器平滑压低中高频，最大衰减 8 dB，安静段逐渐恢复。高频增益经过平滑和采样间插值，前景选材和前景渲染在这一步之前完成。共享声级校正在削高频时可额外补回最多 0.75 dB，两轨一起调整以维持相对电平。`layeredBedHighShelfDb` 记录每个控制帧的高架设定，实际频带电平差可从同音量 WAV 测得。频点和衰减量是针对叶风试听和测量的工程设置。[连续增益自动化](https://www.w3.org/TR/webaudio/#dom-audioparam-linearramptovalueattime)

林地自然风在两轨共享校正后另外降低 3 dB，因此响度校正不会把这段衰减追回来。前景继续使用共享增益和自己的短时限幅。林地降低底声后，100 毫秒窗的前景相对电平上限为 +4 dB，其他场景采用 +2 dB。`layeredBedMixTrimDb` 记录这项底声设置，导出的底声及混音声级参考值也按新的底声基准标定。

进入 Unity Play Mode，切换到「实录情绪混音」，选场景和路线后生成。素材先按场景和各数据集的评分门槛筛选。NESSTI 和 AAD 采用不高于量表中点的唤醒度，Naturalistic 采用不高于 5/10 的惊吓程度。导出保留评分来源和测量类型。素材效价用各自量表的端点和中点换算到 −1 至 +1，当前还没有对三个数据集做共同听感标定。选材比较当时的目标效价、人工场景匹配分和尖锐声标签。默认开启的「按背景选音源」也比较前景与事件附近 800 毫秒底声的频带能量比例。开关切换会用当前种子重新生成。

月下海岸有 6 个候选，包括海浪、拍岸水声、水泡和小艇。山间林地有 14 个，包括溪流、蛙声、树木声、脚步、鸽声和较密的知更鸟鸣。街道有 10 个，包括门响、脚步、鸽子、骑行和经过的车辆。车站有 9 个，包括列车、门响、脚步、投币和售货机。每个场景应用相同的 0.06 评分淡化距离，距离素材评分或场景实际评分边缘越远，前景越轻。评分覆盖不足时保留按唤醒度渲染的底声。

「前景密度」可选「关」「稀」「标准」「密」「更密」，每 30 秒分别安排 0、2、4、6、8 个候选时点，按路线总时长换算为整数。默认「标准」采用每 30 秒 4 个候选时点，以交通音景实验中每 30 秒 2–6 次鸟鸣的试验范围作为起点。「更密」为需要更多出现机会的路线提供选择。各场景的密度仍需试听标定。[Hao 等，2016](https://discovery.ucl.ac.uk/id/eprint/10043937/1/1.4960570.pdf)

种子会错开候选时刻，每次都按当时的目标效价、场景和背景找素材。同一录音的短声需间隔 12–18 秒，持续声需间隔 16–24 秒。「更密」在最匹配候选处于等待时段时，可从当前场景选另一段效价误差不超过 0.06 的素材。找不到符合条件的素材时就让底声接着播放，因此实际出现次数可能低于候选数。调整密度会保留当前种子并重新生成。「关」可试听只含唤醒度底声的版本。`route.json` 记录密度、候选次数、实际前景的时刻和评分，以及效价覆盖不足或为避免重复而留空的时点。

开启 Unity 或点击「新种子生成」时从系统随机源取种子。种子决定固定底声的循环起点、候选前景时刻的偏移、相近候选中的加权选材、重现间隔和持续音颗粒的取样位置。「同种子生成」在同一版素材包和设置下重现选材和波形。Unity 播放器接受 `-route-model layered`、`-route-seed`、`-route-foreground-density off|sparse|standard|dense|extra-dense` 和关闭底声匹配的 `-route-scene-only-foreground`。

底声先按唤醒度生成 RMS 包络。短声带淡入、淡出和轻尾音，持续声交叠接续。混音将两条音轨分成三个宽频带，前景和底声的能量重叠时，平滑压低底声中最可能掩蔽前景的频带，单频带最多 2.5 dB。再用 100 毫秒窗限制前景过强的短时相对电平，给底声和前景一起施加缓慢的增益校正，使完整混音靠近 600 毫秒窗内的唤醒度 RMS 目标。声景研究支持按背景调整相对电平，听觉实验支持用均衡缓解频谱掩蔽。频带、限幅和淡化参数为本工具的工程设置，听感仍需对最终音频做试听评估。[音景相对电平实验](https://discovery.ucl.ac.uk/id/eprint/10090058/) · [频谱掩蔽与均衡](https://aes.org/publications/elibrary/elibrary-page/?id=17637)

通过效价覆盖筛选的事件若与目标相差不超过 0.045，覆盖淡化至少保留 82% 的基准振幅，误差从 0.045 增到 0.060 时平滑撤掉这项补偿。对于近匹配，混音再比较前景主要频带中有声的 100 毫秒窗与同频段底声，可按需小幅抬前景，普通素材最多 4.5 dB，尖锐素材最多 2 dB。声音是否可辨认也受其他声源的频谱和时间结构影响。这些工程门槛用于避免前景被早段较强的底声淹没。[短时信号与背景掩蔽实验](https://pubmed.ncbi.nlm.nih.gov/8064013/)

`route.json` 记录素材、背景匹配分、效价误差、混音目标、实测电平、分频底声增益和前景限幅。事件的 `valenceCoverageGain` 是选材覆盖度，`presentationCoverageGain` 和 `audibilityBoostDb` 分别记录实际采用的覆盖增益和频段电平补偿。`bedGainDb` 是共享宽频增益与底声衰减的合计，`foregroundGainDb` 是共享宽频增益与前景限幅的合计。`bedRms100Ms` 和 `foregroundRms100Ms` 用于核对混合前的最终两轨短时电平。
