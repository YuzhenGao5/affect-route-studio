"""Invert a NESSTI ridge model to plan an arousal-controlled gain track before rendering."""

import argparse
import csv
import hashlib
import json
from pathlib import Path

import numpy as np
from scipy.io import wavfile
from scipy.signal import resample_poly
from scipy.stats import spearmanr

from affect_mapping import extract_features


PEAK_CEILING_DBFS = -1.0
TOLERANCE = 1e-8


class Mapping:
    def __init__(self, data):
        self.names = data["feature_names"]
        self.center = np.asarray(data["scaler"]["mean"], dtype=float)
        self.scale = np.asarray(data["scaler"]["scale"], dtype=float)
        bounds = data["feature_bounds"]
        self.lower = np.asarray([bounds[name]["min"] for name in self.names])
        self.upper = np.asarray([bounds[name]["max"] for name in self.names])
        self.level_index = self.names.index("level_dbfs")
        self.brightness_index = self.names.index("brightness_db")
        arousal = data["coefficients"]["arousal"]
        self.weights = np.asarray(arousal["slopes"], dtype=float)
        self.intercept = float(arousal["intercept"])
        labels = data["calibration"]["arousal"]
        self.label_range = [labels["min"], labels["max"]]
        self.gain_coefficient = self.weights[self.level_index] / self.scale[self.level_index]

    def predict_arousal(self, features):
        return self.intercept + ((features - self.center) / self.scale) @ self.weights

    def in_training_box(self, features):
        return (self.lower - TOLERANCE <= features) & (features <= self.upper + TOLERANCE)


def load_pcm(path):
    rate, pcm = wavfile.read(path)
    if np.issubdtype(pcm.dtype, np.unsignedinteger):
        half = (np.iinfo(pcm.dtype).max + 1) / 2
        samples = (pcm.astype(float) - half) / half
    elif np.issubdtype(pcm.dtype, np.signedinteger):
        samples = pcm.astype(float) / -float(np.iinfo(pcm.dtype).min)
    else:
        samples = pcm.astype(float)
    if (samples.ndim not in (1, 2) or (samples.ndim == 2 and samples.shape[1] not in (1, 2))
            or rate < 16000 or len(samples) < rate or not np.isfinite(samples).all()):
        raise ValueError(f"Expected at least one second of finite mono or stereo PCM at 16 kHz or above: {path}")
    return rate, samples


def calibration_window(mapping, recordings):
    """Select a measured in-bounds one-second profile representative of the supplied recordings."""
    windows = []
    input_peak = 0.
    for path in recordings:
        rate, pcm = load_pcm(path)
        input_peak = max(input_peak, float(np.max(np.abs(resample_poly(pcm, 4, 1, axis=0)))))
        for start in range(0, len(pcm) - rate + 1, rate):
            samples = pcm[start : start + rate]
            windows.append((path, rate, start, samples, extract_features(samples, rate)))
    features = np.vstack([window[-1] for window in windows])
    eligible = np.flatnonzero(np.all(mapping.in_training_box(features), axis=1))
    if not len(eligible):
        raise ValueError("No calibration window falls inside all NESSTI feature ranges.")
    median = np.median(features, axis=0)
    distance = np.sum(((features[eligible] - median) / mapping.scale) ** 2, axis=1)
    return windows[eligible[np.argmin(distance)]], len(windows), len(eligible), input_peak


def apply_gain(samples, gain_db):
    return samples * 10 ** (gain_db / 20.)


