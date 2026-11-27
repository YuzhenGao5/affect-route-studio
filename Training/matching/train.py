"""Train the Sound2Hap matching model. Run with a full local dataset checkout."""
import argparse
import csv
import json
from pathlib import Path

import numpy as np
from openpyxl import load_workbook
from scipy.io import wavfile
from sklearn.ensemble import GradientBoostingRegressor


REVISION = "454d90c564d999a3ccf2446e99028c5d22912931"
METHODS = ("freqshift", "hapticgen", "percept", "pitchmatch")
BINS = 32
FIELD_NAMES = ["logRms", "logRoughnessHz", "logZeroCrossingsHz", "envelopeVariation",
               "relativeEnvelopeMotion", "quietFraction"]
FEATURE_NAMES = ([f"audio_{x}" for x in FIELD_NAMES] +
                 [f"vibration_{x}" for x in FIELD_NAMES] +
                 ["envelopeCorrelation", "envelopeDistance", "onsetCorrelation"])
PROJECT = Path(__file__).resolve().parents[2]


def describe(samples, rate):
    if len(samples) < BINS or rate <= 0:
        raise ValueError("At least 32 mono samples and a positive rate are needed")
    boundaries = np.arange(BINS + 1, dtype=np.int64) * len(samples) // BINS
    squares = samples * samples
    means = np.add.reduceat(squares, boundaries[:-1]) / np.diff(boundaries)
    envelope = np.sqrt(means)
    mean = envelope.mean()
    rms = np.sqrt(squares.mean())
    delta = np.diff(samples)
    transitions = np.count_nonzero((samples[:-1] >= 0) != (samples[1:] >= 0))
    normalized = envelope / max(1e-8, mean)
    values = [
        np.log1p(100 * rms),
        np.log1p(rate * np.sqrt(np.mean(delta * delta)) / max(1e-8, rms)),
        np.log1p(rate * transitions / (len(samples) - 1)),
        np.std(normalized),
        np.mean(np.abs(np.diff(normalized))),
        np.mean(normalized < .25),
    ]
    return values, normalized


def correlate(x, y):
    a, b = x - x.mean(), y - y.mean()
    return a.dot(b) / max(1e-8, np.sqrt(a.dot(a) * b.dot(b)))


def pair(audio, vibration):
    a, x = audio
    h, y = vibration
    onset_x = np.maximum(0, np.diff(x))
    onset_y = np.maximum(0, np.diff(y))
    return a + h + [correlate(x, y), np.mean(np.abs(x - y)), correlate(onset_x, onset_y)]


def read_wav(path):
    rate, wave = wavfile.read(path)
    if wave.dtype == np.int16:
        wave = wave.astype(np.float64) / 32768
    elif wave.dtype == np.int32:
        wave = wave.astype(np.float64) / 2147483648
    elif wave.dtype.kind == "f":
        wave = wave.astype(np.float64)
    else:
        raise ValueError(f"Unsupported WAV format {path} {wave.dtype}")
    if wave.ndim == 2:
        wave = wave.mean(axis=1)
    return describe(wave, rate)


def load_dataset(root):
    ratings = load_workbook(root / "Final_ratings_1000_clips.xlsx", read_only=True,
                            data_only=True)
    rows = ratings.active.values
    headers = next(rows)
    column = [headers.index("rating_" + name) for name in METHODS]
    labels = {r[0]: [float(r[i]) / 100 for i in column] for r in rows}
    ratings.close()
    x, y, fold, source, clip = [], [], [], [], []
    with (root / "metadata.csv").open(encoding="utf-8-sig", newline="") as f:
        for r in csv.DictReader(f):
            key = Path(r["file_name"]).stem
            fold_id, original, *_ = key.split("-")
            audio = read_wav(root / r["file_name"])
            for idx, method in enumerate(METHODS):
                x.append(pair(audio, read_wav(root / r[method])))
                y.append(labels[key][idx])
                fold.append(int(fold_id))
                source.append(original)
                clip.append(key)
    x, y, fold, source, clip = map(np.asarray, (x, y, fold, source, clip))
    if len(x) != 4000 or len(np.unique(clip)) != 1000 or not np.all(np.isfinite(x)):
        raise ValueError("Expected 1000 complete four-way comparisons")
    if not np.all(np.isfinite(y)) or np.any((y < 0) | (y > 1)):
        raise ValueError("Invalid match rating")
    return x, y, fold, source, clip


