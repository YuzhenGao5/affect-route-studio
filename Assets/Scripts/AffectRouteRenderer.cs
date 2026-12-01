using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using UnityEngine;

namespace SmaAudioSpace
{
    [Serializable] public sealed class RouteAnchor
    {
        public string id, shape;
        public float frequency, amplitude, valence, arousal;
    }

    [Serializable] public sealed class RouteWindow
    {
        public float startSeconds, targetTimeSeconds, selectionMatch, match;
        public Vector2 target, referenceVA, audioVA, tactileVA;
        public string referenceId, referenceFile, sound, vibration;
        public float referenceStartSeconds, referenceDurationSeconds;
        public int soundSeed;
        public RouteVAKey[] windowVA;
        public string recordingSources, groundedReferences;
    }

    [Serializable] public struct RouteVAKey
    {
        public float t, v, a;
        public RouteVAKey(float time, Vector2 va) { t = time; v = va.x; a = va.y; }
    }

    [Serializable] public sealed class AffectRouteScore
    {
        public int schemaVersion = 4, seconds, audioRate, vibrationRate, seed;
        public string themeId = "coast", environment = "coast", visualMapping = "va-hann-envelope-v2";
        public string trackRendering = "continuity-blend-v2";
        public string audioPostprocess;
        public string generator = "coast-ddim40-reference-v2", modelVariant = "texture";
        public string adapterSha256;
        public string generatedSourceId;
        public string soloContextSeed, soloStrategy, soloNoiseSeed;
        public int soloContextRank, soloOutputRank;
        public string recordingBankSha256;
        public string hapticEnvelope;
        public string referenceDataset;
        public int referenceBankVersion;
        public string layeredBed, layeredBedName, layeredBedSourceCategory, layeredBedSourceUrl, layeredBedEnvelope;
        public string layeredSiteId, layeredSiteName;
        public bool layeredSiteBoundBeds;
        public string layeredBedSourceCredit;
        public float layeredBedHighShelfHz;
        public float[] layeredBedHighShelfDb;
        public float layeredBedOffsetSeconds, layeredBedMixTrimDb, layeredOutputGain;
        public int layeredControlRate;
        public float[] layeredTargetBedRms;
        public LayeredForegroundEvent[] layeredForeground;
        public string omittedForegroundId;
        public int omittedForegroundCenterSample;
        public LayeredForegroundCoverage layeredForegroundCoverage;
        public bool layeredMatchForegroundToBed = true;
        public LayeredForegroundDensity layeredForegroundDensity = LayeredForegroundDensity.Standard;
        public float layeredForegroundLevelDb;
        public const float MinForegroundLevelDb = -12f, MaxForegroundLevelDb = 6f;
        public LayeredMixDiagnostics layeredMix;
        public Vector2 start, via, end;
        public bool useVia;
        public RouteWindow[] windows;
        public RouteVAKey[] ControlPoints() => useVia
            ? new[] { new RouteVAKey(0,start), new RouteVAKey(seconds*.5f,via), new RouteVAKey(seconds,end) }
            : new[] { new RouteVAKey(0,start), new RouteVAKey(seconds,end) };
        public Vector2 At(float progress)
        {
            float t = Mathf.Clamp01(progress);
            if (!useVia) return Vector2.Lerp(start, end, t * t * (3 - 2 * t));
            Vector2 a = t < .5f ? start : via, b = t < .5f ? via : end;
            float u = t < .5f ? t * 2 : (t - .5f) * 2;
            return Vector2.Lerp(a, b, u * u * (3 - 2 * u));
        }
    }

    public sealed class AffectRouteTracks
    {
        public readonly AffectRouteScore Score;
        public readonly float[] Audio, Vibration;
        internal readonly int[] WindowTicks;
        private readonly float[] audioWeights;
        private int publishedTicks, publishedWindows;
        public int ReadyVibrationSamples => Volatile.Read(ref publishedTicks) * Score.vibrationRate / 8;
        public int ReadyAudioSamples => Volatile.Read(ref publishedTicks) * Score.audioRate / 8;
        public int ReadyWindows => Volatile.Read(ref publishedWindows);
        internal AffectRouteTracks(AffectRouteScore score, int[] ticks)
        {
            Score = score;
            WindowTicks = ticks;
            score.windows = new RouteWindow[ticks.Length];
            Audio = new float[score.seconds * score.audioRate];
            Vibration = new float[score.seconds * score.vibrationRate];
            audioWeights = score.audioRate == AffectRouteRenderer.AudioRate ? LegacyAudioWeights : VisualWeights(score.audioRate);
        }

