"""Score foreground recordings by first-person valence without changing event timing."""

import argparse
import csv
import json
import math
from pathlib import Path

import numpy as np
from scipy.stats import spearmanr


SEED = 73
RIDGE = 1.0
BOOTSTRAP_REPEATS = 2000
TRAIN_FIELDS = ("clip_id", "audio_path", "category", "source_group", "valence", "activation", "activation_kind", "rms_dbfs")
SCORE_FIELDS = ("clip_id", "audio_path", "category", "theme", "valence_score", "arousal_score", "activation_kind",
                "activation_score_source", "category_known", "valence_score_source", "category_valence_prior",
                "clap_valence_diagnostic")


def read_manifest(path, required):
    with path.open(encoding="utf-8-sig", newline="") as file:
        reader = csv.DictReader(file)
        if not set(required).issubset(reader.fieldnames or ()):
            raise ValueError(f"Missing manifest columns: {', '.join(sorted(set(required) - set(reader.fieldnames or ())))}")
        rows = list(reader)
    if not rows or len({row["clip_id"] for row in rows}) != len(rows):
        raise ValueError("Manifest clip IDs must be unique and nonempty.")
    for row in rows:
        if any(not (row.get(key) or "").strip() for key in required):
            raise ValueError(f"A required field is empty for clip {row['clip_id']!r}.")
        row["audio_path"] = str((path.parent / row["audio_path"]).resolve())
    return rows


def unit_range(values, name):
    array = np.asarray(values, dtype=float)
    if not np.isfinite(array).all() or np.any(np.abs(array) > 1):
        raise ValueError(f"{name} must be finite and use the [-1, 1] scale.")
    return array


def read_embeddings(path, ids):
    if path is None:
        return None, None
    with np.load(path, allow_pickle=False) as cache:
        keys, values = cache["clip_ids"].tolist(), np.asarray(cache["embeddings"], dtype=float)
        identity = {name: str(cache[name].item()) for name in ("model_id", "revision")}
    if (values.ndim != 2 or not values.shape[1] or len(keys) != len(set(keys)) or len(keys) != len(values)
            or not np.isfinite(values).all() or not set(ids).issubset(keys)):
        raise ValueError("The embedding cache must cover every clip with a finite, unique row.")
    positions = {key: i for i, key in enumerate(keys)}
    selected = values[[positions[key] for key in ids]]
    sizes = np.linalg.norm(selected, axis=1, keepdims=True)
    if np.any(sizes <= 1e-10):
        raise ValueError("CLAP embedding rows must have nonzero length.")
    return selected / sizes, identity


def make_folds(groups):
    unique = np.unique(groups)
    if len(unique) < 5:
        raise ValueError("Need at least five independent sources for grouped validation.")
    order = np.random.default_rng(SEED).permutation(unique)
    by_group = {group: np.flatnonzero(groups == group).tolist() for group in order}
    folds = [[] for _ in range(5)]
    for group in sorted(order, key=lambda key: -len(by_group[key])):
        min(folds, key=len).extend(by_group[group])
    return [np.array(sorted(fold)) for fold in folds]


def fit_category(categories, values):
    counts = {}
    for category in np.unique(categories):
        take = values[categories == category]
        counts[category] = {"count": len(take), "mean": float(take.mean()),
                            "sd": float(take.std(ddof=1)) if len(take) > 1 else None}
    return {"global_mean": float(values.mean()), "categories": counts}


def predict_category(categories, prior):
    return np.array([prior["categories"].get(key, {}).get("mean", prior["global_mean"]) for key in categories])


def ridge(features, values, alpha=RIDGE):
    center = features.mean(axis=0)
    training = features - center
    mean = values.mean()
    if len(training) < training.shape[1]:
        dual = np.linalg.solve(training @ training.T + alpha * np.eye(len(training)), values - mean)
        coefficients = training.T @ dual
    else:
        coefficients = np.linalg.solve(training.T @ training + alpha * np.eye(training.shape[1]),
                                       training.T @ (values - mean))
    return {"center": center.tolist(), "mean": float(mean), "coefficients": coefficients.tolist()}


