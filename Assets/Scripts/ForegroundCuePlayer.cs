using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using UnityEngine;

namespace SmaAudioSpace
{
    // Stage the whole recording's cast before playback. The transport only moves these objects.
    internal sealed class ForegroundCuePlayer : MonoBehaviour
    {
        private static readonly string[] Coast = { "nessti-ocean", "nessti-waterbubbling", "naturalistic-tr24" };
        private static readonly string[] Forest = { "nessti-frog", "naturalistic-nw1", "nessti-owl", "aad-370",
            "nessti-bat", "aad-349", "nessti-cricket", "aad-001", "nessti-footsteps" };
        private static readonly string[] Street = { "nessti-bicycle", "naturalistic-tr25", "aad-577",
            "nessti-pigeon", "nessti-door", "nessti-footsteps" };
        private static readonly string[] Station = { "nessti-train", "aad-317", "nessti-door", "naturalistic-me20", "nessti-footsteps" };
        private const int EnvelopeRate = 50;

        private sealed class Resident
        {
            internal string id;
            internal bool onForestFloor, dryForestFloor;
            internal ForegroundCueShapes shape;
            internal Vector3 anchor;
            internal float yaw, restRoll, activity, oscillator, travel, travelRange, speed, facing, direction = 1;
            internal Vector4 fixture;
            internal float[] path;
        }

        private sealed class Cue
        {
            internal Resident source;
            internal LayeredForegroundEvent recording;
            internal ForegroundMotion motion;
            internal float start, end, peak;
            internal float[] doorPhase;
            internal string caption;
            internal bool current;

            internal void PrepareDoor()
            {
                if (motion != ForegroundMotion.Door && motion != ForegroundMotion.RailDoor) return;
                var rms = recording.visualRms;
                if (rms == null || rms.Length == 0 || peak <= .00001f) return;
                // An open-and-close gesture follows accumulated acoustic energy. If the
                // recording pauses midway, the leaf holds its angle until the next sound.
                doorPhase = new float[rms.Length + 1];
                for (int i = 0; i < rms.Length; i++) doorPhase[i + 1] = doorPhase[i] + rms[i];
                float total = Mathf.Max(.00001f, doorPhase[rms.Length]);
                for (int i = 1; i < doorPhase.Length; i++) doorPhase[i] /= total;
            }

            internal float Strength(float time)
            {
                float t = time - start, length = end - start;
                if (t <= 0 || t >= length) return 0;
                float fade = Mathf.SmoothStep(0, 1, Mathf.Min(t, length - t) / Mathf.Min(.14f, length * .35f));
                var rms = recording.visualRms;
                if (rms == null || rms.Length == 0)
                {
                    // Imported scores without transient PCM envelopes retain their recorded window and gain.
                    return fade * Mathf.Clamp01(recording.directRmsBeforeMaster * 16);
                }
                float index = Mathf.Clamp(t * EnvelopeRate - .5f, 0, rms.Length - 1);
                int left = (int)index;
                float value = Mathf.Lerp(rms[left], rms[Mathf.Min(left + 1, rms.Length - 1)], index - left);
                return fade * Mathf.Sqrt(Mathf.Clamp01(value / Mathf.Max(.018f, peak)));
            }
        }

        private readonly Dictionary<string, Resident> residents = new Dictionary<string, Resident>();
        private readonly List<Cue> cues = new List<Cue>();
        private readonly StringBuilder captions = new StringBuilder();
        [SerializeField, HideInInspector] private Material sourceMaterial;
        private string theme;
        private int? boundSeed;
        private string boundSite;
        private float lastTime = -1;
        private int lastNext = -2;
        private bool respondingLastFrame;
        internal string Summary { get; private set; } = "";
        internal static float StartOf(LayeredForegroundEvent e) => Mathf.Max(0, e.startSeconds);
        internal static float EndOf(LayeredForegroundEvent e, float length) =>
            Mathf.Clamp(e.startSeconds + e.durationSeconds + e.reflectionTailSeconds, 0, length);

        internal void SetTheme(string id)
        {
            if (string.IsNullOrEmpty(id) || theme == id) return;
            Bind(null);
            theme = id;
            foreach (Transform child in transform) child.gameObject.SetActive(child.name == id);
        }

