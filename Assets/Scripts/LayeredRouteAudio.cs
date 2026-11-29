using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using UnityEngine;

namespace SmaAudioSpace
{
    public enum LayeredForegroundDensity { Standard, Off, Sparse, Dense, ExtraDense }

    [Serializable] public sealed class LayeredForegroundEvent
    {
        public string clipId, renderRole, ratingDataset, activationKind, sourceGroup;
        public float startSeconds, centerSeconds, durationSeconds, targetValence, clipValence, clipArousal;
        public float activation;
        public float sourceDurationSeconds, sceneFit, backgroundFit, valenceError, retrievalCost;
        public float bedRmsBeforeMaster, directRmsBeforeMaster, max100MsRmsBeforeMaster;
        public float attackSeconds, releaseSeconds, reflectionTailSeconds;
        public float valenceCoverageGain = 1, repeatIntervalSeconds;
        public float presentationCoverageGain = 1, audibilityBoostDb;
        public bool outsideValenceRange, clipArousalMeasured;
        public string[] eligibleClips;
    }

    [Serializable] public struct LayeredForegroundTarget
    {
        public float centerSeconds, targetValence;
    }

    [Serializable] public sealed class LayeredForegroundCoverage
    {
        public float minValence, maxValence, fadeDistance;
        public int opportunitiesPer30Seconds, plannedCount;
        public LayeredForegroundTarget[] skipped = Array.Empty<LayeredForegroundTarget>();
        public LayeredForegroundTarget[] skippedForRepeatSpacing = Array.Empty<LayeredForegroundTarget>();
    }

    [Serializable] public sealed class LayeredMixDiagnostics
    {
        public int controlRate, rawForegroundOverLimitWindows, foregroundOverLimitWindows;
        public int rawOverTargetWindows, overTargetWindows, measuredWindows, activeWindows;
        public float targetWindowSeconds, foregroundWindowSeconds, targetHeadroomDb, foregroundLimitDb;
        public float minimumBedGainDb, maximumBedGainDb, rawMeanErrorDb, meanErrorDb;
        public float rawForegroundPeakDb, foregroundPeakDb, rawActiveMeanErrorDb, activeMeanErrorDb;
        public float[] targetMixRms, mixedRmsBeforeMaster, bedGainDb, foregroundGainDb;
        public float[] foregroundLimiterGainDb, bedRms100Ms, foregroundRms100Ms;
        public float bedLowSplitHz, bedHighSplitHz, maximumBedBandCutDb;
        public Vector3[] bedBandGainDb;
    }

    /// <summary>Applies the learned arousal envelope and rated foregrounds to local recordings.</summary>
    internal sealed class LayeredRouteAudio
    {
        internal const string Variant = "layered";
        internal const string Version = "arousal-valence-layered-v14";
        internal const int ControlRate = 50;
        private const int NativeAudioRate = 24000;
        private const double SmoothingSeconds = .18;
        private const double BedLevelCorrection = .65;
        private const float OutputGain = 2.5f;
        private const float SoftBedTargetTrimDb = -2;
        private const float SoftBedOutputTrimDb = -2;
        private const float SoftBedMixTrimDb = -3;
        private const float BedHighShelfHz = 950;
        private const float MaximumBedHighShelfCutDb = 8;
        private const float BedShelfFullCutAboveNeutralDb = 8;
        private const float MaximumShelfLevelMakeupDb = .75f;
        private const float LoudForegroundRms = .034f;
        private const float ScenePenalty = .20f;
        private const float BackgroundPenalty = .065f;
        private const float RetrievalWindow = .032f;
        private const float DenseFallbackValenceError = .06f;
        private const float FullValenceMatch = .03f;
        private const float MinimumUsefulCoverageGain = .1f;
        private const float ClearPresentationMatch = .045f;
        private const float SoftPresentationMatch = .060f;
        private const float CloseMatchPresentationGain = .82f;
        private const float EventCenterVariation = .18f;
        private const float PointRepeatSeconds = 12f;
        private const float TextureRepeatSeconds = 16f;
        private const float MaxMixSample = .89f;
        private const float MinimumBedGainDb = -2.5f;
        private const float MaximumBedGainDb = 1.25f;
        private const float MinimumForegroundGainDb = -14f;
        private const float ForegroundLimitDb = 2;
        private const float ForegroundLimitWithReducedBedDb = 4;
        private const float TargetHeadroomDb = 1;
        private const float BedLowSplitHz = 650;
        private const float BedHighSplitHz = 2400;
        private const float MaximumBedBandCutDb = 2.5f;
        private const string TextureRole = "texture";
        private const string PointRole = "point";
        private const string ArousalRating = "arousal";
        private const string StartlingnessRating = "startlingness";
        private const string CatalogResource = "AffectToolkit/Layered/catalog";

        internal static bool IsInstalled => Resources.Load<TextAsset>(CatalogResource) != null;
        internal static int InstalledAudioRate
        {
            get
            {
                var resource = Resources.Load<TextAsset>(CatalogResource);
                if (resource == null) throw new FileNotFoundException("缺少实录情绪混音素材包。");
                int rate = JsonUtility.FromJson<CatalogHeader>(resource.text)?.sampleRate ?? 0;
                if (!SupportedAudioRate(rate)) throw new InvalidDataException("实录情绪混音素材的采样率不受支持。");
                return rate;
            }
        }
        internal int AudioRate => catalog.sampleRate;
        private int BinSamples => AudioRate / ControlRate;
        private int MixHalfWindow => AudioRate * 3 / 10;
        private int ForegroundHalfWindow => AudioRate / 20;

        [Serializable] private sealed class Reference
        {
            public string id, sourceFile;
            public float arousal, valence;
            public float[] envelope;
        }

        [Serializable] private sealed class Asset
        {
            public string id, resource, renderRole, ratingDataset, activationKind, sourceGroup;
            public string sourceCategory, sourceUrl;
            public float valence, arousal, activation;
            public bool sharp;
            public SceneMatch[] sceneMatches;

            // Catalogs made before the foreground expansion only stored NESSTI arousal.
            private bool LegacyRating => string.IsNullOrEmpty(activationKind);
            public string ActivationKind => LegacyRating ? ArousalRating : activationKind;
            public float Activation => LegacyRating ? arousal : activation;
            public string RatingDataset => LegacyRating && string.IsNullOrWhiteSpace(ratingDataset) ? "NESSTI" : ratingDataset;
            public string SourceGroup => string.IsNullOrWhiteSpace(sourceGroup) ? id : sourceGroup;
        }

        [Serializable] private sealed class SceneMatch
        {
            public string id;
            public float fit;
        }

        [Serializable] private sealed class Theme
        {
            public string id;
            public float foregroundValenceFadeDistance;
            public bool steadyBedEnvelope;
            public Asset[] beds, foreground;
        }

        [Serializable] private sealed class Catalog
        {
            public int schemaVersion, sampleRate;
            public float referenceSeconds, arousalMin, arousalMax;
            public float[] levelDbfs;
            public Reference[] references;
            public Theme[] themes;
            public Asset[] foreground;
        }

        [Serializable] private sealed class CatalogHeader { public int sampleRate; }

        private sealed class Clip
        {
            public readonly Asset Definition;
            public readonly float[] Samples;
            public readonly float SceneFit;
            public readonly Vector2 Spectrum;
            public bool IsTexture => Definition.renderRole == TextureRole;

