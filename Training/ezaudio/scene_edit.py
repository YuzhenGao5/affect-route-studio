"""Source-preserving spectral transfer from a genuine EzAudio latent edit."""
import numpy as np
from scipy.ndimage import gaussian_filter1d
from scipy.signal import stft, istft

from route_spectra import va_at


def validate_route(data):
    seed = data.get("routeSeed")
    length, start = data.get("routeSeconds"), data.get("windowStartSeconds")
    if type(seed) is not int or not -2**31 <= seed < 2**31:
        raise ValueError("Expected a signed route seed")
    if type(length) is not int or not 5 <= length <= 180 or type(start) not in (float,int) or not 0 <= start <= length-5:
        raise ValueError("Invalid route length or window offset")

    def points(key, count):
        rows = data.get(key)
        if not isinstance(rows,list) or len(rows) not in count:
            raise ValueError(f"Invalid {key} count")
        for p in rows:
            if not isinstance(p,dict) or any(type(p.get(k)) not in (float,int) or not np.isfinite(p[k]) for k in ("t","v","a")):
                raise ValueError(f"Invalid {key} point")
            if max(abs(p["v"]),abs(p["a"])) > 1.000001:
                raise ValueError(f"VA outside [-1,1] in {key}")
        return rows

    anchors = points("routePoints",(2,3))
    times = [p["t"] for p in anchors]
    if times[0] != 0 or times[-1] != length or any(a>=b for a,b in zip(times,times[1:])):
        raise ValueError("Invalid VA anchor times")
    samples = points("windowVA",(11,))
    t = start + np.arange(11)*.5
    if (not np.allclose([p["t"] for p in samples], t, atol=.0001,rtol=0) or
            not np.allclose([[p["v"],p["a"]] for p in samples],va_at(anchors,t),atol=.0001,rtol=0)):
        raise ValueError("Window VA differs from the route")
    return seed, float(start), anchors


def transfer_edit(source, reconstruction, edit, rate=24000):
    # Compare the two decoder outputs under the same codec. Apply only the broad,
    # slowly varying edits to the original complex spectrum to keep natural transients.
    options = dict(fs=rate,nperseg=1024,noverlap=768)
    f, _, original = stft(source, **options)
    baseline = abs(stft(reconstruction, **options)[2])**2
    proposed = abs(stft(edit, **options)[2])**2
    edges = [30,90,180,350,650,1000,1600,2600,4000,6000,8000,12001]
    centers, changes = [], []
    floor = max(float(baseline.sum(axis=0).mean()) * 1e-5, 1e-14)
    for low, high in zip(edges,edges[1:]):
        idx = (f>=low) & (f<high)
        a = gaussian_filter1d(baseline[idx].sum(axis=0), 9)
        b = gaussian_filter1d(proposed[idx].sum(axis=0), 9)
        centers.append(np.sqrt(low*high))
        changes.append(10*np.log10((b+floor)/(a+floor)))
    changes = np.asarray(changes)
    changes -= np.median(changes,axis=0)
    changes = 3*np.tanh(.65*changes/3)
    changes[-2:] = np.minimum(changes[-2:],0)
    # Linear interpolation of dB gain in log-frequency.
    bandpos = np.interp(np.log(np.maximum(f,1)), np.log(centers), np.arange(len(centers)))
    i = bandpos.astype(int)
    w = (bandpos-i)[:,None]
    gains = changes[i]*(1-w) + changes[np.minimum(i+1,len(centers)-1)]*w
    signal = istft(original*10**(gains/20), **options)[1][:len(source)]
    if len(signal)!=len(source) or not np.isfinite(signal).all():
        raise ValueError("Invalid edited waveform")
    return signal.astype(np.float32)
