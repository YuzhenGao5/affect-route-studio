using System;
using UnityEngine;

/// <summary>NESSTI group-average felt valence/arousal scorer for a short mono sound.</summary>
public sealed class ToolkitAudioModel
{
    const int AnalysisRate = 8000;
    const int FrameLength = 200;
    static readonly int[] Lags = { 1, 2, 4, 8, 16, 32 };
    static readonly string[] Features =
    {
        "zeroCrossingRate", "logCrest", "frameRmsVariation", "frameFlux",
        "lagDifference1", "lagDifference2", "lagDifference4", "lagDifference8",
        "lagDifference16", "lagDifference32"
    };

    [Serializable]
    sealed class Weights
    {
        public int schemaVersion;
        public string[] featureNames;
        public float[] center, scale, bias, valenceWeights, arousalWeights;
    }

    readonly Weights weights;

    ToolkitAudioModel(Weights model)
    {
        weights = model;
    }

    public static ToolkitAudioModel Load()
    {
        var asset = Resources.Load<TextAsset>("AffectToolkit/audio_model");
        if (asset == null)
            throw new InvalidOperationException("Missing trained audio model in Resources/AffectToolkit.");
        var data = JsonUtility.FromJson<Weights>(asset.text);
        if (data == null || data.schemaVersion != 1 || data.bias?.Length != 2 ||
            data.featureNames?.Length != Features.Length || data.center?.Length != Features.Length ||
            data.scale?.Length != Features.Length || data.valenceWeights?.Length != Features.Length ||
            data.arousalWeights?.Length != Features.Length)
            throw new InvalidOperationException("Incompatible NESSTI audio model.");
        for (int i = 0; i < Features.Length; i++)
            if (data.featureNames[i] != Features[i] || !(data.scale[i] > 0))
                throw new InvalidOperationException("Invalid NESSTI audio feature settings.");
        return new ToolkitAudioModel(data);
    }

    /// <summary>Analyze up to one centered second; X is valence and Y is arousal, both in [-1,1].</summary>
    public Vector2 Predict(float[] mono, int sampleRate)
    {
        if (mono == null)
            throw new ArgumentNullException(nameof(mono));
        int count = Math.Min(sampleRate, mono.Length);
        if (sampleRate < AnalysisRate || (long)count * AnalysisRate / sampleRate < FrameLength)
            throw new ArgumentException("Provide at least 25 ms of mono PCM at 8 kHz or above.");
        int length = (int)((long)count * AnalysisRate / sampleRate);
        int start = (mono.Length - count) / 2;
        double[] signal = new double[length];
        double mean = 0;
        for (int i = 0; i < length; i++)
        {
            int left = start + (int)((long)i * sampleRate / AnalysisRate);
            int right = start + (int)((long)(i + 1) * sampleRate / AnalysisRate);
            double sum = 0;
            for (int k = left; k < right; k++) sum += mono[k];
            signal[i] = sum / (right - left);
            mean += signal[i];
        }
        mean /= length;

        int crossings = 0, frames = length / FrameLength;
        double power = 0, peak = 0, framePower = 0, rmsSum = 0, rmsSquaredSum = 0;
        double frameFlux = 0, lastRms = 0;
        for (int i = 0; i < length; i++)
        {
            double value = signal[i] -= mean;
            double square = value * value;
            peak = Math.Max(peak, Math.Abs(value));
            power += square;
            if (i > 0 && (value > 0) != (signal[i - 1] > 0)) crossings++;
            framePower += square;
            if ((i + 1) % FrameLength != 0) continue;
            double rms = Math.Sqrt(framePower / FrameLength);
            if (i >= FrameLength) frameFlux += Math.Abs(rms - lastRms);
            rmsSum += rms;
            rmsSquaredSum += rms * rms;
            framePower = 0;
            lastRms = rms;
        }
        double energy = Math.Max(power / length, 1e-12);
        double meanRms = rmsSum / frames;
        double denominator = Math.Max(meanRms, 1e-6);
        double[] features = new double[Features.Length];
        features[0] = (double)crossings / (length - 1);
        features[1] = Math.Log(1 + peak / Math.Sqrt(energy));
        features[2] = Math.Sqrt(Math.Max(0, rmsSquaredSum / frames - meanRms * meanRms)) / denominator;
        features[3] = frames > 1 ? frameFlux / (frames - 1) / denominator : 0;
        for (int k = 0; k < Lags.Length; k++)
        {
            int lag = Lags[k];
            double differencePower = 0;
            for (int i = lag; i < length; i++)
            {
                double delta = signal[i] - signal[i - lag];
                differencePower += delta * delta;
            }
            features[4 + k] = differencePower / (length - lag) / energy;
        }

        double valence = weights.bias[0], arousal = weights.bias[1];
        for (int i = 0; i < Features.Length; i++)
        {
            double standard = Math.Max(-3, Math.Min(3, (features[i] - weights.center[i]) / weights.scale[i]));
            valence += standard * weights.valenceWeights[i];
            arousal += standard * weights.arousalWeights[i];
        }
        return new Vector2(Mathf.Clamp((float)valence, -1, 1), Mathf.Clamp((float)arousal, -1, 1));
    }
}
