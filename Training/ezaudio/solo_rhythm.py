"""Learn class-level amplitude modulation spectra; synthesize fresh timing from noise."""
import argparse
from collections import defaultdict
import hashlib
import json
from functools import lru_cache

import numpy as np
from scipy.io import wavfile
from scipy.ndimage import gaussian_filter1d
from scipy.signal import welch

from runtime import DEFAULT_ROOT, HERE


MODEL = HERE/"checkpoints/solo-modulation.json"


def fit():
    report=json.loads((HERE/"solo-training-report.json").read_bytes())
    powers, deviations = defaultdict(list), defaultdict(list)
    for row in report["manifest"]:
        if row["split"]!="train":
            continue
        paths=[base/"audio"/row["file"] for base in (DEFAULT_ROOT/"solo-data", DEFAULT_ROOT.parent/"coast")]
        path=next(p for p in paths if p.is_file())
        data=path.read_bytes()
        if hashlib.sha1(f"blob {len(data)}\0".encode()+data).hexdigest()!=row["git_blob_sha1"]:
            raise ValueError(f"Training clip changed: {path}")
        rate,x=wavfile.read(path)
        log_rms=10*np.log10(np.maximum(np.mean((x.astype(float)/32768).reshape(-1,rate//50)**2,axis=1),1e-10))
        log_rms=np.maximum(log_rms,np.percentile(log_rms,95)-30)
        variation=log_rms-gaussian_filter1d(log_rms,20)
        freq,power=welch(variation,fs=50,nperseg=128)
        powers[row["class"]].append(power/max(float(power.sum()),1e-12))
        deviations[row["class"]].append(float(np.std(variation)))
    classes={key:{"power":np.mean(values,axis=0).round(6).tolist(),
                  "deviationDb":round(float(np.median(deviations[key])),3)} for key,values in powers.items()}
    MODEL.write_text(json.dumps({"trainManifest":report["training_manifest_sha256"],
                                 "frequencies":freq.tolist(),"classes":classes},indent=2),encoding="utf-8")


@lru_cache(maxsize=1)
def profiles():
    return json.loads(MODEL.read_bytes())


def fresh_modulation(source, count, rng):
    model=profiles()
    profile=model["classes"][source]
    bins=np.fft.rfftfreq(count,1/50)
    spectrum=np.sqrt(np.interp(bins,model["frequencies"],profile["power"]))
    spectrum[bins<.7]=0
    shape=np.fft.irfft(np.fft.rfft(rng.standard_normal(count))*spectrum,n=count)
    shape/=max(float(shape.std()),1e-6)
    return np.clip(shape,-2.3,1.6)*np.clip(.7*profile["deviationDb"],.6,5.)


if __name__=="__main__":
    parser=argparse.ArgumentParser(description=__doc__)
    parser.parse_args()
    fit()