def predict_ridge(features, model):
    return np.clip(model["mean"] + (features - model["center"]) @ model["coefficients"], -1., 1.)


def adjusted_target(train_covariates, train_valence):
    reference = train_covariates.mean(axis=0)
    scale = np.maximum(train_covariates.std(axis=0), 1e-10)
    x = (train_covariates - reference) / scale
    fit = ridge(x, train_valence)
    return {"reference": reference.tolist(), "scale": scale.tolist(), "coefficients": fit["coefficients"]}


def apply_adjustment(values, covariates, nuisance):
    x = (covariates - nuisance["reference"]) / nuisance["scale"]
    return np.clip(values - x @ nuisance["coefficients"], -1., 1.)


def rho(first, second):
    if np.ptp(first) <= 1e-10 or np.ptp(second) <= 1e-10:
        return None
    return float(spearmanr(first, second).statistic)


def metrics(observed, estimates):
    return {"mae": float(np.mean(np.abs(observed - estimates))), "spearman_rho": rho(observed, estimates)}


def matched_pairs(observed, predictions, covariates, categories, groups, fold_index):
    left, right = np.triu_indices(len(observed), k=1)
    eligible = ((categories[left] == categories[right]) & (groups[left] != groups[right])
                & (fold_index[left] == fold_index[right])
                & (np.abs(covariates[left, 0] - covariates[right, 0]) <= .20)
                & (np.abs(covariates[left, 1] - covariates[right, 1]) <= 3.)
                & (np.abs(observed[left] - observed[right]) >= .10))
    left, right = left[eligible], right[eligible]
    target = np.sign(observed[left] - observed[right])
    results = {}
    for name, value in predictions.items():
        diff = value[left] - value[right]
        matched = np.where(np.abs(diff) <= 1e-10, .5, np.sign(diff) == target)
        results[name] = float(np.mean(matched)) if len(matched) else None
    return {"pair_count": len(target), "agreement": results,
            "rules": "Same category and held-out fold, different source groups, activation gap <=0.20, RMS gap <=3 dB, "
                     "first-person valence gap >=0.10; ties count as half."}


def paired_mae(observed, model, baseline, groups):
    difference = np.abs(observed - model) - np.abs(observed - baseline)
    keys, indices = np.unique(groups, return_inverse=True)
    totals = np.bincount(indices, weights=difference)
    sizes = np.bincount(indices)
    draws = np.random.default_rng(SEED + 1).integers(len(keys), size=(BOOTSTRAP_REPEATS, len(keys)))
    deltas = totals[draws].sum(axis=1) / sizes[draws].sum(axis=1)
    return {"delta_model_minus_baseline": float(difference.mean()),
            "bootstrap_95_ci": np.quantile(deltas, [.025, .975]).tolist()}