            public Clip(Asset definition, float[] samples, float sceneFit, Vector2 spectrum)
            {
                Definition = definition;
                Samples = samples;
                SceneFit = sceneFit;
                Spectrum = spectrum;
            }
        }

        internal sealed class Controls
        {
            public readonly float[] LevelDbfs, TargetRms, Haptic;
            public readonly string[] ReferenceIds, ReferenceFiles;
            public readonly Vector2[] ReferenceVA;

            public Controls(int samples, int frames)
            {
                LevelDbfs = new float[samples]; TargetRms = new float[samples]; Haptic = new float[samples];
                ReferenceIds = new string[frames]; ReferenceFiles = new string[frames]; ReferenceVA = new Vector2[frames];
            }
        }

        private readonly Catalog catalog;
        private readonly Clip[] beds, foreground;
        private readonly float foregroundMin, foregroundMax, foregroundValenceFadeDistance;
        private readonly bool steadyBedEnvelope;

        private LayeredRouteAudio(Catalog catalog, Theme theme)
        {
            this.catalog = catalog;
            steadyBedEnvelope = theme.steadyBedEnvelope;
            foregroundValenceFadeDistance = theme.foregroundValenceFadeDistance;
            if (!(foregroundValenceFadeDistance >= 0 && foregroundValenceFadeDistance <= 2))
                throw new InvalidDataException("实录情绪混音的前景效价淡化范围无效。");
            beds = LoadAudio(theme.beds, true);
            foreground = catalog.schemaVersion >= 2 ? LoadAudio(catalog.foreground, false, theme.id) :
                LoadAudio(theme.foreground, false);
            foregroundMin = foreground.Min(clip => clip.Definition.valence);
            foregroundMax = foreground.Max(clip => clip.Definition.valence);
        }

        internal static LayeredRouteAudio Load(string id)
        {
            var resource = Resources.Load<TextAsset>(CatalogResource);
            if (resource == null)
                throw new FileNotFoundException("缺少实录情绪混音素材包。请先运行 Training/va_curve/prepare_unity_layered.py。");
            var data = JsonUtility.FromJson<Catalog>(resource.text);
            if (data == null || data.schemaVersion < 1 || data.schemaVersion > 3 ||
                !SupportedAudioRate(data.sampleRate) || data.referenceSeconds <= 0 ||
                !Finite(data.referenceSeconds) || !ValidCoordinate(data.arousalMin) || !ValidCoordinate(data.arousalMax) ||
                data.arousalMax <= data.arousalMin || data.levelDbfs == null || data.levelDbfs.Length < 2 ||
                data.levelDbfs.Any(level => !Finite(level)) || data.references == null || data.references.Length == 0 ||
                data.references.Any(reference => reference == null || string.IsNullOrWhiteSpace(reference.id) ||
                    !ValidCoordinate(reference.arousal) || !ValidCoordinate(reference.valence) ||
                    reference.envelope == null || reference.envelope.Length < 2 ||
                    reference.envelope.Any(rms => !Finite(rms) || rms < 0)) || data.themes == null)
                throw new InvalidDataException("实录情绪混音的校准或场景清单无效。");
            var theme = Array.Find(data.themes, candidate => candidate?.id == id);
            if (theme == null) throw new InvalidDataException("实录情绪混音缺少场景素材：" + id);
            return new LayeredRouteAudio(data, theme);
        }

        private static bool SupportedAudioRate(int rate) => rate == AffectRouteRenderer.AudioRate || rate == NativeAudioRate;

        private Clip[] LoadAudio(Asset[] items, bool bed, string scene = null)
        {
            if (items == null || items.Length == 0) throw new InvalidDataException("实录情绪混音没有可用素材。");
            var clips = new List<Clip>(items.Length);
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in items)
            {
                if (item == null || string.IsNullOrWhiteSpace(item.id) || !ids.Add(item.id) ||
                    string.IsNullOrWhiteSpace(item.resource) || !bed && !ValidForegroundRating(item, catalog.schemaVersion == 3))
                    throw new InvalidDataException("实录情绪混音素材条目无效。");
                float fit = 1;
                if (scene != null)
                {
                    if (item.sceneMatches == null || item.sceneMatches.Length == 0 ||
                        (item.renderRole != PointRole && item.renderRole != TextureRole) ||
                        item.sceneMatches.Any(match => match == null || string.IsNullOrWhiteSpace(match.id) ||
                            !(match.fit >= .55f && match.fit <= 1)) ||
                        item.sceneMatches.Select(match => match.id).Distinct(StringComparer.Ordinal).Count() != item.sceneMatches.Length)
                        throw new InvalidDataException("实录情绪混音的场景匹配或素材类型无效：" + item.id);
                    var matchForScene = Array.Find(item.sceneMatches, match => match.id == scene);
                    if (matchForScene == null) continue;
                    fit = matchForScene.fit;
                }
                var resource = Resources.Load<TextAsset>(item.resource);
                if (resource == null) throw new FileNotFoundException("找不到实录情绪混音素材：" + item.resource);
                byte[] bytes = resource.bytes;
                int maxForegroundSeconds = catalog.schemaVersion == 3 && item.RatingDataset == "AAD" ? 9 : 4;
                if (bytes.Length % 2 != 0 || bytes.Length < (bed ? AudioRate * 4 : AudioRate / 5) ||
                    (!bed && bytes.Length > 2 * AudioRate * maxForegroundSeconds))
                    throw new InvalidDataException("无效的实录情绪混音 PCM：" + item.resource);
                var samples = new float[bytes.Length / 2];
                for (int s = 0; s < samples.Length; s++)
                    samples[s] = (short)(bytes[2 * s] | bytes[2 * s + 1] << 8) / 32768f;
                if (!samples.Any(sample => sample != 0)) throw new InvalidDataException("实录情绪混音素材为静音：" + item.id);
                clips.Add(new Clip(item, samples, fit, bed ? default : MeasureSpectrum(samples, 0, samples.Length)));
            }
            if (clips.Count == 0) throw new InvalidDataException("实录情绪混音没有可用的场景素材：" + scene);
            return clips.ToArray();
        }

        private static bool ValidForegroundRating(Asset item, bool requireRatingMetadata)
        {
            if (requireRatingMetadata && (string.IsNullOrWhiteSpace(item.ratingDataset) || string.IsNullOrWhiteSpace(item.activationKind)))
                return false;
            if (!ValidCoordinate(item.valence) || !ValidCoordinate(item.Activation) || string.IsNullOrWhiteSpace(item.RatingDataset))
                return false;
            return item.ActivationKind switch
            {
                ArousalRating => item.Activation <= 0,
                StartlingnessRating => item.Activation <= 0, // The midpoint of the separate 0–10 startlingness scale.
                _ => false
            };
        }