        internal void Publish(int window, int finalizedTicks)
        {
            Volatile.Write(ref publishedWindows, window + 1);
            Volatile.Write(ref publishedTicks, finalizedTicks);
        }

        private static readonly float[] LegacyAudioWeights = VisualWeights(AffectRouteRenderer.AudioRate);
        private static readonly float[] HapticWeights = VisualWeights(AffectRouteRenderer.VibrationRate);

        // Apply a causal, normalized Hann window at the DSP timestamp. Padding with silence
        // at playback start keeps the visual onset smooth and the result independent of frame rate.
        public Vector2 SceneEnvelopes(double seconds)
        {
            return new Vector2(Mathf.Clamp01(5f * RecentRms(Audio, Score.audioRate, ReadyAudioSamples, seconds, audioWeights)),
                Mathf.Clamp01(RecentRms(Vibration, Score.vibrationRate, ReadyVibrationSamples, seconds, HapticWeights)));
        }

        private static float[] VisualWeights(int rate)
        {
            int count = (int)Math.Round(.24 * rate);
            var weights = new float[count];
            for (int i = 0; i < count; i++)
                weights[i] = (float)((1 - Math.Cos(2 * Math.PI * i / (count - 1))) / (count - 1));
            return weights;
        }

        private static float RecentRms(float[] samples, int rate, int published, double seconds, float[] weights)
        {
            int end = Math.Min(Math.Max(0, (int)(seconds * rate)), published);
            int start = Math.Max(0, end - weights.Length);
            int weight = weights.Length - (end - start);
            double energy = 0;
            for (int i = start; i < end; i++, weight++)
                energy += weights[weight] * (double)samples[i] * samples[i];
            return (float)Math.Sqrt(energy);
        }
    }

    // Read-only signed mono samples. Start uses the same DSP clock as AudioSource.PlayScheduled.
    // Receivers may prebuffer in Prepare and must release queued output on Stop.
    public interface IAffectWaveformOutput
    {
        void Prepare(ReadOnlyMemory<float> vibration, int sampleRate);
        void PlayScheduled(double dspStart);
        void Stop();
    }

    public sealed class AffectRouteRenderer
    {
        public const int AudioRate = 16000, VibrationRate = 2048;
        internal const int BlockSeconds = 5;
        private const int MaxHopTicks = 28; // At most 3.5 s between 5 s windows.
        [Serializable] private sealed class Library { public int schemaVersion; public RouteAnchor[] candidates; }
        private sealed class Sound
        {
            public string name;
            public EzAudioClient.Origin origin;
            public int seed;
            public float[] samples, envelope;
            public ToolkitMatchModel.ClipFeatures features;
        }
        private readonly RouteSoundTheme soundTheme;
        private readonly bool suppressHiss;
        private readonly string[] categories;
        private readonly ToolkitAudioModel audioModel;
        private readonly AffectReferenceBank references;
        private readonly ToolkitMatchModel matcher;
        private readonly RouteAnchor[] anchors;
        private readonly LayeredRouteAudio layered;

        public AffectRouteRenderer() : this(RouteSoundTheme.Load("coast")) {}

        public AffectRouteRenderer(RouteSoundTheme theme, bool suppressHiss = true)
        {
            soundTheme = theme ?? throw new ArgumentNullException(nameof(theme));
            this.suppressHiss = suppressHiss && !theme.UsesService;
            categories = soundTheme.Categories;
            var asset = Resources.Load<TextAsset>("AffectToolkit/haptic_model");
            var library = asset == null ? null : JsonUtility.FromJson<Library>(asset.text);
            if (library == null || library.schemaVersion != 1 || library.candidates == null || library.candidates.Length < 1)
                throw new InvalidDataException("Missing or invalid FeelMusic model.");
            anchors = library.candidates;
            audioModel = ToolkitAudioModel.Load();
            if (theme.IsLayered) layered = LayeredRouteAudio.Load(theme.Id);
            else
            {
                references = AffectReferenceBank.Load();
                matcher = ToolkitMatchModel.Load();
            }
        }

