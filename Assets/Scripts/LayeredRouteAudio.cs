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
        public string displayName, sourceFile, sourceCredit, labelZh, ratingSourceUrl, originalSha256;
        public string Label => string.IsNullOrEmpty(labelZh) ? ForegroundCueShapes.Label(clipId) : labelZh;
        public float startSeconds, centerSeconds, durationSeconds, targetValence, clipValence, clipArousal;
        public float activation;
        public float sourceDurationSeconds, sceneFit, backgroundFit, valenceError, retrievalCost;
        public float bedRmsBeforeMaster, directRmsBeforeMaster, max100MsRmsBeforeMaster;
        public float attackSeconds, releaseSeconds, reflectionTailSeconds;
        public float valenceCoverageGain = 1, repeatIntervalSeconds;
        public float presentationCoverageGain = 1, audibilityBoostDb;
        public string acousticFamily;
        public int targetValenceBand, sourceValenceBand;
        public string valenceBandFallbackReason;
        public float placementTrimDb;
        public bool outsideValenceRange, approximateValence, clipArousalMeasured;
        public string[] eligibleClips;
        // 20 ms RMS of this event's audible contribution before the shared mix bus.
        // Bin zero starts at max(0, startSeconds), including clips truncated at the route edge.
        [NonSerialized] internal float[] visualRms;
    }

    [Serializable] public struct LayeredForegroundTarget
    {
        public float centerSeconds, targetValence;
    }

    [Serializable] public sealed class LayeredValencePool
    {
        public string[] sourceIds, sourceLabels;
    }

    [Serializable] public sealed class LayeredForegroundCoverage
    {
        public float targetFraction, actualFraction, targetSeconds, actualSeconds;
        public int approximateCount;
        public int[] siteValenceBandCounts;
        public LayeredValencePool[] siteValencePools;
        // Kept for reading and replaying earlier exported scores.
        public float minValence, maxValence, fadeDistance;
        public int opportunitiesPer30Seconds, plannedCount;
        public LayeredForegroundTarget[] skipped = Array.Empty<LayeredForegroundTarget>();
        public LayeredForegroundTarget[] skippedForRepeatSpacing = Array.Empty<LayeredForegroundTarget>();
        public LayeredForegroundTarget[] skippedAtEdges = Array.Empty<LayeredForegroundTarget>();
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
        internal const string Version = "arousal-valence-layered-v18";
        internal const int ControlRate = 50;
        private const int NativeAudioRate = 24000;
        private const int LastReflectionMs = 138;
        private const double SmoothingSeconds = .18;
        private const double BedLevelCorrection = .20;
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
        private const float ApproximateValenceError = .15f;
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
            public string sourceCategory, sourceUrl, displayName, source, sourceCredit, siteId;
            public string[] siteIds;
            public string labelZh, ratingSourceUrl, originalSha256;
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

        // Authored hypotheses about which events could be heard together at one listening position.
        // Recording identities and listener ratings remain separate from these context assignments.
        private sealed class ListeningSite
        {
            internal readonly string Id, Name;
            internal readonly float ReflectionGain;
            internal readonly HashSet<string> Sources;

            internal ListeningSite(string id, string name, float reflections, params string[] sources)
            {
                Id = id;
                Name = name;
                ReflectionGain = reflections;
                Sources = new HashSet<string>(sources, StringComparer.Ordinal);
            }
        }

        private static readonly Dictionary<string, ListeningSite[]> Sites = new Dictionary<string, ListeningSite[]>
        {
            ["coast"] = new [] {
                new ListeningSite("coast-inlet", "内湾泊岸", .24f, "naturalistic-tr24", "nessti-waterbubbling", "aad-147", "aad-737"),
                new ListeningSite("coast-surf", "外海潮线", .12f, "nessti-ocean", "aad-687", "aad-147") },
            ["forest"] = new [] {
                new ListeningSite("forest-canopy", "林间小径", .40f, "nessti-footsteps", "nessti-owl", "nessti-bat",
                    "aad-001", "aad-175", "aad-349", "aad-370"),
                new ListeningSite("forest-bank", "溪畔湿地", .28f, "nessti-cricket", "nessti-frog", "naturalistic-nw1",
                    "naturalistic-nw2", "naturalistic-oa23", "naturalistic-oa25", "aad-202") },
            ["street"] = new [] {
                new ListeningSite("street-traffic", "沿街车道", .55f, "aad-577", "aad-413", "aad-529", "nessti-bicycle",
                    "naturalistic-tr25", "naturalistic-tr26"),
                new ListeningSite("street-frontage", "临街步道", .72f, "nessti-pigeon", "nessti-footsteps", "nessti-door",
                    "nessti-doorknob", "nessti-bicycle") },
            ["station"] = new [] {
                new ListeningSite("station-hall", "候车厅", 1, "nessti-footsteps", "nessti-door", "nessti-coin",
                    "nessti-doorknob", "naturalistic-me20"),
                new ListeningSite("station-platform", "轨旁站台", .65f, "nessti-train", "aad-038", "aad-317", "nessti-footsteps") }
        };

        internal static string SiteIdForSeed(string theme, int seed) => Sites[theme][SiteIndex(seed)].Id;
        private static int SiteIndex(int seed) => (seed & 1) == 1 ? 0 : 1;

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
        private readonly bool steadyBedEnvelope, siteBoundBeds;
        private readonly ListeningSite[] listeningSites;

        private LayeredRouteAudio(Catalog catalog, Theme theme)
        {
            this.catalog = catalog;
            listeningSites = Sites[theme.id];
            steadyBedEnvelope = theme.steadyBedEnvelope;
            beds = LoadAudio(theme.beds, true);
            siteBoundBeds = beds.Any(b => !string.IsNullOrEmpty(b.Definition.siteId));
            if (siteBoundBeds && (beds.Any(b => !listeningSites.Any(site => site.Id == b.Definition.siteId)) ||
                listeningSites.Any(site => !beds.Any(b => b.Definition.siteId == site.Id))))
                throw new InvalidDataException("实录底声缺少对应聆听地点：" + theme.id);
            foreground = catalog.schemaVersion >= 2 ? LoadAudio(catalog.foreground, false, theme.id) :
                LoadAudio(theme.foreground, false);
        }

        internal static LayeredRouteAudio Load(string id)
        {
            var resource = Resources.Load<TextAsset>(CatalogResource);
            if (resource == null)
                throw new FileNotFoundException("缺少实录情绪混音素材包。可先打开项目的 Open-Layered-Studio.cmd。如需在 Unity Editor 使用，按 HANDOFF.md 的“换电脑恢复”运行 Training/va_curve/prepare_unity_layered.py。");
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
                int maxForegroundSeconds = catalog.schemaVersion == 3 &&
                    (item.siteIds?.Length > 0 || item.RatingDataset == "AAD") ? 9 : 4;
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
            if (item.ActivationKind != ArousalRating && item.ActivationKind != StartlingnessRating) return false;
            if (item.siteIds == null || item.siteIds.Length == 0) return item.Activation <= 0;
            return !string.IsNullOrWhiteSpace(item.labelZh) && !string.IsNullOrWhiteSpace(item.ratingSourceUrl) &&
                item.siteIds.All(id => Sites.Values.Any(group => group.Any(site => site.Id == id)));
        }

        internal Controls Render(AffectRouteTracks tracks, RouteAnchor carrier, CancellationToken token)
        {
            var score = tracks.Score;
            var site = listeningSites[siteBoundBeds ? SiteIndex(score.seed) : 0];
            var siteBeds = siteBoundBeds ? Array.FindAll(beds, clip => clip.Definition.siteId == site.Id) : beds;
            var siteSources = Array.FindAll(foreground, clip => clip.Definition.siteIds?.Length > 0
                ? Array.IndexOf(clip.Definition.siteIds, site.Id) >= 0 : site.Sources.Contains(clip.Definition.id));
            if (siteSources.Length == 0 && catalog.schemaVersion < 3) siteSources = foreground;
            score.layeredSiteId = site.Id;
            score.layeredSiteName = site.Name;
            score.layeredSiteBoundBeds = siteBoundBeds;
            var controls = BuildControls(score, token);
            var bedRandom = new System.Random(score.seed ^ 0x19E2A5B1);
            var chosenBed = siteBeds[bedRandom.Next(siteBeds.Length)];
            var loop = PrepareBedLoop(chosenBed.Samples, token);
            int start = bedRandom.Next(loop.Length);
            RenderBed(tracks.Audio, loop, start, controls.TargetRms, token);
            score.layeredBed = chosenBed.Definition.id;
            score.layeredBedName = chosenBed.Definition.displayName;
            score.layeredBedSourceCategory = chosenBed.Definition.sourceCategory;
            score.layeredBedSourceUrl = chosenBed.Definition.sourceUrl;
            score.layeredBedSourceCredit = chosenBed.Definition.sourceCredit;
            score.layeredBedEnvelope = "slow-arousal-field-contour-v1";
            score.layeredBedOffsetSeconds = start / (float)AudioRate;
            score.layeredControlRate = ControlRate;
            score.layeredBedMixTrimDb = steadyBedEnvelope ? SoftBedMixTrimDb : 0;
            float bedTrim = (float)Math.Pow(10, score.layeredBedMixTrimDb / 20);
            score.layeredTargetBedRms = steadyBedEnvelope
                ? Array.ConvertAll(controls.TargetRms, rms => rms * bedTrim) : controls.TargetRms;
            var foregroundTrack = new float[tracks.Audio.Length];
            score.layeredForeground = MixForeground(tracks.Audio, foregroundTrack, score, site, siteSources, token);
            if (steadyBedEnvelope && chosenBed.Definition.sourceCategory == "wind in leaves")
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
            // Let the actual site recording supply its own local swells, pauses and rhythms.
            // Arousal supplies a bounded slow change in scene level. Fast reference texture still drives touch.
            float neutral = Mathf.InverseLerp(catalog.arousalMin, catalog.arousalMax, 0);
            float neutralDb = Interpolate(catalog.levelDbfs, neutral * (catalog.levelDbfs.Length - 1));
            for (int i = 0; i < samples; i++)
            {
                float offsetDb = Mathf.Clamp(.60f * (result.LevelDbfs[i] - neutralDb), -7, 7);
                float trimDb = steadyBedEnvelope ? SoftBedTargetTrimDb : 0;
                float baseLevel = (float)Math.Pow(10, (neutralDb + offsetDb + trimDb) / 20);
                float measured = result.TargetRms[i] / Math.Max(1e-10f, sourceStrength[i]);
                result.TargetRms[i] = baseLevel * Mathf.Lerp(1, Mathf.Clamp(measured, .65f, 1.55f), .12f);
            }
            Smooth(result.TargetRms, 1.25);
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

        internal static float CoverageFraction(LayeredForegroundDensity density) => density switch
        {
            LayeredForegroundDensity.Off => 0,
            LayeredForegroundDensity.Sparse => .15f,
            LayeredForegroundDensity.Dense or LayeredForegroundDensity.ExtraDense => .50f,
            _ => 1f / 3
        };

        private sealed class EventOption
        {
            internal Clip Clip;
            internal string Family;
            internal int Center, ClipIndex, FamilyIndex, TargetBand, SourceBand;
            internal bool Reserve;
            internal string FallbackReason;
            internal float Valence, Cost;
            internal Vector2? BedSpectrum;
            internal string[] Eligible;
        }

        private struct DurationState
        {
            internal EventOption Last;
            internal int Samples, PreviousBin;
            internal float Cost;
        }

        // Fixed across listening sites and routes. Edges are left-inclusive in labeled V space.
        internal static int ValenceBand(float v) => v < -.6f ? 0 : v < -.2f ? 1 : v < .2f ? 2 : v < .6f ? 3 : 4;

        private LayeredForegroundEvent[] MixForeground(float[] bed, float[] destination, AffectRouteScore score,
            ListeningSite site, Clip[] siteSources, CancellationToken token)
        {
            float fraction = CoverageFraction(score.layeredForegroundDensity);
            var coverage = new LayeredForegroundCoverage {
                minValence = siteSources.Length == 0 ? 0 : siteSources.Min(c => c.Definition.valence),
                maxValence = siteSources.Length == 0 ? 0 : siteSources.Max(c => c.Definition.valence),
                targetFraction = fraction, targetSeconds = score.seconds * fraction,
                siteValencePools = Enumerable.Range(0, 5).Select(band => {
                    var members = siteSources.Select(c => c.Definition).Where(d => ValenceBand(d.valence) == band)
                        .OrderBy(d => d.valence).ThenBy(d => d.id, StringComparer.Ordinal).ToArray();
                    return new LayeredValencePool {
                        sourceIds = Array.ConvertAll(members, d => d.id),
                        sourceLabels = Array.ConvertAll(members, d => string.IsNullOrEmpty(d.labelZh) ?
                            ForegroundCueShapes.Label(d.id) : d.labelZh) };
                }).ToArray()
            };
            coverage.siteValenceBandCounts = Array.ConvertAll(coverage.siteValencePools, pool => pool.sourceIds.Length);
            score.layeredForegroundCoverage = coverage;
            var plan = PlanCoverage(bed, score, siteSources, coverage.targetSeconds, token);
            coverage.plannedCount = plan.Length;
            var events = new List<LayeredForegroundEvent>(plan.Length);
            var previousMix = Array.Empty<float>();
            bool omitRequested = !string.IsNullOrEmpty(score.omittedForegroundId);
            bool omitted = false;
            int actualSamples = 0;
            foreach (var placement in plan)
            {
                token.ThrowIfCancellationRequested();
                var clip = placement.Clip;
                var definition = clip.Definition;
                int center = placement.Center, start = center - clip.Samples.Length / 2;
                if (omitRequested && center == score.omittedForegroundCenterSample && definition.id == score.omittedForegroundId)
                {
                    omitted = true;
                    continue;
                }
                float valence = placement.Valence;
                bool outside = valence < coverage.minValence || valence > coverage.maxValence;
                float error = Math.Abs(definition.valence - valence);
                bool measuredArousal = definition.ActivationKind == ArousalRating;
                var details = new LayeredForegroundEvent { clipId = definition.id, acousticFamily = placement.Family,
                    displayName = definition.displayName, sourceFile = definition.source, sourceCredit = definition.sourceCredit,
                    labelZh = definition.labelZh, ratingSourceUrl = definition.ratingSourceUrl, originalSha256 = definition.originalSha256,
                    renderRole = clip.IsTexture ? TextureRole : PointRole, centerSeconds = center / (float)AudioRate,
                    startSeconds = start / (float)AudioRate, durationSeconds = clip.Samples.Length / (float)AudioRate,
                    sourceDurationSeconds = clip.Samples.Length / (float)AudioRate, targetValence = valence,
                    clipValence = definition.valence, clipArousal = measuredArousal ? definition.Activation : 0,
                    clipArousalMeasured = measuredArousal, ratingDataset = definition.RatingDataset,
                    activationKind = definition.ActivationKind, activation = definition.Activation, sourceGroup = definition.SourceGroup,
                    repeatIntervalSeconds = clip.IsTexture ? TextureRepeatSeconds : PointRepeatSeconds,
                    targetValenceBand = placement.TargetBand, sourceValenceBand = placement.SourceBand,
                    valenceBandFallbackReason = placement.FallbackReason, outsideValenceRange = outside,
                    approximateValence = outside || error > ApproximateValenceError || placement.TargetBand != placement.SourceBand,
                    bedRmsBeforeMaster = BedRmsNear(bed, center), placementTrimDb = score.layeredForegroundLevelDb,
                    sceneFit = clip.SceneFit, valenceError = error, backgroundFit = BackgroundFit(clip, placement.BedSpectrum),
                    retrievalCost = RetrievalCost(clip, valence, placement.BedSpectrum), eligibleClips = placement.Eligible };
                int tail = clip.IsTexture ? 0 : AudioRate * LastReflectionMs / 1000;
                int audible = Math.Min(destination.Length - start, clip.Samples.Length + tail);
                if (previousMix.Length < audible) previousMix = new float[audible];
                Array.Copy(destination, start, previousMix, 0, audible);
                RenderForeground(bed, destination, start, clip.Samples, clip, details, site.ReflectionGain);
                details.visualRms = MeasureEvent(destination, previousMix, start, audible);
                events.Add(details);
                actualSamples += clip.Samples.Length;
                if (details.approximateValence) coverage.approximateCount++;
            }
            if (omitRequested && !omitted)
                throw new InvalidOperationException("在当前路线中找不到要移除的声段。");
            // The direct recordings are disjoint. Early reflections and silence inside a clip
            // do not change its scheduled duration; this is a timeline measure, not detectability.
            coverage.actualSeconds = actualSamples / (float)AudioRate;
            coverage.actualFraction = actualSamples / (float)destination.Length;
            return events.ToArray();
        }

        private EventOption[] PlanCoverage(float[] bed, AffectRouteScore score, Clip[] sources,
            float targetSeconds, CancellationToken token)
        {
            if (targetSeconds <= 0) return Array.Empty<EventOption>();
            var clips = sources.Where(clip => clip.Samples.Length <= bed.Length).ToArray();
            if (clips.Length == 0) return Array.Empty<EventOption>();
            int target = (int)Math.Round(targetSeconds * AudioRate);
            int shortest = clips.Min(clip => clip.Samples.Length), longest = clips.Max(clip => clip.Samples.Length);
            int minCount = Math.Max(1, target / longest);
            int maxCount = Math.Max(minCount, (int)Math.Ceiling(target / (double)shortest));
            // Compare several event counts: many short cues and a few long recordings can
            // cover the same time but match very different parts of a particular A-via-B route.
            var counts = new SortedSet<int>();
            int steps = Math.Min(16, maxCount - minCount);
            for (int i = 0; i <= steps; i++)
                counts.Add(minCount + (int)Math.Round((maxCount - minCount) * i / (double)Math.Max(1, steps)));
            counts.Add(Math.Min(maxCount, minCount + 1));
            counts.Add(Math.Max(minCount, maxCount - 1));
            var spectra = new Vector2?[score.seconds + 1];
            if (score.layeredMatchForegroundToBed)
                for (int sec = 0; sec <= score.seconds; sec++)
                {
                    token.ThrowIfCancellationRequested();
                    int half = AudioRate * 2 / 5;
                    spectra[sec] = MeasureSpectrum(bed, Math.Max(0, sec * AudioRate - half),
                        Math.Min(bed.Length, sec * AudioRate + half));
                }
            float bestCost = float.PositiveInfinity;
            EventOption[] best = Array.Empty<EventOption>();
            // A fixed grid can put both available positions on the same side of a band boundary.
            // Also evaluate a modest early/late phase shift, keeping the first and last boundaries fixed.
            var phases = new[] { 0f, .45f, -.45f };
            var candidates = counts.SelectMany(count => phases.Select(phase =>
                MakeEventSlots(bed.Length, score, clips, spectra, count, phase))).ToArray();
            int toleranceSamples = (int)Math.Min(1.5f * AudioRate, Math.Max(.3f * AudioRate, target * .05f));
            void Search(bool allowReserve, bool allowTextureNeighbors, bool allowPointReuse)
            {
                foreach (var slots in candidates)
                {
                    token.ThrowIfCancellationRequested();
                    if (slots.Any(slot => slot.Length == 0)) continue;
                    FindDurationPlan(slots, clips.Length, score, target, longest, toleranceSamples, allowReserve,
                        allowTextureNeighbors, allowPointReuse, ref bestCost, ref best, token);
                }
            }
            // Whole takes of discrete events can be instantly recognizable. First find a plan
            // that uses each point recording once at most and never places identical takes in succession.
            // Some sites have only a few short one-shots: reuse becomes necessary at longer exposures.
            bool MeetsBudget() => best.Length > 0 && Math.Abs(best.Sum(e => e.Clip.Samples.Length) - target) <= toleranceSamples;
            Search(false, false, false);
            // A grid of short slots can meet the budget by excluding every long in-band
            // take. Compare mixed-length plans with a reserve even when that grid fits.
            if (!MeetsBudget() || best.Any(e => e.SourceBand != e.TargetBand)) Search(true, false, false);
            if (!MeetsBudget()) Search(true, true, false);
            if (!MeetsBudget())
            {
                Search(false, true, true);
                Search(true, true, true);
            }
            return best;
        }

        private EventOption[][] MakeEventSlots(int samples, AffectRouteScore score, Clip[] clips, Vector2?[] spectra, int count, float phase)
        {
            var random = new System.Random(unchecked(score.seed ^ (count * 314159) ^ 0x2E0135AB));
            var slots = new EventOption[count][];
            var familyNames = clips.Select(c => AcousticFamily(c.Definition.id, c.Definition.SourceGroup)).Distinct().ToArray();
            int Boundary(int index) => index == count ? samples : (int)((long)samples * index / count +
                samples / (double)count * phase * Math.Sin(Math.PI * index / count));
            for (int i = 0; i < count; i++)
            {
                int left = Boundary(i), right = Boundary(i + 1);
                // Keep the full direct sound inside its slot. A natural reflection may decay
                // across the boundary, just as it does in the mix and in event motion envelopes.
                float position = count == 1 ? .5f : i == 0 ? .19f : i == count - 1 ? .81f : .5f;
                position += ((float)random.NextDouble() - .5f) * .34f;
                int preferred = left + (int)((right - left) * position);
                if (score.useVia && count > 2 && i == count / 2) preferred = samples / 2;
                var fitting = clips.Where(clip => clip.Samples.Length <= right - left).ToArray();
                if (fitting.Length == 0) { slots[i] = Array.Empty<EventOption>(); continue; }
                // All options in a slot are evaluated at the same physical time, including near band edges.
                int maxLength = fitting.Max(c => c.Samples.Length);
                int center = Mathf.Clamp(preferred, left + maxLength / 2, right - (maxLength - maxLength / 2));
                float seconds = center / (float)AudioRate, valence = score.At(seconds / score.seconds).x;
                int targetBand = ValenceBand(valence);
                var pools = fitting.GroupBy(c => ValenceBand(c.Definition.valence)).ToArray();
                var distances = pools.Select(p => Math.Abs(p.Key - targetBand)).Distinct().OrderBy(d => d).ToArray();
                var spectrum = spectra[Mathf.RoundToInt(seconds)];
                bool hasLocalBand = score.layeredForegroundCoverage.siteValenceBandCounts[targetBand] != 0;
                float closestError = pools.Where(p => Math.Abs(p.Key - targetBand) == distances[0])
                    .SelectMany(p => p).Min(c => Math.Abs(c.Definition.valence - valence));
                var options = new List<EventOption>();
                foreach (var pool in pools)
                {
                    int distance = Math.Abs(pool.Key - targetBand);
                    bool reserve = distance > distances[0];
                    if (reserve && distance != distances[1]) continue;
                    var bank = pool.Where(c => distance == 0 || Math.Abs(c.Definition.valence - valence) <=
                        closestError + (hasLocalBand ? .28f : .13f)).ToArray();
                    var ids = bank.Select(c => c.Definition.id).ToArray();
                    foreach (var clip in bank)
                    {
                        string family = AcousticFamily(clip.Definition.id, clip.Definition.SourceGroup);
                        options.Add(new EventOption { Clip = clip, ClipIndex = Array.IndexOf(clips, clip),
                            Center = center, Valence = valence, BedSpectrum = spectrum, Eligible = ids,
                            Family = family, FamilyIndex = Array.IndexOf(familyNames, family),
                            TargetBand = targetBand, SourceBand = pool.Key, Reserve = reserve,
                            FallbackReason = distance == 0 ? "" : !hasLocalBand ? "empty-local-band" :
                                reserve ? "coverage-or-variety" : "slot-duration",
                            Cost = RetrievalCost(clip, valence, spectrum) + 4f * distance +
                                (reserve ? .38f : 0) + .042f * (float)random.NextDouble() });
                    }
                }
                slots[i] = options.ToArray();
            }
            return slots;
        }

        // Dynamic programming over occupied time (50 ms bins). Retain the exact sample
        // count for reporting and optimization. All options are complete local recordings.
        private void FindDurationPlan(EventOption[][] slots, int clipCount, AffectRouteScore score, int target, int longest,
            int toleranceSamples, bool allowReserve, bool allowTextureNeighbors, bool allowPointReuse,
            ref float bestCost, ref EventOption[] best, CancellationToken token)
        {
            int binSize = AudioRate / 20;
            int bins = (target + longest + binSize) / binSize + 1;
            var states = new DurationState[slots.Length + 1, bins];
            var uses = new int[clipCount];
            var lastFamilyEnd = new int[clipCount];
            for (int i = 0; i < slots.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                for (int bin = 0; bin < bins; bin++)
                {
                    var prefix = states[i, bin];
                    if (prefix.Last == null && (i != 0 || bin != 0)) continue;
                    Array.Clear(uses, 0, uses.Length);
                    Array.Clear(lastFamilyEnd, 0, lastFamilyEnd.Length);
                    var history = prefix;
                    for (int n = i; n > 0; n--)
                    {
                        var prior = history.Last;
                        uses[prior.ClipIndex]++;
                        if (lastFamilyEnd[prior.FamilyIndex] == 0)
                            lastFamilyEnd[prior.FamilyIndex] = prior.Center + prior.Clip.Samples.Length / 2;
                        history = states[n - 1, history.PreviousBin];
                    }
                    foreach (var option in slots[i])
                    {
                        if (option.Reserve && !allowReserve) continue;
                        if (!allowPointReuse && !option.Clip.IsTexture && uses[option.ClipIndex] > 0) continue;
                        if (prefix.Last?.Clip == option.Clip &&
                            !(option.Clip.IsTexture ? allowTextureNeighbors : allowPointReuse)) continue;
                        int length = option.Clip.Samples.Length;
                        int samples = prefix.Samples + length;
                        int next = (samples + binSize / 2) / binSize;
                        if (next >= bins) continue;
                        float cost = option.Cost;
                        if (prefix.Last != null)
                        {
                            // A point recording describes a recognizable incident, even after the local cooldown.
                            // Retain route-wide memory and penalize exact repeats more than recurring ambience.
                            cost += Math.Min(uses[option.ClipIndex], 5) * (option.Clip.IsTexture ? .15f : .70f);
                            if (prefix.Last.Clip == option.Clip) cost += option.Clip.IsTexture ? .75f : 1.6f;
                            if (lastFamilyEnd[option.FamilyIndex] > 0)
                            {
                                float interval = option.Clip.IsTexture ? TextureRepeatSeconds : PointRepeatSeconds;
                                float gap = (option.Center - length / 2 - lastFamilyEnd[option.FamilyIndex]) / (float)AudioRate;
                                cost += .28f * Mathf.Clamp01(1 - gap / interval);
                            }
                            float change = option.Valence - prefix.Last.Valence;
                            float heardChange = option.Clip.Definition.valence - prefix.Last.Clip.Definition.valence;
                            if (Math.Abs(change) > .025f)
                            {
                                // A reserve event should continue the local trajectory when two
                                // neighboring bands can cover the same amount of time.
                                float reversal = -Mathf.Sign(change) * heardChange;
                                cost += 2.6f * Mathf.Max(0, reversal - .035f);
                                if (option.Reserve && reversal > .12f) cost += .45f;
                            }
                        }
                        float total = prefix.Cost + cost * length / AudioRate + .10f;
                        ref var state = ref states[i + 1, next];
                        if (state.Last != null && state.Cost <= total) continue;
                        state = new DurationState { Last = option, Samples = samples, PreviousBin = bin, Cost = total };
                    }
                }
            }
            for (int bin = 0; bin < bins; bin++)
            {
                var end = states[slots.Length, bin];
                if (end.Last == null) continue;
                float difference = Math.Abs(end.Samples - target) / (float)AudioRate;
                // Preserve coverage without rewarding reuse just to save a few tenths of a second.
                float tolerance = Math.Min(.75f, .025f * target / AudioRate);
                float objective = end.Cost / (end.Samples / (float)AudioRate) + 1.8f * Math.Max(0, difference - tolerance);
                if (Math.Abs(end.Samples - target) > toleranceSamples) objective += 100;
                // Prefer multiple anchors whenever the budget supports them, especially for a turning route.
                objective += .28f * Math.Max(0, Math.Min(score.useVia ? 3 : 2, score.seconds / 5) - slots.Length);
                if (objective >= bestCost) continue;
                bestCost = objective;
                best = new EventOption[slots.Length];
                int previous = bin;
                for (int i = slots.Length; i > 0; i--)
                {
                    var state = states[i, previous];
                    best[i - 1] = state.Last;
                    previous = state.PreviousBin;
                }
            }
        }

        private float[] MeasureEvent(float[] mix, float[] previous, int first, int count)
        {
            int width = BinSamples;
            var rms = new float[(count + width - 1) / width];
            for (int bin = 0; bin < rms.Length; bin++)
            {
                int begin = bin * width, end = Math.Min(begin + width, count);
                double energy = 0;
                for (int i = begin; i < end; i++)
                {
                    double source = mix[first + i] - previous[i];
                    energy += source * source;
                }
                rms[bin] = (float)Math.Sqrt(energy / (end - begin));
            }
            return rms;
        }

        private static string AcousticFamily(string id, string fallback) => id switch
        {
            "nessti-train" or "aad-038" or "aad-317" => "passing-train",
            "nessti-frog" or "naturalistic-oa23" or "naturalistic-oa25" or "aad-202" => "pond-frogs",
            "nessti-bicycle" or "aad-529" => "bicycle",
            "naturalistic-tr25" or "naturalistic-tr26" or "aad-413" => "motorcycle",
            "naturalistic-nw1" or "naturalistic-nw2" => "stream",
            "nessti-ocean" or "aad-147" or "aad-687" or "aad-737" => "shore-water",
            "nessti-door" or "nessti-doorknob" => "door",
            "nessti-cricket" => "cricket",
            "nessti-owl" => "owl",
            "nessti-coin" => "coin-drop",
            "aad-577" => "passing-car",
            _ => fallback
        };

        private static float RetrievalCost(Clip clip, float valence, Vector2? bedSpectrum) =>
            Math.Abs(clip.Definition.valence - valence) + ScenePenalty * (1 - clip.SceneFit) +
            BackgroundPenalty * (1 - BackgroundFit(clip, bedSpectrum)) + (clip.Definition.sharp ? .016f : 0);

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
            LayeredForegroundEvent details, float reflectionGain)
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
            float gain = target /
                Math.Max(1e-5f, Math.Max(dryRms, Math.Max(shortRms / (sharp ? 1.75f : 2f), peak / 5.5f)));
            float boostDb = AudibilityBoost(bed, start, shaped, gain, texture, sharp);
            // Calibrate the untrimmed sound first so the masking estimate cannot undo the author's fader.
            gain *= (float)Math.Pow(10, (boostDb + details.placementTrimDb) / 20);
            details.audibilityBoostDb = boostDb;
            details.directRmsBeforeMaster = gain * dryRms;
            details.max100MsRmsBeforeMaster = gain * shortRms;
            details.attackSeconds = attack / (float)AudioRate;
            details.releaseSeconds = release / (float)AudioRate;
            for (int i = Math.Max(0, -start); i < Math.Min(shaped.Length, destination.Length - start); i++)
                destination[start + i] += shaped[i] * gain;

            if (texture) return;

            // Enclosed halls retain stronger early reflections than open water and woodland.
            int firstDelay = AudioRate * 23 / 1000, secondDelay = AudioRate * 61 / 1000, thirdDelay = AudioRate * LastReflectionMs / 1000;
            details.reflectionTailSeconds = Math.Max(0, Math.Min(thirdDelay, destination.Length - start - shaped.Length)) /
                (float)AudioRate;
            low = 0;
            for (int i = 0; i < shaped.Length; i++)
            {
                low += lowStep * (shaped[i] - low);
                int near = start + i + firstDelay, middle = start + i + secondDelay, far = start + i + thirdDelay;
                if (near >= 0 && near < destination.Length) destination[near] += low * gain * reflectionGain * .048f;
                if (middle >= 0 && middle < destination.Length) destination[middle] += low * gain * reflectionGain * .031f;
                if (far >= 0 && far < destination.Length) destination[far] += low * gain * reflectionGain * .017f;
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
