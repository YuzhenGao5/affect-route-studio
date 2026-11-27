"""Fit the two-axis NESSTI acoustic scorer and export Unity JsonUtility weights."""

import argparse
import hashlib
import io
import json
from pathlib import Path
import tempfile
import urllib.request
import wave
import xml.etree.ElementTree as ET
import zipfile

import numpy as np


ARCHIVE_URL = "https://data.imaging.org.au/uploads/Nessti/NESSTI.zip"
ARCHIVE_HASH = "fc7d6bbe58a58c233b222aadc94f2690c2bb0011405109c5734c04ec3356f06c"
PROJECT = Path(__file__).resolve().parents[2]
RATE = 8000
FRAME = 200
LAGS = (1, 2, 4, 8, 16, 32)
FEATURES = ["zeroCrossingRate", "logCrest", "frameRmsVariation", "frameFlux",
            *[f"lagDifference{lag}" for lag in LAGS]]
RIDGE = 24.0
SEED = 53


def fetch(cache):
    cache.mkdir(parents=True, exist_ok=True)
    archive = cache / "NESSTI.zip"
    if not archive.exists():
        with urllib.request.urlopen(ARCHIVE_URL, timeout=60) as response:
            raw = response.read()
        if hashlib.sha256(raw).hexdigest() != ARCHIVE_HASH:
            raise ValueError("Downloaded NESSTI archive has an unexpected checksum")
        with tempfile.NamedTemporaryFile(dir=cache, delete=False) as temporary:
            temporary.write(raw)
        Path(temporary.name).replace(archive)
    if hashlib.sha256(archive.read_bytes()).hexdigest() != ARCHIVE_HASH:
        raise ValueError(f"NESSTI checksum mismatch at {archive}")
    return archive


def rating_rows(xlsx):
    ns = "{http://schemas.openxmlformats.org/spreadsheetml/2006/main}"
    with zipfile.ZipFile(io.BytesIO(xlsx)) as workbook:
        strings = ["".join(item.itertext()) for item in
                   ET.fromstring(workbook.read("xl/sharedStrings.xml")).iter(ns + "si")]
        sheet = ET.fromstring(workbook.read("xl/worksheets/sheet1.xml"))
    headers = {}
    for row in sheet.iter(ns + "row"):
        cells = {}
        for cell in row.findall(ns + "c"):
            column = cell.attrib["r"].rstrip("0123456789")
            value = cell.findtext(ns + "v")
            if value is not None:
                cells[column] = strings[int(value)] if cell.get("t") == "s" else value
        if not headers:
            headers = cells
            continue
        values = {headers[key]: value for key, value in cells.items()}
        name = values["Sound"].lower().replace(" ", "")
        name = {"mosquito": "mosquitos", "whaleorca": "whale"}.get(name, name)
        ratings = [float(values[key]) for key in ("PSNT_mean_S1", "ARS_mean_S1")]
        if not all(1 <= rating <= 9 for rating in ratings):
            raise ValueError(f"Out-of-range label for {name}")
        yield name, [(5 - rating) / 4 for rating in ratings]


