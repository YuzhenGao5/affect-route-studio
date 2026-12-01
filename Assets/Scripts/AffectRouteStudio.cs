using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.XR;

namespace SmaAudioSpace
{
    public sealed class AffectRouteStudio : MonoBehaviour
    {
        public AffectRouteScore Draft = new AffectRouteScore { start = new Vector2(-.35f,.72f), end = new Vector2(.42f,-.65f), seconds = 60 };
        public AffectRouteTracks Tracks { get; private set; }
        public bool Busy => pending != null || foregroundEdit != null;
        public int Seed { get; private set; }
        public bool CanPlay => Playing || foregroundEdit == null && Tracks != null && hasAudioSignal && uploadedSamples > 0 &&
            (uploadedSamples == Tracks.Audio.Length || !soundTheme.IsSolo && outputs.Count == 0 &&
                uploadedSamples >= 7 * Tracks.Score.audioRate);
        public bool Playing { get; private set; }
        public bool Auditioning => Playing && fullClipBeforeAudition;
        public bool HasEventOmission => beforeOmission != null;
        public LayeredForegroundEvent OmittedEvent { get; private set; }
        public bool EditingForeground => foregroundEdit != null;
        public bool CanOmitEvent => !Busy && !Playing && CanPlay && string.IsNullOrEmpty(restoredStudyFolder) &&
            soundTheme.IsLayered && (HasEventOmission || Tracks.Score.layeredForeground?.Length > 0);
        private bool PlaybackHasStarted => Playing && !buffering && lastPlaybackSample > playbackStartSample;
        public float Progress { get; private set; }
        public string Status
        {
            get => status + (Playing && !string.IsNullOrEmpty(outputReadout) ? " · " + outputReadout : "") +
                (string.IsNullOrEmpty(foregroundIssue) ? "" : " · 声源动作暂不可用");
            private set => status = value;
        }
        public string LastExport { get; private set; }
        private string recentLayeredExport, restoredStudyFolder;
        public bool CanRestoreExport => !Busy && !Playing && !string.IsNullOrEmpty(recentLayeredExport);
        public string ThemeId => soundTheme?.Id ?? "coast";
        public string ModelVariant => soundTheme?.Variant ?? "texture";
        public bool ShowForegroundVisuals { get; private set; } = true;
        public string ForegroundEventSummary => foregroundCues ? foregroundCues.Summary : "";
        internal LayeredForegroundDensity ForegroundDensity => Draft.layeredForegroundDensity;
        public string ModelLabel => ModelVariant switch
        {
            "pretrained" => "EzAudio 预训练", "eigenscape" => "EigenScape 微调",
            "grounded" => "实录引导扩散", "solo" => "单声源情绪生成",
            LayeredRouteAudio.Variant => "实录情绪混音", _ => "本地纹理模型"
        };
        public string[] ThemeIds { get; private set; } = Array.Empty<string>();
        private RouteSoundTheme.Definition[] themes = Array.Empty<RouteSoundTheme.Definition>();
        private RouteSoundTheme soundTheme;
        private bool suppressHiss = true;
        private AffectRouteEnvironment environment;
        private ForegroundCuePlayer foregroundCues;
        private string foregroundIssue;
        // Unity retains the selected identifiers across a live Editor assembly reload.
        private string loadedVariant, loadedTheme;
        [NonSerialized] private bool runtimeStarted;
        private AffectRoutePanel panel;
        private AffectRouteRenderer rendererCore;
        private AudioSource player;
        private AudioClip fullClipBeforeAudition;
        private int playbackStartSample, playbackEndSample;
        private AudioListener listener;
        private Camera view;
        private Task pending;
        private Task<AffectRouteTracks> foregroundEdit;
        private AffectRouteTracks beforeOmission;
        private LayeredForegroundEvent requestedOmission;
        private CancellationTokenSource cancellation;
        private int uploadedSamples;
        private bool hasAudioSignal;
        private int audioConfigurationChanged, lastPlaybackSample;
        private float lastCursorAdvance, nextMeterRead, lastSignalTime;
        private readonly float[] listenerSamples = new float[512];
        private string status = "正在载入模型", outputReadout;
        private readonly System.Diagnostics.Stopwatch generationClock = new System.Diagnostics.Stopwatch();
        private double dspStart, pausedAt;
        private double previewSeconds, generationSeconds;
        private bool haveOrigin, buffering;
        private Vector3 origin;
        private readonly Vector3 seat = new Vector3(0,1.55f,0);
        private readonly List<IAffectWaveformOutput> outputs = new List<IAffectWaveformOutput>();
        private readonly HashSet<int> variationSeeds = new HashSet<int>();

        private IEnumerator Start()
        {
            if (runtimeStarted) yield break;
            runtimeStarted = true;
            yield return Initialize(false);
        }

