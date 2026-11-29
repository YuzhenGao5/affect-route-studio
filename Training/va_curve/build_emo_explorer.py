"""Embed a fitted Emo-Soundscapes map in its standalone HTML explorer."""

import argparse
import json
from pathlib import Path


MARKER = "__EMO_MAP_JSON__"


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--map", type=Path, required=True, help="Fitted soundscape map JSON")
    parser.add_argument("--output", type=Path, required=True, help="Standalone HTML file")
    args = parser.parse_args()
    template_path = Path(__file__).with_name("emo_soundscape_explorer.html")
    if args.output.resolve() in (args.map.resolve(), template_path.resolve()):
        parser.error("--output must be different from the map and the HTML template.")

    data = json.loads(args.map.read_text(encoding="utf-8"))
    payload = json.dumps(data, ensure_ascii=False, separators=(",", ":"), allow_nan=False)
    # Prevent file metadata from closing the HTML script tag.
    payload = payload.replace("<", r"\u003c").replace(">", r"\u003e").replace("&", r"\u0026")
    template = template_path.read_text(encoding="utf-8")
    if template.count(MARKER) != 1:
        raise ValueError("Expected exactly one map placeholder in the explorer template.")
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(template.replace(MARKER, payload), encoding="utf-8")
    print(f"Wrote {args.output.resolve()}")


if __name__ == "__main__":
    main()
