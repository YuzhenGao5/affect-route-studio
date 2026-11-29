"""Learn local amplitude envelopes from rated sounds and assemble a target route."""

import argparse
import csv
import hashlib
import json
import math
from pathlib import Path

import numpy as np

if __package__:
    from .nessti_envelopes import read_nessti
    from .plan_va_curve import plan_curve
else:
    from nessti_envelopes import read_nessti
    from plan_va_curve import plan_curve


BANDWIDTHS = (.06, .10, .16, .25, .40, .65)
FOLD_SEED = 7411
WINDOW_SECONDS = 1.0
SMOOTH_SECONDS = .18


def distances(queries, ratings):
    difference = queries[:, None, :] - ratings[None, :, :]
    return np.sum(difference ** 2, axis=2)


def predict_from_distances(squared, envelopes, bandwidth):
    nearest = np.min(squared, axis=1, keepdims=True)
    weights = np.exp(-(squared - nearest) / (2 * bandwidth ** 2))
    weights /= weights.sum(axis=1, keepdims=True)
    return weights @ envelopes


def predict_envelopes(train_ratings, train_envelopes, queries, bandwidth):
    if not math.isfinite(bandwidth) or bandwidth <= 0:
        raise ValueError("Kernel bandwidth must be finite and positive.")
    return predict_from_distances(distances(queries, train_ratings), train_envelopes, bandwidth)


def choose_bandwidth(ratings, envelopes):
    squared = distances(ratings, ratings)
    np.fill_diagonal(squared, np.inf)
    losses = [np.mean(np.abs(predict_from_distances(squared, envelopes, width) - envelopes))
              for width in BANDWIDTHS]
    return BANDWIDTHS[int(np.argmin(losses))]


def support_boundary(ratings):
    def half_chain(points):
        chain = []
        for point in points:
            while len(chain) >= 2:
                dx, dy = chain[-1] - chain[-2]
                px, py = point - chain[-2]
                if dx * py - dy * px > 0:
                    break
                chain.pop()
            chain.append(point)
        return chain[:-1]

    points = np.unique(ratings, axis=0)
    return np.array(half_chain(points) + half_chain(points[::-1]))


def project_to_support(ratings, queries):
    """Use the closest location in the convex hull of recorded V/A pairs."""
    boundary = support_boundary(ratings)
    edges = np.roll(boundary, -1, axis=0) - boundary
    offsets = queries[:, None, :] - boundary[None, :, :]
    crossed = edges[:, 0] * offsets[:, :, 1] - edges[:, 1] * offsets[:, :, 0]
    inside = np.all(crossed >= -1e-12, axis=1)
    weights = np.sum(offsets * edges, axis=2) / np.sum(edges ** 2, axis=1)
    candidates = boundary + np.clip(weights, 0.0, 1.0)[..., None] * edges
    nearest = np.argmin(np.sum((candidates - queries[:, None, :]) ** 2, axis=2), axis=1)
    projected = candidates[np.arange(len(queries)), nearest]
    projected[inside] = queries[inside]
    return projected, inside


def bounded_queries(ratings, queries):
    if ratings.shape[1] == 1:
        return np.clip(queries, ratings.min(), ratings.max())
    projected, _ = project_to_support(ratings, queries)
    return projected


def validate_model(ratings, envelopes):
    folds = np.array_split(np.random.default_rng(FOLD_SEED).permutation(len(ratings)), 5)
    axes = {"valence_only": (0,), "arousal_only": (1,), "valence_and_arousal": (0, 1)}
    scores = {name: np.zeros_like(envelopes) for name in ("mean_envelope", *axes)}
    widths = {name: [] for name in axes}
    for test in folds:
        train = np.setdiff1d(np.arange(len(ratings)), test)
        train_envelopes = envelopes[train]
        scores["mean_envelope"][test] = train_envelopes.mean(axis=0)
        for name, columns in axes.items():
            x = ratings[:, columns]
            bandwidth = choose_bandwidth(x[train], train_envelopes)
            widths[name].append(bandwidth)
            queries = bounded_queries(x[train], x[test])
            scores[name][test] = predict_envelopes(x[train], train_envelopes, queries, bandwidth)

    errors = {name: np.abs(predicted - envelopes).mean(axis=1) for name, predicted in scores.items()}
    return {"protocol": "Five fixed clip-level outer folds. Bandwidth chosen by training-only inner LOOCV.",
            "fold_seed": FOLD_SEED, "bandwidth_candidates": BANDWIDTHS,
            "selected_folds_bandwidth": widths,
            "outer_fold_sizes": [len(fold) for fold in folds],
            "metrics": {name: {"absolute_error_mean": float(error.mean()),
                               "absolute_error_median_clip": float(np.median(error)),
                               "mae_delta_to_mean_envelope": float((error - errors["mean_envelope"]).mean())}
                        for name, error in errors.items()}}


