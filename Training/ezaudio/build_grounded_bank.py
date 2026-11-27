"""Package lossless W-channel field recordings from the existing training split."""
import argparse
from concurrent.futures import ThreadPoolExecutor
import hashlib
import io
import json
from pathlib import Path
import struct
import zlib

import numpy as np
import soundfile as sf
from scipy.signal import resample_poly

from prepare_eigenscape import fetch_prefix


HERE = Path(__file__).resolve().parent
# Calmer material has fewer prominent changes in its 0.7–3.5 kHz energy.
# The foreground contains more visits, calls or wave surges in the same scene.
SOURCES = {
    "coast": {"bed": ["Beach-02", "Beach-03"], "foreground": ["Beach-06", "Beach-05"]},
    "forest": {"bed": ["Woodland-03", "Woodland-02"], "foreground": ["Woodland-06", "Woodland-05"]},
    "street": {"bed": ["BusyStreet-03", "BusyStreet-05"], "foreground": ["BusyStreet-02", "BusyStreet-06"]},
    "station": {"bed": ["TrainStation-01", "TrainStation-05"], "foreground": ["TrainStation-02", "TrainStation-06"]},
}


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def read_original(dataset, row):
    cache = dataset / "range-cache"
    cache.mkdir(exist_ok=True)
    with ThreadPoolExecutor(max_workers=12) as pool:
        header = fetch_prefix(pool, cache, row["range_start"], row["range_bytes"], 1 << 20)
    if hashlib.sha256(header).hexdigest() != row["range_sha256"]:
        raise ValueError(f"Original archive prefix checksum mismatch for {row['source_member']}")
    sig, _, _, method, _, _, _, _, _, n, e = struct.unpack_from("<I5H3I2H", header)
    if sig != 0x04034B50 or header[30:30+n].decode() != row["source_member"] or method not in (0, 8):
        raise ValueError("Unexpected EigenScape archive member")
    data = header[30+n+e:]
    data = zlib.decompressobj(-15).decompress(data) if method == 8 else data
    with sf.SoundFile(io.BytesIO(data)) as audio:
        if (audio.samplerate, audio.channels, audio.subtype) != (48000,4,"PCM_24"):
            raise ValueError("Unexpected EigenScape Lite channel encoding")
        recording = audio.read(frames=30*48000, dtype="float64", always_2d=True)[:,0]
    if recording.shape != (30*48000,):
        raise ValueError("Incomplete EigenScape recording")
    pcm = np.rint(resample_poly(recording, 1, 2) * (2**23)).clip(-(2**23),2**23-1)
    return pcm.astype(np.int32) << 8


def build(root, output):
    source_manifest = root / "eigenscape/manifest.json"
    subset = json.loads(source_manifest.read_bytes())
    records = {Path(row["file"]).stem:row for row in subset["records"]}
    output.mkdir(parents=True, exist_ok=True)
    sources = {}
    for scene, roles in SOURCES.items():
        for names in roles.values():
            for name in names:
                row = records[name]
                if row["split"] != "train" or row["scene"] != scene:
                    raise ValueError(f"Unapproved recording split or scene: {name}")
                wav = source_manifest.parent / row["file"]
                if digest(wav) != row["wav_sha256"]:
                    raise ValueError(f"Original extraction checksum mismatch for {name}")
                pcm = read_original(source_manifest.parent, row)
                rate = 24000
                target = output / (name + ".flac")
                sf.write(target, pcm, rate, subtype="PCM_24", format="FLAC")
                restored, restored_rate = sf.read(target, dtype="int32")
                if restored_rate != rate or not np.array_equal(pcm, restored):
                    raise RuntimeError(f"Lossless conversion check failed for {name}")
                sources[name] = {"file":target.name, "flac_sha256":digest(target), "source_wav_sha256":row["wav_sha256"],
                                 "archive_member":row["source_member"], "archive_prefix_sha256":row["range_sha256"],
                                 "location":row["source_metadata"]["Location"],
                                 "start_seconds":row["start_seconds"], "seconds":row["seconds"], "split":row["split"]}
    manifest = {"version":1, "title":"EigenScape Lite field-recording beds for Affect Route Studio",
                "authors":subset["attribution"], "source":subset["record"], "paper":subset["paper"],
                "license":subset["license"], "license_url":subset["license_url"],
                "derived_audio":"First 30 s of original 24-bit ACN 0 (W), polyphase resampled from 48 to 24 kHz, encoded as PCM24 FLAC.",
                "subset_manifest_sha256":digest(source_manifest), "roles":SOURCES, "sources":sources}
    file = output / "manifest.json"
    file.write_bytes((json.dumps(manifest, indent=2, ensure_ascii=False)+"\n").encode())
    print(f"{len(sources)} train-only field recordings, {digest(file)}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", type=Path, default=Path("D:/AffectToolkitData/ez-route"))
    parser.add_argument("--out", type=Path, default=HERE/"grounded_bank")
    args = parser.parse_args()
    build(args.root, args.out)
