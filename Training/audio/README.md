# NESSTI reference stimuli and soundscape scorer

## Reference selection by felt VA

Each reference is one of the 110 original NESSTI environmental sounds. Each participant rated their own feelings on hearing the complete stimulus. The bank stores the Study 1 group means from `PSNT_mean_S1` (valence) and `ARS_mean_S1` (arousal), converted to the toolkit's −1 to +1 axes with `(5 − rating) / 4`. Both axes have equal units. The bank covers valence **−0.4875 to +0.6700** and arousal **−0.4400 to +0.4475**. Some requested targets lie beyond the recorded responses. The paper describes the Study 1 questionnaire, its use of MP3 playback, and the authors' release of the matching WAV stimuli. [Study methods](https://journals.plos.org/plosone/article?id=10.1371/journal.pone.0073382) · [Source archive](https://data.imaging.org.au/Nessti/)

The bank stores one entry per original sound with a stable ID, the archive member path, its full interval, both ratings, and a 25-point linear RMS envelope extracted from the released WAV. The builder divides all PCM samples into 25 successive bins using integer boundaries, measures RMS in each bin and divides by that stimulus's peak bin value. The exact durations span 0.998571–1.001882 seconds. This retains relative timing within each stimulus. The renderer can transfer that contour onto its longer scene-specific synthesis window. Group ratings describe the original stimulus in the listening study. Newly rendered soundscapes require separate listening measurements.

Run the builder in the same Python environment as the scorer, from the Unity project directory. The builder verifies the authors' archive checksum and requires a one-to-one match between the 110 WAVs and ratings. Unity ships the IDs, ratings and normalized descriptors. The original WAVs remain in the downloaded archive.

```powershell
& D:/AffectToolkitData/audio-venv/Scripts/python.exe Training/audio/build_reference_bank.py --cache D:/AffectToolkitData/nessti
```

[Generated reference bank](../../Assets/Resources/AffectToolkit/reference_bank.json) · [Extraction script](build_reference_bank.py)

## Estimating the selected sound's VA

After choosing a scene-specific audio and vibration pair for a window, the renderer applies a ridge regression to the selected sound's PCM. It records the estimate in `route.json` as `audioVA` for comparison with the requested target and the reference stimulus's measured group means. The estimate is computed once per selected window, after reference retrieval and candidate selection. The regression was trained on the 110 NESSTI environmental sounds and Study 1 self-reports. [Training archive](https://data.imaging.org.au/Nessti/) · [Study questionnaire and methods](https://doi.org/10.1371/journal.pone.0073382)

## Reproduce training

Run from the Unity project folder with Python 3.12. Choose any cache directory with write permission.

```powershell
python -m venv D:/AffectToolkitData/audio-venv
& D:/AffectToolkitData/audio-venv/Scripts/python.exe -m pip install -r Training/audio/requirements.txt
& D:/AffectToolkitData/audio-venv/Scripts/python.exe Training/audio/train.py --cache D:/AffectToolkitData/nessti
```

The script verifies the public archive's SHA-256, matches every sound by name, and writes the refitted Unity weights to `Assets/Resources/AffectToolkit/audio_model.json` and five-fold out-of-fold metrics to `Training/audio/validation.json`. All normalization and fitting for each fold use only its training sounds. A fixed seed assigns each distinct recording to one validation fold. The mean baseline uses the same folds.

## Inference and measured performance

Call `ToolkitAudioModel.Load()` on the Unity main thread. Call `model.Predict(mono, sampleRate)` on finite mono PCM values, sample rate ≥ 8 kHz and at least 25 ms of data. The returned vector contains group-level valence in X and arousal in Y. The predictor centers a window of up to one second, downsamples by bin averaging to 8 kHz, removes DC, and computes amplitude-invariant features for crossings, crest, frame variation, frame flux and six lag differences. Training and runtime use the same formulas.

| Five-fold results on the −1 to +1 label scale | Valence | Arousal |
| --- | ---: | ---: |
| Model MAE | 0.174 | 0.127 |
| Mean baseline MAE | 0.177 | 0.138 |
| Model RMSE | 0.227 | 0.165 |
| Mean baseline RMSE | 0.226 | 0.176 |
| Pearson correlation | 0.055 | 0.300 |

Valence has little predictive signal in held-out NESSTI sounds. Arousal shows a modest association. The table reports performance on the original one-second stimuli. Applying the estimator to synthesized scene textures transfers it to a different audio distribution. Use the exported estimate as a diagnostic when inspecting a rendered window. Actual listener responses to these textures require a separate evaluation.

## Plan an acoustic curve before rendering

`affect_mapping.py` fits a separate ridge model with four features measured from each original NESSTI clip. They are digital RMS level in dBFS, high-to-low frequency energy ratio, amplitude modulation depth, and spectral flux. The report compares the full fit with a training-fold mean and a digital-level-only fit using leave-one-clip-out and five-fold validation. It includes 1,000 bootstrap refits for the coefficient intervals and paired held-out MAE comparisons. The optional Table S3 adds a rough label-noise reference under independent rating errors. [Official Table S3](https://journals.plos.org/plosone/article/file?type=supplementary&id=10.1371/journal.pone.0073382.s003)

Run from the Unity project folder. Set `$data` to the existing external dataset directory and `$calibration` to the approved bed and any existing mix WAVs used for calibration.

```powershell
python -m pip install -r Training/audio/requirements.txt scipy matplotlib
$data = (Resolve-Path ../AffectRouteData).Path
$run = Join-Path $data 'emotion-acoustic-run'
$calibration = @(
    (Join-Path $data 'Coast-Field-Demo-072f2b58/01-continuous-field-bed.wav'),
    (Join-Path $data 'stable-audio-3/examples/two-point-routes/a-to-b-sound.wav')
)
python Training/audio/affect_mapping.py --cache (Join-Path $data 'nessti') `
    --output (Join-Path $run 'mapping.json') --report (Join-Path $run 'validation.json')
python Training/audio/plan_affect_route.py --model (Join-Path $run 'mapping.json') `
    --calibration-wav $calibration --start 0.43 -0.62 --end -0.43 0.74 --duration 20 `
    --output (Join-Path $run 'A-to-B')
python Training/audio/plot_affect_route.py --curve (Join-Path $run 'A-to-B/curve.csv') `
    --output (Join-Path $run 'A-to-B/target-curve.png')
```

Pass `--study-sd` and the downloaded Table S3 DOCX to include the optional estimate. This example uses a nominal gain limit of ±1.55 dB and a rate limit of 1 dB/s. The planner uses a representative one-second profile from the supplied WAVs, clips the requested arousal endpoints to the observed and calibrated range, and uses smoothstep interpolation between those endpoints. The other acoustic features stay at the measured profile values. The CSV includes the original VA targets, feasible and predicted arousal, the planned features, and the level envelope in dB and linear amplitude. The JSON checks provide the gap to requested arousal, feature range coverage, gain calibration, rank correlation, maximum gain slope, time reversal, valence separation, and repeatability.

Range coverage refers to individual NESSTI feature ranges and a scalar gain probe of the selected window. Values outside the calibrated arousal range stay visible in the report. The round-trip and rank checks verify the inverse computation. Validating feature tracking requires measuring the rendered mix. Validating the intended emotion requires listener responses. This workflow runs offline before sound rendering and has no Unity dependency.

## Coastal soundscape ordinal controls

`plan_coast_ordinal.py` converts two VA coordinates into a bed gain envelope, a foreground wave rate, and a foreground attack envelope. It uses the previous NESSTI result (leave-one-clip-out arousal r = 0.230; digital-level-only r = 0.268) as evidence for the direction of the level control. Within-sound experiments on environmental sounds support increasing intensity and tempo as cues to perceived arousal. Using the number of foreground waves and the envelope rise time as controls for this coast scene is an authored design. [Ma and Thompson, 2015](https://doi.org/10.1073/pnas.1515087112)

| Control | A = −1 | A = +1 |
| --- | ---: | ---: |
| Bed gain | −1.55 dB | +1.55 dB |
| Foreground wave rate | 6/min | 24/min |
| Foreground envelope rise | 550 ms | 160 ms |

The anchors stay fixed across routes, so identical arousal values yield identical control values. Smoothstep determines progress between route endpoints. The planner integrates the rate inside a symmetric 1.15 s boundary guard, uses whole events spaced one unit apart on the integrated rate clock, and splits the remaining phase evenly between both ends. Each wave has the planned rise to its anchor and a 1.05 s release. Swapping endpoints reflects the gain, rate, rise and wave anchor times. The individual event envelopes still rise before their peaks and decay afterward. The input valence remains available for other modalities.

```powershell
$data = (Resolve-Path ../AffectRouteData).Path
$plan = Join-Path $data 'coast-ordinal-example'
$bed = Join-Path $data 'Coast-Field-Demo-072f2b58/01-continuous-field-bed.wav'
$effect = Join-Path $data 'stable-audio-3/examples/stable-audio-3-near-wave.wav'
python Training/audio/plan_coast_ordinal.py --start 0.43 -0.62 --end -0.43 0.74 --duration 20 --output $plan
python Training/audio/plot_coast_ordinal.py --curve (Join-Path $plan 'curve.csv') `
    --events (Join-Path $plan 'events.json') --output (Join-Path $plan 'target-curve.png')
python Training/audio/probe_coast_ordinal.py --curve (Join-Path $plan 'curve.csv') `
    --events (Join-Path $plan 'events.json') --bed $bed --foreground $effect --output (Join-Path $plan 'probe.json')
```

`curve.csv` contains the continuous controls, including linear gain coefficients. `events.json` contains the discrete wave windows, rate integration, bounds coverage, and engineering checks. `probe.json` measures feasibility with the existing assets in memory, including peak headroom and acoustic rise compared with the envelope setting. The event rate is a command for the foreground layer. The bed has its own waves. Report coverage within authored controls, acoustic feature tracking, perceived eventfulness and felt arousal as distinct outcomes.

### External cue benchmark

`emo_soundscapes_benchmark.py` uses the official Emo-Soundscapes release to test how the cues predict one perceived-emotion ranking per six-second clip. It evaluates 600 original recordings with held-out Freesound uploader groups. The two temporal predictors measure peaks and rises in a clip's RMS envelope. The test gave arousal Pearson r of 0.812 for digital level alone, 0.864 for four acoustic predictors and 0.864 with the additional envelope predictors. This provides an external check on cue predictability. Scene sensitivity, event audibility and felt arousal need measurements on the coastal stimuli. [Emo-Soundscapes dataset and paper](https://www.metacreation.net/projects/emo-soundscapes)

```powershell
$corpus = Join-Path $data 'emo-soundscapes'
python Training/audio/emo_soundscapes_benchmark.py --archive (Join-Path $corpus 'Emo-Soundscapes.zip') `
    --report (Join-Path $corpus 'validation.json')
```