        private Sound SampleSound(int category, int seed, RatedSoundReference reference, AffectRouteScore score,
            float offset, RouteVAKey[] windowVA, CancellationToken token)
        {
            var pcm = soundTheme.Generate(categories[category], seed, reference, score, offset, windowVA, token, out var origin);
            if (pcm.Length != BlockSeconds * AudioRate) throw new InvalidDataException("Wrong sound block length.");
            return new Sound { name = origin.generatedSourceId ?? categories[category], origin = origin, seed = seed, samples = pcm, envelope = Envelope(pcm, soundTheme.UsesContinuousSource),
                features = ToolkitMatchModel.Describe(pcm, AudioRate) };
        }

        private int SeedFor(int seed, int window, int category)
        {
            unchecked
            {
                uint x = (uint)seed + 0x9E3779B9u * (uint)(1 + window * categories.Length + category);
                x = (x ^ (x >> 16)) * 0x85EBCA6Bu;
                x = (x ^ (x >> 13)) * 0xC2B2AE35u;
                return (int)(x ^ (x >> 16));
            }
        }

        private static float[] Envelope(float[] pcm, bool commonLevel)
        {
            const int bin = AudioRate / 50;
            var raw = new float[pcm.Length / bin];
            float peak = .00001f;
            for (int i = 0; i < raw.Length; i++)
            {
                double sum = 0;
                for (int j = 0; j < bin; j++) sum += pcm[i * bin + j] * pcm[i * bin + j];
                raw[i] = (float)Math.Sqrt(sum / bin);
                peak = Math.Max(peak, raw[i]);
            }
            // These five 20 ms bins suppress single-bin level spikes without delaying the cue.
            var envelope = new float[raw.Length];
            int last = raw.Length - 1;
            for (int i = 0; i < raw.Length; i++)
            {
                float sum = raw[Math.Max(0, i-2)] + 4f * raw[Math.Max(0, i-1)] + 6f * raw[i]
                    + 4f * raw[Math.Min(last, i+1)] + raw[Math.Min(last, i+2)];
                float rms = sum / 16f;
                // A common digital level reference preserves changes between recording windows.
                envelope[i] = commonLevel ? rms / (rms + .05f) : rms / peak;
            }
            return envelope;
        }

        private static float[] Vibrate(RouteAnchor anchor, float[] envelope, int startSample)
        {
            var pcm = new float[BlockSeconds * VibrationRate];
            for (int i = 0; i < pcm.Length; i++)
            {
                // Each RMS value represents the middle of its 20 ms interval.
                float at = Mathf.Clamp((i + .5f) * 50f / VibrationRate - .5f, 0, envelope.Length - 1);
                int j = (int)at;
                float e = Mathf.Lerp(envelope[j], envelope[Math.Min(j + 1, envelope.Length - 1)], at - j);
                // Equal-frequency carriers in adjoining windows share phase, also at 2 and 4 Hz.
                double phase = (startSample + i) * (double)anchor.frequency / VibrationRate;
                double carrier = anchor.shape == "square" ? (phase % 1 < .5 ? 1 : -1) : Math.Sin(2 * Math.PI * phase);
                pcm[i] = (float)carrier * anchor.amplitude * (.65f + .35f * e);
            }
            return pcm;
        }

        public static AffectRouteTracks CreateTracks(Vector2 start, Vector2 end, int seconds, bool useVia, Vector2 via, int seed,
            RouteSoundTheme theme = null, bool layeredMatchForegroundToBed = true,
            LayeredForegroundDensity layeredForegroundDensity = LayeredForegroundDensity.Standard, float layeredForegroundLevelDb = 0f) =>
            CreateTracks(start, end, seconds, useVia, via, seed, theme, layeredMatchForegroundToBed, layeredForegroundDensity,
                layeredForegroundLevelDb, theme?.IsLayered == true ? LayeredRouteAudio.InstalledAudioRate : AudioRate);

        public AffectRouteTracks CreateThemeTracks(Vector2 start, Vector2 end, int seconds, bool useVia, Vector2 via, int seed,
            bool layeredMatchForegroundToBed = true,
            LayeredForegroundDensity layeredForegroundDensity = LayeredForegroundDensity.Standard, float layeredForegroundLevelDb = 0f) =>
            CreateTracks(start, end, seconds, useVia, via, seed, soundTheme, layeredMatchForegroundToBed, layeredForegroundDensity,
                layeredForegroundLevelDb, layered?.AudioRate ?? AudioRate);