        private void SetCast(AffectRouteScore score)
        {
            var required = ResidentIds(score);
            var group = transform.Find(theme);
            if (required.Length == 0 && !group) return;
            if (!group)
            {
                group = new GameObject(theme).transform;
                group.SetParent(transform, false);
            }
            bool sameCondition = boundSeed == score.seed && boundSite == score.layeredSiteId;
            foreach (Transform child in group)
                if (Array.IndexOf(required, child.name) < 0) child.gameObject.SetActive(false);
            var previous = new Dictionary<string, Resident>(residents);
            residents.Clear();
            boundSeed = score.seed;
            boundSite = score.layeredSiteId;
            if (!sourceMaterial) sourceMaterial = new Material(Resources.Load<Shader>("ForegroundHabitat")) { name = "Listening site residents" };
            foreach (string key in required)
            {
                if (!sameCondition || !previous.TryGetValue(key, out var actor))
                {
                    var existing = group.Find(key);
                    var shape = existing ? existing.GetComponent<ForegroundCueShapes>() : ForegroundCueShapes.Create(key, group, sourceMaterial);
                    actor = Place(key, theme, shape);
                    if (!string.IsNullOrEmpty(boundSite)) PlaceAtSite(actor, score);
                }
                actor.shape.gameObject.SetActive(true);
                residents.Add(key, actor);
                ApplyPose(actor);
            }
        }

        internal static string[] ResidentIds(string theme) => theme switch
        {
            "coast" => Coast, "forest" => Forest, "street" => Street, "station" => Station, _ => Array.Empty<string>()
        };

        private static string VisualRecording(string clipId) => clipId switch
        {
            "naturalistic-nw16" or "naturalistic-nw18" or "marcell-ocean" or "aad-316" or "aad-562" => "nessti-ocean",
            "nessti-river" or "marcell-river" or "aad-176" => "naturalistic-nw1",
            "naturalistic-tr20" or "marcell-train" or "aad-522" => "nessti-train",
            "aad-165" => "aad-317",
            "aad-758" => "naturalistic-tr24",
            "marcell-owl" => "nessti-owl",
            "marcell-crickets" => "nessti-cricket",
            "marcell-frog" => "nessti-frog",
            "marcell-doorclos" or "aad-532" => "nessti-door",
            "marcell-coindrop" or "naturalistic-cg48" => "nessti-coin",
            "naturalistic-tr27" or "naturalistic-tr28" or "marcell-motorcyc" => "naturalistic-tr25",
            "nessti-car" or "naturalistic-tr30" or "naturalistic-tr36" => "aad-577",
            _ => clipId
        };

        // Scores from the original all-assets stage carry no site ID. Reopen them in that layout.
        internal static string[] ResidentIds(AffectRouteScore score)
        {
            var allowed = ResidentIds(score.themeId);
            if (string.IsNullOrEmpty(score.layeredSiteId)) return allowed;
            var actual = new HashSet<string>(StringComparer.Ordinal);
            foreach (var e in score.layeredForeground) actual.Add(ForegroundCueShapes.ResidentId(VisualRecording(e.clipId)));
            // The paired omission edits the audio and motion, keeping the same physical scene.
            if (!string.IsNullOrEmpty(score.omittedForegroundId))
                actual.Add(ForegroundCueShapes.ResidentId(VisualRecording(score.omittedForegroundId)));
            return Array.FindAll(allowed, actual.Contains);
        }

        internal LayeredStudy.RestingSource[] CaptureRestingSources() =>
            residents.Values.OrderBy(r => r.id, StringComparer.Ordinal).Select(r => new LayeredStudy.RestingSource
                { id = r.id, travel = r.travel, oscillator = r.oscillator, facing = r.facing }).ToArray();

        internal void RestoreRestingSources(LayeredStudy.RestingSource[] positions)
        {
            foreach (var resident in residents.Values)
            {
                var pose = positions?.FirstOrDefault(p => p.id == resident.id);
                resident.travel = Mathf.Clamp(pose?.travel ?? 0, 0, resident.travelRange);
                resident.oscillator = pose?.oscillator ?? 0;
                resident.facing = pose?.facing ?? 0;
            }
            HideActors();
        }