        internal Controls Render(AffectRouteTracks tracks, RouteAnchor carrier, CancellationToken token)
        {
            var score = tracks.Score;
            var controls = BuildControls(score, token);
            var bedRandom = new System.Random(score.seed ^ 0x19E2A5B1);
            var chosenBed = beds[bedRandom.Next(beds.Length)];
            var loop = PrepareBedLoop(chosenBed.Samples, token);
            int start = bedRandom.Next(loop.Length);
            RenderBed(tracks.Audio, loop, start, controls.TargetRms, token);
            score.layeredBed = chosenBed.Definition.id;
            score.layeredBedSourceCategory = chosenBed.Definition.sourceCategory;
            score.layeredBedSourceUrl = chosenBed.Definition.sourceUrl;
            score.layeredBedEnvelope = steadyBedEnvelope ? "steady-arousal-v1" : "reference-arousal-v1";
            score.layeredBedOffsetSeconds = start / (float)AudioRate;
            score.layeredControlRate = ControlRate;
            score.layeredBedMixTrimDb = steadyBedEnvelope ? SoftBedMixTrimDb : 0;
            float bedTrim = (float)Math.Pow(10, score.layeredBedMixTrimDb / 20);
            score.layeredTargetBedRms = steadyBedEnvelope
                ? Array.ConvertAll(controls.TargetRms, rms => rms * bedTrim) : controls.TargetRms;
            var foregroundTrack = new float[tracks.Audio.Length];
            score.layeredForeground = MixForeground(tracks.Audio, foregroundTrack, score, token);
            if (steadyBedEnvelope)
            {
                score.layeredBedHighShelfHz = BedHighShelfHz;
                score.layeredBedHighShelfDb = CompensateRaisedBed(tracks.Audio, controls.TargetRms, token);
            }
            score.layeredMix = BalanceMix(tracks.Audio, foregroundTrack, controls.TargetRms,
                score.layeredForeground.Length > 0, score.layeredBedHighShelfDb, score.layeredBedMixTrimDb, token);
            float outputTrim = steadyBedEnvelope ? (float)Math.Pow(10, SoftBedOutputTrimDb / 20) : 1;
            score.layeredOutputGain = MixOutput(tracks.Audio, steadyBedEnvelope ? .7f : .30f, outputTrim, token);
            RenderHaptic(tracks.Vibration, score.vibrationRate, carrier, controls.Haptic, token);
            return controls;
        }

        private Controls BuildControls(AffectRouteScore score, CancellationToken token)
        {
            int samples = score.seconds * ControlRate + 1;
            var sourceStrength = new float[samples];
            var coverage = new float[samples];
            int steps = (int)Math.Ceiling(2 * score.seconds / catalog.referenceSeconds);
            var result = new Controls(samples, steps + 1);
            for (int i = 0; i < samples; i++)
            {
                float arousal = score.At(i / (float)(samples - 1)).y;
                float position = Mathf.InverseLerp(catalog.arousalMin, catalog.arousalMax, arousal);
                result.LevelDbfs[i] = Interpolate(catalog.levelDbfs, position * (catalog.levelDbfs.Length - 1));
                sourceStrength[i] = (float)Math.Pow(10, result.LevelDbfs[i] / 20);
            }

            float width = catalog.referenceSeconds;
            for (int frame = 0; frame <= steps; frame++)
            {
                token.ThrowIfCancellationRequested();
                float progress = frame / (float)steps;
                var chosen = NearestReference(Mathf.Clamp(score.At(progress).y, catalog.arousalMin, catalog.arousalMax));
                result.ReferenceIds[frame] = chosen.id;
                result.ReferenceFiles[frame] = chosen.sourceFile ?? chosen.id;
                result.ReferenceVA[frame] = new Vector2(chosen.valence, chosen.arousal);
                float center = progress * score.seconds;
                int first = Math.Max(0, (int)Math.Ceiling((center - width / 2) * ControlRate));
                int last = Math.Min(samples, (int)Math.Ceiling((center + width / 2) * ControlRate));
                for (int i = first; i < last; i++)
                {
                    float phase = (i / (float)ControlRate - center) / width + .5f;
                    float gain = (float)Math.Pow(Math.Sin(Math.PI * phase), 2);
                    float shape = Interpolate(chosen.envelope, phase * chosen.envelope.Length - .5f);
                    result.TargetRms[i] += gain * shape;
                    coverage[i] += gain;
                }
            }
            for (int i = 0; i < samples; i++) result.TargetRms[i] *= sourceStrength[i] / coverage[i];
            Smooth(result.TargetRms);
            Smooth(sourceStrength);
            for (int i = 0; i < samples; i++)
            {
                float baseline = Mathf.InverseLerp(catalog.levelDbfs[0], catalog.levelDbfs[catalog.levelDbfs.Length - 1],
                    result.LevelDbfs[i]);
                float texture = (result.TargetRms[i] - sourceStrength[i]) / Math.Max(1e-10f, result.TargetRms[i] + sourceStrength[i]);
                result.Haptic[i] = baseline + .75f * Math.Min(baseline, 1 - baseline) * texture;
            }
            if (steadyBedEnvelope)
            {
                // Keep the slow arousal contour in the audio while removing most inherited rhythmic variation.
                float softerLevel = (float)Math.Pow(10, SoftBedTargetTrimDb / 20);
                for (int i = 0; i < samples; i++)
                    result.TargetRms[i] = softerLevel * Mathf.Lerp(sourceStrength[i], result.TargetRms[i], .15f);
                Smooth(result.TargetRms, .55);
            }
            return result;
        }

        private Reference NearestReference(float arousal)
        {
            var nearest = catalog.references[0];
            float best = Math.Abs(nearest.arousal - arousal);
            foreach (var candidate in catalog.references)
            {
                float distance = Math.Abs(candidate.arousal - arousal);
                if (distance >= best) continue;
                nearest = candidate;
                best = distance;
            }
            return nearest;
        }

        private static void Smooth(float[] samples, double seconds = SmoothingSeconds)
        {
            int radius = (int)Math.Ceiling(4 * seconds * ControlRate);
            var kernel = new double[2 * radius + 1];
            double total = 0;
            for (int k = -radius; k <= radius; k++)
            {
                double u = k / (seconds * ControlRate);
                total += kernel[k + radius] = Math.Exp(-.5 * u * u);
            }
            var source = (float[])samples.Clone();
            for (int i = 0; i < samples.Length; i++)
            {
                double value = 0;
                for (int k = -radius; k <= radius; k++)
                    value += source[Math.Max(0, Math.Min(samples.Length - 1, i + k))] * kernel[k + radius];
                samples[i] = (float)(value / total);
            }
        }

        private float[] PrepareBedLoop(float[] source, CancellationToken token)
        {
            int fade = Math.Min(AudioRate * 3 / 4, source.Length / 4);
            int period = source.Length - fade;
            var loop = new float[period];
            Array.Copy(source, loop, period);
            for (int i = 0; i < fade; i++)
                loop[i] = Mathf.Lerp(source[period + i], source[i], Fade(i / (float)(fade - 1)));

            double meanEnergy = 0;
            foreach (float sample in loop) meanEnergy += (double)sample * sample;
            float reference = Math.Max(1e-5f, (float)Math.Sqrt(meanEnergy / period));
            int half = AudioRate * 21 / 100;
            var normalized = new float[period];
            double energy = 0;
            for (int j = -half; j < half; j++)
            {
                float value = loop[(j + period) % period];
                energy += (double)value * value;
            }
            for (int i = 0; i < period; i++)
            {
                if (i % AudioRate == 0) token.ThrowIfCancellationRequested();
                float local = (float)Math.Sqrt(Math.Max(0, energy) / (2 * half));
                // Pull the bed toward the planned level while preserving some of the source's own swells.
                float relativeLevel = Mathf.Clamp(local / reference, .4f, 2.5f);
                normalized[i] = loop[i] / (reference * (float)Math.Pow(relativeLevel, BedLevelCorrection));
                float outgoing = loop[(i - half + period) % period], incoming = loop[(i + half) % period];
                energy += (double)incoming * incoming - (double)outgoing * outgoing;
            }
            return normalized;
        }