        private static AffectRouteTracks CreateTracks(Vector2 start, Vector2 end, int seconds, bool useVia, Vector2 via, int seed,
            RouteSoundTheme theme, bool layeredMatchForegroundToBed, LayeredForegroundDensity layeredForegroundDensity,
            float layeredForegroundLevelDb, int audioRate)
        {
            if (seconds < BlockSeconds || seconds > 180) throw new ArgumentOutOfRangeException(nameof(seconds));
            var score = new AffectRouteScore { start = start, end = end, via = via, useVia = useVia, seconds = seconds, seed = seed,
                audioRate = audioRate, vibrationRate = VibrationRate };
            if (theme != null)
            {
                score.themeId = theme.Id;
                score.environment = theme.Environment;
                score.generator = theme.ModelVersion;
                score.modelVariant = theme.Variant;
                if (theme.IsLayered)
                {
                    if (!(layeredForegroundLevelDb >= AffectRouteScore.MinForegroundLevelDb &&
                          layeredForegroundLevelDb <= AffectRouteScore.MaxForegroundLevelDb))
                        throw new ArgumentOutOfRangeException(nameof(layeredForegroundLevelDb));
                    score.schemaVersion = 9;
                    score.trackRendering = LayeredRouteAudio.Version;
                    score.hapticEnvelope = "arousal-rms-64hz-carrier-v1";
                    score.layeredMatchForegroundToBed = layeredMatchForegroundToBed;
                    score.layeredForegroundDensity = layeredForegroundDensity == LayeredForegroundDensity.ExtraDense
                        ? LayeredForegroundDensity.Dense : layeredForegroundDensity;
                    score.layeredForegroundLevelDb = layeredForegroundLevelDb;
                }
                else if (theme.UsesContinuousSource)
                {
                    score.schemaVersion = theme.IsSolo ? 6 : 5;
                    score.trackRendering = theme.IsSolo ? "continuous-single-source-generation-v1" : "continuous-recording-clock-v1";
                    score.hapticEnvelope = "20ms-rms-0.05-full-scale-knee";
                }
            }
            // All starts are on the 1/8-second grid, exactly representable at all supported rates.
            var offsets = new List<int> { 0 };
            int last = (seconds - BlockSeconds) * 8;
            if (last > 0)
            {
                int steps = Mathf.CeilToInt(last / (float)MaxHopTicks);
                for (int k = 1; k <= steps; k++) offsets.Add(Mathf.RoundToInt(last * k / (float)steps));
            }
            return new AffectRouteTracks(score, offsets.ToArray());
        }

