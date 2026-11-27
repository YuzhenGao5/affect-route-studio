using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace SmaAudioSpace
{
    [Serializable]
    internal sealed class RatedSoundReference
    {
        public string id, sourceFile;
        public float startSeconds, durationSeconds, valence, arousal;
        public float[] envelope;
        public Vector2 FeltVA => new Vector2(valence, arousal);
    }

    [Serializable]
    internal sealed class AffectReferenceBank
    {
        public int schemaVersion;
        public string dataset;
        public RatedSoundReference[] references;

        public static AffectReferenceBank Load()
        {
            var asset = Resources.Load<TextAsset>("AffectToolkit/reference_bank");
            if (asset == null) throw new FileNotFoundException("Missing rated sound reference bank.");
            var bank = JsonUtility.FromJson<AffectReferenceBank>(asset.text);
            if (bank == null || bank.schemaVersion != 1 || bank.dataset != "NESSTI" ||
                bank.references == null || bank.references.Length == 0)
                throw new InvalidDataException("Invalid rated sound reference bank.");
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var clip in bank.references)
            {
                if (clip == null || string.IsNullOrWhiteSpace(clip.id) || !ids.Add(clip.id) ||
                    string.IsNullOrWhiteSpace(clip.sourceFile) || !(clip.startSeconds >= 0) ||
                    !(clip.durationSeconds > 0) || !(Math.Abs(clip.valence) <= 1 && Math.Abs(clip.arousal) <= 1) ||
                    clip.envelope == null || clip.envelope.Length != 25 ||
                    Array.Exists(clip.envelope, value => !(value >= 0 && value <= 1)) ||
                    !Array.Exists(clip.envelope, value => value > 0))
                    throw new InvalidDataException("Invalid rated sound reference: " + clip?.id);
            }
            return bank;
        }

        public RatedSoundReference Closest(Vector2 target)
        {
            RatedSoundReference best = references[0];
            float bestDistance = (best.FeltVA - target).sqrMagnitude;
            for (int i = 1; i < references.Length; i++)
            {
                var candidate = references[i];
                float distance = (candidate.FeltVA - target).sqrMagnitude;
                if (distance < bestDistance ||
                    (distance == bestDistance && string.CompareOrdinal(candidate.id, best.id) < 0))
                {
                    best = candidate;
                    bestDistance = distance;
                }
            }
            return best;
        }
    }
}
