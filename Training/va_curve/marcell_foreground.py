"""Use the original Marcell sound tokens with Lelic & Marmel's individual listener ratings."""

import argparse
from collections import defaultdict
from contextlib import ExitStack
from hashlib import sha256
from io import BytesIO
import json
from pathlib import Path
from statistics import mean, stdev
import subprocess
from tempfile import TemporaryDirectory
from xml.etree import ElementTree
from zipfile import ZipFile


RELEASE_FILE = Path(__file__).with_name("marcell-release.json")
SHEET_NS = "{http://schemas.openxmlformats.org/spreadsheetml/2006/main}"


def local_file(directory, record, *, download=False):
    path = directory / record["file"]
    if not path.is_file() and download:
        directory.mkdir(parents=True, exist_ok=True)
        with TemporaryDirectory(dir=directory) as temp:
            staged = Path(temp) / path.name
            subprocess.run(["curl", "--fail", "--location", "--silent", "--show-error", "--retry", "2",
                            "--connect-timeout", "15", "--max-time", "180", "--output", str(staged),
                            record["url"]], check=True)
            if sha256(staged.read_bytes()).hexdigest() != record["sha256"]:
                raise ValueError(f"Unexpected release download: {path.name}")
            staged.replace(path)
    if not path.is_file():
        raise FileNotFoundError(f"Missing {path}. Run marcell_foreground.py --data-root <data directory>.")
    if sha256(path.read_bytes()).hexdigest() != record["sha256"]:
        raise ValueError(f"The local file differs from the Marcell/Lelic release: {path}")
    return path


def read_marcell_ratings(path):
    with ZipFile(path) as workbook:
        strings = ["".join(item.itertext()) for item in
                   ElementTree.fromstring(workbook.read("xl/sharedStrings.xml"))]
        sheet = ElementTree.fromstring(workbook.read("xl/worksheets/sheet1.xml")).find(SHEET_NS + "sheetData")
    groups = defaultdict(lambda: ([], []))
    seen = set()
    for index, row in enumerate(sheet):
        values = {}
        for cell in row:
            value = cell.findtext(SHEET_NS + "v")
            if value is not None:
                values[cell.attrib["r"].rstrip("0123456789")] = strings[int(value)] if cell.get("t") == "s" else value
        if index == 0:
            columns = tuple(values[col] for col in "ABCD")
            if columns != ("Participant_Anonymized", "stim_file", "valenceSliderresponse", "arousalSliderresponse"):
                raise ValueError("Unexpected participant rating columns.")
            continue
        participant, member = values["A"], values["B"]
        if (participant, member) in seen:
            raise ValueError(f"Duplicate participant response for {member}.")
        seen.add((participant, member))
        valence, arousal = groups[member]
        # A skipped response is missing, not neutral. One response lacks arousal only.
        for col, scores in (("C", valence), ("D", arousal)):
            if col in values:
                score = int(values[col])
                if not 1 <= score <= 9:
                    raise ValueError(f"Out-of-range {col} rating for {member}.")
                scores.append(score)
    if len(seen) != 90 * 120 or len(groups) != 120:
        raise ValueError("Expected each of the 90 participants to have a row for each of 120 tokens.")
    return groups


def marcell_sources(spec, root, definitions):
    selected = [entry for entry in definitions if "marcell_id" in entry]
    if not selected:
        return {}, None
    # Use the pack builder's identical mono conversion without importing it in the download-only CLI.
    if __package__:
        from .prepare_unity_layered import load_mono
    else:
        from prepare_unity_layered import load_mono

    release = json.loads(RELEASE_FILE.read_text(encoding="utf-8"))
    directory = Path(root) / release["directory"]
    ratings = read_marcell_ratings(local_file(directory, release["ratings"]))
    sources = {}
    with ExitStack() as stack:
        archives = {}
        for record in release["archives"]:
            archive = stack.enter_context(ZipFile(local_file(directory, record)))
            for name in archive.namelist():
                if name in archives:
                    raise ValueError(f"Duplicate Marcell archive member: {name}")
                archives[name] = (record["file"], archive)
        if archives.keys() != ratings.keys():
            raise ValueError("Marcell WAV identities must match all 120 rated stimulus filenames exactly.")
        for entry in selected:
            clip_id, member = entry["clip_id"], entry["marcell_id"]
            if clip_id != "marcell-" + Path(member).stem.lower() or clip_id in sources:
                raise ValueError(f"Invalid or duplicate Marcell clip ID: {clip_id}")
            archive_name, archive = archives[member]
            data = archive.read(member)
            if sha256(data).hexdigest() != entry["wav_sha256"]:
                raise ValueError(f"The original WAV differs from the pinned stimulus: {member}")
            valences, arousals = ratings[member]
            raw_v, raw_a = mean(valences), mean(arousals)
            valence, arousal = (raw_v - 5) / 4, (raw_a - 5) / 4
            sources[clip_id] = (load_mono(BytesIO(data)), {
                "displayName": entry["original_label"], "source": f"{release['directory']}/{archive_name}#{member}",
                "category": entry["category"], "ratingDataset": "Marcell / Lelic & Marmel (2026)",
                "sourceCredit": "Marcell, Borella, Greene, Kerr & Rogers (2000)",
                "license": release["license"], "ratingSourceUrl": release["study"], "ratingScale": "1..9",
                "rawValence": raw_v, "rawActivation": raw_a,
                "valenceRatingCount": len(valences), "activationRatingCount": len(arousals),
                "rawValenceSD": stdev(valences), "rawActivationSD": stdev(arousals),
                "valence": valence, "arousal": arousal, "activationKind": "arousal", "activation": arousal,
            })
    provenance = {key: release[key] for key in ("audio_study", "study", "release", "source_terms", "license")}
    provenance["ratings_sha256"] = release["ratings"]["sha256"]
    provenance["archives_sha256"] = {item["file"]: item["sha256"] for item in release["archives"]}
    return sources, provenance


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description="Fetch the Marcell research recordings and Lelic listener ratings locally.")
    parser.add_argument("--data-root", required=True, type=Path)
    args = parser.parse_args()
    release = json.loads(RELEASE_FILE.read_text(encoding="utf-8"))
    for resource in [release["ratings"], *release["archives"]]:
        print(local_file(args.data_root / release["directory"], resource, download=True))
