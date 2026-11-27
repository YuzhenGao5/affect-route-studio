# Sound and vibration matching

The score estimates how well a short environmental sound and a mono vibration clip go together. Training targets are average human match ratings, rescaled from 0–100 to 0–1. The release contains two reviewers’ original judgments and a final table with one rating per pair.

## Reproduce

Use Python 3.12, Git, and Git LFS. The following commands run from this directory. Choose a data location with roughly 2 GB free for the checkout and its LFS cache.

```powershell
git clone https://huggingface.co/datasets/yinanli1215/Sound2Hap D:/AffectToolkitData/matching/Sound2Hap
git -C D:/AffectToolkitData/matching/Sound2Hap checkout 454d90c564d999a3ccf2446e99028c5d22912931
git -C D:/AffectToolkitData/matching/Sound2Hap lfs pull
python -m venv D:/AffectToolkitData/match-venv
D:/AffectToolkitData/match-venv/Scripts/python -m pip install -r requirements.txt
D:/AffectToolkitData/match-venv/Scripts/python train.py D:/AffectToolkitData/matching/Sound2Hap
```

`train.py` checks the four rated waveforms for each of the 1,000 sounds, evaluates out of fold, then fits a 72-tree shallow boosted regressor to the full dataset. It writes `metrics.json` here and the deployable model to `../../Assets/Resources/AffectToolkit/match_model.json`.

## Features and use

The regressor uses six features per modality, including energy, roughness, zero crossings and envelope dynamics, followed by three cross-modal comparisons of 32 RMS-envelope bins. Candidate algorithm names are excluded from the features. In C#, call `ToolkitMatchModel.Load()` then `Predict(audio, audioRate, vibration, vibrationRate)`. Supply normalized floating-point mono PCM of matching duration, ideally close to the five seconds used during training. When ranking several candidates against the same audio, reuse `ToolkitMatchModel.Describe(audio, rate)` and call the `Predict(ClipFeatures, ClipFeatures)` overload. A higher score favors the pair.

## Interpretation

The five validation folds start with the ESC folds encoded in the filenames. Two source IDs span two of those folds. All takes of each source ID are assigned to its earliest fold, then the run verifies zero source overlap. All four vibrations for a clip stay together. Metrics summarize 4,000 held-out predictions across the five folds. MAE is in original rating points. For selection, the model picks one of the four candidates per sound. The report includes the expected rating under uniform random selection and a method-aware baseline using the training-fold average for each source conversion algorithm.

Across the 874 unique source IDs, the model achieved 19.30 points MAE and the fold-mean predictor achieved 22.17. The selected candidates averaged 62.43 points, compared with 51.91 under random selection and 62.58 when always selecting the source algorithm with the best training-fold mean. The waveform input allows the same interface to score synthesized candidate waveforms.

The public evaluations apply to five-second environmental excerpts and the four source conversion methods. Ranking synthesized coastal soundscapes and new haptic patterns is a transfer application. The score provides a design aid, with limited evidence about agreement across listeners or across a minute-long route.

Yinan Li and Hasti Seifi, *Sound2Hap: Learning Audio-to-Vibrotactile Haptic Generation from Human Ratings*, CHI 2026. The authors distribute the dataset under CC BY-NC 4.0. [Public data and rating tables](https://huggingface.co/datasets/yinanli1215/Sound2Hap/tree/454d90c564d999a3ccf2446e99028c5d22912931) · [Paper](https://doi.org/10.1145/3772318.3790649)
