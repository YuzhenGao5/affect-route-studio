"""Build the local Unity resource pack for the layered soundscape mode."""

import argparse
import csv
from hashlib import sha256
from io import BytesIO
import json
import math
from pathlib import Path, PureWindowsPath
import tempfile
from zipfile import BadZipFile, ZipFile

import numpy as np
from scipy import signal
from scipy.io import wavfile

if __package__:
    from .nessti_envelopes import NESSTI_SHA256, WAV_STEMS, read_labels
    from .arousal_mapping import TOLERANCE, fit_strength_curve, score_references, strength_at
    from .plan_foreground_valence import parse_number, read_rows
    from .prepare_naturalistic_foreground import CATEGORIES, canonical_id, read_metadata, read_ratings
else:
    from nessti_envelopes import NESSTI_SHA256, WAV_STEMS, read_labels
    from arousal_mapping import TOLERANCE, fit_strength_curve, score_references, strength_at
    from plan_foreground_valence import parse_number, read_rows
    from prepare_naturalistic_foreground import CATEGORIES, canonical_id, read_metadata, read_ratings


SCRIPT_DIR = Path(__file__).resolve().parent
PROJECT_ROOT = SCRIPT_DIR.parents[1]
DEFAULT_OUTPUT = PROJECT_ROOT / "Assets/Resources/AffectToolkit/Layered"
RESOURCE_PREFIX = "AffectToolkit/Layered/"
RATE = 24_000
THEME_IDS = {"coast", "forest", "street", "station"}
SITE_IDS = {"coast-inlet", "coast-surf", "forest-canopy", "forest-bank",
            "street-traffic", "street-frontage", "station-hall", "station-platform"}
SHARP_FOREGROUND = {"nessti-parrot", "nessti-budgie", "nessti-grasshopper", "nessti-cicada"}
RENDER_ROLES = {"point", "texture"}
MIN_SCENE_FIT = .55