def measure_capability(mapping, calibration, gain_limit, duration, rate_limit, input_peak):
    path, rate, start, pcm, base = calibration
    level = base[mapping.level_index]
    peak_db = float(20 * np.log10(max(input_peak, 1e-12)))
    headroom = PEAK_CEILING_DBFS - peak_db
    # A smoothstep's maximum derivative is 1.5 × endpoint difference / duration.
    effective_limit = min(gain_limit, rate_limit * duration / 3.)
    low_gain = max(-effective_limit, mapping.lower[mapping.level_index] - level)
    high_gain = min(effective_limit, mapping.upper[mapping.level_index] - level, headroom)
    if low_gain > high_gain or abs(mapping.gain_coefficient) < TOLERANCE:
        raise ValueError("The calibration signal and fitted level coefficient give no usable inverse.")
    base_arousal = float(mapping.predict_arousal(base))
    renderer_range = sorted(base_arousal + mapping.gain_coefficient * np.array([low_gain, high_gain]))
    feasible_range = [max(renderer_range[0], mapping.label_range[0]),
                      min(renderer_range[1], mapping.label_range[1])]
    if feasible_range[0] > feasible_range[1] + TOLERANCE:
        raise ValueError("The calibrated gain range and observed arousal range do not intersect.")

    checks = []
    for gain in np.linspace(low_gain, high_gain, 3):
        measured = extract_features(apply_gain(pcm, gain), rate)
        expected = base.copy()
        expected[mapping.level_index] += gain
        checks.append(float(np.max(np.abs(measured - expected))))
    with path.open("rb") as file:
        digest = hashlib.file_digest(file, "sha256").hexdigest()
    return {
        "calibration_wav": str(path.resolve()),
        "calibration_sha256": digest,
        "calibration_window_seconds": [start / rate, start / rate + 1],
        "baseline_features": dict(zip(mapping.names, base.tolist())),
        "baseline_arousal": base_arousal,
        "gain_db_range": [float(low_gain), float(high_gain)],
        "level_dbfs_range": [float(level + low_gain), float(level + high_gain)],
        "loudest_calibration_recording_peak_dbtp_approximate": peak_db,
        "peak_ceiling_dbtp_approximate": PEAK_CEILING_DBFS,
        "configured_gain_limit_db": gain_limit,
        "gain_rate_limit_db_per_second": rate_limit,
        "gain_calibration_max_feature_error": max(checks),
        "renderer_only_arousal_range": renderer_range,
        "feasible_arousal_range": feasible_range,
    }


def plan_route(mapping, base, capability, start, end, time):
    u = time / time[-1]
    progress = u * u * (3 - 2 * u)
    target = start + progress[:, None] * (end - start)
    # Clip endpoints once, then preserve the original transition shape.
    feasible_ends = np.clip([start[1], end[1]], *capability["feasible_arousal_range"])
    feasible_arousal = feasible_ends[0] + progress * (feasible_ends[1] - feasible_ends[0])
    gain = (feasible_arousal - capability["baseline_arousal"]) / mapping.gain_coefficient
    features = np.tile(base, (len(time), 1))
    features[:, mapping.level_index] += gain
    predicted_arousal = mapping.predict_arousal(features)
    return target, feasible_arousal, predicted_arousal, features, gain


def directional_rho(first, second):
    if np.ptp(first) < TOLERANCE or np.ptp(second) < TOLERANCE:
        return None
    return float(spearmanr(first, second).statistic)


