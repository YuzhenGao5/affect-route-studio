using System;
using UnityEngine;
using UnityEngine.UI;

namespace SmaAudioSpace
{
    internal sealed class AffectRoutePlot : RawImage
    {
        public bool waveform;
        public AffectRouteScore route;
        public float[] samples;
        public int rate, readySamples;
        public float progress;

        private const int Bins = 280;
        private readonly float[] low = new float[Bins], high = new float[Bins];
        private float[] cachedSamples;
        private int cachedBins;
        private Texture2D plotTexture;
        private Color32[] pixels;
        private int width, height;
        private static readonly Color32 Grid = new Color32(72, 101, 115, 255);
        private static readonly Color32 Mint = new Color32(122, 226, 202, 255);
        private static readonly Color32 Sand = new Color32(255, 193, 129, 255);

        // Use the standard uGUI textured quad for both plots, including world-space XR canvases.
        public void Redraw()
        {
            Rect rect = rectTransform.rect;
            int w = Mathf.Max(2, Mathf.CeilToInt(rect.width));
            int h = Mathf.Max(2, Mathf.CeilToInt(rect.height));
            if (plotTexture == null || w != width || h != height)
            {
                ReleaseTexture();
                width = w;
                height = h;
                plotTexture = new Texture2D(w, h, TextureFormat.RGBA32, false) {
                    name = gameObject.name + " plot", filterMode = FilterMode.Bilinear,
                    wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.DontSave
                };
                pixels = new Color32[w * h];
                texture = plotTexture;
            }
            Array.Clear(pixels, 0, pixels.Length);
            if (waveform) DrawWave();
            else DrawRoute();
            plotTexture.SetPixels32(pixels);
            plotTexture.Apply(false, false);
        }

        private void DrawRoute()
        {
            for (int i = 0; i <= 4; i++)
            {
                float t = i / 4f;
                float lineWidth = i == 2 ? 2f : 1.4f;
                Line(Pos(t, 0), Pos(t, 1), lineWidth, Grid);
                Line(Pos(0, t), Pos(1, t), lineWidth, Grid);
            }
            if (route == null) return;
            Vector2 first = Point(route.start), last = Point(route.end);
            if (route.useVia)
            {
                Vector2 via = Point(route.via);
                Line(first, via, 3, Mint);
                Line(via, last, 3, Mint);
                Line(via, via, 10, Color.white);
            }
            else Line(first, last, 3, Mint);
            Line(first, first, 14, Sand);
            Line(last, last, 14, Mint);
            Vector2 cursor = Point(route.At(progress));
            Line(cursor, cursor, 6, Color.white);
        }

        private void DrawWave()
        {
            Line(Pos(0, .74f), Pos(1, .74f), 1.4f, Grid);
            Line(Pos(0, .23f), Pos(1, .23f), 1.4f, Grid);
            if (samples == null || samples.Length == 0 || readySamples <= 0 || rate <= 0) return;
            int valid = Mathf.Min(readySamples, samples.Length);
            int visibleBins = (int)((long)valid * Bins / samples.Length);
            if (!ReferenceEquals(samples, cachedSamples) || visibleBins < cachedBins)
            {
                cachedSamples = samples;
                cachedBins = 0;
            }
            for (int k = cachedBins; k < visibleBins; k++)
            {
                int begin = k * samples.Length / Bins;
                int end = Mathf.Max(begin + 1, (k + 1) * samples.Length / Bins);
                float lo = samples[begin], hi = lo;
                for (int j = begin + 1; j < end; j++)
                {
                    lo = Mathf.Min(lo, samples[j]);
                    hi = Mathf.Max(hi, samples[j]);
                }
                low[k] = lo;
                high[k] = hi;
            }
            cachedBins = visibleBins;
            for (int k = 0; k < visibleBins; k++)
            {
                float x = (k + .5f) / Bins;
                Line(Pos(x, .74f + .205f * low[k]), Pos(x, .74f + .205f * high[k]),
                    width / (float)Bins + .4f, Mint);
            }
            int count = Mathf.Min(rate / 8, valid);
            int offset = Mathf.Clamp(Mathf.RoundToInt(progress * samples.Length) - count / 2, 0, valid - count);
            for (int i = 1; i < count; i++)
                Line(Pos((i - 1f) / (count - 1), .23f + .19f * samples[offset + i - 1]),
                    Pos(i / (float)(count - 1), .23f + .19f * samples[offset + i]), 2f, Sand);
            Line(Pos(progress, .5f), Pos(progress, 1), 2f, Color.white);
        }

        private Vector2 Pos(float x, float y) => new Vector2(x * (width - 1), y * (height - 1));
        private Vector2 Point(Vector2 va) => Pos((va.x + 1) / 2, (va.y + 1) / 2);

        private void Line(Vector2 a, Vector2 b, float stroke, Color32 color)
        {
            // Stamp overlapping circles along the segment. Setting a == b draws a single marker.
            Vector2 delta = b - a;
            int steps = Mathf.Max(1, Mathf.CeilToInt(Mathf.Max(Mathf.Abs(delta.x), Mathf.Abs(delta.y))));
            float radius = stroke * .5f;
            for (int n = 0; n <= steps; n++)
            {
                Vector2 p = a + delta * (n / (float)steps);
                int left = Mathf.Max(0, Mathf.CeilToInt(p.x - radius));
                int right = Mathf.Min(width - 1, Mathf.FloorToInt(p.x + radius));
                int bottom = Mathf.Max(0, Mathf.CeilToInt(p.y - radius));
                int top = Mathf.Min(height - 1, Mathf.FloorToInt(p.y + radius));
                for (int y = bottom; y <= top; y++)
                    for (int x = left; x <= right; x++)
                        if ((x - p.x) * (x - p.x) + (y - p.y) * (y - p.y) <= radius * radius)
                            pixels[y * width + x] = color;
            }
        }

        private void ReleaseTexture()
        {
            if (!plotTexture) return;
            texture = null;
            if (Application.isPlaying) Destroy(plotTexture);
            else DestroyImmediate(plotTexture);
            plotTexture = null;
        }

        protected override void OnDestroy()
        {
            ReleaseTexture();
            base.OnDestroy();
        }
    }
}
