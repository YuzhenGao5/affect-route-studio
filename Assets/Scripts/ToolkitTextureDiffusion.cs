using System;
using System.IO;
using System.Text;

namespace SmaAudioSpace
{
    /// <summary>Single-pack sampler for class-conditioned environmental textures.</summary>
    internal sealed class ToolkitTextureDiffusion
    {
        public const int SampleRate = 16000;
        public const int SampleCount = 5 * SampleRate;
        private const int Bands = 9, Frames = 25, Cosines = 10, Steps = 40;
        private const int Dimensions = Bands * Cosines, Sections = 3;
        private readonly string[] categories;
        private readonly double[] basis, filters, offset, scale, means, variances, vectors;
        private readonly double[] signalScale = new double[Steps + 1], noiseScale = new double[Steps + 1];

        internal ToolkitTextureDiffusion(byte[] weights, string[] expectedCategories)
        {
            if (weights == null) throw new ArgumentNullException(nameof(weights));
            if (expectedCategories == null || expectedCategories.Length == 0) throw new InvalidDataException("A model needs sound classes.");
            categories = (string[])expectedCategories.Clone();
            using (var reader = new BinaryReader(new MemoryStream(weights, false)))
            {
                if (new string(reader.ReadChars(4)) != "MCD2" || reader.ReadInt32() != SampleRate ||
                    reader.ReadInt32() != Bands || reader.ReadInt32() != Frames || reader.ReadInt32() != Cosines ||
                    reader.ReadInt32() != Steps || reader.ReadInt32() != categories.Length || reader.ReadInt32() != Sections)
                    throw new InvalidDataException("Incompatible environmental diffusion pack header.");
                foreach (var expected in categories)
                {
                    int length = reader.ReadUInt16();
                    string embedded = Encoding.UTF8.GetString(reader.ReadBytes(length));
                    if (expected != embedded)
                        throw new InvalidDataException("Diffusion class order mismatch: expected " + expected + ", read " + embedded);
                }
                basis = ReadVector(reader, Frames * Cosines);
                filters = ReadVector(reader, Bands * Sections * 5);
                offset = ReadVector(reader, Dimensions);
                scale = ReadVector(reader, Dimensions);
                means = ReadVector(reader, categories.Length * Dimensions);
                variances = ReadVector(reader, categories.Length * Dimensions);
                vectors = ReadVector(reader, categories.Length * Dimensions * Dimensions);
                if (reader.BaseStream.Position != reader.BaseStream.Length)
                    throw new InvalidDataException("Unexpected trailing diffusion weights.");
            }
            double startAngle = Math.Acos(.01);
            for (int step = 0; step <= Steps; step++)
            {
                double angle = startAngle * (1.0 - step / (double)Steps);
                signalScale[step] = Math.Cos(angle);
                noiseScale[step] = Math.Sin(angle);
            }
        }

        private static double[] ReadVector(BinaryReader reader, int size)
        {
            var values = new double[size];
            for (int i = 0; i < size; i++) values[i] = reader.ReadDouble();
            return values;
        }

        /// <summary>Generate five seconds of signed mono PCM in a worker thread. Calls share no mutable state.</summary>
        public float[] Generate(string category, int seed, float[] referenceEnvelope = null)
        {
            int index = Array.IndexOf(categories, category);
            if (index < 0) throw new ArgumentException("Unknown sound class: " + category, nameof(category));
            var random = new GaussianNoise(seed);
            var initial = new double[Dimensions];
            for (int i = 0; i < initial.Length; i++) initial[i] = random.Next();
            return Synthesize(SampleEnvelopes(index, initial, referenceEnvelope), ref random);
        }

