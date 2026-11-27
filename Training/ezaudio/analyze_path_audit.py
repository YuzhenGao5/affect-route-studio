"""Audit matched Unity renders varying route direction, waypoint arousal, or waypoint valence."""
import argparse
import html
import json
from pathlib import Path

import numpy as np
from scipy.io import wavfile
from scipy.signal import welch
from scipy.stats import spearmanr

from compare import levels, listen_pair
from publish_grounded import relative_highband_db
from runtime import PROJECT, SCENES, sha256_file


EXAMPLES = PROJECT / "Builds/Example"
INTERVALS = {"early": (.5, 2.5), "middle": (4.5, 6.5), "late": (8.5, 10.5)}
BANDS = ((80, 250), (250, 1000), (1000, 4000), (4000, 8000))
VIA = {"via-high": (0, .75), "via-low": (0, -.75), "via-vneg": (-.35, 0), "via-vpos": (.35, 0)}
VIA.update({"via-a035-high": (0, .35), "via-a035-low": (0, -.35)})
START, END = (-.35, .72), (.42, -.65)


def native_point(p):
    return [p[k] for k in ("x", "y")]


def rms_db(y):
    return float(10*np.log10(max(np.mean(y*y), 1e-16)))


def band_share_db(y, sr):
    f, psd = welch(y, sr, nperseg=1024)
    power = np.array([psd[(f >= lo) & (f < hi)].sum() for lo, hi in BANDS])
    return 10*np.log10(np.maximum(power / power.sum(), 1e-12))


def clip(y, sr, interval):
    return y[round(interval[0]*sr):round(interval[1]*sr)]


def profile(score, audio, haptic, carriers):
    windows = score["windows"]
    intervals = {}
    for key, interval in INTERVALS.items():
        s = clip(audio, 16000, interval)
        h = clip(haptic, 2048, interval)
        intervals[key] = {"audioRmsDbfs": rms_db(s), "hapticRmsDbfs": rms_db(h),
                          "audioHighShareDb": relative_highband_db(s, 16000),
                          "bandSharesDb": np.round(band_share_db(s, 16000), 3).tolist()}
    trajectory = {}
    for w in windows:
        for point in w["windowVA"]:
            trajectory[point["t"]] = point["a"]
    knots = sorted(trajectory)
    starts = np.arange(.5, 10.5, .25)
    planned = np.interp(starts+.125, knots, [trajectory[t] for t in knots])
    measured = [rms_db(clip(audio, 16000, (t,t+.25))) for t in starts]
    chosen = [carriers[w["vibration"]] for w in windows]
    return {"intervals": intervals, "fullAudioRmsDbfs": rms_db(audio), "fullHapticRmsDbfs": rms_db(haptic),
            "descriptiveArousalAudioRmsSpearman": round(float(spearmanr(planned, measured).statistic),3),
            "hapticCarrierIDs": [w["vibration"] for w in windows],
            "hapticCarrierHz": [item["frequency"] for item in chosen],
            "renderWindowTargetVA": [native_point(w["target"]) for w in windows],
            "nearestAudioReferenceIds": [w["referenceId"] for w in windows],
            "nearestAudioReferenceRatedVA": [native_point(w["referenceVA"]) for w in windows],
            "audioModelDiagnosticVA": [native_point(w["audioVA"]) for w in windows],
            "hapticAnchorEstimatedVA": [native_point(w["tactileVA"]) for w in windows]}


def load_route(path, scene, condition, carriers):
    score = json.loads((path/"route.json").read_text(encoding="utf-8-sig"))
    start, end = (END, START) if condition == "up" else (START, END)
    if (score["modelVariant"] != "grounded" or score["seconds"] != 11 or score["seed"] != 271828
            or score["themeId"] != scene or not np.allclose(native_point(score["start"]), start)
            or not np.allclose(native_point(score["end"]), end) or score["useVia"] != (condition in VIA)):
        raise ValueError(f"Unexpected route parameters: {path}")
    if condition in VIA and not np.allclose(native_point(score["via"]), VIA[condition]):
        raise ValueError(f"Unexpected waypoint: {path}")
    tracks, hashes = [], {}
    for name, sr in (("soundscape",16000), ("haptic",2048)):
        file = path/(name+".wav")
        rate, pcm = wavfile.read(file)
        if rate != sr or pcm.shape != (rate*score["seconds"],) or pcm.dtype != np.int16 or not np.any(pcm):
            raise ValueError(f"Incorrect WAV: {file}")
        hashes[name] = sha256_file(file)
        tracks.append(pcm.astype(np.float64)/32768)
    windows = score["windows"]
    provenance = {"bank": score["recordingBankSha256"], "adapter": score["adapterSha256"],
                  "postprocess": score["audioPostprocess"], "routeSeed": score["seed"],
                  "windowSeeds": [w["soundSeed"] for w in windows],
                  "windowStarts": [w["startSeconds"] for w in windows],
                  "sceneSourcesPerWindow": [w["recordingSources"].split(",") for w in windows]}
    result = profile(score, *tracks, carriers)
    result["sha256"] = hashes
    return result, provenance, tracks[0]


