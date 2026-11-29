"""Learn an arousal-only strength envelope from ranked environmental sounds."""

import argparse
import csv
import json
import math
from pathlib import Path

import numpy as np
from scipy.interpolate import PchipInterpolator
from scipy.stats import spearmanr

if __package__:
    from .emo_soundscape_map import fit_forward, uploader_folds
    from .learn_envelope import frame_centers, smooth_envelope, stitch_reference_envelopes
    from .plan_va_curve import plan_curve
else:
    from emo_soundscape_map import fit_forward, uploader_folds
    from learn_envelope import frame_centers, smooth_envelope, stitch_reference_envelopes
    from plan_va_curve import plan_curve


CALIBRATION_BINS = 12
REFERENCE_MAX_AROUSAL_ERROR = .25
SMOOTH_SECONDS = .18
HAPTIC_TEXTURE_MIX = .75
TOLERANCE = 1e-10
FIELDS = ("seconds", "target_valence", "target_arousal", "supported_arousal", "bed_level_dbfs",
          "bed_rms_linear", "haptic_intensity")


def fit_isotonic(arousal, level_dbfs, weights=None):
    """Fit a nondecreasing level to one-dimensional ratings by weighted pooling."""
    arousal, level_dbfs = (np.asarray(values, dtype=float) for values in (arousal, level_dbfs))
    weights = np.ones_like(arousal) if weights is None else np.asarray(weights, dtype=float)
    if (arousal.ndim != 1 or not len(arousal) or level_dbfs.shape != arousal.shape
            or weights.shape != arousal.shape or not np.isfinite(arousal).all()
            or not np.isfinite(level_dbfs).all() or not np.isfinite(weights).all() or np.any(weights <= 0)):
        raise ValueError("Supply finite, aligned arousal and level vectors with positive weights.")

    knots, groups = np.unique(arousal, return_inverse=True)
    masses = np.bincount(groups, weights)
    totals = np.bincount(groups, weights * level_dbfs)
    blocks = []
    for mass, total in zip(masses, totals, strict=True):
        blocks.append((1, mass, total))
        while len(blocks) >= 2:
            n0, w0, s0 = blocks[-2]
            n1, w1, s1 = blocks[-1]
            if s0 * w1 <= s1 * w0:
                break
            blocks[-2:] = [(n0 + n1, w0 + w1, s0 + s1)]
    return knots, np.repeat([total / mass for _, mass, total in blocks], [count for count, _, _ in blocks])


def fit_strength_curve(arousal, level_dbfs):
    """Pool neighboring training scores before fitting a smooth strength curve."""
    order = np.argsort(arousal, kind="stable")
    bins = np.array_split(order, min(CALIBRATION_BINS, len(order)))
    centers = [arousal[group].mean() for group in bins]
    levels = [level_dbfs[group].mean() for group in bins]
    knots, fitted = fit_isotonic(centers, levels, [len(group) for group in bins])
    if arousal[order[0]] < knots[0]:
        knots, fitted = np.r_[arousal[order[0]], knots], np.r_[fitted[0], fitted]
    if arousal[order[-1]] > knots[-1]:
        knots, fitted = np.r_[knots, arousal[order[-1]]], np.r_[fitted, fitted[-1]]
    return knots, fitted


def strength_at(arousal, knots, levels):
    knots, levels = np.asarray(knots, dtype=float), np.asarray(levels, dtype=float)
    if (knots.ndim != 1 or not len(knots) or levels.shape != knots.shape or not np.isfinite(knots).all()
            or not np.isfinite(levels).all() or np.any(np.diff(knots) <= 0)
            or np.any(np.diff(levels) < -TOLERANCE)):
        raise ValueError("Supply increasing arousal knots and nondecreasing finite levels.")
    supported = np.clip(arousal, knots[0], knots[-1])
    predicted = (PchipInterpolator(knots, levels)(supported) if len(knots) > 1
                 else np.full_like(supported, levels[0]))
    return supported, predicted