        private IEnumerator Initialize(bool restoreDraft)
        {
            var cameraObject = new GameObject("Seated listener", typeof(Camera), typeof(AudioListener));
            cameraObject.tag = "MainCamera";
            cameraObject.transform.SetParent(transform,false);
            view = cameraObject.GetComponent<Camera>();
            listener = cameraObject.GetComponent<AudioListener>();
            view.transform.localPosition = seat;
            view.nearClipPlane = .035f;
            view.farClipPlane = 200;
            view.fieldOfView = 56;
            environment = AffectRouteEnvironment.Create(transform);
            player = gameObject.AddComponent<AudioSource>();
            player.playOnAwake = false;
            player.spatialBlend = 0;
            player.spatialize = false;
            player.dopplerLevel = 0;
            foreach (var component in GetComponentsInChildren<MonoBehaviour>(true))
                if (component is IAffectWaveformOutput output) outputs.Add(output);
            Application.onBeforeRender += TrackHead;
            string[] args=Environment.GetCommandLineArgs();
            if (!restoreDraft) ShowForegroundVisuals = Array.IndexOf(args, "-route-no-foreground-visuals") < 0;
            string replay = restoreDraft ? restoredStudyFolder : Argument(args, "-route-replay", null);
            try { recentLayeredExport = LayeredStudy.FindLatest(ExportRoot()); }
            catch (Exception e) { Debug.LogWarning("Cannot locate recent study: " + e.Message); }
            string model = !string.IsNullOrWhiteSpace(replay) ? LayeredRouteAudio.Variant :
                restoreDraft ? loadedVariant ?? Argument(args, "-route-model", LayeredRouteAudio.IsInstalled ? "layered" : "texture")
                : Argument(args, "-route-model", null);
            if (model == null && !args.Any(arg => arg == "-route-smoke" || arg == "-route-theme-smoke" || arg == "-route-render-once"))
            {
                if (LayeredRouteAudio.IsInstalled) model = LayeredRouteAudio.Variant;
                else
                {
                    var probe = EzAudioClient.GroundedReady();
                    while (!probe.IsCompleted) yield return null;
                    model = probe.Status == TaskStatus.RanToCompletion && probe.Result ? "grounded" : "texture";
                }
            }
            suppressHiss = Array.IndexOf(args, "-route-raw-audio") < 0;
            try
            {
                if (!restoreDraft)
                {
                    Seed = int.TryParse(Argument(args, "-route-seed", null), out int savedSeed) ? savedSeed : RandomSeed();
                    if (Array.IndexOf(args, "-route-scene-only-foreground") >= 0)
                        Draft.layeredMatchForegroundToBed = false;
                    string coverage = Argument(args, "-route-foreground-coverage", Argument(args, "-route-foreground-density", "33"));
                    Draft.layeredForegroundDensity = coverage.Trim().TrimEnd('%').ToLowerInvariant() switch
                    {
                        "off" or "0" => LayeredForegroundDensity.Off,
                        "sparse" or "15" => LayeredForegroundDensity.Sparse,
                        "standard" or "33" => LayeredForegroundDensity.Standard,
                        "dense" or "extra-dense" or "50" => LayeredForegroundDensity.Dense,
                        _ => throw new ArgumentException("前景时长占比请选择 off、15、33 或 50。")
                    };
                    string trim = Argument(args, "-route-foreground-level-db", "0");
                    if (!float.TryParse(trim, NumberStyles.Float, CultureInfo.InvariantCulture, out float foregroundLevel) ||
                        !(foregroundLevel >= AffectRouteScore.MinForegroundLevelDb && foregroundLevel <= AffectRouteScore.MaxForegroundLevelDb))
                        throw new ArgumentException("前景音量调整范围为 −12 至 +6 dB。");
                    Draft.layeredForegroundLevelDb = foregroundLevel;
                    string duration = Argument(args, "-route-seconds", Draft.seconds.ToString());
                    if (!int.TryParse(duration, out int seconds) || seconds < 5 || seconds > 180)
                        throw new ArgumentException("Route duration must be between 5 and 180 seconds.");
                    Draft.seconds = seconds;
                    Draft.start = ReadPoint(args, "-route-start", Draft.start);
                    Draft.end = ReadPoint(args, "-route-end", Draft.end);
                    if (Array.IndexOf(args, "-route-via") >= 0)
                    {
                        Draft.via = ReadPoint(args, "-route-via", Draft.via);
                        Draft.useVia = true;
                    }
                    if (Array.IndexOf(args, "-route-reverse") >= 0) (Draft.start, Draft.end) = (Draft.end, Draft.start);
                }
                string theme = restoreDraft ? loadedTheme ?? Argument(args, "-route-theme", "coast") : Argument(args, "-route-theme", "coast");
                LoadTheme(theme, model ?? "texture", replayOnly: !string.IsNullOrWhiteSpace(replay));
            }
            catch (Exception e) { ReportError(e); }
            panel=gameObject.AddComponent<AffectRoutePanel>();
            panel.Initialize(view,this);
            if (string.IsNullOrWhiteSpace(replay)) Generate();
            else if (!OpenLayeredStudy(replay) && Array.IndexOf(args, "-route-render-once") >= 0)
            {
                Application.Quit(39);
                yield break;
            }
            if (Array.IndexOf(args, "-route-render-once") >= 0)
                StartCoroutine(RenderAndExport());
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "-route-smoke") >= 0)
                StartCoroutine(SmokeTest());
            if (Array.IndexOf(args,"-route-theme-smoke") >= 0)
                StartCoroutine(ThemeSmokeTest());
        }

        public string ThemeLabel(string id)
        {
            foreach (var theme in themes)
                if (theme.id == id) return theme.displayName;
            return id;
        }

        private static string Argument(string[] args, string key, string fallback)
        {
            int index = Array.IndexOf(args, key);
            return index >= 0 && index + 1 < args.Length ? args[index + 1] : fallback;
        }

        private static Vector2 ReadPoint(string[] args, string key, Vector2 fallback)
        {
            if (Array.IndexOf(args, key) < 0) return fallback;
            string[] parts = Argument(args, key, "").Split(',');
            if (parts.Length != 2 ||
                !float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float valence) ||
                !float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float arousal) ||
                !(Math.Abs(valence) <= 1 && Math.Abs(arousal) <= 1))
                throw new ArgumentException(key + " requires two coordinates in [-1,1], for example 0.4,-0.6.");
            return new Vector2(valence, arousal);
        }

        private void LoadTheme(string id, string variant, bool replayOnly = false)
        {
            var next = RouteSoundTheme.Load(id, variant);
            var nextRenderer = replayOnly ? null : new AffectRouteRenderer(next, suppressHiss);
            environment.SetTheme(next.Environment);
            if (!next.IsLayered) environment.SetListeningSite(null);
            soundTheme = next;
            loadedVariant = variant;
            loadedTheme = id;
            SetForegroundTheme(next.Environment);
            rendererCore = nextRenderer;
            themes = RouteSoundTheme.List(variant);
            ThemeIds = themes.Select(theme => theme.id).ToArray();
        }

        public void SetTheme(string id)
        {
            if (soundTheme?.Id == id) return;
            try
            {
                LoadTheme(id, ModelVariant);
                ChangedModelOrTheme();
            }
            catch (Exception e) { ReportError(e); }
        }

        public void NextModel()
        {
            string next = ModelVariant switch
            {
                "texture" => "grounded", "grounded" => "pretrained", "pretrained" => "eigenscape",
                "eigenscape" => "solo", "solo" when LayeredRouteAudio.IsInstalled => LayeredRouteAudio.Variant,
                _ => "texture"
            };
            string id = ThemeId;
            if (!RouteSoundTheme.List(next).Any(theme => theme.id == id)) id = "coast";
            try
            {
                LoadTheme(id, next);
                ChangedModelOrTheme();
            }
            catch (Exception e) { ReportError(e); }
        }

        private void ChangedModelOrTheme()
        {
            Edited();
            if (soundTheme.UsesService)
                Status = ModelLabel + " · 请启动 Start-EzAudio.ps1，再点击生成";
            else Generate();
        }

        private void SetForegroundTheme(string environmentId)
        {
            try
            {
                if (!foregroundCues)
                {
                    var root = new GameObject("Foreground sounds");
                    root.transform.SetParent(environment.transform, false);
                    foregroundCues = root.AddComponent<ForegroundCuePlayer>();
                }
                foregroundCues.SetTheme(environmentId);
                foregroundIssue = null;
            }
            catch (Exception e) { RetireForeground(e); }
        }

        private void BindForeground(AffectRouteScore score)
        {
            if (!foregroundCues && score != null) SetForegroundTheme(soundTheme.Environment);
            try
            {
                if (score?.layeredForeground != null && environment) environment.SetListeningSite(score);
                if (foregroundCues) foregroundCues.Bind(score);
            }
            catch (Exception e) { RetireForeground(e); }
        }

        private void PresentForeground(float seconds, bool active)
        {
            if (!foregroundCues) return;
            try { foregroundCues.Present(seconds, active, ShowForegroundVisuals); }
            catch (Exception e) { RetireForeground(e); }
        }

        // Optional scene motion must not discard an already rendered pair of PCM tracks.
        private void RetireForeground(Exception error)
        {
            foregroundIssue = error.Message;
            if (foregroundCues)
            {
                var broken = foregroundCues.gameObject;
                foregroundCues = null;
                broken.SetActive(false);
                Destroy(broken);
            }
            Debug.LogWarning("声源动作暂停：" + error);
        }

        private void LateUpdate()
        {
            if (environment==null || soundTheme==null) return;
            var tracks=Tracks;
            var score=tracks?.Score ?? Draft;
            double seconds = Progress * score.seconds;
            PresentScene(score,tracks,seconds,PlaybackHasStarted);
        }

        private void PresentScene(AffectRouteScore score,AffectRouteTracks tracks,double seconds,bool active)
        {
            var target=score.At((float)(seconds/Math.Max(1,score.seconds)));
            var energy=active && tracks!=null ? tracks.SceneEnvelopes(seconds) : Vector2.zero;
            environment.Present(target.x,target.y,energy.x,energy.y,(float)seconds);
            float cueTime = Playing || Progress >= 1 ? (float)seconds : 0;
            PresentForeground(cueTime, active && soundTheme.IsLayered && tracks != null);
        }

        public void ToggleForegroundVisuals()
        {
            ShowForegroundVisuals = !ShowForegroundVisuals;
            if (foregroundCues && soundTheme?.IsLayered == true && Tracks != null)
                PresentForeground((Playing || Progress >= 1 ? Progress : 0) * Tracks.Score.seconds,
                    PlaybackHasStarted);
        }

        private void TrackHead()
        {
            if (!view) return;
            var head=InputDevices.GetDeviceAtXRNode(XRNode.Head);
            if (!head.isValid) { haveOrigin=false; return; }
            if (!head.TryGetFeatureValue(CommonUsages.centerEyeRotation,out Quaternion rotation) &&
                !head.TryGetFeatureValue(CommonUsages.deviceRotation,out rotation)) return;
            if (!head.TryGetFeatureValue(CommonUsages.centerEyePosition,out Vector3 position) &&
                !head.TryGetFeatureValue(CommonUsages.devicePosition,out position)) position=haveOrigin?origin:Vector3.zero;
            if (!haveOrigin) { origin=position; haveOrigin=true; }
            view.transform.SetLocalPositionAndRotation(seat+position-origin,rotation);
        }

        private void Update()
        {
            TrackHead();
            if (Interlocked.Exchange(ref audioConfigurationChanged, 0) != 0 && Tracks != null)
            {
                // Unity invalidates script-created clips when the OS changes audio configuration.
                // A tactile output can only schedule from the start; keep both tracks together.
                StopOutput();
                Progress = 0;
                try
                {
                    CreatePlaybackClip(Tracks);
                    if (uploadedSamples > 0) UploadAudio(0, uploadedSamples);
                    Status = "输出设备已更新，点击播放";
                }
                catch (Exception e) { AbandonGeneration(); ClearTracks(); ReportError(e); }
            }
            if (pending != null)
            {
                try
                {
                    // Publish only the finished prefix; the background worker retains the crossfade tail.
                    bool finished=pending.IsCompleted;
                    if (finished) pending.GetAwaiter().GetResult();
                    int available=Tracks.ReadyAudioSamples;
                    if (available>uploadedSamples)
                    {
                        // Layered publishes the entire mix and its final event list together.
                        if (uploadedSamples == 0 && soundTheme.IsLayered) BindForeground(Tracks.Score);
                        UploadAudio(uploadedSamples, available-uploadedSamples);
                        uploadedSamples=available;
                        if (previewSeconds<0 && CanPlay) previewSeconds=generationClock.Elapsed.TotalSeconds;
                        Status=Playing ? "正在试听，后续片段生成中" : soundTheme.IsSolo ? "正在生成整条音触轨道" :
                            CanPlay ? "前段已就绪，可试听" : "正在生成第一段音景与震动";
                    }
                    if (finished)
                    {
                        generationSeconds=generationClock.Elapsed.TotalSeconds;
                        if (uploadedSamples != Tracks.Audio.Length) throw new InvalidDataException("Incomplete rendered score.");
                        if (!hasAudioSignal) throw new InvalidDataException("生成的声音轨道完全静音，请重新生成。");
                        Debug.Log(FormattableString.Invariant($"AFFECT_ROUTE_GENERATED duration={Tracks.Score.seconds} seed={Seed} windows={Tracks.ReadyWindows} previewSeconds={previewSeconds:F3} totalSeconds={generationSeconds:F3}"));
                        pending=null;
                        cancellation.Dispose(); cancellation=null;
                        Status=Playing ? "双轨已生成，正在播放" : "双轨已生成，可以播放或导出";
                    }
                }
                catch (Exception e) { AbandonGeneration(); ClearTracks(); ReportError(e); }
            }
            if (foregroundEdit != null && foregroundEdit.IsCompleted) FinishForegroundEdit();
            if (Playing) UpdatePlayback();
        }

        private void CreatePlaybackClip(AffectRouteTracks tracks)
        {
            var old = player.clip;
            player.clip = AudioClip.Create("Affect Route · "+soundTheme.Id, tracks.Audio.Length, 1, tracks.Score.audioRate, false);
            if (old) Destroy(old);
            if (!player.clip) throw new IOException("Unity 无法创建播放音轨，请检查音频输出设备。");
        }

        private void UploadAudio(int offset, int count)
        {
            var data = Tracks.Audio;
            if (count != data.Length)
            {
                data = new float[count];
                Array.Copy(Tracks.Audio,offset,data,0,count);
            }
            foreach (float sample in data)
            {
                if (float.IsNaN(sample) || float.IsInfinity(sample)) throw new InvalidDataException("生成的声音含无效采样。");
                if (Mathf.Abs(sample) > .00001f) hasAudioSignal = true;
            }
            if (!player.clip.SetData(data,offset)) throw new IOException("Unity 写入播放音轨失败，请检查音频设备。");
        }

        private string PlaybackProblem()
        {
#if UNITY_EDITOR
            if (UnityEditor.EditorUtility.audioMasterMute) return "Game 视图已静音，请关闭工具栏的 Mute Audio 后播放";
#endif
            if (!listener || !listener.isActiveAndEnabled || AudioListener.pause || AudioListener.volume <= 0)
                return "Unity 监听器已暂停、静音或被禁用，请检查 Audio Listener";
            if (!player || !player.isActiveAndEnabled || player.mute || player.volume <= 0 || AudioSettings.outputSampleRate <= 0)
                return "Unity 声音输出不可用，请检查 AudioSource 和系统输出设备";
            return null;
        }

        private void UpdatePlayback()
        {
            int rate = Tracks.Score.audioRate;
            float now = Time.realtimeSinceStartup;
            double dsp = AudioSettings.dspTime;
            int cursor = playbackStartSample + player.timeSamples;
            if (!buffering && uploadedSamples < Tracks.Audio.Length && cursor + rate/2 >= uploadedSamples)
            {
                pausedAt=dsp; buffering=true; player.Pause(); Status="正在缓冲后续片段";
            }
            if (buffering)
            {
                if (uploadedSamples < Tracks.Audio.Length && uploadedSamples - lastPlaybackSample < 3*rate) return;
                dspStart+=dsp-pausedAt; player.UnPause(); buffering=false; lastCursorAdvance=now;
                Status=Busy ? "正在试听，后续片段生成中" : "正在同步播放";
            }
            if (cursor > lastPlaybackSample)
            {
                lastCursorAdvance = now;
                lastPlaybackSample = cursor;
                Progress = (float)cursor / Tracks.Audio.Length;
            }
            else if (!player.isPlaying && lastPlaybackSample > playbackStartSample &&
                     dsp >= dspStart + (playbackEndSample - playbackStartSample) / (double)rate - .15)
            {
                bool wasAudition = Auditioning;
                Progress = playbackEndSample / (float)Tracks.Audio.Length;
                StopOutput();
                Status = wasAudition ? "声段试听完成" : "播放完成";
                return;
            }
            if (now < nextMeterRead) return;
            nextMeterRead = now + .2f;
            string issue = PlaybackProblem();
            if (issue != null || now - lastCursorAdvance > 2.5f)
            {
                StopOutput();
                Status = issue ?? "音轨播放位置未前进，请检查系统默认输出设备后重播";
                return;
            }
            if (lastPlaybackSample <= playbackStartSample) return;
            AudioListener.GetOutputData(listenerSamples,0);
            float peak=0;
            foreach (float sample in listenerSamples) peak=Mathf.Max(peak,Mathf.Abs(sample));
            if (peak > .00001f)
            {
                lastSignalTime=now;
                outputReadout=$"Unity 输出 {20*Mathf.Log10(peak):0} dBFS";
            }
            else if (now-lastSignalTime > 2 && Tracks.SceneEnvelopes((double)cursor/rate).x > .005f)
                outputReadout="Unity 输出无信号，请检查系统音频输出";
        }

        public void Edited()
        {
            restoredStudyFolder = null;
            AbandonGeneration();
            ClearTracks();
            Status="路线已修改，请生成双轨";
        }

        internal void ToggleLayeredForegroundMatch()
        {
            if (Busy || Playing || soundTheme?.IsLayered != true) return;
            Draft.layeredMatchForegroundToBed = !Draft.layeredMatchForegroundToBed;
            Edited();
            Generate();
        }

        internal void SetForegroundDensity(LayeredForegroundDensity density)
        {
            if (Busy || Playing || soundTheme?.IsLayered != true || density == ForegroundDensity) return;
            Draft.layeredForegroundDensity = density;
            Generate();
        }

        internal void SetForegroundLevel(float db)
        {
            if (Busy || Playing || soundTheme?.IsLayered != true || ForegroundDensity == LayeredForegroundDensity.Off) return;
            db = Mathf.Clamp(db, AffectRouteScore.MinForegroundLevelDb, AffectRouteScore.MaxForegroundLevelDb);
            if (Mathf.Approximately(db, Draft.layeredForegroundLevelDb)) return;
            Draft.layeredForegroundLevelDb = db;
            Generate();
        }

        public void Generate()
        {
            if (Busy || !PrepareRenderer()) return;
            restoredStudyFolder = null;
            ClearTracks();
            previewSeconds=-1; generationSeconds=0; generationClock.Restart();
            var renderer = rendererCore;
            var tracks = renderer.CreateThemeTracks(Draft.start, Draft.end, Draft.seconds, Draft.useVia, Draft.via,
                Seed, Draft.layeredMatchForegroundToBed, ForegroundDensity, Draft.layeredForegroundLevelDb);
            Tracks=tracks;
            try { CreatePlaybackClip(tracks); }
            catch (Exception e) { ClearTracks(); ReportError(e); return; }
            cancellation=new CancellationTokenSource();
            var token=cancellation.Token;
            Status=ModelLabel+" · 正在生成音景和震动…";
            pending=Task.Run(()=>renderer.RenderInto(tracks,token),token);
        }

        public void NewVariation()
        {
            if (Busy || Playing || !PrepareRenderer()) return;
            variationSeeds.Add(Seed);
            int next;
            // Both the paired listening sites and the solo model's two sources alternate by seed parity.
            do { next = NextVariationSeed(Seed, soundTheme.IsLayered || ModelVariant == "solo"); }
            while (!variationSeeds.Add(next));
            Seed = next;
            Generate();
        }

        private bool PrepareRenderer()
        {
            if (soundTheme == null) return false;
            try { rendererCore ??= new AffectRouteRenderer(soundTheme, suppressHiss); return true; }
            catch (Exception e) { ReportError(e); return false; }
        }

        private static int NextVariationSeed(int previous, bool changeSource)
        {
            int next = RandomSeed();
            // Paired source choices use opposite parity to avoid drawing the previous place again.
            if (changeSource && (next & 1) == (previous & 1)) return next ^ 1;
            return next == previous ? next ^ 1 : next;
        }

        private static int RandomSeed()
        {
            var bytes = new byte[sizeof(int)];
            using var random = RandomNumberGenerator.Create();
            random.GetBytes(bytes);
            return BitConverter.ToInt32(bytes, 0) & int.MaxValue;
        }

        private void AbandonGeneration()
        {
            if(cancellation==null) return;
            var old=cancellation;
            old.Cancel();
            Task running = pending ?? foregroundEdit;
            if(running!=null)
                running.ContinueWith(t=>{ _=t.Exception; old.Dispose(); },TaskScheduler.Default);
            else old.Dispose();
            cancellation=null; pending=null; foregroundEdit=null;
        }

        public void CancelRender()
        {
            if (foregroundEdit == null) { if (pending != null) Edited(); return; }
            AbandonGeneration();
            requestedOmission = null;
            Status = "已取消移除，原始双轨可以播放";
        }

        public void OmitEvent(LayeredForegroundEvent selected)
        {
            if (!CanOmitEvent || HasEventOmission || selected == null ||
                Array.IndexOf(Tracks.Score.layeredForeground, selected) < 0) return;
            var score = Tracks.Score;
            var renderer = rendererCore;
            try
            {
                var edited = renderer.CreateThemeTracks(score.start, score.end, score.seconds, score.useVia, score.via,
                    score.seed, score.layeredMatchForegroundToBed, score.layeredForegroundDensity, score.layeredForegroundLevelDb);
                edited.Score.omittedForegroundId = selected.clipId;
                edited.Score.omittedForegroundCenterSample = (int)Math.Round(selected.centerSeconds * score.audioRate);
                cancellation = new CancellationTokenSource();
                var token = cancellation.Token;
                requestedOmission = selected;
                foregroundEdit = Task.Run(() => { renderer.RenderInto(edited, token); return edited; }, token);
                Status = "正在移除选中的前景声并重新混音";
            }
            catch (Exception e) { AbandonGeneration(); ReportError(e); }
        }

        private void FinishForegroundEdit()
        {
            try
            {
                var original = Tracks;
                UseEditedMix(foregroundEdit.GetAwaiter().GetResult());
                beforeOmission = original;
                OmittedEvent = requestedOmission;
                Status = "已移除所选前景声，可播放比较或撤销";
            }
            catch (Exception e) { ReportError(e); }
            finally { foregroundEdit = null; requestedOmission = null; cancellation.Dispose(); cancellation = null; }
        }

        public void UndoEventOmission()
        {
            if (!CanOmitEvent || beforeOmission == null) return;
            try
            {
                UseEditedMix(beforeOmission);
                beforeOmission = null;
                OmittedEvent = null;
                Status = "已恢复原始双轨与全部声段";
            }
            catch (Exception e) { ReportError(e); }
        }

        private void UseEditedMix(AffectRouteTracks result)
        {
            var clip = AudioClip.Create("Affect Route · " + ThemeId, result.Audio.Length, 1, result.Score.audioRate, false);
            if (!clip || !clip.SetData(result.Audio, 0))
            {
                if (clip) Destroy(clip);
                throw new IOException("Unity 无法载入编辑后的音轨。");
            }
            StopOutput();
            var previous = player.clip;
            player.clip = clip;
            Tracks = result;
            uploadedSamples = result.Audio.Length;
            Progress = 0;
            BindForeground(result.Score);
            if (previous) Destroy(previous);
        }

        public void TogglePlayback()
        {
            if (!CanPlay || Tracks==null) return;
            if (Playing) { StopOutput(); Status="已停止，可以从头重播"; return; }
            try
            {
                string issue = PlaybackProblem();
                if (issue != null) { Status=issue; return; }
                StartTransport(0, Tracks.Audio.Length, Tracks.Vibration);
                Status=Busy ? "正在试听，后续片段生成中" : "正在同步播放";
            }
            catch(Exception e) { StopOutput(); ReportError(e); }
        }

        // Audition the event inside the rendered mix, with its original neighbours and haptic timing.
        public void AuditionEvent(LayeredForegroundEvent selected)
        {
            var tracks = Tracks;
            if (selected == null || Busy || !CanPlay || tracks?.Score.layeredForeground == null ||
                (selected != OmittedEvent && Array.IndexOf(tracks.Score.layeredForeground, selected) < 0)) return;
            string issue = PlaybackProblem();
            if (issue != null) { Status = issue; return; }

            const double contextSeconds = .6;
            int audioRate = tracks.Score.audioRate, touchRate = tracks.Score.vibrationRate;
            double from = Math.Max(0, ForegroundCuePlayer.StartOf(selected) - contextSeconds);
            double until = Math.Min(tracks.Score.seconds, ForegroundCuePlayer.EndOf(selected, tracks.Score.seconds) + contextSeconds);
            int start = (int)Math.Round(from * audioRate), end = (int)Math.Round(until * audioRate);
            if (end <= start) return;
            if (Playing) StopOutput();
            try
            {
                // Isolate the preview (including short boundary fades) from the authored master tracks.
                float[] sound = Excerpt(tracks.Audio, start, end, audioRate);
                var touch = ReadOnlyMemory<float>.Empty;
                if (outputs.Count > 0)
                    touch = Excerpt(tracks.Vibration, (int)Math.Round(from * touchRate), (int)Math.Round(until * touchRate), touchRate);
                fullClipBeforeAudition = player.clip;
                player.clip = AudioClip.Create("Event audition", sound.Length, 1, audioRate, false);
                if (!player.clip || !player.clip.SetData(sound, 0)) throw new IOException("无法载入声段试听。");
                StartTransport(start, end, touch);
                Status = $"声段试听 {from:0.0}–{until:0.0} 秒";
            }
            catch (Exception e) { StopOutput(); ReportError(e); }
        }

        private static float[] Excerpt(float[] source, int start, int end, int rate)
        {
            var result = new float[end - start];
            Array.Copy(source, start, result, 0, result.Length);
            int fade = Math.Min(result.Length / 2, Math.Max(2, rate / 80));
            for (int i = 0; i < fade; i++)
            {
                float weight = .5f - .5f * Mathf.Cos(Mathf.PI * i / Math.Max(1, fade - 1));
                result[i] *= weight;
                result[result.Length - 1 - i] *= weight;
            }
            return result;
        }

        private void StartTransport(int start, int end, ReadOnlyMemory<float> touch)
        {
            AudioSettings.GetDSPBufferSize(out int bufferFrames, out int buffers);
            double lead = Math.Max(.15, (double)bufferFrames * buffers / AudioSettings.outputSampleRate);
            foreach (var output in outputs) output.Prepare(touch, Tracks.Score.vibrationRate);
            playbackStartSample = lastPlaybackSample = start;
            playbackEndSample = end;
            lastCursorAdvance = lastSignalTime = Time.realtimeSinceStartup + (float)lead;
            nextMeterRead = 0;
            outputReadout = null;
            dspStart = AudioSettings.dspTime + lead;
            player.PlayScheduled(dspStart);
            foreach (var output in outputs) output.PlayScheduled(dspStart);
            buffering = false;
            Progress = start / (float)Tracks.Audio.Length;
            Playing = true;
        }

        private void StopOutput()
        {
            if (player != null) player.Stop();
            if (player && fullClipBeforeAudition)
            {
                var preview = player.clip;
                player.clip = fullClipBeforeAudition;
                fullClipBeforeAudition = null;
                if (preview && preview != player.clip) Destroy(preview);
            }
            foreach (var output in outputs)
            {
                try { output.Stop(); }
                catch (Exception e) { Debug.LogException(e); }
            }
            Playing=false; buffering=false; outputReadout=null;
            PresentForeground(0, false);
        }

        private void ClearTracks()
        {
            beforeOmission = null;
            OmittedEvent = requestedOmission = null;
            StopOutput();
            BindForeground(null);
            if (player && player.clip) { var clip=player.clip; player.clip=null; Destroy(clip); }
            Tracks=null; Progress=0; uploadedSamples=0; hasAudioSignal=false;
        }

        private static string ExportRoot()
        {
            string[] args=Environment.GetCommandLineArgs();
            int index=Array.IndexOf(args,"-route-export-dir");
            if(index>=0 && index+1<args.Length) return Path.GetFullPath(args[index+1]);
            return Path.Combine(Path.GetDirectoryName(Application.dataPath),"Exports");
        }

        public void RestoreLastExport()
        {
            if (CanRestoreExport) OpenLayeredStudy(recentLayeredExport);
        }

        public bool OpenLayeredStudy(string directory)
        {
            if (Busy || Playing || !player) return false;
            AudioClip candidate = null;
            try
            {
                var study = LayeredStudy.Load(directory);
                var tracks = study.Tracks;
                var score = tracks.Score;
                candidate = AudioClip.Create("Affect Route · " + score.themeId, tracks.Audio.Length, 1, score.audioRate, false);
                if (!candidate || !candidate.SetData(tracks.Audio, 0))
                    throw new IOException("Unity 无法载入录音，请检查音频设备");
                if (ThemeId != score.themeId || ModelVariant != LayeredRouteAudio.Variant)
                    LoadTheme(score.themeId, LayeredRouteAudio.Variant, replayOnly: true);
                ClearTracks();
                Draft = new AffectRouteScore { start = score.start, end = score.end, via = score.via, useVia = score.useVia,
                    seconds = score.seconds, layeredForegroundDensity = score.layeredForegroundDensity == LayeredForegroundDensity.ExtraDense
                        ? LayeredForegroundDensity.Dense : score.layeredForegroundDensity,
                    layeredMatchForegroundToBed = score.layeredMatchForegroundToBed,
                    layeredForegroundLevelDb = score.layeredForegroundLevelDb };
                Seed = score.seed;
                Tracks = tracks;
                player.clip = candidate;
                candidate = null;
                uploadedSamples = tracks.Audio.Length;
                hasAudioSignal = true;
                ShowForegroundVisuals = study.Condition?.enabledAtExport ?? false;
                BindForeground(score);
                if (foregroundCues)
                {
                    try { foregroundCues.RestoreRestingSources(study.Condition?.sourcesAtExport); }
                    catch (Exception e) { RetireForeground(e); }
                }
                restoredStudyFolder = Path.GetFullPath(directory);
                Status = study.Verified ? "已载入双轨与声源动作 · SHA-256 已核验" : "已载入旧版双轨与事件 · 缺少原始动作包络，已关闭动作";
                Debug.Log("LAYERED_STUDY_OPEN verified=" + study.Verified + " folder=" + restoredStudyFolder);
                return true;
            }
            catch (Exception e)
            {
                if (candidate) Destroy(candidate);
                Status = "载入失败 · " + e.Message;
                Debug.LogWarning("LAYERED_STUDY_OPEN failed: " + e.Message);
                return false;
            }
        }

        public void Export()
        {
            if (Tracks==null || Busy) return;
            try
            {
                LastExport=WriteTracks(Tracks,ExportRoot(),ShowForegroundVisuals && foregroundCues,
                    foregroundCues ? foregroundCues.CaptureRestingSources() : null);
                if (File.Exists(Path.Combine(LastExport, "study.json"))) recentLayeredExport = LastExport;
                Status="已导出到 Exports / "+Path.GetFileName(LastExport);
                Debug.Log("AffectRoute export: "+LastExport);
            }
            catch (Exception e) { ReportError(e); }
        }

        internal static string WriteTracks(AffectRouteTracks tracks,string directory,bool motionEnabled = true,
            LayeredStudy.RestingSource[] restingSources = null)
        {
            Directory.CreateDirectory(directory);
            string name=DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N").Substring(0,8);
            string final=Path.Combine(directory,name), temp=final+".writing";
            Directory.CreateDirectory(temp);
            try
            {
                WriteWav(Path.Combine(temp,"soundscape.wav"),tracks.Audio,tracks.Score.audioRate);
                WriteWav(Path.Combine(temp,"haptic.wav"),tracks.Vibration,tracks.Score.vibrationRate);
                File.WriteAllText(Path.Combine(temp,"route.json"),JsonUtility.ToJson(tracks.Score,true));
                var score = tracks.Score;
                if (score.modelVariant == LayeredRouteAudio.Variant && score.layeredForeground != null &&
                    score.layeredForeground.All(e => e.visualRms != null))
                    LayeredStudy.WriteRecord(temp, score, motionEnabled, restingSources);
                Directory.Move(temp,final);
                return final;
            }
            catch { foreach(string path in Directory.GetFiles(temp)) File.Delete(path); Directory.Delete(temp); throw; }
        }
        private static void WriteWav(string path,float[] samples,int rate)
        {
            using var file=new BinaryWriter(File.Create(path));
            file.Write(new[]{'R','I','F','F'}); file.Write(36+samples.Length*2);
            file.Write(new[]{'W','A','V','E','f','m','t',' '}); file.Write(16);
            file.Write((short)1); file.Write((short)1); file.Write(rate); file.Write(rate*2);
            file.Write((short)2); file.Write((short)16); file.Write(new[]{'d','a','t','a'}); file.Write(samples.Length*2);
            foreach(float sample in samples) file.Write((short)Mathf.RoundToInt(Mathf.Clamp(sample,-1,1)*32767));
        }

        // Batch rendering uses the same controls, audio upload, DSP clock and WAV writer as the interactive player.
        private IEnumerator RenderAndExport()
        {
            while (Busy) yield return null;
            if (!CanPlay || Tracks == null) { Debug.LogError("ROUTE_BATCH failed: " + Status); Application.Quit(31); yield break; }
            string[] args = Environment.GetCommandLineArgs();
            if (Array.IndexOf(args, "-route-verify-audio-reset") >= 0)
            {
                var oldClip = player.clip;
                if (!AudioSettings.Reset(AudioSettings.GetConfiguration()))
                { Debug.LogError("ROUTE_AUDIO_RESET rejected"); Application.Quit(37); yield break; }
                float until = Time.realtimeSinceStartup + 5;
                while (player.clip == oldClip && Time.realtimeSinceStartup < until) yield return null;
                if (!player.clip || player.clip == oldClip)
                { Debug.LogError("ROUTE_AUDIO_RESET did not rebuild the generated clip"); Application.Quit(37); yield break; }
                Debug.Log("ROUTE_AUDIO_RESET rebuilt generated clip");
            }
            var clip = new float[Tracks.Audio.Length];
            if (!player.clip.GetData(clip, 0) || !SameSamples(clip, Tracks.Audio) ||
                !Tracks.Vibration.Any(sample => Math.Abs(sample) > .001f))
            { Debug.LogError("ROUTE_BATCH incomplete audio or haptic output"); Application.Quit(32); yield break; }
            TogglePlayback();
            float deadline = Time.realtimeSinceStartup + 12;
            while (Progress * Tracks.Score.seconds < .25f && Playing && Time.realtimeSinceStartup < deadline) yield return null;
            if (!Playing || Progress * Tracks.Score.seconds < .25f)
            { Debug.LogError("ROUTE_BATCH playback clock failed"); Application.Quit(33); yield break; }
            if (Array.IndexOf(args, "-route-verify-playback") >= 0)
            {
                var score = Tracks.Score;
                float[] joins = score.windows.SelectMany(w => new[] {w.startSeconds, w.startSeconds + AffectRouteRenderer.BlockSeconds})
                    .Where(t => t > 0 && t < score.seconds).Distinct().OrderBy(t => t).ToArray();
                var output = new float[256];
                int crossed = 0;
                float peak = 0;
                deadline = Time.realtimeSinceStartup + score.seconds + 5;
                while (Playing && Time.realtimeSinceStartup < deadline)
                {
                    float clock = Progress * score.seconds;
                    float audioTime = player.timeSamples / (float)score.audioRate;
                    if (clock < score.seconds - .35f &&
                        (!player.isPlaying || buffering || Math.Abs(audioTime - (AudioSettings.dspTime - dspStart)) > .4f))
                    { Debug.LogError($"ROUTE_PLAYBACK interrupted dsp={clock} audio={audioTime}"); Application.Quit(35); yield break; }
                    while (crossed < joins.Length && audioTime >= joins[crossed]) crossed++;
                    AudioListener.GetOutputData(output, 0);
                    foreach (float sample in output) peak = Mathf.Max(peak, Mathf.Abs(sample));
                    yield return null;
                }
                if (Playing || Progress != 1 || crossed != joins.Length || peak < .00001f)
                { Debug.LogError($"ROUTE_PLAYBACK incomplete joins={crossed}/{joins.Length} peak={peak}"); Application.Quit(36); yield break; }
                Debug.Log($"ROUTE_PLAYBACK OK seconds={score.seconds} joins={crossed} listenerPeak={peak}");
            }
            StopOutput();
            Export();
            if (string.IsNullOrEmpty(LastExport)) { Debug.LogError("ROUTE_BATCH export failed"); Application.Quit(34); yield break; }
            Debug.Log($"ROUTE_BATCH OK model={ModelVariant} scene={ThemeId} visual={environment.ThemeId} windows={Tracks.ReadyWindows} export={LastExport}");
            Application.Quit(0);
        }
        private void ReportError(Exception e) { Status="错误 · "+e.Message; Debug.LogException(e); }
        private void OnEnable()
        {
            AudioSettings.OnAudioConfigurationChanged += OnAudioConfigurationChanged;
#if UNITY_EDITOR
            // References to Unity objects survive recompilation; tasks, delegates and the renderer do not.
            if (Application.isPlaying && view && !runtimeStarted) StartCoroutine(RebuildAfterScriptReload());
#endif
        }

