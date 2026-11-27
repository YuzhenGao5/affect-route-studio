"""Export matched forward/reverse routes through the actual Windows Unity player."""
import argparse
import hashlib
import json
from pathlib import Path
import subprocess
import tempfile
import wave


PROJECT = Path(__file__).resolve().parents[2]
SCENES = ("coast", "forest", "street", "station")
VARIANTS = ("pretrained", "eigenscape")
START = (-.35, .72)
END = (.42, -.65)
SEED = 271828
SECONDS = 11


def validate(folder, scene, direction, variant, adapter_hash):
    score = json.loads((folder / "route.json").read_bytes())
    start, end = (START, END) if direction == "down" else (END, START)
    for key, point in (("start", start), ("end", end)):
        values = score[key]
        if max(abs(a-b) for a, b in zip(point, (values["x"], values["y"]))) > 1e-5:
            raise ValueError(f"{folder}: unexpected {key}")
    want = dict(themeId=scene, modelVariant=variant, seconds=SECONDS, seed=SEED, audioPostprocess="bypass",
                referenceDataset="NESSTI", environment=scene if scene in ("coast", "forest") else "sky")
    if any(score.get(key) != value for key, value in want.items()) or score["useVia"]:
        raise ValueError(f"{folder}: route settings differ from the listening protocol")
    if variant == "eigenscape" and score.get("adapterSha256") != adapter_hash:
        raise ValueError(f"{folder}: incorrect EigenScape checkpoint")
    windows = score["windows"]
    if len(windows) != 3 or [w["startSeconds"] for w in windows] != [0, 3, 6]:
        raise ValueError(f"{folder}: missing route window")
    if any(not w["referenceId"] or not w["vibration"] for w in windows):
        raise ValueError(f"{folder}: missing source reference")
    if variant == "grounded":
        if score.get("schemaVersion") != 5 or len(score.get("recordingBankSha256", "")) != 64:
            raise ValueError(f"{folder}: missing source-bank identity")
        for window in windows:
            if not window["recordingSources"] or not window["groundedReferences"] or len(window["windowVA"]) != 11:
                raise ValueError(f"{folder}: missing recorded-source, spectral-reference or VA data")
            for i, point in enumerate(window["windowVA"]):
                t = window["startSeconds"] + i/2
                u = t/SECONDS
                progress = u*u*(3-2*u)
                v, a = (lo + progress*(hi-lo) for lo, hi in zip(start, end))
                if any(abs(point[key]-expected) > 2e-5 for key, expected in (("t",t),("v",v),("a",a))):
                    raise ValueError(f"{folder}: incorrect sampled route at {t}s")
    for name, rate in (("soundscape.wav", 16000), ("haptic.wav", 2048)):
        with wave.open(str(folder / name)) as recording:
            if (recording.getnframes(), recording.getframerate(), recording.getsampwidth(),
                recording.getnchannels()) != (SECONDS * rate, rate, 2, 1):
                raise ValueError(f"{folder / name}: incorrect PCM format or duration")
    return [(w["referenceId"], w["soundSeed"]) for w in windows]


def render(player, output, logs, scene, direction, variant, adapter_hash):
    destination = output / scene / direction / variant
    if not destination.exists():
        destination.parent.mkdir(parents=True, exist_ok=True)
        logs.mkdir(parents=True, exist_ok=True)
        with tempfile.TemporaryDirectory(dir=destination.parent) as stage:
            stage = Path(stage)
            log = logs / f"{scene}-{direction}-{variant}.log"
            args = [str(player), "-route-render-once", "-route-seconds", str(SECONDS), "-route-raw-audio",
                    "-route-seed", str(SEED), "-route-model", variant, "-route-theme", scene,
                    "-route-start", "-0.35,0.72", "-route-end", "0.42,-0.65", "-route-export-dir", str(stage),
                    "-screen-fullscreen", "0", "-screen-width", "640", "-screen-height", "400", "-logFile", str(log)]
            if direction == "up":
                args.append("-route-reverse")
            startup = subprocess.STARTUPINFO()
            startup.dwFlags |= subprocess.STARTF_USESHOWWINDOW
            startup.wShowWindow = subprocess.SW_HIDE
            result = subprocess.run(args, cwd=player.parent, startupinfo=startup, timeout=2100)
            exports = list(stage.glob("*/route.json"))
            if result.returncode or len(exports) != 1 or "ROUTE_BATCH OK" not in log.read_text(errors="replace", encoding="utf-8"):
                raise RuntimeError(f"Unity render failed for {scene} {direction} {variant}. See {log}")
            folder = exports[0].parent
            validate(folder, scene, direction, variant, adapter_hash)
            folder.rename(destination)
    controls = validate(destination, scene, direction, variant, adapter_hash)
    print(f"{variant} {scene} {direction}: {', '.join(ref for ref, _ in controls)}", flush=True)
    return controls


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--player", type=Path, default=PROJECT / "Builds/AffectRoute-Desktop/AffectRoute.exe")
    parser.add_argument("--output", type=Path)
    parser.add_argument("--logs", type=Path, default=Path("D:/AffectToolkitData/ez-route/unity-qa/routes"))
    parser.add_argument("--adapter", type=Path, default=Path("D:/AffectToolkitData/ez-route/checkpoints/eigenscape-lora.pt"))
    parser.add_argument("--variant", choices=(*VARIANTS, "both", "grounded"), default="both")
    args = parser.parse_args()
    variants = VARIANTS if args.variant == "both" else (args.variant,)
    if args.output is None:
        demo = "Grounded" if args.variant == "grounded" else "EzAudio"
        args.output = PROJECT / "Builds/Example" / demo / "routes"
    adapter_hash = hashlib.sha256(args.adapter.read_bytes()).hexdigest() if "eigenscape" in variants else None
    reference = {}
    for variant in variants:
        for scene in SCENES:
            for direction in ("down", "up"):
                controls = render(args.player.resolve(), args.output.resolve(), args.logs.resolve(),
                                  scene, direction, variant, adapter_hash)
                if reference.setdefault(direction, controls) != controls:
                    raise ValueError(f"Route {direction}: unequal reference sequence or random seeds")
    if [r for r, _ in reference["up"]] != [r for r, _ in reversed(reference["down"])]:
        raise ValueError("The reverse route did not follow the reverse reference sequence")


if __name__ == "__main__":
    main()
