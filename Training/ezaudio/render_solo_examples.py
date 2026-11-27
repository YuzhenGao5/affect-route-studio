"""Render standard desktop-player examples and check the solo PCM against the model service."""
import argparse
import io
import json
from pathlib import Path
import subprocess
import tempfile
import urllib.request
import wave

import numpy as np

from render_routes import PROJECT, SCENES
from runtime import DEFAULT_ROOT, HERE, checkpoint_path, reference_bank, sha256_file


SECONDS = 20
SEEDS = (271828, 314159)
START, END = (-.55, .70), (.55, -.65)


def cases(subset):
    if subset in ("all", "themes"):
        for scene in SCENES:
            for seed in SEEDS:
                yield f"{scene}/{seed}", "solo", scene, seed, START, END
    if subset in ("all", "legacy"):
        yield "legacy-coast", "eigenscape", "coast", SEEDS[0], START, END
    if subset in ("all", "controls"):
        for name, point in (("a-high", (0., .65)), ("a-low", (0., -.65)),
                            ("v-high", (.65, 0.)), ("v-low", (-.65, 0.))):
            yield f"controls/{name}", "solo", "coast", SEEDS[0], point, point
        yield "controls/reverse", "solo", "coast", SEEDS[0], END, START


def pcm(stream, rate, seconds):
    with wave.open(stream, "rb") as source:
        if (source.getframerate(), source.getnchannels(), source.getsampwidth(), source.getnframes()) != (
                rate, 1, 2, rate * seconds):
            raise ValueError("Invalid WAV dimensions")
        return np.frombuffer(source.readframes(source.getnframes()), dtype="<i2")


def live_block(route, window, reference, source, adapter):
    pts = []
    for t, name in ((0, "start"), (SECONDS, "end")):
        pts.append({"t": t, "v": route[name]["x"], "a": route[name]["y"]})
    body = dict(variant="solo", scene=route["themeId"], referenceId=reference["id"],
                envelope=reference["envelope"], seed=window["soundSeed"], routeSeed=route["seed"],
                routeSeconds=SECONDS, routePoints=pts, windowStartSeconds=window["startSeconds"],
                windowVA=window["windowVA"])
    req = urllib.request.Request("http://127.0.0.1:8766/v1/render", json.dumps(body).encode(),
                                 headers={"Content-Type": "application/json"})
    with urllib.request.urlopen(req, timeout=600) as response:
        if response.headers["X-Solo-Source"] != source or response.headers["X-Solo-Adapter-SHA256"] != adapter:
            raise ValueError("Model or sound source changed during PCM verification")
        for field, header in (("soloContextSeed", "Context-Seed"), ("soloStrategy", "Strategy"),
                              ("soloNoiseSeed", "Noise-Seed")):
            if response.headers.get("X-Solo-" + header, "") != (route.get(field) or ""):
                raise ValueError(f"{field} changed between score and PCM verification")
        for field, header in (("soloContextRank", "Context-Rank"), ("soloOutputRank", "Output-Rank")):
            if int(response.headers.get("X-Solo-" + header, "0")) != route.get(field, 0):
                raise ValueError(f"{field} changed between score and PCM verification")
        return pcm(io.BytesIO(response.read()), 16000, 5)


