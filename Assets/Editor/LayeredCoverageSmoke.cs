using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using SmaAudioSpace;
using UnityEngine;

namespace AffectRoute.Editor
{
    // Checks the physical event windows from the production score as well as the rendered audio.
    internal static class LayeredCoverageSmoke
    {
        private static readonly Vector2 Start = new(-.35f, .72f);
        private static readonly Vector2 End = new(.42f, -.65f);
        [Serializable] private sealed class RatedClip { public string id = ""; public float valence = 0; }
        [Serializable] private sealed class InstalledRatings { public RatedClip[] foreground = Array.Empty<RatedClip>(); }
        private static Dictionary<string, float> ratings;

        public static void Run()
        {
            if (!Application.isBatchMode) throw new InvalidOperationException("Use a separate batch-mode Editor.");
            var catalog = Resources.Load<TextAsset>("AffectToolkit/Layered/catalog");
            ratings = JsonUtility.FromJson<InstalledRatings>(catalog.text).foreground.ToDictionary(c => c.id, c => c.valence);
            foreach (string theme in new[] { "coast", "forest", "street", "station" })
            {
                var renderer = new AffectRouteRenderer(RouteSoundTheme.Load(theme, "layered"));
                foreach (int seed in new[] { 319107311, 319107312 }) CheckLevels(renderer, seed, theme);
                if (theme == "coast" && ratings.ContainsKey("aad-276"))
                {
                    var surf = Render(renderer, 319107312, LayeredForegroundDensity.Standard,
                        new Vector2(-.85f, .65f), new Vector2(-.30f, .20f)).Score;
                    float covered = CheckWindows(surf);
                    float exact = surf.layeredForeground.Where(e => e.targetValenceBand == e.sourceValenceBand)
                        .Sum(e => e.durationSeconds);
                    Require(Math.Abs(covered - 20) < 1.5f && exact > covered / 2 &&
                        surf.layeredForeground.Any(e => e.targetValenceBand == 0 && e.sourceValenceBand == 0),
                        $"long negative surf takes lost to short out-of-band slots: {exact}/{covered} s");
                }
            }

            var forest = new AffectRouteRenderer(RouteSoundTheme.Load("forest", "layered"));
            CheckRouteEdits(forest);
            CheckFlatBanks(forest);
            CheckGain(forest);
            foreach (int seconds in new[] { 20, 120 })
            {
                var score = Render(forest, 319107311, LayeredForegroundDensity.Standard, Start, End, seconds: seconds).Score;
                float covered = CheckWindows(score);
                Require(Math.Abs(covered - seconds / 3f) < 2f, $"default target did not scale with route length ({seconds}s)");
            }
            Debug.Log("LAYERED_COVERAGE_SMOKE PASS");
        }

        private static AffectRouteTracks Render(AffectRouteRenderer renderer, int seed, LayeredForegroundDensity density,
            Vector2 start, Vector2 end, Vector2? via = null, float levelDb = 0, int seconds = 60)
        {
            var tracks = renderer.CreateThemeTracks(start, end, seconds, via.HasValue, via.GetValueOrDefault(), seed,
                true, density, levelDb);
            renderer.RenderInto(tracks, CancellationToken.None);
            return tracks;
        }

        private static void CheckLevels(AffectRouteRenderer renderer, int seed, string theme)
        {
            var off = Render(renderer, seed, LayeredForegroundDensity.Off, Start, End);
            Require(off.Score.layeredForeground.Length == 0 && off.Score.layeredForegroundCoverage.actualSeconds == 0,
                "Off contains scheduled foreground");
            float previousSeconds = 0;
            foreach (var (density, fraction) in new[] {
                (LayeredForegroundDensity.Sparse, .15f), (LayeredForegroundDensity.Standard, 1f / 3),
                (LayeredForegroundDensity.Dense, .5f) })
            {
                var tracks = Render(renderer, seed, density, Start, End);
                var score = tracks.Score;
                string context = $"{theme} seed={seed} density={density}";
                float covered = CheckWindows(score);
                var coverage = score.layeredForegroundCoverage;
                Require(Math.Abs(coverage.targetFraction - fraction) <= .004f &&
                    Math.Abs(coverage.targetSeconds - fraction * score.seconds) <= .21f, context + " target");
                Require(Math.Abs(covered - coverage.actualSeconds) < .002f &&
                    Math.Abs(covered / score.seconds - coverage.actualFraction) < .0001f, context + " measured duration");
                Require(Math.Abs(covered - coverage.targetSeconds) < 2f && covered > previousSeconds,
                    $"{context} scheduled {covered:F2}s for {coverage.targetSeconds:F2}s target");
                Require(coverage.approximateCount == score.layeredForeground.Count(e => e.approximateValence),
                    context + " approximate count");
                if (density != LayeredForegroundDensity.Sparse)
                {
                    foreach (int third in new[] { 0, 1, 2 })
                        Require(score.layeredForeground.Any(e => e.startSeconds < (third + 1) * 20 &&
                            e.startSeconds + e.durationSeconds > third * 20), context + $" third {third + 1} is empty");
                }
                Require(score.layeredBed == off.Score.layeredBed && score.layeredSiteId == off.Score.layeredSiteId &&
                    score.layeredBedOffsetSeconds == off.Score.layeredBedOffsetSeconds &&
                    tracks.Vibration.SequenceEqual(off.Vibration) && !tracks.Audio.SequenceEqual(off.Audio),
                    context + " fixed-seed comparison changed a control or had no audio effect");
                if (theme == "forest" && seed == 319107311 && density == LayeredForegroundDensity.Dense)
                    CheckForestListeningExample(score);
                previousSeconds = covered;
                Debug.Log($"COVERAGE_AUDIT {context} targetSeconds={coverage.targetSeconds:F2} actualSeconds={covered:F2} events={score.layeredForeground.Length} approximate={coverage.approximateCount}");
            }
        }

