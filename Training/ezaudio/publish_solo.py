"""Publish listening examples and measure the sound of actual Unity solo exports."""
import argparse
import html
import json
from pathlib import Path
import shutil

import numpy as np
from scipy.io import wavfile
from scipy.signal import welch
from scipy.stats import spearmanr

from compare import listen_pair
from route_spectra import va_at
from runtime import PROJECT
from solo import source_for


SCENES = {"coast":"海岸", "forest":"林地", "street":"街道", "station":"车站"}
NAMES = {"sea_waves":"海浪", "pouring_water":"流水", "chirping_birds":"鸟鸣", "crickets":"蟋蟀",
         "engine":"引擎", "footsteps":"脚步", "train":"行驶的列车", "clock_alarm":"提示铃"}
SEEDS = (271828,314159)


def read_track(folder):
    rate, pcm = wavfile.read(folder/"soundscape.wav")
    score = json.loads((folder/"route.json").read_bytes())
    if rate != 16000 or pcm.dtype != np.int16 or pcm.shape != (rate*score["seconds"],):
        raise ValueError(f"Unexpected WAV format in {folder}")
    return rate, pcm.astype(float)/32768, score


def db(power):
    return float(10*np.log10(max(float(power),1e-14)))


def metrics(rate, y, score):
    seconds = score["seconds"]
    rms = lambda start,end: db(np.mean(y[round(start*rate):round(end*rate)]**2))
    points = [{"t":time, "v":score[k]["x"],"a":score[k]["y"]}
              for k,time in (("start",0),("via",seconds/2),("end",seconds)) if k!="via" or score["useVia"]]
    times = np.arange(.5,seconds-.5,.5)
    levels = [rms(t,t+.5) for t in times]
    arousal = va_at(points, times+.25)[:,1]
    f, p = welch(y[rate:-rate],rate,nperseg=2048)
    total = p[(f>=80)&(f<7800)].sum()
    bands = [[80,250],[250,1000],[1000,4000],[4000,7800]]
    result = {"startRmsDbfs":rms(.5,3.5), "endRmsDbfs":rms(seconds-3.5,seconds-.5),
              "rmsDbfs":rms(.5,seconds-.5), "audioPeak":round(float(np.abs(y).max()),4),
              "relativeBandPowerDb":[round(db(p[(f>=a)&(f<b)].sum()/total),3) for a,b in bands],
              "spectralCentroidHz":round(float((f*p).sum()/p.sum()),1),
              "arousalRmsSpearman": round(float(spearmanr(arousal,levels).statistic),3) if np.ptp(arousal)>1e-5 else None}
    result["endMinusStartDb"] = round(result["endRmsDbfs"]-result["startRmsDbfs"],3)
    # All-zero gaps and abrupt sample steps are electrical diagnostics, whereas
    # an intentional footfall or cricket pause is part of the generated source.
    silent = np.all(y.reshape(-1,rate//100)==0,axis=1)
    limits = np.flatnonzero(np.diff(np.r_[False,silent,False].astype(int)))
    result["longestDigitalSilenceMs"] = int(10*max(limits[1::2]-limits[::2], default=0))
    if score["modelVariant"]=="solo":
        joins = []
        for t in range(6 if score.get("soloStrategy")=="primed" else 8,seconds,6):
            # Two seconds overlap; complementary decoder fades cover the middle second.
            center = t-1
            i = center*rate
            step = abs(y[i]-y[i-1])
            neighboring = np.abs(np.diff(y[i-rate//10:i+rate//10]))
            joins.append({"centerSeconds":center,"nextTileOnlyAfterSeconds":t-.5,
                          "adjacentSampleDifference":round(float(step),6),
                          "nearbyP99Difference":round(float(np.quantile(neighboring,.99)),6),
                          "rmsAfterMinusBeforeDb":round(rms(center,center+.25)-rms(center-.25,center),3)})
        result["decoderCrossfades"] = joins
    return result


def player(path):
    return f'<audio controls preload="none" src="{html.escape(path,quote=True)}"></audio>'


def source_preview(directory):
    selections = (("coast",SEEDS[0]),("forest",SEEDS[1]),("street",SEEDS[0]),("station",SEEDS[1]))
    parts, timing = [], []
    for scene,seed in selections:
        rate, audio, record = read_track(directory/scene/str(seed))
        clip = audio[rate//2:rate*4+rate//2].copy()
        fade = np.sin(np.linspace(0,np.pi/2,rate//50))**2
        clip[:len(fade)] *= fade
        clip[-len(fade):] *= fade[::-1]
        if parts:
            parts.append(np.zeros(round(rate*.35)))
        timing.append({"startSeconds":sum(map(len,parts))/rate,"source":record["generatedSourceId"],
                       "original":f"{scene}/{seed}/soundscape.wav","excerptStartSeconds":.5})
        parts.append(clip)
    wavfile.write(directory/"four-themes.wav",rate,np.rint(32768*np.concatenate(parts)).astype("<i2"))
    return timing


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out",type=Path,default=PROJECT/"Builds/Example/Solo")
    parser.add_argument("--ffmpeg",type=Path,required=True)
    parser.add_argument("--rerolls",type=Path,help="Optional folder of additional, same-source Unity seed trials")
    args = parser.parse_args()
    results = {"sampleRate":16000,"bandsHz":[[80,250],[250,1000],[1000,4000],[4000,7800]],"routes":{}}
    items=[]
    for scene,label in SCENES.items():
        cards=[]
        for seed in SEEDS:
            rel = f"{scene}/{seed}"
            rate,y,score=read_track(args.out/rel)
            source=source_for(scene,seed)["id"]
            if (score["generatedSourceId"]!=source or score["seed"]!=seed or score["modelVariant"]!="solo"
                    or any(w["sound"]!=source for w in score["windows"])):
                raise ValueError(f"Inconsistent provenance in {rel}")
            results["routes"][rel] = metrics(rate,y,score)
            cards.append(f'<article><h3>种子 {seed}</h3>{player(rel+"/soundscape.wav")}<details><summary>查看目标声源</summary>{NAMES[source]} · <a href="{rel}/route.json">生成记录</a> · <a href="{rel}/haptic.wav">震动 WAV</a></details></article>')
        items.append(f'<section><h2>{label}</h2><div class="pair">{"".join(cards)}</div></section>')
    controls, recipes = {}, {}
    for name in ("a-high","a-low","v-high","v-low","reverse"):
        rate,y,score=read_track(args.out/"controls"/name)
        if score["generatedSourceId"]!="sea_waves":
            raise ValueError(f"Unexpected source for {name}")
        controls[name] = y
        recipes[name] = tuple(score.get(k) for k in ("soloStrategy","soloNoiseSeed","soloContextSeed"))
        results["routes"]["controls/"+name]=metrics(rate,y,score)
    rate,old,score=read_track(args.out/"legacy-coast")
    _,new,new_score=read_track(args.out/"coast"/str(SEEDS[0]))
    for k in ("themeId","seed","seconds","start","end","useVia"):
        if score[k]!=new_score[k]: raise ValueError(f"Old/new conditions differ at {k}")
    results["routes"]["legacy-coast"]=metrics(rate,old,score)
    results["listeningLufs"]={}
    for name,a,b in (("old-new",old,new),("valence",controls["v-low"],controls["v-high"])):
        _,matched=listen_pair((a,b),rate,args.ffmpeg,args.out/(name+".wav"))
        results["listeningLufs"][name]=matched
    results["controlRealizationsMatch"] = {
        "valence":recipes["v-low"]==recipes["v-high"],"arousal":recipes["a-low"]==recipes["a-high"]}
    results["fourThemePreview"] = source_preview(args.out)
    valence_details = ("两次生成选中了同一噪声种子和生成方式。" if results["controlRealizationsMatch"]["valence"]
                       else "两条路线自动选中了不同的生成候选，听感同时包含候选差异。")
    reroll_section = ""
    if args.rerolls:
        rows = []
        for scene in ("forest","street"):
            src = args.rerolls/f"{scene}-20s-271830"
            _, fresh, new_record = read_track(src)
            original = f"{scene}/{SEEDS[0]}"
            _, first, first_record = read_track(args.out/original)
            stable = ("themeId","generatedSourceId","seconds","start","end","useVia","adapterSha256")
            if (new_record["seed"]!=271830 or any(new_record[k]!=first_record[k] for k in stable)
                    or np.array_equal(first,fresh)):
                raise ValueError(f"Invalid same-source comparison for {scene}")
            target = f"rerolls/{scene}-271830"
            dest = args.out/target
            dest.mkdir(parents=True,exist_ok=True)
            for name in ("route.json","soundscape.wav","haptic.wav"):
                shutil.copy2(src/name,dest/name)
            name = NAMES[new_record["generatedSourceId"]]
            rows.append(f'<h3>{name}</h3><div class="pair"><article>种子 {SEEDS[0]}{player(original+"/soundscape.wav")}</article><article>种子 271830{player(target+"/soundscape.wav")}</article></div>')
        reroll_section = '<section><h2>固定路线和声源，换一次噪声</h2><p>每对声音的主题、声源类别、情绪路线、模型和时长相同。第二列是另外生成的样本，独立于上方八条。</p>'+''.join(rows)+'</section>'
    (args.out/"acoustic-qa.json").write_text(json.dumps(results,indent=2,allow_nan=False),encoding="utf-8")
    content=''.join(items)
    page=f"""<!doctype html><html lang="zh-CN"><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"><title>单声源生成试听</title>
<style>body{{max-width:55rem;margin:2rem auto;padding:0 1.3rem 3rem;font:17px/1.65 system-ui,"Microsoft YaHei",sans-serif;color:#1d3535;background:#f8faf8}}h1,h2,h3{{line-height:1.25}}section{{border-top:1px solid #b7c6c0;margin-top:1.5rem}}h3{{font-size:1rem}}.pair{{display:grid;grid-template-columns:repeat(auto-fit,minmax(min(17rem,100%),1fr));gap:1.25rem}}audio{{width:100%}}a,summary{{color:#006454}}summary{{cursor:pointer}}</style>
<h1>单声源生成试听</h1><p>四个主题使用同一条 20 秒路线，从效价 −0.55、唤醒度 +0.70 走到效价 +0.55、唤醒度 −0.65。先听，再展开查看该种子指定的声源。每段均为 Unity 播放器导出。</p>
<h2>四个主题速听</h2><p>依次为海岸、林地、街道和车站，各取开头的四秒。下方可以播放每条完整路线。</p>{player("four-themes.wav")}
{content}<section><h2>同一路线的两种生成方式</h2><p>前 20 秒为原 EigenScape 微调版，20.7 秒起为单声源版。海岸、起终点、时长和种子相同，两段已匹配整体响度。</p>{player("old-new.wav")}</section>
<section><h2>固定唤醒度，改变目标效价</h2><p>同一海浪声源与路线种子，唤醒度固定为 0。前 20 秒目标效价为 −0.65，20.7 秒起为 +0.65。{valence_details}两段试听的整体响度已匹配。</p>{player("valence.wav")}</section>
<section><h2>把路线倒过来</h2><p>同一海浪声源、同一时长和路线种子。第一段从高唤醒走向低唤醒，第二段交换起终点重新生成。</p><div class="pair"><article><h3>正向</h3>{player("coast/271828/soundscape.wav")}</article><article><h3>反向</h3>{player("controls/reverse/soundscape.wav")}</article></div></section>
{reroll_section}
<p><a href="acoustic-qa.json">波形与接缝测量</a></p></html>"""
    (args.out/"index.html").write_text(page,encoding="utf-8")


if __name__=="__main__":
    main()
