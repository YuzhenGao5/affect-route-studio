using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace SmaAudioSpace
{
    internal sealed class RouteCoastGeometry : MonoBehaviour
    {
        internal MeshFilter WaterMesh { get; private set; }
        internal Light KeyLight { get; private set; }

        public static RouteCoastGeometry Create(Transform parent, Material routeWater)
        {
            var coast = new GameObject("Coastal platform").AddComponent<RouteCoastGeometry>();
            coast.transform.SetParent(parent, false);
            coast.Build(routeWater);
            return coast;
        }

        private void Build(Material routeWater)
        {
            RenderSettings.ambientMode = AmbientMode.Flat;
            RenderSettings.ambientLight = Hex("#647788");
            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.Exponential;
            RenderSettings.fogColor = Hex("#344D60");
            RenderSettings.fogDensity = .020f;

            var key = new GameObject("Low moon light").AddComponent<Light>();
            KeyLight = key;
            key.transform.SetParent(transform, false);
            key.transform.rotation = Quaternion.Euler(32, -26, 0);
            key.type = LightType.Directional;
            key.color = Hex("#C0E9FC");
            key.intensity = .82f;
            key.shadows = LightShadows.None;

            WaterMesh = Primitive(transform, PrimitiveType.Plane, "Water", new Vector3(0, -.04f, 0),
                new Vector3(19, 1, 19), routeWater).GetComponent<MeshFilter>();
            Material stone = Diffuse(Hex("#213847"));
            Material dark = Diffuse(Hex("#142831"));
            Material mark = LightMaterial(Hex("#6FD5C6"), .46f);
            Material dimMark = LightMaterial(Hex("#8DAAB1"), .23f);

            Primitive(transform, PrimitiveType.Cylinder, "Listening platform", new Vector3(0, .015f, 0),
                new Vector3(4.2f, .055f, 4.2f), stone);
            Primitive(transform, PrimitiveType.Cylinder, "Platform top", new Vector3(0, .081f, 0),
                new Vector3(3.92f, .018f, 3.92f), dark);
            Circle(transform, "Platform outline", new Vector3(0, .108f, 0), 1.92f, .013f, true, mark);
            Circle(transform, "Inner outline", new Vector3(0, .108f, 0), 1.69f, .006f, true, dimMark);
            var centreMark = new GameObject("Rotating water markings").transform;
            centreMark.SetParent(transform, false);
            centreMark.localPosition = new Vector3(0, .111f, 0);
            for (int q = 0; q < 60; q++)
            {
                float rad = q * Mathf.PI * 2 / 60;
                float length = q % 5 == 0 ? .155f : .063f;
                Vector3 unit = new Vector3(Mathf.Sin(rad), 0, Mathf.Cos(rad));
                Line(centreMark, "Bearing mark", new[] { unit * 1.72f, unit * (1.72f + length) },
                    q % 5 == 0 ? .010f : .006f, q % 5 == 0 ? mark : dimMark);
            }

            BuildCoast(dark);
        }

        private void BuildCoast(Material stone)
        {
            var random = new System.Random(198);
            for (int side = -1; side <= 1; side += 2)
            {
                for (int rock = 0; rock < 23; rock++)
                {
                    float distance = 16 + rock * 1.92f;
                    float x = side * (6.7f + distance * .55f + (float)random.NextDouble() * 5.2f);
                    float z = (side > 0 ? -1 : 1) * distance * (.64f + (float)random.NextDouble() * .60f);
                    float height = 1.7f + (float)Math.Pow(random.NextDouble(), 1.35) * 6.4f;
                    float width = 2.1f + (float)random.NextDouble() * 4.1f;
                    var cliff = Primitive(transform, PrimitiveType.Sphere, "Low island",
                        new Vector3(x, -.38f, z), new Vector3(width * 2, height, width * 1.32f), stone);
                    cliff.transform.Rotate(0, (float)random.NextDouble() * 180, (float)random.NextDouble() * 23 - 11);
                }
            }
        }

        private static LineRenderer Circle(Transform parent, string name, Vector3 at, float radius,
            float width, bool horizontal, Material material)
        {
            const int segments = 86;
            var points = new Vector3[segments];
            for (int i = 0; i < segments; i++)
            {
                float theta = i * Mathf.PI * 2 / segments;
                float x = radius * Mathf.Cos(theta);
                float y = radius * Mathf.Sin(theta);
                points[i] = horizontal ? new Vector3(x, 0, y) : new Vector3(x, y, 0);
            }

            LineRenderer ring = Line(parent, name, points, width, material);
            ring.loop = true;
            ring.transform.localPosition = at;
            return ring;
        }

        private static LineRenderer Line(Transform parent, string name, Vector3[] points, float width, Material material)
        {
            var line = new GameObject(name).AddComponent<LineRenderer>();
            line.transform.SetParent(parent, false);
            line.useWorldSpace = false;
            line.positionCount = points.Length;
            line.SetPositions(points);
            line.widthMultiplier = width;
            line.sharedMaterial = material;
            line.shadowCastingMode = ShadowCastingMode.Off;
            line.receiveShadows = false;
            return line;
        }

        private static GameObject Primitive(Transform parent, PrimitiveType type, string name, Vector3 at,
            Vector3 size, Material material)
        {
            var obj = GameObject.CreatePrimitive(type);
            obj.name = name;
            obj.transform.SetParent(parent, false);
            obj.transform.localPosition = at;
            obj.transform.localScale = size;
            Destroy(obj.GetComponent<Collider>());
            var renderer = obj.GetComponent<Renderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            return obj;
        }

        private static Material Diffuse(Color color)
        {
            var material = new Material(Resources.Load<Shader>("TidalStone"));
            material.color = color;
            return material;
        }

        private static Material Surface(string resource, Color fallback)
        {
            Shader shader = Resources.Load<Shader>(resource);
            return shader != null ? new Material(shader) : Diffuse(fallback);
        }

        private static Material LightMaterial(Color color, float opacity)
        {
            Material material = Surface("TidalLight", color);
            material.color = WithAlpha(color, opacity);
            return material;
        }

        internal static Color Hex(string value)
        {
            ColorUtility.TryParseHtmlString(value, out Color color);
            return color;
        }

        internal static Color WithAlpha(Color color, float alpha)
        {
            color.a = Mathf.Clamp01(alpha);
            return color;
        }
    }
}