def make_arousal_route(start, end, duration, sample_rate, knots, levels):
    route = np.asarray(plan_curve(start, end, duration, sample_rate))
    time, valence, arousal = route.T
    supported, dbfs = strength_at(arousal, knots, levels)
    span = levels[-1] - levels[0]
    haptic = np.clip((dbfs - levels[0]) / span, 0., 1.) if span > TOLERANCE else np.zeros_like(dbfs)
    return dict(zip(FIELDS, (time, valence, arousal, supported, dbfs, 10. ** (dbfs / 20.), haptic), strict=True))


def errors(actual, predicted, use_correlation=True):
    delta = predicted - actual
    total = np.sum((actual - actual.mean()) ** 2)
    available = use_correlation and np.ptp(actual) > TOLERANCE and np.ptp(predicted) > TOLERANCE
    return {"mae_db": float(np.mean(np.abs(delta))),
            "r_squared": float(1 - (delta @ delta) / total) if total > TOLERANCE else None,
            "pearson_r": float(np.corrcoef(actual, predicted)[0, 1]) if available else None}


def validate_strength(records, arousal, level_dbfs):
    folds = uploader_folds(records)
    learned = np.empty_like(level_dbfs)
    mean = np.empty_like(level_dbfs)
    straight = np.empty_like(level_dbfs)
    for test in folds:
        train = np.setdiff1d(np.arange(len(records)), test)
        train_a, train_level = arousal[train], level_dbfs[train]
        knots, levels = fit_strength_curve(train_a, train_level)
        _, learned[test] = strength_at(arousal[test], knots, levels)
        mean[test] = train_level.mean()
        x = np.column_stack((np.ones(len(train)), train_a))
        intercept, slope = np.linalg.lstsq(x, train_level, rcond=None)[0]
        straight[test] = intercept + slope * np.clip(arousal[test], knots[0], knots[-1])
    return {"protocol": "Five held-out uploader folds. Human clip-level arousal ranks predict digital RMS in dBFS.",
            "fold_sizes": [len(group) for group in folds],
            "monotone": errors(level_dbfs, learned), "linear": errors(level_dbfs, straight),
            "mean": errors(level_dbfs, mean, use_correlation=False)}


def score_references(records, acoustic_features, arousal):
    """Only recordings with arousal agreement on their held-out fold can be selected."""
    prediction = np.empty_like(arousal)
    targets = np.column_stack((np.zeros_like(arousal), arousal))
    for test in uploader_folds(records):
        train = np.setdiff1d(np.arange(len(records)), test)
        model = fit_forward(acoustic_features[train], targets[train])
        prediction[test] = model.predict(acoustic_features[test])[:, 1]
    difference = np.abs(prediction - arousal)
    return prediction, difference, difference <= REFERENCE_MAX_AROUSAL_ERROR


def select_references(frame_arousal, reference_arousal, valid):
    frame_arousal, reference_arousal = (np.asarray(values, dtype=float)
                                        for values in (frame_arousal, reference_arousal))
    valid = np.asarray(valid, dtype=bool)
    if (frame_arousal.ndim != 1 or reference_arousal.ndim != 1 or valid.shape != reference_arousal.shape
            or not np.isfinite(frame_arousal).all() or not np.isfinite(reference_arousal).all()):
        raise ValueError("Supply finite frame and reference arousal arrays with aligned reference eligibility.")
    eligible = np.flatnonzero(valid)
    if not len(eligible):
        raise ValueError("No source recording meets the held-out arousal agreement requirement.")
    distances = np.abs(frame_arousal[:, None] - reference_arousal[eligible])
    return eligible[np.argmin(distances, axis=1)]


