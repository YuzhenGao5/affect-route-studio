"""Export background and foreground sound controls for a valence-arousal route."""

import argparse
import csv
import json
from pathlib import Path
from statistics import median
import tempfile

if __package__:
    from .arousal_mapping import export_arousal_map
    from .plan_foreground_valence import (
        OUTPUT_FIELDS, SEGMENT_FIELDS, load_candidates, parse_number, plan_events, plan_segments, read_rows, write_rows,
    )
else:
    from arousal_mapping import export_arousal_map
    from plan_foreground_valence import (
        OUTPUT_FIELDS, SEGMENT_FIELDS, load_candidates, parse_number, plan_events, plan_segments, read_rows, write_rows,
    )


BACKGROUND_COLUMNS = {
    "background_trend_dbfs": "bed_level_dbfs",
    "background_target_rms": "smoothed_target_rms",
    "background_target_rms_dbfs": "smoothed_target_dbfs",
}
EVENT_COLUMNS = ("event_seconds", "target_rms_dbfs")
OUTPUT_FILE_NAMES = ("target-curves.csv", "foreground-valence-path.csv", "foreground-plan.csv", "render-parameters.json")


def build_tracks(arousal_csv, source_rms_dbfs):
    fields = ("seconds", "target_arousal", "supported_arousal", "foreground_target_valence")
    source_fields = {**{field: field for field in fields}, **BACKGROUND_COLUMNS}
    _, points = read_rows(arousal_csv, source_fields.values())
    tracks = {name: [float(point[field]) for point in points] for name, field in source_fields.items()}
    target_levels = tracks["background_target_rms_dbfs"]
    reference = median(target_levels) if source_rms_dbfs is None else source_rms_dbfs
    tracks["background_gain_db"] = [level - reference for level in target_levels]
    tracks["background_gain_linear"] = [10.0 ** (gain / 20.0) for gain in tracks["background_gain_db"]]
    return tracks, reference


