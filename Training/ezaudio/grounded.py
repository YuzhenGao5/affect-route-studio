"""Render a sample-locked field-recording mix conditioned by a full VA route."""
from functools import lru_cache
import hashlib
import json
from pathlib import Path

import numpy as np
from scipy.ndimage import gaussian_filter1d, maximum_filter1d
from scipy.signal import butter, sosfiltfilt
import soundfile as sf


RATE = 24000
WINDOW = 5 * RATE
RECORDING = 30 * RATE
OVERLAP = 3 * RATE
HOP = RECORDING - OVERLAP
HERE = Path(__file__).resolve().parent


def smoothstep(x):
    return x * x * (3 - 2*x)


def trajectory(times, knots, values):
    """C1 piecewise interpolation; sample positions are absolute route times."""
    knots = np.asarray(knots, dtype=float)
    values = np.asarray(values, dtype=float)
    if values.ndim != 2 or not len(knots) or np.any(np.diff(knots) <= 0) or not (
            np.isfinite(knots).all() and np.isfinite(values).all()):
        raise ValueError("Expected finite, ordered points on the route")
    if len(knots) == 1:
        return np.broadcast_to(values[0], (len(times), values.shape[1]))
    i = np.searchsorted(knots, times, side="right").clip(1, len(knots)-1)
    weight = smoothstep(np.clip((times-knots[i-1])/(knots[i]-knots[i-1]), 0, 1))[:,None]
    return values[i-1] + weight * (values[i] - values[i-1])


def lowpass(wave, frequency):
    filt = butter(2, frequency, fs=RATE, btype="lowpass", output="sos")
    return sosfiltfilt(filt, wave)