def validate(rows, categories, groups, valence, covariates, embeddings, activation_cutoff):
    adjusted = np.empty_like(valence)
    fold_index = np.empty(len(valence), dtype=int)
    predictions = {key: np.empty_like(valence)
                   for key in ("category_mean", "category_conditioned", "negative_activation_prediction")}
    if embeddings is not None:
        predictions["clap_adjusted"] = np.empty_like(valence)
    folds = make_folds(groups)
    for fold, holdout in enumerate(folds):
        fold_index[holdout] = fold
        train = np.setdiff1d(np.arange(len(rows)), holdout)
        prior = fit_category(categories[train], valence[train])
        predictions["category_mean"][holdout] = predict_category(categories[holdout], prior)
        nuisance = adjusted_target(covariates[train], valence[train])
        adjusted[holdout] = apply_adjustment(valence[holdout], covariates[holdout], nuisance)
        reference_target = apply_adjustment(valence[train], covariates[train], nuisance)
        predictions["category_conditioned"][holdout] = predict_category(
            categories[holdout], fit_category(categories[train], reference_target))
        if embeddings is None:
            estimate = predict_category(categories[holdout], fit_category(categories[train], covariates[train, 0]))
        else:
            predictions["clap_adjusted"][holdout] = predict_ridge(embeddings[holdout], ridge(embeddings[train], reference_target))
            estimate = predict_ridge(embeddings[holdout], ridge(embeddings[train], covariates[train, 0]))
        predictions["negative_activation_prediction"][holdout] = -estimate

    observed_scores = {name: metrics(valence, pred) for name, pred in predictions.items()}
    adjusted_scores = {name: metrics(adjusted, pred) for name, pred in predictions.items()}
    pairs = matched_pairs(valence, predictions, covariates, categories, groups, fold_index)
    comparisons = {}
    preferred = "category_conditioned"
    if embeddings is not None:
        for name in ("category_conditioned", "negative_activation_prediction"):
            comparisons[name] = paired_mae(adjusted, predictions["clap_adjusted"], predictions[name], groups)
        # Require evidence of better semantic prediction and better observed matched ranking.
        if (all(item["bootstrap_95_ci"][1] < 0 for item in comparisons.values())
                and pairs["pair_count"] and pairs["agreement"]["clap_adjusted"] > .5):
            preferred = "clap_adjusted"
    predicted_activation = -predictions["negative_activation_prediction"]
    accepted = predicted_activation <= activation_cutoff
    observed_high = covariates[:, 0] > activation_cutoff
    return {"fold_sizes": [len(fold) for fold in folds], "independent_source_groups": len(np.unique(groups)),
            "observed_valence": observed_scores, "activation_and_level_adjusted_valence": adjusted_scores,
            "clap_adjusted_paired_mae": comparisons, "within_category_controlled_pairs": pairs,
            "negative_baseline_predictor": "CLAP activation head" if embeddings is not None else "category means for activation",
            "activation_validation": {**metrics(covariates[:, 0], predicted_activation),
                                      "screen_threshold": activation_cutoff, "predicted_low_count": int(accepted.sum()),
                                      "observed_high_among_predicted_low": int((accepted & observed_high).sum())},
            "deployment": preferred,
            "deployment_rule": "CLAP must beat both baselines on adjusted MAE at the group bootstrap 95% level and "
                               "exceed chance on cross-source matched pairs.",
            "folds": [[rows[i]["clip_id"] for i in fold] for fold in folds]}


def save_csv(path, fields, rows):
    with path.open("w", encoding="utf-8", newline="") as file:
        writer = csv.DictWriter(file, fieldnames=fields, lineterminator="\n")
        writer.writeheader()
        writer.writerows(rows)


def train(args):
    rows = read_manifest(args.manifest, TRAIN_FIELDS)
    categories = np.array([row["category"] for row in rows])
    groups = np.array([row["source_group"] for row in rows])
    valence = unit_range([row["valence"] for row in rows], "Valence")
    activation = unit_range([row["activation"] for row in rows], "Activation")
    kinds = {row["activation_kind"] for row in rows}
    rms = np.array([float(row["rms_dbfs"]) for row in rows])
    if len(kinds) != 1 or not np.isfinite(rms).all():
        raise ValueError("Fit one activation type at a time and supply finite digital RMS levels.")
    embeddings, identity = read_embeddings(args.embeddings, [row["clip_id"] for row in rows])
    covariates = np.column_stack((activation, rms))
    activation_kind = kinds.pop()
    cutoff = args.activation_cutoff
    if cutoff is None:
        cutoff = -.2 if activation_kind == "startlingness" else 0.
    if not math.isfinite(cutoff) or not -1. <= cutoff <= 1.:
        raise ValueError("Activation cutoff must be between -1 and 1.")
    report = validate(rows, categories, groups, valence, covariates, embeddings, cutoff)
    prior = fit_category(categories, valence)
    activity_prior = fit_category(categories, activation)
    nuisance = adjusted_target(covariates, valence)
    conditioned = apply_adjustment(valence, covariates, nuisance)
    semantic_prior = fit_category(categories, conditioned)
    model = {"schema_version": 1, "clip_count": len(rows), "activation_kind": activation_kind,
             "stage": "category_and_clap_evaluated" if embeddings is not None else "category_baseline",
             "deployment": report["deployment"], "category_prior": prior, "category_activation_prior": activity_prior,
             "conditioned_category_prior": semantic_prior, "training_adjustment": nuisance, "embedding_identity": identity}
    if embeddings is not None:
        model["clap_valence"] = ridge(embeddings, conditioned)
        model["clap_activation"] = ridge(embeddings, activation)
    args.output.mkdir(parents=True, exist_ok=True)
    (args.output / "foreground-model.json").write_text(json.dumps(model, indent=2, ensure_ascii=False, allow_nan=False) + "\n",
                                                     encoding="utf-8")
    (args.output / "foreground-validation.json").write_text(json.dumps(report, indent=2, ensure_ascii=False, allow_nan=False) + "\n",
                                                          encoding="utf-8")
    category_fields = ("category", "clip_count", "valence_mean", "valence_sd", "valence_at_reference_activation_and_level", "activation_mean")
    save_csv(args.output / "category-priors.csv", category_fields,
             ({"category": category, "clip_count": stats["count"], "valence_mean": stats["mean"],
               "valence_sd": stats["sd"], "valence_at_reference_activation_and_level": semantic_prior["categories"][category]["mean"],
               "activation_mean": activity_prior["categories"][category]["mean"]}
              for category, stats in prior["categories"].items()))
    print(f"Validated {len(rows)} clips from {report['independent_source_groups']} independent groups. "
          f"Deploying {report['deployment']}.")