        // This exported trial previously filled three successive rising-valence positions
        // with the same 5.69-second pigeon landing, despite other woodland recordings.
        private static void CheckForestListeningExample(AffectRouteScore score)
        {
            var events = score.layeredForeground;
            Require(events.Count(e => e.clipId == "aad-349") <= 1,
                "the example reused the same pigeon landing while alternative full clips fit");
            Require(!events.Zip(events.Skip(1), (left, right) => left.clipId == right.clipId).Any(same => same),
                "the example replaced the pigeon repetitions with another immediately repeated recording");
            Require(Direction(score) > 0 && events.Any(e => e.clipValence < 0) && events.Any(e => e.clipValence > 0),
                "the revised 50% example lost the left-to-right direction of the recorded valence labels");
            Debug.Log("FOREST_REPEAT_AUDIT " + string.Join(" / ", events.Select(e =>
                $"{e.startSeconds:F2}s {e.clipId} target={e.targetValence:F3} label={e.clipValence:F3}")));
        }

        private static float CheckWindows(AffectRouteScore score)
        {
            float covered = 0, lastEnd = 0;
            var pools = score.layeredForegroundCoverage.siteValencePools;
            Require(pools?.Length == 5 && pools.SelectMany(p => p.sourceIds).Distinct().Count() ==
                pools.Sum(p => p.sourceIds.Length), "a local clip is duplicated across banks");
            for (int band = 0; band < pools.Length; band++)
            {
                var pool = pools[band];
                Require(pool.sourceLabels?.Length == pool.sourceIds.Length &&
                    pool.sourceLabels.All(label => !string.IsNullOrWhiteSpace(label)) &&
                    pool.sourceIds.All(id => ExpectedBand(ratings[id]) == band) &&
                    pool.sourceIds.Length == score.layeredForegroundCoverage.siteValenceBandCounts[band],
                    "displayed local bank disagrees with the catalog ratings or its reported source count");
            }
            foreach (var e in score.layeredForeground)
            {
                Require(e.startSeconds + .0001f >= lastEnd && e.durationSeconds > 0 &&
                    e.startSeconds + e.durationSeconds <= score.seconds + .0001f, "overlapping or out-of-bounds event");
                Require(Math.Abs(e.durationSeconds - e.sourceDurationSeconds) < .0001f, "source was cropped");
                Require(Math.Abs(e.targetValence - score.At(e.centerSeconds / score.seconds).x) < .0001f &&
                    Math.Abs(e.valenceError - Math.Abs(e.targetValence - e.clipValence)) < .0001f,
                    "wrong target valence at the actual event time");
                CheckBank(score.layeredForegroundCoverage, e);
                covered += e.durationSeconds;
                lastEnd = e.startSeconds + e.durationSeconds;
            }
            return covered;
        }

        private static void CheckBank(LayeredForegroundCoverage coverage, LayeredForegroundEvent e)
        {
            Require(coverage.siteValenceBandCounts?.Length == 5 &&
                e.targetValenceBand == ExpectedBand(e.targetValence) &&
                e.sourceValenceBand == ExpectedBand(ratings[e.clipId]),
                "incorrect target bank or rated source bank in score");
            Require(e.eligibleClips != null && e.eligibleClips.Contains(e.clipId) &&
                e.eligibleClips.All(id => ExpectedBand(ratings[id]) == e.sourceValenceBand) &&
                e.eligibleClips.Length <= coverage.siteValenceBandCounts[e.sourceValenceBand],
                "candidate pool was not restricted to the selected local valence bank");
            bool changedBand = e.targetValenceBand != e.sourceValenceBand;
            bool outside = e.targetValence < coverage.minValence || e.targetValence > coverage.maxValence;
            Require(e.outsideValenceRange == outside && e.approximateValence == (outside || e.valenceError > .15f || changedBand),
                "unsupported or mismatched valence was not marked accurately");
            Require(changedBand == !string.IsNullOrEmpty(e.valenceBandFallbackReason) &&
                (!changedBand || e.approximateValence), "fallback between banks was not disclosed");
            if (coverage.siteValenceBandCounts[e.targetValenceBand] == 0)
                Require(changedBand && e.valenceBandFallbackReason == "empty-local-band",
                    "empty local target bank was not identified");
        }

