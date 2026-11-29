"""Plan the coast bed gain, foreground rate, and attack before audio rendering."""

import argparse
import csv
import json
from pathlib import Path

import numpy as np


CONTROL_FIELDS = ("bed_gain_db", "foreground_rate_per_minute", "attack_seconds")
# Absolute A anchors shared by every coastal route. The limits are authored controls.
CALM = (-1.55, 6., .55)
ACTIVE = (1.55, 24., .16)
EVENT_GUARD_SECONDS = 1.15
RELEASE_SECONDS = 1.05
BED_GAIN_RATE_LIMIT = 1.
TOLERANCE = 1e-8


def smoothstep(u):
    u = np.clip(u, 0., 1.)
    return u * u * (3. - 2. * u)


def control_curve(start, end, seconds):
    start, end = np.asarray(start, dtype=float), np.asarray(end, dtype=float)
    seconds = np.asarray(seconds)
    progress = smoothstep((seconds - seconds[0]) / (seconds[-1] - seconds[0]))
    target = start + progress[:, None] * (end - start)
    target[0], target[-1] = start, end
    return target


def acoustic_controls(arousal):
    weight = (1. + np.asarray(arousal)) / 2.
    return np.asarray(CALM) + weight[..., None] * (np.asarray(ACTIVE) - CALM)


def plan_events(seconds, events_per_minute, onset_seconds):
    """Place one foreground peak per unit of integrated rate, with equal end slack."""
    left = seconds[0] + EVENT_GUARD_SECONDS
    right = seconds[-1] - EVENT_GUARD_SECONDS
    if left >= right:
        return [], 0.
    clock = np.r_[left, seconds[(seconds > left) & (seconds < right)], right]
    rate = np.interp(clock, seconds, events_per_minute) / 60.
    phase = np.r_[0., np.cumsum(np.diff(clock) * (rate[:-1] + rate[1:]) / 2.)]
    expected = float(phase[-1])
    count = int(np.floor(expected + 1e-12))
    impulses = (expected - (count - 1)) / 2. + np.arange(count)
    anchors = np.interp(impulses, phase, clock)
    attacks = np.interp(anchors, seconds, onset_seconds)
    return [
        {"anchor_seconds": float(anchor), "start_seconds": float(anchor - attack),
         "end_seconds": float(anchor + RELEASE_SECONDS), "attack_seconds": float(attack),
         "release_seconds": RELEASE_SECONDS}
        for anchor, attack in zip(anchors, attacks, strict=True)
    ], expected


def make_plan(start, end, seconds):
    target = control_curve(start, end, seconds)
    controls = acoustic_controls(target[:, 1])
    events, expected = plan_events(seconds, controls[:, 1], controls[:, 2])
    return target, controls, events, expected