def read_json(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def input_path(root, relative):
    path = (root / relative).resolve()
    if not path.is_relative_to(root) or not path.is_file():
        raise ValueError(f"Missing input inside the data directory: {path}")
    return path


def arousal_fields(payload):
    records = payload["records"]
    features = np.asarray([record["features"] for record in records], dtype=float)
    arousal = np.asarray([record["rating"][1] for record in records], dtype=float)
    envelopes = np.asarray([record["envelope"] for record in records], dtype=float)
    seconds = float(payload["envelope_seconds"])
    if (seconds != 6 or envelopes.shape != (len(records), 120) or not np.isfinite(envelopes).all()
            or np.min(envelopes) < 0 or not np.isfinite(arousal).all() or np.max(np.abs(arousal)) > 1):
        raise ValueError("Expected the Emo-Soundscapes six-second recording map with finite normalized ratings.")

    levels = features[:, payload["feature_names"].index("level_dbfs")]
    knots, fitted = fit_strength_curve(arousal, levels)
    _, dense_levels = strength_at(np.linspace(-1, 1, 2001), knots, fitted)
    _, _, eligible = score_references(records, features, arousal)
    eligible &= np.max(envelopes, axis=1) > TOLERANCE
    if not eligible.any():
        raise ValueError("No reference passed the held-out arousal check.")

    references = []
    for index in np.flatnonzero(eligible):
        record, envelope = records[index], envelopes[index]
        references.append({"id": str(record["id"]), "arousal": float(arousal[index]),
                           "valence": float(record["rating"][0]), "sourceFile": record["name"],
                           "envelope": np.round(envelope / np.sqrt(np.mean(envelope ** 2)), 8).tolist()})
    return {"referenceSeconds": seconds, "arousalMin": -1, "arousalMax": 1,
            "levelDbfs": np.round(dense_levels, 8).tolist(), "references": references}


def load_mono(path, start=0.0, duration=None):
    if isinstance(path, Path) and path.suffix.lower() == ".flac":
        import soundfile
        values, rate = soundfile.read(path, dtype="float64")
    else:
        rate, values = wavfile.read(path)
    left = round(start * rate)
    right = len(values) if duration is None else left + round(duration * rate)
    if left < 0 or right > len(values) or right <= left:
        raise ValueError(f"Requested audio range is outside {path}.")
    samples = values[left:right].astype(np.float64)
    if np.issubdtype(values.dtype, np.signedinteger):
        samples /= -float(np.iinfo(values.dtype).min)
    elif values.dtype == np.uint8:
        samples = (samples - 128.) / 128.
    if samples.ndim == 2:
        samples = samples.mean(axis=1)
    if rate != RATE:
        divisor = math.gcd(rate, RATE)
        samples = signal.resample_poly(samples, RATE // divisor, rate // divisor)
    return samples


def make_pcm(samples, bed, soften):
    if bed:
        # Leave the recording's upper band intact and remove sub-bass rumble only.
        rumble = signal.butter(2, 25, "highpass", fs=RATE, output="sos")
        filtered = signal.sosfiltfilt(rumble, samples)
    else:
        highpass = signal.butter(2, 125, "highpass", fs=RATE, output="sos")
        lowpass = signal.butter(2, 2350, fs=RATE, output="sos")
        highpassed = signal.sosfiltfilt(highpass, samples)
        low = signal.sosfiltfilt(lowpass, highpassed)
        filtered = low + soften * (highpassed - low)
    rms = float(np.sqrt(np.mean(filtered ** 2)))
    peak = float(np.max(np.abs(filtered)))
    if not np.isfinite(rms) or rms <= TOLERANCE:
        raise ValueError("Cannot package a silent or non-finite audio source.")
    scaled = filtered * min(.0625 / rms, .8 / peak)
    return np.rint(scaled * 32767.).astype("<i2").tobytes()


def pack_clip(assets, clip_id, samples, *, bed=False, soften=.52):
    pcm = make_pcm(samples, bed, soften)
    digest = sha256(pcm).hexdigest()
    name = f"{clip_id}-{digest[:12]}"
    assets[f"{name}.bytes"] = pcm
    return {"id": clip_id, "resource": RESOURCE_PREFIX + name, "samples": len(pcm) // 2, "sha256": digest}


def soft_forest_wind(seconds, seed):
    """A continuous breeze with no tonal components, field events, or rapid gusts."""
    rng = np.random.default_rng(seed)
    samples = round(seconds * RATE)
    padded = samples + 2 * RATE
    body_filter = signal.butter(3, (90, 275), btype="bandpass", fs=RATE, output="sos")
    air_filter = signal.butter(2, (480, 1450), btype="bandpass", fs=RATE, output="sos")
    body = signal.sosfiltfilt(body_filter, rng.standard_normal(padded))[RATE:RATE + samples]
    air = signal.sosfiltfilt(air_filter, rng.standard_normal(padded))[RATE:RATE + samples]
    position = np.arange(samples) / (4 * RATE)
    control = rng.uniform(.95, 1.05, math.ceil(seconds / 4) + 1)
    knot = position.astype(int)
    blend = position - knot
    blend *= blend * (3 - 2 * blend)
    motion = control[knot] * (1 - blend) + control[knot + 1] * blend
    return motion * (body / np.std(body) + .16 * air / np.std(air))


def load_scenes(spec, root, assets):
    definitions = spec["themes"]
    if {theme["id"] for theme in definitions} != THEME_IDS or len(definitions) != len(THEME_IDS):
        raise ValueError("The source spec must cover coast, forest, street and station exactly once.")
    bed_manifest = None
    bed_records = {}
    if any(not theme.get("bed_source") for theme in definitions):
        bed_manifest = read_json(input_path(root, spec["eigenscape_manifest"]))
        bed_records = {row["file"]: row for row in bed_manifest["records"]}
    themes = []
    bank_dir = PROJECT_ROOT / "Training/ezaudio/grounded_bank"
    bank = None
    for definition in definitions:
        theme_id = definition["id"]
        bed_source = definition.get("bed_source")
        beds = []
        for bed in definition["beds"]:
            start, duration = bed["start_seconds"], bed["duration_seconds"]
            if duration < 20:
                raise ValueError(f"Provide at least 20 seconds of background audio for {theme_id}.")
            if "eigenscape_clip" in bed or "bundled_file" in bed:
                if "eigenscape_clip" in bed:
                    if bank is None:
                        bank = read_json(bank_dir / "manifest.json")
                    clip_id = bed["eigenscape_clip"]
                    if clip_id not in bank["roles"][theme_id]["bed"]:
                        raise ValueError(f"Unknown {theme_id} EigenScape bed: {clip_id}")
                    source = bank["sources"][clip_id]
                    path = input_path(bank_dir, source["file"])
                    checksum = source["flac_sha256"]
                    metadata = dict(displayName=source["location"], sourceUrl=bank["source"],
                                    sourceCredit=bank["authors"], license=bank["license"],
                                    source=source["archive_member"], startSeconds=source["start_seconds"] + start)
                else:
                    path = input_path(PROJECT_ROOT, bed["bundled_file"])
                    checksum = bed["file_sha256"]
                    clip_id = path.stem
                    metadata = dict(displayName=bed["name"], sourceUrl=bed["source_url"],
                                    sourceCredit=bed["attribution"], license=bed["license"],
                                    source=bed["bundled_file"], startSeconds=bed["recording_start_seconds"] + start)
                if sha256(path.read_bytes()).hexdigest() != checksum:
                    raise ValueError(f"Field recording differs from its manifest: {path}.")
                clip = pack_clip(assets, clip_id, load_mono(path, start, duration), bed=True)
                clip.update(metadata, durationSeconds=duration, sourceCategory=bed["source_category"])
                beds.append(clip)
                continue
            if bed.get("generator") == "soft-forest-wind-v1":
                if theme_id != "forest" or not bed_source or start != 0 or type(bed["seed"]) is not int:
                    raise ValueError("The soft wind generator requires a forest bed, a zero start and a fixed integer seed.")
                clip = pack_clip(assets, bed["id"], soft_forest_wind(duration, bed["seed"]), bed=True)
                clip.update(displayName=bed["name"], sourceCategory=bed_source, source=bed["generator"],
                            startSeconds=start, durationSeconds=duration, synthesisSeed=bed["seed"])
                beds.append(clip)
                continue
            path = input_path(root, bed["path"])
            digest = sha256(path.read_bytes()).hexdigest()
            if bed_source:
                if (not all(isinstance(bed[key], str) and bed[key].strip()
                            for key in ("name", "source_url", "attribution", "license")) or
                        bed["wav_sha256"].lower() != digest):
                    raise ValueError(f"The {theme_id} single-source recording differs from its manifest: {path}.")
                metadata = {"displayName": bed["name"], "sourceCategory": bed_source,
                            "sourceUrl": bed["source_url"], "sourceCredit": bed["attribution"], "license": bed["license"]}
            else:
                record = bed_records[path.name]
                if record["scene"] != theme_id or record["wav_sha256"].lower() != digest:
                    raise ValueError(f"EigenScape file does not match the {theme_id} manifest: {path}.")
                metadata = {"displayName": record["source_metadata"]["Location"]}
            audio = load_mono(path, start, duration)
            clip = pack_clip(assets, path.stem, audio, bed=True)
            clip.update(metadata, source=bed["path"], startSeconds=start, durationSeconds=duration)
            beds.append(clip)
        if any("site_id" in bed for bed in definition["beds"]):
            for source, clip in zip(definition["beds"], beds, strict=True):
                site = source.get("site_id", "")
                if not site.startswith(theme_id + "-"):
                    raise ValueError(f"Missing or invalid listening site for {clip['id']}: {site}")
                clip["siteId"] = site
        minimum_beds = 1 if bed_source else 2
        if len(beds) < minimum_beds or len({clip["id"] for clip in beds}) != len(beds):
            raise ValueError(f"Provide at least {minimum_beds} unique beds for {theme_id}.")
        theme = {"id": theme_id, "beds": beds}
        if definition.get("steady_bed_envelope") is True:
            theme["steadyBedEnvelope"] = True
        fade_distance = definition.get("foreground_valence_fade_distance", 0)
        if type(fade_distance) not in (int, float) or not 0 <= fade_distance <= 2:
            raise ValueError(f"Invalid foreground valence fade distance for {theme_id}.")
        if fade_distance:
            theme["foregroundValenceFadeDistance"] = float(fade_distance)
        themes.append(theme)
    provenance = ({key: bed_manifest[key] for key in ("record", "source_doi", "attribution", "license", "license_url")}
                  if bed_manifest else None)
    return themes, provenance


def foreground_definitions(spec):
    if spec["schema_version"] >= 2:
        return spec["foreground"]
    # Preserve the scene-pool layout when building from an existing v1 source spec.
    matches = {}
    for theme in spec["themes"]:
        for clip_id in theme["foreground_clip_ids"]:
            matches.setdefault(clip_id, {})[theme["id"]] = 1.
    return [{"clip_id": clip_id, "render_role": "point", "scenes": scenes} for clip_id, scenes in matches.items()]


def naturalistic_sources(spec, root, definitions):
    selected = [entry for entry in definitions if "naturalistic_member" in entry]
    if not selected:
        return {}, None
    release = spec["naturalistic"]
    archive_path = input_path(root, release["archive"])
    ratings_path = input_path(root, release["ratings"])
    if (sha256(archive_path.read_bytes()).hexdigest() != release["archive_sha256"] or
            sha256(ratings_path.read_bytes()).hexdigest() != release["ratings_sha256"]):
        raise ValueError("The Naturalistic WAV archive or author ratings differ from the pinned release.")
    ratings = read_ratings(ratings_path)
    metadata = read_metadata(input_path(root, release["metadata"]))
    sources = {}
    with ZipFile(archive_path) as archive:
        for entry in selected:
            member = entry["naturalistic_member"]
            key = canonical_id(Path(member).stem)
            clip_id = entry["clip_id"]
            if clip_id != f"naturalistic-{key.lower()}":
                raise ValueError(f"Naturalistic clip ID and WAV do not match: {clip_id} and {member}.")
            data = archive.read(member)
            if sha256(data).hexdigest() != entry["wav_sha256"]:
                raise ValueError(f"Naturalistic WAV does not match its pinned hash: {member}.")
            valence, startlingness = ratings[key]
            description, credit = metadata[key]
            if startlingness > 5 and "sites" not in entry:
                raise ValueError(f"{clip_id} exceeds the 5/10 startlingness screen.")
            sources[clip_id] = (load_mono(BytesIO(data)), {
                "displayName": description, "source": f"{release['archive']}#{member}",
                "sourceCredit": credit, "category": CATEGORIES[key[:2]], "ratingDataset": "Naturalistic Sound Dataset",
                "ratingSourceUrl": release["study"], "rawValence": valence, "rawActivation": startlingness, "ratingScale": "0..10",
                "valence": (valence - 5) / 5, "activationKind": "startlingness", "activation": (startlingness - 5) / 5,
            })
    provenance = {key: release[key] for key in ("release", "study", "license", "archive_sha256", "ratings_sha256")}
    return sources, provenance


def aad_sources(spec, root, definitions):
    selected = [entry for entry in definitions if "aad_id" in entry]
    if not selected:
        return {}, None
    release = spec["aad"]
    path = input_path(root, release["ratings"])
    if sha256(path.read_bytes()).hexdigest() != release["ratings_sha256"]:
        raise ValueError("The AAD author ratings differ from the pinned release.")
    ratings = {}
    with path.open(newline="", encoding="utf-8-sig") as handle:
        next(handle)  # The official CSV has a banner before the header.
        for row in csv.DictReader(handle):
            identifier = row["Sound ID"].strip()
            if identifier.isdecimal():
                number = int(identifier)
                if number in ratings:
                    raise ValueError(f"Duplicate AAD Sound ID {number}.")
                ratings[number] = row

    sources = {}
    for entry in selected:
        number = entry["aad_id"]
        clip_id = entry["clip_id"]
        if clip_id != f"aad-{number:03d}" or entry["aad_file"] != f"{number}.wav":
            raise ValueError(f"AAD clip identifier {clip_id} does not match rating row {number}.")
        row = ratings[number]
        valence = parse_number(row["Average Valence"], f"{clip_id} valence")
        arousal = parse_number(row["Average Arousal"], f"{clip_id} arousal")
        if not (0 <= valence <= 1 and 0 <= arousal <= (1 if "sites" in entry else .5)):
            raise ValueError(f"{clip_id} has an invalid valence or arousal for this pool.")
        relative = Path(release["audio_root"]) / entry["aad_file"]
        data = input_path(root, relative).read_bytes()
        if sha256(data).hexdigest() != entry["wav_sha256"]:
            raise ValueError(f"AAD WAV does not match its pinned hash: {relative}.")
        samples = load_mono(BytesIO(data))
        if len(samples) > RATE * 9:
            raise ValueError(f"AAD WAV exceeds the 9-second foreground limit: {relative}.")
        sources[clip_id] = (samples, {
            "displayName": row["Descriptor"], "source": relative.as_posix(), "ratingDataset": "AAD",
            "sourceCredit": "BBC Sound Effects, standardized by the AAD authors",
            "ratingSourceUrl": release["release"], "rawValence": valence, "rawActivation": arousal, "ratingScale": "0..1",
            "category": entry["category"], "valence": 2 * valence - 1,
            "arousal": 2 * arousal - 1, "activationKind": "arousal", "activation": 2 * arousal - 1,
        })
    provenance = {key: release[key] for key in ("release", "license", "source_terms", "ratings_sha256")}
    return sources, provenance


def load_foreground(spec, root, assets):
    score_fields = ("clip_id", "audio_path", "category", "valence", "activation", "activation_kind")
    _, ratings = read_rows(input_path(root, spec["nessti_manifest"]), score_fields)
    by_id = {row["clip_id"]: row for row in ratings}
    if len(by_id) != len(ratings):
        raise ValueError("The NESSTI ratings contain duplicate clip IDs.")
    nessti_labels = {}
    if "nessti_archive" in spec:
        archive_path = input_path(root, spec["nessti_archive"])
        if sha256(archive_path.read_bytes()).hexdigest() != NESSTI_SHA256:
            raise ValueError("Unexpected NESSTI release.")
        with ZipFile(archive_path) as archive:
            for name, va in read_labels(archive.read("NESSTI/NESSTI_data_norms.xlsx")).items():
                nessti_labels["nessti-" + WAV_STEMS.get(name, name)] = va

    definitions = foreground_definitions(spec)
    supplements, naturalistic = naturalistic_sources(spec, root, definitions)
    aad_clips, aad = aad_sources(spec, root, definitions)
    supplements.update(aad_clips)
    marcell = None
    if any("marcell_id" in entry for entry in definitions):
        if __package__:
            from .marcell_foreground import marcell_sources
        else:
            from marcell_foreground import marcell_sources
        marcell_clips, marcell = marcell_sources(spec, root, definitions)
        supplements.update(marcell_clips)
    foreground = {}
    counts = dict.fromkeys(THEME_IDS, 0)
    for definition in definitions:
        clip_id, role, scenes = definition["clip_id"], definition["render_role"], definition["scenes"]
        if clip_id in foreground or (clip_id not in by_id and clip_id not in supplements):
            raise ValueError(f"Expected a unique human-rated foreground clip ID, got {clip_id!r}.")
        if role not in RENDER_ROLES:
            raise ValueError(f"Invalid render role for {clip_id}: {role!r}.")
        if not isinstance(scenes, dict) or not scenes or scenes.keys() - THEME_IDS:
            raise ValueError(f"Provide valid scene matches for {clip_id}.")

        matches = []
        for scene, fit in sorted(scenes.items()):
            if type(fit) not in (int, float) or not MIN_SCENE_FIT <= fit <= 1:
                raise ValueError(f"{clip_id} scene fit for {scene} must be within {MIN_SCENE_FIT} and 1.")
            matches.append({"id": scene, "fit": float(fit)})
            counts[scene] += 1

        if clip_id in supplements:
            samples, metadata = supplements[clip_id]
        else:
            row = by_id[clip_id]
            valence = parse_number(row["valence"], f"{clip_id} valence", normalized=True)
            arousal = parse_number(row["activation"], f"{clip_id} arousal", normalized=True)
            if nessti_labels and not np.allclose(nessti_labels[clip_id], (valence, arousal), rtol=0, atol=1e-7):
                raise ValueError(f"{clip_id} ratings differ from the official NESSTI Study 1 workbook.")
            if row["activation_kind"] != "arousal" or (arousal > 0 and "sites" not in definition):
                raise ValueError(f"{clip_id} is outside the measured low-arousal foreground pool.")
            filename = PureWindowsPath(row["audio_path"]).name
            relative = Path(spec["nessti_audio_root"]) / filename
            path = input_path(root, relative)
            if "wav_sha256" in definition and sha256(path.read_bytes()).hexdigest() != definition["wav_sha256"]:
                raise ValueError(f"NESSTI WAV does not match its pinned hash: {relative}.")
            samples = load_mono(path)
            metadata = {"displayName": path.stem, "source": relative.as_posix(), "category": row["category"],
                        "arousal": arousal, "valence": valence}
            if spec["schema_version"] >= 3:
                metadata.update(ratingDataset="NESSTI", activationKind="arousal", activation=arousal,
                                ratingSourceUrl=spec["nessti_study"], rawValence=round(5-4*valence, 5),
                                rawActivation=round(5-4*arousal, 5), ratingScale="1..9 (lower = pleasant/activated)")
        sharp = definition.get("sharp", clip_id in SHARP_FOREGROUND)
        clip = pack_clip(assets, clip_id, samples, soften=.30 if sharp else .52)
        clip.update(metadata, sharp=sharp)
        if spec["schema_version"] >= 2:
            clip.update(renderRole=role, sceneMatches=matches)
        if "source_group" in definition:
            clip["sourceGroup"] = definition["source_group"]
        if "sites" in definition:
            clip.update(siteIds=definition["sites"], labelZh=definition["label_zh"])
        if "wav_sha256" in definition:
            clip["originalSha256"] = definition["wav_sha256"]
        foreground[clip_id] = clip

    for scene, count in sorted(counts.items()):
        if count < 2:
            raise ValueError(f"Provide at least two different foreground clips for {scene}.")
    provenance = {name: origin for name, origin in (("naturalistic", naturalistic), ("aad", aad), ("marcell", marcell))
                  if origin is not None}
    return foreground, provenance


def build_pack(data_root, spec_path, map_path, output, with_marcell=False):
    spec = read_json(spec_path)
    manifests = list(spec.get("foreground_manifests", []))
    if with_marcell:
        manifests.append("marcell-site-foreground.json")
    for manifest in manifests:
        for entry in read_json(input_path(spec_path.resolve().parent, manifest)):
            sites = entry["sites"]
            if (not isinstance(sites, list) or not sites or len(set(sites)) != len(sites) or set(sites) - SITE_IDS
                    or {site.split("-")[0] for site in sites} != set(entry["scenes"])
                    or not entry["label_zh"].strip() or not entry["source_group"].strip() or not entry["wav_sha256"]):
                raise ValueError(f"Invalid site, recording identity or label for {entry['clip_id']}.")
            spec["foreground"].append(entry)
    version = spec["schema_version"]
    if type(version) is not int or version not in (1, 2, 3):
        raise ValueError("Unsupported layered source spec schema version.")
    mapping = read_json(map_path)
    model = arousal_fields(mapping)
    assets = {}
    themes, eigenscape = load_scenes(spec, data_root, assets)
    foreground, supplemental_provenance = load_foreground(spec, data_root, assets)
    provenance = {"nessti": {"release": spec["nessti_release"], "study": spec["nessti_study"]},
                  "arousal": {"dataset": "Emo-Soundscapes originals", "archiveSha256": mapping["archive_sha256"]}}
    if eigenscape is not None:
        provenance["eigenscape"] = eigenscape
    catalog = {"schemaVersion": version, "sampleRate": RATE, **model, "themes": themes, "provenance": provenance}
    provenance.update(supplemental_provenance)
    if version >= 2:
        provenance["sceneFit"] = {"source": "Designer-annotated context fit", "minimumFit": MIN_SCENE_FIT}
        catalog["foreground"] = list(foreground.values())
    else:
        for theme, definition in zip(themes, spec["themes"], strict=True):
            theme["foreground"] = [foreground[clip_id] for clip_id in definition["foreground_clip_ids"]]
    assets["catalog.json"] = (json.dumps(catalog, allow_nan=False, ensure_ascii=False, separators=(",", ":")) + "\n").encode("utf-8")

    output.mkdir(parents=True, exist_ok=True)
    # Content-based names keep the old catalog valid until the new one is published.
    with tempfile.TemporaryDirectory(dir=output.parent, prefix=".layered-") as temporary:
        staging = Path(temporary)
        for name, data in assets.items():
            target = output / name
            if target.is_file() and target.read_bytes() == data:
                continue
            source = staging / name
            source.write_bytes(data)
            source.replace(target)
    return catalog


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--data-root", type=Path, default=PROJECT_ROOT.parent / "AffectRouteData")
    parser.add_argument("--spec", type=Path, default=SCRIPT_DIR / "unity-scene-sources.json")
    parser.add_argument("--map", type=Path, help="Existing Emo-Soundscapes map.json")
    parser.add_argument("--output", type=Path, default=DEFAULT_OUTPUT)
    parser.add_argument("--with-marcell", action="store_true", help="Include locally acquired Marcell research recordings.")
    args = parser.parse_args()
    root = args.data_root.resolve()
    map_path = args.map or root / "Emo-Soundscapes-VA-Map-1127" / "map.json"
    try:
        catalog = build_pack(root, args.spec, map_path, args.output.resolve(), args.with_marcell)
    except (BadZipFile, KeyError, OSError, TypeError, ValueError) as error:
        parser.error(str(error))
    foreground = catalog.get("foreground")
    if foreground is not None:
        print(f"Shared foreground bank: {len(foreground)} rated clips")
    for theme in catalog["themes"]:
        scene = theme["id"]
        count = (len(theme["foreground"]) if foreground is None else
                 sum(any(match["id"] == scene for match in clip["sceneMatches"]) for clip in foreground))
        print(f"{scene}: {len(theme['beds'])} beds, {count} eligible foreground clips")
    print(f"Prepared {len(catalog['references'])} arousal references in {args.output.resolve()}")


if __name__ == "__main__":
    main()
