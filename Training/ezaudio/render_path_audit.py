"""Use Unity to alter only one waypoint coordinate under matched source and timing controls."""
import argparse
import json
from pathlib import Path
import subprocess
import tempfile
import wave

from render_routes import END, PROJECT, SCENES, SECONDS, SEED, START


CONDITIONS = {
    "arousal": (("via-high", (0., .75)), ("via-low", (0., -.75))),
    "valence": (("via-vneg", (-.35, 0.)), ("via-vpos", (.35, 0.))),
    "matched-arousal": (("via-a035-high", (0., .35)), ("via-a035-low", (0., -.35))),
}


def verify(directory, original, scene, via):
    route = json.loads((directory / "route.json").read_bytes())
    same_settings = (
        "schemaVersion", "themeId", "seconds", "audioRate", "vibrationRate", "seed", "audioPostprocess",
        "generator", "modelVariant", "adapterSha256", "recordingBankSha256", "start", "end",
        "trackRendering", "referenceDataset", "hapticEnvelope",
    )
    for field in same_settings:
        if route[field] != original[field]:
            raise ValueError(f"{directory}: altered setting {field}")
    if (not route["useVia"] or route["themeId"] != scene or route["seed"] != SEED
            or route["seconds"] != SECONDS or route["modelVariant"] != "grounded"
            or route["audioPostprocess"] != "bypass"
            or max(abs(route["via"][key] - value) for key, value in zip(("x","y"), via)) > 2e-5):
        raise ValueError(f"{directory}: incorrect waypoint or generator")
    if len(route["windows"]) != 3:
        raise ValueError(f"{directory}: expected three model windows")
    for r, base in zip(route["windows"], original["windows"], strict=True):
        for key in ("startSeconds", "soundSeed", "recordingSources"):
            if r[key] != base[key]:
                raise ValueError(f"{directory}: changed window control {key}")
        if len(r["windowVA"]) != 11:
            raise ValueError(f"{directory}: incomplete path samples")
        for i, p in enumerate(r["windowVA"]):
            t = r["startSeconds"] + i * .5
            u = t / (SECONDS/2)
            lo, hi = START, via
            if u >= 1:
                u -= 1
                lo, hi = via, END
            smooth = u * u * (3 - 2 * u)
            v, a = (x + (y-x)*smooth for x, y in zip(lo, hi))
            if max(abs(p["t"]-t), abs(p["v"]-v), abs(p["a"]-a)) > 2e-5:
                raise ValueError(f"{directory}: unexpected planned VA at {t} seconds")
    for name, hz in (("soundscape.wav", 16000), ("haptic.wav", 2048)):
        with wave.open(str(directory / name)) as w:
            if (w.getnframes(), w.getframerate(), w.getnchannels(), w.getsampwidth()) != (hz*SECONDS, hz, 1, 2):
                raise ValueError(f"{directory}: invalid {name}")


def render(player, directory, logs, scene, via, original, raw=True):
    if not directory.is_dir():
        directory.parent.mkdir(parents=True, exist_ok=True)
        logs.mkdir(parents=True, exist_ok=True)
        with tempfile.TemporaryDirectory(dir=directory.parent) as staging:
            staging = Path(staging)
            log = logs / f"{scene}-{directory.name}.log"
            command = [
                str(player), "-route-render-once", "-route-model", "grounded", "-route-theme", scene,
                "-route-seconds", str(SECONDS), "-route-seed", str(SEED),
                "-route-start", f"{START[0]},{START[1]}", "-route-end", f"{END[0]},{END[1]}",
                "-route-via", f"{via[0]},{via[1]}", "-route-export-dir", str(staging), "-screen-fullscreen", "0",
                "-screen-width", "640", "-screen-height", "400", "-logFile", str(log),
            ]
            if raw:
                command.append("-route-raw-audio")
            startup = subprocess.STARTUPINFO()
            startup.dwFlags |= subprocess.STARTF_USESHOWWINDOW
            startup.wShowWindow = subprocess.SW_HIDE
            subprocess.run(command, cwd=player.parent, timeout=600, startupinfo=startup, check=True)
            exports = list(staging.glob("*/route.json"))
            if len(exports) != 1 or "ROUTE_BATCH OK" not in log.read_text(encoding="utf-8", errors="replace"):
                raise RuntimeError(f"Unity did not complete export. See {log}")
            verify(exports[0].parent, original, scene, via)
            exports[0].parent.rename(directory)
    verify(directory, original, scene, via)
    print(f"{scene} {directory.name} validated", flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--player", type=Path, default=PROJECT/"Builds/AffectRoute-Desktop/AffectRoute.exe")
    parser.add_argument("--output", type=Path, default=PROJECT/"Builds/Example/PathAudit")
    parser.add_argument("--original", type=Path, default=PROJECT/"Builds/Example/Grounded/routes")
    parser.add_argument("--logs", type=Path, default=Path("D:/AffectToolkitData/ez-route/unity-qa/path-audit"))
    parser.add_argument("--contrast", choices=("all", *CONDITIONS), default="all")
    parser.add_argument("--scene", choices=SCENES)
    parser.add_argument("--standard-playback", action="store_true",
                        help="Use the normal Unity playback flags and publish under standard/")
    options = parser.parse_args()
    if options.standard_playback:
        options.output = options.output/"standard"
        options.logs = options.logs/"standard"
    for contrast in (CONDITIONS if options.contrast == "all" else (options.contrast,)):
        for scene in ((options.scene,) if options.scene else SCENES):
            original = json.loads((options.original/scene/"down/grounded/route.json").read_bytes())
            for name, via in CONDITIONS[contrast]:
                render(options.player.resolve(), (options.output/scene/name).resolve(), options.logs.resolve(),
                       scene, via, original, raw=not options.standard_playback)