        internal void Bind(AffectRouteScore score)
        {
            cues.Clear();
            lastNext = -2;
            Summary = "";
            HideActors();
            if (score?.layeredForeground == null)
            {
                foreach (var resident in residents.Values) resident.shape.gameObject.SetActive(false);
                residents.Clear(); boundSeed = null; boundSite = null;
                return;
            }
            if (theme != score.themeId) SetTheme(score.themeId);
            SetCast(score);
            foreach (var resident in residents.Values) resident.path = null;
            foreach (var item in score.layeredForeground.OrderBy(e => e.startSeconds))
            {
                float start = StartOf(item), end = EndOf(item, score.seconds);
                if (end <= start) continue;
                string visual = VisualRecording(item.clipId);
                residents.TryGetValue(ForegroundCueShapes.ResidentId(visual), out var source);
                var cue = new Cue
                {
                    recording = item, source = source, motion = ForegroundCueShapes.MotionFor(visual),
                    start = start, end = end, peak = item.visualRms?.DefaultIfEmpty(0).Max() ?? 0,
                    caption = item.Label + "（" + start.ToString("0.0", CultureInfo.InvariantCulture) + " 秒起）"
                };
                cue.PrepareDoor();
                cues.Add(cue);
                if (source == null || source.speed == 0 || cue.motion == ForegroundMotion.RailDoor) continue;
                source.path ??= new float[score.seconds * EnvelopeRate + 1];
                int endFrame = Mathf.Min(source.path.Length - 1, Mathf.CeilToInt(end * EnvelopeRate));
                for (int frame = Mathf.CeilToInt(start * EnvelopeRate); frame <= endFrame; frame++)
                    source.path[frame] = Mathf.Max(source.path[frame], cue.Strength(frame / (float)EnvelopeRate) * source.speed);
            }
            // Keep the shared passenger carriage stopped for its door recording, even when a
            // second rail sound overlaps. Other sources continue on their own tracks.
            foreach (var cue in cues)
            {
                if (cue.motion != ForegroundMotion.RailDoor || cue.source?.path == null) continue;
                int first = Mathf.Max(0, Mathf.FloorToInt(cue.start * EnvelopeRate));
                int last = Mathf.Min(cue.source.path.Length - 1, Mathf.CeilToInt(cue.end * EnvelopeRate));
                Array.Clear(cue.source.path, first, last - first + 1);
            }
            foreach (var resident in residents.Values)
            {
                var path = resident.path;
                if (path == null) continue;
                float distance = 0, previousSpeed = 0;
                for (int i = 0; i < path.Length; i++)
                {
                    float speed = path[i];
                    distance += .5f * (speed + previousSpeed) / EnvelopeRate;
                    previousSpeed = speed;
                    path[i] = distance;
                }
                if (distance > resident.travelRange)
                    for (int i = 0; i < path.Length; i++) path[i] *= resident.travelRange / distance;
            }
            Present(0, false, false);
        }

        // Kept as the transport stop hook. Only the response is reset; the scenery stays in place.
        internal void HideActors()
        {
            foreach (var resident in residents.Values)
            {
                resident.activity = 0;
                resident.fixture = Vector4.zero;
                ApplyPose(resident);
            }
            foreach (var cue in cues) cue.current = false;
            respondingLastFrame = false;
            lastTime = -1;
            lastNext = -2;
        }

