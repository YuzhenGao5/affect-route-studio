using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using SmaAudioSpace;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace AffectRoute.Editor
{
    internal static class LayeredReplaySmoke
    {
        private const string Waiting = "AffectRoute.LayeredReplaySmoke";
        private static double deadline;

        public static void Run()
        {
            if (!Application.isBatchMode) throw new InvalidOperationException("Use a separate batch-mode Editor.");
            EditorSceneManager.OpenScene("Assets/Scenes/AffectRouteStudio.unity");
            SessionState.SetBool(Waiting,true);
            Watch();
            EditorApplication.EnterPlaymode();
        }

        [InitializeOnLoadMethod] private static void Watch()
        {
            if (!SessionState.GetBool(Waiting,false)) return;
            deadline = EditorApplication.timeSinceStartup + 90;
            EditorApplication.update -= Check;
            EditorApplication.update += Check;
        }

        private static void Check()
        {
            try
            {
                Require(EditorApplication.timeSinceStartup < deadline,"generation timed out");
                if (!EditorApplication.isPlaying) return;
                var host = UnityEngine.Object.FindAnyObjectByType<AffectRouteStudio>();
                if (!host || host.Busy || !host.CanPlay) return;
                CheckRoundTrip(host);
                Debug.Log("LAYERED_REPLAY_SMOKE PASS PCM round-trip, event envelopes, export condition, damaged and legacy folders");
                Finish(0);
            }
            catch (Exception error)
            {
                Debug.LogError("LAYERED_REPLAY_SMOKE FAIL " + error);
                Finish(1);
            }
        }

        private static void Finish(int code)
        {
            SessionState.EraseBool(Waiting);
            EditorApplication.update -= Check;
            EditorApplication.Exit(code);
        }

        private static void CheckRoundTrip(AffectRouteStudio host)
        {
            Require(host.ModelVariant == "layered","run with -route-model layered and an installed recording pack");
            var args = Environment.GetCommandLineArgs();
            if (Array.IndexOf(args,"-route-replay") >= 0)
                Require(host.Status.Contains("SHA-256"),"startup did not use the supplied study");
            if (host.ShowForegroundVisuals) host.ToggleForegroundVisuals();
            host.Export();
            string original = host.LastExport;
            Require(host.CanRestoreExport && File.Exists(Path.Combine(original,"study.json")),"missing study record");
            int seed = host.Seed;
            var score = host.Tracks.Score;
            host.ToggleForegroundVisuals();
            host.RestoreLastExport();
            Require(host.CanPlay && !host.ShowForegroundVisuals && host.Seed == seed && host.Draft.start == score.start &&
                host.Draft.end == score.end && host.Tracks.Score.layeredForeground.Length == score.layeredForeground.Length &&
                host.Status.Contains("SHA-256"),"recorded condition or editable route was not restored: " + host.Status);
            Require(host.Draft.layeredForegroundLevelDb == score.layeredForegroundLevelDb &&
                host.Tracks.Score.layeredForegroundDensity == score.layeredForegroundDensity,
                "recorded foreground gain or coverage was not restored");
            host.Export();
            Require(host.LastExport != original,"previous export was overwritten");
            foreach (string file in new[]{"soundscape.wav","haptic.wav","motion.json"})
            {
                using var sha = SHA256.Create();
                using var before = File.OpenRead(Path.Combine(original,file));
                using var after = File.OpenRead(Path.Combine(host.LastExport,file));
                Require(sha.ComputeHash(before).SequenceEqual(sha.ComputeHash(after)),file + " did not survive replay");
            }
            host.ToggleForegroundVisuals();
            host.Export();
            host.ToggleForegroundVisuals();
            host.RestoreLastExport();
            Require(host.CanPlay && host.ShowForegroundVisuals,"enabled motion condition was not restored");
            string scratch = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"route-replay-" + Guid.NewGuid().ToString("N"))).FullName;
            try
            {
                foreach (string file in Directory.GetFiles(original))
                    File.Copy(file,Path.Combine(scratch,Path.GetFileName(file)));
                string sound = Path.Combine(scratch,"soundscape.wav");
                using (var stream = File.Open(sound,FileMode.Open,FileAccess.ReadWrite))
                {
                    stream.Position = 48;
                    int sample = stream.ReadByte();
                    stream.Position = 48;
                    stream.WriteByte((byte)(sample ^ 1));
                }
                var current = host.Tracks;
                Require(!host.OpenLayeredStudy(scratch) && host.Tracks == current && host.CanPlay,"corrupt study replaced current stimulus");
                File.Copy(Path.Combine(original,"soundscape.wav"),sound,true);
                File.Delete(Path.Combine(scratch,"study.json"));
                Require(!host.OpenLayeredStudy(scratch) && host.Tracks == current,"missing manifest was accepted");
                File.Delete(Path.Combine(scratch,"motion.json"));
                Require(host.OpenLayeredStudy(scratch) && host.CanPlay && !host.ShowForegroundVisuals && host.Status.Contains("旧版"),
                    "legacy study lost its audio or fallback status");
                current = host.Tracks;
                using (var stream = File.OpenWrite(sound)) stream.WriteByte(0);
                Require(!host.OpenLayeredStudy(scratch) && host.Tracks == current && host.CanPlay,"invalid legacy PCM header was accepted");
            }
            finally
            {
                foreach (string file in Directory.GetFiles(scratch)) File.Delete(file);
                Directory.Delete(scratch);
            }
        }

        private static void Require(bool ok,string message)
        {
            if (!ok) throw new InvalidOperationException(message);
        }
    }
}
