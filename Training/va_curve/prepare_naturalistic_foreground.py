"""Join redistributable Naturalistic Sound Dataset WAVs to author-cleaned ratings."""

import argparse
from array import array
import csv
import io
import math
from pathlib import Path, PurePosixPath
import re
import sys
import tempfile
from urllib.parse import quote
import wave
import xml.etree.ElementTree as ET
from zipfile import BadZipFile, ZipFile


XLSX = "{http://schemas.openxmlformats.org/spreadsheetml/2006/main}"
CATEGORIES = {
    "BI": "birds",
    "BO": "bodily_sounds",
    "BS": "bells_sirens",
    "CG": "household_sounds",
    "MA": "mammals",
    "MD": "musical_instrumental_drums",
    "ME": "mechanical_electronic",
    "NW": "natural_water_weather",
    "OA": "other_animals",
    "SO": "sport",
    "SP": "speech_expression_people",
    "TR": "transportation",
}
MANIFEST_FIELDS = (
    "clip_id", "audio_path", "category", "source_group", "valence", "activation", "activation_kind", "rms_dbfs",
    "dataset", "description", "source_credit", "source_url", "source_group_verified", "archive_member",
    "valence_mean_0_10", "activation_mean_0_10",
)


def canonical_id(value):
    match = re.fullmatch(r"([A-Z]{2})([0-9]+)", value.strip().upper())
    if not match or match[1] not in CATEGORIES:
        raise ValueError(f"Unexpected Naturalistic sound ID {value!r}.")
    return f"{match[1]}{int(match[2])}"


def cell_text(cell, shared_strings):
    value = cell.findtext(f"{XLSX}v", default="")
    if cell.get("t") == "s" and value:
        return shared_strings[int(value)]
    if cell.get("t") == "inlineStr":
        return "".join(node.text or "" for node in cell.iter(f"{XLSX}t"))
    return value


def read_metadata(path):
    metadata = {}
    with ZipFile(path) as book:
        names = book.namelist()
        shared_strings = []
        if "xl/sharedStrings.xml" in names:
            shared_strings = ["".join(node.text or "" for node in entry.iter(f"{XLSX}t"))
                              for entry in ET.fromstring(book.read("xl/sharedStrings.xml"))]
        for worksheet in sorted(name for name in names if re.fullmatch(r"xl/worksheets/sheet\d+\.xml", name)):
            for row in ET.fromstring(book.read(worksheet)).iter(f"{XLSX}row"):
                cells = {cell.get("r", "").rstrip("0123456789"): cell_text(cell, shared_strings) for cell in row}
                value = cells.get("A", "").strip()
                if not value or value.casefold() == "id":
                    continue
                sound = canonical_id(value)
                if sound in metadata:
                    raise ValueError(f"Duplicate metadata for {sound} in {path}.")
                metadata[sound] = cells.get("B", ""), cells.get("C", "")
    return metadata


def read_ratings(path):
    ratings = {}
    with path.open(newline="", encoding="utf-8-sig") as handle:
        reader = csv.DictReader(handle)
        required = {"sound_id", "valence_mean_0_10", "startlingness_mean_0_10"}
        if not required.issubset(reader.fieldnames or []):
            raise ValueError(f"{path} must contain author-cleaned, absolute 0–10 mean scores.")
        for row in reader:
            key = canonical_id(row["sound_id"])
            if key in ratings:
                raise ValueError(f"Duplicate author rating for {key} in {path}.")
            values = (float(row["valence_mean_0_10"]), float(row["startlingness_mean_0_10"]))
            if not all(math.isfinite(value) and 0 <= value <= 10 for value in values):
                raise ValueError(f"{key} has a rating outside [0, 10].")
            ratings[key] = values
    return ratings


def read_rms(data, clip_id):
    with wave.open(io.BytesIO(data), "rb") as audio:
        if audio.getsampwidth() != 2 or audio.getcomptype() != "NONE":
            raise ValueError(f"{clip_id} must be 16-bit PCM.")
        frames = audio.getnframes()
        sample_count = frames * audio.getnchannels()
        samples = array("h")
        samples.frombytes(audio.readframes(frames))
    if sys.byteorder != "little":
        samples.byteswap()
    if not samples or len(samples) != sample_count:
        raise ValueError(f"{clip_id} is empty or truncated.")
    mean_square = sum(sample * sample for sample in samples) / len(samples)
    if mean_square == 0:
        raise ValueError(f"{clip_id} has no nonzero samples.")
    return 10 * math.log10(mean_square / (32768 ** 2))


