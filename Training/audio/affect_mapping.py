"""Fit and validate an independent NESSTI acoustic-feature-to-VA model."""

import argparse
from collections import Counter
from dataclasses import dataclass
import io
import json
import math
from pathlib import Path
import tempfile
import wave
import zipfile

import numpy as np
from scipy.signal import resample_poly

if __package__:
    from .nessti_rating_ceiling import estimate_ceiling
    from .train import ARCHIVE_HASH, ARCHIVE_URL, fetch, rating_rows
else:
    from nessti_rating_ceiling import estimate_ceiling
    from train import ARCHIVE_HASH, ARCHIVE_URL, fetch, rating_rows


ANALYSIS_RATE = 16000
RMS_FLOOR = 1e-6
FFT_FRAMES = 512
FFT_HOP = 256
MODULATION_FRAMES = ANALYSIS_RATE // 50
LOW_BAND = (100, 2000)
HIGH_BAND = (2000, 7500)
FEATURE_NAMES = ("level_dbfs", "brightness_db", "modulation_db", "spectral_flux")
AXES = ("valence", "arousal")
RIDGE = 8.0
FOLD_SEED = 53
BOOTSTRAP_SEED = 9471
BOOTSTRAP_REPLICATES = 1000
AROUSAL_R_THRESHOLD = .6
STUDY_URL = "https://pmc.ncbi.nlm.nih.gov/articles/PMC3762767/"


