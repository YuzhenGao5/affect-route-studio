"""Publish identical-input raw renders and loudness-matched A/B pairs for listening."""
import argparse
import json
from pathlib import Path
import re
import shutil
import subprocess

import numpy as np
from scipy.io import wavfile

from runtime import DEFAULT_ROOT, NATIVE_RATE, PROJECT, remove_subsonic, sha256_file


def levels(samples, program, rate=NATIVE_RATE):
    proc = subprocess.run([str(program), "-hide_banner", "-nostats", "-f", "f32le", "-ar", str(rate),
                           "-ac", "1", "-i", "pipe:0", "-af", "loudnorm=print_format=json", "-f", "null", "-"],
                          input=samples.astype("<f4").tobytes(), stdout=subprocess.DEVNULL,
                          stderr=subprocess.PIPE, check=True)
    data = re.search(r'\{\s*"input_i".*?\}', proc.stderr.decode(errors="replace"), re.S)
    if not data:
        raise RuntimeError("Could not read the FFmpeg loudness measurement.")
    report = json.loads(data.group())
    loudness = float(report["input_i"])
    if not np.isfinite(loudness):
        raise ValueError("Generated clip has no measurable integrated loudness.")
    return loudness, float(report["input_tp"])


def listen_pair(audio, rate, ffmpeg, output):
    signals = [s.copy() for s in audio]
    taper = np.sin(np.linspace(0, np.pi/2, rate//50))**2
    for signal in signals:
        signal[:len(taper)] *= taper
        signal[-len(taper):] *= taper[::-1]
    readings = [levels(s, ffmpeg, rate) for s in signals]
    original = [level for level, _ in readings]
    target = min(-22.0, *(level - 1.1 - peak for level, peak in readings))
    wire, measured = [], []
    for signal, level in zip(signals, original):
        gain_db = target - level
        for _ in range(4):
            pcm = np.rint(np.clip(signal * 10**(gain_db/20), -1, 32767/32768)*32768).astype("<i2")
            actual, peak = levels(pcm.astype(float)/32768, ffmpeg, rate)
            if abs(actual-target) < .06:
                break
            gain_db += target - actual
        if peak > -1:
            raise RuntimeError(f"A/B playback peak exceeds -1 dBTP for {output}")
        wire.append(pcm)
        measured.append(actual)
    if abs(measured[0]-measured[1]) > .15:
        raise RuntimeError(f"A/B loudness mismatch in {output}: {measured}")
    wavfile.write(output, rate, np.concatenate([wire[0], np.zeros(round(.7*rate), "<i2"), wire[1]]))
    return original, measured


def envelope_fit(samples, reference):
    frames = samples.reshape(25, -1)
    rms = np.maximum(np.sqrt(np.mean(frames**2, axis=1)), 1e-7)
    # Relative dB levels describe the shape independently of playback gain.
    target = 20*np.log10(np.maximum(reference, 1e-7))
    actual = 20*np.log10(rms)
    diff = (actual - actual.mean()) - (target - target.mean())
    return {"r": round(float(np.corrcoef(actual, target)[0, 1]), 4),
            "RMSE_dB": round(float(np.sqrt(np.mean(diff**2))), 3),
            "fullScaleFraction": round(float(np.mean(np.abs(samples) >= 32767/32768)), 6)}


def publish(root, out, ffmpeg):
    base_root, tuned_root = root/"renders/base", root/"renders/tuned"
    base = json.loads((base_root/"manifest.json").read_bytes())
    tuned = json.loads((tuned_root/"manifest.json").read_bytes())
    if (base["seed"], base["steps"], base["rate"], base["seconds"]) != (
            tuned["seed"], tuned["steps"], tuned["rate"], tuned["seconds"]):
        raise ValueError("Comparison sets do not use identical generation settings.")
    versions = {(x["scene"], x["referenceId"]): x for x in tuned["renders"]}
    if len(base["renders"]) != 8 or len(versions) != 8 or not tuned["adapterSHA256"]:
        raise ValueError("Expected eight renders per version and the trained checkpoint hash.")
    out.mkdir(parents=True, exist_ok=True)
    results = []
    for dry in base["renders"]:
        trained = versions[(dry["scene"], dry["referenceId"])]
        for field in ("scene", "referenceId", "referenceVA", "requestedVA", "envelope", "prompt"):
            if dry[field] != trained[field]:
                raise ValueError(f"Inconsistent A/B control {field}")
        dest = out/dry["scene"]/dry["referenceId"]
        dest.mkdir(parents=True, exist_ok=True)
        audio, metrics = [], []
        if dry["sha256"] == trained["sha256"]:
            raise RuntimeError("Adapter did not change the waveform.")
        for folder, row, name in ((base_root, dry, "before"), (tuned_root, trained, "after")):
            path = folder/row["file"]
            if sha256_file(path) != row["sha256"]:
                raise ValueError(f"Export checksum mismatch for {path}")
            rate, pcm = wavfile.read(path)
            if rate != NATIVE_RATE or pcm.dtype != np.int16 or pcm.shape != (5*rate,):
                raise ValueError(f"Unexpected WAV format from {path}")
            samples = pcm.astype(float)/32768
            audible = remove_subsonic(samples)
            metric = envelope_fit(audible, np.array(row["envelope"]))
            metric["rawMean"] = round(float(samples.mean()), 6)
            metric["rawFullScaleFraction"] = round(float(np.mean(np.abs(samples) >= 32767/32768)), 6)
            metrics.append(metric)
            shutil.copyfile(path, dest/(name+".wav"))
            audio.append(audible)
        lufs, listening_levels = listen_pair(audio, rate, ffmpeg, dest/"AB.wav")
        results.append({"scene": dry["scene"], "referenceId": dry["referenceId"], "referenceVA":dry["referenceVA"],
                        "requestedVA":dry["requestedVA"], "seed":base["seed"], "steps":base["steps"],
                        "prompt":dry["prompt"], "envelope":dry["envelope"],
                        "sha256Before":dry["sha256"], "sha256After":trained["sha256"],
                        "rawLUFS":lufs, "listeningLUFS":listening_levels,
                        "pretrained":metrics[0], "eigenscape":metrics[1]})
    (out/"comparison.json").write_text(json.dumps({"adapterSHA256":tuned["adapterSHA256"], "sampleRate":NATIVE_RATE,
                             "secondsPerVersion":5, "secondVersionAt":5.7, "pairs":results}, indent=2), encoding="utf-8")
    print(json.dumps([{k:row[k] for k in ("scene","referenceId","pretrained","eigenscape")} for row in results], indent=2))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", type=Path, default=DEFAULT_ROOT)
    parser.add_argument("--out", type=Path, default=PROJECT/"Builds/Example/EzAudio")
    parser.add_argument("--ffmpeg", required=True, type=Path)
    args = parser.parse_args()
    publish(args.root, args.out, args.ffmpeg)
