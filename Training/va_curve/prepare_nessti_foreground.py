"""Join the official NESSTI felt-affect scores to extracted original recordings."""

import argparse
import csv
import hashlib
from pathlib import Path
import tempfile
import wave
from zipfile import ZipFile

import numpy as np

if __package__:
    from .nessti_envelopes import NESSTI_SHA256, WAV_STEMS, read_labels
else:
    from nessti_envelopes import NESSTI_SHA256, WAV_STEMS, read_labels


# Named source groups for the supplement. Whole categories are held out because
# the released WAV inventory does not identify original recordists consistently.
CATEGORIES = {
    "birds": "budgie canary chicken crow duck goose kookaburra noisyminer owl parrot pigeon rooster turkey",
    "other_animals": "bat bear bull cat cow dog donkey elephant frog goat horse lion monkey mouse pig seal sheep whale wolf",
    "insects": "bee cicada cricket fly grasshopper mosquitos",
    "water": "ocean rain river waterbubbling",
    "wind": "wind",
    "natural_events": "fire rockfall",
    "human": "baby burp clearingthroat footsteps gargle laugh sneeze snore whistlehuman yawn",
    "sports": "basketball skiing tennis",
    "transport": "bicycle car firetruck helicopter plane train",
    "appliances": "coffeemachine computer drill microwave pinball printer radio toaster vacuum washingmachine",
    "signal_and_bells": "clock firealarm gong phone triangle whistle windchimes",
    "instruments": "drum flute guitar maracas musicbox piano saxophone tambourine trumpet",
    "sharp_impacts": "cannon machinegun whip",
    "household": "book broom chair coin cutlery door doorknob keys knife lighter match paper pen plates scissors shower toilet",
}
FIELDS = ("clip_id", "audio_path", "category", "source_group", "valence", "activation", "activation_kind", "rms_dbfs")


def measure_level(path):
    with wave.open(str(path), "rb") as audio:
        if audio.getsampwidth() != 2:
            raise ValueError(f"Expected 16-bit PCM for {path.name}.")
        samples = np.frombuffer(audio.readframes(audio.getnframes()), "<i2").astype(float) / 32768.
    return 20 * np.log10(max(np.sqrt(np.mean(samples ** 2)), 1e-9))


def extract_audio(archive, directory, names):
    members = {f"NESSTI/{name}.wav" for name in names}
    if {name for name in archive.namelist() if name.lower().endswith(".wav")} != members:
        raise ValueError("The archive WAVs do not match the NESSTI rating IDs.")
    directory.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=directory) as staging:
        for name in sorted(names):
            path = directory / f"{name}.wav"
            data = archive.read(f"NESSTI/{name}.wav")
            if path.exists():
                if path.read_bytes() != data:
                    raise ValueError(f"Existing WAV differs from the official archive: {path}")
                continue
            source = Path(staging) / path.name
            source.write_bytes(data)
            source.replace(path)
    return {f"nessti-{name}": directory / f"{name}.wav" for name in names}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--archive", type=Path, required=True)
    parser.add_argument("--audio-manifest", type=Path,
                        help="Optional existing clip_id,audio_path CSV. By default extract into audio/ alongside the output.")
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    if args.audio_manifest is not None and args.output.resolve() == args.audio_manifest.resolve():
        parser.error("The labeled manifest must be separate from the audio manifest.")
    category = {sound: label for label, sounds in CATEGORIES.items() for sound in sounds.split()}
    with args.archive.open("rb") as file:
        if hashlib.file_digest(file, "sha256").hexdigest() != NESSTI_SHA256:
            parser.error("Official NESSTI archive SHA-256 mismatch.")
        with ZipFile(file) as archive:
            targets = {WAV_STEMS.get(name, name): values for name, values in
                       read_labels(archive.read("NESSTI/NESSTI_data_norms.xlsx")).items()}
            if set(targets) != category.keys():
                parser.error(f"NESSTI source taxonomy mismatch: {sorted(set(targets) ^ category.keys())}")
            if args.audio_manifest is None:
                try:
                    audio = extract_audio(archive, args.output.parent.resolve() / "audio", targets)
                except (OSError, ValueError) as error:
                    parser.error(str(error))
    if args.audio_manifest is not None:
        with args.audio_manifest.open(encoding="utf-8-sig", newline="") as file:
            audio = {row["clip_id"]: (args.audio_manifest.parent / row["audio_path"]).resolve()
                     for row in csv.DictReader(file)}
    if set(audio) != {f"nessti-{name}" for name in targets}:
        parser.error("Audio manifest must contain exactly the original NESSTI recording IDs.")
    args.output.parent.mkdir(parents=True, exist_ok=True)
    with args.output.open("w", encoding="utf-8", newline="") as file:
        writer = csv.writer(file, lineterminator="\n")
        writer.writerow(FIELDS)
        for name, (valence, arousal) in sorted(targets.items()):
            clip_id = f"nessti-{name}"
            path = audio[clip_id]
            writer.writerow((clip_id, path, category[name], f"heldout_category:{category[name]}",
                             valence, arousal, "arousal", measure_level(path)))
    print(f"Exported {len(targets)} official NESSTI labels.")


if __name__ == "__main__":
    main()
