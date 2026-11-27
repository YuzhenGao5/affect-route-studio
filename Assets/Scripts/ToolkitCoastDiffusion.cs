using System.IO;
using UnityEngine;

namespace SmaAudioSpace
{
    /// <summary>Original coast-only API; route generation uses RouteSoundTheme.</summary>
    public sealed class ToolkitCoastDiffusion
    {
        public const int SampleRate = ToolkitTextureDiffusion.SampleRate;
        public const int SampleCount = ToolkitTextureDiffusion.SampleCount;
        private readonly ToolkitTextureDiffusion sampler;

        public static ToolkitCoastDiffusion Load()
        {
            var asset = Resources.Load<TextAsset>("AffectToolkit/coast_runtime");
            if (asset == null) throw new FileNotFoundException("Missing coastal diffusion weights.");
            return new ToolkitCoastDiffusion(asset.bytes);
        }

        internal ToolkitCoastDiffusion(byte[] weights)
        {
            sampler = new ToolkitTextureDiffusion(weights, new[] { "sea_waves", "wind", "rain" });
        }

        public float[] Generate(string category, int seed) => sampler.Generate(category, seed);
    }
}
