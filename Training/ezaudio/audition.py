"""Generate the fixed two-reference by four-scene comparison using actual EzAudio."""
import argparse
import json
from pathlib import Path
import time

from runtime import DEFAULT_ROOT, NATIVE_RATE, SCENES, SECONDS, STEPS, checkpoint_path, reference_bank, render, sha256_file, wav_bytes

TARGETS = ((-.40, .447), (.42, -.40))
SEED = 271828


def select_references():
    bank = reference_bank()
    for v, a in TARGETS:
        ref = min(bank, key=lambda r: ((r["valence"]-v)**2 + (r["arousal"]-a)**2, r["id"]))
        yield (v, a), ref


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("variant", choices=["pretrained", "eigenscape"])
    parser.add_argument("--root", type=Path, default=DEFAULT_ROOT)
    args = parser.parse_args()
    from engine import EzAudioEngine
    adapter = checkpoint_path(args.root) if args.variant == "eigenscape" else None
    engine = EzAudioEngine(args.root)
    engine.set_adapter(adapter)
    output = args.root/"renders"/("base" if adapter is None else "tuned")
    output.mkdir(parents=True, exist_ok=True)
    info = {"variant": args.variant, "steps": STEPS, "seconds": SECONDS, "seed": SEED, "rate": NATIVE_RATE,
            "adapterSHA256": sha256_file(adapter) if adapter else None, "renders": []}
    for target, ref in select_references():
        for scene, definition in SCENES.items():
            request = {"scene": scene, "variant": args.variant, "seed": SEED, "referenceId": ref["id"],
                       "envelope": ref["envelope"]}
            started = time.perf_counter()
            audio = render(engine, request)
            path = output/scene/(ref["id"]+".wav")
            path.parent.mkdir(parents=True, exist_ok=True)
            tmp = path.with_suffix(".partial")
            tmp.write_bytes(wav_bytes(audio, NATIVE_RATE))
            tmp.replace(path)
            item = {"scene": scene, "prompt": definition["prompt"], "file": path.relative_to(output).as_posix(),
                    "referenceId": ref["id"], "requestedVA": target, "referenceVA": [ref["valence"], ref["arousal"]],
                    "envelope": ref["envelope"], "sha256": sha256_file(path),
                    "wallSeconds": round(time.perf_counter()-started, 3)}
            info["renders"].append(item)
            tmp = output/"manifest.tmp"
            tmp.write_text(json.dumps(info, indent=2), encoding="utf-8")
            tmp.replace(output/"manifest.json")
            print(f"{args.variant} {scene} {ref['id']} {item['wallSeconds']}s", flush=True)


if __name__ == "__main__":
    main()