        internal void Present(float seconds, bool playing, bool show)
        {
            bool respond = playing && show;
            bool restart = playing && (lastTime < 0 || seconds < lastTime);
            float dt = restart || !respond || !respondingLastFrame ? 0 : Mathf.Max(0, seconds - lastTime);
            foreach (var resident in residents.Values)
            {
                resident.activity = 0;
                resident.fixture = Vector4.zero;
                if (restart) resident.direction = resident.travel <= resident.travelRange * .5f ? 1 : -1;
            }
            int next = -1;
            bool changed = false;
            for (int i = 0; i < cues.Count; i++)
            {
                var cue = cues[i];
                bool current = playing && seconds >= cue.start && seconds < cue.end;
                changed |= current != cue.current;
                cue.current = current;
                if (next < 0 && !current && seconds <= cue.start) next = i;
                if (!current || !respond || cue.source == null) continue;
                float strength = cue.Strength(seconds);
                var actor = cue.source;
                actor.activity = Mathf.Max(actor.activity, strength);
                // Hinges and car doors make one complete gesture; combustion, calls and
                // other repeated sounds follow the detailed recording envelope.
                float progress = cue.doorPhase != null ? SamplePath(cue.doorPhase, seconds - cue.start)
                    : (seconds - cue.start) / (cue.end - cue.start);
                float magnitude = cue.recording.visualRms == null ? cue.recording.directRmsBeforeMaster : cue.peak;
                float action = Mathf.Sin(Mathf.PI * progress) * Mathf.Clamp01(magnitude * 130);
                switch (cue.motion)
                {
                    case ForegroundMotion.Door: actor.fixture.x = Mathf.Max(actor.fixture.x, action); break;
                    case ForegroundMotion.Lever: actor.fixture.y = Mathf.Max(actor.fixture.y, strength); break;
                    case ForegroundMotion.Vending: case ForegroundMotion.Coin: actor.fixture.z = Mathf.Max(actor.fixture.z, strength); break;
                    case ForegroundMotion.RailDoor: actor.fixture.w = Mathf.Max(actor.fixture.w, action); break;
                }
            }
            foreach (var actor in residents.Values)
            {
                actor.oscillator += dt * actor.activity;
                if (dt > 0 && actor.path != null)
                {
                    float step = SamplePath(actor.path, seconds) - SamplePath(actor.path, lastTime);
                    actor.travel = Mathf.Clamp(actor.travel + actor.direction * step, 0, actor.travelRange);
                    if (actor.id == "nessti-footsteps" || actor.id == "nessti-bicycle" || actor.id == "naturalistic-tr25")
                        actor.facing = Mathf.MoveTowardsAngle(actor.facing,actor.direction > 0 ? 0 : 180,dt * actor.activity * 135);
                }
                ApplyPose(actor);
            }
            lastTime = playing ? seconds : -1;
            respondingLastFrame = respond;
            if (!changed && lastNext == next) return;
            lastNext = next;
            captions.Clear();
            foreach (var cue in cues)
                if (cue.current) captions.Append(captions.Length == 0 ? "当前 " : " / ").Append(cue.caption);
            if (captions.Length == 0)
            {
                if (next >= 0) captions.Append("下一声 ").Append(cues[next].caption);
                else captions.Append(cues.Count == 0 ? "本路线无前景声音" : "前景已结束");
            }
            Summary = captions.ToString();
        }

        private static float SamplePath(float[] path, float seconds)
        {
            float frame = Mathf.Clamp(seconds * EnvelopeRate, 0, path.Length - 1);
            int i = (int)frame;
            return Mathf.Lerp(path[i], path[Mathf.Min(i + 1, path.Length - 1)], frame - i);
        }

