# Haptic response model

The Unity asset contains predicted group ratings for the 42 simple sine and square stimuli in FeelMusic Experiment 1. Each row combines a stimulus ID, oscillator shape, frequency in Hz, relative amplitude, predicted pleasantness, and predicted calm–intense rating. Unity can look up candidates by distance from a requested VA coordinate and synthesize a mono waveform. The source experiment used the calm–intense axis as its measure of arousal.

## Reproduce the trained asset

Run from the Unity project folder with Python 3.12. Example in PowerShell:

```powershell
python -m venv D:/AffectToolkitData/haptic-venv
D:/AffectToolkitData/haptic-venv/Scripts/python.exe -m pip install -r Training/haptic/requirements.txt
D:/AffectToolkitData/haptic-venv/Scripts/python.exe Training/haptic/train.py --cache D:/AffectToolkitData/haptic
```

The script downloads the two official MAT files to the selected cache, verifies their SHA-256 fingerprints, joins stimulus names to individual responses, fits the model, evaluates both holdout schemes, and writes `Assets/Resources/AffectToolkit/haptic_model.json` and `Training/haptic/metrics.json`. An existing valid cache works offline. We tested Python 3.12.10 with the pinned NumPy and SciPy versions.

## Data and fit

Haynes, Lawry, Kent, and Rossiter used a two-dimensional rating window of 700 × 700 pixels. The 42 simple stimuli each lasted 1.5 seconds and crossed seven frequencies, three amplitudes, and two oscillator shapes. These were the conditions matching the toolkit's waveforms. The selection uses the archived stimulus type field. The other entries in the MAT file are modulated stimuli. The asset maps the original amplitude ratios 2:3:4 to 0.5, 0.75, and 1.0. They are relative digital sample peaks. [FeelMusic paper, section 2.1](https://www.mdpi.com/2414-4088/5/6/29) · [Bristol dataset](https://doi.org/10.5523/bris.1vj7fcw8m7gzl2uo35fsb3l4zn) · [File description](https://data.bris.ac.uk/datasets/1vj7fcw8m7gzl2uo35fsb3l4zn/README.txt)

We mapped x to `x / 350 − 1` and y to `1 − y / 350`. One paired rating had an x coordinate of 843 and fell outside the advertised window. That left 839 valid rating pairs across 20 participants. We fit two ridge regressions to equally weighted stimulus means with a fixed penalty of 1 and an unpenalized intercept. The regressors use centered log-frequency, its square, centered amplitude, shape, and pairwise interactions. The asset compiles the predictions at the measured parameter settings, so playback has no Python dependency.

## Offline validation

Mean absolute error on the normalized scale from −1 to +1, lower is better. Each baseline predicts the mean of the training conditions in the same fold.

| Target and holdout | Pleasantness | Baseline | Calm–intense | Baseline |
|---|---:|---:|---:|---:|
| Mean response to one unseen stimulus, 42 folds | 0.079 | 0.181 | 0.113 | 0.466 |
| Individual response of one unseen participant, 20 folds | 0.458 | 0.484 | 0.316 | 0.573 |

The leave-one-stimulus-out result measures interpolation within this set of frequencies, amplitudes and shapes. The individual prediction errors show substantial variability, especially for pleasantness. The candidate predictions span roughly −0.47 to +0.33 in pleasantness and −0.82 to +1.00 in calm–intense, with uneven coverage of their joint space. The published ratings concern isolated short stimuli. Emotional responses to a composed route, blended transitions, or a synchronized soundscape require evaluation at the level of that experience.
