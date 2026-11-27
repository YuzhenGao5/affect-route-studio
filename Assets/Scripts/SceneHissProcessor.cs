using System;

namespace SmaAudioSpace
{
    // Attenuates a persistent, broadband upper-frequency bed in a selected scene texture.
    // No clean stems are available; prominent tones and louder events veto attenuation.
    internal static class SceneHissProcessor
    {
        internal const string Version = "adaptive-hiss-v1";
        private const int Size = 512, Hop = Size / 2, Bins = Hop + 1, Bands = 8;
        private static readonly int[] Reversed = new int[Size];
        private static readonly double[] Window = new double[Size];
        private static readonly double[] Cos = new double[Hop], Sin = new double[Hop];

        static SceneHissProcessor()
        {
            for (int i = 0; i < Size; i++)
            {
                Reversed[i] = (Reversed[i >> 1] >> 1) | ((i & 1) * Hop);
                // Sine analysis/synthesis windows at half-hop give unity overlap-add.
                Window[i] = Math.Sin(Math.PI * (i + .5) / Size);
            }
            for (int i = 0; i < Hop; i++)
            {
                Cos[i] = Math.Cos(2 * Math.PI * i / Size);
                Sin[i] = Math.Sin(2 * Math.PI * i / Size);
            }
        }

        internal static float[] Process(float[] original, int sampleRate, string category)
        {
            if (original == null) throw new ArgumentNullException(nameof(original));
            if (sampleRate != 16000) throw new ArgumentOutOfRangeException(nameof(sampleRate), "Expected a 16 kHz scene texture.");
            var output = (float[])original.Clone();
            if (original.Length < Size) return output;

            int frames = (original.Length - 1) / Hop + 2;
            var power = new double[frames, Bands];
            var reduction = new double[frames, Bands];
            var spectrum = new double[Bins];
            var real = new double[Size];
            var imag = new double[Size];
            for (int frame = 0; frame < frames; frame++)
            {
                Analyze(original, (frame - 1) * Hop, real, imag);
                for (int b = 1; b < Bands; b++)
                {
                    int first = b * Hop / Bands;
                    int end = (b + 1) * Hop / Bands;
                    double sum = 0, squared = 0;
                    for (int k = first; k < end; k++)
                    {
                        double p = real[k] * real[k] + imag[k] * imag[k];
                        spectrum[k] += p;
                        sum += p;
                        squared += p * p;
                    }
                    power[frame, b] = sum;
                    // Effective occupied fraction is small for a tone and near 0.5 for white noise.
                    double occupied = sum * sum / Math.Max(1e-24, (end - first) * squared);
                    reduction[frame, b] = SmoothRange(occupied, .13, .40);
                }
            }

            // Estimate the lower sustained power of each 1 kHz band across this whole clip.
            // Quiet onsets/offsets of the synthesis window are excluded from the percentile.
            var ordered = new double[Math.Max(1, frames - 2)];
            for (int b = 1; b < Bands; b++)
            {
                for (int f = 0; f < ordered.Length; f++) ordered[f] = power[f + 1, b];
                Array.Sort(ordered);
                double floor = ordered[(int)(.35 * (ordered.Length - 1))];
                for (int f = 0; f < frames; f++)
                    reduction[f, b] *= Math.Min(1, floor / Math.Max(1e-20, power[f, b]));
            }

            // A long-lived spectral line may also occupy the quiet floor. Protect its neighboring
            // bins explicitly so tonal calls can coexist with attenuation of their surrounding bed.
            var tonalVeto = new double[Bins];
            for (int k = 1; k < Hop; k++)
            {
                int lo = Math.Max(0, k - 8), hi = Math.Min(Hop, k + 8);
                double local = 0;
                for (int i = lo; i <= hi; i++) local += spectrum[i];
                double prominence = spectrum[k] * (hi - lo + 1) / Math.Max(local, 1e-20);
                double veto = SmoothRange(prominence, 2, 4.5);
                for (int i = Math.Max(0, k - 2); i <= Math.Min(Hop, k + 2); i++)
                    tonalVeto[i] = Math.Max(tonalVeto[i], veto);
            }

            double limitDb = category == "crickets" || category == "chirping_birds" ? 5.5 : 7.5;
            var strength = new double[Bands];
            for (int frame = 0; frame < frames; frame++)
            {
                int start = (frame - 1) * Hop;
                Analyze(original, start, real, imag);
                for (int b = 1; b < Bands; b++)
                {
                    double sum = 0;
                    for (int d = -2; d <= 2; d++)
                        sum += (3 - Math.Abs(d)) * reduction[Math.Max(0, Math.Min(frames - 1, frame + d)), b];
                    strength[b] = Math.Min(reduction[frame,b], sum / 9);
                }
                for (int k = 0; k <= Hop; k++)
                {
                    double hz = k * (double)sampleRate / Size;
                    double pos = Math.Max(0, Math.Min(Bands - 1, hz / 1000 - .5));
                    int band = (int)pos;
                    double amount = strength[band] + (pos - band) * (strength[Math.Min(Bands-1,band+1)] - strength[band]);
                    double db = limitDb * SmoothRange(hz, 1250, 3700) * amount * (1 - tonalVeto[k]);
                    // Reconstruct the correction only, adding it to the dry PCM at identical timestamps.
                    double gainDelta = Math.Exp(-Math.Log(10) / 20 * db) - 1;
                    real[k] *= gainDelta;
                    imag[k] *= gainDelta;
                    if (k > 0 && k < Hop)
                    {
                        real[Size-k] *= gainDelta;
                        imag[Size-k] *= gainDelta;
                    }
                }
                Transform(real, imag, true);
                int from = Math.Max(0, -start), to = Math.Min(Size, original.Length - start);
                for (int i = from; i < to; i++)
                    output[start+i] += (float)(real[i] * Window[i] / Size);
            }
            return output;
        }

        private static double SmoothRange(double value, double lo, double hi)
        {
            double t = Math.Max(0, Math.Min(1, (value - lo) / (hi - lo)));
            return t * t * (3 - 2 * t);
        }

        private static void Analyze(float[] source, int start, double[] real, double[] imag)
        {
            for (int i = 0; i < Size; i++)
            {
                int at = start + i;
                real[i] = at >= 0 && at < source.Length ? source[at] * Window[i] : 0;
                imag[i] = 0;
            }
            Transform(real, imag, false);
        }

        private static void Transform(double[] real, double[] imag, bool inverse)
        {
            for (int i = 0; i < Size; i++)
            {
                int j = Reversed[i];
                if (j <= i) continue;
                double r = real[i], v = imag[i];
                real[i] = real[j]; imag[i] = imag[j];
                real[j] = r; imag[j] = v;
            }
            for (int span = 2; span <= Size; span *= 2)
            {
                int half = span / 2;
                for (int j = 0; j < half; j++)
                {
                    int phase = j * Size / span;
                    double c = Cos[phase], s = inverse ? Sin[phase] : -Sin[phase];
                    for (int a = j; a < Size; a += span)
                    {
                        int b = a + half;
                        double r = c * real[b] - s * imag[b], v = s * real[b] + c * imag[b];
                        real[b] = real[a] - r; imag[b] = imag[a] - v;
                        real[a] += r; imag[a] += v;
                    }
                }
            }
        }
    }
}
