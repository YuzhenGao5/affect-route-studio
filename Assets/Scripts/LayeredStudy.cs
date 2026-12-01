using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using UnityEngine;

namespace SmaAudioSpace
{
    // One study folder is a score, its two exported WAVs and the measured motion driving each source.
    internal sealed class LayeredStudy
    {
        private const string Format = "affect-route-layered-study/1";
        private const string MotionFile = "motion.json";
        private const string ManifestFile = "study.json";
        internal AffectRouteTracks Tracks;
        internal Motion Condition;
        internal bool Verified => Condition != null;

        [Serializable] private sealed class Manifest
        {
            public string format, routeSha256, soundscapeSha256, hapticSha256, motionSha256;
        }

        [Serializable] internal sealed class Motion
        {
            public int envelopeRate;
            public bool enabledAtExport;
            public SourceEnvelope[] events;
            public RestingSource[] sourcesAtExport;
        }

        [Serializable] internal sealed class SourceEnvelope
        {
            public string clipId;
            public float startSeconds;
            public float[] rms;
        }

        [Serializable] internal sealed class RestingSource
        {
            public string id;
            public float travel, oscillator, facing;
        }

        internal static string FindLatest(string root)
        {
            if (!Directory.Exists(root)) return null;
            return new DirectoryInfo(root).EnumerateDirectories()
                .Where(d => !d.Name.EndsWith(".writing", StringComparison.OrdinalIgnoreCase) &&
                    File.Exists(Path.Combine(d.FullName, ManifestFile)))
                .OrderByDescending(d => d.LastWriteTimeUtc).ThenByDescending(d => d.Name, StringComparer.Ordinal)
                .Select(d => d.FullName).FirstOrDefault();
        }

        internal static void WriteRecord(string folder, AffectRouteScore score, bool motionEnabled, RestingSource[] positions)
        {
            var condition = new Motion
            {
                envelopeRate = LayeredRouteAudio.ControlRate,
                enabledAtExport = motionEnabled,
                sourcesAtExport = positions ?? Array.Empty<RestingSource>(),
                events = score.layeredForeground.Select(e => new SourceEnvelope
                    { clipId = e.clipId, startSeconds = e.startSeconds, rms = e.visualRms }).ToArray()
            };
            File.WriteAllText(Path.Combine(folder, MotionFile), JsonUtility.ToJson(condition, true));
            string HashFile(string file)
            {
                using var stream = File.OpenRead(Path.Combine(folder, file));
                return Hash(stream);
            }
            var record = new Manifest { format = Format, routeSha256 = HashFile("route.json"),
                soundscapeSha256 = HashFile("soundscape.wav"), hapticSha256 = HashFile("haptic.wav"),
                motionSha256 = HashFile(MotionFile) };
            File.WriteAllText(Path.Combine(folder, ManifestFile), JsonUtility.ToJson(record, true));
        }

        private static string Hash(Stream stream)
        {
            using var hash = SHA256.Create();
            return BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
        }