        private void RenderBed(float[] destination, float[] loop, int start, float[] targets, CancellationToken token)
        {
            int offset = start;
            for (int i = 0; i < destination.Length; i++)
            {
                if (i % AudioRate == 0) token.ThrowIfCancellationRequested();
                destination[i] = loop[offset] * Interpolate(targets, i / (float)BinSamples);
                if (++offset == loop.Length) offset = 0;
            }
        }

        private float[] CompensateRaisedBed(float[] bed, float[] targets, CancellationToken token)
        {
            float neutral = Mathf.InverseLerp(catalog.arousalMin, catalog.arousalMax, 0);
            float neutralDb = Interpolate(catalog.levelDbfs, neutral * (catalog.levelDbfs.Length - 1)) + SoftBedTargetTrimDb;
            var shelfDb = new float[targets.Length];
            for (int i = 0; i < shelfDb.Length; i++)
            {
                double level = targets[i];
                float boostAboveNeutral = PowerDb(level * level) - neutralDb;
                shelfDb[i] = -MaximumBedHighShelfCutDb * Fade(boostAboveNeutral / BedShelfFullCutAboveNeutralDb);
            }
            Smooth(shelfDb, .40);

            // Keep the filter fixed. Interpolate only the high residual's gain to avoid steps during automation.
            float step = BandStep(BedHighShelfHz);
            float low = bed[0];
            float previous = (float)Math.Pow(10, shelfDb[0] / 20) - 1;
            for (int frame = 1; frame < shelfDb.Length; frame++)
            {
                if (frame % ControlRate == 0) token.ThrowIfCancellationRequested();
                float next = (float)Math.Pow(10, shelfDb[frame] / 20) - 1;
                int start = (frame - 1) * BinSamples;
                for (int i = 0; i < BinSamples; i++)
                {
                    int index = start + i;
                    float sample = bed[index];
                    low += step * (sample - low);
                    bed[index] = sample + (sample - low) * Mathf.LerpUnclamped(previous, next, i / (float)BinSamples);
                }
                previous = next;
            }
            return shelfDb;
        }

        private LayeredForegroundEvent[] MixForeground(float[] bed, float[] destination, AffectRouteScore score, CancellationToken token)
        {
            int rate = score.layeredForegroundDensity switch
            {
                LayeredForegroundDensity.Off => 0,
                LayeredForegroundDensity.Sparse => 2,
                LayeredForegroundDensity.Dense => 6,
                LayeredForegroundDensity.ExtraDense => 8,
                _ => 4
            };
            int count = rate == 0 ? 0 : Math.Max(1, Mathf.RoundToInt(score.seconds * rate / 30f));
            var coverage = new LayeredForegroundCoverage { minValence = foregroundMin,
                maxValence = foregroundMax, fadeDistance = foregroundValenceFadeDistance,
                opportunitiesPer30Seconds = rate, plannedCount = count };
            score.layeredForegroundCoverage = coverage;
            if (count == 0) return Array.Empty<LayeredForegroundEvent>();

            var random = new System.Random(score.seed ^ 0x63C7162B);
            var timing = new System.Random(score.seed ^ 0x2E0135AB);
            var spacing = new System.Random(score.seed ^ 0x7150BD31);
            float interval = score.seconds / (float)count;
            var events = new LayeredForegroundEvent[count];
            var selected = new Clip[count];
            var centers = new int[count];
            var uncovered = new List<LayeredForegroundTarget>();
            var repeatGaps = new List<LayeredForegroundTarget>();
            var nextCenterBySource = new Dictionary<string, float>(StringComparer.Ordinal);
            for (int i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                float jitter = EventCenterVariation * (2 * (float)timing.NextDouble() - 1);
                float center = (i + .5f + jitter) * interval;
                float valence = score.At(center / score.seconds).x;
                var target = new LayeredForegroundTarget { centerSeconds = center, targetValence = valence };
                Clip[] supported = Array.FindAll(foreground, clip => ValenceCoverageGain(clip, valence) > 0);
                if (supported.Length == 0)
                {
                    uncovered.Add(target);
                    continue;
                }
                centers[i] = (int)Math.Round(center * AudioRate);
                int halfWindow = AudioRate * 2 / 5;
                Vector2? bedSpectrum = score.layeredMatchForegroundToBed
                    ? MeasureSpectrum(bed, Math.Max(0, centers[i] - halfWindow), Math.Min(bed.Length, centers[i] + halfWindow))
                    : (Vector2?)null;
                Clip[] pool = Candidates(supported, valence, bedSpectrum, center, nextCenterBySource,
                    score.layeredForegroundDensity == LayeredForegroundDensity.ExtraDense);
                if (pool.Length == 0)
                {
                    repeatGaps.Add(target);
                    continue;
                }
                Clip chosen = Choose(pool, valence, bedSpectrum, random);
                selected[i] = chosen;
                float repeatInterval = (chosen.IsTexture ? TextureRepeatSeconds : PointRepeatSeconds) *
                    (1 + .5f * (float)spacing.NextDouble());
                var definition = chosen.Definition;
                nextCenterBySource[definition.SourceGroup] = center + repeatInterval;
                bool measuredArousal = definition.ActivationKind == ArousalRating;
                events[i] = new LayeredForegroundEvent { clipId = definition.id,
                    renderRole = chosen.IsTexture ? TextureRole : PointRole, centerSeconds = center,
                    sourceDurationSeconds = chosen.Samples.Length / (float)AudioRate, targetValence = valence,
                    clipValence = definition.valence, clipArousal = measuredArousal ? definition.Activation : 0,
                    clipArousalMeasured = measuredArousal, ratingDataset = definition.RatingDataset,
                    activationKind = definition.ActivationKind, activation = definition.Activation, sourceGroup = definition.SourceGroup,
                    valenceCoverageGain = ValenceCoverageGain(chosen, valence), repeatIntervalSeconds = repeatInterval,
                    outsideValenceRange = OutsideRange(valence), bedRmsBeforeMaster = BedRmsNear(bed, centers[i]),
                    sceneFit = chosen.SceneFit, valenceError = Math.Abs(chosen.Definition.valence - valence),
                    backgroundFit = BackgroundFit(chosen, bedSpectrum), retrievalCost = RetrievalCost(chosen, valence, bedSpectrum),
                    eligibleClips = Array.ConvertAll(pool, clip => clip.Definition.id) };
            }

            for (int i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                Clip clip = selected[i];
                if (clip == null) continue;
                float[] samples = clip.Samples;
                int start = centers[i] - samples.Length / 2;
                if (clip.IsTexture)
                {
                    // Adjacent textures share a transition instead of disappearing into an empty gap.
                    int halfWindow = AudioRate * 17 / 10;
                    int overlapHalf = AudioRate * 34 / 100;
                    int left = i > 0 && selected[i - 1]?.IsTexture == true
                        ? (centers[i - 1] + centers[i]) / 2 - overlapHalf : centers[i] - halfWindow;
                    int right = i + 1 < count && selected[i + 1]?.IsTexture == true
                        ? (centers[i] + centers[i + 1]) / 2 + overlapHalf : centers[i] + halfWindow;
                    start = Math.Max(0, left);
                    int length = Math.Min(destination.Length, right) - start;
                    int textureSeed = unchecked(score.seed ^ 0x2931C2A7 ^ (i * 7919));
                    samples = ExtendTexture(samples, length, new System.Random(textureSeed));
                }
                var details = events[i];
                details.startSeconds = start / (float)AudioRate;
                details.durationSeconds = samples.Length / (float)AudioRate;
                RenderForeground(bed, destination, start, samples, clip, details);
            }
            coverage.skipped = uncovered.ToArray();
            coverage.skippedForRepeatSpacing = repeatGaps.ToArray();
            return Array.FindAll(events, item => item != null);
        }

