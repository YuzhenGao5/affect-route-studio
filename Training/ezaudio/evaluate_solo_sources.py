"""Evaluate rendered solo routes with an independent, CPU-only AudioSet tagger."""
import argparse
import csv
import hashlib
import json
import math
from pathlib import Path
import time

import numpy as np
from scipy.io import wavfile
from scipy.signal import resample_poly
import torch
from transformers import ASTFeatureExtractor, ASTForAudioClassification

from runtime import DEFAULT_ROOT, HERE, PROJECT, sha256_file


REVISION = "f826b80d28226b62986cc218e5cec390b1096902"
MODEL = "MIT/ast-finetuned-audioset-10-10-0.4593"
WEIGHTS_SHA256 = "ae0c1e2ad4e1381d851fa9bf298ba13ebc9c5a914cdee2dbe427a6583869924d"
RATE = 16000
# First label is the closest AudioSet label to the ESC-50 target. The remainder
# are related source labels; generic water/vehicle/sound tags do not identify either source.
FAMILY = {
    "sea_waves": ["Waves, surf", "Ocean"],
    "pouring_water": ["Pour", "Trickle, dribble", "Stream", "Fill (with liquid)", "Water tap, faucet", "Gurgling"],
    "chirping_birds": ["Bird vocalization, bird call, bird song", "Chirp, tweet", "Bird"],
    "crickets": ["Cricket", "Insect"],
    "engine": ["Engine", "Light engine (high frequency)", "Medium engine (mid frequency)",
               "Heavy engine (low frequency)", "Engine knocking", "Engine starting", "Idling", "Accelerating, revving, vroom"],
    "footsteps": ["Walk, footsteps"],
    "train": ["Train", "Rail transport", "Railroad car, train wagon", "Train wheels squealing", "Subway, metro, underground"],
    "clock_alarm": ["Alarm clock", "Alarm", "Buzzer", "Beep, bleep"],
}


