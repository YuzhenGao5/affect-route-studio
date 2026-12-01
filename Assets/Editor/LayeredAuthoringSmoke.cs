using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using SmaAudioSpace;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.UI;
using Object = UnityEngine.Object;

// Runs the researcher's selection, audition, edit, undo and archive workflow inside Play Mode.
namespace AffectRoute.Editor
{
    [InitializeOnLoad]
    public static class LayeredAuthoringSmoke
    {
        const string Key = "AffectRoute.AuthoringSmoke";
        const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        static double since;
        static MonoBehaviour panel;
        static AffectRouteStudio studio;
        static AffectRouteTracks original;
        static AffectRouteScore sparseScore;
        static AudioClip fullClip;
        static LayeredForegroundEvent selected;
        static string output, cleanFolder, editedFolder;
        static Mouse mouse;
        static readonly TouchProbe touch = new TouchProbe();
        static float from, until;

        sealed class TouchProbe : IAffectWaveformOutput
        {
            public ReadOnlyMemory<float> data;
            public double scheduled;
            public void Prepare(ReadOnlyMemory<float> waveform, int rate) { data = waveform; Require(rate == 2048, "tactile sample rate"); }
            public void PlayScheduled(double time) { scheduled = time; }
            public void Stop() { }
        }

        static LayeredAuthoringSmoke() { EditorApplication.update += Tick; }

        public static void Run()
        {
            StudioProject.DisableWindowsOpenXr();
            EditorSceneManager.OpenScene("Assets/Scenes/AffectRouteStudio.unity");
            SessionState.SetString(Key, "ready");
            EditorApplication.EnterPlaymode();
        }

        static void Phase(string value) { SessionState.SetString(Key, value); since = EditorApplication.timeSinceStartup; }
        static void Require(bool value, string failure) { if (!value) throw new Exception(failure); }
        static T Field<T>(object o, string key) => (T)o.GetType().GetField(key, Any).GetValue(o);
        static object Call(object o, string key, params object[] args) => o.GetType().GetMethod(key, Any).Invoke(o, args);
        static void Refresh() => Call(panel, "Refresh", true, null, false, null);
        static void Capture(string name)
        {
            if (string.IsNullOrWhiteSpace(output)) return;
            Directory.CreateDirectory(output);
            Refresh();
            Call(studio, "CaptureStudio", Path.Combine(output, name + ".png"), 1440, 900);
        }
        static void Click(float x, float y)
        {
            var board = Field<RectTransform>(panel, "panel");
            Vector3 screen = Camera.main.WorldToScreenPoint(board.TransformPoint(new Vector3(x - 580, 347 - y, 0)));
            foreach (bool pressed in new[]{ false, true, false })
            {
                InputSystem.QueueStateEvent(mouse, new MouseState { position = screen }.WithButton(MouseButton.Left, pressed));
                InputSystem.Update();
                Call(panel, "Update");
            }
            Refresh();
        }

        static void CheckLocalLibrary(LayeredForegroundCoverage coverage)
        {
            var pools = coverage.siteValencePools;
            Require(pools.Length == 5 && pools[1].sourceIds.Contains("nessti-mosquitos") &&
                pools[2].sourceIds.Contains("aad-349"), "woodland fixture lost its measured insect or pigeon recordings");
            var empty = Field<Text>(panel, "bandContents");
            var cells = Field<Text[]>(panel, "libraryEntries");
            var pageNumber = Field<Text>(panel, "libraryPageNumber");
            Require(cells.Length > 0 && pools.Any(p => p.sourceIds.Length > cells.Length),
                "expanded woodland fixture requires at least one multi-page library");
            for (int band = 0; band < pools.Length; band++)
            {
                Click(467 + 145 * band, 410);
                var pool = pools[band];
                int count = pool.sourceIds.Length;
                Require(pool.sourceLabels?.Length == count && empty.gameObject.activeInHierarchy,
                    "missing library or recording names");
                Require(panel.GetComponentsInChildren<Text>().Any(t => t.text.EndsWith($"  {count} 条") &&
                    t.text.StartsWith(new[] { "强负", "偏负", "近中性", "偏正", "强正" }[band])),
                    "displayed local recording count differs from the score");
                Require((count == 0) == empty.text.Contains("此地点没有该区间的评分录音"),
                    "empty-bank message is incorrect");
                int pages = (count + cells.Length - 1) / cells.Length;
                for (int page = 0; page < Math.Max(pages, 1); page++)
                {
                    Require(pageNumber.text == (pages > 1 ? $"{page + 1} / {pages}" : ""), "wrong library page");
                    for (int i = 0; i < cells.Length; i++)
                    {
                        int index = page * cells.Length + i;
                        if (index >= count) Require(cells[i].text.Length == 0, "library retained a stale row");
                        else Require(!string.IsNullOrWhiteSpace(pool.sourceLabels[index]) &&
                            cells[i].text.Contains(pool.sourceLabels[index]) && cells[i].text.Contains(pool.sourceIds[index]),
                            "library recording inaccessible or missing its name and ID: " + pool.sourceIds[index]);
                    }
                    if (page + 1 < pages) Click(856, 372);
                }
                if (pages > 1)
                {
                    Click(856, 372);
                    Require(pageNumber.text == $"{pages} / {pages}", "paged past the end");
                    Click(728, 372);
                    Require(pageNumber.text == $"{pages - 1} / {pages}", "previous page did not navigate back");
                }
            }
        }