        public void RenderInto(AffectRouteTracks tracks, CancellationToken cancellation)
        {
            var score = tracks.Score;
            if (score.themeId != soundTheme.Id || score.generator != soundTheme.ModelVersion)
                throw new InvalidOperationException("Route and sound model describe different themes.");
            if (score.audioRate != (layered?.AudioRate ?? AudioRate))
                throw new InvalidOperationException("The route and sound renderer use different sample rates.");
            if (layered != null)
            {
                RenderLayered(tracks, cancellation);
                return;
            }
            score.referenceDataset = references.dataset;
            score.referenceBankVersion = references.schemaVersion;
            score.audioPostprocess = suppressHiss ? SceneHissProcessor.Version : "bypass";
            var offsets = tracks.WindowTicks;
            // Carry the untreated overlap for continuity scoring. Enabling the listening
            // filter must preserve the selected sources, seeds, and paired vibrations.
            var dryWindow = suppressHiss ? new float[BlockSeconds * AudioRate] : null;
            int previousAnchor = -1;
            for (int k = 0; k < offsets.Length; k++)
            {
                float offset = offsets[k] / 8f;
                float targetTime = k == 0 ? 0 : k == offsets.Length - 1 ? score.seconds : offset + .5f * BlockSeconds;
                var target = score.At(targetTime / score.seconds);
                var reference = references.Closest(target);
                RouteVAKey[] windowVA = null;
                if (soundTheme.UsesContinuousSource)
                {
                    windowVA = new RouteVAKey[2*BlockSeconds+1];
                    for (int i = 0; i < windowVA.Length; i++)
                    {
                        float time = offset + .5f*i;
                        windowVA[i] = new RouteVAKey(time, score.At(time / score.seconds));
                    }
                }
                int previousEnd = k == 0 ? 0 : offsets[k - 1] + BlockSeconds * 8;
                int overlap = (previousEnd - offsets[k]) * AudioRate / 8;
                Vector2 outgoingProfile = overlap > 0
                    ? TransitionProfile(dryWindow ?? tracks.Audio, suppressHiss ? 0 : offsets[k] * AudioRate / 8, overlap)
                    : Vector2.zero;
                var closestAnchors = Enumerable.Range(0, anchors.Length).OrderBy(i => TactileDistance(anchors[i], target)).Take(5).ToArray();
                float best = float.PositiveInfinity, chosenMatch = 0;
                int anchor = 0;
                Sound winner = null;
                float[] winnerVibration = null;
                for (int s = 0; s < categories.Length; s++)
                {
                    cancellation.ThrowIfCancellationRequested();
                    var candidate = SampleSound(s, SeedFor(score.seed, k, s), reference, score, offset, windowVA, cancellation);
                    float soundChange = overlap > 0 ? ProfileDistance(outgoingProfile, TransitionProfile(candidate.samples, 0, overlap)) : 0;
                    foreach (int h in closestAnchors)
                    {
                        var wave = Vibrate(anchors[h], candidate.envelope, offsets[k] * VibrationRate / 8);
                        float fit = matcher.Predict(candidate.features, ToolkitMatchModel.Describe(wave,VibrationRate));
                        float change = previousAnchor < 0 ? 0 : .045f * Math.Abs((float)Math.Log(anchors[h].frequency / anchors[previousAnchor].frequency, 2));
                        float cost = TactileDistance(anchors[h], target) + .30f * (1 - fit) + change + soundChange;
                        if (cost >= best) continue;
                        best = cost; anchor = h; chosenMatch = fit; winner = candidate; winnerVibration = wave;
                    }
                }
                var chosen = anchors[anchor];
                if (k == 0)
                {
                    score.adapterSha256 = winner.origin.adapter;
                    score.generatedSourceId = winner.origin.generatedSourceId;
                    score.soloContextSeed = winner.origin.soloContextSeed;
                    score.soloContextRank = winner.origin.soloContextRank;
                    score.soloStrategy = winner.origin.soloStrategy;
                    score.soloNoiseSeed = winner.origin.soloNoiseSeed;
                    score.soloOutputRank = winner.origin.soloOutputRank;
                    score.recordingBankSha256 = winner.origin.bank;
                }
                else if (score.adapterSha256 != winner.origin.adapter || score.recordingBankSha256 != winner.origin.bank ||
                    score.generatedSourceId != winner.origin.generatedSourceId ||
                    score.soloContextSeed != winner.origin.soloContextSeed || score.soloContextRank != winner.origin.soloContextRank ||
                    score.soloStrategy != winner.origin.soloStrategy || score.soloNoiseSeed != winner.origin.soloNoiseSeed ||
                    score.soloOutputRank != winner.origin.soloOutputRank)
                    throw new InvalidDataException("Sound model or source changed during rendering.");
                bool lastWindow = k + 1 == offsets.Length;
                if (suppressHiss && !lastWindow)
                {
                    RouteTrackBlend.MixAudio(dryWindow, winner.samples, 0, previousEnd - offsets[k], AudioRate);
                    if (k == 0) FadeEnds(dryWindow, AudioRate, true, false);
                    int hop = (offsets[k + 1] - offsets[k]) * AudioRate / 8;
                    Array.Copy(dryWindow, hop, dryWindow, 0, dryWindow.Length - hop);
                }
                var playbackSound = suppressHiss ? SceneHissProcessor.Process(winner.samples, AudioRate, winner.name) : winner.samples;
                float playbackMatch = suppressHiss ? matcher.Predict(playbackSound, AudioRate, winnerVibration, VibrationRate) : chosenMatch;
                score.windows[k] = new RouteWindow { startSeconds = offset, targetTimeSeconds = targetTime, target = target,
                    windowVA = windowVA, recordingSources = winner.origin.sources, groundedReferences = winner.origin.references,
                    referenceId = reference.id, referenceFile = reference.sourceFile, referenceVA = reference.FeltVA,
                    referenceStartSeconds = reference.startSeconds, referenceDurationSeconds = reference.durationSeconds,
                    audioVA = audioModel.Predict(playbackSound, AudioRate),
                    tactileVA = new Vector2(chosen.valence, chosen.arousal), sound = winner.name, soundSeed = winner.seed, vibration = chosen.id,
                    selectionMatch = chosenMatch, match = playbackMatch };
                RouteTrackBlend.MixAudio(tracks.Audio, playbackSound, offsets[k], previousEnd, AudioRate, soundTheme.UsesContinuousSource);
                MixVibration(tracks.Vibration, winnerVibration, offsets[k], previousEnd, VibrationRate);
                if (k == 0 || lastWindow)
                {
                    FadeEnds(tracks.Audio, AudioRate, k == 0, lastWindow);
                    FadeEnds(tracks.Vibration, VibrationRate, k == 0, lastWindow);
                }
                tracks.Publish(k,lastWindow ? score.seconds * 8 : offsets[k+1]);
                previousAnchor = anchor;
            }
        }

