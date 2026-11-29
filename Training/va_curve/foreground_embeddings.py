"""Extract frozen CLAP embeddings from a foreground audio manifest."""

import argparse
import csv
import hashlib
import math
import os
import tempfile
from pathlib import Path

import numpy as np
from scipy.signal import resample_poly


MODEL_ID = "laion/clap-htsat-unfused"
MODEL_REVISION = "8fa0f1c6d0433df6e97c127f64b2a1d6c0dcda8a"
CHECKPOINT_SHA256 = {
    "config.json": "9efb9557bc804f2ca6e394486af2e45dfed0b18554909735a99c6220b84e4288",
    "preprocessor_config.json": "9739f58296aa6f9ac18008fd0150fb2649bc554985fbde86d0a4041c882ac753",
    "pytorch_model.bin": "1cd3c601bc4afe0fa87be3de4c13dd2cfadd249fac1e29acf74a9b296c3219bb",
}
PROCESSING = "mono48k-rms0.1-peak0.98-window10s-durationweighted-v1"
SAMPLE_RATE = 48_000
WINDOW = 10 * SAMPLE_RATE
DIMENSIONS = 512


def read_manifest(path):
    """Return unique clip IDs and resolved local audio paths."""
    clips = {}
    with path.open(encoding="utf-8-sig", newline="") as handle:
        reader = csv.DictReader(handle)
        if not {"clip_id", "audio_path"}.issubset(reader.fieldnames or []):
            raise ValueError("Manifest requires clip_id and audio_path columns.")
        for row in reader:
            clip_id = (row["clip_id"] or "").strip()
            source = (row["audio_path"] or "").strip()
            if not clip_id or not source or clip_id in clips:
                raise ValueError(f"Missing path, missing ID, or duplicate clip ID at row {reader.line_num}.")
            audio_path = (path.parent / source).resolve()
            if not audio_path.is_file():
                raise ValueError(f"Missing audio for {clip_id}: {audio_path}")
            clips[clip_id] = audio_path
    if not clips:
        raise ValueError("Manifest contains no clips.")
    return clips


