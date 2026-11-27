"""Full-route controls and rendering for single-source, noise-initialized EzAudio."""
from functools import lru_cache
import hashlib
import io
import json
import wave

import numpy as np
from scipy.ndimage import gaussian_filter1d
from scipy.signal import butter, sosfiltfilt

from route_spectra import route_controls, va_at
from runtime import HERE, NATIVE_RATE, UNITY_RATE, wav_bytes
from solo_rank import source_score
from solo_rhythm import fresh_modulation


@lru_cache(maxsize=1)
def sources():
    return json.loads((HERE / "solo-sources.json").read_bytes())


def source_for(scene, seed):
    choices = sources()[scene]
    return choices[seed % len(choices)]


def control_tracks(points, seed, source):
    seconds = int(points[-1]["t"])
    times = (np.arange(seconds * 50) + .5) / 50
    va = va_at(points, times)
    references = route_controls(points)
    rt = [r["time"] for r in references]
    bands = np.asarray([r["bands"] for r in references])
    measured_tilt = bands[:, 2:].mean(axis=1) - bands[:, :2].mean(axis=1)
    # This signed V mapping is an authoring choice. Rated reference spectra supply
    # an additional, bounded contribution which can vary with either VA dimension.
    brightness = np.clip(.5 + .35*va[:, 0] + .13*np.tanh(np.interp(times, rt, measured_tilt)/10), .02, .98)
    # Low-amplitude, smooth variation is shared by the whole route. No replay of a
    # short reference contour or energy reset at generation window boundaries.
    rng = np.random.default_rng(seed)
    knots = np.arange(-2, seconds+3, 1.4)
    movement = gaussian_filter1d(np.interp(times, knots, rng.uniform(-1, 1, len(knots))), 13)
    control_db = -10.5 + 7.5*va[:, 1] + 2*movement
    macro_energy = 10**(control_db/20)
    modulation = fresh_modulation(source,len(times),rng)
    energy = np.clip(10**((control_db + (.83+.16*va[:,1])*modulation)/20), .018, .92)
    gains = 3.2*np.tanh(bands/9)
    gains += np.asarray([p["targetVA"][0] for p in references])[:, None] * np.array([-1.6, -.7, .7, 1.6])
    return times, energy, macro_energy, brightness, rt, gains


@lru_cache(maxsize=16)
def generated_context(engine, source_id, prompt, seed, model_hash):
    """Pick a fresh, recognizable generated context independently of the authored VA."""
    # A given seed keeps the same audition pool when users move a waypoint.
    # The checkpoint hash makes cached exemplars specific to the actual weights.
    rng = np.random.default_rng(seed)
    best = None
    for attempt in range(6):
        candidate_seed = int(rng.integers(0,2**32))
        detail = fresh_modulation(source_id,250,rng)
        curve = np.sqrt((10**(detail/10)).reshape(25,-1).mean(axis=1))
        preview = engine.render(prompt, curve/curve.max(), candidate_seed, seconds=5, steps=35)
        whole, _ = source_score(preview,source_id)
        for start in (.25,1.5,2.75):
            clip = preview[round(start*NATIVE_RATE):round((start+2)*NATIVE_RATE)]
            quality, rank = source_score(clip,source_id)
            score = .65*quality + .35*whole
            if best is None or score>best[0]:
                best = (score,rank,candidate_seed,clip.copy())
        if attempt>=1 and best[1]<=4 and best[0]>=.14:
            break
    _, rank, chosen_seed, context = best
    return context, chosen_seed, rank


