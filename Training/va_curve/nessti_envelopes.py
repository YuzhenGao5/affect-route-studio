"""Read the official NESSTI Study 1 ratings and normalized RMS envelopes."""

from array import array
import hashlib
import io
import math
from pathlib import Path
import sys
import wave
import xml.etree.ElementTree as ET
from zipfile import ZipFile


SOURCE_URL = "https://data.imaging.org.au/Nessti/"
STUDY_URL = "https://doi.org/10.1371/journal.pone.0073382"
NESSTI_SHA256 = "fc7d6bbe58a58c233b222aadc94f2690c2bb0011405109c5734c04ec3356f06c"
ENVELOPE_BINS = 25
CLIP_COUNT = 110
SHEET_NS = {"s": "http://schemas.openxmlformats.org/spreadsheetml/2006/main"}
LABEL_HEADERS = ("Sound", "PSNT_mean_S1", "ARS_mean_S1")
WAV_STEMS = {
    "clearing throat": "clearingthroat",
    "coffee machine": "coffeemachine",
    "fire alarm": "firealarm",
    "fire truck": "firetruck",
    "mosquito": "mosquitos",
    "whaleorca": "whale",
}


def read_labels(workbook_data):
    with ZipFile(io.BytesIO(workbook_data)) as workbook:
        shared = ET.fromstring(workbook.read("xl/sharedStrings.xml"))
        strings = ["".join(node.text or "" for node in item.findall(".//s:t", SHEET_NS))
                   for item in shared.findall("s:si", SHEET_NS)]
        sheet = ET.fromstring(workbook.read("xl/worksheets/sheet1.xml"))

    def row_values(row):
        for cell in row.findall("s:c", SHEET_NS):
            value = cell.findtext("s:v", namespaces=SHEET_NS)
            if value is not None:
                column = cell.attrib["r"].rstrip("0123456789")
                yield column, strings[int(value)] if cell.get("t") == "s" else value

    header, *data = sheet.findall("s:sheetData/s:row", SHEET_NS)
    columns = {name: column for column, name in row_values(header)}
    source_columns = [columns[name] for name in LABEL_HEADERS]
    labels = {}
    for row in data:
        values = dict(row_values(row))
        name, pleasantness, arousal = (values[column] for column in source_columns)
        means = float(pleasantness), float(arousal)
        if name in labels or not all(1.0 <= mean <= 9.0 for mean in means):
            raise ValueError(f"Bad NESSTI Study 1 label row for {name!r}.")
        labels[name] = tuple((5.0 - mean) / 4.0 for mean in means)
    return labels


def read_envelope(wav_data):
    with wave.open(io.BytesIO(wav_data), "rb") as source:
        if source.getnchannels() != 1 or source.getsampwidth() != 2:
            raise ValueError("Expected mono 16-bit NESSTI PCM.")
        expected = source.getnframes()
        values = array("h")
        values.frombytes(source.readframes(expected))
    if len(values) != expected or expected < ENVELOPE_BINS:
        raise ValueError("Truncated or undersized NESSTI clip.")
    if sys.byteorder == "big":
        values.byteswap()

    dc = math.fsum(values) / len(values)
    levels = []
    for index in range(ENVELOPE_BINS):
        first = index * len(values) // ENVELOPE_BINS
        last = (index + 1) * len(values) // ENVELOPE_BINS
        power = math.fsum((sample - dc) ** 2 for sample in values[first:last]) / (last - first)
        levels.append(math.sqrt(power))
    peak = max(levels)
    if peak <= 0.0:
        raise ValueError("NESSTI clip has no measurable envelope.")
    return [level / peak for level in levels]


def read_nessti(path):
    """Return ordered clip names, (valence, arousal) labels, and 25-bin envelopes."""
    path = Path(path)
    with path.open("rb") as source:
        digest = hashlib.file_digest(source, "sha256").hexdigest()
        if digest != NESSTI_SHA256:
            raise ValueError("NESSTI archive SHA-256 does not match the verified release.")
        source.seek(0)
        with ZipFile(source) as archive:
            labels = read_labels(archive.read("NESSTI/NESSTI_data_norms.xlsx"))
            wav_names = [name for name in archive.namelist() if name.lower().endswith(".wav")]
            paths = {name: f"NESSTI/{WAV_STEMS.get(name, name)}.wav" for name in labels}
            if (not len(labels) == len(wav_names) == len(set(wav_names)) == CLIP_COUNT
                    or set(wav_names) != set(paths.values())):
                raise ValueError("Expected a one-to-one match of 110 NESSTI Study 1 labels and clips.")
            names = sorted(labels)
            envelopes = [read_envelope(archive.read(paths[name])) for name in names]
    return names, [labels[name] for name in names], envelopes