def audio_windows(path, soundfile):
    """Decode and normalize a clip, then cover its full duration with fixed windows."""
    samples, rate = soundfile.read(path, dtype="float32", always_2d=True)
    if not len(samples) or not np.isfinite(samples).all():
        raise ValueError(f"Empty or invalid audio: {path}")
    mono = samples.mean(axis=1)
    if rate != SAMPLE_RATE:
        factor = math.gcd(rate, SAMPLE_RATE)
        mono = resample_poly(mono, SAMPLE_RATE // factor, rate // factor)
    rms = float(np.sqrt(np.mean(mono ** 2, dtype=np.float64)))
    peak = float(np.max(np.abs(mono)))
    if rms < 1e-7:
        raise ValueError(f"Effectively silent audio after downmixing: {path}")
    mono = np.asarray(mono * min(.1 / rms, .98 / peak), dtype=np.float32)
    return [mono[start:start + WINDOW] for start in range(0, len(mono), WINDOW)]


def unit_normalize(vectors):
    norms = np.linalg.norm(vectors, axis=-1, keepdims=True)
    if np.any(norms <= 0) or not np.isfinite(norms).all():
        raise ValueError("CLAP returned an empty or invalid embedding.")
    return vectors / norms


class ClapEncoder:
    def __init__(self, device, model_dir, local_files_only):
        import soundfile
        import torch
        from transformers import ClapAudioModelWithProjection, ClapFeatureExtractor

        if device == "auto":
            device = "cuda" if torch.cuda.is_available() else "cpu"
        self.device = torch.device(device)
        self.torch = torch
        self.soundfile = soundfile
        if self.device.type == "cpu":
            torch.set_num_threads(max(1, min(8, os.cpu_count() or 1)))
        torch.backends.cudnn.benchmark = False
        source = str(model_dir.resolve()) if model_dir else MODEL_ID
        options = {"local_files_only": bool(model_dir or local_files_only)}
        if model_dir:
            for filename, sha256 in CHECKPOINT_SHA256.items():
                with (model_dir / filename).open("rb") as checkpoint:
                    if hashlib.file_digest(checkpoint, "sha256").hexdigest() != sha256:
                        raise ValueError(f"Local CLAP file {filename} does not match the pinned checkpoint.")
        else:
            options["revision"] = MODEL_REVISION
        self.processor = ClapFeatureExtractor.from_pretrained(source, **options)
        self.model = ClapAudioModelWithProjection.from_pretrained(
            source, weights_only=True, use_safetensors=False, **options
        ).eval().to(self.device)

    def encode(self, windows, batch_size):
        output = []
        for start in range(0, len(windows), batch_size):
            inputs = self.processor(
                windows[start:start + batch_size],
                sampling_rate=SAMPLE_RATE,
                padding="repeatpad",
                truncation="rand_trunc",  # All input windows already fit; no random crop is taken.
                return_tensors="pt",
            ).to(self.device)
            with self.torch.inference_mode():
                embeddings = self.model(**inputs).audio_embeds.cpu().numpy()
            output.append(embeddings)
        return unit_normalize(np.concatenate(output).astype(np.float32))


def _file_cache_key(path):
    with path.open("rb") as handle:
        content = hashlib.file_digest(handle, "sha256").hexdigest()
    identifier = f"{MODEL_ID}:{MODEL_REVISION}:{PROCESSING}:{content}"
    return hashlib.sha256(identifier.encode()).hexdigest()


def _write_atomic(path, write):
    path.parent.mkdir(parents=True, exist_ok=True)
    temporary = None
    try:
        with tempfile.NamedTemporaryFile(dir=path.parent, delete=False) as handle:
            temporary = Path(handle.name)
            write(handle)
        temporary.replace(path)
    finally:
        if temporary is not None:
            temporary.unlink(missing_ok=True)


def _cached_embedding(path):
    if path is None or not path.is_file():
        return None
    vector = np.load(path, allow_pickle=False)
    if vector.shape != (DIMENSIONS,) or not np.isfinite(vector).all() or not np.isclose(np.linalg.norm(vector), 1., atol=1e-3):
        raise ValueError(f"Invalid cached embedding: {path}")
    return vector


def extract(clips, cache_dir, batch_size, make_encoder):
    keys = {clip_id: _file_cache_key(path) for clip_id, path in clips.items()}
    unique = {keys[clip_id]: path for clip_id, path in clips.items()}
    results, pending = {}, []
    encoder = None
    for key, path in unique.items():
        cache_path = cache_dir / f"{key}.npy" if cache_dir else None
        vector = _cached_embedding(cache_path)
        if vector is None:
            pending.append((key, path, cache_path))
        else:
            results[key] = vector

    for index in range(0, len(pending), batch_size):
        if encoder is None:
            encoder = make_encoder()
            print(f"Extracting {len(pending)} uncached CLAP clips on {encoder.device}.", flush=True)
        group = pending[index:index + batch_size]
        windows = [audio_windows(path, encoder.soundfile) for _, path, _ in group]
        encoded = encoder.encode([window for group_windows in windows for window in group_windows], batch_size)
        offset = 0
        for (key, _, cache_path), clip_windows in zip(group, windows, strict=True):
            count = len(clip_windows)
            parts = encoded[offset:offset + count]
            vector = unit_normalize(np.average(parts, axis=0, weights=[len(w) for w in clip_windows])).astype(np.float32)
            results[key] = vector
            if cache_path is not None:
                _write_atomic(cache_path, lambda handle: np.save(handle, vector, allow_pickle=False))
            offset += count
        done = index + len(group)
        if done == len(pending) or (done // batch_size) % 5 == 0:
            print(f"Embedded {done}/{len(pending)} uncached clips.", flush=True)
    return np.stack([results[keys[clip_id]] for clip_id in clips])


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--manifest", type=Path, required=True, help="CSV with clip_id and audio_path columns")
    parser.add_argument("--output", type=Path, required=True, help="Destination .npz embedding file")
    parser.add_argument("--model-dir", type=Path, help="Local copy of the pinned CLAP checkpoint")
    parser.add_argument("--cache-dir", type=Path, help="Save each clip's embedding by audio-content hash")
    parser.add_argument("--device", choices=("auto", "cpu", "cuda"), default="auto")
    parser.add_argument("--batch-size", type=int, default=4)
    parser.add_argument("--local-files-only", action="store_true")
    args = parser.parse_args()
    if args.batch_size <= 0 or args.output.suffix.lower() != ".npz":
        parser.error("Specify a positive batch size and an .npz output path.")
    clips = read_manifest(args.manifest)
    if args.output.resolve() in {args.manifest.resolve(), *clips.values()}:
        parser.error("The output must be separate from the manifest and its audio files.")
    embeddings = extract(
        clips, args.cache_dir, args.batch_size,
        lambda: ClapEncoder(args.device, args.model_dir, args.local_files_only),
    )
    _write_atomic(args.output, lambda handle: np.savez_compressed(
        handle, clip_ids=np.asarray(list(clips)), embeddings=embeddings,
        model_id=MODEL_ID, revision=MODEL_REVISION, preprocessing=PROCESSING,
    ))
    print(f"Wrote {len(clips)} embeddings ({embeddings.shape[1]} dimensions) to {args.output}")


if __name__ == "__main__":
    main()