        private Clip[] Candidates(Clip[] supported, float valence, Vector2? bedSpectrum,
            float center, Dictionary<string, float> nextCenterBySource, bool allowNearbyAfterCooldown)
        {
            Clip[] available = Array.FindAll(supported, clip =>
                !nextCenterBySource.TryGetValue(clip.Definition.SourceGroup, out float nextCenter) || center >= nextCenter);
            float best = supported.Min(clip => RetrievalCost(clip, valence, bedSpectrum));
            float limit = best + (foregroundValenceFadeDistance <= 0 && OutsideRange(valence) ? 0 : RetrievalWindow);
            Clip[] shortlist = Array.FindAll(available, clip => RetrievalCost(clip, valence, bedSpectrum) <= limit + 1e-6f);
            if (shortlist.Length != 0 || !allowNearbyAfterCooldown) return shortlist;

            // Extra density can use another compatible recording when the closest matches are cooling down.
            Clip[] nearby = Array.FindAll(available, clip => Math.Abs(clip.Definition.valence - valence) <= DenseFallbackValenceError);
            if (nearby.Length == 0) return nearby;
            float nearbyLimit = nearby.Min(clip => RetrievalCost(clip, valence, bedSpectrum)) + RetrievalWindow;
            return Array.FindAll(nearby, clip => RetrievalCost(clip, valence, bedSpectrum) <= nearbyLimit + 1e-6f);
        }

        private bool OutsideRange(float valence) => valence < foregroundMin || valence > foregroundMax;

        private float ValenceCoverageGain(Clip clip, float valence)
        {
            if (foregroundValenceFadeDistance <= 0) return 1;
            float edgeDistance = Math.Abs(valence - Mathf.Clamp(valence, foregroundMin, foregroundMax));
            float clipDistance = Math.Abs(valence - clip.Definition.valence) - FullValenceMatch;
            float gain = 1 - Fade(Math.Max(edgeDistance, clipDistance) / foregroundValenceFadeDistance);
            return Mathf.InverseLerp(MinimumUsefulCoverageGain, 1, gain);
        }

        private static float RetrievalCost(Clip clip, float valence, Vector2? bedSpectrum) =>
            Math.Abs(clip.Definition.valence - valence) + ScenePenalty * (1 - clip.SceneFit) +
            BackgroundPenalty * (1 - BackgroundFit(clip, bedSpectrum)) + (clip.Definition.sharp ? .016f : 0);

        private static Clip Choose(Clip[] pool, float valence, Vector2? bedSpectrum, System.Random random)
        {
            if (pool.Length == 1) return pool[0];
            float best = pool.Min(clip => RetrievalCost(clip, valence, bedSpectrum));
            var weights = Array.ConvertAll(pool, clip => Math.Exp((best - RetrievalCost(clip, valence, bedSpectrum)) / .024));
            double draw = random.NextDouble() * weights.Sum();
            for (int i = 0; i < weights.Length; i++)
                if ((draw -= weights[i]) < 0) return pool[i];
            return pool[pool.Length - 1];
        }

        private Vector2 MeasureSpectrum(float[] samples, int first, int end)
        {
            float lowStep = 1 - (float)Math.Exp(-2 * Math.PI * 250 / AudioRate);
            float highStep = 1 - (float)Math.Exp(-2 * Math.PI * 1800 / AudioRate);
            float low = samples[first], belowHigh = samples[first];
            double power = 0, lowPower = 0, highPower = 0;
            for (int i = first; i < end; i++)
            {
                float sample = samples[i];
                low += lowStep * (sample - low);
                belowHigh += highStep * (sample - belowHigh);
                float high = sample - belowHigh;
                power += (double)sample * sample;
                lowPower += (double)low * low;
                highPower += (double)high * high;
            }
            double scale = Math.Max(1e-10, power);
            return new Vector2(PowerDb(lowPower / scale), PowerDb(highPower / scale));
        }

        private static float BackgroundFit(Clip clip, Vector2? bedSpectrum)
        {
            if (!bedSpectrum.HasValue) return 1;
            Vector2 bed = bedSpectrum.Value;
            // Penalize bright foregrounds on soft beds more than a mild difference in low end.
            float brightContrast = Math.Max(0, clip.Spectrum.y - bed.y - 3);
            float bassContrast = Math.Abs(clip.Spectrum.x - bed.x);
            return 1 - Mathf.Clamp01((brightContrast + .28f * bassContrast) / 17);
        }

        private float[] ExtendTexture(float[] source, int length, System.Random random)
        {
            var texture = new float[length];
            if (source.Length >= length)
            {
                Array.Copy(source, (source.Length - length) / 2, texture, 0, length);
                return texture;
            }

            int grain = Math.Min(source.Length, AudioRate * 7 / 10);
            int overlap = grain / 3;
            int hop = grain - overlap;
            for (int start = 0; start < length; start += hop)
            {
                int offset = random.Next(source.Length - grain + 1);
                int count = Math.Min(grain, length - start);
                for (int i = 0; i < count; i++)
                {
                    float sample = source[offset + i];
                    if (start > 0 && i < overlap)
                    {
                        float fade = Fade(i / (float)(overlap - 1));
                        sample = texture[start + i] * (float)Math.Sqrt(1 - fade) + sample * (float)Math.Sqrt(fade);
                    }
                    texture[start + i] = sample;
                }
            }
            return texture;
        }

        private float BedRmsNear(float[] bed, int center)
        {
            int halfWindow = AudioRate * 2 / 5;
            int first = Math.Max(0, center - halfWindow);
            int end = Math.Min(bed.Length, center + halfWindow);
            double energy = 0;
            for (int i = first; i < end; i++) energy += (double)bed[i] * bed[i];
            return (float)Math.Sqrt(energy / Math.Max(1, end - first));
        }

