"""Serve actual EzAudio locally. The model is shared; GPU renders are serialized."""
import argparse
from collections import OrderedDict
import hashlib
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
from pathlib import Path
import threading
import traceback

from runtime import DEFAULT_ROOT, SCENES, STEPS, UNITY_RATE, checkpoint_path, render, sha256_file, validate_request, wav_bytes
from route_spectra import TABLE, route_controls
from scene_edit import transfer_edit, validate_route
from solo import generate_track, window_bytes


class ModelServer:
    def __init__(self, root):
        self.root = root
        self.engine = None
        self.ready = False
        self.error = ""
        self.variant = None
        self.lock = threading.Lock()
        self.adapter = checkpoint_path(root)
        self.solo_adapter = checkpoint_path(root, "solo-lora.pt")
        self.solo_tracks = OrderedDict()
        self.adapter_hash = ""
        self.cache = OrderedDict()
        self.recordings = None
        self.recording_error = ""

    def load(self):
        try:
            from engine import EzAudioEngine
            self.engine = EzAudioEngine(self.root)
            try:
                from grounded import GroundedRenderer
                self.recordings = GroundedRenderer(self.root)
            except Exception as exc:
                self.recording_error = str(exc)
                traceback.print_exc()
            self.ready = True
        except Exception as exc:
            self.error = str(exc)
            traceback.print_exc()

    def status(self):
        return {"ready": self.ready, "pretrained": self.ready, "eigenscape": self.ready and self.adapter.is_file(),
                "solo": self.ready and self.solo_adapter.is_file(),
                "grounded": self.ready and self.recordings is not None and self.adapter.is_file(),
                "groundedError": self.recording_error, "scenes": list(SCENES), "error": self.error, "steps": STEPS}

    def generate(self, request):
        scene, variant, seed, envelope = validate_request(request)
        if not self.ready:
            raise RuntimeError(self.error or "Model is loading.")
        with self.lock:
            if variant != self.variant:
                adapter = self.adapter if variant in ("eigenscape","grounded") else None
                if variant == "solo":
                    adapter = self.solo_adapter
                if adapter is not None and not adapter.is_file():
                    raise RuntimeError(f"Missing model adapter: {adapter.name}")
                self.variant = None
                self.engine.set_adapter(adapter)
                self.adapter_hash = sha256_file(adapter) if adapter else ""
                self.variant = variant
            if variant == "solo":
                route_seed, start, points = validate_route(request)
                key = (self.adapter_hash, scene, route_seed, tuple((p["t"],p["v"],p["a"]) for p in points))
                if key not in self.solo_tracks:
                    self.solo_tracks[key] = generate_track(self.engine, scene, route_seed, points, self.adapter_hash)
                    if len(self.solo_tracks) > 3:
                        self.solo_tracks.popitem(last=False)
                self.solo_tracks.move_to_end(key)
                source, context_seed, context_rank, pcm, *selection = self.solo_tracks[key]
                headers = {"X-Solo-Source": source, "X-Solo-Adapter-SHA256": self.adapter_hash}
                if context_seed >= 0 and context_rank > 0:
                    headers["X-Solo-Context-Seed"] = str(context_seed)
                    headers["X-Solo-Context-Rank"] = str(context_rank)
                if selection:
                    strategy, noise_seed, output_rank = selection
                    headers.update({"X-Solo-Strategy": strategy, "X-Solo-Noise-Seed": str(noise_seed),
                                    "X-Solo-Output-Rank": str(output_rank)})
                return window_bytes(pcm, start), headers
            route_key = json.dumps(request.get("routePoints"),sort_keys=True) if variant=="grounded" else ""
            key = (variant, self.adapter_hash, scene, seed, tuple(envelope), route_key,
                   request.get("routeSeed"), request.get("windowStartSeconds"))
            if key in self.cache:
                self.cache.move_to_end(key)
                return self.cache[key]
            headers = {"X-EigenScape-Adapter-SHA256":self.adapter_hash} if self.adapter_hash else {}
            if variant == "grounded":
                if self.recordings is None:
                    raise RuntimeError(self.recording_error or "The recording bank is unavailable.")
                route_seed, start, points = validate_route(request)
                controls = route_controls(points)
                source = self.recordings.render(scene,route_seed,start,points,controls)
                recon, edit = self.engine.edit_field_audio(SCENES[scene]["prompt"],source,envelope,seed%2**32)
                audio = transfer_edit(source,recon,edit)
                headers["X-Grounded-Bank-SHA256"] = hashlib.sha256(
                    (self.recordings.fingerprint+sha256_file(TABLE)).encode("ascii")).hexdigest()
                details = self.recordings.source_details(scene,route_seed)
                headers["X-Grounded-Sources"] = ",".join(f for role in details.values() for f in role["files"])
                headers["X-Grounded-References"] = ",".join(dict.fromkeys(r["referenceId"] for r in controls
                                                           if start<=r["time"]<=start+5))
            else:
                audio = render(self.engine,request)
            response = (wav_bytes(audio,UNITY_RATE),headers)
            self.cache[key] = response
            if len(self.cache) > 64:
                self.cache.popitem(last=False)
            return response


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", type=Path, default=DEFAULT_ROOT)
    parser.add_argument("--port", type=int, default=8766)
    args = parser.parse_args()
    backend = ModelServer(args.root)

    class Handler(BaseHTTPRequestHandler):
        def reply(self, status, data, mime="application/json", extra_headers=None):
            if mime == "application/json":
                data = json.dumps(data, ensure_ascii=False).encode("utf-8")
            self.send_response(status)
            self.send_header("Content-Type", mime)
            self.send_header("Content-Length", str(len(data)))
            for key,value in (extra_headers or {}).items():
                self.send_header(key,value)
            self.end_headers()
            try:
                self.wfile.write(data)
            except (BrokenPipeError, ConnectionResetError, ConnectionAbortedError):
                pass

        def do_GET(self):
            if self.path == "/v1/status":
                self.reply(200, backend.status())
            else:
                self.reply(404, {"error": "Unknown endpoint."})

        def do_POST(self):
            if self.path != "/v1/render":
                self.reply(404, {"error": "Unknown endpoint."})
                return
            try:
                size = int(self.headers.get("Content-Length", "0"))
                if not 0 < size <= 16384:
                    raise ValueError("Expected a small JSON request.")
                request = json.loads(self.rfile.read(size))
                validate_request(request)
            except (ValueError, TypeError, OverflowError) as exc:
                self.reply(400, {"error": str(exc)})
                return
            try:
                data, headers = backend.generate(request)
            except Exception as exc:
                traceback.print_exc()
                self.reply(503, {"error": str(exc)})
                return
            self.reply(200, data, "audio/wav", headers)

    httpd = ThreadingHTTPServer(("127.0.0.1", args.port), Handler)
    threading.Thread(target=backend.load, daemon=True).start()
    print(f"EzAudio listening on http://127.0.0.1:{args.port}", flush=True)
    try:
        httpd.serve_forever()
    finally:
        httpd.server_close()


if __name__ == "__main__":
    main()
