"""Fit a group-level haptic response surface using public FeelMusic ratings."""

import argparse
import hashlib
import json
import tempfile
from pathlib import Path
from urllib.request import urlopen

import numpy as np
from scipy.io import loadmat


HERE = Path(__file__).resolve().parent
ASSET = HERE.parent.parent / "Assets/Resources/AffectToolkit/haptic_model.json"
DATA = "https://data.bris.ac.uk/datasets/1vj7fcw8m7gzl2uo35fsb3l4zn/Experiment%201/"
DOI = "10.5523/bris.1vj7fcw8m7gzl2uo35fsb3l4zn"
STIMULI = "Stimuli/STIMULIpart1.mat"
RESPONSES = "Participant%20Responses/Participant_Responses_Part1.mat"
HASHES = {
    STIMULI: "75ef5930d6f4c17cb27d8eea663fb3836a28a0f8273cbec668b4d66930b05651",
    RESPONSES: "d09d806d65d62cd0994aab7fc340a50c6dd91891450821dbe8693d1ef4ea3030",
}
AXES = ["valence", "arousalProxy"]


def public_file(cache, source):
    path = cache / Path(source).name
    if path.exists():
        content = path.read_bytes()
    else:
        with urlopen(DATA + source, timeout=60) as response:
            content = response.read()
    if hashlib.sha256(content).hexdigest() != HASHES[source]:
        raise ValueError(f"Unexpected SHA-256 for {source}. Check {path} against data.bris.")
    if not path.exists():
        cache.mkdir(parents=True, exist_ok=True)
        with tempfile.NamedTemporaryFile(dir=cache, delete=False) as temp:
            temp.write(content)
        Path(temp.name).replace(path)
    return path


def load_study(cache):
    stimuli = loadmat(public_file(cache, STIMULI), simplify_cells=True)["STIMULIpart1"]
    people = loadmat(public_file(cache, RESPONSES), simplify_cells=True)["SORTED_DATA1"]
    simple = [s for s in stimuli if s.get("type") in ("sin", "square")]
    indices = {s["name"]: i for i, s in enumerate(simple)}
    if len(indices) != 42 or len(simple) != len(indices) or len(people) != 20:
        raise ValueError("Unexpected FeelMusic block design")
    ratings = np.full((len(people), len(simple), 2), np.nan)
    for participant, trials in enumerate(people):
        seen = set()
        for name, x, y in zip(trials["names"], trials["xVals"], trials["yVals"], strict=True):
            if name not in indices:
                continue
            if name in seen:
                raise ValueError(f"Duplicate condition {name} for participant {participant + 1}")
            seen.add(name)
            # Coordinates outside the 700px rating window cannot define a valid response.
            if 0 <= x <= 700 and 0 <= y <= 700:
                ratings[participant, indices[name]] = [x / 350.0 - 1, 1 - y / 350.0]
        if seen != set(indices):
            raise ValueError(f"Incomplete stimulus list for participant {participant + 1}")
    return simple, ratings


def features(stimuli):
    # Scales reflect the fixed seven-frequency and three-amplitude factorial design.
    hz = (np.log2([s["freq"] for s in stimuli]) - 4) / 3
    amp = np.array([float(s["amp"]) - 3 for s in stimuli])
    square = np.array([1.0 if s["type"] == "square" else -1.0 for s in stimuli])
    return np.column_stack([
        np.ones(len(hz)), hz, hz ** 2, amp, square, amp * hz, square * hz, square * amp
    ])


def fit(x, y):
    penalty = np.eye(x.shape[1])  # Fixed ridge penalty. The intercept remains unpenalized.
    penalty[0, 0] = 0.0
    return np.linalg.solve(x.T @ x + penalty, x.T @ y)


def predict(x, weights):
    return np.clip(x @ weights, -1, 1)


def errors(target, predictions, baseline):
    def mae(values):
        per_axis = np.nanmean(np.abs(target - values).reshape(-1, 2), axis=0)
        return {axis: round(float(v), 6) for axis, v in zip(AXES, per_axis)}
    return {"modelMAE": mae(predictions), "trainingMeanMAE": mae(baseline)}


def validate(x, ratings):
    # Each left-out condition withholds all of its participant ratings.
    targets = np.nanmean(ratings, axis=0)
    group_predictions = np.empty_like(targets)
    group_baseline = np.empty_like(targets)
    for condition in range(len(x)):
        train = np.arange(len(x)) != condition
        group_predictions[condition] = predict(x[condition], fit(x[train], targets[train]))
        group_baseline[condition] = targets[train].mean(axis=0)

    # Separate question: transfer of a group fit to an unseen person's individual ratings.
    person_predictions = np.empty_like(ratings)
    person_baseline = np.empty_like(ratings)
    for person in range(len(ratings)):
        train = np.arange(len(ratings)) != person
        group = np.nanmean(ratings[train], axis=0)
        person_predictions[person] = predict(x, fit(x, group))
        person_baseline[person] = group.mean(axis=0)
    return {
        "leaveOneStimulusOutGroupMean": errors(targets, group_predictions, group_baseline),
        "leaveOneParticipantOutIndividual": errors(ratings, person_predictions, person_baseline),
    }


def write_json(path, value):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(value, indent=2, allow_nan=False) + "\n", encoding="utf-8")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--cache", type=Path, required=True, help="Directory for the two public MAT files")
    parser.add_argument("--output", type=Path, default=ASSET)
    parser.add_argument("--metrics", type=Path, default=HERE / "metrics.json")
    args = parser.parse_args()
    stimuli, ratings = load_study(args.cache)
    x = features(stimuli)
    weights = fit(x, np.nanmean(ratings, axis=0))
    candidates = []
    for item, (valence, arousal) in zip(stimuli, predict(x, weights)):
        candidates.append({
            "id": Path(item["name"]).stem,
            "shape": "sine" if item["type"] == "sin" else "square",
            "frequency": float(item["freq"]),
            "amplitude": item["amp"] / 4.0,
            "valence": round(float(valence), 6),
            "arousal": round(float(arousal), 6),
        })
    model = {"schemaVersion": 1, "sourceDoi": DOI, "candidates": candidates}
    metrics = {
        "datasetDoi": DOI,
        "filesSHA256": HASHES,
        "participants": len(ratings),
        "conditions": len(stimuli),
        "usableRatings": int(np.isfinite(ratings[..., 0]).sum()),
        "outOfWindowRatingsExcluded": int(np.isnan(ratings[..., 0]).sum()),
        "ridgeAlpha": 1,
        "evaluation": validate(x, ratings),
        "candidateRanges": {
            key: [min(c[key] for c in candidates), max(c[key] for c in candidates)]
            for key in ("valence", "arousal")
        },
    }
    write_json(args.output, model)
    write_json(args.metrics, metrics)
    print(json.dumps(metrics, indent=2))


if __name__ == "__main__":
    main()
