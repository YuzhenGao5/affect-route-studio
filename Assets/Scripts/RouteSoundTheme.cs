using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using UnityEngine;

namespace SmaAudioSpace
{
    public sealed class RouteSoundTheme
    {
        [Serializable]
        public sealed class Definition
        {
            public string id, displayName, environment, weights, modelVersion;
            public string[] categories;
        }

        [Serializable]
        private sealed class Catalog
        {
            public int schemaVersion;
            public Definition[] themes;
        }

        private readonly ToolkitTextureDiffusion sampler;
        public string Id { get; }
        public string DisplayName { get; }
        public string Environment { get; }
        public string ModelVersion { get; }
        public string[] Categories { get; }
        public string Variant { get; }
        public bool UsesService => Variant != "texture" && !IsLayered;
        public bool IsGrounded => Variant == "grounded";
        public bool IsSolo => Variant == "solo";
        public bool IsLayered => Variant == LayeredRouteAudio.Variant;
        public bool UsesContinuousSource => IsGrounded || IsSolo;

        private RouteSoundTheme(Definition definition, string variant, byte[] weights = null)
        {
            Id = definition.id;
            DisplayName = definition.displayName;
            Environment = definition.environment;
            Variant = variant;
            ModelVersion = IsLayered ? LayeredRouteAudio.Version : UsesService ? "ezaudio-" + variant + "-v1" : definition.modelVersion;
            Categories = UsesService || IsLayered ? new[] { Id } : (string[])definition.categories.Clone();
            if (!UsesService && !IsLayered) sampler = new ToolkitTextureDiffusion(weights, Categories);
        }

        /// <summary>Read the installed sound packs on Unity's main thread.</summary>
        public static Definition[] List(string variant = "texture")
        {
            var asset = Resources.Load<TextAsset>("AffectToolkit/themes");
            if (asset == null) throw new FileNotFoundException("Missing sound theme catalog.");
            var catalog = JsonUtility.FromJson<Catalog>(asset.text);
            if (catalog == null || catalog.schemaVersion != 1 || catalog.themes == null || catalog.themes.Length == 0)
                throw new InvalidDataException("Invalid sound theme catalog.");
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var theme in catalog.themes)
            {
                if (theme == null || string.IsNullOrWhiteSpace(theme.id) || !ids.Add(theme.id) ||
                    string.IsNullOrWhiteSpace(theme.weights) || string.IsNullOrWhiteSpace(theme.modelVersion) ||
                    string.IsNullOrWhiteSpace(theme.environment) || string.IsNullOrWhiteSpace(theme.displayName) ||
                    theme.categories == null || theme.categories.Length == 0 ||
                    Array.Exists(theme.categories, string.IsNullOrWhiteSpace) ||
                    new HashSet<string>(theme.categories, StringComparer.Ordinal).Count != theme.categories.Length)
                    throw new InvalidDataException("Invalid sound theme entry.");
            }
            switch (variant)
            {
                case "texture": return catalog.themes;
                case "pretrained":
                case "eigenscape":
                case "grounded":
                case "solo":
                case LayeredRouteAudio.Variant:
                    return new[]
                    {
                        Array.Find(catalog.themes, t => t.id == "coast"),
                        Array.Find(catalog.themes, t => t.id == "forest"),
                        new Definition { id = "street", displayName = "街道 · 天空预览", environment = "sky" },
                        new Definition { id = "station", displayName = "车站 · 天空预览", environment = "sky" }
                    };
                default: throw new ArgumentException("Unknown sound generator: " + variant);
            }
        }

        public static RouteSoundTheme Load(string id, string variant = "texture")
        {
            var definition = Array.Find(List(variant), theme => theme.id == id);
            if (definition == null) throw new ArgumentException("Unknown sound theme: " + id, nameof(id));
            if (variant != "texture") return new RouteSoundTheme(definition, variant);
            var asset = Resources.Load<TextAsset>(definition.weights);
            if (asset == null) throw new FileNotFoundException("Missing diffusion pack: " + definition.weights);
            return new RouteSoundTheme(definition, variant, asset.bytes);
        }

        internal float[] Generate(string category, int seed, RatedSoundReference reference, AffectRouteScore score,
            float offset, RouteVAKey[] windowVA, CancellationToken token, out EzAudioClient.Origin origin)
        {
            if (UsesService) return EzAudioClient.Render(Variant, Id, reference, seed, score, offset, windowVA, token, out origin);
            origin = default;
            return TextureSampler.Generate(category, seed, reference.envelope);
        }

        // The installed texture packs also support direct sampling outside the route editor.
        public float[] Generate(string category, int seed) => TextureSampler.Generate(category, seed);
        public float[] Generate(string category, int seed, float[] referenceEnvelope) =>
            TextureSampler.Generate(category, seed, referenceEnvelope ?? throw new ArgumentNullException(nameof(referenceEnvelope)));
        private ToolkitTextureDiffusion TextureSampler => sampler ??
            throw new InvalidOperationException("EzAudio requires a rated reference and a running local server.");
    }
}
