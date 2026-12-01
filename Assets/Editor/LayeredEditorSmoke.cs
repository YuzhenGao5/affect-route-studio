using System;
using System.Linq;
using SmaAudioSpace;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace AffectRoute.Editor
{
    // The editor checks MonoBehaviour construction and script reload differently from a built player.
    internal static class LayeredEditorSmoke
    {
        private const string Stage = "AffectRoute.LayeredEditorSmoke";
        private static string error;
        private static double deadline;

        public static void Run()
        {
            if (!Application.isBatchMode) throw new InvalidOperationException("Run this check in a separate batch-mode Editor.");
            EditorSceneManager.OpenScene("Assets/Scenes/AffectRouteStudio.unity");
            SessionState.SetString(Stage, "starting");
            Watch();
            EditorApplication.EnterPlaymode();
        }

        [InitializeOnLoadMethod]
        private static void Resume()
        {
            string phase = SessionState.GetString(Stage, "");
            if (phase == "") return;
            if (phase == "reloading") SessionState.SetString(Stage, "restored");
            Watch();
        }

        private static void Watch()
        {
            error = null;
            deadline = EditorApplication.timeSinceStartup + 60;
            Application.logMessageReceived -= CheckLog;
            Application.logMessageReceived += CheckLog;
            EditorApplication.update -= Tick;
            EditorApplication.update += Tick;
        }

        private static void CheckLog(string message, string stack, LogType kind)
        {
            if (kind == LogType.Exception || kind == LogType.Assert) error = message + "\n" + stack;
        }

        private static void Tick()
        {
            if (error != null || EditorApplication.timeSinceStartup > deadline)
            {
                Finish(error ?? "Timed out in " + SessionState.GetString(Stage, ""));
                return;
            }
            if (!EditorApplication.isPlaying || EditorApplication.isCompiling) return;
            var studio = UnityEngine.Object.FindAnyObjectByType<AffectRouteStudio>();
            if (!studio || studio.Busy || !studio.CanPlay) return;
            if (studio.ModelVariant != "layered")
            {
                Finish("Run with -route-model layered and the installed recording pack.");
                return;
            }
            string phase = SessionState.GetString(Stage, "");
            if (phase == "starting")
            {
                SessionState.SetString(Stage, "reloading");
                EditorUtility.RequestScriptReload();
            }
            else if (phase == "restored")
            {
                var sources = studio.GetComponents<AudioSource>();
                if (sources.Length != 1 || !sources[0].clip || (studio.Tracks?.Score.layeredForeground?.Length ?? 0) == 0 ||
                    string.IsNullOrEmpty(studio.ForegroundEventSummary) || !studio.Tracks.Audio.Any(x => Mathf.Abs(x) > .001f) ||
                    !studio.Tracks.Vibration.Any(x => Mathf.Abs(x) > .001f))
                {
                    Finish("Missing generated foreground events, audible samples, haptic samples or a unique output after reload.");
                    return;
                }
                studio.TogglePlayback();
                SessionState.SetString(Stage, "playing");
            }
            else if (phase == "playing" && studio.Playing && studio.Progress * studio.Draft.seconds > .5f &&
                     studio.GetComponent<AudioSource>().isPlaying) Finish(null);
        }

        private static void Finish(string failure)
        {
            SessionState.EraseString(Stage);
            EditorApplication.update -= Tick;
            Application.logMessageReceived -= CheckLog;
            if (failure == null) Debug.Log("LAYERED_EDITOR_SMOKE PASS generation, reload and playback");
            else Debug.LogError("LAYERED_EDITOR_SMOKE FAIL " + failure);
            EditorApplication.Exit(failure == null ? 0 : 1);
        }
    }
}
