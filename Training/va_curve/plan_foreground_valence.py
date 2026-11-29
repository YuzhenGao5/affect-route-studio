"""Select quiet foreground clips for pre-existing events using a valence trajectory."""

import argparse
from bisect import bisect_left
import csv
from dataclasses import dataclass
from hashlib import sha256
from itertools import groupby
import json
import math
from pathlib import Path
import sys
import tempfile


OUTPUT_FIELDS = (
    "foreground_target_valence",
    "foreground_target_time_clamped",
    "foreground_valence_out_of_range",
    "foreground_status",
    "foreground_clip_id",
    "foreground_audio_path",
    "foreground_category",
    "foreground_theme",
    "foreground_valence_score",
    "foreground_arousal_score",
    "foreground_activation_kind",
    "foreground_activation_score_source",
    "foreground_valence_error",
)
SEGMENT_FIELDS = (
    "first_sample", "last_sample", "start_seconds", "last_sample_seconds",
    "start_target_valence", "last_sample_target_valence", "foreground_valence_out_of_range",
    "foreground_clip_id", "foreground_audio_path", "foreground_category", "foreground_theme",
    "foreground_valence_score", "foreground_arousal_score", "foreground_activation_kind",
    "foreground_activation_score_source",
)


@dataclass(frozen=True)
class Candidate:
    clip_id: str
    audio_path: str
    category: str
    theme: str
    valence: float
    arousal: float
    activation_kind: str = "arousal"
    activation_score_source: str = "unspecified"


def parse_number(value, label, normalized=False):
    try:
        number = float(value)
    except ValueError as error:
        raise ValueError(f"{label} must be a finite number.") from error
    if not math.isfinite(number):
        raise ValueError(f"{label} must be a finite number.")
    if normalized and not -1 <= number <= 1:
        raise ValueError(f"{label} must be in [-1, 1].")
    return number


def read_rows(path, required):
    with path.open(newline="", encoding="utf-8-sig") as handle:
        reader = csv.DictReader(handle)
        fields = reader.fieldnames or []
        if not all(field.strip() for field in fields) or len(set(fields)) != len(fields):
            raise ValueError(f"{path} has a blank or duplicate column name.")
        missing = [field for field in required if field not in fields]
        if missing:
            raise ValueError(f"{path} is missing columns {', '.join(missing)}.")
        rows = []
        for row in reader:
            if None in row or None in row.values():
                raise ValueError(f"{path}, line {reader.line_num}, does not match the header.")
            rows.append(row)
    return fields, rows


def load_candidates(path, theme, max_arousal, measured_only=False):
    required = ["clip_id", "audio_path", "category", "valence_score", "arousal_score"]
    if theme is not None:
        required.append("theme")
    _, rows = read_rows(path, required)
    seen = set()
    candidates = []
    kinds = set()
    for row in rows:
        clip = row["clip_id"]
        if not all(row[field].strip() for field in ("clip_id", "audio_path", "category")):
            raise ValueError(f"{path} has a candidate missing clip_id, audio_path, or category.")
        if clip in seen:
            raise ValueError(f"{path} has a duplicate clip_id {clip!r}.")
        seen.add(clip)
        valence = parse_number(row["valence_score"], f"{path}, {clip!r} valence_score", normalized=True)
        arousal = parse_number(row["arousal_score"], f"{path}, {clip!r} arousal_score", normalized=True)
        clip_theme = row.get("theme", "")
        if theme is not None and clip_theme != theme:
            continue
        kind = row.get("activation_kind") or "arousal"
        source = row.get("activation_score_source") or "unspecified"
        kinds.add(kind)
        if arousal <= max_arousal and (not measured_only or source == "measured"):
            candidates.append(Candidate(clip, row["audio_path"], row["category"], clip_theme, valence, arousal, kind, source))
    if len(kinds) > 1:
        raise ValueError("Screen a single activation measurement type at a time.")
    return candidates


def load_targets(path):
    fields, rows = read_rows(path, ["seconds"])
    valence_field = next((key for key in ("foreground_target_valence", "valence") if key in fields), None)
    if valence_field is None:
        raise ValueError(f"{path} needs foreground_target_valence or valence.")
    if not rows:
        raise ValueError(f"{path} needs at least one trajectory point.")
    points = []
    for line, row in enumerate(rows, start=2):
        seconds = parse_number(row["seconds"], f"{path}, row {line} seconds")
        valence = parse_number(row[valence_field], f"{path}, row {line} {valence_field}", normalized=True)
        if points and seconds <= points[-1][0]:
            raise ValueError(f"{path} seconds must be strictly increasing.")
        points.append((seconds, valence))
    return tuple(zip(*points))


def find_target(seconds, curve_seconds, curve_valence):
    if seconds <= curve_seconds[0]:
        return curve_valence[0], seconds < curve_seconds[0]
    if seconds >= curve_seconds[-1]:
        return curve_valence[-1], seconds > curve_seconds[-1]
    right = bisect_left(curve_seconds, seconds)
    left = right - 1
    fraction = (seconds - curve_seconds[left]) / (curve_seconds[right] - curve_seconds[left])
    return curve_valence[left] + fraction * (curve_valence[right] - curve_valence[left]), False


def choose_candidate(candidates, valence, seed, event_index):
    distances = [abs(candidate.valence - valence) for candidate in candidates]
    closest = min(distances)
    tied = [candidate for candidate, distance in zip(candidates, distances)
            if math.isclose(distance, closest, rel_tol=0.0, abs_tol=1e-12)]
    if len(tied) == 1:
        return tied[0]

    def tie_key(candidate):
        encoded = json.dumps([seed, event_index, candidate.clip_id], separators=(",", ":")).encode("utf-8")
        return sha256(encoded).digest(), candidate.clip_id

    return min(tied, key=tie_key)


