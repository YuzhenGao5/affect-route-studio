"""Fetch pinned EzAudio model assets on the selected drive, with resumable byte ranges."""
import argparse
from concurrent.futures import ThreadPoolExecutor
import hashlib
from pathlib import Path
import time
from urllib.request import Request, urlopen


EZ = "https://huggingface.co/OpenSound/EzAudio/resolve/58579e864ba3220a2962d3db4e11f903272bc999/"
T5 = "https://huggingface.co/google/flan-t5-large/resolve/0613663d0d48ea86ba8cb3d7a44f0f65dc596a2a/"
ASSETS = {
    "weights/dit.pt": (EZ + "ckpts/s3/ezaudio_s3_l.pt", 2387669060, "eef9eb97ac411574c44ce3f34ce6ca034f65111923f3fdb4f75dc835db43d563"),
    "weights/control.pt": (EZ + "ckpts/controlnet/s3_l_energy.pt", 1165074763, "63fc1b6497570be35bed1833b1402f7a4487cd34acffca527ac8eb44b75427c1"),
    "weights/vae.pt": (EZ + "ckpts/vae/1m.pt", 183037614, "3cb13e2699fa922ce6a2b3b4f53c270ec64156e0cc3f3e3645e10cdf98b740dc"),
    "weights/flan/model.safetensors": (T5 + "model.safetensors", 3132668804, "a9dd06ce490f139af36e9eb77dd3758b4fd07a08a73d5a1abe5ff2591e2d388e"),
    "weights/flan/config.json": (T5 + "config.json", 662, "bfa5beeb5a4630a97f043f071b9b5d858c842604cff5db874680f33b56090c8c"),
    "weights/flan/spiece.model": (T5 + "spiece.model", 791656, "d60acb128cf7b7f2536e8f38a5b18a05535c9e14c7a355904270e15b0945ea86"),
    "weights/flan/tokenizer_config.json": (T5 + "tokenizer_config.json", 2539, "5d19985330a9123285cc583fc60616d083aa9df7435812b5d8bb3e749f435d56"),
    "weights/flan/special_tokens_map.json": (T5 + "special_tokens_map.json", 2201, "5c87151ef0f72a99d1f766a4c418bd2a1f90aaa30a8e22fe5eca9641daebb64f"),
}
WHEEL = ("https://download-r2.pytorch.org/whl/cu128/torch-2.7.0%2Bcu128-cp312-cp312-win_amd64.whl", 3338279484, "1704e5dd66c9221e4e8b6ae2d80cbf54e129571e643f5fa9ca78cc6d2096403a")


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def fetch(path, spec, jobs):
    url, size, sha = spec
    path.parent.mkdir(parents=True, exist_ok=True)
    if path.exists() and path.stat().st_size == size and digest(path) == sha:
        print(f"Verified {path.name}", flush=True)
        return
    parts = path.with_name(path.name + ".chunks")
    parts.mkdir(exist_ok=True)
    chunk_size = 16 << 20
    def chunk(start):
        end = min(start + chunk_size, size) - 1
        dest = parts / str(start)
        if dest.exists() and dest.stat().st_size == end - start + 1:
            return dest
        for attempt in range(5):
            try:
                entire = start == 0 and end+1 == size
                headers = {} if entire else {"Range":f"bytes={start}-{end}"}
                req = Request(f"{url}?part={start}-{end}&attempt={attempt}", headers=headers)
                with urlopen(req, timeout=90) as response:
                    if not (entire and response.status == 200) and response.headers.get("Content-Range") != f"bytes {start}-{end}/{size}":
                        raise IOError("Server returned an unexpected range")
                    data = response.read(end-start+2)
                if len(data) != end - start + 1:
                    raise IOError("Incomplete download")
                dest.write_bytes(data)
                return dest
            except Exception:
                if attempt == 4:
                    raise
                time.sleep(2**attempt)
    with ThreadPoolExecutor(max_workers=jobs) as pool:
        chunks = list(pool.map(chunk, range(0, size, chunk_size)))
    tmp = path.with_suffix(".assembled")
    with tmp.open("wb") as output:
        for part in chunks:
            output.write(part.read_bytes())
    if digest(tmp) != sha:
        tmp.unlink()
        for part in chunks:
            part.unlink()
        raise ValueError(f"Unexpected SHA256 for {path}")
    tmp.replace(path)
    for part in chunks:
        part.unlink()
    parts.rmdir()
    print(f"Verified {path.name}", flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("root", type=Path)
    parser.add_argument("--asset", choices=[*ASSETS, "torch"])
    parser.add_argument("--jobs", type=int, default=6)
    args = parser.parse_args()
    if args.asset == "torch":
        fetch(args.root / "wheels/torch-2.7.0+cu128-cp312-cp312-win_amd64.whl", WHEEL, args.jobs)
    else:
        for name in ([args.asset] if args.asset else ASSETS):
            fetch(args.root / name, ASSETS[name], args.jobs)