class GroundedRenderer:
    def __init__(self, root=None):
        bundled = HERE / "grounded_bank"
        external = Path(root) / "grounded_bank" if root else bundled
        self.directory = bundled if (bundled/"manifest.json").is_file() else external
        raw = (self.directory/"manifest.json").read_bytes()
        self.fingerprint = hashlib.sha256(raw).hexdigest()
        self.bank = json.loads(raw)

    @lru_cache(maxsize=128)
    def source_details(self, scene, route_seed):
        roles = self.bank["roles"][scene]
        plan = {}
        for role, file_ids in roles.items():
            key = hashlib.sha256(f"{scene}/{int(route_seed)}/{role}".encode()).digest()
            first = int.from_bytes(key[:4], "big") % len(file_ids)
            ids = file_ids[first:] + file_ids[:first]
            files = [self.bank["sources"][i]["file"] for i in ids]
            offset = OVERLAP + int.from_bytes(key[4:8], "big") % (16*RATE)
            plan[role] = {"files":files, "offsetSeconds":offset/RATE}
        return plan

    @lru_cache(maxsize=6)
    def _bands(self, name):
        entry = self.bank["sources"][Path(name).stem]
        file = self.directory / name
        if entry["split"] != "train" or hashlib.sha256(file.read_bytes()).hexdigest() != entry["flac_sha256"]:
            raise ValueError(f"Unverified EigenScape bed {name}")
        wave, fs = sf.read(file, dtype="float64")
        if fs != RATE or wave.shape != (RECORDING,) or not np.isfinite(wave).all():
            raise ValueError(f"Unexpected 30-second field recording in {name}")
        wave = sosfiltfilt(butter(2, 45, fs=RATE, btype="highpass", output="sos"), wave)
        # Correct very slow changes in capture level while retaining the short
        # acoustic events in the source. Adjustment is limited to ±3 dB.
        hop = RATE//10
        frame_power = np.mean(wave.reshape(-1,hop)**2, axis=1)
        level = np.sqrt(gaussian_filter1d(frame_power, sigma=22, mode="nearest") + 1e-15)
        global_rms = np.sqrt(np.mean(frame_power))
        trim = np.clip(global_rms / level, 10**(-3/20), 10**(3/20))
        wave *= np.interp(np.arange(len(wave)), (np.arange(len(trim))+.5)*hop, trim)
        wave *= .088/max(np.sqrt(np.mean(wave**2)), 1e-8)
        # Some original woodland calls are >30 times the RMS. A single
        # call must not turn down an entire 30-second source. Apply smooth
        # lookahead gain only near peaks of that recording, before mixing.
        step = RATE//200
        peaks = np.max(np.abs(wave.reshape(-1,step)),axis=1)
        nearby_peak = maximum_filter1d(peaks, size=15, mode="nearest")
        reduction = -np.maximum(0,20*np.log10(np.maximum(nearby_peak,1e-10)/.52))
        reduction = gaussian_filter1d(reduction, sigma=1.5, mode="nearest")
        gain = np.power(10,reduction/20)
        wave *= np.interp(np.arange(len(wave)),(np.arange(len(gain))+.5)*step,gain)
        # Subtraction yields complementary, zero-phase crossover bands that sum
        # exactly to the original sound at unity gain.
        bands = []
        previous = np.zeros_like(wave)
        for edge in (80, 250, 1000, 4000, 8000):
            upper = lowpass(wave, edge)
            bands.append((upper-previous).astype("float32"))
            previous = upper
        bands.append((wave-previous).astype("float32"))
        return np.stack(bands)

    def _layer(self, plan, absolute_samples):
        files = plan["files"]
        positions = absolute_samples + round(plan["offsetSeconds"] * RATE)
        slots, phases = np.divmod(positions, HOP)
        layer = np.empty((6,len(positions)), dtype="float32")
        for slot in np.unique(slots):
            mask = slots == slot
            indices = phases[mask]
            current = self._bands(files[int(slot)%len(files)])[:, indices]
            shared = indices < OVERLAP
            if shared.any():
                incoming = smoothstep(indices[shared]/(OVERLAP-1))*np.pi/2
                prior = self._bands(files[(int(slot)-1)%len(files)])[:, HOP+indices[shared]]
                current[:,shared] = current[:,shared]*np.sin(incoming) + prior*np.cos(incoming)
            layer[:,mask] = current
        return layer

    def render(self, scene, route_seed, window_start_seconds, va_points, reference_controls):
        """Return 120,000 mono samples. Each window uses the exact same route-wide controls."""
        points = [[p["t"],p["v"],p["a"]] if isinstance(p,dict) else list(p) for p in va_points]
        points = np.asarray(points,dtype=float)
        if points.ndim != 2 or points.shape[1] != 3 or len(points) < 2:
            raise ValueError("Expected at least two route VA points with absolute seconds")
        if (window_start_seconds < 0 or points[0,0] != 0 or points[-1,0] < window_start_seconds+5-1e-5 or
                np.any(np.abs(points[:,1:]) > 1.000001)):
            raise ValueError("Window lies outside the requested VA route")
        absolute_samples = round(window_start_seconds*RATE) + np.arange(WINDOW)
        t = absolute_samples/RATE
        arousal = trajectory(t,points[:,0],points[:,2:3])[:,0]
        activity = smoothstep(np.clip((arousal+.8)/1.6,0,1))
        plan = self.source_details(scene, route_seed)
        bed = self._layer(plan["bed"], absolute_samples)
        foreground = self._layer(plan["foreground"], absolute_samples)
        # Crossfading two recordings exposes real changes in event density and
        # articulation. Overall gain and high-frequency presence also track A.
        angle = (.045 + .91 * activity) * np.pi/2
        mix = bed*np.cos(angle) + foreground*np.sin(angle)
        ref_db = trajectory(t, [c["time"] for c in reference_controls], [c["bands"] for c in reference_controls])
        if ref_db.shape[1] != 4:
            raise ValueError("Expected four measured reference band levels")
        # Felt valence participates in selection of rated stimuli upstream.
        # Transfer a bounded, centered version of their measured spectrum.
        centered = ref_db - np.mean(ref_db,axis=1,keepdims=True)
        tilt = np.clip(centered * .28, -3.5, 3.5)
        presence = (activity-.5)*np.array([[-.6], [0], [1.5], [5.5], [6.5], [6.5]])
        presence[1:5] += tilt.T
        # Above 8 kHz, retain the scene's air with a small constant reduction.
        presence[-1] -= 2
        result = np.sum(mix * np.power(10, presence/20),axis=0) * np.power(10,(activity-.5)*11.5/20)
        # A transparent knee protects exceptional peaks without changing
        # sample timing or forcing separately normalized playback windows.
        excess = np.maximum(0,np.abs(result)-.82)
        result = np.sign(result) * (np.minimum(np.abs(result),.82) - .15*np.expm1(-excess/.15))
        return result.astype("float32")
