"""Learn a forward affect model, then plan envelopes on its map of recordings."""

import argparse
import csv
from dataclasses import dataclass
import json
import math
from pathlib import Path

import numpy as np
from scipy.spatial import Delaunay, QhullError
from scipy.stats import spearmanr

if __package__:
    from .emo_soundscape_features import (ARCHIVE_SHA256, ENVELOPE_SECONDS, FEATURE_DESCRIPTIONS, FEATURE_NAMES,
                                          SOURCE_URL, read_emo_soundscapes)
    from .learn_envelope import compose_envelopes
    from .plan_va_curve import plan_curve
else:
    from emo_soundscape_features import (ARCHIVE_SHA256, ENVELOPE_SECONDS, FEATURE_DESCRIPTIONS, FEATURE_NAMES,
                                         SOURCE_URL, read_emo_soundscapes)
    from learn_envelope import compose_envelopes
    from plan_va_curve import plan_curve


PENALTY = 8.0
FOLD_SEED = 53
SMOOTH_SECONDS = .18
TOLERANCE = 1e-10
AXES = ("valence", "arousal")


@dataclass(frozen=True)
class ForwardModel:
    center: np.ndarray
    scale: np.ndarray
    intercept: np.ndarray
    coefficients: np.ndarray

    def predict(self, features):
        return self.intercept + ((features - self.center) / self.scale) @ self.coefficients


def fit_forward(features, ratings, penalty=PENALTY):
    """Fit a fold-local feature scaler and a two-output affine ridge model."""
    features, ratings = np.asarray(features, dtype=float), np.asarray(ratings, dtype=float)
    if (features.ndim != 2 or not len(features) or not features.shape[1]
            or ratings.shape != (len(features), 2) or not np.isfinite(features).all()
            or not np.isfinite(ratings).all() or not math.isfinite(penalty) or penalty <= 0):
        raise ValueError("Supply finite feature rows, paired VA ratings, and a positive ridge penalty.")
    center = features.mean(axis=0)
    scale = features.std(axis=0)
    scale[scale < TOLERANCE] = 1.
    x = (features - center) / scale
    intercept = ratings.mean(axis=0)
    coefficients = np.linalg.solve(x.T @ x + penalty * np.eye(x.shape[1]), x.T @ (ratings - intercept))
    return ForwardModel(center, scale, intercept, coefficients)


@dataclass(frozen=True)
class Lookup:
    used: np.ndarray
    inside: np.ndarray
    indices: np.ndarray
    weights: np.ndarray
    features: np.ndarray
    envelopes: np.ndarray


class SoundscapeMap:
    def __init__(self, centers, features, envelopes):
        self.centers = np.asarray(centers, dtype=float)
        self.features = np.asarray(features, dtype=float)
        self.envelopes = np.asarray(envelopes, dtype=float)
        if (self.centers.ndim != 2 or self.centers.shape[1] != 2 or self.features.ndim != 2
                or self.envelopes.ndim != 2 or self.envelopes.shape[1] < 2
                or len(self.centers) != len(self.features) or len(self.centers) != len(self.envelopes)
                or any(not np.isfinite(array).all() for array in (self.centers, self.features, self.envelopes))):
            raise ValueError("Supply paired VA point coordinates, features, and local envelopes for all clips.")
        _, first = np.unique(self.centers, axis=0, return_index=True)
        self.unique_indices = np.sort(first)
        self.unique_centers = self.centers[self.unique_indices]
        if len(self.unique_indices) < 3 or np.linalg.matrix_rank(self.unique_centers - self.unique_centers[0]) < 2:
            raise ValueError("The map needs three non-collinear VA coordinates.")
        try:
            self.mesh = Delaunay(self.unique_centers)
        except QhullError as error:
            raise ValueError("Unable to triangulate the predicted VA coordinates.") from error
        self.triangles = self.unique_indices[self.mesh.simplices]
        # A sorted cycle makes the closest-edge calculation deterministic on ties.
        hull_points = np.unique(self.mesh.convex_hull.ravel())
        hull_points = self.unique_indices[hull_points]
        vectors = self.centers[hull_points] - self.centers[hull_points].mean(axis=0)
        self.boundary = hull_points[np.argsort(np.arctan2(vectors[:, 1], vectors[:, 0]))]

    def lookup(self, requested):
        requested = np.asarray(requested, dtype=float)
        if requested.ndim != 2 or requested.shape[1] != 2 or not np.isfinite(requested).all():
            raise ValueError("Supply finite query coordinates as an N × 2 array.")
        cells = self.mesh.find_simplex(requested, tol=TOLERANCE)
        inside = cells >= 0
        indices = np.zeros((len(requested), 3), dtype=int)
        weights = np.zeros((len(requested), 3))

        transforms = self.mesh.transform[cells[inside]]
        local = requested[inside] - transforms[:, 2, :]
        base = np.einsum("nij,nj->ni", transforms[:, :2, :], local)
        weights[inside] = np.column_stack((base, 1 - base.sum(axis=1)))
        indices[inside] = self.triangles[cells[inside]]

        if (~inside).any():
            first = self.boundary
            second = np.roll(first, -1)
            edge = self.centers[second] - self.centers[first]
            offset = requested[~inside, None, :] - self.centers[first]
            fractions = np.clip(np.einsum("qed,ed->qe", offset, edge) / np.sum(edge ** 2, axis=1), 0., 1.)
            residuals = offset - fractions[..., None] * edge
            closest = np.argmin(np.sum(residuals ** 2, axis=2), axis=1)
            fraction = fractions[np.arange(len(closest)), closest]
            indices[~inside] = np.column_stack((first[closest], second[closest], second[closest]))
            weights[~inside] = np.column_stack((1. - fraction, fraction, np.zeros(len(closest))))

        weights[np.abs(weights) < TOLERANCE] = 0.
        weights = np.maximum(weights, 0.)
        weights /= weights.sum(axis=1, keepdims=True)
        return Lookup(blend(self.centers, indices, weights), inside, indices, weights,
                      blend(self.features, indices, weights), blend(self.envelopes, indices, weights))