def subtract(left, right):
    diffs = {}
    for phase in INTERVALS:
        a, b = left["intervals"][phase], right["intervals"][phase]
        bands = np.asarray(a["bandSharesDb"])-np.asarray(b["bandSharesDb"])
        diffs[phase] = {k: round(a[k]-b[k],3) for k in ("audioRmsDbfs","hapticRmsDbfs","audioHighShareDb")}
        diffs[phase]["bandShareDifferencesDb"] = bands.round(3).tolist()
        diffs[phase]["meanAbsoluteBandShareDifferenceDb"] = round(float(np.mean(abs(bands))),3)
    return diffs


def audio_pairs(base, stem, signals, ffmpeg):
    rate = 16000
    original = [levels(signal, ffmpeg, rate) for signal in signals]
    gain_db = min(0., -1.2-max(tp for _,tp in original))
    # A single gain preserves the digital-level difference between these two experimental conditions.
    voiced = [np.rint(s*10**(gain_db/20)*32768).astype("<i2") for s in signals]
    output = base/(stem+".wav")
    wavfile.write(output, rate, np.concatenate([voiced[0],np.zeros(round(.7*rate),"<i2"),voiced[1]]))
    actual = [levels(x.astype(float)/32768, ffmpeg, rate) for x in voiced]
    if max(tp for _,tp in actual) > -1:
        raise ValueError(f"Common listening gain exceeded true-peak ceiling in {output}")
    matched_file = base/(stem+"_matched.wav")
    _, matched = listen_pair(signals, rate, ffmpeg, matched_file)
    return {"sharedGainDb": round(gain_db,3), "commonGainLufsAndTruePeak": actual,
            "commonGainSHA256": sha256_file(output), "levelMatchedLUFS": matched,
            "levelMatchedSHA256": sha256_file(matched_file)}


def signed(value):
    return f"{value:+.2f}"


