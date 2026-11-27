"""Fetch the opening of each selected EigenScape Lite recording and decode ACN channel 0."""
import argparse
import concurrent.futures
import csv
import hashlib
import http.client
import json
import os
import shutil
import struct
import subprocess
import threading
import time
import urllib.request
import wave
import zipfile
import zlib
from pathlib import Path


RECORD = "https://zenodo.org/records/2628463"
ZIP_URL = RECORD + "/files/Lite-EigenScape.zip"
SCENES = {"Beach": "coast", "Woodland": "forest", "BusyStreet": "street", "TrainStation": "station"}
DEFAULT_ROOT = Path("D:/AffectToolkitData/ez-route")


def get_bytes(start, end):
    parts = bytearray()
    for attempt in range(7):
        offset = start + len(parts)
        request = urllib.request.Request(
            f"{ZIP_URL}?r={offset}-{end}&attempt={attempt}",
            headers={"Range": f"bytes={offset}-{end}", "Accept-Encoding": "identity",
                     "User-Agent": "EigenScape-research-subset/1.0"},
        )
        try:
            with urllib.request.urlopen(request, timeout=150) as reply:
                span = reply.headers.get("Content-Range", "")
                if reply.status != 206 or not span.startswith(f"bytes {offset}-{end}/"):
                    raise OSError(f"Invalid byte range {span}")
                try:
                    chunk = reply.read()
                except http.client.IncompleteRead as interrupted:
                    chunk = interrupted.partial
                parts.extend(chunk)
                if len(parts) != end - start + 1:
                    raise OSError("Incomplete HTTP response")
                return bytes(parts), int(span.split("/")[-1])
        except (OSError, http.client.HTTPException) as exc:
            if attempt == 6:
                raise
            print(f"Retry {start}-{end} ({exc})", flush=True)
            wait = min(30, 2 ** attempt)
            if getattr(exc, "code", None) == 429:
                retry = exc.headers.get("Retry-After", "")
                wait = max(wait, int(retry) if retry.isdigit() else 60)
            time.sleep(wait)


def directory(tail):
    cursor = tail.index(b"PK\x01\x02")
    while tail[cursor:cursor + 4] == b"PK\x01\x02":
        fields = struct.unpack_from(zipfile.structCentralDir, tail, cursor)
        size_name, size_extra, size_comment = fields[12:15]
        start = cursor + zipfile.sizeCentralDir
        name = tail[start:start + size_name].decode("ascii")
        extra = tail[start + size_name:start + size_name + size_extra]
        offset = fields[-1]
        if offset == 0xFFFFFFFF:
            while extra:
                tag, size = struct.unpack_from("<HH", extra)
                if tag == 1:
                    # All individual FLAC sizes fit within 32 bits.
                    assert fields[10] < 0xFFFFFFFF and fields[11] < 0xFFFFFFFF
                    offset = struct.unpack_from("<Q", extra, 4)[0]
                    break
                extra = extra[4 + size:]
            else:
                raise ValueError("Missing ZIP64 offset")
        yield name, offset, fields[10]
        cursor = start + size_name + size_extra + size_comment


def cached_chunk(start, end, cache):
    path = cache / f"{start}-{end}.bin"
    if path.exists() and path.stat().st_size == end - start + 1:
        return path.read_bytes()
    data, _ = get_bytes(start, end)
    tmp = path.with_suffix(f".{os.getpid()}-{threading.get_ident()}.tmp")
    tmp.write_bytes(data)
    tmp.replace(path)
    return data


def fetch_prefix(pool, cache, offset, size, chunk_bytes):
    jobs = [pool.submit(cached_chunk, start, min(offset + size, start + chunk_bytes) - 1, cache)
            for start in range(offset, offset + size, chunk_bytes)]
    return b"".join(j.result() for j in jobs)