def blend(values, indices, weights):
    return np.einsum("nk,nkd->nd", weights, values[indices])


def uploader_folds(records):
    groups = {}
    for i, record in enumerate(records):
        groups.setdefault(record["author"], []).append(i)
    order = np.random.default_rng(FOLD_SEED).permutation(list(groups))
    folds = [[] for _ in range(5)]
    for author in sorted(order, key=lambda name: -len(groups[name])):
        min(folds, key=len).extend(groups[author])
    return [np.array(sorted(fold)) for fold in folds]


def metrics(expected, predicted, constant=False):
    scores = {}
    for i, axis in enumerate(AXES):
        actual, result = expected[:, i], predicted[:, i]
        difference = result - actual
        eligible = not constant and np.ptp(actual) > TOLERANCE and np.ptp(result) > TOLERANCE
        total = np.sum((actual - actual.mean()) ** 2)
        scores[axis] = {"mae": float(np.mean(np.abs(difference))),
                        "pearson_r": float(np.corrcoef(actual, result)[0, 1]) if eligible else None,
                        "spearman_rho": float(spearmanr(actual, result).statistic) if eligible else None,
                        "r_squared": float(1 - (difference @ difference) / total) if total > TOLERANCE else None}
    return scores


def unit_peak(rows):
    return rows / np.maximum(rows.max(axis=1, keepdims=True), TOLERANCE)


def validate_model(records, features, ratings, envelopes):
    folds = uploader_folds(records)
    mean = np.empty_like(ratings)
    level_only = np.empty_like(ratings)
    learned = np.empty_like(ratings)
    inferred = np.empty_like(envelopes)
    mean_envelope = np.empty_like(envelopes)
    mean_shape = np.empty_like(envelopes)
    covered = np.empty(len(ratings), dtype=bool)
    for test in folds:
        train = np.setdiff1d(np.arange(len(records)), test)
        mean[test] = ratings[train].mean(axis=0)
        level_only[test] = fit_forward(features[train, :1], ratings[train]).predict(features[test, :1])
        model = fit_forward(features[train], ratings[train])
        learned[test] = model.predict(features[test])
        sources = SoundscapeMap(model.predict(features[train]), features[train], envelopes[train])
        inverse = sources.lookup(ratings[test])
        inferred[test] = inverse.envelopes
        covered[test] = inverse.inside
        mean_envelope[test] = envelopes[train].mean(axis=0)
        mean_shape[test] = unit_peak(envelopes[train]).mean(axis=0)
    return {"protocol": "Five held-out uploader groups, original recordings only; clip-level perceived rankings.",
            "seed": FOLD_SEED, "uploader_count": len({record["author"] for record in records}),
            "fold_sizes": [len(fold) for fold in folds],
            "held_out_source_ids_by_fold": [[records[i]["id"] for i in fold] for fold in folds],
            "full": metrics(ratings, learned), "digital_level_only": metrics(ratings, level_only),
            "mean_baseline": metrics(ratings, mean, constant=True),
            "inverse_envelope": {
                "protocol": "Use each held-out clip's published VA as the query against the training-only affine map.",
                "fraction_of_test_labels_inside_map": float(covered.mean()),
                "digital_rms_envelope_mae": float(np.mean(np.abs(inferred - envelopes))),
                "digital_rms_mean_baseline_mae": float(np.mean(np.abs(mean_envelope - envelopes))),
                "peak_normalized_envelope_mae": float(np.mean(np.abs(unit_peak(inferred) - unit_peak(envelopes)))),
                "peak_normalized_mean_shape_mae": float(np.mean(np.abs(mean_shape - unit_peak(envelopes)))),
            },
            }