def verify(folder, variant, scene, seed, start, end, adapter, source, references):
    route = json.loads((folder / "route.json").read_bytes())
    expected = dict(themeId=scene, modelVariant=variant, seconds=SECONDS, seed=seed, useVia=False,
                    audioRate=16000, vibrationRate=2048, adapterSha256=adapter, audioPostprocess="bypass")
    if any(route[k] != v for k, v in expected.items()):
        raise ValueError(f"{folder}: model, seed, timing or output format changed")
    for field, aim in (("start", start), ("end", end)):
        if not np.allclose([route[field]["x"], route[field]["y"]], aim, atol=1e-6, rtol=0):
            raise ValueError(f"{folder}: wrong {field}")
    audio = pcm(str(folder / "soundscape.wav"), 16000, SECONDS)
    haptic = pcm(str(folder / "haptic.wav"), 2048, SECONDS)
    if any(not track.any() or np.max(np.abs(track.astype(int))) >= 32767 for track in (audio,haptic)):
        raise ValueError(f"{folder}: empty or full-scale waveform")
    if variant != "solo":
        return
    if route["generatedSourceId"] != source or route["schemaVersion"] != 6 or route["trackRendering"] != "continuous-single-source-generation-v1":
        raise ValueError(f"{folder}: invalid continuous source metadata")
    prior_end = 0
    assembled = np.empty(16000 * SECONDS, dtype=np.int16)
    for win in route["windows"]:
        offset = round(16000 * win["startSeconds"])
        if (offset > prior_end or offset + 80000 <= prior_end or win["sound"] != source
                or len(win["windowVA"]) != 11 or not win["vibration"]):
            raise ValueError(f"{folder}: wrong window placement, VA or source")
        for i, p in enumerate(win["windowVA"]):
            t = win["startSeconds"] + i * .5
            u = t / SECONDS
            smooth = u*u*(3 - 2*u)
            aim = [x + smooth*(y-x) for x,y in zip(start,end)]
            if not np.allclose([p["t"],p["v"],p["a"]], [t,*aim], atol=2e-5, rtol=0):
                raise ValueError(f"{folder}: VA mismatch at {t}")
        block = live_block(route, win, references[win["referenceId"]], source, adapter)
        overlap = prior_end - offset
        if not np.array_equal(assembled[offset:prior_end], block[:overlap]):
            raise ValueError(f"{folder}: adjacent model windows disagree on their shared PCM")
        assembled[offset:offset + len(block)] = block
        prior_end = offset + len(block)
    if prior_end != len(audio):
        raise ValueError(f"{folder}: incomplete timeline")
    # Unity has a half-second fade at each end and converts float to PCM with 32767
    # instead of the model service's 32768. In the interior at most one LSB changes.
    interior = slice(8000, -8000)
    if np.max(np.abs(assembled[interior].astype(int) - audio[interior].astype(int))) > 1:
        raise ValueError(f"{folder}: Unity output disagrees with continuous model audio")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--subset", choices=("all","themes","controls","legacy"), default="all")
    parser.add_argument("--player", type=Path, default=PROJECT/"Builds/AffectRoute-Desktop/AffectRoute.exe")
    parser.add_argument("--output", type=Path, default=PROJECT/"Builds/Example/Solo")
    parser.add_argument("--logs", type=Path, default=DEFAULT_ROOT/"unity-qa/solo-examples")
    parser.add_argument("--data", type=Path, default=DEFAULT_ROOT)
    args = parser.parse_args()
    args.logs.mkdir(parents=True, exist_ok=True)
    catalog = json.loads((HERE / "solo-sources.json").read_bytes())
    references = {item["id"]: item for item in reference_bank()}
    for name, variant, scene, seed, start, end in cases(args.subset):
        adapter = sha256_file(checkpoint_path(args.data, "solo-lora.pt" if variant == "solo" else "eigenscape-lora.pt"))
        source = catalog[scene][seed % len(catalog[scene])]["id"] if variant == "solo" else None
        dest = (args.output / name).resolve()
        if dest.is_dir():
            verify(dest, variant, scene, seed, start, end, adapter, source, references)
            print(f"Validated existing {name}", flush=True)
            continue
        dest.parent.mkdir(parents=True, exist_ok=True)
        with tempfile.TemporaryDirectory(dir=dest.parent) as staging:
            log = (args.logs / (name.replace("/", "-") + ".log")).resolve()
            cmd = [str(args.player.resolve()), "-route-render-once", "-route-model", variant,
                   "-route-theme", scene, "-route-seconds", str(SECONDS), "-route-seed", str(seed),
                   "-route-start", f"{start[0]},{start[1]}", "-route-end", f"{end[0]},{end[1]}",
                   "-route-export-dir", staging, "-screen-fullscreen", "0", "-screen-width", "640",
                   "-screen-height", "400", "-logFile", str(log)]
            startup = subprocess.STARTUPINFO()
            startup.dwFlags |= subprocess.STARTF_USESHOWWINDOW
            result = subprocess.run(cmd, cwd=args.player.resolve().parent, startupinfo=startup, timeout=900)
            logs = log.read_text(encoding="utf-8", errors="replace")
            items = list(Path(staging).glob("*/route.json"))
            if result.returncode or f"ROUTE_BATCH OK model={variant} scene={scene}" not in logs or len(items) != 1:
                raise RuntimeError(f"Unity export failed for {name}. See {log}")
            folder = items[0].parent
            verify(folder, variant, scene, seed, start, end, adapter, source, references)
            folder.rename(dest)
            print(f"Published {name} ({source or variant})", flush=True)


if __name__ == "__main__":
    main()
