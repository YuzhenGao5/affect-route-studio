"""Adapt the existing scene LoRA to isolated named ESC-50 classes with energy conditioning."""
import argparse
import csv
import hashlib
import io
import json
import random
import statistics
import time
from collections import Counter, defaultdict
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
from urllib.request import Request, urlopen

import numpy as np
import torch
from scipy.io import wavfile
from scipy.signal import resample_poly

from engine import EzAudioEngine
from ez_lora import adapter_modules, load_adapter, save_adapter
from runtime import DEFAULT_ROOT, HERE, sha256_file
from train_eigenscape import velocity_loss


REVISION = "33c8ce9eb2cf0b1c2f8bcf322eb349b6be34dbb6"
SEED = 73219
ORIGIN = "https://github.com/karolpiczak/ESC-50"
RAW = f"https://raw.githubusercontent.com/karolpiczak/ESC-50/{REVISION}"


def retrieve(url):
    for attempt in range(4):
        try:
            request = Request(url, headers={"User-Agent": "Affect-Route-Solo-Audio"})
            with urlopen(request, timeout=65) as stream:
                return stream.read()
        except OSError:
            if attempt == 3:
                raise
            time.sleep(1.5**attempt)


def official_subset(known_cache, workspace, labels):
    workspace.mkdir(parents=True, exist_ok=True)
    tree_file = workspace / "tree.json"
    if not tree_file.is_file():
        tree_file.write_bytes(retrieve(f"https://api.github.com/repos/karolpiczak/ESC-50/git/trees/{REVISION}?recursive=1"))
    tree = json.loads(tree_file.read_bytes())
    if tree["sha"] != REVISION or tree["truncated"]:
        raise ValueError("Invalid official release tree")
    blobs = {r["path"]: r["sha"] for r in tree["tree"] if r["type"] == "blob"}

    def verified(relative):
        expected = blobs[relative]
        for target in (known_cache / relative, workspace / relative):
            if target.is_file():
                data = target.read_bytes()
                if hashlib.sha1(f"blob {len(data)}\0".encode() + data).hexdigest() == expected:
                    return target
        data = retrieve(f"{RAW}/{relative}")
        if hashlib.sha1(f"blob {len(data)}\0".encode() + data).hexdigest() != expected:
            raise ValueError(f"Git blob mismatch: {relative}")
        target = workspace / relative
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_bytes(data)
        return target

    meta = verified("meta/esc50.csv")
    groups = defaultdict(list)
    for row in csv.DictReader(io.StringIO(meta.read_text(encoding="utf-8-sig"))):
        if row["category"] in labels:
            split = {"4": "val", "5": "test"}.get(row["fold"], "train")
            groups[row["category"], split].append(row)
    # Select by fixed hash without peeking at audio, prefer distinct Freesound recordings.
    rows = []
    for label in sorted(labels):
        for split, count in (("train", 16), ("val", 4), ("test", 4)):
            order = sorted(groups[label, split], key=lambda r: hashlib.sha256(
                f"{SEED}/{r['filename']}".encode()).digest())
            ids = set()
            distinct, extra = [], []
            for row in order:
                (extra if row["src_file"] in ids else distinct).append(row)
                ids.add(row["src_file"])
            selected = (distinct + extra)[:count]
            if len(selected) != count:
                raise ValueError(f"Insufficient data for {label}/{split}")
            for r in selected:
                rows.append({"class": label, "split": split, "file": r["filename"],
                             "fold": int(r["fold"]), "freesound_id": r["src_file"],
                             "git_blob_sha1": blobs["audio/" + r["filename"]]})
    split_ids = [{r["freesound_id"] for r in rows if r["split"] == s} for s in ("train","val","test")]
    if any(split_ids[i] & split_ids[j] for i,j in ((0,1),(0,2),(1,2))):
        raise ValueError("Underlying Freesound recordings overlap across data splits")
    with ThreadPoolExecutor(max_workers=8) as pool:
        files = list(pool.map(verified, ["audio/" + r["file"] for r in rows]))
    return rows, files