        static void Tick()
        {
            string phase = SessionState.GetString(Key, "");
            if (phase == "" || !EditorApplication.isPlaying || EditorApplication.isCompiling) return;
            try
            {
                if (since == 0) since = EditorApplication.timeSinceStartup;
                Require(EditorApplication.timeSinceStartup - since < 90, "timeout in " + phase);
                if (!studio) studio = Object.FindAnyObjectByType<AffectRouteStudio>();
                if (!studio || studio.Busy || !studio.CanPlay) return;
                if (phase == "ready")
                {
                    panel = studio.GetComponents<MonoBehaviour>().Single(x => x.GetType().Name == "AffectRoutePanel");
                    var args = Environment.GetCommandLineArgs();
                    int pos = Array.IndexOf(args, "-authoring-capture");
                    output = pos >= 0 ? args[pos+1] : null;
                    mouse = InputSystem.AddDevice<Mouse>("Authoring test mouse");
                    Field<List<IAffectWaveformOutput>>(studio,"outputs").Add(touch);
                    original = studio.Tracks;
                    fullClip = studio.GetComponent<AudioSource>().clip;
                    var events = original.Score.layeredForeground;
                    Require(events != null && events.Length >= 2, "fixture requires two foreground events");
                    Refresh();
                    Capture("workbench");
                    Click(960, 372);
                    CheckLocalLibrary(original.Score.layeredForegroundCoverage);
                    Click(757, 410);
                    Capture("valence-libraries");
                    Click(960, 372);
                    Require(!Field<Text>(panel, "bandContents").gameObject.activeInHierarchy, "library did not return to event inspection");
                    selected = events[1];
                    var wave = Field<MonoBehaviour>(panel, "wave");
                    var uv = (Vector2)Call(wave, "EventCenterNormalized", selected);
                    Click(510+595*uv.x, 166+154*(1-uv.y));
                    Require(Field<LayeredForegroundEvent>(panel, "pinnedEvent") == selected, "timeline hit-test did not select the event");
                    Require(Field<Text>(panel,"eventSource").text.Contains(selected.clipId), "missing source provenance");
                    Require(Field<Text>(panel,"eventTitle").text == selected.Label, "inspector omitted the recorded source name");
                    Capture("pinned");
                    Click(850, 615); // Save the unedited reference.
                    cleanFolder = studio.LastExport;
                    Require(File.Exists(Path.Combine(cleanFolder, "study.json")), "reference export failed");
                    Click(963, 452);
                    Require(studio.Auditioning, "UI audition button");
                    float duration = original.Score.seconds;
                    from = Mathf.Max(0, Mathf.Max(0,selected.startSeconds) - .6f);
                    until = Mathf.Min(duration, selected.startSeconds + selected.durationSeconds + selected.reflectionTailSeconds + .6f);
                    var clip = studio.GetComponent<AudioSource>().clip;
                    Require(clip != fullClip && Math.Abs(clip.length - (until - from)) < .002f, "preview duration");
                    float[] probe = new float[clip.samples]; clip.GetData(probe, 0);
                    int a = Field<int>(studio,"playbackStartSample");
                    Require(Math.Abs(a - from * clip.frequency) <= 2 && probe[0] == 0 && probe[probe.Length-1] == 0, "audition boundaries");
                    for(int i=clip.frequency/50;i<probe.Length-clip.frequency/50;i+=1057)
                        Require(Math.Abs(probe[i]-original.Audio[a+i]) < .00001f, "audition master excerpt");
                    Require(Math.Abs(touch.data.Length - ((until-from)*original.Score.vibrationRate)) <= 3 &&
                        Math.Abs(touch.scheduled-Field<double>(studio,"dspStart")) < 1e-9, "haptic scheduling");
                    var tactile = touch.data.ToArray();
                    int h = (int)Math.Round((a/(double)clip.frequency)*original.Score.vibrationRate);
                    int r = tactile.Length/2;
                    Require(Enumerable.Range(Math.Max(0,h-1),3).Any(offset => Math.Abs(tactile[r]-original.Vibration[offset+r])<.00001f),
                        "haptic excerpt content");
                    Phase("audition"); return;
                }
                if (phase == "audition")
                {
                    if(studio.Playing)
                    {
                        if(studio.Progress * original.Score.seconds > from+.35f && !string.IsNullOrWhiteSpace(output) &&
                           !File.Exists(Path.Combine(output, "audition.png"))) Capture("audition");
                        return;
                    }
                    Require(studio.GetComponent<AudioSource>().clip==fullClip && Math.Abs(studio.Progress*original.Score.seconds-until)<.005,
                        "preview completion/full transport restoration");
                    Click(1067,452);
                    Require(studio.EditingForeground, "omit UI did not start");
                    studio.CancelRender();
                    Require(!studio.Busy && studio.Tracks==original && !studio.HasEventOmission, "cancel retained original");
                    Click(1067,452);
                    Phase("edited"); return;
                }
                if(phase == "edited")
                {
                    var edited=studio.Tracks;
                    Require(studio.HasEventOmission && edited.Score.omittedForegroundId==selected.clipId, "edit failed: "+studio.Status);
                    var wanted=original.Score.layeredForeground.Where(e=>e!=selected).Select(e=>(e.clipId,e.startSeconds,e.centerSeconds,e.durationSeconds));
                    Require(wanted.SequenceEqual(edited.Score.layeredForeground.Select(e=>(e.clipId,e.startSeconds,e.centerSeconds,e.durationSeconds))),
                        "other sources moved");
                    Require(original.Score.seed==edited.Score.seed && original.Vibration.SequenceEqual(edited.Vibration) &&
                            !original.Audio.SequenceEqual(edited.Audio), "edit changed unrelated stimulus parameters");
                    Capture("omitted");
                    Require(Field<LayeredForegroundEvent>(panel, "displayedEvent") == selected, "removed event lost its comparison interval");
                    Click(963,452);
                    var excerpt = studio.GetComponent<AudioSource>().clip;
                    Require(studio.Auditioning && Math.Abs(excerpt.length - (until-from)) < .002f, "time-matched edit audition");
                    float[] samples = new float[excerpt.samples];
                    excerpt.GetData(samples,0);
                    int offset = Field<int>(studio,"playbackStartSample");
                    for(int i=excerpt.frequency/50; i<samples.Length-excerpt.frequency/50; i+=1057)
                        Require(Math.Abs(samples[i]-edited.Audio[offset+i]) < .00001f, "edit audition played original instead of revised mix");
                    Click(963,452);
                    Click(850,615); editedFolder=studio.LastExport;
                    Require(editedFolder!=cleanFolder && File.Exists(Path.Combine(editedFolder,"study.json")), "save alternate");
                    Click(1067,452);
                    Require(!studio.HasEventOmission && studio.Tracks==original, "undo did not restore the exact original");
                    Require(Field<LayeredForegroundEvent>(panel, "pinnedEvent") == selected, "undo did not select the restored event");
                    Click(635,615);
                    Require(studio.Playing && !studio.Auditioning && touch.data.Length==original.Vibration.Length, "full replay after undo");
                    Click(635,615);
                    Capture("undo");
                    Click(1027,615);
                    Require(studio.Tracks!=original && studio.Tracks.Score.omittedForegroundId==selected.clipId && !studio.CanOmitEvent &&
                        studio.Tracks.Score.layeredForeground.Length==original.Score.layeredForeground.Length-1, "open edited condition");
                    Capture("reopened");
                    Click(535, 520);
                    Phase("coverage"); return;
                }
                if (phase == "coverage")
                {
                    sparseScore = studio.Tracks.Score;
                    Require(sparseScore.layeredForegroundDensity == LayeredForegroundDensity.Sparse &&
                        Mathf.Abs(sparseScore.layeredForegroundCoverage.targetFraction - .15f) < .001f &&
                        sparseScore.seed == original.Score.seed, "coverage control did not regenerate fixed seed");
                    Click(782, 520);
                    Phase("gain"); return;
                }
                if (phase == "gain")
                {
                    var score = studio.Tracks.Score;
                    Require(score.layeredForegroundLevelDb < sparseScore.layeredForegroundLevelDb &&
                        score.layeredForeground.Select(e => (e.clipId, e.startSeconds))
                            .SequenceEqual(sparseScore.layeredForeground.Select(e => (e.clipId, e.startSeconds))),
                        "level control did not change the trim independently");
                    Click(154, 160);
                    Click(301, 332);
                    Phase("route"); return;
                }
                if (phase == "route")
                {
                    var score = studio.Tracks.Score;
                    Require((score.end - new Vector2(.8f, 0)).magnitude < .02f && score.seed == original.Score.seed &&
                        score.layeredForeground.Length > 0 && score.layeredForeground.All(e =>
                            Mathf.Abs(e.targetValence - score.At(e.centerSeconds / score.seconds).x) < .0001f),
                        "moving B did not regenerate the foreground against the edited route");
                    Debug.Log($"AUTHORING_SMOKE PASS source={selected.clipId} window={from:F3}-{until:F3} before={cleanFolder} edited={editedFolder}");
                    Phase(""); EditorApplication.Exit(0);
                }
            }
            catch(Exception ex) { Debug.LogError("AUTHORING_SMOKE FAIL "+phase+" "+ex); Phase(""); EditorApplication.Exit(32); }
        }
    }
}