def subset_recording(item, root, metadata, seconds, ffmpeg, fetch=None):
    name, offset, compressed_size = item
    category, index, _ = name.split(".")
    number = int(index)
    scene = SCENES[category]
    filename = f"{category}-{number:02d}.wav"
    path = root / filename
    sidecar = path.with_suffix(".json")
    if sidecar.exists() and path.exists():
        result = json.loads(sidecar.read_text())
        if result["seconds"] == seconds and hashlib.sha256(path.read_bytes()).hexdigest() == result["wav_sha256"]:
            return result
    # A prefix allows zlib/FLAC to stream intact frames without fetching the entire zip.
    # Decode two extra seconds so a partial FLAC frame is never in the returned excerpt.
    size = min(compressed_size, round((seconds + 2) * 440000))
    while True:
        header = fetch(offset, size) if fetch else get_bytes(offset, offset + size - 1)[0]
        sig, _, _, method, _, _, _, _, _, n, e = struct.unpack_from("<I5H3I2H", header)
        if sig != 0x04034B50 or header[30:30+n].decode() != name:
            raise ValueError(f"Incorrect local ZIP header for {name}")
        if method not in (0, 8):
            raise ValueError(f"Unsupported ZIP compression method {method}")
        compressed = header[30+n+e:]
        flac = zlib.decompressobj(-15).decompress(compressed) if method == 8 else compressed
        if not flac.startswith(b"fLaC"):
            raise ValueError(f"Missing FLAC signature for {name}")
        tmp = path.with_suffix(f".{os.getpid()}.partial.wav")
        command = [ffmpeg, "-loglevel", "error", "-y", "-f", "flac", "-i", "pipe:0",
                   "-af", "pan=mono|c0=c0", "-ar", "24000", "-t", str(seconds),
                   "-c:a", "pcm_s16le", str(tmp)]
        proc = subprocess.run(command, input=flac, capture_output=True)
        with wave.open(str(tmp), "rb") as wave_file:
            frames = wave_file.getnframes()
        if proc.returncode == 0 and frames == seconds * 24000:
            tmp.replace(path)
            break
        if size >= compressed_size:
            raise RuntimeError(f"Cannot decode {name}: {proc.stderr.decode(errors='replace')}")
        size = min(compressed_size, size * 2)
    split = "val" if number == 4 else "test" if number in (7, 8) else "train"
    row = dict(scene=scene, split=split, source_class=category, source_member=name,
               source_metadata=metadata[filename], file=filename, seconds=seconds, start_seconds=0,
               sample_rate=24000, channels=1, ambisonic_channel="ACN 0 (W), SN3D",
               range_start=offset, range_bytes=size, range_sha256=hashlib.sha256(header).hexdigest(),
               wav_sha256=hashlib.sha256(path.read_bytes()).hexdigest())
    temp_sidecar = sidecar.with_suffix(f".{os.getpid()}.json.tmp")
    temp_sidecar.write_text(json.dumps(row, indent=2), encoding="utf-8")
    temp_sidecar.replace(sidecar)
    print(f"{scene:8s} {name:24s} {split:5s} {seconds}s {row['source_metadata']['Location']}", flush=True)
    return row


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", type=Path, default=DEFAULT_ROOT)
    parser.add_argument("--seconds", type=int, default=30)
    parser.add_argument("--workers", type=int, default=8)
    parser.add_argument("--range-workers", type=int, default=8)
    parser.add_argument("--range-mib", type=float, default=1)
    parser.add_argument("--record-numbers", type=int, nargs="+", choices=list(range(1, 9)),
                        help="Fetch these recording indices; the complete manifest is emitted once all 32 exist")
    parser.add_argument("--ffmpeg", default=shutil.which("ffmpeg"))
    args = parser.parse_args()
    if not args.ffmpeg:
        parser.error("Supply --ffmpeg with the executable path")
    root = args.root / "eigenscape"
    root.mkdir(parents=True, exist_ok=True)
    metadata_file = root / "Metadata-EigenScape.csv"
    if not metadata_file.exists():
        urllib.request.urlretrieve(RECORD + "/files/Metadata-EigenScape.csv", metadata_file)
    if hashlib.md5(metadata_file.read_bytes()).hexdigest() != "cbed105fb56604c4b763788690089d55":
        raise ValueError("EigenScape metadata checksum differs from Zenodo v3")
    with metadata_file.open(encoding="utf-8-sig", newline="") as stream:
        metadata = {r["Filename"]: r for r in csv.DictReader(stream) if r["Filename"]}
    _, total = get_bytes(0, 0)
    tail, _ = get_bytes(total - 32768, total - 1)
    items = sorted((i for i in directory(tail) if i[0].split(".")[0] in SCENES),
                   key=lambda i: (int(i[0].split(".")[1]), i[0]))
    if len(items) != 32:
        raise ValueError(f"Unexpected EigenScape catalogue ({len(items)})")
    chosen = items if args.record_numbers is None else [i for i in items if int(i[0].split(".")[1]) in args.record_numbers]
    cache = root / "range-cache"
    cache.mkdir(exist_ok=True)
    with concurrent.futures.ThreadPoolExecutor(max_workers=args.workers) as workers, \
            concurrent.futures.ThreadPoolExecutor(max_workers=args.range_workers) as network:
        def fetch(offset, size):
            return fetch_prefix(network, cache, offset, size, max(65536, round(args.range_mib * 2**20)))
        jobs = [workers.submit(subset_recording, item, root, metadata, args.seconds, args.ffmpeg, fetch) for item in chosen]
        for task in concurrent.futures.as_completed(jobs):
            task.result()
    rows = []
    for name, _, _ in items:
        category, index, _ = name.split(".")
        sidecar = root / f"{category}-{int(index):02d}.json"
        if not sidecar.exists():
            return
        row = json.loads(sidecar.read_text())
        if row["seconds"] != args.seconds:
            return
        rows.append(row)
    manifest = {"title": "EigenScape Lite W-channel excerpt subset", "record": RECORD,
                "source_doi": "10.5281/zenodo.2628463", "archive": ZIP_URL,
                "attribution": "Marc Ciufo Green and Damian Murphy, EigenScape", "license": "CC BY 4.0",
                "paper": "https://doi.org/10.3390/app7111204", "license_url": "https://creativecommons.org/licenses/by/4.0/",
                "records": sorted(rows, key=lambda r: r["file"])}
    manifest_tmp = root / f"manifest-{os.getpid()}.json.tmp"
    manifest_tmp.write_text(json.dumps(manifest, indent=2), encoding="utf-8")
    manifest_tmp.replace(root / "manifest.json")


if __name__ == "__main__":
    main()
