"""Fit and sample a theme pack's class-conditional environmental sound model."""

import argparse
import csv
import hashlib
import json
import math
import tempfile
import time
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
from urllib.request import urlopen

import numpy as np
from scipy import signal
from scipy.fft import dct, idct
from scipy.io import wavfile

HERE = Path(__file__).resolve().parent
BANK = HERE.parent.parent / "Assets/Resources/AffectToolkit/Coast"
RESOURCES = HERE.parent.parent / "Assets/Resources"
CATALOG = RESOURCES / "AffectToolkit/themes.json"
REVISION = "33c8ce9eb2cf0b1c2f8bcf322eb349b6be34dbb6"
BASE = f"https://raw.githubusercontent.com/karolpiczak/ESC-50/{REVISION}/"
CLASSES = ("sea_waves", "wind", "rain")
EDGES = (45, 110, 220, 440, 800, 1400, 2400, 4000, 5900, 7650)
RATE = 16000
FRAMES = 25
COEFFICIENTS = 10
RENDERS = [("sea_waves", 1), ("sea_waves", 2), ("sea_waves", 3),
           ("wind", 1), ("wind", 2), ("rain", 1)]
STEPS = 40


def load_pack(theme_id):
    catalog = json.loads(CATALOG.read_text(encoding="utf-8"))
    packs = [pack for pack in catalog["themes"] if pack["id"] == theme_id]
    if len(packs) != 1:
        raise ValueError(f"Expected exactly one theme {theme_id!r} in {CATALOG}")
    pack = packs[0]
    if len(pack["categories"]) < 1 or len(set(pack["categories"])) != len(pack["categories"]):
        raise ValueError(f"Invalid or repeated sound categories in {theme_id!r}")
    return pack


def fetch(cache, relative):
    path = cache / relative
    if not path.exists():
        path.parent.mkdir(parents=True, exist_ok=True)
        for attempt in range(3):
            try:
                with urlopen(BASE + relative, timeout=40) as reply:
                    data = reply.read()
                break
            except OSError:
                if attempt == 2:
                    raise
                time.sleep(1 + attempt)
        with tempfile.NamedTemporaryFile(dir=path.parent, delete=False) as temp:
            temp.write(data)
        Path(temp.name).replace(path)
    return path


def filters():
    return [signal.butter(3, (low, high), btype="bandpass", fs=RATE, output="sos")
            for low, high in zip(EDGES, EDGES[1:])]