def frame_centers(seconds, width_seconds):
    duration = seconds[-1] - seconds[0]
    frame_steps = math.ceil(2 * duration / width_seconds)
    return np.linspace(seconds[0], seconds[-1], frame_steps + 1)


def stitch_reference_envelopes(seconds, centers, templates, width_seconds):
    """Place the supplied local RMS templates on a shared timeline with cosine windows."""
    seconds, centers, templates = (np.asarray(values, dtype=float) for values in (seconds, centers, templates))
    if (seconds.ndim != 1 or centers.ndim != 1 or len(seconds) < 2 or not len(centers)
            or templates.ndim != 2 or templates.shape[0] != len(centers) or templates.shape[1] < 2
            or not math.isfinite(width_seconds) or width_seconds <= 0
            or any(not np.isfinite(values).all() for values in (seconds, centers, templates))
            or np.any(np.diff(seconds) <= 0) or np.any(np.diff(centers) <= 0)):
        raise ValueError("Provide increasing times, finite local envelopes, and a positive window width.")
    # Each extracted RMS value describes a bin center in its source clip.
    bin_count = templates.shape[1]
    phases = (np.arange(bin_count) + .5) / bin_count
    mix = np.zeros(len(seconds))
    coverage = np.zeros(len(seconds))
    half_width = width_seconds / 2
    for center, shape in zip(centers, templates, strict=True):
        left, right = np.searchsorted(seconds, [center - half_width, center + half_width])
        phase = (seconds[left:right] - center) / width_seconds + .5
        window = np.sin(np.pi * phase) ** 2
        mix[left:right] += window * np.interp(phase, phases, shape)
        coverage[left:right] += window
    if np.any(coverage <= np.finfo(float).eps):
        raise ValueError("The reference windows must cover the entire sample timeline.")
    return mix / coverage


def smooth_envelope(values, step_seconds, sigma_seconds):
    if sigma_seconds == 0:
        return values.copy()
    radius = min(len(values) - 1, math.ceil(4 * sigma_seconds / step_seconds))
    offsets = np.arange(-radius, radius + 1) * step_seconds
    kernel = np.exp(-.5 * (offsets / sigma_seconds) ** 2)
    kernel /= kernel.sum()
    return np.convolve(np.pad(values, radius, mode="edge"), kernel, mode="valid")


def compose_envelopes(seconds, local_envelopes, width_seconds=WINDOW_SECONDS, smooth_seconds=SMOOTH_SECONDS):
    """Return columns for the overlap-added and Gaussian-smoothed envelope."""
    seconds, local_envelopes = np.asarray(seconds), np.asarray(local_envelopes)
    if (seconds.ndim != 1 or len(seconds) < 2 or local_envelopes.ndim != 2
            or len(local_envelopes) != len(seconds) or local_envelopes.shape[1] < 2
            or not np.isfinite(seconds).all() or not np.isfinite(local_envelopes).all()
            or np.any(np.diff(seconds) <= 0)):
        raise ValueError("Provide increasing sample times and one finite local envelope per sample.")
    if (not math.isfinite(width_seconds) or width_seconds <= 0
            or not math.isfinite(smooth_seconds) or smooth_seconds < 0):
        raise ValueError("Window width must be positive and smoothing must be nonnegative.")
    step = (seconds[-1] - seconds[0]) / (len(seconds) - 1)
    if not np.allclose(np.diff(seconds), step, rtol=1e-8, atol=1e-12):
        raise ValueError("Envelope samples must use an evenly spaced time grid.")
    centers = frame_centers(seconds, width_seconds)
    shapes = np.array([np.interp(centers, seconds, values) for values in local_envelopes.T]).T
    combined = stitch_reference_envelopes(seconds, centers, shapes, width_seconds)
    smoothed = smooth_envelope(combined, step, smooth_seconds)
    return np.column_stack((combined, smoothed))