def add_reference_envelope(route, reference_arousal, envelopes, valid, width_seconds):
    time = route["seconds"]
    centers = frame_centers(time, width_seconds)
    queries = np.interp(centers, time, route["supported_arousal"])
    sources = select_references(queries, reference_arousal, valid)
    source_shapes = envelopes[sources]
    source_levels = np.sqrt(np.mean(source_shapes ** 2, axis=1, keepdims=True))
    relative_shape = stitch_reference_envelopes(time, centers, source_shapes / source_levels, width_seconds)
    strength = route["bed_rms_linear"]
    stitched_rms = relative_shape * strength
    grid_step = time[-1] / (len(time) - 1)
    final_rms = smooth_envelope(stitched_rms, grid_step, SMOOTH_SECONDS)
    normalizer = smooth_envelope(strength, grid_step, SMOOTH_SECONDS)
    base = route["haptic_intensity"]
    variation = (final_rms - normalizer) / np.maximum(final_rms + normalizer, TOLERANCE)
    haptic = base + HAPTIC_TEXTURE_MIX * np.minimum(base, 1. - base) * variation
    result = {**route, "haptic_base_intensity": route["haptic_intensity"], "haptic_intensity": haptic,
              "stitched_target_rms": stitched_rms, "smoothed_target_rms": final_rms,
              "smoothed_target_dbfs": 20. * np.log10(np.maximum(final_rms, TOLERANCE))}
    return result, centers, queries, sources


def rank_correlation(x, y):
    return float(spearmanr(x, y).statistic) if np.ptp(x) > TOLERANCE and np.ptp(y) > TOLERANCE else None