def encode(path, bank):
    sr, pcm = wavfile.read(path)
    if pcm.dtype != np.int16 or pcm.ndim != 1 or len(pcm) != sr * 5:
        raise ValueError(f"Unexpected ESC-50 WAV format: {path}")
    divisor = math.gcd(sr, RATE)
    audio = signal.resample_poly(pcm.astype(float) / 32768, RATE // divisor, sr // divisor)
    envelopes = []
    for filt in bank:
        frames = signal.sosfilt(filt, audio).reshape(FRAMES, -1)
        rms = np.sqrt(np.mean(frames ** 2, axis=1))
        envelopes.append(np.log(np.maximum(rms, 2e-5)))
    return dct(envelopes, axis=1, norm="ortho")[:, :COEFFICIENTS].reshape(-1)


def load_data(cache, classes=CLASSES):
    with fetch(cache, "meta/esc50.csv").open(encoding="utf-8-sig", newline="") as source:
        rows = [r for r in csv.DictReader(source) if r["category"] in classes]
    if any(sum(r["category"] == label for r in rows) != 40 for label in classes):
        raise ValueError(f"Expected 40 ESC-50 clips for each category in {classes}")
    bank = filters()

    def get(row):
        return encode(fetch(cache, "audio/" + row["filename"]), bank)

    with ThreadPoolExecutor(max_workers=6) as pool:
        values = np.stack(list(pool.map(get, rows)))
    return rows, values


def fit(values, labels, classes=CLASSES):
    centers, eigvals, eigvecs = [], [], []
    # Estimate the best linear denoiser's covariance, with diagonal shrinkage
    # to keep 90-dimensional estimates stable for 32 training clips per class.
    for cls in classes:
        subset = values[labels == cls]
        centers.append(subset.mean(axis=0))
        cov = np.cov(subset, rowvar=False)
        cov = 0.65 * cov + 0.35 * np.diag(np.diag(cov))
        ev, vec = np.linalg.eigh(cov)
        eigvals.append(np.maximum(ev, 1e-7))
        eigvecs.append(vec)
    return dict(centers=np.stack(centers), eigvals=np.stack(eigvals), eigvecs=np.stack(eigvecs))


def denoise(model, cls, noisy, a):
    """Least-squares epsilon prediction under x_t = sqrt(a)x_0 + sqrt(1-a)e."""
    mu = model["centers"][cls]
    ev, vec = model["eigvals"][cls], model["eigvecs"][cls]
    gain = np.sqrt(1 - a) / (a * ev + 1 - a)
    return (((noisy - np.sqrt(a) * mu) @ vec) * gain) @ vec.T


def evaluation(model, heldout, labels, classes=CLASSES):
    rng = np.random.default_rng(10493)
    squared_errors, diagonal_errors = [], []
    for i in range(len(heldout)):
        cls = classes.index(labels[i])
        ev, vec = model["eigvals"][cls], model["eigvecs"][cls]
        variances = (vec ** 2) @ ev
        for a in (0.05, 0.25, 0.5, 0.75, 0.95):
            eps = rng.standard_normal((8, len(heldout[i])))
            noisy = np.sqrt(a) * heldout[i] + np.sqrt(1 - a) * eps
            pred = denoise(model, cls, noisy, a)
            diag_pred = ((noisy - np.sqrt(a) * model["centers"][cls])
                         * np.sqrt(1 - a) / (a * variances + 1 - a))
            squared_errors.append(np.mean((eps - pred) ** 2))
            diagonal_errors.append(np.mean((eps - diag_pred) ** 2))
    return {"noisePredictionMSE": round(float(np.mean(squared_errors)), 6),
            "classDiagonalDenoiserMSE": round(float(np.mean(diagonal_errors)), 6)}


def reference_log_contour(envelope):
    envelope = np.asarray(envelope, dtype=float)
    if (envelope.shape != (FRAMES,) or not np.isfinite(envelope).all()
            or np.min(envelope) < 0 or np.max(envelope) <= 0):
        raise ValueError("The reference must contain 25 finite nonnegative RMS values and nonzero energy")
    levels = np.log(np.maximum(.04, envelope / np.max(envelope)))
    return levels - np.mean(levels)


def log_bands(model, clean):
    coefficients = (clean * model["scale"] + model["offset"]).reshape(len(EDGES) - 1, COEFFICIENTS)
    return np.clip(idct(coefficients, n=FRAMES, axis=1, norm="ortho"), -10.8, -.65)


def guide_estimate(model, clean, reference, strength):
    broadband = .5 * np.log(np.exp(2 * log_bands(model, clean)).sum(axis=0))
    delta = np.clip(reference - (broadband - broadband.mean()), -2, 2)
    delta = dct(delta, norm="ortho")[:COEFFICIENTS]
    return clean + strength * np.tile(delta, len(EDGES) - 1) / model["scale"]


def sample(model, cls, rng, reference_envelope=None):
    # Deterministic DDIM reverse updates from near-unit noise to a clean envelope.
    x = rng.standard_normal(model["centers"].shape[1])
    clock = np.cos(np.linspace(np.arccos(np.sqrt(1e-4)), 0, STEPS + 1)) ** 2
    reference = None if reference_envelope is None else reference_log_contour(reference_envelope)
    for step, (a, previous_a) in enumerate(zip(clock, clock[1:])):
        eps = denoise(model, cls, x, a)
        clean = (x - np.sqrt(1 - a) * eps) / np.sqrt(a)
        if reference is not None and step in (3 * STEPS // 4, STEPS - 1):
            clean = guide_estimate(model, clean, reference, .80 if step == STEPS - 1 else .45)
        x = np.sqrt(previous_a) * clean + np.sqrt(1 - previous_a) * eps
    return np.exp(log_bands(model, x))


def synthesize(envelopes, rng, seconds=6.4):
    samples = int(RATE * seconds)
    track = np.zeros(samples)
    frame_centers = (np.arange(FRAMES) + 0.5) * samples / FRAMES
    positions = np.arange(samples)
    for levels, filt in zip(envelopes, filters()):
        carrier = signal.sosfilt(filt, rng.standard_normal(samples))
        carrier /= max(np.sqrt(np.mean(carrier ** 2)), 1e-9)
        track += carrier * np.interp(positions, frame_centers, levels)
    # Retain the sampled temporal dynamics inside each preview, with similar
    # overall audition levels and a short ramp on either end for clip changes.
    track *= min(0.1 / max(np.sqrt(np.mean(track ** 2)), 1e-9), 0.88 / max(abs(track)))
    ramp = np.sin(np.linspace(0, np.pi / 2, RATE // 12)) ** 2
    track[:len(ramp)] *= ramp
    track[-len(ramp):] *= ramp[::-1]
    return np.rint(track * 32767).astype(np.int16)


def render(weights, output, seed, classes=CLASSES, reference_envelope=None):
    output.mkdir(parents=True, exist_ok=True)
    with np.load(weights, allow_pickle=False) as model:
        if "categories" in model and list(model["categories"]) != list(classes):
            raise ValueError("Model class order does not match the selected theme")
        previews = RENDERS if tuple(classes) == CLASSES else [(c, 1) for c in classes]
        for category, number in previews:
            cls = classes.index(category)
            rng = np.random.default_rng(seed + 31 * cls + number)
            envelopes = sample(model, cls, rng, reference_envelope)
            pcm = synthesize(envelopes, rng, 5 if reference_envelope is not None else 6.4)
            wavfile.write(output / f"{category}_{number:02}.wav", RATE, pcm)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("action", choices=["train", "render"])
    parser.add_argument("--cache", type=Path, help="Directory for pinned public ESC-50 WAV files")
    parser.add_argument("--theme", default="coast", help="Theme ID in the Unity catalog")
    parser.add_argument("--weights", type=Path)
    parser.add_argument("--metrics", type=Path)
    parser.add_argument("--output", type=Path, help="Audition WAV directory; optional when training additional themes")
    parser.add_argument("--seed", type=int, default=20261127, help="Seed for the generated audition bank")
    parser.add_argument("--reference-id", help="Use the energy contour of this rated NESSTI recording for a five-second render")
    args = parser.parse_args()
    reference_envelope = None
    if args.reference_id:
        if args.action != "render" or args.output is None:
            parser.error("--reference-id requires render and an explicit --output directory")
        source = RESOURCES / "AffectToolkit/reference_bank.json"
        bank = json.loads(source.read_text(encoding="utf-8"))
        record = next((r for r in bank["references"] if r["id"] == args.reference_id), None)
        if record is None:
            parser.error(f"Unknown reference ID: {args.reference_id}")
        reference_envelope = record["envelope"]
    pack = load_pack(args.theme)
    classes = pack["categories"]
    weights = args.weights or HERE / f"{args.theme}_diffusion.npz"
    metrics_path = args.metrics or HERE / ("metrics.json" if args.theme == "coast" else f"{args.theme}_metrics.json")
    if args.action == "train":
        if args.cache is None:
            parser.error("train needs --cache")
        rows, values = load_data(args.cache, classes)
        train = np.array([r["fold"] != "5" for r in rows])
        labels = np.array([r["category"] for r in rows])
        sources = np.array([r["src_file"] for r in rows])
        if set(sources[train]) & set(sources[~train]):
            raise ValueError("Overlapping original recordings across folds")
        offset, scale = values[train].mean(axis=0), np.maximum(values[train].std(axis=0), 0.12)
        data = (values - offset) / scale
        model = fit(data[train], labels[train], classes)
        metrics = {
            "source": "ESC-50", "gitRevision": REVISION, "trainingFolds": [1, 2, 3, 4],
            "evaluationFold": 5, "trainingClips": int(train.sum()), "testClips": int((~train).sum()),
            "trainingSourceRecordings": len(set(sources[train])), "heldOutSourceRecordings": len(set(sources[~train])),
            "categories": classes, "evaluation": evaluation(model, data[~train], labels[~train], classes),
            "featureDimensions": int(data.shape[1]), "reverseSteps": STEPS,
            "metadataSHA256": hashlib.sha256((args.cache / "meta/esc50.csv").read_bytes()).hexdigest(),
        }
        weights.parent.mkdir(parents=True, exist_ok=True)
        np.savez_compressed(weights, **model, offset=offset, scale=scale, categories=np.array(classes))
        metrics_path.parent.mkdir(parents=True, exist_ok=True)
        metrics_path.write_text(json.dumps(metrics, indent=2) + "\n", encoding="utf-8")
        print(json.dumps(metrics, indent=2))
    if args.action == "render" or args.output or args.theme == "coast":
        output = args.output or (BANK if args.theme == "coast" else HERE / "previews" / args.theme)
        render(weights, output, args.seed, classes, reference_envelope)


if __name__ == "__main__":
    main()