        private static byte[] ReadFile(string folder, string file, int limit, string expectedHash = null)
        {
            using var stream = File.Open(Path.Combine(folder, file), FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length < 1 || stream.Length > limit) throw new InvalidDataException(file + " 文件大小无效");
            if (expectedHash != null)
            {
                if (!String.Equals(Hash(stream), expectedHash, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(file + " 与导出时的 SHA-256 不符");
                stream.Position = 0;
            }
            using var reader = new BinaryReader(stream);
            return reader.ReadBytes(checked((int)stream.Length));
        }

        private static T Parse<T>(byte[] bytes) where T : class
        {
            using var memory = new MemoryStream(bytes);
            using var text = new StreamReader(memory);
            return JsonUtility.FromJson<T>(text.ReadToEnd()) ?? throw new InvalidDataException("JSON 记录无效");
        }

        private static bool Finite(float x) => !float.IsNaN(x) && !float.IsInfinity(x);
        private static bool Va(Vector2 p) => Mathf.Abs(p.x) <= 1 && Mathf.Abs(p.y) <= 1;

        internal static LayeredStudy Load(string directory)
        {
            string folder = Path.GetFullPath(directory);
            if (!Directory.Exists(folder)) throw new DirectoryNotFoundException("找不到导出目录：" + folder);
            if (folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).EndsWith(".writing",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("导出仍在写入");
            Manifest manifest = null;
            if (File.Exists(Path.Combine(folder, ManifestFile)))
            {
                manifest = Parse<Manifest>(ReadFile(folder, ManifestFile, 16384));
                string[] hashes = { manifest.routeSha256, manifest.soundscapeSha256, manifest.hapticSha256, manifest.motionSha256 };
                if (manifest.format != Format || hashes.Any(h => h == null || h.Length != 64 || !h.All(Uri.IsHexDigit)))
                    throw new InvalidDataException("不支持的研究存档格式或校验码缺失");
            }
            else if (File.Exists(Path.Combine(folder, MotionFile))) throw new InvalidDataException("缺少 study.json 校验清单");

            var score = Parse<AffectRouteScore>(ReadFile(folder, "route.json", 14 * 1024 * 1024, manifest?.routeSha256));
            ValidateScore(score);
            // The tracks constructor prepares a fresh window list for generators. Keep the recorded windows.
            var windows = score.windows;
            var ticks = Array.ConvertAll(windows, w => Mathf.RoundToInt(w.startSeconds * 8));
            var tracks = new AffectRouteTracks(score, ticks);
            score.windows = windows;
            ReadPcm(folder, "soundscape.wav", score.audioRate, tracks.Audio, manifest?.soundscapeSha256);
            ReadPcm(folder, "haptic.wav", score.vibrationRate, tracks.Vibration, manifest?.hapticSha256);
            tracks.Publish(windows.Length - 1, score.seconds * 8);

            Motion condition = null;
            if (manifest != null)
            {
                condition = Parse<Motion>(ReadFile(folder, MotionFile, 4 * 1024 * 1024, manifest.motionSha256));
                AttachEnvelopes(score, condition);
            }
            return new LayeredStudy { Tracks = tracks, Condition = condition };
        }

        private static void ValidateScore(AffectRouteScore s)
        {
            if (s.schemaVersion != 9 || s.modelVariant != LayeredRouteAudio.Variant ||
                (s.themeId != "coast" && s.themeId != "forest" && s.themeId != "street" && s.themeId != "station") ||
                s.seconds < 5 || s.seconds > 180 || (s.audioRate != 16000 && s.audioRate != 24000) ||
                s.vibrationRate != AffectRouteRenderer.VibrationRate || !Va(s.start) || !Va(s.end) || !Va(s.via) ||
                !(s.layeredForegroundLevelDb >= AffectRouteScore.MinForegroundLevelDb && s.layeredForegroundLevelDb <= AffectRouteScore.MaxForegroundLevelDb) ||
                !Enum.IsDefined(typeof(LayeredForegroundDensity), s.layeredForegroundDensity))
                throw new InvalidDataException("路线格式、主题、时长或双轨采样率不受支持");
            if (s.windows == null || s.windows.Length == 0 || s.windows.Length > s.seconds * 8 ||
                s.layeredForeground == null || s.layeredForeground.Length > 256)
                throw new InvalidDataException("路线的窗口或声源事件记录无效");
            float last = -1;
            foreach (var w in s.windows)
            {
                if (w == null || !Finite(w.startSeconds) || w.startSeconds < 0 || w.startSeconds <= last ||
                    w.startSeconds >= s.seconds || !Va(w.target) || !Va(w.referenceVA) ||
                    !Finite(w.audioVA.x) || !Finite(w.audioVA.y) || !Finite(w.tactileVA.x) || !Finite(w.tactileVA.y))
                    throw new InvalidDataException("路线分析窗口无效");
                last = w.startSeconds;
            }
            foreach (var e in s.layeredForeground)
            {
                if (e == null || string.IsNullOrWhiteSpace(e.clipId) || !Finite(e.startSeconds) ||
                    !Finite(e.centerSeconds) || e.centerSeconds < 0 || e.centerSeconds > s.seconds ||
                    !Finite(e.durationSeconds) || e.durationSeconds <= 0 || !Finite(e.reflectionTailSeconds) ||
                    e.reflectionTailSeconds < 0 || ForegroundCuePlayer.EndOf(e,s.seconds) <= ForegroundCuePlayer.StartOf(e) ||
                    !Finite(e.directRmsBeforeMaster) || !Finite(e.targetValence) || !Finite(e.clipValence))
                    throw new InvalidDataException("声源事件时间或评分无效");
            }
        }

        private static void AttachEnvelopes(AffectRouteScore score, Motion condition)
        {
            if (condition.envelopeRate != LayeredRouteAudio.ControlRate || condition.events == null ||
                condition.events.Length != score.layeredForeground.Length)
                throw new InvalidDataException("声源动作包络与事件数量或控制速率不一致");
            var poses = condition.sourcesAtExport;
            var residentIds = ForegroundCuePlayer.ResidentIds(score);
            if (poses == null || (poses.Length != 0 && poses.Length != residentIds.Length) ||
                poses.Any(p => p == null || !residentIds.Contains(p.id) ||
                !Finite(p.travel) || p.travel < 0 || !Finite(p.facing) || !Finite(p.oscillator) || p.oscillator < 0) ||
                poses.Select(p => p.id).Distinct(StringComparer.Ordinal).Count() != poses.Length)
                throw new InvalidDataException("声源起始姿态无效");
            for (int i = 0; i < condition.events.Length; i++)
            {
                var envelope = condition.events[i];
                var e = score.layeredForeground[i];
                float length = ForegroundCuePlayer.EndOf(e,score.seconds) - ForegroundCuePlayer.StartOf(e);
                int bins = Mathf.CeilToInt(length * condition.envelopeRate);
                if (envelope == null || envelope.clipId != e.clipId || envelope.startSeconds != e.startSeconds ||
                    envelope.rms == null || envelope.rms.Length == 0 || Math.Abs(envelope.rms.Length - bins) > 1 ||
                    envelope.rms.Any(v => !Finite(v) || v < 0))
                    throw new InvalidDataException("声源包络无效：" + e.clipId);
                e.visualRms = envelope.rms;
            }
        }

        private static void ReadPcm(string folder, string name, int rate, float[] samples, string expectedHash)
        {
            // WriteWav exports canonical 44-byte RIFF/WAVE headers with little-endian mono PCM16 data.
            int length = checked(44 + 2 * samples.Length);
            var bytes = ReadFile(folder, name, length, expectedHash);
            using var r = new BinaryReader(new MemoryStream(bytes));
            if (bytes.Length != length || r.ReadUInt32() != 0x46464952 || r.ReadInt32() != length - 8 ||
                r.ReadUInt32() != 0x45564157 || r.ReadUInt32() != 0x20746d66 || r.ReadInt32() != 16 ||
                r.ReadUInt16() != 1 || r.ReadUInt16() != 1 || r.ReadInt32() != rate || r.ReadInt32() != rate * 2 ||
                r.ReadUInt16() != 2 || r.ReadUInt16() != 16 || r.ReadUInt32() != 0x61746164 || r.ReadInt32() != length - 44)
                throw new InvalidDataException(name + " 的编码、声道、采样率或时长与原始导出不符");
            bool hasSignal = false;
            for (int i = 0, b = 44; i < samples.Length; i++, b += 2)
            {
                short value = unchecked((short)(bytes[b] | bytes[b+1] << 8));
                if (value == short.MinValue) throw new InvalidDataException(name + " 超出本工具的 PCM 输出范围");
                samples[i] = value / 32767f;
                hasSignal |= value != 0;
            }
            if (!hasSignal) throw new InvalidDataException(name + " 整轨静音");
        }
    }
}
