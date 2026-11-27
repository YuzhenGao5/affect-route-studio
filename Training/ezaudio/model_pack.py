"""Build or restore the immutable upstream model shards using Python's standard library."""
import argparse
from contextlib import ExitStack
import hashlib
import json
from pathlib import Path
import tempfile

from fetch_weights import ASSETS, digest

HERE = Path(__file__).resolve().parent
MANIFEST = "upstream-models-v1.json"
PACK_ID = "affect-route-models-v1"
PART_BYTES = 1 << 30
BUFFER = 4 << 20


def model_files():
    offset = 0
    files = []
    for path, (url, length, sha) in ASSETS.items():
        files.append(dict(path=path, offset=offset, bytes=length, sha256=sha,
                          upstream=url, license="Apache-2.0" if "/flan/" in path else "MIT"))
        offset += length
    return files


def part_name(index, count):
    return f"{PACK_ID}.part{index+1:02}-of-{count:02}.bin"


def create_pack(data, pack):
    files = model_files()
    total = sum(x["bytes"] for x in files)
    count = (total + PART_BYTES - 1) // PART_BYTES
    pack.mkdir(parents=True, exist_ok=True)
    parts = []
    # Temporary output keeps an incomplete run from publishing a manifest.
    with tempfile.TemporaryDirectory(dir=pack) as scratch:
        out_dir = Path(scratch)
        with ExitStack() as stack:
            streams = [stack.enter_context((out_dir / part_name(i, count)).open("wb")) for i in range(count)]
            part_hashes = [hashlib.sha256() for _ in streams]
            position = 0
            for spec in files:
                path = data / spec["path"]
                if path.stat().st_size != spec["bytes"]:
                    raise ValueError(f"Wrong source length: {path}")
                file_hash = hashlib.sha256()
                with path.open("rb") as source:
                    while block := source.read(BUFFER):
                        file_hash.update(block)
                        view = memoryview(block)
                        while view:
                            i, local = divmod(position, PART_BYTES)
                            span = view[:PART_BYTES - local]
                            streams[i].write(span)
                            part_hashes[i].update(span)
                            position += len(span)
                            view = view[len(span):]
                if file_hash.hexdigest() != spec["sha256"]:
                    raise ValueError(f"Wrong source digest: {path}")
                print(f'Packed {spec["path"]}', flush=True)
            for i in range(count):
                parts.append(dict(name=part_name(i, count), bytes=streams[i].tell(),
                                  sha256=part_hashes[i].hexdigest()))
        manifest = dict(format=PACK_ID, partBytes=PART_BYTES, totalBytes=total, parts=parts, files=files)
        for part in parts:
            (out_dir / part["name"]).replace(pack / part["name"])
        doc = out_dir / MANIFEST
        doc.write_text(json.dumps(manifest, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
        doc.replace(pack / MANIFEST)


def restore_pack(data, pack):
    expected = json.loads((HERE / MANIFEST).read_bytes())
    files = model_files()
    total = sum(x["bytes"] for x in files)
    if (expected["format"] != PACK_ID or expected["files"] != files
            or expected["partBytes"] != PART_BYTES or expected["totalBytes"] != total):
        raise ValueError("Repository model manifest does not match the pinned installer assets")
    supplied = pack / MANIFEST
    if supplied.exists() and json.loads(supplied.read_bytes()) != expected:
        raise ValueError("This model pack does not match the repository version")
    parts = expected["parts"]
    if len(parts) != (total + PART_BYTES - 1) // PART_BYTES:
        raise ValueError("Wrong number of parts in repository model manifest")
    with ExitStack() as stack:
        streams = []
        for i, part in enumerate(parts):
            if (part["name"] != part_name(i, len(parts))
                    or part["bytes"] != min(PART_BYTES, total - i * PART_BYTES)):
                raise ValueError("Invalid part metadata")
            path = pack / part["name"]
            source = stack.enter_context(path.open("rb"))
            if path.stat().st_size != part["bytes"] or hashlib.file_digest(source, "sha256").hexdigest() != part["sha256"]:
                raise ValueError(f"Damaged model part: {path}")
            streams.append(source)
        for spec in files:
            dest = data / spec["path"]
            if dest.is_file() and dest.stat().st_size == spec["bytes"] and digest(dest) == spec["sha256"]:
                print(f'Already verified: {spec["path"]}', flush=True)
                continue
            dest.parent.mkdir(parents=True, exist_ok=True)
            with tempfile.NamedTemporaryFile(dir=dest.parent, suffix=".restoring", delete=False) as tmp:
                tmp_path = Path(tmp.name)
            try:
                file_hash = hashlib.sha256()
                pos, remaining = spec["offset"], spec["bytes"]
                with tmp_path.open("wb") as out:
                    while remaining:
                        i, local = divmod(pos, PART_BYTES)
                        source = streams[i]
                        source.seek(local)
                        block = source.read(min(BUFFER, remaining, PART_BYTES - local))
                        if not block:
                            raise EOFError(part_name(i, len(parts)))
                        out.write(block)
                        file_hash.update(block)
                        remaining -= len(block)
                        pos += len(block)
                if file_hash.hexdigest() != spec["sha256"]:
                    raise ValueError(f"Restored model digest mismatch: {spec['path']}")
                tmp_path.replace(dest)
            finally:
                tmp_path.unlink(missing_ok=True)
            print(f'Restored and verified: {spec["path"]}', flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("action", choices=("build", "restore"))
    parser.add_argument("--data", type=Path, required=True, help="EzAudio data directory containing weights/")
    parser.add_argument("--pack", type=Path, required=True, help="Directory containing the release shards")
    args = parser.parse_args()
    (create_pack if args.action == "build" else restore_pack)(args.data.resolve(), args.pack.resolve())