@torch.no_grad()
def encode(engine, rows, files):
    clips = []
    scale = engine.params["autoencoder"]["scale"]
    shift = engine.params["autoencoder"]["shift"]
    for row, path in zip(rows, files, strict=True):
        rate, samples = wavfile.read(path)
        if rate != 44100 or samples.ndim != 1 or len(samples) != 5*rate or samples.dtype != np.int16:
            raise ValueError(f"Invalid ESC-50 sample {path}")
        floating = resample_poly(samples.astype(np.float32)/32768, 80, 147)
        if np.max(abs(floating)) < 1e-6:
            raise ValueError(f"Silent clip {path}")
        pcm = torch.from_numpy(floating).to(engine.device)[None, None, :]
        pcm = .95 * pcm / pcm.abs().amax()
        # Use the posterior mean to make the comparison independent of encoder sampling noise.
        mean, _ = engine.autoencoder.ae.encoder(pcm).chunk(2, dim=1)
        contour = pcm.reshape(25, -1).square().mean(dim=1).sqrt().cpu().numpy()
        clips.append({"scene": row["class"], "split": row["split"], "file": row["file"],
                      "latent": ((mean + shift) * scale).cpu(), "control": engine.curve_tensor(contour).cpu()})
    return clips


@torch.no_grad()
def measure(engine, clips, embeddings, split):
    values = defaultdict(list)
    measured = []
    for i, clip in enumerate(clips):
        if clip["split"] != split:
            continue
        key = clip["scene"]
        # Stratified fixed timesteps shared between baseline and tuned model.
        step = (90, 340, 590, 840)[len(values[key]) % 4]
        generator = torch.Generator(device=engine.device).manual_seed(SEED + i)
        loss = velocity_loss(engine, clip, embeddings[key], generator, step).item()
        if not np.isfinite(loss):
            raise ValueError("Nonfinite held-out objective")
        values[key].append(loss)
        measured.append({"file": clip["file"], "class": key, "timestep": step, "mse": loss})
    return {"mse": statistics.mean(row["mse"] for row in measured),
            "by_class": {k: statistics.mean(v) for k,v in values.items()}, "clips": measured}


