"""Probe a coast control plan on the approved bed and foreground in memory."""

import argparse
import csv
import hashlib
import json
import math
from pathlib import Path

import numpy as np
from scipy.ndimage import uniform_filter1d
from scipy.signal import butter, resample_poly, sosfiltfilt

from affect_mapping import write_json
from plan_affect_route import load_pcm
from plan_coast_ordinal import CONTROL_FIELDS, smoothstep


PEAK_CEILING_DBTP = -1.0
FOREGROUND_CEILING_DBTP = -9.0
BED_EDGE_FADE_SECONDS = .025
ENVELOPE_SECONDS = .02
LEVEL_WINDOW_SECONDS = .10
COMMAND_TOLERANCE_SECONDS = .001
CONTROLS = ("seconds", "target_valence", "target_arousal", *CONTROL_FIELDS)


def db(amplitude):
    return float(20 * np.log10(max(amplitude, 1e-12)))


def rms(samples):
    return float(np.sqrt(np.mean(samples ** 2)))


def true_peak(samples):
    return float(np.max(np.abs(resample_poly(samples, 4, 1, axis=0))))


def read_controls(path):
    with path.open(encoding="utf-8-sig", newline="") as handle:
        reader = csv.DictReader(handle)
        if reader.fieldnames is None or not set(CONTROLS).issubset(reader.fieldnames):
            raise ValueError("The curve must provide seconds, VA targets, bed gain, foreground rate and attack.")
        rows = [tuple(float(row[key]) for key in CONTROLS) for row in reader]
    values = np.asarray(rows)
    if len(rows) < 2 or not np.isfinite(values).all():
        raise ValueError("The curve must contain at least two finite control rows.")
    if values[0, 0] != 0 or np.any(np.diff(values[:, 0]) <= 0):
        raise ValueError("Curve times must start at zero and increase strictly.")
    if np.any(values[:, 4:] <= 0) or np.any(np.abs(values[:, 1:3]) > 1):
        raise ValueError("VA targets must be in [-1, 1] and event rate and attack must be positive.")
    return dict(zip(CONTROLS, values.T))


def stereo(samples):
    if samples.ndim == 1:
        return np.repeat(samples[:, None], 2, axis=1)
    if samples.shape[1] == 1:
        return np.repeat(samples, 2, axis=1)
    return samples


def rms_envelope(samples, rate):
    frame = max(1, round(ENVELOPE_SECONDS * rate))
    power = uniform_filter1d(np.mean(samples ** 2, axis=1), frame, mode="constant")
    return np.sqrt(np.maximum(power, 0))