def save_wav(path, data):
    if path.exists() and path.read_bytes() == data:
        return
    with tempfile.TemporaryDirectory(dir=path.parent) as staging:
        temporary = Path(staging) / path.name
        temporary.write_bytes(data)
        temporary.replace(path)


def prepare(dataset, output):
    metadata = read_metadata(dataset / "Meta_Data" / "Meta_Data.xlsx")
    ratings = read_ratings(dataset / "Author_Analysis" / "Author_Rating_Means.csv")
    audio_dir = output / "audio"
    audio_dir.mkdir(parents=True, exist_ok=True)
    rows = []
    seen = set()
    with ZipFile(dataset / "Sounds.zip") as archive:
        for member in sorted(archive.namelist()):
            name = PurePosixPath(member)
            if len(name.parts) != 3 or name.parts[0] != "Sounds" or name.suffix.lower() != ".wav":
                continue
            key = canonical_id(name.stem)
            if key in seen:
                raise ValueError(f"Duplicate authored WAV for {key}.")
            seen.add(key)
            if key not in ratings:
                raise ValueError(f"No author-cleaned mean ratings for {key}.")
            clip_id = name.stem.upper()
            valence, startlingness = ratings[key]
            description, source = metadata.get(key, ("", ""))
            uploader = re.fullmatch(r"freesound?\s*[-–]\s*(\S.*?)\s*", source.strip(), flags=re.IGNORECASE)
            group = "freesound:unidentified"
            source_url = ""
            if uploader:
                group = f"freesound:{uploader[1].casefold()}"
                source_url = f"https://freesound.org/people/{quote(uploader[1], safe='')}/"
            data = archive.read(member)
            rms = read_rms(data, clip_id)
            audio_path = audio_dir / f"{clip_id}.wav"
            save_wav(audio_path, data)
            rows.append({"clip_id": clip_id, "audio_path": str(audio_path.resolve()), "category": CATEGORIES[key[:2]],
                         "source_group": group, "valence": (valence - 5) / 5, "activation": (startlingness - 5) / 5,
                         "activation_kind": "startlingness", "rms_dbfs": rms, "dataset": "Naturalistic Sound Dataset",
                         "description": description, "source_credit": source, "source_url": source_url,
                         "source_group_verified": int(uploader is not None), "archive_member": member,
                         "valence_mean_0_10": valence, "activation_mean_0_10": startlingness})
    if not rows:
        raise ValueError("Sounds.zip contains no authored WAVs in Sounds/<category>/.")
    manifest = output / "manifest.csv"
    with tempfile.TemporaryDirectory(dir=output) as staging:
        temporary = Path(staging) / manifest.name
        with temporary.open("w", newline="", encoding="utf-8") as handle:
            writer = csv.DictWriter(handle, fieldnames=MANIFEST_FIELDS, lineterminator="\n")
            writer.writeheader()
            writer.writerows(sorted(rows, key=lambda row: row["clip_id"]))
        temporary.replace(manifest)
    return rows, manifest


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--dataset", type=Path, required=True, help="Local official Naturalistic release directory")
    parser.add_argument("--output", type=Path, required=True, help="Destination for exact WAV copies and manifest.csv")
    args = parser.parse_args()
    try:
        rows, manifest = prepare(args.dataset, args.output)
    except (OSError, ValueError, KeyError, BadZipFile, wave.Error, ET.ParseError) as error:
        parser.error(str(error))
    print(f"Prepared {len(rows)} matching WAVs and author ratings in {manifest}.")
    unmapped = [row["clip_id"] for row in rows if not row["source_group_verified"]]
    if unmapped:
        print(f"Unidentified uploader, kept in one shared group: {', '.join(unmapped)}.", file=sys.stderr)


if __name__ == "__main__":
    main()