        // Staying in the learned covariance eigenbasis makes each of the 40 DDIM updates diagonal.
        internal double[] SampleEnvelopes(int category, double[] initial, float[] referenceEnvelope = null)
        {
            var reference = referenceEnvelope == null ? null : ReferenceLogContour(referenceEnvelope);
            var state = new double[Dimensions];
            int start = category * Dimensions, matrix = start * Dimensions;
            for (int row = 0; row < Dimensions; row++)
            {
                double centered = initial[row] - signalScale[0] * means[start + row];
                for (int col = 0; col < Dimensions; col++)
                    state[col] += centered * vectors[matrix + row * Dimensions + col];
            }
            for (int step = 0; step < Steps; step++)
            {
                double s = signalScale[step], n = noiseScale[step];
                // Guide two late clean estimates after the class-specific texture has emerged.
                bool guide = reference != null && (step == 3 * Steps / 4 || step == Steps - 1);
                var cleanEstimate = guide ? new double[Dimensions] : null;
                for (int col = 0; col < Dimensions; col++)
                {
                    double eps = state[col] * n / (s * s * variances[start + col] + n * n);
                    double clean = (state[col] - n * eps) / s;
                    state[col] = signalScale[step + 1] * clean + noiseScale[step + 1] * eps;
                    if (guide) cleanEstimate[col] = clean;
                }
                if (guide)
                    GuideCleanEstimate(category, cleanEstimate, reference, state,
                        signalScale[step + 1] * (step == Steps - 1 ? .80 : .45));
            }
            var envelopes = LogEnvelopes(category, state);
            for (int i = 0; i < envelopes.Length; i++) envelopes[i] = Math.Exp(envelopes[i]);
            return envelopes;
        }

        private double[] LogEnvelopes(int category, double[] state)
        {
            int start = category * Dimensions, matrix = start * Dimensions;
            var coefficients = new double[Dimensions];
            for (int row = 0; row < Dimensions; row++)
            {
                double value = means[start + row];
                for (int col = 0; col < Dimensions; col++)
                    value += vectors[matrix + row * Dimensions + col] * state[col];
                coefficients[row] = value * scale[row] + offset[row];
            }
            var envelopes = new double[Bands * Frames];
            for (int band = 0; band < Bands; band++)
            for (int frame = 0; frame < Frames; frame++)
            {
                double logLevel = 0;
                for (int k = 0; k < Cosines; k++)
                    logLevel += coefficients[band * Cosines + k] * basis[frame * Cosines + k];
                envelopes[band * Frames + frame] = Math.Min(-.65, Math.Max(-10.8, logLevel));
            }
            return envelopes;
        }

        private static double[] ReferenceLogContour(float[] envelope)
        {
            if (envelope.Length != Frames)
                throw new ArgumentException("A reference envelope needs 25 linear RMS values.", nameof(envelope));
            double peak = 0;
            foreach (float value in envelope)
            {
                if (float.IsNaN(value) || float.IsInfinity(value) || value < 0)
                    throw new ArgumentException("Reference RMS values must be finite and nonnegative.", nameof(envelope));
                peak = Math.Max(peak, value);
            }
            if (peak == 0) throw new ArgumentException("The reference is silent.", nameof(envelope));
            var contour = new double[Frames];
            double mean = 0;
            for (int frame = 0; frame < Frames; frame++)
            {
                contour[frame] = Math.Log(Math.Max(.04, envelope[frame] / peak));
                mean += contour[frame] / Frames;
            }
            for (int frame = 0; frame < Frames; frame++) contour[frame] -= mean;
            return contour;
        }

        private void GuideCleanEstimate(int category, double[] cleanEstimate, double[] reference,
            double[] nextState, double strength)
        {
            var logBands = LogEnvelopes(category, cleanEstimate);
            var broadband = new double[Frames];
            double mean = 0;
            for (int frame = 0; frame < Frames; frame++)
            {
                double power = 0;
                for (int band = 0; band < Bands; band++)
                    power += Math.Exp(2 * logBands[band * Frames + frame]);
                broadband[frame] = .5 * Math.Log(power);
                mean += broadband[frame] / Frames;
            }
            // Project a common log-gain curve into the same truncated cosine basis as the training data.
            // Relative band levels keep the sampled scene timbre, and centering leaves loudness independent.
            var delta = new double[Cosines];
            for (int frame = 0; frame < Frames; frame++)
            {
                double correction = Math.Max(-2, Math.Min(2, reference[frame] - (broadband[frame] - mean)));
                for (int k = 0; k < Cosines; k++) delta[k] += correction * basis[frame * Cosines + k];
            }
            int matrix = category * Dimensions * Dimensions;
            for (int row = 0; row < Dimensions; row++)
            {
                double standardized = strength * delta[row % Cosines] / scale[row];
                for (int col = 0; col < Dimensions; col++)
                    nextState[col] += standardized * vectors[matrix + row * Dimensions + col];
            }
        }

