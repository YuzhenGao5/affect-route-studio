"""Approximate annotation noise using the published NESSTI Table S3 summaries."""

import io
import re
import xml.etree.ElementTree as ET
import zipfile

import numpy as np


SUPPLEMENT_URL = "https://journals.plos.org/plosone/article/file?type=supplementary&id=10.1371/journal.pone.0073382.s003"
XLSX_NS = "{http://schemas.openxmlformats.org/spreadsheetml/2006/main}"
WORD_NS = "{http://schemas.openxmlformats.org/wordprocessingml/2006/main}"


def response_counts(archive_path):
    with zipfile.ZipFile(archive_path) as archive:
        xlsx = archive.read("NESSTI/NESSTI_data_norms.xlsx")
    with zipfile.ZipFile(io.BytesIO(xlsx)) as workbook:
        strings = ["".join(item.itertext()) for item in
                   ET.fromstring(workbook.read("xl/sharedStrings.xml")).iter(XLSX_NS + "si")]
        rows = ET.fromstring(workbook.read("xl/worksheets/sheet1.xml")).iter(XLSX_NS + "row")
    columns = {strings[int(cell.findtext(XLSX_NS + "v"))]: cell.attrib["r"].rstrip("0123456789")
               for cell in next(rows) if cell.get("t") == "s"}
    counts = {}
    for row in rows:
        cells = {cell.attrib["r"].rstrip("0123456789"): cell.findtext(XLSX_NS + "v") for cell in row}
        key = tuple(float(cells[columns[axis]]) for axis in ("PSNT_mean_S1", "ARS_mean_S1"))
        counts[key] = int(cells[columns["Responses_S1"]])
    return counts


def study_summaries(path):
    with zipfile.ZipFile(path) as document:
        root = ET.fromstring(document.read("word/document.xml"))
    table = next(root.iter(WORD_NS + "tbl"))
    parsed = {}
    for row in table.findall(WORD_NS + "tr")[1:]:
        cells = ["".join(t.text or "" for t in cell.iter(WORD_NS + "t")) for cell in row.findall(WORD_NS + "tc")]
        values = [re.fullmatch(r"\s*(\d+\.\d+)\s*\(\s*(\d+\.\d+)\s*\)\s*", cell)
                  for cell in cells[-2:]]
        if len(values) != 2 or any(match is None for match in values):
            raise ValueError("Expected Table S3 mean (SD) values for valence and arousal.")
        means, deviations = zip(*(tuple(map(float, match.groups())) for match in values))
        parsed[means] = deviations
    return parsed


def estimate_ceiling(archive_path, study_sd_path):
    counts = response_counts(archive_path)
    deviations = study_summaries(study_sd_path)
    if len(counts) != 110 or len(deviations) != 110 or counts.keys() != deviations.keys():
        raise ValueError("The 110 Table S3 VA mean pairs must match the released workbook exactly.")
    means = (5 - np.asarray(list(counts))) / 4
    sd = np.asarray([deviations[key] for key in counts]) / 4
    n = np.asarray(list(counts.values()))
    noise = (sd ** 2 / n[:, None]).mean(axis=0)
    ceiling = np.sqrt(np.clip(1 - noise / means.var(axis=0, ddof=1), 0, 1))
    return {
        "table_s3_url": SUPPLEMENT_URL,
        "method": "Summary approximation: mean(SD² / Responses_S1) divided by stimulus-mean variance. "
                  "Assumes axis counts match Responses_S1 and independent errors. Shared-rater covariance "
                  "and split-half reliability cannot be recovered from the published summaries.",
        "stimulus_count": len(n),
        "response_count_range": [int(n.min()), int(n.max())],
        "estimated_pearson_upper_bound": dict(zip(("valence", "arousal"), ceiling.tolist())),
        "estimated_noise_rmse": dict(zip(("valence", "arousal"), np.sqrt(noise).tolist())),
    }