def train(args):
    catalog_file = HERE / "solo-training-sources.json"
    catalog = json.loads(catalog_file.read_bytes())
    prompts = {o["id"]: o["prompt"] for options in catalog.values() for o in options}
    rows, files = official_subset(args.esc_cache, args.root/"solo-data", prompts)
    print(f"Verified {len(rows)} official ESC-50 blobs", flush=True)
    initial = HERE / "checkpoints/eigenscape-lora.pt"
    if not initial.is_file():
        initial = args.root / "checkpoints/eigenscape-lora.pt"
    rng = random.Random(SEED)
    torch.manual_seed(SEED)
    started = time.monotonic()
    engine = EzAudioEngine(args.root, initial)
    if engine.scheduler.config.prediction_type != "v_prediction":
        raise ValueError("Unexpected scheduler")
    frozen = (engine.unet, engine.controlnet, engine.autoencoder, engine.text_encoder)
    for module in frozen:
        module.eval().requires_grad_(False)
    params = []
    for proj in adapter_modules(engine.unet).values():
        for matrix in (proj.up, proj.down):
            matrix.requires_grad_(True)
            params.extend(matrix.parameters())
    if not params:
        raise ValueError("No trainable adapter weights")
    embeddings = {k: engine.encode_text(v) for k,v in prompts.items()}
    clips = encode(engine, rows, files)
    by_class = {k: [c for c in clips if c["scene"] == k and c["split"] == "train"] for k in prompts}
    print("Starting validation against unchanged EigenScape adapter", flush=True)
    baseline_val = measure(engine, clips, embeddings, "val")
    baseline_test = measure(engine, clips, embeddings, "test")
    opt = torch.optim.AdamW(params, lr=args.lr, weight_decay=.01)
    count = sum(p.numel() for p in params)
    generator = torch.Generator(device=engine.device).manual_seed(SEED)
    seen = Counter()
    history, losses = [], []
    best = float("inf")
    name_order = sorted(prompts)
    output = args.output
    output.parent.mkdir(exist_ok=True, parents=True)
    manifest_sha = hashlib.sha256(json.dumps(rows,sort_keys=True).encode()).hexdigest()
    for i in range(args.steps):
        if i % len(name_order) == 0:
            rng.shuffle(name_order)
        label = name_order[i % len(name_order)]
        pool = by_class[label]
        idx = seen[label] % len(pool)
        if idx == 0:
            rng.shuffle(pool)
        seen[label] += 1
        opt.zero_grad(set_to_none=True)
        loss = velocity_loss(engine, pool[idx], embeddings[label], generator, rng.randrange(1000))
        if not torch.isfinite(loss):
            raise ValueError("Nonfinite training loss")
        loss.backward()
        torch.nn.utils.clip_grad_norm_(params, max_norm=1., error_if_nonfinite=True)
        opt.step()
        losses.append(loss.item())
        step = i + 1
        if step == 1 or step % 10 == 0:
            print(f"Step {step}/{args.steps} MSE {statistics.mean(losses[-10:]):.5f}", flush=True)
        if step % 40 == 0 or step == args.steps:
            result = measure(engine, clips, embeddings, "val")
            history.append({"step": step,"val_mse": result["mse"]})
            if result["mse"] < best:
                best = result["mse"]
                save_adapter(engine.unet, output, {"step":step, "base":"EzAudio-L",
                    "parent_sha256":sha256_file(initial), "training_manifest_sha256":manifest_sha,
                    "catalog_sha256":sha256_file(catalog_file),"classes":sorted(prompts),
                    "trainable_parameters":count,"validation_mse":best,"seed":SEED})
            print(f"Validation after {step}: {result['mse']:.6f}", flush=True)
    selection = load_adapter(engine.unet, output)
    report = {
        "objective":"Energy-conditioned latent diffusion v-prediction MSE; positive single-event text labels.",
        "base":"EzAudio-L with prior EigenScape LoRA", "base_sha256":sha256_file(initial),
        "catalog_sha256":sha256_file(catalog_file), "checkpoint_sha256":sha256_file(output),
        "training_data":"ESC-50 (Karol J. Piczak); each clip carries one annotated event class. Class labels do not guarantee isolation.",
        "revision":REVISION,"repository":ORIGIN,
        "dataset_license":"ESC-50 collection CC BY-NC 3.0. Refer to the dataset's original per-file credits/terms.",
        "release_credits":f"{ORIGIN}/blob/{REVISION}/README.md#license",
        "examples":dict(Counter(r["split"] for r in rows)), "grouping":"Freesound source ID separated across splits. Training folds 1–3, validation fold 4, test fold 5.",
        "training_manifest_sha256":manifest_sha,"manifest":rows,"steps":args.steps,"seed":SEED,
        "seen_train_updates_by_class":dict(seen), "optimizer":"AdamW", "lr":args.lr,"batch_size":1,
        "losses":losses,"history":history,"selected_checkpoint":selection,
        "parent_validation":baseline_val,"parent_test":baseline_test,"validation":measure(engine,clips,embeddings,"val"),
        "test":measure(engine,clips,embeddings,"test"), "gpu":torch.cuda.get_device_name(),
        "elapsed_seconds":round(time.monotonic()-started,2),
        "scope":"Denoising metrics compare matched noise and timesteps. No source-recognition, separation, or human affect scores are inferred.",
    }
    args.report.parent.mkdir(exist_ok=True, parents=True)
    tmp = args.report.with_suffix(".json.tmp")
    tmp.write_text(json.dumps(report,indent=2,allow_nan=False),encoding="utf-8")
    tmp.replace(args.report)
    print(f"Finished step {selection['step']} test {baseline_test['mse']:.6f} -> {report['test']['mse']:.6f}", flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", type=Path, default=DEFAULT_ROOT)
    parser.add_argument("--esc-cache", type=Path, default=Path("D:/AffectToolkitData/coast"))
    parser.add_argument("--output", type=Path, default=HERE/"checkpoints/solo-lora.pt")
    parser.add_argument("--report", type=Path, default=HERE/"solo-training-report.json")
    parser.add_argument("--steps", type=int, default=160)
    parser.add_argument("--lr", type=float, default=.00022)
    args = parser.parse_args()
    if args.steps < 1 or args.lr <= 0:
        parser.error("Use positive training settings")
    train(args)