def finish_route(audio, times, energy, ref_times, gains_db):
    """Apply continuous spectral and slow level controls to the generated waveform."""
    samples = np.asarray(audio, dtype=np.float32)
    if samples.shape != (len(times) * (NATIVE_RATE//50),) or not np.isfinite(samples).all():
        raise ValueError("Incomplete generated solo track")
    t = np.arange(len(samples)) / NATIVE_RATE
    # Complementary subbands. Uniform gain across all bands reconstructs the input.
    band_gains = 10**(gains_db/20)
    def gain_at(knots):
        return np.interp(t, ref_times, knots).astype(np.float32)
    result = samples * gain_at(band_gains[:, -1])
    for band, edge in enumerate((250, 1000, 4000)):
        sections = butter(2, edge, fs=NATIVE_RATE, output="sos")
        low = sosfiltfilt(sections, samples).astype(np.float32)
        result += low * gain_at(band_gains[:, band] - band_gains[:, band+1])
    power = (result.reshape(len(times), -1)**2).mean(axis=1)
    level = np.sqrt(gaussian_filter1d(power, 23, mode="nearest") + 1e-7)
    # Correct slow level drift; preserve natural pauses/attacks and cap the boost
    # so quiet sections of impulsive sources don't turn into amplified room noise.
    rms_target = .34 * energy
    correction = np.clip(20*np.log10(rms_target/level), -14., 8.)
    correction = gaussian_filter1d(correction, 12, mode="nearest")
    result *= np.interp(t, times, 10**(correction/20)).astype(np.float32)
    # One fixed headroom adjustment for the entire route, never one per slice.
    result *= min(1., .93 / max(float(np.max(np.abs(result))), 1e-8))
    return result


def finished_source_score(audio, source):
    """Favor a recognizable beginning and a stable identity through the route."""
    overall, rank = source_score(audio,source)
    width = min(len(audio), 5*NATIVE_RATE)
    starts = np.linspace(0,len(audio)-width,min(4,max(1,len(audio)//width)),dtype=int)
    parts = [source_score(audio[i:i+width],source)[0] for i in starts]
    score = .45*overall + .3*parts[0] + .25*float(np.quantile(parts,.25))
    return score, rank


def generate_track(engine, scene, seed, points, model_hash):
    selected = source_for(scene, seed)
    source, prompt = selected["id"], selected["prompt"]
    key = f"solo-v1/{scene}/{source}/{seed}".encode()
    noise_seed = int.from_bytes(hashlib.sha256(key).digest()[:4], "big")
    times, energy, macro, brightness, rt, gains = control_tracks(points, noise_seed, source)
    seconds = int(points[-1]["t"])

    def render_candidate(prompt_text, seed_value, contour, context=None, context_seed=-1, context_rank=-1):
        audio = engine.render_solo(prompt_text, contour, seed_value, seconds, timbre=brightness, prefix_audio=context)
        result = finish_route(audio, times, macro, rt, gains)
        score, rank = finished_source_score(result,source)
        strategy = "direct" if context is None else "primed"
        return score, rank, result, strategy, seed_value, context_seed, context_rank

    best = render_candidate(prompt, noise_seed, macro)
    # Evaluate the finished waveform. A clear first draw needs no further sampling.
    if best[1] > 2 or best[0] < .20:
        context, context_seed, context_rank = generated_context(engine,source,prompt,noise_seed,model_hash)
        candidate = render_candidate(prompt, noise_seed, energy, context, context_seed, context_rank)
        if candidate[0] > best[0]:
            best = candidate
    if best[1] > 6 or best[0] < .045:
        alternate_seed = int.from_bytes(hashlib.sha256(key+b"/alternate").digest()[:4], "big")
        candidate = render_candidate(selected["alternatePrompt"], alternate_seed, energy)
        if candidate[0] > best[0]:
            best = candidate
    _, rank, result, strategy, chosen_seed, context_seed, context_rank = best
    with wave.open(io.BytesIO(wav_bytes(result, UNITY_RATE))) as rendered:
        pcm = rendered.readframes(rendered.getnframes())
    return source, context_seed, context_rank, pcm, strategy, chosen_seed, rank


def window_bytes(full_pcm, start_seconds):
    first = round(start_seconds*UNITY_RATE)*2
    block = full_pcm[first:first+5*UNITY_RATE*2]
    if len(block) != 5*UNITY_RATE*2:
        raise ValueError("Solo PCM window outside generated route")
    out = io.BytesIO()
    with wave.open(out, "wb") as writer:
        writer.setparams((1, 2, UNITY_RATE, 0, "NONE", "not compressed"))
        writer.writeframes(block)
    return out.getvalue()