def verify_plan(start, end, seconds, controls, events, expected):
    _, reverse, reverse_events, _ = make_plan(end, start, seconds)
    _, valence_only, valence_events, _ = make_plan(start * [-1, 1], end * [-1, 1], seconds)
    _, repeated, repeated_events, repeated_expected = make_plan(start, end, seconds)
    inside = (controls >= np.minimum(CALM, ACTIVE) - TOLERANCE) & (
        controls <= np.maximum(CALM, ACTIVE) + TOLERANCE)
    duration = float(seconds[-1])
    anchors = np.array([event["anchor_seconds"] for event in events])
    reverse_anchors = np.array([event["anchor_seconds"] for event in reverse_events])
    mirror_error = (float(np.max(np.abs(anchors - (duration - reverse_anchors[::-1])), initial=0.))
                    if len(anchors) == len(reverse_anchors) else None)
    gaps = [right["start_seconds"] - left["end_seconds"] for left, right in zip(events, events[1:])]
    max_slew = np.max(np.abs(np.diff(controls, axis=0) / np.diff(seconds)[:, None]), axis=0)
    return {
        "fraction_of_control_samples_in_authored_range": float(np.mean(np.all(inside, axis=1))),
        "expected_foreground_events_in_guarded_interval": expected,
        "scheduled_foreground_events": len(events),
        "event_windows_nonoverlapping": all(gap >= -TOLERANCE for gap in gaps),
        "minimum_gap_between_windows_seconds": min(gaps, default=None),
        "event_windows_in_route": all(0 <= event["start_seconds"] < event["end_seconds"] <= duration for event in events),
        "max_change_per_second_by_control": dict(zip(CONTROL_FIELDS, max_slew.tolist(), strict=True)),
        "bed_gain_rate_limit_db_per_second": BED_GAIN_RATE_LIMIT,
        "bed_gain_rate_pass": bool(max_slew[0] <= BED_GAIN_RATE_LIMIT + TOLERANCE),
        "reverse_max_control_error": float(np.max(np.abs(controls - reverse[::-1]))),
        "reverse_max_peak_time_error_seconds": mirror_error,
        "valence_only_keeps_acoustic_plan": bool(np.array_equal(controls, valence_only) and events == valence_events),
        "deterministic": bool(np.array_equal(controls, repeated) and events == repeated_events
                              and expected == repeated_expected),
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--start", nargs=2, type=float, metavar=("V", "A"), required=True)
    parser.add_argument("--end", nargs=2, type=float, metavar=("V", "A"), required=True)
    parser.add_argument("--duration", type=float, default=20.)
    parser.add_argument("--sample-rate", type=int, default=50, help="Control samples per second")
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    endpoints = np.asarray([args.start, args.end])
    if not np.isfinite(endpoints).all() or np.max(np.abs(endpoints)) > 1:
        parser.error("Each VA coordinate must be finite and between -1 and 1.")
    intervals = args.duration * args.sample_rate
    if not np.isfinite(intervals) or args.sample_rate <= 0 or intervals < 2:
        parser.error("Supply a positive duration and control sample rate with at least two intervals.")
    seconds = np.linspace(0., args.duration, round(intervals) + 1)
    target, controls, events, expected = make_plan(*endpoints, seconds)
    checks = verify_plan(*endpoints, seconds, controls, events, expected)
    if not checks["bed_gain_rate_pass"]:
        parser.error("The bed gain would change too fast. Increase the route duration.")

    args.output.mkdir(parents=True, exist_ok=True)
    linear_gain = 10 ** (controls[:, 0] / 20.)
    table = np.column_stack((seconds, target, controls, linear_gain))
    with (args.output / "curve.csv").open("w", newline="", encoding="utf-8") as file:
        writer = csv.writer(file)
        writer.writerow(("seconds", "target_valence", "target_arousal", *CONTROL_FIELDS, "bed_gain_linear"))
        writer.writerows(np.round(table, 9))
    plan = {
        "schema_version": 1,
        "profile": "coast-ordinal-v1",
        "mapping": "Absolute arousal, smoothstep in time. Control endpoints are authored engineering settings.",
        "attack_definition": "Duration of the foreground amplitude envelope rise to the planned peak.",
        "rate_definition": "Expected foreground wave-peak commands per minute.",
        "valence_policy": "Preserve the requested trajectory for other modalities.",
        "control_anchors": {name: {"A=-1": calm, "A=+1": active}
                            for name, calm, active in zip(CONTROL_FIELDS, CALM, ACTIVE, strict=True)},
        "requested_endpoints_va": endpoints.tolist(),
        "duration_seconds": args.duration,
        "control_sample_count": len(seconds),
        "event_guard_seconds": EVENT_GUARD_SECONDS,
        "events": events,
        "checks": checks,
    }
    (args.output / "events.json").write_text(json.dumps(plan, indent=2, allow_nan=False) + "\n", encoding="utf-8")
    print(f"{len(seconds)} control samples; {len(events)} foreground peaks from {expected:.2f} expected events.")


if __name__ == "__main__":
    main()