def write_page(out, scenes):
    cards = []
    for scene, data in scenes.items():
        delta = data["highMinusLow"]["middle"]
        matched = data["equalSpanArousal"]["middle"]
        valence = data["positiveMinusNegative"]["middle"]
        heading = {"coast":"海岸","forest":"林地","street":"街道","station":"车站"}[scene]
        cards.append(f"""<section><h2>{html.escape(heading)}</h2>
<p>先高唤醒途经点，后低唤醒途经点。两段均 11 秒，间隔 0.7 秒。</p>
<audio controls preload="none" src="{scene}/via-high_then_low.wav"></audio>
<p><a href="{scene}/via-high_then_low_matched.wav">听全段响度匹配版</a></p>
<p>中段的高减低差值为声音 RMS {signed(delta['audioRmsDbfs'])} dB，震动波形 RMS {signed(delta['hapticRmsDbfs'])} dB。四个相对频带的平均绝对差为 {delta['meanAbsoluteBandShareDifferenceDb']:.2f} dB。</p>
<p>把唤醒度跨度收窄到与效价相同的 0.70，中段声音 RMS 相差 {signed(matched['audioRmsDbfs'])} dB，震动波形 RMS 相差 {signed(matched['hapticRmsDbfs'])} dB。</p>
<p><a href="{scene}/via-a035-high_then_low.wav">听等跨度唤醒度对照</a> · <a href="{scene}/via-a035-high_then_low_matched.wav">听全段响度匹配版</a></p>
<p>仅改途经点效价时，中段的正减负差值为声音 RMS {signed(valence['audioRmsDbfs'])} dB。四个相对频带的平均绝对差为 {valence['meanAbsoluteBandShareDifferenceDb']:.2f} dB。</p>
<p><a href="{scene}/via-vpos_then_vneg_matched.wav">听正效价 → 负效价的响度匹配对照</a></p></section>""")
    page = """<!doctype html><html lang="zh-CN"><meta charset="UTF-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>同起终点的音触路线对照</title><style>
body{font-family:system-ui,"Microsoft YaHei",sans-serif;background:#fafaf6;color:#233630;max-width:68rem;margin:3rem auto;padding:0 1.2rem;line-height:1.65}h1{line-height:1.25}main{display:grid;grid-template-columns:repeat(auto-fit,minmax(min(26rem,100%),1fr));gap:1rem}section{padding:1rem 1.3rem;border:1px solid #abbcb2;border-radius:.5rem}h2{margin-top:0}audio{width:100%}a{color:#076054}</style>
<h1>同起终点的音触路线对照</h1>
<p>所有路线从（−0.35，+0.72）到（+0.42，−0.65）。5.5 秒处的途经点可以单独改变唤醒度（+0.75 或 −0.75）或效价（+0.35 或 −0.35），另一维途经点坐标均为 0。同一场景使用相同实录、时序与种子 271828。</p>
<p>播放器中的一对刺激使用同一固定增益，第二段从 11.7 秒开始。另附两个轨道分别匹配整体响度的版本。中段测量取 4.5–6.5 秒，震动指标取自导出的数字波形。听者自评和实物马达感受均待检验。</p>
<p>本页主对照的唤醒度跨度为 1.50，效价跨度为 0.70。两维使用相同跨度的补充对照单独报告。</p>
<p><a href="coast-waypoints.png">海岸路线与实际输出曲线</a> · <a href="matched-span.json">等跨度对照</a> · <a href="path-audit.json">完整逐段数据</a> · <a href="../Grounded/index.html">正反路线与固定唤醒度对照</a></p><main>""" + "".join(cards) + "</main></html>"
    (out/"index.html").write_text(page,encoding="utf-8")


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--out", type=Path, default=EXAMPLES/"PathAudit")
    p.add_argument("--grounded", type=Path, default=EXAMPLES/"Grounded")
    p.add_argument("--ffmpeg", type=Path, required=True)
    args = p.parse_args()
    lib = json.loads((PROJECT/"Assets/Resources/AffectToolkit/haptic_model.json").read_bytes())
    carriers = {item["id"]:item for item in lib["candidates"]}
    scenes = {}
    for scene in SCENES:
        metrics, audio = {}, {}
        controls = None
        for which in ("down", "up", *VIA):
            folder = args.out/scene/which if which in VIA else args.grounded/"routes"/scene/which/"grounded"
            stats, current, clip_audio = load_route(folder, scene, which, carriers)
            if controls is not None and controls != current:
                raise ValueError(f"Scene sources, sampling or model changed in {scene}/{which}")
            controls = current
            metrics[which], audio[which] = stats, clip_audio
        row = {"controlled": controls, "conditions": metrics, "highMinusLow": subtract(metrics["via-high"],metrics["via-low"]),
               "positiveMinusNegative": subtract(metrics["via-vpos"],metrics["via-vneg"])}
        row["equalSpanArousal"] = subtract(metrics["via-a035-high"],metrics["via-a035-low"])
        row["listeningPairs"] = {}
        for stem, left, right in (("via-high_then_low","via-high","via-low"),("via-vpos_then_vneg","via-vpos","via-vneg"),
                                  ("via-a035-high_then_low","via-a035-high","via-a035-low")):
            row["listeningPairs"][stem] = audio_pairs(args.out/scene,stem,[audio[left],audio[right]],args.ffmpeg)
        scenes[scene] = row
        print(scene, "arousal", row["highMinusLow"]["middle"], "valence", row["positiveMinusNegative"]["middle"], flush=True)
    result = {"seed":271828,"seconds":11,"start":START,"end":END,"viaConditions":VIA,"intervalsSeconds":INTERVALS,
              "directionFiles":str(args.grounded/"routes"), "hapticRate":2048,"audioRate":16000,
              "bandShares":"Welch Hann 1024-sample segments. Four powers in 80–250, 250–1000, 1000–4000, 4000–8000 Hz normalized by their sum, expressed as 10log10. Spectral distance is the unweighted mean absolute difference of four dB shares.",
              "audioHighShareDb":"4–7.6 kHz divided by 30 Hz–7.6 kHz power (Welch), dB.",
              "rms":"20log10 of the digital RMS of PCM divided by full scale. Haptic RMS is a drive waveform measure.",
              "spearman":"Descriptive within-render correlation of 40 quarter-second audio RMS observations and target arousal, excluding 0.5s onset and offset. Adjacent frames are dependent. No hypothesis test.",
              "scope":"Four fixed field scenes and one route seed. Machine and acoustic measurements only. The main arousal contrast spans 1.50 VA units; the main valence contrast spans 0.70. See matched-span.json for separate equal-span comparisons.",
              "pairPlayback":"11.0s first render, 0.7s silence, then 11.0s second render. Common-gain version preserves their original level ratio; an alternate version matches integrated loudness to within 0.15 LU.",
              "scenes":scenes, "fixedArousalControl":json.loads((args.grounded/"coast/fixed-arousal-valence.json").read_bytes())}
    (args.out/"path-audit.json").write_text(json.dumps(result,indent=2,ensure_ascii=False,allow_nan=False),encoding="utf-8")
    matched = {"description": "Matched 0.70 waypoint span. Each pair varies one coordinate of the middle waypoint with a common start, end and timing. Signed differences are higher minus lower coordinate.",
               "seed": result["seed"], "intervalsSeconds": INTERVALS, "units": result["rms"],
               "conditions": {"arousal": ["via-a035-high", "via-a035-low"], "valence": ["via-vpos", "via-vneg"]},
               "scenes": {scene: {"arousal": row["equalSpanArousal"], "valence": row["positiveMinusNegative"]}
                          for scene, row in scenes.items()}}
    (args.out/"matched-span.json").write_text(json.dumps(matched,indent=2,allow_nan=False),encoding="utf-8")
    write_page(args.out,scenes)


if __name__=="__main__":
    main()
