"""Restore the exact AAD listener ratings and original WAVs used by the local Unity build.

The dataset release and the BBC recording terms are linked in unity-scene-sources.json.
Use --offline with a cached 'AAD Sounds.zip' and ratings CSV to restore missing WAVs.
"""

import argparse
from contextlib import contextmanager
from hashlib import md5, sha256
from http.client import IncompleteRead
import json
from pathlib import Path
from tempfile import NamedTemporaryFile
from time import sleep
from urllib.parse import quote
from urllib.request import Request, urlopen
from zipfile import ZipFile


HERE = Path(__file__).resolve().parent
RECORD = "https://zenodo.org/records/18922642/files/"
ARCHIVE = "AAD Sounds.zip"
ARCHIVE_BYTES = 422945825
ARCHIVE_MD5 = "f8e07a2f3596c58e561a5caeb87a2d41"
CHUNK = 4 * 1024 * 1024


def file_matches(path, digest, make_hash=sha256):
    if not path.is_file():
        return False
    h = make_hash()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(CHUNK), b""):
            h.update(chunk)
    return h.hexdigest() == digest


@contextmanager
def staged_file(destination):
    destination.parent.mkdir(parents=True, exist_ok=True)
    with NamedTemporaryFile(dir=destination.parent, delete=False) as f:
        staging = Path(f.name)
    try:
        yield staging
        staging.replace(destination)
    finally:
        staging.unlink(missing_ok=True)


def archive_chunk(start, stop):
    req = Request(RECORD + quote(ARCHIVE), headers={"Range": f"bytes={start}-{stop}"})
    for attempt in range(4):
        try:
            with urlopen(req, timeout=60) as response:
                expected = f"bytes {start}-{stop}/{ARCHIVE_BYTES}"
                if response.headers.get("Content-Range") != expected:
                    raise OSError("Zenodo did not return the requested byte range.")
                data = response.read()
            if len(data) != stop - start + 1:
                raise OSError("Incomplete AAD archive range.")
            return data
        except (OSError, IncompleteRead) as e:
            if attempt == 3:
                raise RuntimeError(f"Could not fetch AAD archive bytes {start}–{stop}.") from e
            sleep(2**attempt)


def restore(root, offline):
    spec = json.loads((HERE / "unity-scene-sources.json").read_text(encoding="utf-8"))
    release = spec["aad"]
    items = [e for e in spec["foreground"] if "aad_id" in e]
    items += json.loads((HERE / "aad-site-foreground.json").read_text(encoding="utf-8"))
    ratings = root / release["ratings"]
    if not file_matches(ratings, release["ratings_sha256"]):
        if offline:
            raise ValueError(f"Missing or incorrect offline AAD ratings: {ratings}")
        with staged_file(ratings) as staging:
            with urlopen(RECORD + quote(ratings.name), timeout=60) as response:
                staging.write_bytes(response.read())
            if not file_matches(staging, release["ratings_sha256"]):
                raise ValueError("The downloaded ratings differ from the pinned CSV.")

    audio = root / release["audio_root"]
    missing = [e for e in items if not file_matches(audio / e["aad_file"], e["wav_sha256"])]
    if missing:
        archive = ratings.parent / ARCHIVE
        if not file_matches(archive, ARCHIVE_MD5, md5):
            if offline:
                raise ValueError(f"Missing or incorrect offline AAD archive: {archive}")
            print(f"Fetching {ARCHIVE_BYTES:,} bytes from the AAD authors.", flush=True)
            with staged_file(archive) as staging:
                with staging.open("wb") as f:
                    for start in range(0, ARCHIVE_BYTES, CHUNK):
                        f.write(archive_chunk(start, min(start + CHUNK, ARCHIVE_BYTES) - 1))
                if not file_matches(staging, ARCHIVE_MD5, md5):
                    raise ValueError("Archive checksum differs from the Zenodo release.")
        with ZipFile(archive) as z:
            for entry in missing:
                name = entry["aad_file"]
                data = z.read(f"AAD Sounds/{name}")
                if sha256(data).hexdigest() != entry["wav_sha256"]:
                    raise ValueError(f"AAD {name} differs from the pinned WAV.")
                with staged_file(audio / name) as staging:
                    staging.write_bytes(data)
    print(f"Verified AAD ratings and {len(items)} full rated WAVs; restored {len(missing)}.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--data-root", type=Path, default=HERE.parents[2] / "AffectRouteData")
    parser.add_argument("--offline", action="store_true")
    args = parser.parse_args()
    restore(args.data_root, args.offline)