        private void RenderForeground(float[] bed, float[] destination, int start, float[] source, Clip clip,
            LayeredForegroundEvent details)
        {
            bool sharp = clip.Definition.sharp;
            bool texture = clip.IsTexture;
            int attack = Math.Min(AudioRate * (texture ? 660 : sharp ? 180 : 95) / 1000, source.Length / 3);
            int release = Math.Min(AudioRate * (texture ? 940 : sharp ? 275 : 185) / 1000, source.Length / 3);
            int rmsWindow = Math.Min(AudioRate / 10, source.Length);
            var shaped = new float[source.Length];
            float low = 0, peak = 0;
            float highBand = sharp ? .56f : texture ? .77f : .88f;
            float lowStep = 1 - (float)Math.Exp(-2 * Math.PI * 1650 / AudioRate);
            double energy = 0, rollingEnergy = 0, maxWindowEnergy = 0;
            for (int i = 0; i < source.Length; i++)
            {
                low += lowStep * (source[i] - low);
                float sample = (low + highBand * (source[i] - low)) *
                    Fade(i / (float)attack) * Fade((source.Length - 1 - i) / (float)release);
                shaped[i] = sample;
                double square = (double)sample * sample;
                energy += square;
                peak = Math.Max(peak, Math.Abs(sample));
                rollingEnergy += square;
                if (i >= rmsWindow) rollingEnergy -= (double)shaped[i - rmsWindow] * shaped[i - rmsWindow];
                maxWindowEnergy = Math.Max(maxWindowEnergy, rollingEnergy);
            }
            float dryRms = (float)Math.Sqrt(energy / shaped.Length);
            float shortRms = (float)Math.Sqrt(maxWindowEnergy / rmsWindow);
            // A fixed minimum would make quiet routes louder whenever a foreground entered.
            float relativeLevel = texture ? .9f : sharp ? 1.20f : 1.42f;
            float rmsLimit = sharp ? .028f : LoudForegroundRms;
            float target = Math.Min(details.bedRmsBeforeMaster * relativeLevel, rmsLimit);
            // Keep the original coverage screen. Closely matching clips that passed it get a usable presentation level.
            float proximity = 1 - Fade(Mathf.InverseLerp(ClearPresentationMatch, SoftPresentationMatch, details.valenceError));
            float presentation = Math.Max(details.valenceCoverageGain, CloseMatchPresentationGain * proximity);
            float gain = presentation * target /
                Math.Max(1e-5f, Math.Max(dryRms, Math.Max(shortRms / (sharp ? 1.75f : 2f), peak / 5.5f)));
            float boostDb = presentation >= .65f && details.valenceError <= SoftPresentationMatch
                ? AudibilityBoost(bed, start, shaped, gain, texture, sharp) : 0;
            gain *= (float)Math.Pow(10, boostDb / 20);
            details.presentationCoverageGain = presentation;
            details.audibilityBoostDb = boostDb;
            details.directRmsBeforeMaster = gain * dryRms;
            details.max100MsRmsBeforeMaster = gain * shortRms;
            details.attackSeconds = attack / (float)AudioRate;
            details.releaseSeconds = release / (float)AudioRate;
            for (int i = Math.Max(0, -start); i < Math.Min(shaped.Length, destination.Length - start); i++)
                destination[start + i] += shaped[i] * gain;

            if (texture) return;

            // Quiet, low-passed early reflections soften the join with the continuous bed.
            int firstDelay = AudioRate * 23 / 1000, secondDelay = AudioRate * 61 / 1000, thirdDelay = AudioRate * 138 / 1000;
            details.reflectionTailSeconds = Math.Max(0, Math.Min(thirdDelay, destination.Length - start - shaped.Length)) /
                (float)AudioRate;
            low = 0;
            for (int i = 0; i < shaped.Length; i++)
            {
                low += lowStep * (shaped[i] - low);
                int near = start + i + firstDelay, middle = start + i + secondDelay, far = start + i + thirdDelay;
                if (near >= 0 && near < destination.Length) destination[near] += low * gain * .048f;
                if (middle >= 0 && middle < destination.Length) destination[middle] += low * gain * .031f;
                if (far >= 0 && far < destination.Length) destination[far] += low * gain * .017f;
            }
        }

        private struct MixPower
        {
            public double Bed, Foreground, Cross;
            public double Total => Math.Max(0, Bed + Foreground + 2 * Cross);

            public MixPower WithBedGain(double gain) => new MixPower
                { Bed = Bed * gain * gain, Foreground = Foreground, Cross = Cross * gain };

            public void Accumulate(float bed, float foreground, int direction)
            {
                Bed += direction * (double)bed * bed;
                Foreground += direction * (double)foreground * foreground;
                Cross += direction * (double)bed * foreground;
            }
        }

        private MixPower[] MeasureMix(float[] bed, float[] foreground, int frames, int halfWindow, CancellationToken token)
        {
            var result = new MixPower[frames];
            var running = new MixPower();
            int first = 0, end = 0;
            for (int frame = 0; frame < frames; frame++)
            {
                if (frame % ControlRate == 0) token.ThrowIfCancellationRequested();
                int center = frame * BinSamples;
                int left = Math.Max(0, center - halfWindow);
                int right = Math.Min(bed.Length, center + halfWindow);
                while (end < right)
                {
                    running.Accumulate(bed[end], foreground[end], 1);
                    end++;
                }
                while (first < left)
                {
                    running.Accumulate(bed[first], foreground[first], -1);
                    first++;
                }
                double width = end - first;
                result[frame] = new MixPower { Bed = Math.Max(0, running.Bed / width),
                    Foreground = Math.Max(0, running.Foreground / width), Cross = running.Cross / width };
            }
            return result;
        }

        private float[] TargetPower(float[] arousalRms)
        {
            var target = new float[arousalRms.Length];
            int radius = MixHalfWindow / BinSamples;
            for (int i = 0; i < target.Length; i++)
            {
                int first = Math.Max(0, i - radius), end = Math.Min(target.Length, i + radius);
                double power = 0;
                for (int j = first; j < end; j++) power += (double)arousalRms[j] * arousalRms[j];
                target[i] = (float)(power / (end - first) * Math.Pow(10, TargetHeadroomDb / 10));
            }
            return target;
        }

        private struct BedBands
        {
            private float low, belowHigh;

            public Vector3 Split(float sample, float lowStep, float highStep)
            {
                low += lowStep * (sample - low);
                belowHigh += highStep * (sample - belowHigh);
                return new Vector3(low, belowHigh - low, sample - belowHigh);
            }
        }

        private static Vector3 BandPower(Vector3 bands) => Vector3.Scale(bands, bands);

        private float BandStep(float frequency) => 1 - (float)Math.Exp(-2 * Math.PI * frequency / AudioRate);

        private float AudibilityBoost(float[] bed, int start, float[] foreground, float gain, bool texture, bool sharp)
        {
            int first = Math.Max(0, -start);
            int samples = Math.Min(foreground.Length, bed.Length - start) - first;
            int window = ForegroundHalfWindow * 2;
            int count = samples / window;
            if (count == 0 || gain <= 0) return 0;

            float lowStep = BandStep(BedLowSplitHz), highStep = BandStep(BedHighSplitHz);
            var bedFilter = new BedBands();
            var foregroundFilter = new BedBands();
            for (int i = Math.Max(0, start + first - BinSamples); i < start + first; i++)
                bedFilter.Split(bed[i], lowStep, highStep);
            var bedPower = new Vector3[count];
            var foregroundPower = new Vector3[count];
            Vector3 eventPower = default;
            for (int frame = 0; frame < count; frame++)
            {
                int left = first + frame * window;
                Vector3 bedWindow = default, foregroundWindow = default;
                for (int i = left; i < left + window; i++)
                {
                    bedWindow += BandPower(bedFilter.Split(bed[i + start], lowStep, highStep));
                    foregroundWindow += BandPower(foregroundFilter.Split(foreground[i], lowStep, highStep));
                }
                bedPower[frame] = bedWindow;
                foregroundPower[frame] = foregroundWindow;
                eventPower += foregroundWindow;
            }
            int band = eventPower.x >= eventPower.y ? 0 : 1;
            if (eventPower.z > eventPower[band]) band = 2;
            float strongest = foregroundPower.Max(power => power[band]);
            if (strongest <= 1e-9f) return 0;

            // Use energetic portions of the call in its dominant band, excluding the quiet gaps between calls.
            double foregroundActive = 0, bedActive = 0;
            for (int frame = 0; frame < count; frame++)
            {
                if (foregroundPower[frame][band] < .40f * strongest) continue;
                foregroundActive += foregroundPower[frame][band];
                bedActive += bedPower[frame][band];
            }
            float contrastDb = PowerDb(foregroundActive * gain * gain) - PowerDb(bedActive);
            float targetDb = texture ? -5 : -2.5f;
            return Mathf.Clamp(targetDb - contrastDb, 0, sharp ? 2 : 4.5f);
        }