        private float[] Synthesize(double[] envelopes, ref GaussianNoise random)
        {
            var mixed = new double[SampleCount];
            var carrier = new double[SampleCount];
            for (int band = 0; band < Bands; band++)
            {
                for (int i = 0; i < carrier.Length; i++) carrier[i] = random.Next();
                for (int section = 0; section < Sections; section++)
                    Filter(carrier, (band * Sections + section) * 5);
                double energy = 0;
                for (int i = 0; i < carrier.Length; i++) energy += carrier[i] * carrier[i];
                AddBand(mixed, carrier, 1.0 / Math.Max(1e-9, Math.Sqrt(energy / SampleCount)), envelopes, band);
            }
            double sum = 0, peak = 1e-9;
            for (int i = 0; i < SampleCount; i++)
            {
                sum += mixed[i] * mixed[i];
                peak = Math.Max(peak, Math.Abs(mixed[i]));
            }
            double gain = Math.Min(.1 / Math.Max(1e-9, Math.Sqrt(sum / SampleCount)), .88 / peak);
            var samples = new float[SampleCount];
            for (int i = 0; i < samples.Length; i++) samples[i] = (float)(mixed[i] * gain);
            const int ramp = SampleRate / 12;
            for (int i = 0; i < ramp; i++)
            {
                double s = Math.Sin(Math.PI * .5 * i / (ramp - 1));
                float weight = (float)(s * s);
                samples[i] *= weight;
                samples[SampleCount - 1 - i] *= weight;
            }
            return samples;
        }

        // SciPy SOS direct-form II transposed, with a0 already normalized to one.
        private void Filter(double[] buffer, int at)
        {
            double b0 = filters[at], b1 = filters[at + 1], b2 = filters[at + 2];
            double a1 = filters[at + 3], a2 = filters[at + 4], z1 = 0, z2 = 0;
            for (int i = 0; i < buffer.Length; i++)
            {
                double x = buffer[i], y = b0 * x + z1;
                z1 = b1 * x - a1 * y + z2;
                z2 = b2 * x - a2 * y;
                buffer[i] = y;
            }
        }

        private static void AddBand(double[] mixed, double[] carrier, double gain, double[] envelopes, int band)
        {
            const int spacing = SampleCount / Frames;
            int pos = 0;
            for (int frame = 0; frame <= Frames; frame++)
            {
                int end = Math.Min(SampleCount, frame * spacing + spacing / 2);
                double left = envelopes[band * Frames + Math.Max(0, frame - 1)] * gain;
                double right = envelopes[band * Frames + Math.Min(Frames - 1, frame)] * gain;
                double step = (right - left) / spacing;
                double level = left;
                for (; pos < end; pos++, level += step) mixed[pos] += level * carrier[pos];
            }
        }

        // Xorshift32 plus the polar form of Box–Muller. The seed contract is independent of .NET's Random implementation.
        private struct GaussianNoise
        {
            private uint state;
            private bool hasSpare;
            private double spare;
            public GaussianNoise(int seed)
            {
                state = unchecked((uint)seed + 0x9e3779b9u);
                if (state == 0) state = 1;
                hasSpare = false;
                spare = 0;
            }
            private double UniformSigned()
            {
                state ^= state << 13;
                state ^= state >> 17;
                state ^= state << 5;
                return (state + .5) * (2.0 / 4294967296.0) - 1.0;
            }
            public double Next()
            {
                if (hasSpare) { hasSpare = false; return spare; }
                double x, y, r;
                do { x = UniformSigned(); y = UniformSigned(); r = x * x + y * y; }
                while (r >= 1 || r <= 0);
                double factor = Math.Sqrt(-2 * Math.Log(r) / r);
                spare = y * factor;
                hasSpare = true;
                return x * factor;
            }
        }
    }
}