def plan_target(sound_map, model, records, ratings, start, end, duration, sample_rate):
    route = np.array(plan_curve(start, end, duration, sample_rate))
    requested = route[:, 1:]
    lookup = sound_map.lookup(requested)
    measured_reference = blend(ratings, lookup.indices, lookup.weights)
    envelope = compose_envelopes(route[:, 0], lookup.envelopes, width_seconds=ENVELOPE_SECONDS,
                                 smooth_seconds=SMOOTH_SECONDS)
    source_ids = np.asarray([record["id"] for record in records])[lookup.indices]
    reference_columns = np.stack((source_ids, lookup.weights), axis=-1).reshape(-1, 6)
    fields = ("seconds", "requested_valence", "requested_arousal", "used_valence", "used_arousal", "inside_hull",
              "recording_label_valence_blend", "recording_label_arousal_blend", "source_1_id", "source_1_weight",
              "source_2_id", "source_2_weight", "source_3_id", "source_3_weight", *FEATURE_NAMES,
              "combined_rms", "smoothed_rms")
    table = np.column_stack((route, lookup.used, lookup.inside, measured_reference, reference_columns,
                             lookup.features, envelope))
    report = {
        "requested_start_va": list(start), "requested_end_va": list(end), "duration_seconds": duration,
        "used_start_va": lookup.used[0].tolist(), "used_end_va": lookup.used[-1].tolist(),
        "sample_count": len(route), "reference_window_seconds": ENVELOPE_SECONDS,
        "maximum_frame_hop_seconds": ENVELOPE_SECONDS / 2, "frame_count": math.ceil(2 * duration / ENVELOPE_SECONDS) + 1,
        "smoother_sigma_seconds": SMOOTH_SECONDS, "fraction_in_fitted_coordinate_hull": float(lookup.inside.mean()),
        "mean_distance_to_requested_va": float(np.mean(np.linalg.norm(lookup.used - requested, axis=1))),
        "max_forward_roundtrip_error": float(np.max(np.abs(model.predict(lookup.features) - lookup.used))),
        "smoothed_relative_to_full_scale_rms_range": [float(envelope[:, 1].min()), float(envelope[:, 1].max())],
    }
    return fields, table, report


def export_map(archive, output, start, end, duration, sample_rate):
    plan_curve(start, end, duration, sample_rate)
    records, features, labels, envelopes = read_emo_soundscapes(archive)
    report = validate_model(records, features, labels, envelopes)
    model = fit_forward(features, labels)
    predicted = model.predict(features)
    sound_map = SoundscapeMap(predicted, features, envelopes)
    fields, table, route_report = plan_target(sound_map, model, records, labels, start, end, duration, sample_rate)

    points = [{**record, "rating": label.tolist(), "predicted": estimate.tolist(),
               "features": x.tolist(), "envelope": envelope.tolist()}
              for record, label, estimate, x, envelope in zip(records, labels, predicted, features, envelopes, strict=True)]
    payload = {"schema_version": 1, "dataset_url": SOURCE_URL, "archive_sha256": ARCHIVE_SHA256,
               "clip_count": len(points), "feature_names": FEATURE_NAMES, "records": points,
               "feature_descriptions": FEATURE_DESCRIPTIONS,
               "triangles": sound_map.triangles.tolist(), "boundary": sound_map.boundary.tolist(),
               "envelope_seconds": ENVELOPE_SECONDS, "frame_step_seconds": ENVELOPE_SECONDS / 2,
               "smoothing_seconds": SMOOTH_SECONDS,
               "coordinates": "Full-fit estimates of perceived whole-clip valence and arousal ranks. Measured ranks are stored separately.",
               "forward_model": {"penalty": PENALTY, "center": model.center.tolist(), "scale": model.scale.tolist(),
                                 "intercept": model.intercept.tolist(), "coefficients": model.coefficients.tolist()}}
    output.mkdir(parents=True, exist_ok=True)
    (output / "map.json").write_text(json.dumps(payload, ensure_ascii=False, separators=(",", ":"), allow_nan=False) + "\n",
                                     encoding="utf-8")
    with (output / "target-envelope.csv").open("w", encoding="utf-8", newline="") as file:
        writer = csv.writer(file, lineterminator="\n")
        writer.writerow(fields)
        writer.writerows(table)
    (output / "validation.json").write_text(json.dumps({"forward_model": report, "route": route_report},
                                                       indent=2, allow_nan=False) + "\n", encoding="utf-8")
    return report, route_report


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--archive", type=Path, required=True)
    parser.add_argument("--start", nargs=2, type=float, default=(.43, -.62), metavar=("V", "A"))
    parser.add_argument("--end", nargs=2, type=float, default=(-.43, .74), metavar=("V", "A"))
    parser.add_argument("--duration", type=float, default=20.)
    parser.add_argument("--sample-rate", type=int, default=50)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    try:
        report, route = export_map(args.archive, args.output, args.start, args.end, args.duration, args.sample_rate)
    except (OSError, ValueError) as error:
        parser.error(str(error))
    print(f"Forward r: valence={report['full']['valence']['pearson_r']:.3f}; "
          f"arousal={report['full']['arousal']['pearson_r']:.3f}.")
    print(f"Wrote {route['sample_count']} envelope samples; "
          f"{route['fraction_in_fitted_coordinate_hull']:.1%} of the route lies inside the fitted map.")


if __name__ == "__main__":
    main()
