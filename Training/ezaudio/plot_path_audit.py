"""Compare the requested arousal paths to the registered level of their real coastal exports."""
import json
from pathlib import Path

import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt
import numpy as np
from scipy.io import wavfile

from route_spectra import va_at
from runtime import PROJECT, reference_bank


def plot(routes, filename):
    root = PROJECT / "Builds/Example/PathAudit"
    plt.rcParams.update({"font.family":"sans-serif","font.sans-serif":["Microsoft YaHei","Noto Sans CJK SC","DejaVu Sans"],
                         "axes.unicode_minus":False,"font.size":11, "axes.spines.top":False, "axes.spines.right":False})
    fig, (plan, sound) = plt.subplots(1,2,figsize=(10.6,3.8))
    ratings = [r["arousal"] for r in reference_bank()]
    band = plan.axhspan(min(ratings),max(ratings),color="#e4e8e9",zorder=0)
    middle = sound.axvspan(4.5,6.5,color="#eee8dd",zorder=0)
    lines = []
    for name, label, color in zip(routes, ("中途高唤醒","中途低唤醒"), ("#b45729","#136d86"), strict=True):
        folder = root/"coast"/name
        score = json.loads((folder/"route.json").read_bytes())
        points = [dict(t=t,v=score[key]["x"],a=score[key]["y"]) for t,key in
                  ((0,"start"),(score["seconds"]/2,"via"),(score["seconds"],"end"))]
        times = np.linspace(0,score["seconds"],251)
        line, = plan.plot(times, va_at(points,times)[:,1], color=color, lw=2.6, label=label)
        lines.append(line)
        plan.scatter([p["t"] for p in points],[p["a"] for p in points],color=color,s=17)
        rate, pcm = wavfile.read(folder/"soundscape.wav")
        duration = len(pcm)/rate
        # Disjoint 250 ms windows, common full-scale reference, no per-track normalization.
        n = round(rate*.25)
        samples = pcm.astype(np.float64)/32768
        frames = samples[:len(samples)//n*n].reshape(-1,n)
        rms = np.sqrt((frames**2).mean(axis=1))
        sound.plot((np.arange(len(rms))+.5)*n/rate,20*np.log10(np.maximum(rms,1e-9)),
                   color=color,lw=2.2)
        assert duration==score["seconds"]
    plan.set(title="设定的唤醒度路线",ylabel="目标唤醒度",ylim=(-1,1))
    sound.set(title="海岸成品的实际声级",ylabel="数字 RMS（dBFS）")
    for ax in (plan,sound):
        ax.set(xlim=(-.2,11.2),xticks=[0,2.75,5.5,8.25,11],xlabel="时间（秒）")
        ax.grid(axis="y",alpha=.18)
    fig.legend([*lines,band,middle],["中途高唤醒","中途低唤醒","原声听者评分的唤醒度范围","比较区间（4.5–6.5 秒）"],
               loc="lower center",ncol=4,frameon=False,fontsize=9)
    fig.subplots_adjust(left=.09,right=.985,wspace=.25,top=.88,bottom=.27)
    fig.savefig(root/filename,dpi=170,bbox_inches="tight",pad_inches=.16,facecolor="white")
    plt.close(fig)


if __name__=="__main__":
    plot(("via-high","via-low"), "coast-waypoints.png")
    plot(("via-a035-high","via-a035-low"), "coast-equal-span.png")
