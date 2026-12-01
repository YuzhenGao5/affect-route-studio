using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using SmaAudioSpace;
using UnityEngine;

namespace AffectRoute.Editor
{
    // Exercise the installed PCM pack and the real renderer. Use in a separate batch-mode Editor.
    internal static class LayeredSeedSmoke
    {
        public static void Run()
        {
            if (!Application.isBatchMode) throw new InvalidOperationException("Run in a separate batch-mode Editor.");
            string[] args = Environment.GetCommandLineArgs();
            int index = Array.IndexOf(args, "-route-seed-check-count");
            int count = 4;
            if (index >= 0 && (index + 1 >= args.Length || !int.TryParse(args[index+1], out count) || count < 2 || count > 256))
                throw new ArgumentException("-route-seed-check-count expects 2 to 256 seeds per theme.");
            string hapticReference = null;
            foreach (var theme in new[] { "coast", "forest", "street", "station" })
                CheckTheme(theme, count, ref hapticReference);
            Debug.Log("LAYERED_SEED_SMOKE PASS");
        }

        private static void CheckTheme(string theme, int count, ref string hapticReference)
        {
            var renderer = new AffectRouteRenderer(RouteSoundTheme.Load(theme, "layered"));
            var sites = new Dictionary<string, HashSet<string>>();
            var uniqueSounds = new HashSet<string>();
            var compositions = new HashSet<string>();
            for (int i = 0; i < count; i++)
            {
                int seed = 319107310 + i;
                var tracks = Render(renderer, seed);
                var score = tracks.Score;
                Require(score.layeredSiteBoundBeds && !string.IsNullOrEmpty(score.layeredSiteId), "Install the site-labelled recordings.");
                if (!sites.TryGetValue(score.layeredSiteId, out var bedIds))
                    sites.Add(score.layeredSiteId, bedIds = new HashSet<string>());
                bedIds.Add(score.layeredBed);
                string audio = Hash(tracks.Audio), haptic = Hash(tracks.Vibration);
                Require(uniqueSounds.Add(HashExportPcm(tracks.Audio)), "duplicate PCM16 audio for tested seeds");
                string cast = string.Join(",", score.layeredForeground.Select(e => e.clipId).Distinct().OrderBy(id => id, StringComparer.Ordinal));
                compositions.Add(score.layeredBed + "/" + cast);
                hapticReference ??= haptic;
                Require(haptic == hapticReference, "changing only seed or site changed the tactile route");
                foreach (var e in score.layeredForeground)
                {
                    Require(e.startSeconds >= 0 && e.startSeconds + e.durationSeconds <= score.seconds + .0001f, "clipped event");
                    Require(Math.Abs(e.durationSeconds - e.sourceDurationSeconds) < .0001, "source was shortened, extended or reordered");
                    Require(Math.Abs(e.targetValence - score.At(e.centerSeconds / score.seconds).x) < .0001f,
                        "event target did not follow the route");
                    Require(!string.IsNullOrWhiteSpace(e.acousticFamily), "unrecorded source family");
                }
                Require(Math.Abs(score.layeredForeground.Sum(e => e.durationSeconds) -
                    score.layeredForegroundCoverage.actualSeconds) < .002f, "foreground coverage does not match the score");
                Debug.Log($"LAYERED_SEED_SAMPLE theme={theme} seed={seed} site={score.layeredSiteId} bed={score.layeredBed} " +
                    $"PCM={audio.Substring(0,12)} sources={string.Join(",",score.layeredForeground.Select(e => e.clipId))}");
                if (i != 0) continue;
                var repeated = Render(renderer, seed);
                Require(Hash(repeated.Audio) == audio && Hash(repeated.Vibration) == haptic &&
                    JsonUtility.ToJson(score) == JsonUtility.ToJson(repeated.Score), "the same seed did not reproduce the stimulus");
                var quiet = Render(renderer, seed, LayeredForegroundDensity.Off);
                Require(quiet.Score.layeredForeground.Length == 0 && quiet.Score.layeredSiteId == score.layeredSiteId &&
                    quiet.Score.layeredBed == score.layeredBed && quiet.Audio.Any(v => Math.Abs(v) > .0001f), "missing site bed when foreground is off");
                if (score.layeredForeground.Length > 0)
                {
                    var omitted = Render(renderer, seed, omit: score.layeredForeground[0]);
                    var surviving = score.layeredForeground.Skip(1).Select(e => (e.clipId,e.centerSeconds,e.durationSeconds));
                    Require(surviving.SequenceEqual(omitted.Score.layeredForeground.Select(e => (e.clipId,e.centerSeconds,e.durationSeconds))) &&
                        omitted.Score.layeredBed == score.layeredBed && Hash(omitted.Vibration) == haptic && Hash(omitted.Audio) != audio,
                        "single-event removal changed the rest of the plan");
                }
            }
            Require(sites.Count == 2 && !sites.Values.First().Overlaps(sites.Values.Last()), "sites share their background recording");
            Debug.Log($"SEED_AUDIT theme={theme} seeds={count} uniquePcm16={uniqueSounds.Count} distinctBedAndCast={compositions.Count}");
            var sparse = renderer.CreateThemeTracks(new Vector2(-1, 1), new Vector2(-1, -1), 5, false, default, 32,
                true, LayeredForegroundDensity.Sparse);
            renderer.RenderInto(sparse, CancellationToken.None);
            Require(sparse.Audio.Any(v => Math.Abs(v) > .0001f) &&
                sparse.Score.layeredForeground.All(e => e.approximateValence && e.startSeconds >= 0 &&
                    e.startSeconds + e.durationSeconds <= 5.0001f), "five-second extreme route lost its bed or misreported its available matches");
        }

        private static AffectRouteTracks Render(AffectRouteRenderer renderer, int seed,
            LayeredForegroundDensity density = LayeredForegroundDensity.Standard, LayeredForegroundEvent omit = null)
        {
            var tracks = renderer.CreateThemeTracks(new Vector2(-.35f,.72f), new Vector2(.42f,-.65f),
                60, false, default, seed, true, density);
            if (omit != null)
            {
                tracks.Score.omittedForegroundId = omit.clipId;
                tracks.Score.omittedForegroundCenterSample = (int)Math.Round(omit.centerSeconds * tracks.Score.audioRate);
            }
            renderer.RenderInto(tracks, CancellationToken.None);
            return tracks;
        }

        private static string Hash(float[] samples)
        {
            using var sha = SHA256.Create();
            var bytes = new byte[sizeof(float) * samples.Length];
            Buffer.BlockCopy(samples, 0, bytes, 0, bytes.Length);
            return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "");
        }

        private static string HashExportPcm(float[] samples)
        {
            var bytes = new byte[2 * samples.Length];
            for (int i = 0; i < samples.Length; i++)
            {
                int pcm = Mathf.RoundToInt(Mathf.Clamp(samples[i], -1, 1) * 32767);
                bytes[2*i] = (byte)pcm;
                bytes[2*i+1] = (byte)(pcm >> 8);
            }
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(bytes));
        }

        private static void Require(bool ok, string problem)
        {
            if (!ok) throw new InvalidOperationException("LAYERED_SEED_SMOKE: " + problem);
        }
    }
}
