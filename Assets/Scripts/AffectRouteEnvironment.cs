using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace SmaAudioSpace
{
    /// <summary>Maps the score and measured two-track envelopes to the selected environment.</summary>
    public sealed class AffectRouteEnvironment : MonoBehaviour
    {
        private static readonly int CueId = Shader.PropertyToID("_Cue");
        private static readonly int TimeId = Shader.PropertyToID("_Elapsed");
        private static readonly int ValenceId = Shader.PropertyToID("_Valence");
        private static readonly int ForestId = Shader.PropertyToID("_Forest");
        private readonly HashSet<Material> materials = new HashSet<Material>();
        private readonly List<Mesh> meshes = new List<Mesh>();
        private RouteCoastGeometry coast;
        private GameObject forest;
        private Material sky, sea, needles, previousSky;
        private AmbientMode previousAmbientMode;
        private FogMode previousFogMode;
        private Color previousAmbient, previousFog;
        private float previousDensity;
        private bool previousFogEnabled;
        public string ThemeId { get; private set; }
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

            sky = MakeMaterial("AffectRouteSky");
            sea = MakeMaterial("AffectRouteWaves");
            needles = MakeMaterial("AffectRouteWoodland");
            coast = RouteCoastGeometry.Create(transform, sea);
            coast.KeyLight.transform.SetParent(transform, true);
            foreach (var r in coast.GetComponentsInChildren<Renderer>())
                foreach (Material m in r.sharedMaterials)
                    if (m) materials.Add(m);

            // The original primitive spans the entire bay in ten quads. A denser near-field mesh
            // resolves the silhouette and parallax of physical crests around the platform.
            var waterMesh = MakeWaterGrid();
            meshes.Add(waterMesh);
            coast.WaterMesh.sharedMesh = waterMesh;
            coast.WaterMesh.transform.localScale = Vector3.one;
            RenderSettings.skybox = sky;
            SetTheme("coast");
        }

        public void SetTheme(string id)
        {
            if (id != "coast" && id != "forest" && id != "sky")
                throw new ArgumentException("Unknown route environment " + id, nameof(id));
            if (id == ThemeId) return;
            bool woodland = id == "forest";
            if (woodland && forest == null) BuildForest();
            if (forest != null) forest.SetActive(woodland);
            coast.gameObject.SetActive(id == "coast");
            sky.SetFloat(ForestId, woodland ? 1 : 0);
            ThemeId = id;
            // Force the previous cue to be applied to the newly activated material.
            Apply(CurrentCue, SceneSeconds);
        }

        public void Present(float valence, float arousal, float audioEnvelope, float tactileEnvelope, float elapsed)
        {
            var cue = new Vector4(Mathf.Clamp(valence, -1, 1), Mathf.Clamp01((arousal + 1) * .5f),
                Mathf.Clamp01(audioEnvelope), Mathf.Clamp01(tactileEnvelope));
            if (cue == CurrentCue && elapsed == SceneSeconds) return;
            Apply(cue, elapsed);
        }

        private void Apply(Vector4 cue, float elapsed)
        {
            CurrentCue = cue;
            SceneSeconds = elapsed;
            bool woodland = ThemeId == "forest";
            Material movingSurface = woodland ? needles : sea;
            movingSurface.SetVector(CueId, cue);
            movingSurface.SetFloat(TimeId, elapsed);
            sky.SetFloat(ValenceId, cue.x);
            float warmth = Mathf.SmoothStep(0, 1, (cue.x + 1) * .5f);
            RenderSettings.fogDensity = woodland ? .022f : .013f;
            var cool = woodland ? new Color(.16f,.23f,.29f) : new Color(.13f,.19f,.29f);
            var warm = woodland ? new Color(.45f,.39f,.28f) : new Color(.32f,.29f,.29f);
            RenderSettings.fogColor = Color.Lerp(cool, warm, warmth);
            RenderSettings.ambientLight = Color.Lerp(new Color(.26f,.36f,.51f), new Color(.70f,.61f,.45f), warmth);
            coast.KeyLight.color = Color.Lerp(new Color(.58f,.75f,1), new Color(1,.83f,.59f), warmth);
            coast.KeyLight.intensity = Mathf.Lerp(.65f, 1.08f, warmth);
        }

        private Material MakeMaterial(string shaderName)
        {
            Shader shader = Resources.Load<Shader>(shaderName);
            if (!shader) throw new InvalidOperationException("Missing route environment shader " + shaderName);
            var material = new Material(shader) { name = shaderName };
            materials.Add(material);
            return material;
        }

        private static Mesh MakeWaterGrid()
        {
            const int cells = 160, side = cells + 1;
            var vertices = new Vector3[side * side];
            var triangles = new int[cells * cells * 6];
            for (int z = 0; z < side; z++)
                for (int x = 0; x < side; x++)
                {
                    float u = 2f*x/cells-1, v = 2f*z/cells-1;
                    vertices[z*side+x] = new Vector3(96*u*(.13f+.87f*Mathf.Abs(u)), 0, 96*v*(.13f+.87f*Mathf.Abs(v)));
                }
            int n = 0;
            for (int z = 0; z < cells; z++)
                for (int x = 0; x < cells; x++)
                {
                    int a = z*side+x;
                    triangles[n++]=a; triangles[n++]=a+side; triangles[n++]=a+1;
                    triangles[n++]=a+1; triangles[n++]=a+side; triangles[n++]=a+side+1;
                }
            var mesh = new Mesh { name = "Wave surface", vertices = vertices, triangles = triangles };
            mesh.bounds = new Bounds(Vector3.zero, new Vector3(192, 2, 192));
            return mesh;
        }

        private void BuildForest()
        {
            forest = new GameObject("Conifer clearing");
            forest.transform.SetParent(transform, false);
            var vegetation = new WoodlandMesh();
            var rng = new System.Random(71638);
            // A clearing with a gap toward the forward ridgeline and nearer pines on both sides.
            for (int i = 0; i < 240; i++)
            {
                float angle = Range(rng, 0, Mathf.PI*2);
                float radius = Range(rng, 7, 56);
                float x = Mathf.Sin(angle)*radius, z = Mathf.Cos(angle)*radius;
                if (z > 0 && z < 27 && Mathf.Abs(x) < 3 + z*.17f) continue;
                vegetation.Tree(x,z,Range(rng,4.8f,12),rng);
            }
            for (int i=0; i<1550; i++)
            {
                float x = Range(rng,-17,17), z = Range(rng,-17,17);
                if (x*x+z*z > 285 || x*x+z*z < 2.8f) continue;
                vegetation.Grass(x,z,rng);
            }
            vegetation.Ground();
            var mesh = vegetation.Bake();
            meshes.Add(mesh);
            forest.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = forest.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = needles;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
        }

        private static float Range(System.Random rng, float min, float max) => min + (max-min)*(float)rng.NextDouble();

        // The whole clearing is a single stereo draw, with vertex weights for branch and grass flex.
        private sealed class WoodlandMesh
        {
            private readonly List<Vector3> vertices = new List<Vector3>();
            private readonly List<Color> colors = new List<Color>();
            private readonly List<Vector2> wind = new List<Vector2>();
            private readonly List<int> indices = new List<int>();

            private int Add(Vector3 p, Color c, float bend=0, float phase=0)
            {
                vertices.Add(p); colors.Add(c); wind.Add(new Vector2(bend,phase)); return vertices.Count-1;
            }

            private void Tri(int a,int b,int c) { indices.Add(a); indices.Add(b); indices.Add(c); }

            public void Ground()
            {
                const int count=30, side=count+1;
                int first=vertices.Count;
                for (int z=0; z<=count; z++)
                    for (int x=0; x<=count; x++)
                    {
                        float px=(x-count*.5f)*4.5f, pz=(z-count*.5f)*4.5f;
                        float noise=Mathf.PerlinNoise(.21f*px+13,.21f*pz+9);
                        var soil=Color.Lerp(new Color(.11f,.103f,.065f),new Color(.066f,.118f,.059f),noise);
                        Add(new Vector3(px,-.14f,pz),soil);
                    }
                for(int z=0;z<count;z++)
                    for(int x=0;x<count;x++)
                    {
                        int a=first+z*side+x;
                        Tri(a,a+side,a+1); Tri(a+1,a+side,a+side+1);
                    }
            }

            public void Tree(float x,float z,float h,System.Random rng)
            {
                float phase=Range(rng,0,6.28f), girth=h*Range(rng,.13f,.22f);
                var bark=new Color(.145f,.109f,.076f);
                var dark=new Color(.028f,.093f,.076f)*Range(rng,.68f,1.16f);
                var tips=new Color(.071f,.167f,.111f)*Range(rng,.7f,1.35f);
                Vector3 root=new Vector3(x,-.14f,z);
                Cone(root,h*.60f,h*.028f,7,0,bark,bark,phase,0,rng);
                const int tiers=5;
                for(int t=0;t<tiers;t++)
                {
                    float u=t/(float)tiers;
                    float y=h*(.14f+.67f*u);
                    float radius=girth*(1-.85f*u);
                    float rise=h*(.43f-.18f*u);
                    if(t==tiers-1) rise=h-y;
                    var crownBase=root+Vector3.up*y;
                    float flex=(y/h)*(y/h);
                    Cone(crownBase,rise,radius*.68f,14,h*.06f*(1-u),tips,dark,phase,flex,rng);
                    float twist=Range(rng,0,6.28f);
                    const int sprays=10;
                    for(int k=0;k<sprays;k++)
                    {
                        float angle=twist+6.283185f*k/sprays+Range(rng,-.09f,.09f);
                        var axis=new Vector3(Mathf.Cos(angle),0,Mathf.Sin(angle));
                        var side=new Vector3(-axis.z,0,axis.x);
                        float length=radius*Range(rng,.80f,1.15f);
                        var joint=crownBase+axis*(length*.23f)+Vector3.up*(rise*.32f);
                        var mid=crownBase+axis*(length*.70f)+Vector3.up*(rise*Range(rng,.03f,.14f));
                        var end=crownBase+axis*length+Vector3.down*(rise*Range(rng,.04f,.11f));
                        int baseId=Add(joint,dark,flex,phase);
                        int spine=Add(mid+Vector3.up*(rise*.11f),tips,flex+.04f,phase);
                        int left=Add(mid-side*(length*.19f),dark,flex+.05f,phase);
                        int right=Add(mid+side*(length*.19f),dark,flex+.05f,phase);
                        int last=Add(end,tips*1.08f,flex+.10f,phase);
                        Tri(baseId,left,spine); Tri(baseId,spine,right);
                        Tri(spine,left,last); Tri(spine,last,right);
                    }
                }
            }

            private void Cone(Vector3 basePoint,float h,float r,int segments,float fringe,Color outer,Color inner,float phase,float flex,System.Random rng)
            {
                int tip=Add(basePoint+Vector3.up*h,outer*1.17f,flex*1.45f,phase);
                int ring=vertices.Count;
                float twist=Range(rng,0,6.28f);
                for(int k=0;k<segments;k++)
                {
                    float angle=twist+6.283185f*k/segments;
                    float branch=k%2==0 ? 1 : .73f;
                    float jitter=fringe>0 ? Range(rng,.9f,1.09f) : 1;
                    var ray=new Vector3(Mathf.Cos(angle),0,Mathf.Sin(angle));
                    Add(basePoint+ray*(r*branch*jitter)+Vector3.up*(branch-1)*fringe,
                        Color.Lerp(inner,outer,Range(rng,.12f,.84f)),flex,phase);
                    Add(basePoint+ray*(r*branch*.54f)+Vector3.up*(h*.58f),
                        Color.Lerp(inner,outer,Range(rng,.45f,.92f)),flex*1.19f,phase);
                }
                int bottom=Add(basePoint+Vector3.up*(h*.04f),inner*.56f,flex,phase);
                for(int k=0;k<segments;k++)
                {
                    int a=ring+2*k,b=ring+2*((k+1)%segments);
                    Tri(tip,b+1,a+1); Tri(a+1,b+1,a); Tri(a,b+1,b);
                    Tri(bottom,a,b);
                }
            }

            public void Grass(float x,float z,System.Random rng)
            {
                float phase=Range(rng,0,6.28f), h=Range(rng,.12f,.39f);
                Color color=Color.Lerp(new Color(.055f,.11f,.050f),new Color(.155f,.173f,.074f),Range(rng,0,1));
                for(int i=0;i<4;i++)
                {
                    float a=phase+1.57f*i;
                    var lateral=new Vector3(Mathf.Cos(a),0,Mathf.Sin(a));
                    var basePoint=new Vector3(x,-.14f,z)+lateral*.05f;
                    int left=Add(basePoint-lateral*.023f,color*.66f);
                    int right=Add(basePoint+lateral*.023f,color*.78f);
                    int tip=Add(basePoint+Vector3.up*h+lateral*.055f,color*1.20f,.13f,phase);
                    Tri(left,tip,right);
                }
            }

            public Mesh Bake()
            {
                var mesh=new Mesh {name="Needles, understory and forest floor",indexFormat=IndexFormat.UInt32};
                mesh.SetVertices(vertices); mesh.SetColors(colors); mesh.SetUVs(0,wind);
                mesh.SetTriangles(indices,0); mesh.RecalculateNormals(); mesh.RecalculateBounds();
                var bounds=mesh.bounds; bounds.Expand(3); mesh.bounds=bounds;
                return mesh;
            }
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
            }
            foreach (var mesh in meshes) if (mesh) Destroy(mesh);
            foreach (var m in materials) if (m) Destroy(m);
        }
    }
}
