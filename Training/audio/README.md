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