def features(samples, rate):
    """Center up to one second; average each source bin into an 8 kHz mono sample."""
    count = min(len(samples), rate)
    if rate < RATE or count * RATE // rate < FRAME:
        raise ValueError("Supply at least 25 ms at 8 kHz or above")
    start = (len(samples) - count) // 2
    bounds = np.arange(count * RATE // rate + 1) * rate // RATE
    summed = np.r_[0., np.cumsum(samples[start:start + count], dtype=np.float64)]
    signal = np.diff(summed[bounds]) / np.diff(bounds)
    signal -= signal.mean()
    energy = max(np.mean(signal ** 2), 1e-12)
    frames = signal[:len(signal) // FRAME * FRAME].reshape(-1, FRAME)
    rms = np.sqrt(np.mean(frames ** 2, axis=1))
    avg = max(rms.mean(), 1e-6)
    result = [np.mean((signal[1:] > 0) != (signal[:-1] > 0)),
              np.log1p(abs(signal).max() / np.sqrt(energy)),
              np.std(rms) / avg,
              np.mean(abs(np.diff(rms))) / avg if len(rms) > 1 else 0.]
    result += [np.mean((signal[lag:] - signal[:-lag]) ** 2) / energy for lag in LAGS]
    return result


def read_dataset(path):
    names, x, y = [], [], []
    with zipfile.ZipFile(path) as archive:
        for name, targets in rating_rows(archive.read("NESSTI/NESSTI_data_norms.xlsx")):
            with wave.open(io.BytesIO(archive.read(f"NESSTI/{name}.wav"))) as clip:
                if clip.getnchannels() != 1 or clip.getsampwidth() != 2:
                    raise ValueError(f"Unexpected PCM format for {name}")
                pcm = np.frombuffer(clip.readframes(clip.getnframes()), "<i2")
                x.append(features(pcm.astype(np.float64) / 32768, clip.getframerate()))
                names.append(name)
                y.append(targets)
    if len(set(names)) != 110 or len(x) != 110:
        raise ValueError("Expected exactly 110 distinct annotated sounds")
    return names, np.asarray(x), np.asarray(y)


def fit(x, y):
    center = x.mean(axis=0)
    scale = x.std(axis=0).clip(1e-6)
    z = ((x - center) / scale).clip(-3., 3.)
    bias = y.mean(axis=0)
    z_mean = z.mean(axis=0)
    z -= z_mean
    weights = np.linalg.solve(z.T @ z + RIDGE * np.eye(x.shape[1]), z.T @ (y - bias))
    bias = bias - z_mean @ weights
    return center, scale, bias, weights


def predict(x, params):
    center, scale, bias, weights = params
    return (((x - center) / scale).clip(-3., 3.) @ weights + bias).clip(-1., 1.)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--cache", type=Path, required=True, help="Directory for NESSTI.zip")
    parser.add_argument("--output", type=Path, default=PROJECT / "Assets/Resources/AffectToolkit/audio_model.json")
    parser.add_argument("--report", type=Path, default=Path(__file__).with_name("validation.json"))
    args = parser.parse_args()
    names, x, y = read_dataset(fetch(args.cache))
    estimates, mean_baseline = np.empty_like(y), np.empty_like(y)
    folds = np.array_split(np.random.default_rng(SEED).permutation(len(x)), 5)
    for test in folds:
        train = np.setdiff1d(np.arange(len(x)), test)
        estimates[test] = predict(x[test], fit(x[train], y[train]))
        mean_baseline[test] = y[train].mean(axis=0)
    center, scale, bias, weights = fit(x, y)
    parameters = dict(schemaVersion=1, featureNames=FEATURES, center=center.tolist(),
                      scale=scale.tolist(), bias=bias.tolist(),
                      valenceWeights=weights[:, 0].tolist(), arousalWeights=weights[:, 1].tolist())
    report = dict(source=ARCHIVE_URL, sha256=ARCHIVE_HASH, samples=len(x), seed=SEED, ridge=RIDGE,
                  axes=["valence", "arousal"], targetRange=[-1, 1],
                  mae=np.mean(abs(estimates - y), axis=0).tolist(),
                  meanBaselineMae=np.mean(abs(mean_baseline - y), axis=0).tolist(),
                  rmse=np.sqrt(np.mean((estimates - y) ** 2, axis=0)).tolist(),
                  meanBaselineRmse=np.sqrt(np.mean((mean_baseline - y) ** 2, axis=0)).tolist(),
                  correlation=[float(np.corrcoef(estimates[:, axis], y[:, axis])[0, 1]) for axis in range(2)],
                  heldOutSounds=[[names[i] for i in fold] for fold in folds])
    for file, data in ((args.output, parameters), (args.report, report)):
        file.parent.mkdir(parents=True, exist_ok=True)
        file.write_text(json.dumps(data, indent=2, allow_nan=False) + "\n", encoding="utf-8")
    print(f"Trained on {len(x)} distinct NESSTI WAVs; CV MAE V,A {report['mae']}; "
          f"mean baseline {report['meanBaselineMae']}")


if __name__ == "__main__":
    main()
