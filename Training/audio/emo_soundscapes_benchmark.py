"""Test cue direction on the 600 non-mixed Emo-Soundscapes recordings."""

import argparse
from collections import Counter
import csv
import hashlib
from io import BytesIO, StringIO
import math
from pathlib import Path, PurePosixPath
from urllib.parse import unquote, urlparse
import wave
import zipfile

import numpy as np
from scipy.ndimage import gaussian_filter1d
from scipy.signal import find_peaks
from scipy.stats import spearmanr

if __package__:
    from .affect_mapping import (AROUSAL_R_THRESHOLD, AXES, FEATURE_NAMES, FOLD_SEED,
                                 RIDGE, extract_features, fit, metrics, write_json)
else:
    from affect_mapping import (AROUSAL_R_THRESHOLD, AXES, FEATURE_NAMES, FOLD_SEED,
                                RIDGE, extract_features, fit, metrics, write_json)


DATASET_URL = "https://www.metacreation.net/projects/emo-soundscapes"
PAPER_URL = "https://doi.org/10.1109/ACII.2017.8273600"
ARCHIVE_SHA256 = "206822438c51efa30fb79ebf8b5706097058967fc111cefbd514b19b36be4254"
ROOT = "Emo-Soundscapes/"
AUDIO_PREFIX = ROOT + "Emo-Soundscapes-Audio/600_Sounds/"
METADATA_PREFIX = ROOT + "Emo-Soundscapes-Metadata/"
TEMPORAL_FEATURES = ("rms_peak_rate_hz", "rms_rise_p90_db_per_second")
MODELS = {
    "mean": (),
    "level_only": FEATURE_NAMES[:1],
    "original_four": FEATURE_NAMES,
    "with_temporal_proxies": FEATURE_NAMES + TEMPORAL_FEATURES,
}


def csv_text(archive, name):
    return StringIO(archive.read(name).decode("utf-8-sig"), newline="")


def metadata(archive):
    rows = {}
    for name in archive.namelist():
        if not (name.startswith(METADATA_PREFIX) and name.endswith(".csv")):
            continue
        category = PurePosixPath(name).stem
        for row in csv.DictReader(csv_text(archive, name)):
            clip = PurePosixPath(row["FileName"]).with_suffix(".wav").name
            site = urlparse(row["FsUrl"]).path.strip("/").split("/")
            if (clip in rows or len(site) != 4 or site[0] != "people" or site[2] != "sounds"
                    or site[3] != row["FsID"]):
                raise ValueError(f"Unexpected source metadata for {clip}")
            rows[clip] = {"clip": clip, "author": unquote(site[1]).casefold(), "source_id": int(site[3]),
                          "category": category, "search_term": row["SearchTerm"]}
    if len(rows) != 600 or len({row["source_id"] for row in rows.values()}) != 600:
        raise ValueError("Expected 600 originals with distinct Freesound recording IDs")
    return rows


def rank_scores(archive, axis):
    ranking = ROOT + f"Emo-Soundscapes-Rankings/{axis.capitalize()}.csv"
    rating = ROOT + f"Emo-Soundscapes-Ratings/{axis.capitalize()}.csv"
    ranks = {clip: int(rank) for clip, rank in csv.reader(csv_text(archive, ranking))}
    scores = {clip: float(value) for clip, value in csv.reader(csv_text(archive, rating))}
    expected_ranks = set(range(1, 1214))
    actual_ranks = Counter(ranks.values())
    if (len(ranks) != 1213 or scores.keys() != ranks.keys() or set(actual_ranks) - expected_ranks
            or any(not math.isclose(scores[clip], 1 - 2 * (rank - 1) / 1213, abs_tol=5e-6)
                   for clip, rank in ranks.items())):
        raise ValueError(f"Unexpected {axis} rankings or rank-derived ratings")
    return scores, {"tied_ranks": sorted(rank for rank, count in actual_ranks.items() if count > 1),
                    "skipped_ranks": sorted(expected_ranks - actual_ranks.keys())}


