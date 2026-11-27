"""Train one shared scene adapter on the original EzAudio-L latent velocity objective."""
import argparse
import collections
import hashlib
import json
import random
import statistics
import time
import wave
from pathlib import Path

import numpy as np
import torch
import torch.nn.functional as F

from ez_lora import install_lora, load_adapter, remove_lora, save_adapter


DEFAULT_ROOT = Path("D:/AffectToolkitData/ez-route")
SECONDS = 5
RATE = 24000
SEED = 1627


@torch.no_grad()
def cache_examples(engine, root, records, digest):
    file = root / "eigenscape" / f"latents-v1-{digest[:12]}.pt"
    if file.exists():
        return torch.load(file, map_location="cpu", weights_only=True)
    windows = []
    samples = RATE * SECONDS
    torch.manual_seed(SEED)
    for index, row in enumerate(records, 1):
        path = root / "eigenscape" / row["file"]
        if hashlib.sha256(path.read_bytes()).hexdigest() != row["wav_sha256"]:
            raise ValueError(f"Checksum mismatch: {path}")
        with wave.open(str(path), "rb") as stream:
            assert (stream.getframerate(), stream.getnchannels(), stream.getsampwidth()) == (RATE, 1, 2)
            pcm = np.frombuffer(stream.readframes(stream.getnframes()), dtype="<i2").astype("float32") / 32768
        for start in range(0, len(pcm) - samples + 1, samples):
            signal = torch.from_numpy(pcm[start:start + samples].copy()).to(engine.device)
            signal = signal.unsqueeze(0) / signal.abs().amax().clamp_min(1e-5) * 0.95
            cfg = engine.params["autoencoder"]
            latent = (engine.autoencoder(audio=signal.unsqueeze(1)) + cfg["shift"]) * cfg["scale"]
            if latent.shape != (1, 128, 250):
                raise ValueError(f"Unexpected latent shape {latent.shape}")
            # Pass the clip's own 25 RMS bins through the same interpolation/dB mapping as Unity input.
            rms = signal.reshape(25, -1).square().mean(dim=-1).sqrt()
            condition = engine.curve_tensor(rms.cpu().numpy(), seconds=SECONDS)
            windows.append(dict(scene=row["scene"], split=row["split"], file=row["file"],
                                start=start // RATE, latent=latent.float().cpu(), control=condition.float().cpu()))
        print(f"Encoded {index}/{len(records)} recordings", flush=True)
    tmp = file.with_suffix(".tmp")
    torch.save(windows, tmp)
    tmp.replace(file)
    return windows


def velocity_loss(engine, item, text, generator, timestep):
    z = item["latent"].to(engine.device)
    condition = item["control"].to(engine.device)
    text_embedding, mask = text
    t = torch.tensor([timestep], device=engine.device, dtype=torch.long)
    noise = torch.randn(z.shape, device=engine.device, generator=generator)
    noisy = engine.scheduler.add_noise(z, noise, t)
    target = engine.scheduler.get_velocity(z, noise, t)
    with torch.autocast(device_type=engine.device.type, dtype=torch.bfloat16, enabled=engine.device.type == "cuda"):
        with torch.no_grad():
            x, _ = engine.unet(noisy, t, text_embedding, context_mask=mask, forward_model=False)
            skips = engine.controlnet(x, t, text_embedding, context_mask=mask, condition=condition,
                                      conditioning_scale=1.0)
        prediction = engine.unet.model(x, t, text_embedding, context_mask=mask, controlnet_skips=skips)
    return F.mse_loss(prediction.float(), target)


@torch.no_grad()
def evaluate(engine, windows, text, split):
    rows = []
    examples = [item for item in windows if item["split"] == split]
    for index, item in enumerate(examples):
        # Each recording spans six non-overlapping windows and six equally-spaced diffusion times.
        timestep = (83 + (item["start"] // SECONDS) * 167) % 1000
        seed = SEED * 13 + index + (10000 if split == "test" else 0)
        generator = torch.Generator(device=engine.device).manual_seed(seed)
        loss = velocity_loss(engine, item, text[item["scene"]], generator, timestep).item()
        if not np.isfinite(loss):
            raise ValueError(f"Nonfinite {split} objective")
        rows.append(dict(scene=item["scene"], recording=item["file"], start=item["start"],
                         t=timestep, seed=seed, mse=loss))
    groups = collections.defaultdict(list)
    for row in rows:
        groups[row["scene"]].append(row["mse"])
    return dict(mse=statistics.mean(r["mse"] for r in rows),
                by_scene={k: statistics.mean(v) for k, v in groups.items()}, windows=rows)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", type=Path, default=DEFAULT_ROOT)
    parser.add_argument("--steps", type=int, default=120)
    parser.add_argument("--learning-rate", type=float, default=0.00035)
    parser.add_argument("--validate-every", type=int, default=40)
    args = parser.parse_args()
    if min(args.steps, args.validate_every) < 1 or args.learning_rate <= 0:
        parser.error("Use positive optimization settings")
    from engine import EzAudioEngine
    root = args.root
    manifest_path = root / "eigenscape" / "manifest.json"
    raw = manifest_path.read_bytes()
    digest = hashlib.sha256(raw).hexdigest()
    records = json.loads(raw)["records"]
    prompts = json.loads(Path(__file__).with_name("scenes.json").read_text(encoding="utf-8-sig"))
    torch.manual_seed(SEED)
    rng = random.Random(SEED)
    start_time = time.monotonic()
    engine = EzAudioEngine(root)
    for module in (engine.unet, engine.controlnet, engine.autoencoder, engine.text_encoder):
        module.eval().requires_grad_(False)
    if engine.scheduler.config.prediction_type != "v_prediction":
        raise ValueError("Unexpected diffusion objective")
    text = {}
    for scene, definition in prompts.items():
        embedding, mask = engine.encode_text(definition["prompt"])
        text[scene] = (embedding.detach().clone(), mask.detach().clone())
    windows = cache_examples(engine, root, records, digest)
    counts = collections.Counter(item["split"] for item in windows)
    print(f"Base model evaluation on {dict(counts)} windows", flush=True)
    # Cache the deterministic baseline test numbers without consulting them for adapter selection.
    base_test = evaluate(engine, windows, text, "test")
    base_val = evaluate(engine, windows, text, "val")
    print(f"Base validation MSE {base_val['mse']:.6f}", flush=True)
    torch.manual_seed(SEED)
    params = install_lora(engine.unet)
    opt = torch.optim.AdamW(params, lr=args.learning_rate, weight_decay=0.01)
    noise_rng = torch.Generator(device=engine.device).manual_seed(SEED)
    best = float("inf")
    output = root / "checkpoints" / "eigenscape-lora.pt"
    history = []
    losses = []
    scene_lists = {scene: [w for w in windows if w["scene"] == scene and w["split"] == "train"]
                   for scene in sorted(prompts)}
    scene_order = list(scene_lists)
    seen = collections.Counter()
    parameter_count = sum(p.numel() for p in params)
    for i in range(args.steps):
        if i % len(scene_order) == 0:
            rng.shuffle(scene_order)
        scene = scene_order[i % len(scene_order)]
        pool = scene_lists[scene]
        if seen[scene] % len(pool) == 0:
            rng.shuffle(pool)
        item = pool[seen[scene] % len(pool)]
        seen[scene] += 1
        timestep = rng.randrange(engine.scheduler.config.num_train_timesteps)
        opt.zero_grad(set_to_none=True)
        loss = velocity_loss(engine, item, text[scene], noise_rng, timestep)
        if not torch.isfinite(loss):
            raise ValueError("Nonfinite training loss")
        loss.backward()
        grad = torch.nn.utils.clip_grad_norm_(params, max_norm=1.0, error_if_nonfinite=True)
        opt.step()
        losses.append(loss.item())
        step = i + 1
        if step % 10 == 0 or step == 1:
            print(f"Step {step}/{args.steps} last losses {statistics.mean(losses[-10:]):.6f} grad {grad.item():.5f}",
                  flush=True)
        if step % args.validate_every == 0 or step == args.steps:
            score = evaluate(engine, windows, text, "val")
            history.append(dict(step=step, val_mse=score["mse"], by_scene=score["by_scene"]))
            print(f"Step {step} validation MSE {score['mse']:.6f}", flush=True)
            if score["mse"] < best:
                best = score["mse"]
                save_adapter(engine.unet, output, {"step": step, "base": "EzAudio-L", "dataset_sha256": digest,
                                                   "trainable_parameters": parameter_count,
                                                   "validation_mse": best, "seed": SEED})
    info = load_adapter(engine.unet, output)
    final_val = evaluate(engine, windows, text, "val")
    final_test = evaluate(engine, windows, text, "test")
    remove_lora(engine.unet)
    report = dict(
        objective="EzAudio-L conditioned latent v-prediction MSE", seed=SEED,
        data_source="https://zenodo.org/records/2628463", dataset_manifest_sha256=digest,
        locations=dict(collections.Counter(r["split"] for r in records)), examples=dict(counts),
        window_seconds=SECONDS, seen_train_examples=dict(seen), optimizer="AdamW", batch_size=1,
        learning_rate=args.learning_rate, planned_steps=args.steps, selection="lowest validation MSE among learned checkpoints",
        selected_checkpoint=info, checkpoint_sha256=hashlib.sha256(output.read_bytes()).hexdigest(),
        baseline_validation=base_val, validation=final_val, baseline_test=base_test, test=final_test,
        training_loss=losses, validation_history=history, device=torch.cuda.get_device_name(),
        peak_gpu_bytes=torch.cuda.max_memory_allocated(), elapsed_seconds=round(time.monotonic()-start_time, 1),
    )
    report_file = output.parent / "eigenscape-training.json"
    report_file.write_text(json.dumps(report, indent=2), encoding="utf-8")
    print(f"Finished step {info['step']} test MSE {base_test['mse']:.6f} -> {final_test['mse']:.6f}", flush=True)


if __name__ == "__main__":
    main()
