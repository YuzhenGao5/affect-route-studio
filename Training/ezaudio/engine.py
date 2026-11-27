"""Scene-conditioned EzAudio-L, driven by the energy curve of a VA reference."""
import copy
from functools import lru_cache
import json
from pathlib import Path
import struct
import sys

import numpy as np
import torch
from torch import nn
import yaml


def restore(module, checkpoint, device, dtype):
    state = torch.load(checkpoint, map_location="cpu", mmap=True, weights_only=True)["model"]
    module.load_state_dict(state, strict=True, assign=True)
    return module.to(device=device, dtype=dtype).eval().requires_grad_(False)


def load_text_encoder(folder):
    """Read only encoder weights from Google's combined encoder/decoder file."""
    from transformers import T5Config, T5EncoderModel

    config = T5Config.from_pretrained(folder, local_files_only=True)
    with torch.device("meta"):
        model = T5EncoderModel(config)
    weights = {}
    with (folder / "model.safetensors").open("rb") as source:
        header_len = struct.unpack("<Q", source.read(8))[0]
        header = json.loads(source.read(header_len))
        offset = source.tell()
        for key, entry in header.items():
            if key != "shared.weight" and not key.startswith("encoder."):
                continue
            if entry["dtype"] != "F32":
                raise ValueError(f"Unexpected tensor format for {key}")
            first, last = entry["data_offsets"]
            source.seek(offset + first)
            buffer = bytearray(last - first)
            if source.readinto(buffer) != len(buffer):
                raise EOFError(key)
            weights[key] = torch.frombuffer(buffer, dtype=torch.float32).reshape(entry["shape"]).to(torch.bfloat16)
    weights["encoder.embed_tokens.weight"] = weights["shared.weight"]
    model.load_state_dict(weights, strict=True, assign=True)
    return model.eval().requires_grad_(False)


class Codec(nn.Module):
    """Encoder/decoder for the q_first Stable VAE shipped with EzAudio-L."""
    def __init__(self, ae):
        super().__init__()
        self.ae = ae

    @torch.no_grad()
    def forward(self, audio=None, embedding=None):
        if (audio is None) == (embedding is None):
            raise ValueError("Supply either audio or an embedding")
        if audio is not None:
            return self.ae.bottleneck.encode(self.ae.encoder(audio.float()))
        return self.ae.decoder(embedding.float())