def extract_features(samples, sample_rate):
    """Return features in FEATURE_NAMES order for mono or frame-major stereo PCM.

    Integer samples are converted to full-scale units. Float samples already use
    these units, with 1.0 denoting digital full scale. Analyze the complete input.
    """
    signal = np.asarray(samples)
    if signal.ndim == 1:
        signal = signal[:, None]
    if signal.ndim != 2 or signal.shape[1] not in (1, 2):
        raise ValueError("Expected mono (frames,) or frame-major mono/stereo (frames, channels)")
    if (not isinstance(sample_rate, (int, np.integer)) or sample_rate < ANALYSIS_RATE
            or len(signal) * 10 < sample_rate):
        raise ValueError("Supply at least 100 ms of audio sampled at 16 kHz or higher")
    if signal.dtype.kind in "iu":
        limits = np.iinfo(signal.dtype)
        midpoint = (limits.max + 1) // 2 if signal.dtype.kind == "u" else 0
        full_scale = midpoint if midpoint else -limits.min
        signal = (signal.astype(np.float64) - midpoint) / full_scale
    elif signal.dtype.kind == "f":
        signal = signal.astype(np.float64)
    else:
        raise ValueError("Expected integer PCM or floating-point full-scale samples")
    if not np.isfinite(signal).all():
        raise ValueError("Audio contains nonfinite samples")

    signal -= signal.mean(axis=0)
    if sample_rate != ANALYSIS_RATE:
        divisor = math.gcd(sample_rate, ANALYSIS_RATE)
        signal = resample_poly(signal, ANALYSIS_RATE // divisor, sample_rate // divisor, axis=0)
    level = 20 * np.log10(max(RMS_FLOOR, np.sqrt(np.mean(signal ** 2))))

    frames = np.lib.stride_tricks.sliding_window_view(signal, FFT_FRAMES, axis=0)[::FFT_HOP]
    spectra = np.fft.rfft(frames * np.hanning(FFT_FRAMES), axis=-1)
    power = (np.abs(spectra) ** 2).mean(axis=1)
    freq = np.fft.rfftfreq(FFT_FRAMES, 1 / ANALYSIS_RATE)
    mean_power = power.mean(axis=0)
    low = mean_power[(freq >= LOW_BAND[0]) & (freq < LOW_BAND[1])].sum()
    high = mean_power[(freq >= HIGH_BAND[0]) & (freq < HIGH_BAND[1])].sum()
    power_floor = max(np.finfo(float).tiny, (low + high) * 1e-12)
    brightness = 10 * np.log10(max(high, power_floor) / max(low, power_floor))

    count = len(signal) // MODULATION_FRAMES
    rms_frames = signal[:count * MODULATION_FRAMES].reshape(count, MODULATION_FRAMES, -1)
    rms = np.sqrt(np.mean(rms_frames ** 2, axis=(1, 2)))
    low_level, high_level = np.quantile(rms, [.10, .90])
    modulation_floor = max(RMS_FLOOR, .01 * high_level)
    modulation = 20 * np.log10(max(modulation_floor, high_level) / max(modulation_floor, low_level))

    magnitude = np.sqrt(power)
    magnitude /= np.maximum(magnitude.sum(axis=1, keepdims=True), np.finfo(float).tiny)
    flux = .5 * np.abs(np.diff(magnitude, axis=0)).sum(axis=1).mean()
    return np.array([level, brightness, modulation, flux])


def read_dataset(path):
    names, features, ratings, waveform_stats = [], [], [], []
    with zipfile.ZipFile(path) as archive:
        for name, rating in rating_rows(archive.read("NESSTI/NESSTI_data_norms.xlsx")):
            with wave.open(io.BytesIO(archive.read(f"NESSTI/{name}.wav"))) as clip:
                if clip.getnchannels() != 1 or clip.getsampwidth() != 2:
                    raise ValueError(f"Unexpected NESSTI PCM format for {name}")
                rate = clip.getframerate()
                samples = np.frombuffer(clip.readframes(clip.getnframes()), "<i2")
            features.append(extract_features(samples, rate))
            peak = max(RMS_FLOOR, np.abs(samples.astype(np.float64)).max() / 32768)
            waveform_stats.append({"sample_rate": rate, "seconds": len(samples) / rate,
                                   "peak_dbfs": float(20 * np.log10(peak))})
            names.append(name)
            ratings.append(rating)
    if len(names) != 110 or len(set(names)) != len(names):
        raise ValueError("Expected exactly 110 distinct NESSTI clips")
    return names, np.array(features), np.array(ratings), waveform_stats


@dataclass(frozen=True)
class RidgeModel:
    mean: np.ndarray
    scale: np.ndarray
    intercept: np.ndarray
    slopes: np.ndarray

    def predict(self, features):
        return self.intercept + ((features - self.mean) / self.scale) @ self.slopes


def fit(features, ratings):
    mean = features.mean(axis=0)
    scale = features.std(axis=0).clip(1e-8)
    standardized = (features - mean) / scale
    intercept = ratings.mean(axis=0)
    penalty = RIDGE * np.eye(features.shape[1])
    slopes = np.linalg.solve(standardized.T @ standardized + penalty,
                             standardized.T @ (ratings - intercept))
    return RidgeModel(mean, scale, intercept, slopes)


def pearson(x, y):
    x = x - x.mean()
    y = y - y.mean()
    norm = np.linalg.norm(x) * np.linalg.norm(y)
    return float(np.clip(x @ y / norm, -1, 1)) if norm > 1e-15 else None


def metrics(labels, predictions, has_predictors):
    errors = predictions - labels
    return {
        "pearson_r": pearson(labels, predictions) if has_predictors else None,
        "mae": float(np.mean(np.abs(errors))),
        "rmse": float(np.sqrt(np.mean(errors ** 2))),
        "r_squared": float(1 - (errors @ errors) / np.sum((labels - labels.mean()) ** 2)),
    }


def validate(features, ratings, folds):
    indices = np.arange(len(ratings))
    predictions = {name: np.empty_like(ratings) for name in ("full", "level_only", "intercept_only")}
    for test in folds:
        train = np.setdiff1d(indices, test)
        for name, inputs in (("full", features), ("level_only", features[:, :1])):
            model = fit(inputs[train], ratings[train])
            predictions[name][test] = model.predict(inputs[test])
        predictions["intercept_only"][test] = ratings[train].mean(axis=0)
    scores = {
        name: {axis: metrics(ratings[:, i], values[:, i], name != "intercept_only")
               for i, axis in enumerate(AXES)}
        for name, values in predictions.items()
    }
    return scores, predictions


def interval(samples):
    return np.quantile(samples, [.025, .975], axis=0).tolist()


def bootstrap(features, ratings, model, oof):
    rng = np.random.default_rng(BOOTSTRAP_SEED)
    slopes = np.empty((BOOTSTRAP_REPLICATES, len(FEATURE_NAMES), len(AXES)))
    correlations = {scheme: [[] for _ in AXES] for scheme in oof}
    paired_errors = {
        scheme: {name: np.abs(predictions["full"] - ratings) - np.abs(values - ratings)
                 for name, values in predictions.items() if name != "full"}
        for scheme, predictions in oof.items()
    }
    mae_deltas = {scheme: {name: np.empty((BOOTSTRAP_REPLICATES, len(AXES))) for name in errors}
                  for scheme, errors in paired_errors.items()}
    for i in range(BOOTSTRAP_REPLICATES):
        pick = rng.integers(0, len(ratings), len(ratings))
        sampled = fit(features[pick], ratings[pick])
        slopes[i] = sampled.slopes * (model.scale / sampled.scale)[:, None]
        for scheme, predictions in oof.items():
            for axis in range(len(AXES)):
                value = pearson(ratings[pick, axis], predictions["full"][pick, axis])
                if value is not None:
                    correlations[scheme][axis].append(value)
            for name, errors in paired_errors[scheme].items():
                mae_deltas[scheme][name][i] = errors[pick].mean(axis=0)
    coefficients = {}
    for j, axis in enumerate(AXES):
        coefficients[axis] = {}
        for i, name in enumerate(FEATURE_NAMES):
            values = slopes[:, i, j]
            bounds = interval(values)
            sign = "positive" if bounds[0] > 0 else "negative" if bounds[1] < 0 else "uncertain"
            coefficients[axis][name] = {
                "slope": float(model.slopes[i, j]),
                "ci95": bounds,
                "positive_fraction": float(np.mean(values > 0)),
                "negative_fraction": float(np.mean(values < 0)),
                "zero_fraction": float(np.mean(values == 0)),
                "sign": sign,
            }
    return {
        "replicates": BOOTSTRAP_REPLICATES,
        "seed": BOOTSTRAP_SEED,
        "method": "Percentile pairs bootstrap over clips, refitting the scaler and ridge model on each sample. "
                  "Slopes are converted to full-data feature SD units. OOF CIs separately resample existing "
                  "held-out prediction/label pairs and are conditional on those predictions.",
        "coefficients": coefficients,
        "oof_pearson_r_ci95": {
            scheme: {axis: interval(values) if values else None for axis, values in zip(AXES, per_axis)}
            for scheme, per_axis in correlations.items()
        },
        "paired_oof_mae_full_minus_baseline": {
            scheme: {name: {axis: {"delta": float(paired_errors[scheme][name][:, j].mean()),
                                   "ci95": interval(values[:, j])}
                            for j, axis in enumerate(AXES)}
                     for name, values in baselines.items()}
            for scheme, baselines in mae_deltas.items()
        },
    }


def summarize(values):
    return {
        "min": float(np.min(values)), "max": float(np.max(values)),
        "median": float(np.median(values)), "sd": float(np.std(values, ddof=1)),
        "p05": float(np.quantile(values, .05)), "p95": float(np.quantile(values, .95)),
    }


def write_json(path, data):
    path.parent.mkdir(parents=True, exist_ok=True)
    staged = None
    try:
        with tempfile.NamedTemporaryFile(mode="w", encoding="utf-8", newline="\n",
                                         dir=path.parent, delete=False) as temporary:
            staged = Path(temporary.name)
            json.dump(data, temporary, indent=2, allow_nan=False)
            temporary.write("\n")
        staged.replace(path)
    finally:
        if staged is not None:
            staged.unlink(missing_ok=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--cache", type=Path, required=True, help="Directory containing NESSTI.zip")
    parser.add_argument("--output", type=Path, required=True, help="Destination for fitted model JSON")
    parser.add_argument("--report", type=Path, required=True, help="Destination for validation report JSON")
    parser.add_argument("--study-sd", type=Path, help="Official NESSTI Table S3 DOCX for a label-noise estimate")
    args = parser.parse_args()
    if args.output.resolve() == args.report.resolve():
        parser.error("--output and --report must name different files")
    inputs = [(args.cache / "NESSTI.zip").resolve()]
    if args.study_sd is not None:
        inputs.append(args.study_sd.resolve())
    if any(path in inputs for path in (args.output.resolve(), args.report.resolve())):
        parser.error("Output paths cannot overwrite a NESSTI input file")

    archive = fetch(args.cache)
    names, features, ratings, waveform_stats = read_dataset(archive)
    model = fit(features, ratings)
    schemes = {
        "five_fold": np.array_split(np.random.default_rng(FOLD_SEED).permutation(len(names)), 5),
        "leave_one_clip_out": np.arange(len(names)).reshape(-1, 1),
    }
    validation = {}
    oof = {}
    for scheme, folds in schemes.items():
        scores, predictions = validate(features, ratings, folds)
        oof[scheme] = predictions
        validation[scheme] = {"metrics": scores,
                              "held_out_clips": [[names[i] for i in test] for test in folds],
                              "predictions": {name: values.tolist() for name, values in predictions.items()}}

    feature_definitions = {
        "analysis_sample_rate": ANALYSIS_RATE,
        "analysis_input": "Complete segment, channel-wise DC removal and polyphase resampling. Stereo energy "
                          "and spectral power are averaged across channels before computing features.",
        "level_dbfs": "20 log10(max(1e-6, RMS)); RMS pools all frames and channels in signed full-scale units. "
                      "This is digital level, distinct from sample peak and from listening SPL.",
        "brightness_db": {"calculation": "10 log10(high-band power / low-band power). "
                                            "Bands include the lower edge and exclude the upper edge. "
                                            "Mean Hann-window FFT power, pooled across frames and channels. "
                                            "Power floor 1e-12 of the sum of both bands.",
                          "high_hz": list(HIGH_BAND), "low_hz": list(LOW_BAND),
                          "window_ms": 32, "hop_ms": 16},
        "modulation_db": "20 log10(P90/P10) of consecutive 20 ms RMS bins, with a floor of 1% of P90 "
                         "or 1e-6, whichever is higher.",
        "spectral_flux": "Mean half-L1 difference between successive L1-normalized FFT magnitude frames "
                         "using the same Hann windows as brightness. Channels are pooled in power first.",
    }
    provenance = {"dataset": "NESSTI", "archive_url": ARCHIVE_URL, "archive_sha256": ARCHIVE_HASH,
                  "study_url": STUDY_URL, "samples": len(names),
                  "rating_scope": "Study 1 group means for complete original clips",
                  "rating_conversion": "(5 - rating) / 4, so larger is more pleasant or more aroused"}
    parameters = {
        "schema_version": 1,
        "provenance": provenance,
        "feature_names": list(FEATURE_NAMES),
        "feature_definitions": feature_definitions,
        "feature_bounds": {name: summarize(features[:, i]) for i, name in enumerate(FEATURE_NAMES)},
        "scaler": {"mean": model.mean.tolist(), "scale": model.scale.tolist()},
        "ridge": RIDGE,
        "coefficients": {axis: {"intercept": float(model.intercept[i]), "slopes": model.slopes[:, i].tolist()}
                         for i, axis in enumerate(AXES)},
        "calibration": {axis: {"min": float(ratings[:, i].min()), "max": float(ratings[:, i].max())}
                        for i, axis in enumerate(AXES)},
        "prediction": "Raw linear association: intercept + dot(slopes, (features - mean) / scale). "
                      "Feature and rating bounds report observed training support, with no automatic clipping.",
    }
    passed = {}
    for scheme, results in validation.items():
        correlation = results["metrics"]["full"]["arousal"]["pearson_r"]
        passed[scheme] = {"pearson_r": correlation, "passed": correlation is not None and
                                                             correlation >= AROUSAL_R_THRESHOLD}
    observed_levels = features[:, 0]
    peaks = np.array([row["peak_dbfs"] for row in waveform_stats])
    report = {
        "schema_version": 1,
        "provenance": provenance,
        "feature_names": list(FEATURE_NAMES),
        "feature_definitions": feature_definitions,
        "ridge": RIDGE,
        "five_fold_seed": FOLD_SEED,
        "validation_notes": "All test clips are unseen by the fitted coefficients and scaler. The ridge "
                            "penalty and feature set are fixed. The intercept-only baseline predicts one "
                            "constant per training fold; Pearson r is omitted because pooling slightly "
                            "different fold means can create artificial anticorrelation.",
        "validation": validation,
        "bootstrap": bootstrap(features, ratings, model, oof),
        "success_criterion": {"axis": "arousal", "metric": "out-of-fold Pearson r", "threshold": AROUSAL_R_THRESHOLD,
                              "schemes": passed, "passed": all(result["passed"] for result in passed.values())},
        "level_audit": {
            "measured_level_dbfs": summarize(observed_levels), "original_sample_peak_dbfs": summarize(peaks),
            "original_sample_peak_definition": "20 log10(max absolute original PCM sample / 32768).",
            "near_full_scale_clip_count": int(np.count_nonzero(peaks >= -.1)),
            "sample_rate_counts": dict(Counter(row["sample_rate"] for row in waveform_stats)),
            "level_label_pearson_r": {axis: pearson(observed_levels, ratings[:, i]) for i, axis in enumerate(AXES)},
            "scope": "Released WAVs only. Near-full-scale peaks are consistent with peak normalization; "
                     "measured RMS values vary. The paper documents duration normalization and Study 1 MP3 "
                     "playback with respondent-adjusted volume. Digital RMS and peak are distinct from "
                     "calibrated SPL. Association across different clips does not establish a causal gain effect.",
        },
        "clips": [{"id": name, "features": features[i].tolist(), "ratings": ratings[i].tolist(), **waveform_stats[i]}
                  for i, name in enumerate(names)],
    }
    if args.study_sd is not None:
        report["label_noise_reference"] = estimate_ceiling(archive, args.study_sd)
    write_json(args.output, parameters)
    write_json(args.report, report)
    for scheme, result in passed.items():
        correlation = result["pearson_r"]
        measured = f"{correlation:.3f}" if correlation is not None else "undefined"
        status = "PASS" if result["passed"] else "FAIL"
        print(f"{scheme}: arousal OOF Pearson r = {measured} ({status}, threshold {AROUSAL_R_THRESHOLD:.2f})")


if __name__ == "__main__":
    main()