def read_audio(path):
    rate, pcm = wavfile.read(path)
    if pcm.ndim != 1 or pcm.dtype != np.int16 or len(pcm) < 5 * rate:
        raise ValueError(f"Expected at least five seconds of mono PCM16 at {path}")
    audio = pcm.astype(np.float32) / 32768
    if rate != RATE:
        gcd = math.gcd(rate, RATE)
        audio = resample_poly(audio, RATE // gcd, rate // gcd)
    return audio


class SourceEvaluator:
    def __init__(self, directory):
        self.processor = ASTFeatureExtractor.from_pretrained(directory, local_files_only=True)
        self.classifier = ASTForAudioClassification.from_pretrained(directory, local_files_only=True,
                                                                  use_safetensors=True).cpu().eval()
        self.labels = self.classifier.config.id2label
        name_to_id = {name: index for index, name in self.labels.items()}
        self.family_ids = {source: [name_to_id[label] for label in labels] for source, labels in FAMILY.items()}
        if len(self.labels) != 527:
            raise ValueError("Expected the 527-label AudioSet checkpoint")

    @torch.inference_mode()
    def evaluate(self, audio, expected, scene_sources):
        span = 5 * RATE
        starts = list(range(0, len(audio) - span + 1, span))
        if starts[-1] != len(audio) - span:
            starts.append(len(audio) - span)
        windows = [audio[i:i+span] for i in starts]
        predictions = []
        for i in range(0, len(windows), 4):
            batch = self.processor(windows[i:i+4], sampling_rate=RATE, return_tensors="pt")
            predictions.extend(self.classifier(**batch).logits.sigmoid().cpu().numpy())
        scores = np.mean(predictions, axis=0)
        ordering = np.argsort(-scores)
        ranks = np.argsort(ordering) + 1
        family_scores = {source: float(max(scores[ids])) for source, ids in self.family_ids.items()}
        first_scores = {source: float(max(predictions[0][ids])) for source, ids in self.family_ids.items()}
        expected_ids = self.family_ids[expected]
        best = max(expected_ids, key=lambda i: scores[i])
        return {
            "expected": expected, "windowStartsSeconds": [i / RATE for i in starts],
            "exactRank": int(ranks[expected_ids[0]]), "bestFamilyLabel": self.labels[best],
            "familyRank": int(ranks[best]), "familyScore": round(float(scores[best]), 5),
            "predictedAmongEight": max(family_scores, key=family_scores.get),
            "predictedWithinTheme": max(scene_sources, key=family_scores.get),
            "first5sAmongEight": max(first_scores, key=first_scores.get),
            "first5sWithinTheme": max(scene_sources, key=first_scores.get),
            "allFamilyScores": {k: round(v, 5) for k, v in family_scores.items()},
            "top5": [[self.labels[i], round(float(scores[i]), 5)] for i in ordering[:5]],
        }


def control_files(root, scenes):
    known = root.parent / "coast"
    data = root / "solo-data"
    with (known/"meta/esc50.csv").open(encoding="utf-8-sig", newline="") as stream:
        held_out = [row for row in csv.DictReader(stream) if row["fold"] == "5"]
    for scene, sources in scenes.items():
        for source in sources:
            candidates = sorted((row for row in held_out if row["category"] == source), key=lambda r: r["filename"])
            selected_ids = set()
            for row in candidates:
                paths = [base/"audio"/row["filename"] for base in (data, known)]
                path = next((p for p in paths if p.is_file()), None)
                if path is None or row["src_file"] in selected_ids:
                    continue
                selected_ids.add(row["src_file"])
                yield scene, source, path
                if len(selected_ids) == 2:
                    break
            if len(selected_ids) != 2:
                raise ValueError(f"Missing two distinct ESC-50 fold 5 recordings of {source}")


def summary(rows):
    return {"n": len(rows), "exactTop5": sum(r["exactRank"] <= 5 for r in rows),
            "familyTop5": sum(r["familyRank"] <= 5 for r in rows),
            "amongEightCorrect": sum(r["predictedAmongEight"] == r["expected"] for r in rows),
            "withinThemeCorrect": sum(r["predictedWithinTheme"] == r["expected"] for r in rows),
            "first5sAmongEightCorrect": sum(r["first5sAmongEight"] == r["expected"] for r in rows),
            "first5sWithinThemeCorrect": sum(r["first5sWithinTheme"] == r["expected"] for r in rows)}


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--root", type=Path, default=DEFAULT_ROOT)
    p.add_argument("--renders", type=Path, default=PROJECT/"Builds/Example/Solo")
    p.add_argument("--seeds", nargs="+", type=int, default=[271828, 314159])
    p.add_argument("--wait-seconds", type=int, default=0, help="Wait up to this many seconds for incoming Unity exports")
    p.add_argument("--controls-only", action="store_true")
    args = p.parse_args()
    torch.set_num_threads(4)
    classes = json.loads((HERE/"solo-sources.json").read_bytes())
    scenes = {k: [s["id"] for s in items] for k, items in classes.items()}
    if set(FAMILY) != {s for group in scenes.values() for s in group}:
        raise ValueError("Solo source catalog and prespecified tag mapping differ")
    directory = args.root/"solo-qa/ast"
    classifier = SourceEvaluator(directory)
    weights_sha = sha256_file(directory/"model.safetensors")
    if weights_sha != WEIGHTS_SHA256:
        raise ValueError("Classifier weights differ from the official pinned release")
    controls = list(control_files(args.root, scenes))
    cache = args.root/"solo-qa/ast-controls.json"
    inputs = {"weights": weights_sha, "script": sha256_file(Path(__file__)),
              "controls": [[s, sha256_file(p)] for _, s, p in controls]}
    cache_key = hashlib.sha256(json.dumps(inputs).encode()).hexdigest()
    previous = json.loads(cache.read_bytes()) if cache.is_file() else {}
    if previous.get("key") == cache_key:
        reference_rows = previous["results"]
    else:
        reference_rows = []
        for scene, expected, path in controls:
            row = classifier.evaluate(read_audio(path), expected, scenes[scene])
            reference_rows.append({"scene": scene, "file": path.name, "sha256": sha256_file(path), **row})
        cache.write_text(json.dumps({"key":cache_key, "results":reference_rows}, indent=2), encoding="utf-8")
    print("held-out controls", summary(reference_rows), flush=True)
    if args.controls_only:
        return
    rendered = []
    deadline = time.monotonic() + args.wait_seconds
    for scene, sources in scenes.items():
        for seed in args.seeds:
            directory = args.renders/scene/str(seed)
            while not (directory/"route.json").is_file() and time.monotonic() < deadline:
                time.sleep(2)
            route = json.loads((directory/"route.json").read_bytes())
            sound = directory/"soundscape.wav"
            selected = {w["sound"] for w in route["windows"]}
            if (route["seed"] != seed or route["themeId"] != scene or route["modelVariant"] != "solo"
                    or len(selected) != 1 or not selected <= set(sources)
                    or route.get("generatedSourceId") not in selected):
                raise ValueError(f"Unexpected source or route at {directory}")
            row = classifier.evaluate(read_audio(sound), selected.pop(), sources)
            print(scene, seed, row["expected"], row["predictedWithinTheme"], row["familyRank"], row["top5"], flush=True)
            rendered.append({"scene":scene, "seed":seed, "file":str(sound.relative_to(args.renders)).replace(chr(92), "/"),
                             "sha256":sha256_file(sound), **row})
    report = {"model": MODEL, "modelRevision": REVISION, "weightsSha256": weights_sha,
              "labelFamilies": FAMILY, "method": "Mean AST sigmoid tag scores over unmodified five-second waveform crops. Last crop ends at the end of the recording. Family score is its strongest label. First family label defines exact match. Ranks are over all 527 labels. Within-theme decision compares the two predeclared families.",
              "limits": "Finite generated examples and an imperfect AudioSet classifier. Reported scores do not establish human recognition, emotional response, or source isolation. Reference controls are real ESC-50 fold-5 files excluded from solo generator training; overlap with AST pretraining is not tested.",
              "controlSummary":summary(reference_rows), "controls":reference_rows,
              "renderSummary":summary(rendered), "renders":rendered}
    target = args.renders/"source-recognition.json"
    target.write_text(json.dumps(report, indent=2, ensure_ascii=False, allow_nan=False), encoding="utf-8")
    print("generated", report["renderSummary"])


if __name__ == "__main__":
    main()