class EzAudioEngine:
    sample_rate = 24000

    def __init__(self, root, adapter_path=None):
        from diffusers import DDIMScheduler
        from transformers import T5Tokenizer

        root = Path(root).resolve()
        upstream = root / "EzAudio"
        if not (upstream / "src/models/controlnet.py").is_file():
            raise FileNotFoundError(f"Missing EzAudio sources at {upstream}")
        sys.path.insert(0, str(upstream))
        from src.models.conditioners import MaskDiT
        from src.models.controlnet import DiTControlNet
        from src.modules.stable_vae.models.autoencoders import create_autoencoder_from_config

        self.params = yaml.safe_load((upstream / "ckpts/controlnet/energy_l.yml").read_text())
        self.device = torch.device("cuda" if torch.cuda.is_available() else "cpu")
        self.dtype = torch.bfloat16 if self.device.type == "cuda" else torch.float32
        torch.set_num_threads(min(torch.get_num_threads(), 6))
        weights = root / "weights"
        self.tokenizer = T5Tokenizer.from_pretrained(weights / "flan", local_files_only=True)
        self.text_encoder = load_text_encoder(weights / "flan")
        with torch.device("meta"):
            unet = MaskDiT(**self.params["model"])
            controlnet = DiTControlNet(**copy.deepcopy({**self.params["model"], **self.params["controlnet"]}))
        self.unet = restore(unet, weights / "dit.pt", self.device, self.dtype)
        self.controlnet = restore(controlnet, weights / "control.pt", self.device, self.dtype)
        vae = create_autoencoder_from_config(json.loads((upstream / "ckpts/vae/config.json").read_text()))
        source = torch.load(weights / "vae.pt", map_location="cpu", mmap=True, weights_only=True)["state_dict"]
        vae.load_state_dict({k.removeprefix("autoencoder."): v for k, v in source.items() if k.startswith("autoencoder.")})
        self.autoencoder = Codec(vae).to(self.device).eval().requires_grad_(False)
        self.scheduler = DDIMScheduler(**self.params["diff"])
        self.noise_scheduler = self.scheduler
        self.adapter = None
        self.set_adapter(adapter_path)

    def set_adapter(self, path_or_none):
        path = Path(path_or_none).resolve() if path_or_none is not None else None
        if path == self.adapter:
            return
        from ez_lora import load_adapter, remove_lora
        if self.adapter is not None:
            remove_lora(self.unet)
            self.adapter = None
        if path is not None:
            try:
                load_adapter(self.unet, path)
            except Exception:
                remove_lora(self.unet)
                raise
            self.unet.eval()
            self.adapter = path

    @lru_cache(maxsize=32)
    @torch.no_grad()
    def encode_text(self, prompt):
        inputs = self.tokenizer(prompt, max_length=self.params["text_encoder"]["max_length"],
                                padding="max_length", truncation=True, return_tensors="pt")
        mask = inputs.attention_mask.bool()
        context = self.text_encoder(input_ids=inputs.input_ids, attention_mask=mask).last_hidden_state
        return context.to(device=self.device, dtype=self.dtype), mask.to(self.device)

    def curve_tensor(self, envelope25, seconds=5):
        rms = np.asarray(envelope25, dtype=np.float64)
        if rms.shape != (25,) or not np.isfinite(rms).all() or rms.min() < 0 or rms.max() <= 0:
            raise ValueError("Expected 25 finite, nonnegative relative RMS values with a nonzero peak")
        frames = round(seconds * self.sample_rate / self.params["conditioner"]["hop_size"])
        if not 2 <= frames <= 1000 or frames % 2:
            raise ValueError("Duration must be representable at 50 Hz and within 10 s")
        source_times = (np.arange(len(rms)) + .5) / len(rms)
        target_times = (np.arange(frames) + .5) / frames
        rms = np.interp(target_times, source_times, rms / rms.max())
        db_floor = self.params["conditioner"]["min_db"]
        db = 20 * np.log10(np.maximum(rms, 10 ** (db_floor / 20)))
        condition = ((db - db_floor) / -db_floor).astype("float32")
        return torch.from_numpy(condition).reshape(1, 1, -1).to(self.device)

    @torch.no_grad()
    def render(self, prompt, envelope25, seed, seconds=5, steps=35):
        if not 1 <= steps <= self.scheduler.config.num_train_timesteps:
            raise ValueError("Invalid number of DDIM steps")
        condition = self.curve_tensor(envelope25, seconds).expand(2, -1, -1)
        generator = torch.Generator(device=self.device).manual_seed(seed)
        shape = (1, self.params["model"]["out_chans"], condition.shape[-1] // 2)
        latent = torch.randn(shape, generator=generator, device=self.device, dtype=torch.float32)
        self.scheduler.set_timesteps(steps, device=self.device)
        latent = self.denoise(prompt, condition, latent, self.scheduler.timesteps, generator, guidance=3.5, eta=1)
        return self.decode(latent, round(seconds * self.sample_rate))

    def denoise(self, prompt, condition, latent, timesteps, generator, guidance, eta):
        conditional, conditional_mask = self.encode_text(prompt)
        unconditional, unconditional_mask = self.encode_text("")
        context = torch.cat([conditional, unconditional])
        mask = torch.cat([conditional_mask, unconditional_mask])
        for step in timesteps:
            batch = self.scheduler.scale_model_input(latent, step).expand(2, -1, -1)
            with torch.autocast(self.device.type, dtype=self.dtype, enabled=self.device.type == "cuda"):
                x, _ = self.unet(batch, step, context, context_mask=mask, forward_model=False)
                skips = self.controlnet(x, step, context, context_mask=mask, condition=condition)
                output = self.unet.model(x, step, context, context_mask=mask, controlnet_skips=skips)
            guided, unguided = output.float().chunk(2)
            prediction = unguided + guidance * (guided - unguided)
            latent = self.scheduler.step(prediction, step, latent, eta=eta, generator=generator).prev_sample
        return latent

    @torch.no_grad()
    def render_solo(self, prompt, envelope, seed, seconds, timbre=None, prefix_audio=None):
        """Generate a route; a two-second generated audition may condition its first tile."""
        latent_rate = self.params["autoencoder"]["latent_sr"]
        if type(seconds) is not int or not 1 <= seconds <= 180:
            raise ValueError("Expected a solo duration of 1–180 whole seconds")
        contour = np.asarray(envelope, dtype=np.float64)
        total_frames = seconds * latent_rate
        if contour.shape != (total_frames,) or not np.isfinite(contour).all() or np.any((contour < 0) | (contour > 1)):
            raise ValueError("Expected one finite absolute energy value in [0, 1] per latent frame")
        hop = self.params["conditioner"]["hop_size"]
        if latent_rate != 50 or self.sample_rate != 2 * hop * latent_rate:
            raise ValueError("Expected a 50 Hz latent rate and two energy frames per latent frame")

        # Interpolate the entire route once. Fixed dBFS scaling keeps the same VA
        # energy at the same control level in every tile, including quiet endings.
        times = (np.arange(total_frames) + .5) / latent_rate
        control_times = (np.arange(total_frames * 2) + .5) / (2 * latent_rate)
        absolute_rms = np.interp(control_times, times, contour)
        floor_db = self.params["conditioner"]["min_db"]
        db = 20 * np.log10(np.maximum(absolute_rms, 10 ** (floor_db / 20)))
        route_control = torch.from_numpy(((db - floor_db) / -floor_db).astype(np.float32)).to(self.device)
        route_timbre = None
        if timbre is not None:
            brightness = np.asarray(timbre, dtype=np.float32)
            if (brightness.shape != (total_frames,) or not np.isfinite(brightness).all()
                    or np.any((brightness < 0) | (brightness > 1))):
                raise ValueError("Expected one finite timbre value in [0, 1] per latent frame")
            route_timbre = torch.from_numpy(brightness).to(self.device)
        prompts = [prompt, ""] if timbre is None else [
            f"{prompt} Mellow, rounded timbre.", f"{prompt} Bright, crisp timbre.", ""]
        embeddings, attention_masks = zip(*(self.encode_text(text) for text in prompts))
        context = torch.cat(embeddings)
        attention_mask = torch.cat(attention_masks)
        samples_per_frame = self.sample_rate // latent_rate
        generator = torch.Generator(device=self.device).manual_seed(int(seed) % 2**32)
        tile_frames = 8 * latent_rate
        overlap_frames = 2 * latent_rate
        known_prefix = None
        preroll_frames = 0
        if prefix_audio is not None:
            prefix = np.asarray(prefix_audio, dtype=np.float32)
            if prefix.shape != (2 * self.sample_rate,) or not np.isfinite(prefix).all():
                raise ValueError("Expected two seconds of finite mono generated audio at 24 kHz")
            preroll_frames = overlap_frames
            normalized = prefix * (.95 / max(.05, float(np.max(np.abs(prefix)))))
            waveform = torch.from_numpy(normalized).to(self.device)[None, None, :]
            mean, _ = self.autoencoder.ae.encoder(waveform).chunk(2, dim=1)
            cfg = self.params["autoencoder"]
            known_prefix = (mean + cfg["shift"]) * cfg["scale"]
            if known_prefix.shape != (1, self.params["model"]["out_chans"], preroll_frames):
                raise ValueError("Generated audition did not encode to the expected latent dimensions")
            total_frames += preroll_frames
            route_control = torch.cat([route_control[:1].expand(2 * preroll_frames), route_control])
            if route_timbre is not None:
                route_timbre = torch.cat([route_timbre[:1].expand(preroll_frames), route_timbre])
        output = np.empty(total_frames * samples_per_frame, dtype=np.float32)
        start = 0
        # Use the interior of the shared two seconds for the complementary
        # crossfade. Neither decoder edge is audible in the shared interval.
        overlap_samples = overlap_frames * samples_per_frame
        ramp = np.clip((np.arange(overlap_samples) + .5) / overlap_samples * 2 - .5, 0, 1)
        incoming = np.sin(ramp * np.pi / 2).astype(np.float32) ** 2
        while start < total_frames:
            end = min(start + tile_frames, total_frames)
            length = end - start
            shape = (1, self.params["model"]["out_chans"], length)
            noise = torch.randn(shape, generator=generator, device=self.device, dtype=torch.float32)
            condition = route_control[2*start:2*end].reshape(1, 1, -1)
            tile_timbre = None if route_timbre is None else route_timbre[start:end].reshape(1, 1, -1)
            latent = self._denoise_solo_tile(noise, condition, context, attention_mask,
                                             known_prefix, tile_timbre, generator)
            if known_prefix is not None:
                latent[:, :, :overlap_frames] = known_prefix
            audio = self.decode(latent, length * samples_per_frame)
            left, right = start * samples_per_frame, end * samples_per_frame
            if start > 0:
                audio[:overlap_samples] = (output[left:left+overlap_samples] * (1-incoming)
                                           + audio[:overlap_samples] * incoming)
            output[left:right] = audio
            if end == total_frames:
                break
            known_prefix = latent[:, :, -overlap_frames:].clone()
            start = end - overlap_frames
        return output[preroll_frames*samples_per_frame:]

    def _denoise_solo_tile(self, latent, condition, context, attention_mask, known_prefix, timbre, generator):
        branches = context.shape[0]
        condition = condition.expand(branches, -1, -1)
        ground_truth = None
        unknown = None
        if known_prefix is not None:
            # MaskDiT writes its mask token into unknown entries in-place. Each
            # condition owns its storage; the previous clean samples remain intact.
            ground_truth = latent.new_zeros((branches, latent.shape[1], latent.shape[2]),
                                            dtype=self.unet.mask_embed.dtype)
            unknown = torch.ones_like(ground_truth, dtype=torch.bool)
            prefix_frames = known_prefix.shape[-1]
            ground_truth[:, :, :prefix_frames] = known_prefix
            unknown[:, :, :prefix_frames] = False
        self.scheduler.set_timesteps(35, device=self.device)
        for step in self.scheduler.timesteps:
            batch = self.scheduler.scale_model_input(latent, step).expand(branches, -1, -1)
            with torch.autocast(self.device.type, dtype=self.dtype, enabled=self.device.type == "cuda"):
                x, _ = self.unet(batch, step, context, context_mask=attention_mask, gt=ground_truth,
                                 mae_mask_infer=unknown, forward_model=False)
                skips = self.controlnet(x, step, context, context_mask=attention_mask, condition=condition)
                output = self.unet.model(x, step, context, context_mask=attention_mask, controlnet_skips=skips)
            predictions = output.float().split(1)
            if timbre is None:
                conditional, unconditional = predictions
            else:
                mellow, bright, unconditional = predictions
                # Both text conditions describe the same source. Interpolate their
                # conditional velocities separately at each 20 ms latent frame.
                conditional = torch.lerp(mellow, bright, timbre)
            velocity = unconditional + 3.5 * (conditional - unconditional)
            latent = self.scheduler.step(velocity, step, latent, eta=1., generator=generator).prev_sample
        return latent

    def decode(self, latent, samples):
        cfg = self.params["autoencoder"]
        audio = self.autoencoder(embedding=latent / cfg["scale"] - cfg["shift"])
        result = audio[0, 0, :samples].float().cpu().numpy()
        if len(result) != samples or not np.isfinite(result).all():
            raise ValueError("Invalid audio returned by EzAudio")
        return result

    @torch.no_grad()
    def edit_field_audio(self, prompt, source, reference_envelope, seed):
        """Return matched codec reconstruction and low-noise diffusion edit of a field recording."""
        source = np.asarray(source, dtype=np.float32)
        rms = np.sqrt(np.mean(source.reshape(25,-1)**2, axis=1))
        condition = self.curve_tensor(.8*rms/max(float(rms.max()),1e-8) +
                                      .2*np.asarray(reference_envelope)).expand(2,-1,-1)
        # The training encoder saw peak-normalized audio. Use its posterior mean here,
        # so repeated edits preserve the same source structure and decoder coloration.
        scale = .95/max(float(np.max(np.abs(source))), 1e-6)
        waveform = torch.from_numpy(source*scale).to(self.device)[None,None,:]
        cfg = self.params["autoencoder"]
        mean, _ = self.autoencoder.ae.encoder(waveform).chunk(2, dim=1)
        clean = (mean+cfg["shift"])*cfg["scale"]
        self.scheduler.set_timesteps(24, device=self.device)
        timesteps = self.scheduler.timesteps[-6:]
        generator = torch.Generator(device=self.device).manual_seed(seed)
        noise = torch.randn(clean.shape, generator=generator, device=self.device)
        latent = self.scheduler.add_noise(clean, noise, timesteps[:1])
        edited = self.denoise(prompt, condition, latent, timesteps, generator, guidance=2., eta=0.)
        return self.decode(clean,len(source))/scale, self.decode(edited,len(source))/scale