def export_arousal_map(payload, output, start, end, duration, sample_rate):
    records = payload["records"]
    level_index = payload["feature_names"].index("level_dbfs")
    arousal = np.asarray([record["rating"][1] for record in records])
    features = np.asarray([record["features"] for record in records])
    level_dbfs = features[:, level_index]
    envelopes = np.asarray([record["envelope"] for record in records], dtype=float)
    width = float(payload["envelope_seconds"])
    if (len(records) < 20 or len({record["author"] for record in records}) < 5 or not np.isfinite(arousal).all()
            or np.max(np.abs(arousal)) > 1 or not np.isfinite(features).all() or not math.isfinite(width) or width <= 0
            or envelopes.ndim != 2 or envelopes.shape[1] < 2 or not np.isfinite(envelopes).all()
            or np.any(envelopes < 0)):
        raise ValueError("Expected a labeled map of real recordings with finite arousal and digital RMS levels.")
    knots, levels = fit_strength_curve(arousal, level_dbfs)
    held_out_arousal, reference_error, valid = score_references(records, features, arousal)
    valid &= np.max(envelopes, axis=1) > TOLERANCE
    first, last = np.asarray(start), np.asarray(end)
    macro = make_arousal_route(first, last, duration, sample_rate, knots, levels)
    macro_changed_v = make_arousal_route(first * [-1, 1], last * [-1, 1], duration, sample_rate, knots, levels)
    result, centers, queries, selected = add_reference_envelope(macro, arousal, envelopes, valid, width)
    changed_v, _, _, changed_references = add_reference_envelope(macro_changed_v, arousal, envelopes, valid, width)
    reversed_route = make_arousal_route(last, first, duration, sample_rate, knots, levels)
    macro_keys = ("bed_level_dbfs", "bed_rms_linear", "haptic_intensity")
    acoustic_keys = (*macro_keys, "stitched_target_rms", "smoothed_target_rms")
    validation = validate_strength(records, arousal, level_dbfs)
    model = {
        "schema_version": 1, "dataset": "Emo-Soundscapes originals",
        "archive_sha256": payload.get("archive_sha256"), "clip_count": len(arousal),
        "training_inputs": "Published perceived arousal ranks and clip RMS dBFS.",
        "method": "Pooled score bins, weighted isotonic regression, and shape-preserving cubic interpolation.",
        "rank_bin_count": CALIBRATION_BINS, "arousal_knots": knots.tolist(), "level_dbfs": levels.tolist(),
        "reference_envelopes": "Nearest human-rated arousal among clips with held-out arousal error at most 0.25. "
                               "Combine unit-RMS clip shapes with cosine windows, scale by predicted strength, then smooth.",
        "haptic_intensity": "Normalized level control plus bounded modulation from the smoothed reference envelope.",
        "haptic_texture_mix": HAPTIC_TEXTURE_MIX,
    }
    report = {
        "validation": validation, "start_va": list(start), "end_va": list(end), "duration_seconds": duration,
        "sample_count": len(result["seconds"]),
        "matches_original_arousal_fraction": float(np.mean(result["target_arousal"] == result["supported_arousal"])),
        "endpoint_bed_level_dbfs": result["bed_level_dbfs"][[0, -1]].tolist(),
        "endpoint_haptic_intensity": result["haptic_intensity"][[0, -1]].tolist(),
        "reference_validation": {"protocol": "Original arousal score compared with a ridge prediction made without its uploader.",
                                 "threshold_absolute_arousal_error": REFERENCE_MAX_AROUSAL_ERROR,
                                 "eligible_recording_count": int(valid.sum()), "total_recording_count": len(records),
                                 "held_out_all_clips_mae": float(reference_error.mean())},
        "reference_frame_count": len(centers), "unique_reference_recordings_used": len(np.unique(selected)),
        "maximum_reference_to_requested_arousal_gap": float(np.max(np.abs(arousal[selected] - queries))),
        "reference_frame_seconds": width, "smoother_sigma_seconds": SMOOTH_SECONDS,
        "haptic_texture_mix": HAPTIC_TEXTURE_MIX,
        "reference_selection_independent_of_valence": bool(np.array_equal(selected, changed_references)),
        "independent_of_valence": all(np.array_equal(result[key], changed_v[key]) for key in acoustic_keys),
        "base_controls_max_time_reversal_error": max(float(np.max(np.abs(macro[key] - reversed_route[key][::-1])))
                                                     for key in macro_keys),
        "target_arousal_spearman": {key: rank_correlation(result["target_arousal"], result[key])
                                    for key in ("bed_level_dbfs", "smoothed_target_rms", "haptic_intensity")},
    }
    output.mkdir(parents=True, exist_ok=True)
    fields = tuple("foreground_target_valence" if key == "target_valence" else key for key in result)
    with (output / "arousal-mapping.csv").open("w", encoding="utf-8", newline="") as handle:
        writer = csv.writer(handle, lineterminator="\n")
        writer.writerow(fields)
        writer.writerows(np.column_stack(list(result.values())))
    with (output / "frame-references.csv").open("w", encoding="utf-8", newline="") as handle:
        writer = csv.writer(handle, lineterminator="\n")
        writer.writerow(("center_seconds", "window_start_seconds", "window_end_seconds", "target_arousal",
                         "source_id", "source_name", "source_archive_member", "human_arousal", "held_out_arousal_prediction",
                         "held_out_absolute_arousal_error"))
        for center, query, index in zip(centers, queries, selected, strict=True):
            record = records[index]
            writer.writerow((center, max(0., center - width / 2), min(duration, center + width / 2), query,
                             record["id"], record["name"], record["archive_member"], arousal[index],
                             held_out_arousal[index], reference_error[index]))
    (output / "arousal-model.json").write_text(json.dumps(model, indent=2, allow_nan=False) + "\n", encoding="utf-8")
    (output / "validation.json").write_text(json.dumps(report, indent=2, allow_nan=False) + "\n", encoding="utf-8")
    return report


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--map", type=Path, required=True, help="Existing Emo-Soundscapes map.json")
    parser.add_argument("--start", nargs=2, type=float, required=True, metavar=("V", "A"))
    parser.add_argument("--end", nargs=2, type=float, required=True, metavar=("V", "A"))
    parser.add_argument("--duration", type=float, required=True)
    parser.add_argument("--sample-rate", type=int, default=50)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    if args.output.resolve() == args.map.resolve().parent:
        parser.error("Use a separate output directory to preserve the original map's validation report.")
    try:
        payload = json.loads(args.map.read_text(encoding="utf-8"))
        report = export_arousal_map(payload, args.output, args.start, args.end, args.duration, args.sample_rate)
    except (KeyError, OSError, TypeError, ValueError) as error:
        parser.error(str(error))
    print(f"Wrote {report['sample_count']} control samples; valence invariance={report['independent_of_valence']}.")


if __name__ == "__main__":
    main()
