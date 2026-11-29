"""Plot the VA path, the learned local shapes, and the stitched envelope."""

import argparse
import os
from pathlib import Path

import matplotlib
import numpy as np

matplotlib.use("Agg")
from matplotlib import font_manager, pyplot as plt


def plot_route(folder, output):
    final = np.genfromtxt(folder / "target-envelope.csv", delimiter=",", names=True)
    local = np.genfromtxt(folder / "local-envelopes.csv", delimiter=",", names=True)
    times = final["seconds"]
    if not np.array_equal(times, local["seconds"]):
        raise ValueError("The local and stitched envelopes must use the same time samples.")
    shapes = np.array([local[name] for name in local.dtype.names if name.startswith("rms_")])
    outside = local["inside_training_hull"] < .5

    font_path = Path(os.environ.get("WINDIR", "C:/Windows")) / "Fonts/msyh.ttc"
    font = font_manager.FontProperties(fname=str(font_path)) if font_path.is_file() else None
    labels = (
        ("效价与唤醒度路线的目标包络", "情绪坐标", "效价 V", "唤醒度 A", "超出训练范围",
         "局部包络位置 (%)", "相对幅度", "拼接后", "平滑后", "时间 (秒)") if font is not None else
        ("Learning a target envelope from a valence–arousal route", "VA coordinate", "Valence V", "Arousal A",
         "Outside training support", "Position in local frame (%)", "Relative amplitude", "Overlap-added",
         "Smoothed", "Time (s)")
    )
    title, va, valence, arousal, projection, local_frame, amplitude, raw, smooth, time_label = labels
    figure, (trajectory, frames, envelope) = plt.subplots(
        3, 1, sharex=True, figsize=(10, 7.3), height_ratios=(1., 1.1, 1.2), layout="constrained",
    )
    try:
        figure.suptitle(title, fontproperties=font, fontsize=17)
        trajectory.plot(times, final["valence"], color="#3f649d", linewidth=2, label=valence)
        trajectory.plot(times, final["arousal"], color="#a2551e", linewidth=2, label=arousal)
        trajectory.fill_between(times, -1.05, 1.05, where=outside, color="#eec988", alpha=.3, label=projection)
        trajectory.set_ylim(-1.05, 1.05)
        trajectory.set_ylabel(va, fontproperties=font)
        trajectory.legend(loc="upper center", ncol=3, frameon=False, prop=font)

        heatmap = frames.imshow(shapes, origin="lower", aspect="auto", interpolation="nearest",
                               extent=(times[0], times[-1], 0, 100), vmin=0, vmax=1, cmap="viridis")
        frames.set_ylabel(local_frame, fontproperties=font)
        scale = figure.colorbar(heatmap, ax=[trajectory, frames, envelope], shrink=.55, pad=.015)
        scale.set_label(amplitude, fontproperties=font)

        envelope.plot(times, final["combined_rms"], color="#8ca5ab", linewidth=1.1, label=raw)
        envelope.plot(times, final["smoothed_rms"], color="#176a60", linewidth=2.1, label=smooth)
        envelope.set_ylabel(amplitude, fontproperties=font)
        envelope.set_xlabel(time_label, fontproperties=font)
        envelope.legend(loc="upper right", ncol=2, frameon=False, prop=font)
        for axis in (trajectory, frames, envelope):
            axis.spines[["top", "right"]].set_visible(False)
        for axis in (trajectory, envelope):
            axis.set_axisbelow(True)
            axis.grid(axis="y", color="#dce5e8")
        output.parent.mkdir(parents=True, exist_ok=True)
        figure.savefig(output, dpi=160, format="png", facecolor="white")
    finally:
        plt.close(figure)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--input", type=Path, required=True, help="Directory exported by learn_envelope.py")
    parser.add_argument("--output", type=Path, required=True, help="Destination PNG")
    args = parser.parse_args()
    if args.output.resolve() in {(args.input / name).resolve()
                                 for name in ("target-envelope.csv", "local-envelopes.csv", "validation.json")}:
        parser.error("The PNG must use a different path from the input files.")
    plot_route(args.input, args.output)


if __name__ == "__main__":
    main()
