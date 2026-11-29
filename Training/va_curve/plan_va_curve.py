"""Generate a normalized two-channel valence and arousal trajectory."""

import argparse
import csv
import math
from pathlib import Path
import tempfile


def validate_point(point):
    valence, arousal = point
    if not all(math.isfinite(value) and -1.0 <= value <= 1.0 for value in (valence, arousal)):
        raise ValueError("Each valence and arousal coordinate must be finite and in [-1, 1].")
    return float(valence), float(arousal)


def plan_curve(start, end, duration, sample_rate=50):
    """Return (seconds, valence, arousal) samples including both endpoints."""
    start_v, start_a = validate_point(start)
    end_v, end_a = validate_point(end)
    if not math.isfinite(duration) or duration <= 0:
        raise ValueError("Duration must be finite and positive.")
    if isinstance(sample_rate, bool) or not isinstance(sample_rate, int) or sample_rate <= 0:
        raise ValueError("The sample rate must be a positive integer.")

    grid_size = duration * sample_rate
    if not math.isfinite(grid_size):
        raise ValueError("Duration and sample rate exceed the supported numeric range.")
    intervals = max(1, math.ceil(grid_size))
    curve = [(0.0, start_v, start_a)]
    for index in range(1, intervals):
        progress = index / intervals
        eased = progress * progress * (3.0 - 2.0 * progress)
        curve.append((duration * progress,
                      start_v + (end_v - start_v) * eased,
                      start_a + (end_a - start_a) * eased))
    curve.append((float(duration), end_v, end_a))
    return curve


def write_curve(path, curve):
    path.parent.mkdir(parents=True, exist_ok=True)
    staged = None
    try:
        with tempfile.NamedTemporaryFile(mode="w", newline="", encoding="utf-8",
                                         dir=path.parent, delete=False) as handle:
            staged = Path(handle.name)
            writer = csv.writer(handle, lineterminator="\n")
            writer.writerow(("seconds", "valence", "arousal"))
            writer.writerows(curve)
        staged.replace(path)
    finally:
        if staged is not None:
            staged.unlink(missing_ok=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--start", type=float, nargs=2, required=True, metavar=("V", "A"))
    parser.add_argument("--end", type=float, nargs=2, required=True, metavar=("V", "A"))
    parser.add_argument("--duration", type=float, required=True, help="Duration in seconds")
    parser.add_argument("--sample-rate", type=int, default=50, help="Minimum sampling density in Hz")
    parser.add_argument("--output", type=Path, required=True, help="Destination CSV file")
    args = parser.parse_args()
    try:
        curve = plan_curve(args.start, args.end, args.duration, args.sample_rate)
        write_curve(args.output, curve)
    except (ValueError, OSError) as error:
        parser.error(str(error))
    print(f"Wrote {len(curve)} VA samples to {args.output}")


if __name__ == "__main__":
    main()