        private Vector3[] MakeSpaceInBed(float[] bed, float[] foreground, int frames, CancellationToken token)
        {
            float lowStep = BandStep(BedLowSplitHz), highStep = BandStep(BedHighSplitHz);
            var bedFilter = new BedBands();
            var foregroundFilter = new BedBands();
            var cuts = new float[3][] { new float[frames], new float[frames], new float[frames] };
            for (int frame = 0; frame < frames - 1; frame++)
            {
                if (frame % ControlRate == 0) token.ThrowIfCancellationRequested();
                Vector3 bedPower = default, foregroundPower = default;
                int start = frame * BinSamples;
                for (int i = start; i < start + BinSamples; i++)
                {
                    bedPower += BandPower(bedFilter.Split(bed[i], lowStep, highStep));
                    foregroundPower += BandPower(foregroundFilter.Split(foreground[i], lowStep, highStep));
                }
                float bedTotal = bedPower.x + bedPower.y + bedPower.z;
                float foregroundTotal = foregroundPower.x + foregroundPower.y + foregroundPower.z;
                if (bedTotal <= 1e-9f || foregroundTotal <= 1e-9f) continue;
                float activity = Fade((PowerDb(foregroundTotal) - PowerDb(bedTotal) + 20) / 14);
                int maskedBand = 0;
                float strongest = 0;
                for (int band = 0; band < cuts.Length; band++)
                {
                    float overlap = Fade((foregroundPower[band] / foregroundTotal - .14f) / .36f) *
                        Fade((bedPower[band] / bedTotal - .10f) / .35f);
                    float ratio = PowerDb(foregroundPower[band]) - PowerDb(bedPower[band]);
                    float masking = overlap * (1 - Fade((ratio - 3) / 6));
                    if (masking <= strongest) continue;
                    strongest = masking;
                    maskedBand = band;
                }
                cuts[maskedBand][frame] = -MaximumBedBandCutDb * activity * strongest;
            }

            // Leave wideband ambience intact and smooth the selected band over each onset and tail.
            foreach (var band in cuts) Smooth(band, .085);
            var gainDb = new Vector3[frames];
            for (int i = 0; i < frames; i++)
                gainDb[i] = new Vector3(cuts[0][i], cuts[1][i], cuts[2][i]);

            bedFilter = new BedBands();
            Vector3 previous = BandGainDelta(gainDb[0]);
            for (int frame = 1; frame < frames; frame++)
            {
                if (frame % ControlRate == 0) token.ThrowIfCancellationRequested();
                Vector3 next = BandGainDelta(gainDb[frame]);
                int start = (frame - 1) * BinSamples;
                for (int i = 0; i < BinSamples; i++)
                {
                    int sample = start + i;
                    Vector3 bands = bedFilter.Split(bed[sample], lowStep, highStep);
                    bed[sample] += Vector3.Dot(bands, Vector3.LerpUnclamped(previous, next, i / (float)BinSamples));
                }
                previous = next;
            }
            return gainDb;
        }

        private static Vector3 BandGainDelta(Vector3 gainDb) => new Vector3(
            (float)Math.Pow(10, gainDb.x / 20) - 1, (float)Math.Pow(10, gainDb.y / 20) - 1,
            (float)Math.Pow(10, gainDb.z / 20) - 1);

        private static float[] MixLevelCorrection(MixPower[] measured, float[] target, float[] shelfGainDb)
        {
            var gain = new float[target.Length];
            for (int i = 0; i < gain.Length; i++)
            {
                double total = measured[i].Total;
                float shelfMakeup = shelfGainDb == null ? 0 :
                    MaximumShelfLevelMakeupDb * Mathf.Clamp01(-shelfGainDb[i] / MaximumBedHighShelfCutDb);
                gain[i] = total > 1e-12 ? Mathf.Clamp(PowerDb(target[i] / total), MinimumBedGainDb,
                    MaximumBedGainDb + shelfMakeup) : 0;
            }
            Smooth(gain, .28);
            return gain;
        }

        private static float PowerDb(double power) => (float)(10 * Math.Log10(Math.Max(1e-14, power)));

        private static void LimitForegroundSlope(float[] gain)
        {
            const float approach = 30f / ControlRate;
            const float recovery = 16f / ControlRate;
            for (int i = gain.Length - 2; i >= 0; i--) gain[i] = Math.Min(gain[i], gain[i + 1] + approach);
            for (int i = 1; i < gain.Length; i++) gain[i] = Math.Min(gain[i], gain[i - 1] + recovery);
        }

        private void ApplyFrameGain(float[] samples, float[] gainDb, CancellationToken token)
        {
            float previous = (float)Math.Pow(10, gainDb[0] / 20);
            for (int frame = 1; frame < gainDb.Length; frame++)
            {
                if (frame % ControlRate == 0) token.ThrowIfCancellationRequested();
                float next = (float)Math.Pow(10, gainDb[frame] / 20);
                int start = (frame - 1) * BinSamples;
                for (int i = 0; i < BinSamples; i++) samples[start + i] *= Mathf.LerpUnclamped(previous, next, i / (float)BinSamples);
                previous = next;
            }
        }