def fit(x, y):
    # Small trees support direct inference in Unity without an external runtime.
    return GradientBoostingRegressor(n_estimators=72, max_depth=2,
                                     min_samples_leaf=18, learning_rate=.065,
                                     random_state=20261127).fit(x, y)


def export(model):
    trees = []
    for estimator in model.estimators_[:, 0]:
        t = estimator.tree_
        trees.append(dict(feature=t.feature.tolist(), threshold=t.threshold.tolist(),
                          left=t.children_left.tolist(), right=t.children_right.tolist(),
                          value=t.value[:, 0, 0].tolist()))
    return dict(schemaVersion=1, datasetRevision=REVISION, featureNames=FEATURE_NAMES,
                bias=float(model.init_.constant_.item()), rate=model.learning_rate, trees=trees)


def exported_predict(model, x):
    prediction = model["bias"]
    x = x.astype(np.float32)  # sklearn tree traversal uses float32 features
    for tree in model["trees"]:
        i = 0
        while tree["left"][i] >= 0:
            i = tree["left"][i] if x[tree["feature"][i]] <= tree["threshold"][i] else tree["right"][i]
        prediction += model["rate"] * tree["value"][i]
    return np.clip(prediction, 0, 1)


def metrics(y, preds):
    yy, pp = y.reshape(-1, 4), preds.reshape(-1, 4)
    chosen = yy[np.arange(len(yy)), np.argmax(pp, axis=1)]
    return dict(maePoints=float(np.mean(np.abs(y - preds)) * 100),
                selectedMeanRatingPoints=float(chosen.mean() * 100),
                bestOrTiedShare=float(np.mean(chosen == yy.max(axis=1))))


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("data", type=Path)
    p.add_argument("--out", type=Path, default=PROJECT / "Assets/Resources/AffectToolkit/match_model.json")
    p.add_argument("--metrics", type=Path, default=Path(__file__).with_name("metrics.json"))
    args = p.parse_args()
    x, y, fold, source, clips = load_dataset(args.data)
    # Two source IDs occur in two of the published filename folds. Keep every
    # take of each ID in the earliest such fold to prevent source leakage.
    by_source = {s: int(fold[source == s].min()) for s in np.unique(source)}
    grouped = np.asarray([by_source[s] for s in source])
    reassigned = sorted(set(source[grouped != fold].tolist()))
    fold = grouped
    oof, mean_baseline, method_baseline = (np.empty_like(y) for _ in range(3))
    counts = []
    for k in range(1, 6):
        test = fold == k
        train = ~test
        if set(source[test]) & set(source[train]):
            raise ValueError("Source recording crosses dataset folds")
        model = fit(x[train], y[train])
        oof[test] = np.clip(model.predict(x[test]), 0, 1)
        mean_baseline[test] = y[train].mean()
        method_baseline[test] = np.tile(y[train].reshape(-1, 4).mean(axis=0), test.sum() // 4)
        counts.append(dict(fold=k, testClips=len(np.unique(clips[test])),
                           testSources=len(set(source[test]))))
    model = fit(x, y)
    doc = export(model)
    np.testing.assert_allclose([exported_predict(doc, row) for row in x],
                               np.clip(model.predict(x), 0, 1), atol=1e-7)
    result = dict(labels="averaged match ratings from two reviewers, points 0-100",
                  clips=len(set(clips)), sourceRecordings=len(set(source)), pairs=len(y),
                  evaluation="five-fold out-of-fold, regrouping overlapping ESC source IDs into earliest fold",
                  sourceIdsReassigned=reassigned,
                  folds=counts, model=metrics(y, oof), meanOnlyBaselineMAEPoints=float(
                      np.abs(y - mean_baseline).mean() * 100),
                  uniformRandomSelectionExpectedRatingPoints=float(y.mean() * 100),
                  algorithmIdentityBaseline=metrics(y, method_baseline))
    args.out.parent.mkdir(parents=True, exist_ok=True)
    args.out.write_text(json.dumps(doc, separators=(",", ":"), allow_nan=False) + "\n")
    args.metrics.write_text(json.dumps(result, indent=2, allow_nan=False) + "\n")
    print(json.dumps(result, indent=2))


if __name__ == "__main__":
    main()