        private void RenderLayered(AffectRouteTracks tracks, CancellationToken cancellation)
        {
            var score = tracks.Score;
            var carrier = Array.Find(anchors, anchor => anchor.id == "sinF64Amp2");
            if (carrier == null) throw new InvalidDataException("Missing FeelMusic 64 Hz carrier.");
            score.referenceDataset = "Emo-Soundscapes";
            score.referenceBankVersion = 1;
            score.audioPostprocess = "site-field-recording-mix-v1";
            var controls = layered.Render(tracks, carrier, cancellation);
            int audioRate = score.audioRate;
            var window = new float[BlockSeconds * audioRate];
            for (int k = 0; k < tracks.WindowTicks.Length; k++)
            {
                cancellation.ThrowIfCancellationRequested();
                int tick = tracks.WindowTicks[k];
                float offset = tick / 8f;
                float time = k == 0 ? 0 : k == tracks.WindowTicks.Length - 1 ? score.seconds : offset + .5f * BlockSeconds;
                float progress = time / score.seconds;
                int frame = Mathf.RoundToInt(progress * (controls.ReferenceIds.Length - 1));
                Array.Copy(tracks.Audio, tick * audioRate / 8, window, 0, window.Length);
                score.windows[k] = new RouteWindow { startSeconds = offset, targetTimeSeconds = time, target = score.At(progress),
                    referenceId = controls.ReferenceIds[frame], referenceFile = controls.ReferenceFiles[frame],
                    referenceVA = controls.ReferenceVA[frame], audioVA = audioModel.Predict(window, audioRate),
                    sound = score.layeredBed, soundSeed = score.seed, recordingSources = score.layeredBed,
                    tactileVA = new Vector2(carrier.valence, carrier.arousal), vibration = carrier.id };
            }
            tracks.Publish(tracks.WindowTicks.Length - 1, score.seconds * 8);
        }

        private static float TactileDistance(RouteAnchor h, Vector2 target) =>
            .5f * Math.Abs(h.valence - target.x) + .5f * Math.Abs(h.arousal - target.y);

        // Log RMS and relative first-difference RMS summarize level and brightness in the
        // exact interval that will crossfade. They do not penalize a category by name.
        private static Vector2 TransitionProfile(float[] samples, int start, int count)
        {
            double energy = 0, differences = 0;
            float previous = samples[start];
            for (int i = start; i < start + count; i++)
            {
                double sample = samples[i], delta = sample - previous;
                energy += sample * sample;
                differences += delta * delta;
                previous = samples[i];
            }
            return new Vector2((float)(.5 * Math.Log(Math.Max(energy / count, 1e-10), 2)),
                (float)(.5 * Math.Log(Math.Max(differences, 1e-10) / Math.Max(energy, 1e-10), 2)));
        }

        private static float ProfileDistance(Vector2 previous, Vector2 next) =>
            .026f * Math.Min(3, Math.Abs(next.x - previous.x)) + .023f * Math.Min(3, Math.Abs(next.y - previous.y));

        private static void MixVibration(float[] track, float[] src, int tick, int previousEnd, int rate)
        {
            int start = tick * rate / 8;
            int overlap = Math.Max(0, (previousEnd - tick) * rate / 8);
            // Complementary gains keep the signed drive within the peaks of the two source waves.
            for (int i = 0; i < overlap; i++)
            {
                float mix = overlap == 1 ? .5f : (float)(.5 - .5 * Math.Cos(Math.PI * i / (overlap - 1)));
                track[start + i] = Mathf.Lerp(track[start + i], src[i], mix);
            }
            Array.Copy(src, overlap, track, start + overlap, src.Length - overlap);
        }

        private static void FadeEnds(float[] samples, int rate, bool start, bool end)
        {
            int count = rate / 2;
            for (int i = 0; i < count; i++)
            {
                float t = i / (float)(count - 1);
                float gain = t * t * (3 - 2 * t);
                if (start) samples[i] *= gain;
                if (end) samples[samples.Length - 1 - i] *= gain;
            }
        }
    }
}
