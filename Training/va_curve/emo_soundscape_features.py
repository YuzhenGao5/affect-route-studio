"""Read original Emo-Soundscapes audio, ratings, and measured features."""

import csv
import hashlib
import io
from pathlib import Path, PurePosixPath
from urllib.parse import unquote, urlsplit
import wave
from zipfile import ZipFile

import numpy as np


SOURCE_URL = "https://www.metacreation.net/projects/emo-soundscapes"
ARCHIVE_SHA256 = "206822438c51efa30fb79ebf8b5706097058967fc111cefbd514b19b36be4254"
ORIGINAL_COUNT = 600
RELEASE_COUNT = 1213
SAMPLE_RATE = 44_100
ENVELOPE_SECONDS = 6.0
ENVELOPE_BIN_SECONDS = .05
ENVELOPE_BINS = 120
FEATURE_NAMES = (
    "level_dbfs",
    "dynamic_range_db",
    "spectral_centroid_hz",
    "spectral_flux",
    "envelope_peak_rate_hz",
    "envelope_attack_db_per_s",
    "spectral_flatness",
    "crest_factor_db",
)
FEATURE_DESCRIPTIONS = {
    "level_dbfs": "RMS of the original PCM in dBFS, without clip normalization",
    "dynamic_range_db": "90th minus 10th percentile of 50-ms envelope levels in dB",
    "spectral_centroid_hz": "clip-level spectral-power centroid in Hz",
    "spectral_flux": "mean positive change between successive unit-sum power spectra",
    "envelope_peak_rate_hz": "local prominent RMS peaks per second",
    "envelope_attack_db_per_s": "90th percentile of upward steps in the smoothed RMS envelope",
    "spectral_flatness": "mean frame-wise geometric-to-arithmetic power ratio",
    "crest_factor_db": "sample peak minus clip RMS, both in dBFS",
}
_ROOT = "Emo-Soundscapes/"
_AUDIO = _ROOT + "Emo-Soundscapes-Audio/600_Sounds/"
_METADATA = _ROOT + "Emo-Soundscapes-Metadata/"
_RATINGS = _ROOT + "Emo-Soundscapes-Ratings/"
_DB_FLOOR = 1e-6
_FFT_SIZE = 2048
_FFT_HOP = 1024


def _db(amplitude):
    return 20 * np.log10(np.maximum(amplitude, _DB_FLOOR))


def _peak_rate(smoothed_db):
    """Count peaks with 3 dB prominence in a 200 ms neighborhood per side."""
    radius = round(.2 / ENVELOPE_BIN_SECONDS)
    candidates = []
    for index in range(radius, len(smoothed_db) - radius):
        peak = smoothed_db[index]
        if peak < smoothed_db[index - 1] or peak <= smoothed_db[index + 1]:
            continue
        left = smoothed_db[index - radius:index].min()
        right = smoothed_db[index + 1:index + radius + 1].min()
        if peak - max(left, right) >= 3.0:
            candidates.append(index)

    accepted = []
    for index in sorted(candidates, key=lambda i: (-smoothed_db[i], i)):
        if all(abs(index - other) >= radius for other in accepted):
            accepted.append(index)
    return len(accepted) / ENVELOPE_SECONDS


def _spectral_features(samples):
    frames = np.lib.stride_tricks.sliding_window_view(samples, _FFT_SIZE)[::_FFT_HOP]
    frames = (frames - frames.mean(axis=1, keepdims=True)) * np.hanning(_FFT_SIZE)
    power = np.abs(np.fft.rfft(frames, axis=1)) ** 2
    frequencies = np.fft.rfftfreq(_FFT_SIZE, 1 / SAMPLE_RATE)
    energy = power.sum()
    centroid = float((power.sum(axis=0) @ frequencies) / energy) if energy > 0 else 0.0
    normalized = power / np.maximum(power.sum(axis=1, keepdims=True), 1e-20)
    flux = np.maximum(np.diff(normalized, axis=0), 0).sum(axis=1).mean()
    frame_mean = power.mean(axis=1)
    floored_power = np.maximum(power, np.maximum(frame_mean * 1e-10, 1e-20)[:, None])
    flatness = np.exp(np.log(floored_power).mean(axis=1)) / np.maximum(frame_mean, 1e-20)
    return centroid, float(flux), float(np.where(frame_mean > 1e-20, flatness, 0).mean())


