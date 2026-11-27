using System;
using UnityEngine;

namespace SmaAudioSpace
{
    /// <summary>Predicts a 0..1 sound/vibration match score from two mono PCM clips.</summary>
    public sealed class ToolkitMatchModel
    {
        private const int BinCount = 32;
        private const double Epsilon = 1e-8;

        [Serializable]
        private sealed class Tree
        {
            public int[] feature;
            public double[] threshold;
            public int[] left;
            public int[] right;
            public double[] value;
        }

        [Serializable]
        private sealed class Weights
        {
            public int schemaVersion;
            public double bias;
            public double rate;
            public Tree[] trees;
        }

        /// <summary>A compact feature snapshot. Reuse across candidates sharing a waveform.</summary>
        public sealed class ClipFeatures
        {
            internal readonly double[] Values = new double[6];
            internal readonly double[] Envelope = new double[BinCount];
            internal readonly double[] Onsets = new double[BinCount - 1];
        }

        private readonly Weights weights;

        private ToolkitMatchModel(Weights weights) { this.weights = weights; }

        public static ToolkitMatchModel Load()
        {
            var asset = Resources.Load<TextAsset>("AffectToolkit/match_model");
            if (asset == null)
                throw new InvalidOperationException("Missing AffectToolkit/match_model.json");
            var model = JsonUtility.FromJson<Weights>(asset.text);
            if (model == null || model.schemaVersion != 1 || model.trees == null || model.trees.Length == 0)
                throw new InvalidOperationException("Unsupported Sound2Hap match model.");
            return new ToolkitMatchModel(model);
        }

        public float Predict(float[] audio, int audioRate, float[] vibration, int vibrationRate)
        {
            return Predict(Describe(audio, audioRate), Describe(vibration, vibrationRate));
        }

        public static ClipFeatures Describe(float[] mono, int sampleRate)
        {
            if (mono == null || mono.Length < BinCount || sampleRate <= 0)
                throw new ArgumentException("Matching needs at least 32 mono samples and a positive sample rate.");
            var features = new ClipFeatures();
            double energy = 0, roughness = 0, envelopeMean = 0;
            int crossings = 0;
            double previous = mono[0];
            for (int b = 0; b < BinCount; b++)
            {
                int start = (int)((long)b * mono.Length / BinCount);
                int end = (int)((long)(b + 1) * mono.Length / BinCount);
                double binEnergy = 0;
                for (int i = start; i < end; i++)
                {
                    double s = mono[i];
                    binEnergy += s * s;
                    double delta = s - previous;
                    roughness += delta * delta;
                    if ((s >= 0) != (previous >= 0)) crossings++;
                    previous = s;
                }
                energy += binEnergy;
                features.Envelope[b] = Math.Sqrt(binEnergy / (end - start));
                envelopeMean += features.Envelope[b];
            }
            envelopeMean /= BinCount;
            double denominator = Math.Max(Epsilon, envelopeMean);
            double rms = Math.Sqrt(energy / mono.Length);
            var value = features.Values;
            value[0] = Math.Log(1 + 100 * rms);
            value[1] = Math.Log(1 + sampleRate * Math.Sqrt(roughness / (mono.Length - 1)) /
                                Math.Max(Epsilon, rms));
            value[2] = Math.Log(1 + (double)sampleRate * crossings / (mono.Length - 1));
            double envelopeVariance = 0, motion = 0;
            int quiet = 0;
            for (int b = 0; b < BinCount; b++)
            {
                features.Envelope[b] /= denominator;
                double e = features.Envelope[b];
                double centered = e - envelopeMean / denominator;
                envelopeVariance += centered * centered;
                if (e < .25) quiet++;
                if (b > 0)
                {
                    double change = e - features.Envelope[b - 1];
                    features.Onsets[b - 1] = Math.Max(0, change);
                    motion += Math.Abs(change);
                }
            }
            value[3] = Math.Sqrt(envelopeVariance / BinCount);
            value[4] = motion / (BinCount - 1);
            value[5] = (double)quiet / BinCount;
            return features;
        }

        public float Predict(ClipFeatures audio, ClipFeatures vibration)
        {
            double[] features = new double[15];
            Array.Copy(audio.Values, 0, features, 0, 6);
            Array.Copy(vibration.Values, 0, features, 6, 6);
            features[12] = Correlation(audio.Envelope, vibration.Envelope);
            for (int i = 0; i < BinCount; i++)
                features[13] += Math.Abs(audio.Envelope[i] - vibration.Envelope[i]);
            features[13] /= BinCount;
            features[14] = Correlation(audio.Onsets, vibration.Onsets);
            double score = weights.bias;
            foreach (var tree in weights.trees)
            {
                int node = 0;
                while (tree.left[node] >= 0)
                    node = (float)features[tree.feature[node]] <= tree.threshold[node] ?
                        tree.left[node] : tree.right[node];
                score += weights.rate * tree.value[node];
            }
            return Mathf.Clamp01((float)score);
        }

        private static double Correlation(double[] a, double[] b)
        {
            double meanA = 0, meanB = 0;
            for (int i = 0; i < a.Length; i++) { meanA += a[i]; meanB += b[i]; }
            meanA /= a.Length;
            meanB /= b.Length;
            double product = 0, sumA = 0, sumB = 0;
            for (int i = 0; i < a.Length; i++)
            {
                double x = a[i] - meanA, y = b[i] - meanB;
                product += x * y;
                sumA += x * x;
                sumB += y * y;
            }
            return product / Math.Max(Epsilon, Math.Sqrt(sumA * sumB));
        }
    }
}
