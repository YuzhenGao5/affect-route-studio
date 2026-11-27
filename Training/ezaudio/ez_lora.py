"""Small, reversible LoRA for the output-side attention projections of EzAudio-L."""
import math
from pathlib import Path

import torch
from torch import nn


class LowRankProjection(nn.Module):
    def __init__(self, base, rank, alpha):
        super().__init__()
        self.base = base
        self.rank = rank
        self.alpha = alpha
        self.down = nn.Linear(base.in_features, rank, bias=False, device=base.weight.device, dtype=torch.float32)
        self.up = nn.Linear(rank, base.out_features, bias=False, device=base.weight.device, dtype=torch.float32)
        nn.init.kaiming_uniform_(self.down.weight, a=math.sqrt(5))
        nn.init.zeros_(self.up.weight)

    def forward(self, x):
        y = self.base(x)
        delta = self.up(self.down(x.to(self.down.weight.dtype)))
        return y + delta.to(y.dtype) * (self.alpha / self.rank)


def adapter_modules(unet):
    return {name: module for name, module in unet.named_modules() if isinstance(module, LowRankProjection)}


def remove_lora(unet):
    for name, wrapped in adapter_modules(unet).items():
        parent, child = name.rsplit(".", 1)
        setattr(unet.get_submodule(parent), child, wrapped.base)


def install_lora(unet, rank=4, alpha=4):
    remove_lora(unet)
    unet.requires_grad_(False)
    projections = [(name, mod) for name, mod in unet.named_modules() if name.startswith("model.out_blocks.")
                   and name.endswith((".to_q", ".to_v")) and isinstance(mod, nn.Linear)]
    if not projections:
        raise ValueError("No EzAudio output-block attention projections found")
    for name, base in projections:
        parent, child = name.rsplit(".", 1)
        setattr(unet.get_submodule(parent), child, LowRankProjection(base, rank, alpha))
    return [p for p in unet.parameters() if p.requires_grad]


def save_adapter(unet, path, info):
    modules = adapter_modules(unet)
    first = next(iter(modules.values()))
    weights = {name: {"up": mod.up.weight.detach().cpu(), "down": mod.down.weight.detach().cpu()}
               for name, mod in modules.items()}
    payload = dict(format="ezaudio-l-output-attention-lora-v1", rank=first.rank, alpha=first.alpha,
                   weights=weights, info=info)
    path = Path(path)
    path.parent.mkdir(parents=True, exist_ok=True)
    tmp = path.with_suffix(".tmp")
    torch.save(payload, tmp)
    tmp.replace(path)


def load_adapter(unet, path):
    payload = torch.load(path, map_location="cpu", weights_only=True)
    if payload["format"] != "ezaudio-l-output-attention-lora-v1":
        raise ValueError("Unknown EzAudio adapter format")
    install_lora(unet, payload["rank"], payload["alpha"])
    try:
        modules = adapter_modules(unet)
        if set(modules) != set(payload["weights"]):
            raise ValueError("Adapter modules differ from this EzAudio base")
        with torch.no_grad():
            for name, values in payload["weights"].items():
                modules[name].up.weight.copy_(values["up"])
                modules[name].down.weight.copy_(values["down"])
        unet.requires_grad_(False)
    except Exception:
        remove_lora(unet)
        raise
    return payload["info"]