def score(args):
    model = json.loads(args.model.read_text(encoding="utf-8"))
    rows = read_manifest(args.manifest, ("clip_id", "audio_path", "category"))
    categories = np.array([row["category"] for row in rows])
    embeddings, identity = read_embeddings(args.embeddings, [row["clip_id"] for row in rows])
    if embeddings is not None and model["embedding_identity"] != identity:
        raise ValueError("Candidate embeddings must use the identical CLAP model revision as training.")
    prior = model["conditioned_category_prior"]
    category_values = predict_category(categories, prior)
    valence = category_values
    source = model["deployment"]
    diagnostic = predict_ridge(embeddings, model["clap_valence"]) if embeddings is not None else None
    if source == "clap_adjusted":
        if diagnostic is None:
            raise ValueError("Candidate CLAP embeddings are needed for the deployed model.")
        valence = diagnostic
    estimate = predict_ridge(embeddings, model["clap_activation"]) if embeddings is not None else None
    score_rows = []
    for i, row in enumerate(rows):
        given = (row.get("activation") or "").strip()
        if given:
            if row.get("activation_kind") != model["activation_kind"]:
                raise ValueError("Candidate activation scores must use the model's activation type.")
            activity = float(unit_range([given], "Candidate activation")[0])
            origin = "measured"
        elif estimate is not None:
            activity, origin = float(estimate[i]), "clap_predicted"
        else:
            raise ValueError("Supply measured activation or candidate CLAP embeddings before screening new audio.")
        given_valence = (row.get("valence") or "").strip()
        v = float(unit_range([given_valence], "Candidate valence")[0]) if given_valence else float(valence[i])
        score_rows.append({"clip_id": row["clip_id"], "audio_path": row["audio_path"], "category": row["category"],
                           "theme": row.get("theme", ""), "valence_score": v, "arousal_score": activity,
                           "activation_kind": model["activation_kind"], "activation_score_source": origin,
                           "category_known": row["category"] in prior["categories"],
                           "valence_score_source": "measured" if given_valence else source,
                           "category_valence_prior": float(category_values[i]),
                           "clap_valence_diagnostic": None if diagnostic is None else float(diagnostic[i])})
    args.output.parent.mkdir(parents=True, exist_ok=True)
    save_csv(args.output, SCORE_FIELDS, score_rows)
    print(f"Wrote foreground scores for {len(rows)} candidate clips.")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    for command, handler in (("train", train), ("score", score)):
        sub = commands.add_parser(command)
        sub.add_argument("--manifest", type=Path, required=True)
        sub.add_argument("--embeddings", type=Path)
        sub.add_argument("--output", type=Path, required=True)
        if command == "score":
            sub.add_argument("--model", type=Path, required=True)
        else:
            sub.add_argument("--activation-cutoff", type=float)
        sub.set_defaults(handler=handler)
    args = parser.parse_args()
    try:
        args.handler(args)
    except (KeyError, OSError, TypeError, ValueError) as error:
        parser.error(str(error))


if __name__ == "__main__":
    main()