def temporal_features(pcm, sample_rate):
    """Use gain-relative envelope peaks and local rise rates as proxies."""
    hop = round(.02 * sample_rate)
    frames = pcm[:len(pcm) // hop * hop].astype(float).reshape(-1, hop)
    frames -= frames.mean(axis=1, keepdims=True)
    rms = np.sqrt(np.mean(frames ** 2, axis=1))
    peak = max(float(rms.max()), 1.)
    relative_db = 20 * np.log10(np.maximum(rms / peak, .001))
    smooth = gaussian_filter1d(relative_db, 1.)
    peaks, _ = find_peaks(smooth, prominence=4., height=-35., distance=math.ceil(.25 * sample_rate / hop))
    rise = np.maximum(np.diff(smooth), 0) * (sample_rate / hop)
    return np.array([len(peaks) / (len(pcm) / sample_rate), np.quantile(rise, .90)])


def read_originals(path):
    with zipfile.ZipFile(path) as archive:
        rows = metadata(archive)
        ratings, rank_audits = zip(*(rank_scores(archive, axis) for axis in AXES))
        originals = sorted(n for n in archive.namelist() if n.startswith(AUDIO_PREFIX) and n.endswith(".wav"))
        if len(originals) != 600 or {PurePosixPath(n).name for n in originals} != rows.keys():
            raise ValueError("Original WAV list and source metadata differ")
        records, features, labels = [], [], []
        for name in originals:
            clip = PurePosixPath(name).name
            with wave.open(BytesIO(archive.read(name))) as source:
                if source.getnchannels() != 1 or source.getsampwidth() != 2:
                    raise ValueError(f"Expected mono PCM16 for {clip}")
                rate = source.getframerate()
                pcm = np.frombuffer(source.readframes(source.getnframes()), dtype="<i2")
            features.append(np.r_[extract_features(pcm, rate), temporal_features(pcm, rate)])
            labels.append([axis[clip] for axis in ratings])
            records.append({**rows[clip], "seconds": len(pcm) / rate})
    return records, np.asarray(features), np.asarray(labels), dict(zip(AXES, rank_audits))


def author_folds(records):
    groups = {}
    for index, row in enumerate(records):
        groups.setdefault(row["author"], []).append(index)
    shuffled = np.random.default_rng(FOLD_SEED).permutation(list(groups))
    ordered = sorted(shuffled, key=lambda group: -len(groups[group]))
    folds = [[] for _ in range(5)]
    for group in ordered:
        min(folds, key=len).extend(groups[group])
    return [np.sort(fold) for fold in folds]


def validate(features, labels, folds):
    names = FEATURE_NAMES + TEMPORAL_FEATURES
    scores, slopes = {}, {}
    ids = np.arange(len(labels))
    for model_name, predictors in MODELS.items():
        selected = features[:, [names.index(name) for name in predictors]]
        predicted = np.empty_like(labels)
        fold_slopes = []
        for test in folds:
            train = np.setdiff1d(ids, test)
            if predictors:
                model = fit(selected[train], labels[train])
                predicted[test] = model.predict(selected[test])
                fold_slopes.append(model.slopes)
            else:
                predicted[test] = labels[train].mean(axis=0)
        scores[model_name] = {
            axis: {**metrics(labels[:, i], predicted[:, i], bool(predictors)),
                   "spearman_rho": float(spearmanr(labels[:, i], predicted[:, i]).statistic)
                   if predictors else None}
            for i, axis in enumerate(AXES)
        }
        if predictors:
            slopes[model_name] = {
                axis: {name: [float(coefficients[j, i]) for coefficients in fold_slopes]
                       for j, name in enumerate(predictors)}
                for i, axis in enumerate(AXES)
            }
    return scores, slopes


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--archive", type=Path, required=True)
    parser.add_argument("--report", type=Path, required=True)
    args = parser.parse_args()
    if args.archive.resolve() == args.report.resolve():
        parser.error("Archive and report must be different files")
    with args.archive.open("rb") as file:
        digest = hashlib.file_digest(file, "sha256").hexdigest()
    if digest != ARCHIVE_SHA256:
        parser.error("Archive SHA-256 does not match the verified official download")
    records, features, labels, rank_audits = read_originals(args.archive)
    folds = author_folds(records)
    results, slopes = validate(features, labels, folds)
    report = {
        "dataset_url": DATASET_URL,
        "paper_url": PAPER_URL,
        "archive_sha256": digest,
        "subset": "600 original mono clips, excluding all mixtures and attenuated source variants",
        "labels": "One perceived-emotion rank per axis per clip. Use the published rank-derived ratings, "
                  "which approximately equal 1-2*(r-1)/1213. Spearman uses the ordering. Pearson, MAE and "
                  "R-squared use equal rank spacing by convention. "
                  "This benchmark does not estimate felt arousal or a time-varying causal control law.",
        "rank_audit": rank_audits,
        "validation": "Five disjoint Freesound uploader groups. Balance whole groups by clip count, with "
                      "seeded tie order. Uploader separation does not establish acoustic independence of "
                      "recordings uploaded by different accounts.",
        "feature_notes": {
            "rms_peak_rate_hz": "20 ms AC RMS blocks, 20 ms Gaussian smoothing in relative dB; "
                                "prominence ≥ 4 dB, floor −35 dB relative to maximum, separation ≥ 250 ms. "
                                "Counts envelope peaks per second, not manually labeled foreground events.",
            "rms_rise_p90_db_per_second": "90th percentile of nonnegative smoothed envelope dB slopes. "
                                          "Describes abrupt rises in the full clip, not event attack timestamps.",
            "limits": "The two envelope proxies depend on the mixture, recording content and detector definition. "
                      "Renderer event counts and attack control are separate quantities.",
        },
        "clips": len(records),
        "distinct_uploaders": len({row["author"] for row in records}),
        "nature_category_retrieval_terms": dict(Counter(row["search_term"] for row in records
                                                        if row["category"] == "nature")),
        "fold_seed": FOLD_SEED,
        "ridge": RIDGE,
        "folds": [[records[i]["source_id"] for i in fold] for fold in folds],
        "models": {name: {"predictors": list(MODELS[name]), "metrics": scores}
                   for name, scores in results.items()},
        "standardized_fold_slopes": slopes,
        "arousal_r_threshold": AROUSAL_R_THRESHOLD,
        "arousal_r_threshold_pass": {
            name: scores["arousal"]["pearson_r"] >= AROUSAL_R_THRESHOLD
            for name, scores in results.items() if MODELS[name]
        },
    }
    write_json(args.report, report)
    for name, scores in results.items():
        arousal = scores["arousal"]
        print(f"{name}: arousal r={arousal['pearson_r']}, rho={arousal['spearman_rho']}, MAE={arousal['mae']:.4f}")


if __name__ == "__main__":
    main()