def export_render_parameters(map_path, output, start, end, duration, sample_rate=50, *,
                             theme=None, events_path=None, scores_path=None, activation_limit=0.0,
                             measured_only=False, seed=0, source_rms_dbfs=None):
    """Write sampled curves, optional foreground assignments and a combined JSON plan."""
    activation_limit = parse_number(activation_limit, "Activation limit", normalized=True)
    if source_rms_dbfs is not None:
        source_rms_dbfs = parse_number(source_rms_dbfs, "Background source RMS")
        if source_rms_dbfs > 0:
            raise ValueError("Background source RMS must be at most 0 dBFS.")

    inputs = {path.resolve() for path in (map_path, events_path, scores_path) if path is not None}
    if any((output / name).resolve() in inputs for name in OUTPUT_FILE_NAMES):
        raise ValueError("Choose an output directory that keeps the input files intact.")

    schedule_fields, events = ["event_seconds"], []
    if events_path is not None:
        schedule_fields, events = read_rows(events_path, schedule_fields)
        conflicting = [field for field in schedule_fields if field in OUTPUT_FIELDS]
        if conflicting:
            raise ValueError(f"Event schedule already contains planner columns {', '.join(conflicting)}.")
    candidates = [] if scores_path is None else load_candidates(scores_path, theme, activation_limit, measured_only)
    payload = json.loads(map_path.read_text(encoding="utf-8"))

    output.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=output) as temporary:
        staged = Path(temporary)
        arousal_dir = staged / "arousal"
        mapping_report = export_arousal_map(payload, arousal_dir, start, end, duration, sample_rate)
        tracks, reference = build_tracks(arousal_dir / "arousal-mapping.csv", source_rms_dbfs)
        curve_seconds, curve_valence = tracks["seconds"], tracks["foreground_target_valence"]
        segments = plan_segments(candidates, curve_seconds, curve_valence, seed)
        covered_samples = sum(segment["last_sample"] - segment["first_sample"] + 1
                              for segment in segments if not segment["foreground_valence_out_of_range"])
        planned = plan_events(events, candidates, curve_seconds, curve_valence, seed, stable_ties=True)
        json_events = []
        for index, event in enumerate(planned, start=1):
            if scores_path is None:
                event["foreground_status"] = "target_only"
            numeric_fields = {field: parse_number(event[field], f"Event {index} {field}")
                              for field in EVENT_COLUMNS if field in event}
            json_events.append({**event, **numeric_fields})

        foreground = {
            "mode": "select_clips" if scores_path is not None else "targets_only",
            "scene_theme": theme,
            "target_track": "foreground_target_valence",
            "eligible_candidate_count": len(candidates),
            "eligible_valence_range": [min(candidate.valence for candidate in candidates),
                                       max(candidate.valence for candidate in candidates)] if candidates else None,
            "supported_valence_fraction": covered_samples / len(curve_valence) if candidates else None,
            "segments": segments,
            "events": json_events,
        }
        if scores_path is not None:
            foreground.update(activation_limit=activation_limit, measured_activation_only=measured_only, seed=seed,
                              activation_kind=candidates[0].activation_kind if candidates else None,
                              candidate_path_base=str(scores_path.resolve().parent))
        result = {
            "schema_version": 1,
            "route": {"start_va": list(start), "end_va": list(end), "duration_seconds": duration,
                      "sample_count": len(tracks["seconds"]), "requested_samples_per_second": sample_rate},
            "background": {
                "gain_reference": "source_rms_dbfs" if source_rms_dbfs is not None else "route_median_target_rms_dbfs",
                "gain_reference_dbfs": reference,
                "supported_arousal_fraction": mapping_report["matches_original_arousal_fraction"],
                "target_arousal_spearman": mapping_report["target_arousal_spearman"]["smoothed_target_rms"],
            },
            "foreground": foreground,
            "tracks": tracks,
        }
        curves_name, segments_name, events_name, json_name = OUTPUT_FILE_NAMES
        curve_rows = (dict(zip(tracks, point, strict=True)) for point in zip(*tracks.values(), strict=True))
        write_rows(staged / curves_name, list(tracks), curve_rows)
        write_rows(staged / segments_name, SEGMENT_FIELDS, segments)
        write_rows(staged / events_name, schedule_fields + list(OUTPUT_FIELDS), planned)
        (staged / json_name).write_text(json.dumps(result, indent=2, allow_nan=False) + "\n", encoding="utf-8")
        for name in OUTPUT_FILE_NAMES:
            (staged / name).replace(output / name)
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--map", type=Path, required=True, help="Existing Emo-Soundscapes map.json")
    parser.add_argument("--start", nargs=2, type=float, required=True, metavar=("V", "A"))
    parser.add_argument("--end", nargs=2, type=float, required=True, metavar=("V", "A"))
    parser.add_argument("--duration", type=float, required=True, help="Duration in seconds")
    parser.add_argument("--sample-rate", type=int, default=50, help="Minimum control sampling density in Hz")
    parser.add_argument("--output", type=Path, required=True, help="Directory for the JSON plan and CSV tables")
    parser.add_argument("--bed-source-rms-dbfs", type=float, help="Measured RMS dBFS of the background to render")
    parser.add_argument("--theme", help="Optional exact match for the candidate theme column")
    parser.add_argument("--events", type=Path, help="Foreground schedule CSV with event_seconds")
    parser.add_argument("--scores", type=Path, help="Scored foreground catalog CSV")
    parser.add_argument("--max-arousal", type=float, default=0.0, help="Inclusive normalized activation limit")
    parser.add_argument("--measured-activation-only", action="store_true")
    parser.add_argument("--seed", type=int, default=0, help="Tie-breaking seed for foreground selection")
    args = parser.parse_args()
    try:
        result = export_render_parameters(
            args.map, args.output, args.start, args.end, args.duration, args.sample_rate, theme=args.theme,
            events_path=args.events, scores_path=args.scores, activation_limit=args.max_arousal,
            measured_only=args.measured_activation_only, seed=args.seed, source_rms_dbfs=args.bed_source_rms_dbfs,
        )
    except (KeyError, OSError, OverflowError, TypeError, ValueError, csv.Error) as error:
        parser.error(str(error))

    foreground = result["foreground"]
    events = foreground["events"]
    selected = sum(event["foreground_status"] == "selected" for event in events)
    print(f"Wrote {result['route']['sample_count']} control samples and {len(foreground['segments'])} foreground intervals.")
    if events:
        print(f"Selected clips for {selected}/{len(events)} scheduled events.")


if __name__ == "__main__":
    main()