        private static int ExpectedBand(float v) => v < -.6f ? 0 : v < -.2f ? 1 : v < .2f ? 2 : v < .6f ? 3 : 4;

        private static void CheckRouteEdits(AffectRouteRenderer renderer)
        {
            const int seed = 319107311;
            const LayeredForegroundDensity density = LayeredForegroundDensity.Standard;
            var low = new Vector2(-.9f, .2f);
            var high = new Vector2(.9f, .2f);
            var rising = Render(renderer, seed, density, low, high).Score;
            var falling = Render(renderer, seed, density, high, low).Score;
            var flat = Render(renderer, seed, density, low, low).Score;
            var via = Render(renderer, seed, density, low, low, high).Score;
            foreach (var s in new[] { rising, falling, flat, via }) CheckWindows(s);
            Require(rising.layeredBed == falling.layeredBed && flat.layeredBed == via.layeredBed, "route edit changed site recording");
            Require(flat.layeredForeground.Length > 0 && flat.layeredForeground.All(e => e.targetValenceBand == 0),
                "strongly negative route dropped events or targeted the wrong bank");
            Require(flat.layeredForeground.All(e => e.valenceCoverageGain == 1 && e.presentationCoverageGain == 1 &&
                e.directRmsBeforeMaster > 1e-7f), "valence mismatch attenuated the foreground to silence");
            Require(Direction(rising) > 0 && Direction(falling) < 0,
                "selected clips failed to follow reversal of V with A held fixed");
            var nearVia = via.layeredForeground.Where(e => Math.Abs(e.centerSeconds - 30) < 10).ToArray();
            Require(nearVia.Length > 0 && nearVia.Average(e => e.clipValence) > flat.layeredForeground.Average(e => e.clipValence),
                "edited waypoint failed to change the retrieved source valences near mid-route");
        }

        private static float Direction(AffectRouteScore score) =>
            score.layeredForeground.Where(e => e.centerSeconds >= 40).Average(e => e.clipValence) -
            score.layeredForeground.Where(e => e.centerSeconds <= 20).Average(e => e.clipValence);

        private static void CheckFlatBanks(AffectRouteRenderer renderer)
        {
            // The woodland site has complete recordings in both these banks.
            // Moving only V should switch the source pool even with a static route.
            var neutral = new Vector2(0, .2f);
            var pleasant = new Vector2(.3f, .2f);
            var same = Render(renderer, 319107311, LayeredForegroundDensity.Sparse, neutral, neutral).Score;
            var shifted = Render(renderer, 319107311, LayeredForegroundDensity.Sparse, pleasant, pleasant).Score;
            foreach (var s in new[] { same, shifted }) CheckWindows(s);
            Require(same.layeredBed == shifted.layeredBed &&
                same.layeredForeground.All(e => e.targetValenceBand == 2) &&
                shifted.layeredForeground.All(e => e.targetValenceBand == 3), "flat-route target bank did not switch");
            float SecondsIn(AffectRouteScore s, int bank) =>
                s.layeredForeground.Where(e => e.sourceValenceBand == bank).Sum(e => e.durationSeconds);
            Require(SecondsIn(same,2) > SecondsIn(shifted,2) && SecondsIn(shifted,3) > SecondsIn(same,3),
                "changing only V changed the displayed bank but failed to switch which bank was heard");
        }

        private static void CheckGain(AffectRouteRenderer renderer)
        {
            var quiet = Render(renderer, 319107311, LayeredForegroundDensity.Standard, Start, End, levelDb: -12);
            var normal = Render(renderer, 319107311, LayeredForegroundDensity.Standard, Start, End);
            var first = quiet.Score;
            var second = normal.Score;
            Require(first.layeredForegroundLevelDb == -12 && second.layeredForegroundLevelDb == 0, "gain not recorded");
            Require(first.layeredForeground.Select(e => (e.clipId, e.startSeconds, e.durationSeconds))
                .SequenceEqual(second.layeredForeground.Select(e => (e.clipId, e.startSeconds, e.durationSeconds))) &&
                first.layeredBed == second.layeredBed && quiet.Vibration.SequenceEqual(normal.Vibration), "gain altered the schedule");
            double quietEnergy = first.layeredMix.foregroundRms100Ms.Sum(x => (double)x * x);
            double normalEnergy = second.layeredMix.foregroundRms100Ms.Sum(x => (double)x * x);
            Require(quietEnergy > 0 && normalEnergy > 1.25 * quietEnergy &&
                !quiet.Audio.SequenceEqual(normal.Audio), "gain control had no measurable effect on the foreground");
            Debug.Log($"COVERAGE_GAIN requested=-12/0 measuredDeltaDb={10 * Math.Log10(normalEnergy / quietEnergy):F2}");
        }

        private static void Require(bool ok, string problem)
        {
            if (!ok) throw new InvalidOperationException("LAYERED_COVERAGE_SMOKE: " + problem);
        }
    }
}