def prepare_foreground(path, target_rate, before, after):
    rate, samples = load_pcm(path)
    samples = stereo(samples)
    divisor = math.gcd(rate, target_rate)
    if rate != target_rate:
        samples = resample_poly(samples, target_rate // divisor, rate // divisor, axis=0)
    highpass = butter(2, 55, fs=target_rate, btype="highpass", output="sos")
    samples = sosfiltfilt(highpass, samples, axis=0)
    envelope = rms_envelope(samples, target_rate)
    available = envelope[before:len(samples) - after]
    if not len(available) or np.max(available) < 1e-5:
        raise ValueError("The foreground needs a non-silent crest with enough PCM for the attack and release.")
    crest = before + int(np.argmax(available))
    return samples, crest


def read_events(path, controls, rate, frame_count):
    payload = json.loads(path.read_text(encoding="utf-8-sig"))
    commands = []
    for event in payload["events"]:
        start, anchor, stop, attack, release = (
            float(event[key]) for key in ("start_seconds", "anchor_seconds", "end_seconds",
                                          "attack_seconds", "release_seconds")
        )
        if not np.isfinite([start, anchor, stop, attack, release]).all():
            raise ValueError("Event times must be finite.")
        if not 0 <= start < anchor < stop <= controls["seconds"][-1] + COMMAND_TOLERANCE_SECONDS:
            raise ValueError("An event falls outside the route timeline.")
        attack_from_curve = np.interp(anchor, controls["seconds"], controls["attack_seconds"])
        discrepancies = (abs(anchor - start - attack), abs(stop - anchor - release),
                         abs(attack - attack_from_curve))
        if max(discrepancies) > COMMAND_TOLERANCE_SECONDS:
            raise ValueError("Event support or attack differs from the continuous control curve.")
        first, crest, last = (round(seconds * rate) for seconds in (start, anchor, stop))
        if not 0 <= first < crest < last - 1 < frame_count:
            raise ValueError("An event falls outside the available bed samples.")
        if commands and first < commands[-1][2]:
            raise ValueError("Events must fit inside the bed in chronological, non-overlapping order.")
        commands.append((first, crest, last, attack, release))
    return commands


def rise_seconds(envelope, peak_index, rate):
    values = envelope[:peak_index + 1]
    if values[-1] <= 1e-8:
        return None
    crossings = []
    for fraction in (.10, .90):
        threshold = fraction * values[-1]
        below = np.flatnonzero(values < threshold)
        if not len(below):
            return None
        index = below[-1]
        crossings.append(index + (threshold - values[index]) / (values[index + 1] - values[index]))
    return float((crossings[1] - crossings[0]) / rate)


def probe_event(bed, source, source_crest, command, rate):
    first, anchor, last, attack, release = command
    before, after = anchor - first, last - anchor
    position = np.arange(-before, after)
    fade = smoothstep(np.where(position < 0, 1 + position / before, 1 - position / (after - 1)))
    grain = source[source_crest - before:source_crest + after] * fade[:, None]

    half_window = round(LEVEL_WINDOW_SECONDS * rate / 2)
    bed_at_anchor = rms(bed[anchor - half_window:anchor + half_window])
    grain_at_anchor = rms(grain[before - half_window:before + half_window])
    if min(bed_at_anchor, grain_at_anchor) < 1e-7:
        raise ValueError("The bed and foreground must both have energy around each event anchor.")
    matching_gain = bed_at_anchor / grain_at_anchor
    grain_peak = true_peak(grain)
    peak_limited_gain = 10 ** (FOREGROUND_CEILING_DBTP / 20) / grain_peak
    gain = min(matching_gain, peak_limited_gain)
    grain *= gain
    envelope = rms_envelope(grain, rate)
    diagnostic_peak = int(np.argmax(envelope[:before + half_window]))
    measured_rise = rise_seconds(envelope, diagnostic_peak, rate)
    return grain, {
        "set_attack_seconds": attack,
        "set_release_seconds": release,
        "placed_first_sample_seconds": first / rate,
        "placed_anchor_sample_seconds": anchor / rate,
        "placed_end_exclusive_seconds": last / rate,
        "foreground_envelope_peak_seconds": (first + diagnostic_peak) / rate,
        "foreground_measured_10_to_90_rise_seconds": measured_rise,
        "foreground_crest_rms_relative_to_bed_db": db(grain_at_anchor * gain / bed_at_anchor),
        "foreground_peak_dbtp_approximate": db(grain_peak * gain),
        "foreground_gain_db": db(gain),
        "foreground_peak_cap_applied": gain < matching_gain,
    }


def file_info(path):
    with path.open("rb") as handle:
        digest = hashlib.file_digest(handle, "sha256").hexdigest()
    return {"file": str(path.resolve()), "sha256": digest}


def run_probe(curve_path, events_path, bed_path, foreground_path):
    controls = read_controls(curve_path)
    rate, bed = load_pcm(bed_path)
    duration = float(controls["seconds"][-1])
    frame_count = round(duration * rate)
    if frame_count > len(bed) or frame_count < rate:
        raise ValueError("The approved bed must provide the full route duration of at least one second.")
    commands = read_events(events_path, controls, rate, frame_count)
    if any(min(anchor - first, last - anchor) < round(LEVEL_WINDOW_SECONDS * rate / 2)
           for first, anchor, last, _, _ in commands):
        raise ValueError("Each event must fit the 100 ms diagnostic level window around its anchor.")
    time = np.arange(frame_count) / rate
    track = np.interp(time, controls["seconds"], controls["bed_gain_db"])
    bed = stereo(bed[:frame_count]) * (10 ** (track / 20))[:, None]
    mixed = bed.copy()
    diagnostics = []
    source_crest_seconds = None
    if commands:
        max_attack = max(anchor - first for first, anchor, _, _, _ in commands)
        max_release = max(last - anchor for _, anchor, last, _, _ in commands)
        source, source_crest = prepare_foreground(foreground_path, rate, max_attack, max_release)
        source_crest_seconds = source_crest / rate
        for command in commands:
            grain, info = probe_event(bed, source, source_crest, command, rate)
            mixed[command[0]:command[2]] += grain
            diagnostics.append(info)
    edges = np.minimum(time, time[-1] - time)
    mixed *= smoothstep(edges / BED_EDGE_FADE_SECONDS)[:, None]
    peak = true_peak(mixed)
    trim = min(1., 10 ** (PEAK_CEILING_DBTP / 20) / max(peak, 1e-12))
    actual_peak_db = db(true_peak(mixed * trim))
    gaps = np.diff([cmd[1] / rate for cmd in commands])
    return {
        "scope": "In-memory probe of planned bed gain and foreground placement for these WAVs. "
                 "Front-layer rise uses a 20 ms RMS envelope near each scheduled anchor. "
                 "The attack command sets a fade duration. Measured rise measures the shaped source. "
                 "Density describes placed foreground events; the bed may already contain transients.",
        "inputs": {key: file_info(path) for key, path in
                   (("curve", curve_path), ("event_schedule", events_path), ("bed", bed_path),
                    ("foreground", foreground_path))},
        "duration_seconds": duration,
        "sample_rate": rate,
        "peak_ceiling_dbtp_approximate": PEAK_CEILING_DBTP,
        "pre_master_peak_dbtp_approximate": db(peak),
        "pre_master_headroom_to_ceiling_db": PEAK_CEILING_DBTP - db(peak),
        "applied_uniform_trim_db": db(trim),
        "post_master_peak_dbtp_approximate": actual_peak_db,
        "peak_ceiling_pass": actual_peak_db <= PEAK_CEILING_DBTP + 1e-8,
        "post_master_rms_dbfs": db(rms(mixed) * trim),
        "bed_gain_db_range": [float(controls["bed_gain_db"].min()), float(controls["bed_gain_db"].max())],
        "target_foreground_rate_per_minute_range": [float(controls["foreground_rate_per_minute"].min()),
                                                   float(controls["foreground_rate_per_minute"].max())],
        "placed_foreground_event_count": len(diagnostics),
        "placed_foreground_event_rate_per_minute": len(diagnostics) * 60 / duration,
        "minimum_placed_anchor_gap_seconds": float(gaps.min()) if len(gaps) else None,
        "all_scheduled_events_inside_bed_and_non_overlapping": True,
        "source_foreground_crest_seconds": source_crest_seconds,
        "foreground_gains": "Each tapered grain targets the bed's local 100 ms RMS around its anchor.",
        "foreground_peak_ceiling_dbtp_approximate": FOREGROUND_CEILING_DBTP,
        "events": diagnostics,
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--curve", type=Path, required=True)
    parser.add_argument("--events", type=Path, required=True)
    parser.add_argument("--bed", type=Path, required=True)
    parser.add_argument("--foreground", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    inputs = (args.curve, args.events, args.bed, args.foreground)
    if args.output.resolve() in {path.resolve() for path in inputs}:
        parser.error("The probe summary must not overwrite an input file.")
    try:
        report = run_probe(*inputs)
        write_json(args.output, report)
    except (OSError, ValueError, KeyError, TypeError) as error:
        parser.error(str(error))
    print(f"Probed {report['placed_foreground_event_count']} events, "
          f"peak {report['post_master_peak_dbtp_approximate']:.2f} dBTP after "
          f"{report['applied_uniform_trim_db']:.2f} dB of uniform trim.")


if __name__ == "__main__":
    main()