#if UNITY_EDITOR
        private IEnumerator RebuildAfterScriptReload()
        {
            runtimeStarted = true;
            Application.onBeforeRender -= TrackHead;
            foregroundCues = null;
            if (panel) { panel.enabled = false; Destroy(panel); panel = null; }
            if (environment) { environment.gameObject.SetActive(false); Destroy(environment.gameObject); environment = null; }
            if (view) { view.gameObject.SetActive(false); Destroy(view.gameObject); view = null; }
            if (player)
            {
                player.Stop();
                if (player.clip) Destroy(player.clip);
                if (fullClipBeforeAudition) { Destroy(fullClipBeforeAudition); fullClipBeforeAudition = null; }
                player.enabled = false;
                Destroy(player);
                player = null;
            }
            AbandonGeneration();
            Tracks = null;
            Playing = false;
            Progress = 0;
            hasAudioSignal = buffering = haveOrigin = false;
            uploadedSamples = 0;
            outputs.Clear();
            yield return null; // Allow owned objects and the previous environment's RenderSettings to be released first.
            yield return Initialize(true);
        }
#endif
        private void OnAudioConfigurationChanged(bool deviceChanged) { Interlocked.Exchange(ref audioConfigurationChanged, 1); }
        private void OnDisable() { AudioSettings.OnAudioConfigurationChanged -= OnAudioConfigurationChanged; StopOutput(); }
        private void OnDestroy() { Application.onBeforeRender-=TrackHead; AbandonGeneration(); ClearTracks(); }

        private sealed class OutputProbe : IAffectWaveformOutput
        {
            internal int count, rate;
            internal double scheduled;
            internal bool stopped;
            public void Prepare(ReadOnlyMemory<float> waveform, int sampleRate) { count=waveform.Length; rate=sampleRate; }
            public void PlayScheduled(double time) { scheduled=time; stopped=false; }
            public void Stop() { stopped=true; }
        }

        private void CaptureStudio(string path,int width=1280,int height=800)
        {
            var target=RenderTexture.GetTemporary(width,height,24,RenderTextureFormat.ARGB32);
            var original=view.targetTexture;
            var previous=RenderTexture.active;
            var pixels=new Texture2D(width,height,TextureFormat.RGB24,false);
            try
            {
                Canvas.ForceUpdateCanvases();
                view.targetTexture=target;
                view.Render();
                RenderTexture.active=target;
                pixels.ReadPixels(new Rect(0,0,width,height),0,0);
                pixels.Apply();
                File.WriteAllBytes(path,pixels.EncodeToPNG());
            }
            finally
            {
                view.targetTexture=original; RenderTexture.active=previous;
                RenderTexture.ReleaseTemporary(target); Destroy(pixels);
            }
        }

        // Runs in an actual player to exercise both the renderer and the environment shader path.
        private IEnumerator ThemeSmokeTest()
        {
            float deadline=Time.realtimeSinceStartup+150;
            string root=ExportRoot();
            Directory.CreateDirectory(root);
            bool captureFrames=Array.IndexOf(Environment.GetCommandLineArgs(),"-route-capture-frames")>=0;
            float[] coastalAudio=null, coastalTouch=null;
            string[] coastalReferences=null;
            Draft.start=new Vector2(-.85f,.8f);
            Draft.end=new Vector2(.85f,-.65f);
            Draft.seconds=20; Draft.useVia=false;
            foreach(string id in new[]{"coast","forest"})
            {
                if(ThemeId==id) { Edited(); Generate(); }
                else SetTheme(id);
                while(Busy && Time.realtimeSinceStartup<deadline) yield return null;
                var tracks=Tracks;
                if(Busy || tracks==null || tracks.Score.themeId!=id || environment.ThemeId!=tracks.Score.environment ||
                    tracks.Score.windows.Any(w=>w==null || !soundTheme.Categories.Contains(w.sound)))
                { Debug.LogError("THEME_SMOKE theme metadata failed: "+id); Application.Quit(21); yield break; }
                var references=tracks.Score.windows.Select(w=>w.referenceId).ToArray();
                if(references.Any(string.IsNullOrWhiteSpace) || references[0]==references[references.Length-1])
                { Debug.LogError("THEME_SMOKE felt-VA references missing or endpoints identical"); Application.Quit(26); yield break; }
                if(id=="coast")
                {
                    coastalAudio=tracks.Audio; coastalTouch=tracks.Vibration; coastalReferences=references;
                }
                else
                {
                    if(!coastalReferences.SequenceEqual(references))
                    { Debug.LogError("THEME_SMOKE visual theme changed reference selection"); Application.Quit(27); yield break; }
                    if(SameSamples(coastalAudio,tracks.Audio) || SameSamples(coastalTouch,tracks.Vibration))
                    { Debug.LogError("THEME_SMOKE waveform variation failed"); Application.Quit(22); yield break; }
                    Debug.Log("THEME_SMOKE OK same VA reference sequence across themes; distinct sound and vibration tracks");
                }

                string folder=Path.Combine(root,id);
                Directory.CreateDirectory(folder);
                WriteTracks(tracks,folder);
                panel.SetImmersive(true);
                TogglePlayback();
                float lastTime=-1;
                bool capturedStart=false,capturedEnd=false,validated=false;
                int frame=0;
                string frames=Path.Combine(folder,"frames");
                if(captureFrames) Directory.CreateDirectory(frames);
                while(Playing && Time.realtimeSinceStartup<deadline)
                {
                    float seconds=Progress*tracks.Score.seconds;
                    // LateUpdate drives the shader from the same DSP clock. Compare its inputs with
                    // the published track samples at the timestamp actually sent to the shader.
                    if(environment.SceneSeconds>0 && seconds>1 && seconds<18)
                    {
                        float t=environment.SceneSeconds;
                        var va=tracks.Score.At(t/tracks.Score.seconds);
                        var rms=tracks.SceneEnvelopes(t);
                        var expected=new Vector4(va.x,(va.y+1)*.5f,rms.x,rms.y);
                        if((expected-environment.CurrentCue).magnitude>.012f || Math.Abs(t-seconds)>.5f)
                        { Debug.LogError("THEME_SMOKE visual clock/envelope mismatch "+id); Application.Quit(23); yield break; }
                        validated |= rms.x>.02f && rms.y>.02f && t>lastTime;
                        lastTime=t;
                    }
                    if(!capturedStart && seconds>=1.25f)
                    { CaptureStudio(Path.Combine(folder,"start.png")); capturedStart=true; }
                    if(!capturedEnd && seconds>=18.75f)
                    { CaptureStudio(Path.Combine(folder,"end.png")); capturedEnd=true; }
                    if(captureFrames)
                    {
                        // Sample the production visual mapping on an exact 12 fps grid for the preview movie.
                        int through=Math.Min((int)(seconds*12),(tracks.Score.seconds*12)-1);
                        while(frame<=through)
                        {
                            PresentScene(tracks.Score,tracks,frame/12d,true);
                            CaptureStudio(Path.Combine(frames,frame.ToString("D4")+".png"),768,480);
                            frame++;
                        }
                        PresentScene(tracks.Score,tracks,seconds,true);
                    }
                    yield return null;
                }
                while(captureFrames && frame<tracks.Score.seconds*12)
                {
                    PresentScene(tracks.Score,tracks,frame/12d,true);
                    CaptureStudio(Path.Combine(frames,frame.ToString("D4")+".png"),768,480);
                    frame++;
                }
                if(!validated || !capturedStart || !capturedEnd || Playing || Progress!=1)
                { Debug.LogError("THEME_SMOKE incomplete: "+id); Application.Quit(24); yield break; }
                panel.SetImmersive(false);
                Debug.Log("THEME_SMOKE OK "+id+" actual DSP, VA, both PCM envelopes, complete playback and views");
            }
            SetTheme("coast");
            while(Busy && Time.realtimeSinceStartup<deadline) yield return null;
            if(Busy || Tracks==null || !SameSamples(coastalAudio,Tracks.Audio) || !SameSamples(coastalTouch,Tracks.Vibration))
            { Debug.LogError("THEME_SMOKE switch-back reproduction failed"); Application.Quit(25); yield break; }
            Debug.Log("THEME_SMOKE OK theme switch-back reproducible");
            Application.Quit(0);
        }

        private IEnumerator SmokeTest()
        {
            float deadline=Time.realtimeSinceStartup+180;
            while(Busy && !CanPlay && Time.realtimeSinceStartup<deadline) yield return null;
            if(!Busy || !CanPlay) { Debug.LogError("AFFECT_ROUTE_SMOKE early audition unavailable"); Application.Quit(8); yield break; }
            int earlyWindows=Tracks.ReadyWindows;
            TogglePlayback();
            bool streamed=false;
            while(Busy && Time.realtimeSinceStartup<deadline)
            {
                streamed |= player.isPlaying && AudioSettings.dspTime>dspStart && Progress>0;
                yield return null;
            }
            if(!streamed || !Playing || Tracks==null) { Debug.LogError("AFFECT_ROUTE_SMOKE early audio failed"); Application.Quit(9); yield break; }
            var firstRoute=Tracks;
            // Confirm Unity received the complete PCM, including samples published during playback.
            var readback=new float[Tracks.Audio.Length];
            if(!player.clip.GetData(readback,0) || !SameSamples(readback,Tracks.Audio))
            { Debug.LogError("AFFECT_ROUTE_SMOKE clip upload mismatch"); Application.Quit(10); yield break; }
            Debug.Log("AFFECT_ROUTE_STREAM started after "+earlyWindows+" windows, rendered and played concurrently");
            TogglePlayback();
            Generate();
            while(Busy && Time.realtimeSinceStartup<deadline) yield return null;
            if(Tracks==null || !SameSamples(firstRoute.Audio,Tracks.Audio) || !SameSamples(firstRoute.Vibration,Tracks.Vibration))
            { Debug.LogError("AFFECT_ROUTE_SMOKE seed reproduction failed"); Application.Quit(2); yield break; }
            var probe=new OutputProbe(); outputs.Add(probe);
            TogglePlayback();
            yield return new WaitForSecondsRealtime(.9f);
            if(!Playing || Progress<=0 || !player.isPlaying || probe.count!=Tracks.Vibration.Length ||
                probe.rate!=Tracks.Score.vibrationRate || probe.scheduled!=dspStart || probe.stopped)
            { Debug.LogError("AFFECT_ROUTE_SMOKE clock/audio/output failed"); Application.Quit(3); yield break; }
            if (SystemInfo.graphicsDeviceType!=UnityEngine.Rendering.GraphicsDeviceType.Null)
            {
                Directory.CreateDirectory(ExportRoot());
                CaptureStudio(Path.Combine(ExportRoot(),"studio.png"));
            }
            Export();
            if(LastExport==null) { Application.Quit(4); yield break; }
            TogglePlayback();
            if(!probe.stopped) { Application.Quit(6); yield break; }
            outputs.Remove(probe);
            NewVariation();
            while(Busy && Time.realtimeSinceStartup<deadline) yield return null;
            if(Tracks==null || Tracks.Score.seed==firstRoute.Score.seed || SameSamples(firstRoute.Audio,Tracks.Audio) ||
                SameSamples(firstRoute.Vibration,Tracks.Vibration))
            { Debug.LogError("AFFECT_ROUTE_SMOKE new seed failed"); Application.Quit(11); yield break; }
            Draft.seconds=120; Edited(); Generate();
            while(Busy && Time.realtimeSinceStartup<deadline) yield return null;
            if(Tracks==null || Tracks.ReadyAudioSamples!=120*AffectRouteRenderer.AudioRate)
            { Debug.LogError("AFFECT_ROUTE_SMOKE long route incomplete"); Application.Quit(12); yield break; }
            var first=Tracks.Score.windows[0].vibration;
            (Draft.start,Draft.end)=(Draft.end,Draft.start);
            Draft.useVia=true; Draft.via=new Vector2(.2f,.1f); Draft.seconds=20;
            // Replace a pending request and ensure no cancelled writes reach the active tracks.
            Edited(); Generate();
            outputs.Add(probe);
            Edited(); Generate();
            while(Busy && Time.realtimeSinceStartup<deadline) yield return null;
            if(Tracks==null || Tracks.Score.windows.Length<3 || Tracks.Score.windows[0].vibration==first ||
                !Tracks.Score.useVia || Tracks.Audio.Length!=20*AffectRouteRenderer.AudioRate)
            { Debug.LogError("AFFECT_ROUTE_SMOKE reroute failed"); Application.Quit(5); yield break; }
            TogglePlayback();
            while(Playing && Time.realtimeSinceStartup<deadline) yield return null;
            if(!probe.stopped || Progress!=1 || Playing) { Application.Quit(7); yield break; }
            Debug.Log("AFFECT_ROUTE_SMOKE OK early audition, repeat/new seed, 20/60/120 s, cancellation, WAV export, reverse with waypoint, end-of-track, waveform sink scheduling");
            Application.Quit(0);
        }

        private static bool SameSamples(float[] a,float[] b)
        {
            if(a.Length!=b.Length) return false;
            for(int i=0;i<a.Length;i++) if(a[i]!=b[i]) return false;
            return true;
        }
    }
}
