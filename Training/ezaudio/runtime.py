"""Shared rendering contract for the Unity bridge and matched audition exports."""
import hashlib
import io
import json
import math
from pathlib import Path
import wave

import numpy as np
from scipy.signal import butter, resample_poly, sosfiltfilt


HERE = Path(__file__).resolve().parent
PROJECT = HERE.parent.parent
SCENES = json.loads((HERE / "scenes.json").read_text(encoding="utf-8"))
DEFAULT_ROOT = Path("D:/AffectToolkitData/ez-route")
STEPS = 35
SECONDS = 5
NATIVE_RATE = 24000
UNITY_RATE = 16000
VARIANTS = ("pretrained", "eigenscape", "grounded", "solo")


def reference_bank():
    path = PROJECT / "Assets/Resources/AffectToolkit/reference_bank.json"
    return json.loads(path.read_bytes())["references"]


def validate_request(data):
    if not isinstance(data, dict):
        raise ValueError("Expected a JSON object.")
    scene, variant = data.get("scene"), data.get("variant")
    if scene not in SCENES or variant not in VARIANTS:
        raise ValueError("Unknown scene or model variant.")
    seed = data.get("seed")
    if type(seed) is not int or not -(2**31) <= seed < 2**31:
        raise ValueError("Expected a signed 32-bit seed.")
    reference = data.get("referenceId")
    if not isinstance(reference, str) or not reference or len(reference) > 128:
        raise ValueError("Expected a reference ID.")
    envelope = data.get("envelope")
    if (not isinstance(envelope, list) or len(envelope) != 25 or
            any(type(v) not in (int, float) or not math.isfinite(v) or not 0 <= v <= 1 for v in envelope)
            or max(envelope) <= 0):
        raise ValueError("Expected 25 finite relative amplitudes in [0,1] with a nonzero peak.")
    if variant in ("grounded", "solo"):
        from scene_edit import validate_route
        validate_route(data)
    return scene, variant, seed, envelope


def checkpoint_path(root, name="eigenscape-lora.pt"):
    local = Path(root) / "checkpoints" / name
    bundled = HERE / "checkpoints" / name
    return bundled if not local.exists() and bundled.is_file() else local


def sha256_file(path):
    with open(path, "rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def render(engine, request):
    scene, _, seed, envelope = validate_request(request)
    signal = engine.render(SCENES[scene]["prompt"], envelope, seed % 2**32,
                           seconds=SECONDS, steps=STEPS)
    signal = np.asarray(signal, dtype=np.float32).reshape(-1)
    if signal.shape != (NATIVE_RATE * SECONDS,) or not np.all(np.isfinite(signal)):
        raise RuntimeError("EzAudio did not return one complete 5-second mono clip.")
    return signal


def wav_bytes(signal, rate):
    if rate == UNITY_RATE:
        signal = resample_poly(remove_subsonic(signal), 2, 3)
    elif rate != NATIVE_RATE:
        raise ValueError("Unsupported sample rate.")
    pcm = np.rint(np.clip(signal, -1, 32767 / 32768) * 32768).astype("<i2")
    f = io.BytesIO()
    with wave.open(f, "wb") as writer:
        writer.setnchannels(1)
        writer.setsampwidth(2)
        writer.setframerate(rate)
        writer.writeframes(pcm.tobytes())
    return f.getvalue()


def remove_subsonic(signal):
    # The VAE can decode a DC offset larger than the audible signal.
    # Apply the same fixed response before playback and sound-driven haptic analysis.
    sections = butter(2, 20, btype="highpass", fs=NATIVE_RATE, output="sos")
    return sosfiltfilt(sections, signal)