def candidate_fields(candidate):
    return dict(foreground_clip_id=candidate.clip_id, foreground_audio_path=candidate.audio_path,
                foreground_category=candidate.category, foreground_theme=candidate.theme,
                foreground_valence_score=candidate.valence, foreground_arousal_score=candidate.arousal,
                foreground_activation_kind=candidate.activation_kind,
                foreground_activation_score_source=candidate.activation_score_source)


def outside_valence_range(target, lowest, highest):
    return int(target < lowest - 1e-12 or target > highest + 1e-12)


def plan_segments(candidates, curve_seconds, curve_valence, seed):
    """Group consecutive control samples with the same valence match and coverage."""
    if not candidates:
        return []
    lowest = min(candidate.valence for candidate in candidates)
    highest = max(candidate.valence for candidate in candidates)

    def match(index):
        target = curve_valence[index]
        return choose_candidate(candidates, target, seed, 0), outside_valence_range(target, lowest, highest)

    segments = []
    for (candidate, outside), indices in groupby(range(len(curve_valence)), key=match):
        first = next(indices)
        last = max(indices, default=first)
        segments.append(dict(first_sample=first, last_sample=last,
                             start_seconds=curve_seconds[first], last_sample_seconds=curve_seconds[last],
                             start_target_valence=curve_valence[first], last_sample_target_valence=curve_valence[last],
                             foreground_valence_out_of_range=outside, **candidate_fields(candidate)))
    return segments


def plan_events(events, candidates, curve_seconds, curve_valence, seed, *, stable_ties=False):
    if candidates:
        lowest = min(candidate.valence for candidate in candidates)
        highest = max(candidate.valence for candidate in candidates)
    results = []
    for index, event in enumerate(events):
        seconds = parse_number(event["event_seconds"], f"Event {index + 1} event_seconds")
        target, clamped = find_target(seconds, curve_seconds, curve_valence)
        result = {**event, "foreground_target_valence": target, "foreground_target_time_clamped": int(clamped)}
        if candidates:
            selected = choose_candidate(candidates, target, seed, 0 if stable_ties else index)
            result.update(foreground_valence_out_of_range=outside_valence_range(target, lowest, highest),
                          foreground_status="selected", foreground_valence_error=abs(selected.valence - target),
                          **candidate_fields(selected))
        else:
            result["foreground_status"] = "no_eligible_candidate"
        results.append(result)
    return results


def write_rows(path, fields, rows):
    path.parent.mkdir(parents=True, exist_ok=True)
    staged = None
    try:
        with tempfile.NamedTemporaryFile(mode="w", newline="", encoding="utf-8",
                                         dir=path.parent, delete=False) as handle:
            staged = Path(handle.name)
            writer = csv.DictWriter(handle, fieldnames=fields, lineterminator="\n")
            writer.writeheader()
            writer.writerows(rows)
        staged.replace(path)
    finally:
        if staged is not None:
            staged.unlink(missing_ok=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--scores", type=Path, required=True, help="Candidate scores CSV with normalized V/A scores")
    parser.add_argument("--targets", type=Path, required=True, help="Target valence trajectory CSV")
    parser.add_argument("--events", type=Path, required=True, help="Existing event schedule CSV")
    parser.add_argument("--theme", help="Require an exact match in the candidate theme column")
    parser.add_argument("--max-arousal", default="0", help="Inclusive arousal or startlingness limit (default 0)")
    parser.add_argument("--measured-activation-only", action="store_true",
                        help="Require an individually measured arousal or startlingness score")
    parser.add_argument("--seed", type=int, default=0, help="Seed used only for equal valence distances")
    parser.add_argument("--output", type=Path, required=True, help="Output event CSV with foreground choices")
    args = parser.parse_args()
    try:
        if args.output.resolve() in {path.resolve() for path in (args.scores, args.targets, args.events)}:
            raise ValueError("Write the foreground plan to a separate file from all inputs.")
        max_arousal = parse_number(args.max_arousal, "--max-arousal", normalized=True)
        candidates = load_candidates(args.scores, args.theme, max_arousal, args.measured_activation_only)
        curve_seconds, curve_valence = load_targets(args.targets)
        fields, events = read_rows(args.events, ["event_seconds"])
        conflicting = [field for field in fields if field in OUTPUT_FIELDS]
        if conflicting:
            raise ValueError(f"Event schedule already contains planner columns {', '.join(conflicting)}.")
        rows = plan_events(events, candidates, curve_seconds, curve_valence, args.seed)
        write_rows(args.output, fields + list(OUTPUT_FIELDS), rows)
    except (OSError, ValueError, csv.Error) as error:
        parser.error(str(error))

    selected = sum(row["foreground_status"] == "selected" for row in rows)
    print(f"Selected foreground for {selected}/{len(rows)} events using {len(candidates)} eligible candidates.")
    if not candidates:
        print("No eligible foreground candidates after theme and arousal filtering.", file=sys.stderr)
    clamped = sum(row["foreground_target_time_clamped"] for row in rows)
    if clamped:
        print(f"Used a trajectory endpoint for {clamped} event(s) outside its time range.", file=sys.stderr)
    outside = sum(row.get("foreground_valence_out_of_range", 0) for row in rows)
    if outside:
        print(f"{outside} event target(s) outside the eligible valence range were matched to the nearest score.",
              file=sys.stderr)


if __name__ == "__main__":
    main()
