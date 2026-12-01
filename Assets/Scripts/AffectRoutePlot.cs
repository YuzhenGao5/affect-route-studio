using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace SmaAudioSpace
{
    internal sealed class AffectRoutePlot : RawImage
    {
        public bool waveform;
        public AffectRouteScore route;
        public float[] samples, audioSamples;
        public int rate, readySamples, readyAudio;
        public float progress;
        public bool showForeground;
        public LayeredForegroundEvent[] foregroundEvents;
        public LayeredForegroundEvent inspectedEvent, omittedEvent;

        private const int Bins = 480;
        private const float LaneTop = .485f, LaneBottom = .245f;
        private static readonly Color32 Slate = new Color32(59, 80, 83, 255);
        private static readonly Color32 Teal = new Color32(118, 224, 201, 255);
        private static readonly Color32 Ochre = new Color32(244, 191, 122, 255);
        internal static readonly Color32 EventColor = new Color32(200, 183, 237, 255);
        private static readonly Color32 StartColor = new Color32(172, 91, 51, 255);
        private static readonly Color32 EndColor = new Color32(16, 103, 91, 255);
        private readonly Extrema audioShape = new Extrema(), touchShape = new Extrema();
        private LayeredForegroundEvent[] layoutEvents;
        private int[] lanes = Array.Empty<int>();
        private int laneCount;
        private Texture2D plotTexture;
        private Color32[] pixels;
        private int width, height;

        // Cache signed peak pairs once for every published bin, including progressive audio.
        private sealed class Extrema
        {
            internal readonly float[] low = new float[Bins], high = new float[Bins];
            internal float peak;
            internal int count;
            private float[] source;

            internal void Read(float[] data, int published)
            {
                int bins = data == null || data.Length == 0 ? 0 :
                    (int)((long)Mathf.Clamp(published, 0, data.Length) * Bins / data.Length);
                if (!ReferenceEquals(data, source) || bins < count)
                {
                    source = data; count = 0; peak = 0;
                }
                for (int k = count; k < bins; k++)
                {
                    int first = (int)((long)k * data.Length / Bins), last = (int)((long)(k + 1) * data.Length / Bins);
                    float lo = data[first], hi = lo;
                    for (int j = first + 1; j < last; j++)
                    {
                        lo = Mathf.Min(lo, data[j]); hi = Mathf.Max(hi, data[j]);
                    }
                    low[k] = lo; high[k] = hi;
                    peak = Mathf.Max(peak, Mathf.Max(-lo, hi));
                }
                count = bins;
            }
        }

        public void Redraw()
        {
            Rect rect = rectTransform.rect;
            int w = Mathf.Max(2, Mathf.CeilToInt(rect.width)), h = Mathf.Max(2, Mathf.CeilToInt(rect.height));
            if (!plotTexture || w != width || h != height)
            {
                ReleaseTexture(); width = w; height = h;
                plotTexture = new Texture2D(w, h, TextureFormat.RGBA32, false) {
                    name = gameObject.name + " plot", filterMode = FilterMode.Bilinear,
                    wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.DontSave
                };
                pixels = new Color32[w * h]; texture = plotTexture;
            }
            Array.Clear(pixels, 0, pixels.Length);
            if (waveform) DrawTimeline();
            else DrawRoute();
            plotTexture.SetPixels32(pixels); plotTexture.Apply(false, false);
        }

        private void DrawRoute()
        {
            var grid = new Color32(200, 214, 202, 255);
            var axis = new Color32(134, 154, 144, 255);
            for (int i = 0; i <= 8; i++)
            {
                float t = i / 8f;
                Line(Pos(t, 0), Pos(t, 1), i == 4 ? 1.8f : 1.4f, i == 4 ? axis : grid);
                Line(Pos(0, t), Pos(1, t), i == 4 ? 1.8f : 1.4f, i == 4 ? axis : grid);
            }
            if (route == null) return;
            var a = Point(route.start); var b = Point(route.end);
            if (route.useVia)
            {
                var via = Point(route.via);
                Leg(a, via); Leg(via, b);
                Line(via, via, 10, EndColor); Line(via, via, 5, Color.white);
            }
            else Leg(a, b);
            Line(a, a, 14, StartColor); Line(a, a, 7, Color.white);
            Line(b, b, 14, EndColor); Line(b, b, 6, Color.white);
            if (progress > .001f && progress < .999f)
            {
                var t = Point(route.At(progress));
                Line(t, t, 10, Color.white); Line(t, t, 6, EndColor);
            }
        }

        private void Leg(Vector2 a, Vector2 b)
        {
            Line(a, b, 3.4f, EndColor);
            var delta = b - a;
            if (delta.sqrMagnitude < 550) return;
            Vector2 unit = delta.normalized, normal = new Vector2(-unit.y, unit.x);
            Vector2 tip = Vector2.Lerp(a, b, .58f);
            Line(tip - 7 * unit + 4 * normal, tip, 2.5f, EndColor);
            Line(tip - 7 * unit - 4 * normal, tip, 2.5f, EndColor);
        }

        private void DrawTimeline()
        {
            for (int i = 0; i <= 4; i++) Line(Pos(i * .25f, LaneBottom), Pos(i * .25f, 1), 1.4f, Slate);
            audioShape.Read(audioSamples, readyAudio); touchShape.Read(samples, readySamples);
            DrawEnvelope(audioShape, .848f, .105f, Teal);
            DrawEnvelope(touchShape, .690f, .073f, Ochre);
            const float detailY = .105f;
            Line(Pos(0, detailY), Pos(1, detailY), 1.3f, Slate);
            if (samples == null || rate <= 0 || readySamples <= 0) return;
            int valid = Mathf.Min(readySamples, samples.Length), count = Mathf.Min(rate / 8, valid);
            int offset = Mathf.Clamp(Mathf.RoundToInt(progress * samples.Length) - count / 2, 0, valid - count);
            float scale = .085f / Mathf.Max(.0001f, touchShape.peak);
            for (int i = 1; i < count; i++)
                Line(Pos((i - 1f) / (count - 1), detailY + scale * samples[offset + i - 1]),
                     Pos(i / (float)(count - 1), detailY + scale * samples[offset + i]), 1.8f, Ochre);

            ArrangeEvents();
            if (showForeground && foregroundEvents != null)
                for (int i = 0; i < foregroundEvents.Length; i++)
                    DrawEvent(i, foregroundEvents[i], samples.Length / (float)rate);
            if (omittedEvent != null)
            {
                var marker = OmissionMarker();
                Line(marker, marker, 9, inspectedEvent == omittedEvent ? Color.white : EventColor);
                Line(marker, marker, 5, new Color32(29, 54, 53, 255));
            }
            Line(Pos(progress, LaneBottom), Pos(progress, 1), 1.8f, Color.white);
        }

        private void DrawEnvelope(Extrema shape, float center, float extent, Color32 ink)
        {
            Line(Pos(0, center), Pos(1, center), 1.3f, Slate);
            float scale = extent / Mathf.Max(.0001f, shape.peak);
            for (int i = 0; i < shape.count; i++)
            {
                float x = (i + .5f) / Bins;
                Line(Pos(x, center + shape.low[i] * scale), Pos(x, center + shape.high[i] * scale),
                    width / (float)Bins + .5f, ink);
            }
        }

        private void ArrangeEvents()
        {
            if (ReferenceEquals(layoutEvents, foregroundEvents)) return;
            layoutEvents = foregroundEvents;
            int n = layoutEvents?.Length ?? 0;
            lanes = new int[n];
            var order = new int[n];
            for (int i = 0; i < n; i++) order[i] = i;
            Array.Sort(order, (a,b) => {
                int d = ForegroundCuePlayer.StartOf(layoutEvents[a]).CompareTo(ForegroundCuePlayer.StartOf(layoutEvents[b]));
                return d != 0 ? d : a.CompareTo(b);
            });
            var ends = new List<float>();
            foreach (int index in order)
            {
                var e = layoutEvents[index]; float start = ForegroundCuePlayer.StartOf(e);
                int lane = 0;
                while (lane < ends.Count && ends[lane] > start) lane++;
                float end = ForegroundCuePlayer.EndOf(e, samples.Length / (float)rate);
                if (lane == ends.Count) ends.Add(end); else ends[lane] = end;
                lanes[index] = lane;
            }
            laneCount = Mathf.Max(1, ends.Count);
        }

        private float LaneY(int index) => LaneTop - (lanes[index] + .5f) * (LaneTop - LaneBottom) / laneCount;

        private void DrawEvent(int i, LayeredForegroundEvent e, float seconds)
        {
            float y = LaneY(i);
            var a = Pos(ForegroundCuePlayer.StartOf(e) / seconds, y);
            var b = Pos(ForegroundCuePlayer.EndOf(e, seconds) / seconds, y);
            float thickness = Mathf.Min(8, Mathf.Max(2, (LaneTop - LaneBottom) * height / laneCount - 2));
            Line(a, b, thickness, e == inspectedEvent ? Color.white : EventColor);
            if (e == inspectedEvent) Line(a, b, Mathf.Max(2, thickness - 3), new Color32(204, 157, 250, 255));
        }

        internal Vector2 EventCenterNormalized(LayeredForegroundEvent e)
        {
            if (e == null || foregroundEvents == null || rate <= 0 || samples == null) return -Vector2.one;
            ArrangeEvents();
            int index = Array.IndexOf(foregroundEvents, e);
            if (index < 0) return -Vector2.one;
            float seconds = samples.Length / (float)rate;
            return new Vector2((ForegroundCuePlayer.StartOf(e) + ForegroundCuePlayer.EndOf(e, seconds)) / (2 * seconds), LaneY(index));
        }

        private Vector2 OmissionMarker()
        {
            float seconds = samples.Length / (float)rate;
            float midpoint = (ForegroundCuePlayer.StartOf(omittedEvent) + ForegroundCuePlayer.EndOf(omittedEvent, seconds)) * .5f;
            return Pos(Mathf.Clamp01(midpoint / seconds), LaneBottom - .044f);
        }

        internal LayeredForegroundEvent EventAt(float x, float y)
        {
            if (!showForeground || foregroundEvents == null || rate <= 0 || samples == null || x < 0 || x > 1) return null;
            if (omittedEvent != null && (Pos(x, y) - OmissionMarker()).sqrMagnitude <= 49) return omittedEvent;
            if (y < LaneBottom - .035f || y > LaneTop + .035f) return null;
            ArrangeEvents();
            float seconds = samples.Length / (float)rate, t = x * seconds;
            float slack = 4f * seconds / Mathf.Max(1, width - 1);
            LayeredForegroundEvent best = null; float minimum = float.PositiveInfinity;
            for (int i = 0; i < foregroundEvents.Length; i++)
            {
                var e = foregroundEvents[i];
                float distance = Mathf.Max(0, Mathf.Max(ForegroundCuePlayer.StartOf(e) - t,
                    t - ForegroundCuePlayer.EndOf(e, seconds)));
                if (distance > slack) continue;
                float cost = Mathf.Abs(y - LaneY(i)) * height + distance * width / seconds;
                if (cost < minimum) { minimum = cost; best = e; }
            }
            return best;
        }

        private Vector2 Pos(float x, float y) => new Vector2(x * (width - 1), y * (height - 1));
        private Vector2 Point(Vector2 va) => Pos((va.x + 1) / 2, (va.y + 1) / 2);

        private void Line(Vector2 a, Vector2 b, float stroke, Color32 color)
        {
            Vector2 delta = b - a;
            int steps = Mathf.Max(1, Mathf.CeilToInt(Mathf.Max(Mathf.Abs(delta.x), Mathf.Abs(delta.y))));
            float radius = stroke * .5f, squared = radius * radius;
            for (int n = 0; n <= steps; n++)
            {
                Vector2 p = a + delta * (n / (float)steps);
                int left = Mathf.Max(0, Mathf.CeilToInt(p.x - radius)), right = Mathf.Min(width - 1, Mathf.FloorToInt(p.x + radius));
                int bottom = Mathf.Max(0, Mathf.CeilToInt(p.y - radius)), top = Mathf.Min(height - 1, Mathf.FloorToInt(p.y + radius));
                for (int y = bottom; y <= top; y++)
                    for (int x = left; x <= right; x++)
                        if ((x - p.x) * (x - p.x) + (y - p.y) * (y - p.y) <= squared)
                            pixels[y * width + x] = color;
            }
        }

        private void ReleaseTexture()
        {
            if (!plotTexture) return;
            texture = null;
            if (Application.isPlaying) Destroy(plotTexture); else DestroyImmediate(plotTexture);
            plotTexture = null;
        }

        protected override void OnDestroy() { ReleaseTexture(); base.OnDestroy(); }
    }
}
