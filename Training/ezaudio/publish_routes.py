"""Verify matched Unity exports, prepare level-matched route comparisons and offline listening page."""
import argparse
import json
from pathlib import Path

import numpy as np
from scipy.io import wavfile

from compare import listen_pair
from runtime import HERE, PROJECT, SCENES, sha256_file


def read_route(path, variant, scene, adapter_hash):
    score = json.loads((path/"route.json").read_text(encoding="utf-8-sig"))
    if (score["modelVariant"] != variant or score["themeId"] != scene or
            score["audioPostprocess"] != "bypass" or score["seconds"] != 11 or
            score["seed"] != 271828 or len(score["windows"]) != 3):
        raise ValueError(f"Unexpected route metadata in {path}")
    if (score.get("adapterSha256") or "") != (adapter_hash if variant == "eigenscape" else ""):
        raise ValueError(f"Checkpoint mismatch in {path}")
    tracks = {}
    for track, rate_key in (("soundscape","audioRate"), ("haptic","vibrationRate")):
        file = path/(track+".wav")
        rate, pcm = wavfile.read(file)
        if rate != score[rate_key] or pcm.dtype != np.int16 or pcm.shape != (11*rate,) or not np.any(pcm):
            raise ValueError(f"Invalid route export {file}")
        tracks[track] = sha256_file(file)
        if track == "soundscape":
            waveform = pcm.astype(float)/32768
    return score, tracks, waveform


def window_controls(score):
    fields = ("startSeconds", "targetTimeSeconds", "target", "referenceId", "referenceVA", "soundSeed")
    return [{k:w[k] for k in fields} for w in score["windows"]]


def publish(out, ffmpeg):
    clips = json.loads((out/"comparison.json").read_bytes())
    routes = []
    for scene in SCENES:
        endpoints = []
        for direction in ("down", "up"):
            dest = out/"routes"/scene/direction
            versions = [read_route(dest/v, v, scene, clips["adapterSHA256"]) for v in ("pretrained", "eigenscape")]
            before, after = (v[0] for v in versions)
            if any(before[k] != after[k] for k in ("start", "end", "via", "useVia", "trackRendering")):
                raise ValueError(f"Route controls changed between versions for {dest}")
            controls = window_controls(before)
            if controls != window_controls(after) or versions[0][1]["soundscape"] == versions[1][1]["soundscape"]:
                raise ValueError(f"Unmatched route comparison for {dest}")
            levels_in, levels_out = listen_pair([v[2] for v in versions], before["audioRate"], ffmpeg, dest/"AB.wav")
            endpoints.append((before["start"], before["end"]))
            routes.append(dict(scene=scene, direction=direction, start=before["start"], end=before["end"],
                               windows=controls, seconds=before["seconds"], seed=before["seed"], rawLUFS=levels_in,
                               listeningLUFS=levels_out, sha256=[v[1] for v in versions]))
        if endpoints[0] != endpoints[1][::-1]:
            raise ValueError(f"Expected the second route in {scene} to reverse the first")
    (out/"routes/comparison.json").write_text(json.dumps({"adapterSHA256":clips["adapterSHA256"],
                    "secondVersionAt":11.7, "pairs":routes}, ensure_ascii=False, indent=2), encoding="utf-8")
    (out/"index.html").write_bytes((HERE/"listening.html").read_bytes())
    print(f"Verified and published {len(routes)} route pairs and {len(clips['pairs'])} single-window pairs.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out", type=Path, default=PROJECT/"Builds/Example/EzAudio")
    parser.add_argument("--ffmpeg", required=True, type=Path)
    args = parser.parse_args()
    publish(args.out, args.ffmpeg)