        private LayeredMixDiagnostics BalanceMix(float[] bed, float[] foreground, float[] arousalRms,
            bool hasForeground, float[] shelfGainDb, float bedTrimDb, CancellationToken token)
        {
            int frames = arousalRms.Length;
            float[] target = TargetPower(arousalRms);
            float foregroundLimitDb = bedTrimDb < 0 ? ForegroundLimitWithReducedBedDb : ForegroundLimitDb;
            MixPower[] rawSlow = MeasureMix(bed, foreground, frames, MixHalfWindow, token);
            MixPower[] rawShort = MeasureMix(bed, foreground, frames, ForegroundHalfWindow, token);
            var limiterGain = new float[frames];
            var bandGain = new Vector3[frames];
            if (hasForeground)
            {
                bandGain = MakeSpaceInBed(bed, foreground, frames, token);
                MixPower[] cleared = MeasureMix(bed, foreground, frames, ForegroundHalfWindow, token);
                for (int i = 0; i < frames; i++)
                {
                    MixPower power = cleared[i];
                    const float prominenceMarginDb = .5f;
                    float prominence = power.Foreground > 1e-12 ? foregroundLimitDb - prominenceMarginDb +
                        PowerDb(power.Bed) + bedTrimDb - PowerDb(power.Foreground) : 0;
                    limiterGain[i] = Mathf.Clamp(prominence, MinimumForegroundGainDb, 0);
                }
                LimitForegroundSlope(limiterGain);
                ApplyFrameGain(foreground, limiterGain, token);
            }

            // Solve the shared route gain before the bed trim so level matching does not undo that trim.
            MixPower[] balanced = hasForeground ? MeasureMix(bed, foreground, frames, MixHalfWindow, token) : rawSlow;
            float[] mixGain = MixLevelCorrection(balanced, target, shelfGainDb);
            float[] bedGain = bedTrimDb == 0 ? mixGain : Array.ConvertAll(mixGain, gain => gain + bedTrimDb);
            ApplyFrameGain(bed, bedGain, token);
            if (hasForeground) ApplyFrameGain(foreground, mixGain, token);
            MixPower[] finalSlow = MeasureMix(bed, foreground, frames, MixHalfWindow, token);
            MixPower[] finalShort = MeasureMix(bed, foreground, frames, ForegroundHalfWindow, token);
            float maximumGain = MaximumBedGainDb + (shelfGainDb == null ? 0 : MaximumShelfLevelMakeupDb);
            var report = DescribeMix(target, rawSlow, rawShort, finalSlow, finalShort, mixGain, bedGain,
                limiterGain, bandGain, maximumGain, bedTrimDb, foregroundLimitDb);
            for (int i = 0; i < bed.Length; i++)
            {
                if (i % AudioRate == 0) token.ThrowIfCancellationRequested();
                bed[i] += foreground[i];
            }
            return report;
        }

        private LayeredMixDiagnostics DescribeMix(float[] target, MixPower[] rawSlow, MixPower[] rawShort,
            MixPower[] finalSlow, MixPower[] finalShort, float[] mixGain, float[] bedGain,
            float[] limiterGain, Vector3[] bandGain, float maximumGain, float bedTrimDb, float foregroundLimitDb)
        {
            int frames = target.Length;
            double bedTrim = Math.Pow(10, bedTrimDb / 20);
            var report = new LayeredMixDiagnostics { controlRate = ControlRate, targetWindowSeconds = 2 * MixHalfWindow / (float)AudioRate,
                foregroundWindowSeconds = 2 * ForegroundHalfWindow / (float)AudioRate, targetHeadroomDb = TargetHeadroomDb,
                foregroundLimitDb = foregroundLimitDb, minimumBedGainDb = MinimumBedGainDb + bedTrimDb,
                maximumBedGainDb = maximumGain + bedTrimDb,
                targetMixRms = new float[frames], mixedRmsBeforeMaster = new float[frames], bedGainDb = bedGain,
                foregroundGainDb = new float[frames], foregroundLimiterGainDb = limiterGain,
                bedLowSplitHz = BedLowSplitHz, bedHighSplitHz = BedHighSplitHz, maximumBedBandCutDb = MaximumBedBandCutDb,
                bedBandGainDb = bandGain, bedRms100Ms = new float[frames], foregroundRms100Ms = new float[frames],
                rawForegroundPeakDb = -140, foregroundPeakDb = -140 };
            for (int i = 0; i < frames; i++)
            {
                double targetPower = target[i] * bedTrim * bedTrim;
                report.targetMixRms[i] = (float)Math.Sqrt(targetPower);
                report.mixedRmsBeforeMaster[i] = (float)Math.Sqrt(finalSlow[i].Total);
                report.bedRms100Ms[i] = (float)Math.Sqrt(finalShort[i].Bed);
                report.foregroundRms100Ms[i] = (float)Math.Sqrt(finalShort[i].Foreground);
                report.foregroundGainDb[i] = mixGain[i] + limiterGain[i];
                if (i < ControlRate || i >= frames - ControlRate) continue;
                report.measuredWindows++;
                MixPower raw = rawSlow[i].WithBedGain(bedTrim);
                float rawError = PowerDb(raw.Total) - PowerDb(targetPower);
                float error = PowerDb(finalSlow[i].Total) - PowerDb(targetPower);
                report.rawMeanErrorDb += Math.Abs(rawError);
                report.meanErrorDb += Math.Abs(error);
                if (rawError > 1) report.rawOverTargetWindows++;
                if (error > 1) report.overTargetWindows++;
                if (raw.Foreground > .10 * raw.Bed)
                {
                    report.activeWindows++;
                    report.rawActiveMeanErrorDb += Math.Abs(rawError);
                    report.activeMeanErrorDb += Math.Abs(error);
                }
                float rawRatio = PowerDb(rawShort[i].Foreground) - PowerDb(rawShort[i].Bed * bedTrim * bedTrim);
                float ratio = PowerDb(finalShort[i].Foreground) - PowerDb(finalShort[i].Bed);
                report.rawForegroundPeakDb = Math.Max(report.rawForegroundPeakDb, rawRatio);
                report.foregroundPeakDb = Math.Max(report.foregroundPeakDb, ratio);
                if (rawRatio > foregroundLimitDb) report.rawForegroundOverLimitWindows++;
                if (ratio > foregroundLimitDb) report.foregroundOverLimitWindows++;
            }
            report.rawMeanErrorDb /= Math.Max(1, report.measuredWindows);
            report.meanErrorDb /= Math.Max(1, report.measuredWindows);
            report.rawActiveMeanErrorDb /= Math.Max(1, report.activeWindows);
            report.activeMeanErrorDb /= Math.Max(1, report.activeWindows);
            return report;
        }

        private float MixOutput(float[] samples, float attackSeconds, float outputTrim, CancellationToken token)
        {
            float peak = 0;
            for (int i = 0; i < samples.Length; i++)
            {
                if (i % AudioRate == 0) token.ThrowIfCancellationRequested();
                float edge = Fade(i / (attackSeconds * AudioRate)) * Fade((samples.Length - 1 - i) / (.65f * AudioRate));
                samples[i] *= OutputGain * edge;
                peak = Math.Max(peak, Math.Abs(samples[i]));
            }
            float correction = peak > MaxMixSample ? MaxMixSample / peak * outputTrim : outputTrim;
            if (correction == 1) return OutputGain;
            for (int i = 0; i < samples.Length; i++) samples[i] *= correction;
            return OutputGain * correction;
        }

        private static void RenderHaptic(float[] destination, int rate, RouteAnchor carrier, float[] intensity, CancellationToken token)
        {
            for (int i = 0; i < destination.Length; i++)
            {
                if (i % rate == 0) token.ThrowIfCancellationRequested();
                float drive = Interpolate(intensity, i * (float)ControlRate / rate);
                float edge = Fade(i / (.30f * rate)) * Fade((destination.Length - 1 - i) / (.65f * rate));
                // Keep a low drive at the weakest endpoint and use the same carrier along the entire route.
                destination[i] = edge * carrier.amplitude * (.12f + .88f * drive) *
                    (float)Math.Sin(2 * Math.PI * carrier.frequency * i / rate);
            }
        }

        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        private static bool ValidCoordinate(float value) => Finite(value) && value >= -1 && value <= 1;

        private static float Interpolate(float[] samples, float index)
        {
            float clamped = Mathf.Clamp(index, 0, samples.Length - 1);
            int first = (int)clamped;
            return Mathf.LerpUnclamped(samples[first], samples[Math.Min(first + 1, samples.Length - 1)], clamped - first);
        }

        private static float Fade(float value)
        {
            float t = Mathf.Clamp01(value);
            return t * t * (3 - 2 * t);
        }
    }
}
