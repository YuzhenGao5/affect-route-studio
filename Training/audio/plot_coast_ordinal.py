"""Plot the coastal sound controls and the scheduled foreground wave peaks."""

import argparse
import json
from pathlib import Path

import numpy as np

from plan_coast_ordinal import CONTROL_FIELDS
from plot_affect_route import chinese_font, plt, read_curve


CHINESE = {
    "title": "海岸音景的渲染前控制曲线",
    "target": "目标唤醒度",
    "gain": "底声增益 (dB)",
    "rate": "前景浪声 (次/分钟)",
    "attack": "起音时长 (毫秒)",
    "events": "计划浪峰",
    "time": "时间 (秒)",
}
ENGLISH = {
    "title": "Coastal soundscape controls before rendering",
    "target": "Target arousal",
    "gain": "Bed gain (dB)",
    "rate": "Foreground waves (events/min)",
    "attack": "Attack (ms)",
    "events": "Scheduled wave peak",
    "time": "Time (s)",
}


def plot(data, events, output):
    font = chinese_font(CHINESE)
    labels = CHINESE if font is not None else ENGLISH
    time = data["seconds"]
    figure, panels = plt.subplots(4, 1, sharex=True, figsize=(9.5, 7), layout="constrained")
    try:
        figure.suptitle(labels["title"], fontsize=17, fontproperties=font)
        tracks = (
            ("target_arousal", "target", "#203c53", 1.),
            ("bed_gain_db", "gain", "#4466a2", 1.),
            ("foreground_rate_per_minute", "rate", "#9e5818", 1.),
            ("attack_seconds", "attack", "#17756d", 1000.),
        )
        for axis, (column, key, color, multiplier) in zip(panels, tracks, strict=True):
            axis.plot(time, data[column] * multiplier, color=color, linewidth=2.4)
            axis.set_ylabel(labels[key], fontproperties=font)
            axis.spines[["top", "right"]].set_visible(False)
            axis.set_axisbelow(True)
            axis.grid(axis="y", color="#dce5e9")
        rate = panels[2]
        if events:
            anchors = [event["anchor_seconds"] for event in events]
            for event in events:
                rate.axvspan(event["start_seconds"], event["end_seconds"], color="#e9b672", alpha=.23, linewidth=0)
            rate.scatter(anchors, np.interp(anchors, time, data[CONTROL_FIELDS[1]]), color="#742c0d", zorder=3,
                         s=26, label=labels["events"])
            rate.legend(loc="upper left", frameon=False, prop=font)
        panels[-1].set_xlabel(labels["time"], fontproperties=font)
        panels[-1].set_xlim(time[0], time[-1])
        output.parent.mkdir(parents=True, exist_ok=True)
        figure.savefig(output, dpi=160, format="png", facecolor="white")
    finally:
        plt.close(figure)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--curve", type=Path, required=True)
    parser.add_argument("--events", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    if args.output.resolve() in (args.curve.resolve(), args.events.resolve()):
        parser.error("The PNG must use a different path from the input files.")
    data = read_curve(args.curve, ("seconds", "target_arousal", *CONTROL_FIELDS))
    plan = json.loads(args.events.read_text(encoding="utf-8"))
    plot(data, plan["events"], args.output)


if __name__ == "__main__":
    main()
