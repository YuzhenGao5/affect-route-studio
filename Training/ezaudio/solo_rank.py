"""Choose between generated solo candidates using a CPU YAMNet tagger."""
import csv
from functools import lru_cache
from pathlib import Path

import numpy as np
from scipy.signal import resample_poly

from runtime import sha256_file


ASSETS = Path(__file__).with_name("solo_rank_assets")
MODEL_HASH = "98936f40391a8817375cc430d83060b2f63063410d1d8b6ca39658234a2a2bef"
MAP_HASH = "cdf24d193e196d9e95912a2667051ae203e92a2ba09449218ccb40ef787c6df2"
SAMPLES = 15600
FAMILIES = {
    "sea_waves": ("Waves, surf", "Ocean"),
    "pouring_water": ("Pour", "Trickle, dribble", "Stream", "Fill (with liquid)", "Water tap, faucet", "Gurgling", "Gush"),
    "chirping_birds": ("Bird vocalization, bird call, bird song", "Chirp, tweet", "Bird"),
    "crickets": ("Cricket", "Insect"),
    "engine": ("Engine", "Light engine (high frequency)", "Medium engine (mid frequency)",
               "Heavy engine (low frequency)", "Idling", "Accelerating, revving, vroom", "Engine knocking", "Engine starting"),
    "footsteps": ("Walk, footsteps", "Run", "Shuffle"),
    "train": ("Train", "Rail transport", "Railroad car, train wagon", "Train wheels squealing", "Subway, metro, underground"),
    "clock_alarm": ("Alarm clock", "Alarm", "Buzzer", "Beep, bleep"),
}
UNWANTED = ("Speech", "Conversation", "Music", "Background music", "Chatter", "Crowd", "Wind noise (microphone)",
            "White noise", "Pink noise", "Static", "Environmental noise", "Noise", "Distortion", "Hiss")


@lru_cache(maxsize=1)
def tagger():
    import onnxruntime as ort
    model, vocab = ASSETS/"yamnet.onnx", ASSETS/"yamnet_class_map.csv"
    if sha256_file(model) != MODEL_HASH or sha256_file(vocab) != MAP_HASH:
        raise ValueError("YAMNet model or class map checksum mismatch")
    with vocab.open(encoding="utf-8", newline="") as source:
        rows = list(csv.DictReader(source))
    if len(rows) != 521 or [int(row["index"]) for row in rows] != list(range(521)):
        raise ValueError("YAMNet class order mismatch")
    class_ids = {row["display_name"]: int(row["index"]) for row in rows}
    families = {source: [class_ids[name] for name in names] for source, names in FAMILIES.items()}
    interference = [class_ids[name] for name in UNWANTED]
    opts = ort.SessionOptions()
    opts.intra_op_num_threads = 2
    opts.inter_op_num_threads = 1
    session = ort.InferenceSession(str(model), sess_options=opts, providers=["CPUExecutionProvider"])
    inputs, outputs = session.get_inputs(), session.get_outputs()
    if (len(inputs) != 1 or inputs[0].name != "waveform" or inputs[0].shape[1] != SAMPLES
            or len(outputs) != 1 or outputs[0].name != "probs" or outputs[0].shape[1] != 521):
        raise ValueError("Unexpected YAMNet graph signature")
    return session, families, interference


def source_score(native24k_audio, source_id):
    """Return a higher-is-better score in [0,1] and the best target alias's 1-based rank among 521 tags."""
    pcm = np.asarray(native24k_audio, dtype=np.float32)
    if pcm.ndim != 1 or not len(pcm) or not np.isfinite(pcm).all() or source_id not in FAMILIES:
        raise ValueError("Expected finite mono 24 kHz audio and a known solo source")
    peak = float(np.max(np.abs(pcm)))
    if peak < 1e-6:
        return 0., 521
    # Use one constant gain across the clip to compare identity independent of route playback levels.
    pcm = resample_poly(pcm, 2, 3)
    pcm *= min(.10 / max(float(np.sqrt(np.mean(pcm**2))), 1e-7), .98/max(float(np.abs(pcm).max()), 1e-7))
    if len(pcm) < SAMPLES:
        pcm = np.pad(pcm, (0,SAMPLES-len(pcm)))
    positions = np.arange(0, len(pcm)-SAMPLES+1, 7680)
    if positions[-1] != len(pcm)-SAMPLES:
        positions = np.append(positions, len(pcm)-SAMPLES)
    if len(positions) > 32:
        positions = positions[np.linspace(0,len(positions)-1,32).round().astype(int)]
    windows = np.stack([pcm[start:start+SAMPLES] for start in positions])
    session, families, interference = tagger()
    frame_scores = session.run(["probs"], {"waveform": windows})[0]
    scores = frame_scores.mean(axis=0)
    target = float(scores[families[source_id]].max())
    rank = 1+int(np.count_nonzero(scores > target))
    # Include similar named targets (e.g., surf versus pouring water) as well as intrusive background tags.
    competing = max(float(scores[ids].max()) for name, ids in families.items() if name != source_id)
    intrusion = float(scores[interference].max())
    score = target / (1 + 2*competing + 2*intrusion)
    return score, rank