def validate(mapping, base, capability, start, end, time):
    result = plan_route(mapping, base, capability, start, end, time)
    target, feasible, predicted, features, gain = result
    reverse = plan_route(mapping, base, capability, end, start, time)
    changed_valence = plan_route(mapping, base, capability, start * [-1, 1], end * [-1, 1], time)
    repeated = plan_route(mapping, base, capability, start, end, time)
    arousal = target[:, 1]
    low_a, high_a = capability["feasible_arousal_range"]
    low_gain, high_gain = capability["gain_db_range"]
    training_coverage = np.mean(mapping.in_training_box(features), axis=0)
    roundtrip = float(np.max(np.abs(feasible - predicted)))
    gain_rate = float(np.max(np.abs(np.diff(gain) / np.diff(time))))
    reversal = float(np.max(np.abs(features - reverse[3][::-1])))
    rho = directional_rho(arousal, features[:, mapping.level_index])
    direction_pass = None if np.ptp(arousal) < TOLERANCE else rho is not None and rho >= .8
    checks = {
        "target_arousal_endpoints": [float(arousal[0]), float(arousal[-1])],
        "feasible_arousal_endpoints": [float(feasible[0]), float(feasible[-1])],
        "predicted_arousal_endpoints": [float(predicted[0]), float(predicted[-1])],
        "roundtrip_max_error_to_feasible_arousal": roundtrip,
        "roundtrip_pass": roundtrip < TOLERANCE,
        "mean_absolute_error_to_requested_arousal": float(np.mean(np.abs(arousal - predicted))),
        "requested_fraction_outside_observed_label_range": float(np.mean(
            (arousal < mapping.label_range[0]) | (arousal > mapping.label_range[1]))),
        "requested_fraction_outside_calibrated_arousal_range": float(np.mean((arousal < low_a) | (arousal > high_a))),
        "training_box_fraction_by_feature": dict(zip(mapping.names, training_coverage.tolist())),
        "calibrated_gain_fraction": float(np.mean((low_gain - TOLERANCE <= gain) & (gain <= high_gain + TOLERANCE))),
        "target_vs_predicted_arousal_spearman": directional_rho(arousal, predicted),
        "target_arousal_vs_planned_level_spearman": rho,
        "direction_pass_at_point_eight": direction_pass,
        "max_gain_change_db_per_second": gain_rate,
        "rate_pass": gain_rate <= capability["gain_rate_limit_db_per_second"] + TOLERANCE,
        "reverse_max_acoustic_feature_error": reversal,
        "reverse_pass": reversal < TOLERANCE,
        "valence_only_change_pass": bool(np.array_equal(features, changed_valence[3])),
        "deterministic_pass": all(np.array_equal(x, y) for x, y in zip(result, repeated)),
    }
    return result, checks


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--model", type=Path, required=True)
    parser.add_argument("--calibration-wav", type=Path, nargs="+", required=True)
    parser.add_argument("--start", type=float, nargs=2, metavar=("V", "A"), required=True)
    parser.add_argument("--end", type=float, nargs=2, metavar=("V", "A"), required=True)
    parser.add_argument("--duration", type=float, default=20.)
    parser.add_argument("--sample-rate", type=int, default=50, help="Control samples per second")
    parser.add_argument("--gain-limit-db", type=float, default=1.55, help="Existing bed renderer's gain range ±dB")
    parser.add_argument("--gain-rate-limit-db", type=float, default=1., help="Maximum control change in dB per second")
    parser.add_argument("--output", type=Path, required=True, help="Directory for the route CSV and JSON checks")
    args = parser.parse_args()
    endpoints = np.asarray([args.start, args.end])
    if not np.isfinite(endpoints).all() or np.max(np.abs(endpoints)) > 1:
        parser.error("Each VA coordinate must be between -1 and 1.")
    limits = [args.duration, args.sample_rate, args.gain_limit_db, args.gain_rate_limit_db]
    if not np.isfinite(limits).all() or min(limits) <= 0 or args.duration * args.sample_rate < 2:
        parser.error("Supply positive limits and at least two control intervals.")
    data = json.loads(args.model.read_text(encoding="utf-8"))
    mapping = Mapping(data)
    calibration, total, eligible, input_peak = calibration_window(mapping, args.calibration_wav)
    capability = measure_capability(mapping, calibration, args.gain_limit_db, args.duration,
                                    args.gain_rate_limit_db, input_peak)
    time = np.linspace(0, args.duration, round(args.duration * args.sample_rate) + 1)
    result, checks = validate(mapping, calibration[-1], capability, *endpoints, time)
    target, feasible, predicted, features, gain = result
    args.output.mkdir(parents=True, exist_ok=True)
    columns = ["seconds", "target_valence", "target_arousal", "feasible_arousal", "predicted_arousal",
               *mapping.names, "level_gain_db", "brightness_shift_db", "level_gain_linear"]
    amplitude = 10 ** (gain / 20.)
    table = np.column_stack((time, target, feasible, predicted, features, gain, np.zeros(len(time)), amplitude))
    with (args.output / "curve.csv").open("w", encoding="utf-8", newline="") as file:
        writer = csv.writer(file)
        writer.writerow(columns)
        writer.writerows(np.round(table, 9))
    report = {
        "model_file": str(args.model.resolve()),
        "model_scope": "pre-render arousal planning using the measured global gain control",
        "duration_seconds": args.duration,
        "observed_nessti_label_range": mapping.label_range,
        "calibration_support": {"windows_examined": total, "windows_inside_training_box": eligible, **capability},
        "valence_policy": "export target for visual authoring; keep acoustic controls independent of V",
        "synthesis_check_scope": "In-memory gain tests of one representative existing WAV window. The supplied "
                                 "recordings bound calibration gain and peak headroom. This does not measure "
                                 "feature tracking for a time-varying background/foreground mix.",
        "checks": checks,
    }
    (args.output / "route-checks.json").write_text(json.dumps(report, indent=2, allow_nan=False) + "\n", encoding="utf-8")
    print(json.dumps(checks, indent=2, allow_nan=False))


if __name__ == "__main__":
    main()
