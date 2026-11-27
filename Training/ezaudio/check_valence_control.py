"""Render a same-seed, same-arousal coastal A/B through the production model server."""
import argparse
import io
import json
from pathlib import Path
from urllib.request import Request, urlopen

import numpy as np
from scipy.io import wavfile
from scipy.signal import welch

from compare import listen_pair
from route_spectra import BANDS, route_controls
from runtime import PROJECT, reference_bank, sha256_file


def compare_valence(ffmpeg):
    dest = PROJECT/"Builds/Example/Grounded/coast"
    dest.mkdir(parents=True, exist_ok=True)
    bank = {r["id"]:r for r in reference_bank()}
    sounds, reports = [], []
    for v in (-.35,.35):
        points = [dict(t=t,v=v,a=0.) for t in (0,5)]
        ref = bank[route_controls(points)[0]["referenceId"]]
        request = dict(scene="coast",variant="grounded",referenceId=ref["id"],envelope=ref["envelope"],
                       seed=271828,routeSeed=271828,routeSeconds=5,windowStartSeconds=0,
                       routePoints=points,windowVA=[dict(t=i/2,v=v,a=0.) for i in range(11)])
        req = Request("http://127.0.0.1:8766/v1/render", data=json.dumps(request).encode(),
                      headers={"Content-Type":"application/json"})
        with urlopen(req,timeout=120) as resp:
            fs,pcm = wavfile.read(io.BytesIO(resp.read()))
            sources = resp.headers["X-Grounded-Sources"]
        if fs != 16000 or pcm.shape != (80000,):
            raise ValueError("Unexpected Unity bridge output")
        y = pcm.astype(float)/32768
        f,p = welch(y,fs,nperseg=2048)
        powers = np.array([p[(f>=lo)&(f<hi)].sum() for lo,hi in BANDS])
        reports.append(dict(v=v,a=0.,reference=ref["id"],sceneSources=sources,
                            bandShareDB=(10*np.log10(powers/powers.sum())).round(3).tolist()))
        sounds.append(y)
    if reports[0]["sceneSources"] != reports[1]["sceneSources"]:
        raise ValueError("Scene sources changed")
    file = dest/"fixed-arousal-valence.wav"
    _,matched = listen_pair(sounds,fs,ffmpeg,file)
    data=dict(scene="coast",seed=271828,arousal=0,bandEdgesHz=BANDS,conditions=reports,listeningLUFS=matched,
              sha256=sha256_file(file),secondStartSeconds=5.7)
    (dest/"fixed-arousal-valence.json").write_text(json.dumps(data,indent=2),encoding="utf-8")
    print(data)


if __name__=="__main__":
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument("--ffmpeg",type=Path,required=True)
    compare_valence(p.parse_args().ffmpeg)