        private static Resident Place(string key, string id, ForegroundCueShapes shape)
        {
            bool forest = id == "forest", station = id == "station";
            var r = new Resident { id = key, shape = shape };
            switch (key)
            {
                case "nessti-frog": r.anchor = new Vector3(-2.10f,-.10f,5.86f); r.yaw = 57; break;
                case "naturalistic-nw1": r.anchor = new Vector3(-1.65f,-.10f,6.24f); r.yaw = -24; break;
                case "nessti-owl": r.anchor = new Vector3(2,1.60f,6); r.yaw = -49; break;
                case "aad-370": r.anchor = new Vector3(2.66f,1.42f,6.32f); r.yaw = -131; break;
                case "nessti-bat": r.anchor = new Vector3(2.34f,1.46f,6.15f); r.yaw = 36; r.restRoll = 180; break;
                case "aad-349": r.anchor = new Vector3(2.60f,.01f,5.43f); r.yaw = -104; break;
                case "nessti-pigeon": r.anchor = new Vector3(-1.21f,.01f,5.75f); r.yaw = 117; break;
                case "nessti-cricket": r.anchor = new Vector3(.46f,.007f,4.25f); break;
                case "aad-001": r.anchor = new Vector3(2,1.60f,6); r.yaw = 20; break;
                case "nessti-footsteps":
                    r.anchor = forest ? new Vector3(1.35f,-.013f,9f) : new Vector3(station?1.15f:.82f,-.013f,8.1f);
                    r.yaw = forest ? 14 : 0; r.travelRange = forest ? 1.65f : 3.65f; r.speed = 1.25f; break;
                case "nessti-ocean": r.anchor = new Vector3(-.72f,.015f,8.12f); r.yaw = -13; break;
                case "nessti-waterbubbling": r.anchor = new Vector3(.83f,.024f,6.64f); break;
                case "naturalistic-tr24": r.anchor = new Vector3(-3.3f,.12f,13.9f); r.yaw = 67; r.travelRange = 5; r.speed = 1.05f; break;
                case "nessti-bicycle": r.anchor = new Vector3(UrbanRouteEnvironment.StreetBikeX,-.084f,11.6f); r.travelRange = 6.7f; r.speed = 2.7f; break;
                case "naturalistic-tr25": r.anchor = new Vector3(UrbanRouteEnvironment.StreetCarNearX,-.10f,9.9f); r.travelRange = 7.8f; r.speed = 2.8f; break;
                case "aad-577": r.anchor = new Vector3(UrbanRouteEnvironment.StreetCarFarX,-.10f,22.7f); r.yaw = 180; r.travelRange = 6.5f; r.speed = 3.4f; break;
                case "nessti-train": r.anchor = new Vector3(UrbanRouteEnvironment.StationNearTrackX,UrbanRouteEnvironment.StationRailY,13.1f); r.travelRange = 6.8f; r.speed = 2.8f; break;
                case "aad-317": r.anchor = new Vector3(UrbanRouteEnvironment.StationFarTrackX,UrbanRouteEnvironment.StationRailY,27.8f); r.yaw = 180; r.travelRange = 8; r.speed = 3.1f; break;
                case "nessti-door": r.anchor = station ? UrbanRouteEnvironment.StationDoor : UrbanRouteEnvironment.StreetDoor; break;
                case "naturalistic-me20": r.anchor = UrbanRouteEnvironment.StationVending; break;
            }
            r.onForestFloor = forest && (key == "nessti-footsteps" || key == "aad-349" || key == "nessti-cricket");
            return r;
        }

        private static void PlaceAtSite(Resident r, AffectRouteScore score)
        {
            r.dryForestFloor = score.layeredSiteId == "forest-canopy";
            if (score.layeredSiteId == "street-frontage" && r.id == "nessti-bicycle") r.anchor.y = .006f;
            // Only freestanding sources can change their starting distance. Doors, perches,
            // water, kerbs and rails stay registered to their surfaces on every machine.
            uint bits = unchecked((uint)score.seed);
            foreach (char c in r.id) bits = unchecked((bits ^ c) * 16777619u);
            bits ^= bits >> 16;
            float offset = 2f * (bits & 0xffff) / 65535f - 1f;
            if (r.speed > 0) r.anchor.z += offset * Mathf.Min(1.65f, r.travelRange * .22f);
            else if (r.id == "aad-349" || r.id == "nessti-pigeon" || r.id == "nessti-cricket")
            {
                r.anchor.z += .55f * offset;
                r.yaw += 24f * offset;
            }
        }

        private static void ApplyPose(Resident r)
        {
            if (!r.shape) return;
            float a = r.activity, t = r.oscillator, pitch = 0, yaw = r.yaw + r.facing, roll = r.restRoll;
            var position = r.anchor + Quaternion.Euler(0,r.yaw,0) * Vector3.forward * r.travel;
            if (r.onForestFloor) position.y = NaturalWoodland.Height(position.x,position.z,r.dryForestFloor) + r.anchor.y;
            switch (r.id)
            {
                case "aad-349": position.y += a * .19f * Mathf.Abs(Mathf.Sin(t * 4)); break;
                case "nessti-bat": roll += 10 * a * Mathf.Sin(t * 8); break;
                case "nessti-owl": case "nessti-pigeon": case "aad-370": yaw += 14*a*Mathf.Sin(t*4); pitch = -7*a; break;
                case "naturalistic-tr24": roll = a * 4 * Mathf.Sin(t * 2); position.y += a * .055f; break;
                case "naturalistic-tr25": roll = a * 2 * Mathf.Sin(t * 11); break;
                case "aad-577": pitch = a * 1.8f; break;
            }
            r.shape.transform.SetLocalPositionAndRotation(position,Quaternion.Euler(pitch,yaw,roll));
            r.shape.SetPose(a,t,r.fixture);
        }

        private void OnDestroy()
        {
            if (sourceMaterial) Destroy(sourceMaterial);
        }
    }
}
