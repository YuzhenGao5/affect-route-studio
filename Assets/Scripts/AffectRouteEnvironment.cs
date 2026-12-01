using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace SmaAudioSpace
{
    /// <summary>Shares the score and measured envelopes with the active listening site.</summary>
    public sealed class AffectRouteEnvironment : MonoBehaviour
    {
        private static readonly int CueId = Shader.PropertyToID("_RouteCue");
        private static readonly int SecondsId = Shader.PropertyToID("_RouteSceneSeconds");
        private readonly Dictionary<string, GameObject> sites = new Dictionary<string, GameObject>();
        private Light key;
        private Material sky, previousSky;
        private AmbientMode previousAmbientMode;
        private FogMode previousFogMode;
        private Color previousAmbient, previousFog;
        private float previousDensity, previousSeconds, previousSite;
        private bool previousFogEnabled;
        private Vector4 previousCue;
        public string ThemeId { get; private set; }
        public string SiteId { get; private set; }
        public string BedId { get; private set; }
        private GameObject visibleSite;
        private GameObject visibleDetail;
        private readonly Dictionary<string,GameObject> details = new Dictionary<string,GameObject>();
        public Vector4 CurrentCue { get; private set; }
        public float SceneSeconds { get; private set; }

        public static AffectRouteEnvironment Create(Transform parent)
        {
            var env = new GameObject("Route environment").AddComponent<AffectRouteEnvironment>();
            env.transform.SetParent(parent, false);
            env.Initialize();
            return env;
        }

        private void Initialize()
        {
            previousSky = RenderSettings.skybox;
            previousAmbient = RenderSettings.ambientLight;
            previousAmbientMode = RenderSettings.ambientMode;
            previousFog = RenderSettings.fogColor;
            previousFogEnabled = RenderSettings.fog;
            previousFogMode = RenderSettings.fogMode;
            previousDensity = RenderSettings.fogDensity;
            previousCue = Shader.GetGlobalVector(CueId);
            previousSeconds = Shader.GetGlobalFloat(SecondsId);
            previousSite = Shader.GetGlobalFloat("_ListeningSite");

            sky = new Material(Resources.Load<Shader>("AffectRouteSky")) { name = "Late evening clouds" };
            // Reuse the gradated sky and distant moon of the original listening room.
            RenderSettings.skybox = sky;
            RenderSettings.ambientMode = AmbientMode.Flat;
            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.ExponentialSquared;
            key = new GameObject("Evening daylight").AddComponent<Light>();
            key.transform.SetParent(transform, false);
            key.transform.rotation = Quaternion.Euler(44, 40, 0);
            key.type = LightType.Directional;
            key.shadows = LightShadows.Hard;
            key.shadowStrength = .64f;
            key.shadowBias = .045f;
            key.shadowNormalBias = .16f;
            SetTheme("coast");
        }

        public void SetTheme(string id)
        {
            if (id == ThemeId) return;
            ShowSite(id, null);
        }

        internal void SetListeningSite(AffectRouteScore score)
        {
            string id = score?.themeId ?? ThemeId;
            string site = score?.layeredSiteId;
            if (string.IsNullOrEmpty(site)) site = null;
            if (id != null && (id != ThemeId || site != SiteId)) ShowSite(id, site);
            string bed = site == null ? null : score.layeredBed;
            if (bed == BedId) return;
            if (visibleDetail) visibleDetail.SetActive(false);
            visibleDetail = null;
            BedId = bed;
            if (!visibleSite || string.IsNullOrEmpty(bed)) return;
            string key = site + "/" + bed;
            if (!details.TryGetValue(key, out visibleDetail))
            {
                visibleDetail = RecordingSiteProps.Create(visibleSite.transform,site,bed);
                details.Add(key,visibleDetail);
            }
            if (visibleDetail) visibleDetail.SetActive(true);
        }

        private void ShowSite(string id, string site)
        {
            string key = site ?? id;
            if (!sites.TryGetValue(key, out var next))
            {
                switch (id)
                {
                    case "coast": next = RouteCoastGeometry.Create(transform, site); break;
                    case "forest":
                        next = NaturalWoodland.Create(transform, site);
                        break;
                    case "street":
                    case "station": next = UrbanRouteEnvironment.Create(transform, id, site); break;
                    case "sky": next = null; break; // Older external theme packs may request only the sky.
                    default: throw new ArgumentException("Unknown route environment " + id, nameof(id));
                }
                sites.Add(key, next);
            }
            if (visibleSite) visibleSite.SetActive(false);
            if (visibleDetail) visibleDetail.SetActive(false);
            visibleDetail = null; BedId = null;
            if (next) next.SetActive(true);
            visibleSite = next;
            ThemeId = id; SiteId = site;
            Apply(CurrentCue, SceneSeconds);
        }

        public void Present(float valence, float arousal, float audioEnvelope, float tactileEnvelope, float elapsed)
        {
            var cue = new Vector4(Mathf.Clamp(valence, -1, 1), Mathf.Clamp01((arousal + 1) * .5f),
                Mathf.Clamp01(audioEnvelope), Mathf.Clamp01(tactileEnvelope));
            if (cue != CurrentCue || elapsed != SceneSeconds) Apply(cue, elapsed);
        }

        private void Apply(Vector4 cue, float elapsed)
        {
            CurrentCue = cue;
            SceneSeconds = elapsed;
            Shader.SetGlobalVector(CueId, cue);
            Shader.SetGlobalFloat(SecondsId, elapsed);
            sky.SetFloat("_Valence", cue.x);
            int site = ThemeId=="forest"?1:ThemeId=="street"?2:ThemeId=="station"?3:0;
            Shader.SetGlobalFloat("_ListeningSite",site);
            sky.SetFloat("_Forest",site==1?1:0);
            float warmth = Mathf.SmoothStep(0, 1, (cue.x + 1) * .5f);
            RenderSettings.fogDensity = site==1?.025f:site==0?.014f:.016f;
            Color32 cool = site==1?new Color32(75,125,124,255):site==0?new Color32(102,114,155,255):new Color32(125,108,140,255);
            Color32 warm = site==1?new Color32(160,162,119,255):site==0?new Color32(198,147,137,255):new Color32(199,150,130,255);
            RenderSettings.fogColor = Color.Lerp(cool,warm,warmth);
            RenderSettings.ambientLight = Color.Lerp(new Color(.49f,.54f,.61f), new Color(.61f,.59f,.54f), warmth);
            key.color = Color.Lerp(new Color(.83f,.89f,1), new Color(1,.91f,.78f), warmth);
            key.intensity = Mathf.Lerp(.77f,1f,warmth);
        }

        private void OnDestroy()
        {
            if (sky && RenderSettings.skybox == sky)
            {
                RenderSettings.skybox = previousSky;
                RenderSettings.ambientMode = previousAmbientMode;
                RenderSettings.ambientLight = previousAmbient;
                RenderSettings.fog = previousFogEnabled;
                RenderSettings.fogMode = previousFogMode;
                RenderSettings.fogColor = previousFog;
                RenderSettings.fogDensity = previousDensity;
                Shader.SetGlobalVector(CueId, previousCue);
                Shader.SetGlobalFloat(SecondsId, previousSeconds);
                Shader.SetGlobalFloat("_ListeningSite", previousSite);
            }
            if (sky) Destroy(sky);
        }
    }
}
