"""Publish listening comparisons and acoustic diagnostics from genuine Unity route exports."""
import argparse
import json
from pathlib import Path

import numpy as np
from scipy.io import wavfile
from scipy.signal import welch

from compare import listen_pair
from publish_routes import window_controls
from runtime import HERE, PROJECT, SCENES, sha256_file


def read_export(path, variant, scene):
    score = json.loads((path / "route.json").read_text(encoding="utf-8-sig"))
    if score["modelVariant"] != variant or score["themeId"] != scene:
        raise ValueError(f"Unexpected renderer or scene: {path}")
    if score["seconds"] != 11 or score["seed"] != 271828 or score.get("useVia"):
        raise ValueError(f"Expected 11-second straight route with seed 271828: {path}")
    if score["audioRate"] != 16000 or score["vibrationRate"] != 2048:
        raise ValueError(f"Unexpected route export format: {path}")
    tracks = {}
    for track, rate in (("soundscape", 16000), ("haptic", 2048)):
        file = path / (track + ".wav")
        sr, pcm = wavfile.read(file)
        if sr != rate or pcm.shape != (sr * score["seconds"],) or pcm.dtype != np.int16 or not np.any(pcm):
            raise ValueError(f"Incomplete PCM16 track: {file}")
        tracks[track] = sha256_file(file)
        if track == "soundscape":
            sound = pcm.astype(np.float64) / 32768
    return score, tracks, sound


def relative_highband_db(samples, rate):
    f, psd = welch(samples, rate, nperseg=1024)
    total = psd[(f >= 30) & (f < 7600)].sum()
    high = psd[(f >= 4000) & (f < 7600)].sum()
    return float(10 * np.log10(max(high, 1e-20) / max(total, 1e-20)))


def profile(samples, rate):
    start = samples[rate//2:5*rate//2]
    end = samples[17*rate//2:21*rate//2]
    def rms_db(x):
        return 10 * np.log10(max(float(np.mean(x**2)), 1e-20))
    return {
        "endMinusStartRmsDb": round(rms_db(end) - rms_db(start), 3),
        "bodyRelativeHighbandDb": round(relative_highband_db(samples[3*rate//4:41*rate//4], rate), 3),
        "endMinusStartRelativeHighbandDb": round(relative_highband_db(end, rate) -
                                                relative_highband_db(start, rate), 3),
    }


def write_pair(left, right, file, ffmpeg):
    file.parent.mkdir(parents=True, exist_ok=True)
    temp = file.with_suffix(".tmp.wav")
    raw, matched = listen_pair([left, right], 16000, ffmpeg, temp)
    rate, pcm = wavfile.read(temp)
    if rate != 16000 or len(pcm) != round(rate * 22.7) or np.any(pcm[11*rate:round(11.7*rate)]):
        raise ValueError(f"Invalid listening pair: {temp}")
    temp.replace(file)
    return {"rawLUFS": raw, "listeningLUFS": matched, "sha256": sha256_file(file)}


def publish(out, old_root, ffmpeg):
    result = {
        "audioRate": 16000, "routeSeconds": 11, "pairSecondRouteAtSeconds": 11.7,
        "protocol": {"endpointIntervalsSeconds": [[.5, 2.5], [8.5, 10.5]],
                     "bodyIntervalSeconds": [.75, 10.25], "midpointIntervalSeconds": [5, 6],
                     "highband": "4–7.6 kHz Welch power relative to 30 Hz–7.6 kHz, dB, 1024-sample Hann windows",
                     "pairLevel": "Constant gain per full track, matched integrated LUFS; true peak <= -1 dBTP."},
        "scenes": {},
    }
    for scene in SCENES:
        sounds, scores, routes = {}, {}, {}
        for mode, variant, root in (("old", "eigenscape", old_root), ("new", "grounded", out/"routes")):
            for direction in ("down", "up"):
                key = mode + "_" + direction
                score, hashes, sound = read_export(root/scene/direction/variant, variant, scene)
                scores[key] = score
                sounds[key] = sound
                windows = score["windows"]
                routes[key] = {**profile(sound, score["audioRate"]), "sha256": hashes,
                               "references": [win["referenceId"] for win in windows]}
                if variant == "grounded":
                    for field in ("recordingSources", "groundedReferences"):
                        items = [item.strip() for win in windows for item in win[field].split(",") if item.strip()]
                        if not items:
                            raise ValueError(f"Missing {field} for {scene}/{direction}/{variant}")
                        routes[key][field] = list(dict.fromkeys(items))
            if (scores[mode+"_down"]["start"], scores[mode+"_down"]["end"]) != (
                    scores[mode+"_up"]["end"], scores[mode+"_up"]["start"]):
                raise ValueError(f"Unmatched route endpoints: {scene}, {variant}")
        for direction in ("down", "up"):
            old = scores["old_"+direction]
            new = scores["new_"+direction]
            if any(old[k] != new[k] for k in ("start", "end", "seed", "seconds", "useVia", "adapterSha256")):
                raise ValueError(f"Old and new route conditions differ: {scene}, {direction}")
            if [k["target"] for k in window_controls(old)] != [k["target"] for k in window_controls(new)]:
                raise ValueError(f"Old and new VA paths differ: {scene}, {direction}")
        shape = {}
        for mode in ("old", "new"):
            match = sounds[mode+"_down"][80000:96000] == sounds[mode+"_up"][80000:96000]
            shape[mode] = {"midpointEqualPcmSamples": int(np.count_nonzero(match)), "midpointSamples": len(match)}
        comparisons = {}
        for name, left, right in (("old-down_vs_new-down", "old_down", "new_down"),
                                  ("new-down_vs_new-up", "new_down", "new_up")):
            file = out / scene / (name + ".wav")
            comparisons[name] = write_pair(sounds[left], sounds[right], file, ffmpeg)
        bank = scores["new_down"]["recordingBankSha256"]
        if (len(bank) != 64 or bank != scores["new_up"]["recordingBankSha256"] or
                set(routes["new_down"]["recordingSources"]) != set(routes["new_up"]["recordingSources"])):
            raise ValueError(f"Recording bank or scene sources changed between directions: {scene}")
        result["scenes"][scene] = {
            "routes": routes, "comparisons": comparisons, "directionAgreement": shape,
            "downStart": scores["new_down"]["start"], "downEnd": scores["new_down"]["end"],
            "seed": scores["new_down"]["seed"], "recordingBankSha256": bank,
            "adapterSha256": scores["new_down"]["adapterSha256"],
        }
    body = json.dumps(result, indent=2, ensure_ascii=False, allow_nan=False)
    (out/"metrics.json").write_text(body, encoding="utf-8")
    page = (HERE/"grounded-listening.html").read_text(encoding="utf-8")
    (out/"index.html").write_text(page.replace("__METRICS_JSON__", body.replace("<", "\\u003c")), encoding="utf-8")
    return result


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out", type=Path, default=PROJECT/"Builds/Example/Grounded")
    parser.add_argument("--old-root", type=Path, default=PROJECT/"Builds/Example/EzAudio/routes")
    parser.add_argument("--ffmpeg", required=True, type=Path)
    args = parser.parse_args()
    result = publish(args.out, args.old_root, args.ffmpeg)
    for name, scene in result["scenes"].items():
        print(name, {key: row["endMinusStartRmsDb"] for key, row in scene["routes"].items()})
