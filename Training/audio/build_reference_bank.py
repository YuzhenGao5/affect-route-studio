"""Index the released NESSTI one-second stimuli by their original listeners' ratings."""

import argparse
import io
import json
from pathlib import Path
import wave
import zipfile

import numpy as np

from train import ARCHIVE_HASH, ARCHIVE_URL, PROJECT, fetch, rating_rows


ENVELOPE_BINS = 25
OUTPUT = PROJECT / "Assets/Resources/AffectToolkit/reference_bank.json"


def describe_wav(archive, member):
    with wave.open(io.BytesIO(archive.read(member))) as wav:
        if wav.getnchannels() != 1 or wav.getsampwidth() != 2:
            raise ValueError(f"Unsupported source format for {member}")
        frames, rate = wav.getnframes(), wav.getframerate()
        signal = np.frombuffer(wav.readframes(frames), dtype="<i2").astype(np.float64)
    if signal.size != frames or not 0.99 < frames / rate < 1.01:
        raise ValueError(f"Unexpected stimulus duration for {member}")
    # Integer boundaries partition the full released WAV, including its last sample.
    bounds = np.arange(ENVELOPE_BINS + 1) * frames // ENVELOPE_BINS
    energies = np.add.reduceat(signal * signal, bounds[:-1])
    rms = np.sqrt(energies / np.diff(bounds))
    if rms.max() == 0:
        raise ValueError(f"Silent source recording: {member}")
    return frames / rate, (rms / rms.max()).round(6).tolist()


def build(archive_path):
    with zipfile.ZipFile(archive_path) as archive:
        ratings = list(rating_rows(archive.read("NESSTI/NESSTI_data_norms.xlsx")))
        members = {p for p in archive.namelist() if p.startswith("NESSTI/") and p.endswith(".wav")}
        expected = {f"NESSTI/{name}.wav" for name, _ in ratings}
        if len(ratings) != 110 or len(expected) != 110 or members != expected:
            raise ValueError("Expected a one-to-one match between the 110 WAVs and rated stimuli")
        references = []
        for name, (valence, arousal) in sorted(ratings):
            member = f"NESSTI/{name}.wav"
            duration, envelope = describe_wav(archive, member)
            references.append(dict(id=name, sourceFile=member, startSeconds=0,
                                   durationSeconds=round(duration, 9), valence=round(valence, 9),
                                   arousal=round(arousal, 9), envelope=envelope))
    return dict(schemaVersion=1, dataset="NESSTI", archiveUrl=ARCHIVE_URL, sha256=ARCHIVE_HASH,
                labelScope="study-1-whole-stimulus-group-mean",
                descriptor="full-stimulus-25-bin-peak-normalized-linear-rms", references=references)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--cache", required=True, type=Path)
    parser.add_argument("--output", default=OUTPUT, type=Path)
    args = parser.parse_args()
    bank = build(fetch(args.cache))
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_bytes((json.dumps(bank, separators=(",", ":"), allow_nan=False) + "\n").encode("utf-8"))
    references = bank["references"]
    print(f"Indexed {len(references)} NESSTI stimuli at {args.output}")
    for field in ("durationSeconds", "valence", "arousal"):
        values = [ref[field] for ref in references]
        print(f"{field} [{min(values):.6f}, {max(values):.6f}]")


if __name__ == "__main__":
    main()