def _measure(wav_data, member):
    with wave.open(io.BytesIO(wav_data), "rb") as source:
        if (source.getnchannels(), source.getsampwidth(), source.getframerate()) != (1, 2, SAMPLE_RATE):
            raise ValueError(f"Unexpected Emo-Soundscapes PCM format in {member}.")
        # The WAV files run slightly longer than the nominal six-second excerpt.
        frames = round(ENVELOPE_SECONDS * SAMPLE_RATE)
        samples = np.frombuffer(source.readframes(frames), dtype="<i2").astype(float) / 32768.0
    if len(samples) != frames:
        raise ValueError(f"Emo-Soundscapes recording is shorter than six seconds in {member}.")

    envelope = np.sqrt(np.mean(samples.reshape(ENVELOPE_BINS, -1) ** 2, axis=1))
    level = float(_db(np.sqrt(np.mean(envelope ** 2))))
    low, high = np.percentile(_db(envelope), [10, 90])
    smoothed_db = _db(np.convolve(np.pad(envelope, 1, mode="edge"), [.25, .5, .25], mode="valid"))
    attack = np.percentile(np.maximum(np.diff(smoothed_db), 0), 90) / ENVELOPE_BIN_SECONDS
    centroid, flux, flatness = _spectral_features(samples)
    crest = float(_db(np.abs(samples).max())) - level
    features = [level, float(high - low), centroid, flux, _peak_rate(smoothed_db), float(attack), flatness, crest]
    return features, envelope


def _read_ratings(archive, dimension):
    data = archive.read(f"{_RATINGS}{dimension}.csv").decode("utf-8-sig")
    ratings = {}
    for name, value in csv.reader(io.StringIO(data, newline="")):
        coordinate = float(value)
        if name in ratings or not -1.0 <= coordinate <= 1.0:
            raise ValueError(f"Unexpected {dimension} rating for {name!r}.")
        ratings[name] = coordinate
    if len(ratings) != RELEASE_COUNT:
        raise ValueError(f"Expected {RELEASE_COUNT} released {dimension} ratings.")
    return ratings


def _read_records(archive):
    originals = {}
    for member in archive.namelist():
        if member.startswith(_AUDIO) and member.endswith(".wav"):
            path = PurePosixPath(member)
            key = (path.parent.name, path.name)
            if key in originals:
                raise ValueError(f"Duplicate original archive member {member!r}.")
            originals[key] = member

    records = []
    for member in archive.namelist():
        if not member.startswith(_METADATA) or not member.endswith(".csv"):
            continue
        category = PurePosixPath(member).stem
        data = archive.read(member).decode("utf-8-sig")
        for row in csv.DictReader(io.StringIO(data, newline="")):
            name = PurePosixPath(row["FileName"]).with_suffix(".wav").name
            source_id = int(row["FsID"])
            source_url = row["FsUrl"]
            url_parts = urlsplit(source_url).path.strip("/").split("/")
            if (len(url_parts) != 4 or url_parts[0] != "people" or url_parts[2] != "sounds"
                    or int(url_parts[3]) != source_id):
                raise ValueError(f"Freesound metadata does not match the ID for {name!r}.")
            records.append({
                "id": source_id,
                "author": unquote(url_parts[1]),
                "name": name,
                "category": category,
                "source_url": source_url,
                "search_term": row["SearchTerm"],
                "archive_member": originals.pop((category, name)),
            })
    if originals or len(records) != ORIGINAL_COUNT or len({record["id"] for record in records}) != ORIGINAL_COUNT:
        raise ValueError(f"Expected a one-to-one match for all {ORIGINAL_COUNT} original recordings.")
    return sorted(records, key=lambda record: record["id"])


def read_emo_soundscapes(path):
    """Return original clip records, acoustic features, (V, A) ratings, and RMS envelopes."""
    path = Path(path)
    with path.open("rb") as source:
        digest = hashlib.file_digest(source, "sha256").hexdigest()
        if digest != ARCHIVE_SHA256:
            raise ValueError("Emo-Soundscapes archive SHA-256 does not match the verified official release.")
        source.seek(0)
        with ZipFile(source) as archive:
            records = _read_records(archive)
            valence = _read_ratings(archive, "Valence")
            arousal = _read_ratings(archive, "Arousal")
            features, ratings, envelopes = [], [], []
            for record in records:
                name, member = record["name"], record["archive_member"]
                measured, envelope = _measure(archive.read(member), member)
                features.append(measured)
                ratings.append((valence[name], arousal[name]))
                envelopes.append(envelope)
    return records, np.array(features), np.array(ratings), np.array(envelopes)
