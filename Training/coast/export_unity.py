"""Export trained environmental DDIM weights, source class order, and the decoder for Unity."""

import argparse
import hashlib
import struct
import tempfile
from pathlib import Path

import numpy as np
from scipy.fft import idct

from generator import CLASSES, COEFFICIENTS, EDGES, FRAMES, HERE, RATE, RESOURCES, STEPS, filters, load_pack

LEGACY_COAST_SHA256 = "45e1f3fd4f4d5007ea9de1ffc0d32b68b8c94051dce29dc2043d480a6ddc7aba"


def export(weights, output, categories=CLASSES):
    bands = len(EDGES) - 1
    dimensions = bands * COEFFICIENTS
    inverse_cosines = idct(np.eye(COEFFICIENTS), n=FRAMES, axis=1, norm="ortho").T
    filter_bank = np.asarray(filters())
    if not np.all(filter_bank[:, :, 3] == 1):
        raise ValueError("Decoder requires normalized SOS coefficients.")
    arrays = [inverse_cosines, filter_bank[:, :, [0, 1, 2, 4, 5]]]
    with np.load(weights, allow_pickle=False) as model:
        if "categories" in model:
            if list(model["categories"]) != list(categories):
                raise ValueError("Trained class order disagrees with the theme catalog.")
        elif (tuple(categories) != CLASSES or
              hashlib.sha256(weights.read_bytes()).hexdigest() != LEGACY_COAST_SHA256):
            raise ValueError("Model requires embedded training labels.")
        arrays += [model["offset"], model["scale"], model["centers"],
                   model["eigvals"], model["eigvecs"]]
    if [a.shape for a in arrays] != [(FRAMES, COEFFICIENTS), (bands, 3, 5),
                                     (dimensions,), (dimensions,), (len(categories), dimensions),
                                     (len(categories), dimensions), (len(categories), dimensions, dimensions)]:
        raise ValueError("Environmental model shape mismatch.")
    if not all(np.isfinite(a).all() for a in arrays):
        raise ValueError("Non-finite model weights.")
    output.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.NamedTemporaryFile(dir=output.parent, delete=False) as raw:
        raw.write(struct.pack("<4s7i", b"MCD2", RATE, bands, FRAMES, COEFFICIENTS,
                              STEPS, len(categories), len(filter_bank[0])))
        for category in categories:
            name = category.encode("utf-8")
            raw.write(struct.pack("<H", len(name)))
            raw.write(name)
        for array in arrays:
            raw.write(np.ascontiguousarray(array, dtype="<f8").tobytes())
    Path(raw.name).replace(output)
    return output.stat().st_size


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--theme", default="coast")
    parser.add_argument("--weights", type=Path)
    parser.add_argument("--output", type=Path)
    args = parser.parse_args()
    pack = load_pack(args.theme)
    weights = args.weights or HERE / f"{args.theme}_diffusion.npz"
    output = args.output or (RESOURCES / (pack["weights"] + ".bytes"))
    print(f"Exported {export(weights, output, pack['categories'])} bytes to {output}")
