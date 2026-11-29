"""Plot a numeric affect route and its controls before audio rendering."""

import argparse
import csv
import os
from pathlib import Path
import sys

import matplotlib
import numpy as np

matplotlib.use("Agg")

from matplotlib import font_manager, ft2font, pyplot as plt


COLUMNS = (
    "seconds", "target_valence", "target_arousal", "feasible_arousal",
    "predicted_arousal", "level_dbfs", "brightness_db", "level_gain_db",
    "brightness_shift_db",
)

CHINESE = {
    "title": "渲染前的路线规划与预测",
    "target": "目标",
    "feasible": "可达",
    "predicted": "预测",
    "arousal": "唤醒度",
    "level": "规划声级 (dBFS)",
    "brightness": "亮度调整 (dB)",
    "seconds": "时间 (秒)",
}
ENGLISH = {
    "title": "Pre-render affect route and prediction",
    "target": "Target",
    "feasible": "Feasible",
    "predicted": "Predicted",
    "arousal": "Arousal",
    "level": "Planned level (dBFS)",
    "brightness": "Brightness shift (dB)",
    "seconds": "Time (s)",
}


def read_curve(path: Path, columns: tuple[str, ...] = COLUMNS) -> dict[str, np.ndarray]:
    with path.open(encoding="utf-8-sig", newline="") as source:
        reader = csv.DictReader(source, strict=True)
        fields = reader.fieldnames or []
        missing = [column for column in columns if column not in fields]
        if missing:
            raise ValueError(f"Missing CSV columns: {', '.join(missing)}")
        if len(set(fields)) != len(fields):
            raise ValueError("CSV column names must be unique")

        rows = []
        for row in reader:
            if None in row:
                raise ValueError(f"CSV line {reader.line_num} has extra values")
            try:
                values = [float(row[column]) for column in columns]
            except (TypeError, ValueError) as error:
                raise ValueError(f"CSV line {reader.line_num} must have numeric values") from error
            if not np.isfinite(values).all():
                raise ValueError(f"CSV line {reader.line_num} must have finite values")
            rows.append(values)

    if len(rows) < 2:
        raise ValueError("The route must contain at least two time samples")
    data = dict(zip(columns, np.asarray(rows).T, strict=True))
    times = data["seconds"]
    if times[0] < 0 or np.any(times[1:] <= times[:-1]):
        raise ValueError("CSV seconds must be non-negative and strictly increasing")
    return data


def chinese_font(labels: dict[str, str] = CHINESE) -> font_manager.FontProperties | None:
    preferred_names = (
        "Microsoft YaHei", "Noto Sans CJK SC", "Noto Sans SC", "Source Han Sans SC",
        "PingFang SC", "WenQuanYi Zen Hei", "Microsoft JhengHei", "SimHei",
    )
    candidates = []
    if sys.platform == "win32":
        windows_dir = Path(os.environ.get("WINDIR", "C:/Windows"))
        candidates.append(windows_dir / "Fonts" / "msyh.ttc")

    installed = font_manager.fontManager.ttflist
    candidates.extend(Path(font.fname) for name in preferred_names for font in installed
                      if font.name == name and font.style == "normal")
    candidates.extend(Path(font.fname) for font in installed if font.style == "normal")
    required_glyphs = {ord(character) for label in labels.values() for character in label}
    for candidate in dict.fromkeys(candidates):
        try:
            glyphs = ft2font.FT2Font(str(candidate)).get_charmap()
        except (OSError, RuntimeError):
            continue
        if required_glyphs.issubset(glyphs):
            return font_manager.FontProperties(fname=str(candidate))
    return None


def plot_curve(data: dict[str, np.ndarray], output: Path) -> None:
    font = chinese_font()
    labels = CHINESE if font is not None else ENGLISH
    times = data["seconds"]
    figure, (arousal, level, brightness) = plt.subplots(
        3, 1, sharex=True, figsize=(9, 6), height_ratios=(2, 1, 1), layout="constrained",
    )
    try:
        figure.suptitle(labels["title"], fontsize=16, fontproperties=font)
        for key, color, style, width in (
            ("target", "#23445F", "-", 2.6),
            ("feasible", "#A96915", "--", 2.1),
            ("predicted", "#007E78", ":", 2.5),
        ):
            arousal.plot(times, data[f"{key}_arousal"], color=color, linestyle=style,
                         linewidth=width, label=labels[key])
        arousal.set_ylabel(labels["arousal"], fontproperties=font)
        arousal.legend(loc="best", ncol=3, frameon=False, prop=font)

        level.plot(times, data["level_dbfs"], color="#3E5C87", linewidth=2)
        level.set_ylabel(labels["level"], fontproperties=font)
        brightness.plot(times, data["brightness_shift_db"], color="#835A86", linewidth=2)
        brightness.set_ylabel(labels["brightness"], fontproperties=font)
        brightness.set_xlabel(labels["seconds"], fontproperties=font)
        brightness.set_xlim(times[0], times[-1])

        for axis in (arousal, level, brightness):
            axis.spines[["top", "right"]].set_visible(False)
            axis.set_axisbelow(True)
            axis.grid(axis="y", color="#DDE4E9", linewidth=0.8)

        output.parent.mkdir(parents=True, exist_ok=True)
        figure.savefig(output, dpi=160, format="png", facecolor="white")
    finally:
        plt.close(figure)


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--curve", type=Path, required=True, help="Path to the input CSV")
    parser.add_argument("--output", type=Path, required=True, help="Path to the output PNG")
    args = parser.parse_args()
    try:
        if args.curve.resolve() == args.output.resolve():
            raise ValueError("Input CSV and output PNG must use different paths")
        plot_curve(read_curve(args.curve), args.output)
    except (csv.Error, OSError, ValueError) as error:
        parser.error(str(error))


if __name__ == "__main__":
    main()
