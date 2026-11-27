"""Measured spectral profiles of felt-rated NESSTI stimuli and continuous VA retrieval."""
import argparse
from functools import lru_cache
import io
import json
from pathlib import Path
import zipfile

import numpy as np
from scipy.io import wavfile
from scipy.signal import welch

from runtime import HERE, PROJECT, sha256_file

BANDS = ((80, 250), (250, 1000), (1000, 4000), (4000, 8000))
TABLE = HERE / "reference-spectra.json"


def build(archive, out):
    bank = json.loads((PROJECT/"Assets/Resources/AffectToolkit/reference_bank.json").read_bytes())
    if sha256_file(archive) != bank["sha256"]:
        raise ValueError("NESSTI archive differs from the rated stimulus release")
    rows = []
    with zipfile.ZipFile(archive) as sounds:
        for ref in bank["references"]:
            rate, pcm = wavfile.read(io.BytesIO(sounds.read(ref["sourceFile"])))
            if pcm.ndim != 1 or rate < 16000:
                raise ValueError(f"Invalid spectrum input {ref['sourceFile']}")
            f, power = welch(pcm.astype(np.float64)/32768, rate, nperseg=2048)
            p = np.array([power[(f >= lo) & (f < hi)].sum() for lo, hi in BANDS])
            db = 10*np.log10(np.maximum(p / p.sum(), 1e-6))
            rows.append(dict(id=ref["id"], v=ref["valence"], a=ref["arousal"], bandShareDB=db.round(4).tolist()))
    out.write_text(json.dumps(dict(dataset="NESSTI", sha256=bank["sha256"], bands=BANDS, references=rows),
                              separators=(",", ":"), allow_nan=False), encoding="utf-8")


def va_at(points, times):
    pts = np.asarray([(p["t"], p["v"], p["a"]) for p in points], dtype=float)
    times = np.asarray(times)
    idx = np.clip(np.searchsorted(pts[:,0], times, side="right")-1, 0, len(pts)-2)
    u = np.clip((times-pts[idx,0]) / (pts[idx+1,0]-pts[idx,0]), 0, 1)
    smooth = (u*u*(3-2*u))[...,None]
    return pts[idx,1:] + smooth*(pts[idx+1,1:] - pts[idx,1:])


@lru_cache(maxsize=1)
def library():
    bank = json.loads(TABLE.read_bytes())["references"]
    coords = np.array([[r["v"],r["a"]] for r in bank])
    spectra = np.array([r["bandShareDB"] for r in bank])
    # Use deviations from the reference library's usual balance so common low-frequency
    # dominance does not tilt every scene in the same direction.
    offsets = spectra - np.median(spectra, axis=0)
    return [r["id"] for r in bank], coords, offsets - offsets.mean(axis=1, keepdims=True)


@lru_cache(maxsize=32)
def controls_for(anchors):
    points = [dict(t=t,v=v,a=a) for t,v,a in anchors]
    names, coords, bands = library()
    ticks = np.arange(0, anchors[-1][0]+.25, .5)
    rows = []
    for t, va in zip(ticks, va_at(points, ticks)):
        distances = np.sum((coords-va)**2, axis=1)
        # All 110 items contribute continuously. Publish the three most influential
        # sources so sudden changes of the nearest label do not cause audible switches.
        weights = np.exp(-(distances-distances.min())/(2*.10**2))
        weights /= weights.sum()
        nearest = np.argsort(distances, kind="stable")[:3]
        rows.append(dict(time=float(t), targetVA=va.tolist(), bands=(weights@bands).round(5).tolist(),
                         referenceId=names[nearest[0]], nearest=[(names[i],round(float(weights[i]),5)) for i in nearest]))
    return rows


def route_controls(points):
    return controls_for(tuple((p["t"],p["v"],p["a"]) for p in points))


if __name__ == "__main__":
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("archive", type=Path)
    p.add_argument("--out", type=Path, default=TABLE)
    args = p.parse_args()
    build(args.archive, args.out)