def write_csv(path, fields, rows):
    with path.open("w", encoding="utf-8", newline="") as handle:
        writer = csv.writer(handle, lineterminator="\n")
        writer.writerow(fields)
        writer.writerows(rows)


def build_route(archive, start, end, duration, sample_rate, output):
    route = np.asarray(plan_curve(start, end, duration, sample_rate))
    names, ratings, envelopes = read_nessti(archive)
    ratings, envelopes = np.asarray(ratings), np.asarray(envelopes)
    seconds, requested = route[:, 0], route[:, 1:]
    used, inside = project_to_support(ratings, requested)
    bandwidth = choose_bandwidth(ratings, envelopes)
    local = predict_envelopes(ratings, envelopes, used, bandwidth)
    combined = compose_envelopes(seconds, local)
    centers = frame_centers(seconds, WINDOW_SECONDS)

    with archive.open("rb") as handle:
        archive_hash = hashlib.file_digest(handle, "sha256").hexdigest()
    report = {
        "dataset": "NESSTI Study 1", "clip_count": len(names), "archive_sha256": archive_hash,
        "training_target": "Per-clip relative RMS envelope, 25 bins, peak normalized to 1.",
        "model": "Gaussian kernel regression over valence and arousal in [-1,1].",
        "bandwidth": bandwidth,
        "validation": validate_model(ratings, envelopes),
        "route": {"start_va": list(start), "end_va": list(end), "duration_seconds": duration,
                  "sample_count": len(route), "frame_count": len(centers),
                  "window_seconds": WINDOW_SECONDS, "maximum_window_step_seconds": WINDOW_SECONDS / 2,
                  "gaussian_smoothing_sd_seconds": SMOOTH_SECONDS,
                  "inside_training_hull_fraction": float(np.mean(inside)),
                  "endpoint_va_used_for_local_estimates": used[[0, -1]].tolist(),
                  "combined_min_max": [float(combined[:, 0].min()), float(combined[:, 0].max())],
                  "smoothed_min_max": [float(combined[:, 1].min()), float(combined[:, 1].max())],
                  "mean_absolute_step_before_after_smoothing": np.mean(np.abs(np.diff(combined, axis=0)),
                                                                       axis=0).tolist()},
    }
    output.mkdir(parents=True, exist_ok=True)
    write_csv(output / "target-envelope.csv", ("seconds", "valence", "arousal", "combined_rms", "smoothed_rms"),
              np.column_stack((route, combined)))
    metadata_fields = ("seconds", "valence", "arousal", "model_valence", "model_arousal", "inside_training_hull")
    bin_fields = tuple(f"rms_{i:02d}" for i in range(local.shape[1]))
    write_csv(output / "local-envelopes.csv", (*metadata_fields, *bin_fields),
              np.column_stack((route, used, inside, local)))
    (output / "validation.json").write_text(json.dumps(report, indent=2, allow_nan=False) + "\n", encoding="utf-8")
    return report


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--archive", type=Path, required=True)
    parser.add_argument("--start", type=float, nargs=2, required=True, metavar=("V", "A"))
    parser.add_argument("--end", type=float, nargs=2, required=True, metavar=("V", "A"))
    parser.add_argument("--duration", type=float, required=True)
    parser.add_argument("--sample-rate", type=int, default=50)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    try:
        report = build_route(args.archive, args.start, args.end, args.duration, args.sample_rate, args.output)
    except (OSError, ValueError) as error:
        parser.error(str(error))
    route = report["route"]
    print(f"Learned from {report['clip_count']} clips; wrote {route['sample_count']} targets from "
          f"{route['frame_count']} overlapping frames.")


if __name__ == "__main__":
    main()
