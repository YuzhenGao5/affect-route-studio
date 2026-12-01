using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace SmaAudioSpace
{
    internal sealed class AffectRoutePanel : MonoBehaviour
    {
        const float Width = 1160, Height = 694;
        static readonly Rect Grid = new Rect(76, 207, 250, 250);
        static readonly Rect WaveBounds = new Rect(510, 166, 595, 154);
        static readonly Rect SceneTransportBounds = new Rect(317, 533, 526, 139);
        static readonly Color Ink = new Color32(29, 55, 49, 255);
        static readonly Color Muted = new Color32(74, 94, 85, 255);
        static readonly Color Surface = new Color32(246, 245, 237, 255);
        static readonly Color Paper = new Color32(255, 254, 247, 255);
        static readonly Color Tile = new Color32(225, 232, 220, 255);
        static readonly Color Recess = new Color32(29, 54, 53, 255);
        static readonly Color Mint = new Color32(28, 103, 91, 255);
        static readonly Color Gold = new Color32(153, 78, 41, 255);
        static readonly Color Violet = new Color32(94, 74, 122, 255);
        static readonly Color PaleText = new Color32(214, 229, 216, 255);
        enum Point { Start, End, Via }
        enum Inspection { Event, Reference, Library }

        sealed class Control
        {
            public Rect hit;
            public Image background;
            public Text text;
            public Action activate;
            public Func<bool> enabled, selected;
            public Color accent;
        }

        Camera viewer;
        AffectRouteStudio host;
        RectTransform panel, editorLayer, sceneLayer, layoutRoot, cursor;
        Font font;
        Point selected;
        readonly List<Control> controls = new List<Control>();
        Control play, scenePlay, themeSelector, modelSelector, generate, variation, foregroundMatch;
        Control editorForegroundVisuals, sceneForegroundVisuals;
        RectTransform eventInspector, windowInspector, libraryInspector, layeredSettings;
        Text sceneClock, sceneEvent, eventLaneLabel, listeningSite, foregroundLevel, foregroundCoverage;
        CanvasGroup sceneTransport;
        Vector2 lastScenePointer, previousLookPointer, desktopLook;
        bool turningView;
        Inspection inspection;
        int selectedBand = 2, libraryPage, libraryPageCount;
        float lastTransportUse;
        Image sceneEventStrip;
        Text startValue, endValue, viaValue, startMark, endMark, viaMark;
        Text status, clock, help, wavePlaceholder, seedValue;
        Text eventTitle, eventTime, eventTarget, eventRating, eventSource, eventCount;
        Text windowTarget, windowReference, windowSound, windowTouch, windowSource;
        readonly Text[] ticks = new Text[5];
        readonly Text[] eventCaptions = new Text[8];
        readonly Rect[] captionBounds = new Rect[8];
        readonly LayeredForegroundEvent[] captionEvents = new LayeredForegroundEvent[8];
        int captionCount;
        Control detailTab, libraryTab, audition, omission;
        readonly Control[] bandSelectors = new Control[5];
        readonly Text[] libraryEntries = new Text[6];
        Control previousLibraryPage, nextLibraryPage;
        Text bandContents, libraryRange, libraryPageNumber;
        LayeredForegroundEvent pinnedEvent, displayedEvent, lastOmitted;
        LayeredForegroundEvent[] lastForeground;
        LayeredForegroundEvent[] sortedEvents = Array.Empty<LayeredForegroundEvent>();
        RouteWindow shownWindow;
        AffectRoutePlot map, wave;
        AffectRouteTracks lastTracks;
        Vector2 lastStart, lastEnd, lastVia;
        int lastReadySamples = -1;
        float lastProgress = -1, nextFrame;
        float previousSize;
        bool lastUseVia, lastXR, held, dragging, dragEdited, ownsFont, immersive, returnHeld;
#if ENABLE_INPUT_SYSTEM
        InputAction trigger;
#endif

        public void Initialize(Camera camera, AffectRouteStudio studio)
        {
            viewer = camera;
            host = studio;
            font = Font.CreateDynamicFontFromOSFont(new[] { "Microsoft YaHei", "Noto Sans SC", "SimHei", "Arial" }, 24);
            ownsFont = font != null;
            if (font == null) font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            var board = new GameObject("Affect Route Studio | Route workstation", typeof(RectTransform), typeof(Canvas));
            panel = (RectTransform)board.transform;
            panel.SetParent(transform, false);
            panel.sizeDelta = new Vector2(Width, Height);
            panel.position = new Vector3(0, 1.49f, 1.84f);
            panel.rotation = Quaternion.identity;
            panel.localScale = Vector3.one * .00195f;
            var canvas = board.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.worldCamera = camera;
            var scaler = board.AddComponent<CanvasScaler>();
            scaler.dynamicPixelsPerUnit = 1.6f;

            var boardRect = new Rect(0, 0, Width, Height);
            editorLayer = Area("Route editor", boardRect, panel);
            sceneLayer = Area("Scene transport", boardRect, panel);
            layoutRoot = editorLayer;
            Box("Paper", boardRect, Surface);
            Box("Header", new Rect(0, 0, Width, 72), Recess);
            Label("音触路线工作台", 26, 8, 282, 56, 33, Paper, bold: true);
            Label("声音模式", 384, 15, 68, 42, 16, PaleText);
            modelSelector = Button("声音模型", 459, 14, 197, 43, host.NextModel, CanEdit);
            Label("主题", 675, 16, 45, 40, 16, PaleText);
            themeSelector = Button("切换主题", 724, 14, 165, 43, NextTheme,
                () => CanEdit() && host.ThemeIds.Length > 1);
            Button("进入场景", 954, 13, 178, 45, () => SetImmersive(true), () => true, () => true, Mint);

            Box("Mapping column", new Rect(24, 90, 334, 474), Paper);
            Box("Mapping keyline", new Rect(24, 90, 334, 3), Mint);
            Label("情绪路线", 40, 99, 160, 37, 26, Ink, bold: true);
            Label("V / A", 238, 100, 103, 35, 18, Muted, TextAnchor.MiddleRight);
            Button("A 起点", 40, 143, 72, 35, () => selected = Point.Start, CanEdit,
                () => selected == Point.Start, Gold);
            Button("B 终点", 117, 143, 72, 35, () => selected = Point.End, CanEdit,
                () => selected == Point.End, Mint);
            Button("途经点", 194, 143, 78, 35, SelectVia, CanEdit, () => selected == Point.Via, Mint);
            Button("移除", 277, 143, 64, 35, RemoveVia, () => CanEdit() && host.Draft.useVia);
            Label("唤醒 A", 40, 182, 105, 24, 16, Muted);
            Box("VA grid ground", Grid, new Color32(237, 241, 231, 255));
            map = Area<AffectRoutePlot>("Valence-arousal route", Grid);
            map.raycastTarget = false;
            Label("+1", 38, 203, 31, 24, 16, Muted, TextAnchor.MiddleRight);
            Label("0", 38, 319, 31, 24, 16, Muted, TextAnchor.MiddleRight);
            Label("−1", 38, 437, 31, 24, 16, Muted, TextAnchor.MiddleRight);
            Label("−1", 74, 458, 43, 27, 16, Muted);
            Label("效价 V", 138, 458, 123, 27, 16, Muted, TextAnchor.MiddleCenter);
            Label("+1", 281, 458, 43, 27, 16, Muted, TextAnchor.MiddleRight);
            startMark = Label("A", 0, 0, 22, 23, 17, Gold, TextAnchor.MiddleCenter, true);
            endMark = Label("B", 0, 0, 22, 23, 17, Mint, TextAnchor.MiddleCenter, true);
            viaMark = Label("M", 0, 0, 22, 23, 17, Ink, TextAnchor.MiddleCenter, true);
            Box("Endpoint rule", new Rect(40, 491, 301, 1), Tile);
            startValue = Label("", 40, 495, 301, 27, 17, Gold);
            endValue = Label("", 40, 526, 301, 27, 17, Mint);
            viaValue = Label("", 40, 526, 301, 27, 17, Muted);

            Label("生成轨道", 382, 92, 204, 43, 27, Ink, bold: true);
            clock = Label("", 530, 97, 143, 35, 18, Muted);
            Label("各轨峰值归一", 668, 97, 112, 35, 15, Muted);
            Label("时长", 794, 97, 49, 35, 17, Muted);
            int[] durations = {20, 60, 120};
            for (int i = 0; i < durations.Length; i++)
            {
                int seconds = durations[i];
                Button(seconds + " 秒", 846 + i * 95, 95, 90, 36, () => SetDuration(seconds),
                    CanEdit, () => host.Draft.seconds == seconds, Mint);
            }
            Box("Track ground", new Rect(382, 142, 750, 193), Recess);
            Label("声音", 401, 174, 94, 29, 18, new Color32(155,234,215,255));
            Label("震动", 401, 199, 94, 29, 18, new Color32(249,205,143,255));
            eventLaneLabel = Label("前景声段", 401, 248, 100, 29, 17, AffectRoutePlot.EventColor);
            Label("局部震动", 401, 283, 100, 27, 16, new Color32(249,205,143,255));
            Label("125 ms", 401, 306, 96, 23, 15, PaleText);
            wave = Area<AffectRoutePlot>("Output tracks and foreground events", WaveBounds);
            wave.waveform = true;
            wave.raycastTarget = false;
            for (int i = 0; i < eventCaptions.Length; i++)
            {
                eventCaptions[i] = Label("", 0, 0, 120, 22, 15, PaleText, TextAnchor.MiddleCenter);
                eventCaptions[i].name = $"Timeline source {i + 1}";
                eventCaptions[i].gameObject.SetActive(false);
            }
            for (int i = 0; i < ticks.Length; i++)
            {
                var align = i == 0 ? TextAnchor.MiddleLeft : i == 4 ? TextAnchor.MiddleRight : TextAnchor.MiddleCenter;
                int x = Mathf.RoundToInt(WaveBounds.x + i * WaveBounds.width / 4) - (i == 0 ? 0 : i == 4 ? 64 : 32);
                ticks[i] = Label("", x, 143, 64, 25, 15, PaleText, align);
            }
            wavePlaceholder = Label("", 550, 201, 516, 36, 20, Paper, TextAnchor.MiddleCenter);

            Box("Inspector", new Rect(382, 346, 750, 142), Paper);
            Box("Inspector rule", new Rect(382, 346, 750, 2), Tile);
            detailTab = Button("参考窗", 1019, 357, 98, 30,
                () => inspection = inspection == Inspection.Reference ? Inspection.Event : Inspection.Reference, () => true);
            libraryTab = Button("效价分库", 909, 357, 101, 30, () => {
                if (inspection == Inspection.Library) inspection = Inspection.Event;
                else {
                    selectedBand = Mathf.Clamp(displayedEvent?.targetValenceBand ?? 2, 0, 4);
                    libraryPage = 0;
                    inspection = Inspection.Library;
                }
            }, () => true);
            eventInspector = Area("Foreground source inspector", boardRect, editorLayer);
            layoutRoot = eventInspector;
            Label("声段依据", 399, 354, 128, 30, 19, Ink, bold: true);
            eventCount = Label("", 536, 354, 249, 30, 16, Muted);
            eventTitle = LimitedLabel("Foreground recording name", 399, 388, 224, 33, 23, Ink);
            eventTitle.fontStyle = FontStyle.Bold;
            eventTime = Label("", 399, 421, 226, 27, 16, Muted);
            eventSource = LimitedLabel("Source dataset and clip ID", 399, 451, 497, 24, 16, Muted);
            Label("路线目标 V", 639, 388, 128, 25, 16, Muted);
            Label("素材听者评分 V", 771, 388, 129, 25, 16, Muted);
            eventTarget = Label("", 639, 413, 126, 34, 24, Ink, bold: true);
            eventRating = Label("", 771, 413, 129, 34, 24, Violet, bold: true);
            Button("上一段", 909, 391, 101, 35, () => StepEvent(-1), CanStepEvent);
            Button("下一段", 1016, 391, 101, 35, () => StepEvent(1), CanStepEvent);
            audition = Button("试听此声段", 908, 435, 109, 37, Audition, () => displayedEvent != null && !host.Busy && host.CanPlay || host.Auditioning,
                () => true, Violet);
            omission = Button("移除此声", 1022, 435, 95, 37, ToggleOmission,
                () => !host.Busy && !host.Playing && (host.HasEventOmission || (host.CanOmitEvent && displayedEvent != null)));
            layoutRoot = editorLayer;
            windowInspector = Area("Reference window inspector", boardRect, editorLayer);
            layoutRoot = windowInspector;
            Label("当前参考窗", 399, 354, 216, 30, 19, Ink, bold: true);
            string[] names = {"路线目标 V / A", "参考评分 V / A", "声音估计 V / A", "触觉锚点评分 V / A"};
            Text[] values = new Text[4];
            for (int i = 0; i < names.Length; i++)
            {
                int x = 399 + i * 181;
                Label(names[i], x, 392, 177, 25, 17, Muted);
                values[i] = Label("—", x, 417, 177, 34, 21, Ink, bold: true);
            }
            windowTarget = values[0]; windowReference = values[1]; windowSound = values[2]; windowTouch = values[3];
            windowSource = LimitedLabel("Window source", 399, 451, 711, 26, 16, Muted);
            layoutRoot = editorLayer;
            libraryInspector = Area("Site valence libraries", boardRect, editorLayer);
            layoutRoot = libraryInspector;
            Label("当地效价分库", 399, 354, 145, 30, 19, Ink, bold: true);
            libraryRange = Label("", 545, 354, 150, 30, 16, Muted);
            previousLibraryPage = Button("上页", 700, 357, 56, 30, () => libraryPage--, () => libraryPage > 0);
            libraryPageNumber = Label("", 757, 357, 70, 30, 16, Muted, TextAnchor.MiddleCenter);
            nextLibraryPage = Button("下页", 828, 357, 56, 30, () => libraryPage++, () => libraryPage + 1 < libraryPageCount);
            for (int i = 0; i < bandSelectors.Length; i++)
            {
                int band = i;
                bandSelectors[i] = Button(BandNames[i], 399 + i * 145, 393, 137, 34,
                    () => { selectedBand = band; libraryPage = 0; }, () => true, () => selectedBand == band, Violet);
            }
            bandContents = Label("", 399, 431, 712, 50, 16, Ink);
            for (int i = 0; i < libraryEntries.Length; i++)
                libraryEntries[i] = LimitedLabel($"Library recording {i + 1}", 399 + i % 3 * 242, 430 + i / 3 * 25, 235, 24, 16, Ink);
            layoutRoot = editorLayer;
            layeredSettings = Area("Foreground settings", boardRect, editorLayer);
            layoutRoot = layeredSettings;
            Label("前景占时", 382, 501, 78, 39, 17, Ink, bold: true);
            AddForegroundDensityButton("关", 462, 42, LayeredForegroundDensity.Off);
            AddForegroundDensityButton("15%", 508, 55, LayeredForegroundDensity.Sparse);
            AddForegroundDensityButton("33%", 567, 55, LayeredForegroundDensity.Standard);
            AddForegroundDensityButton("50%", 626, 55, LayeredForegroundDensity.Dense);
            Label("前景音量", 694, 501, 70, 39, 16, Ink);
            Button("−", 766, 503, 34, 36, () => host.SetForegroundLevel(host.Draft.layeredForegroundLevelDb - 3f),
                () => CanAdjustForeground() && host.Draft.layeredForegroundLevelDb > AffectRouteScore.MinForegroundLevelDb);
            foregroundLevel = Label("", 801, 503, 60, 36, 17, Ink, TextAnchor.MiddleCenter);
            Button("+", 862, 503, 34, 36, () => host.SetForegroundLevel(host.Draft.layeredForegroundLevelDb + 3f),
                () => CanAdjustForeground() && host.Draft.layeredForegroundLevelDb < AffectRouteScore.MaxForegroundLevelDb);
            foregroundMatch = Button("背景匹配", 906, 503, 105, 36, host.ToggleLayeredForegroundMatch,
                () => CanEdit() && host.ForegroundDensity != LayeredForegroundDensity.Off, () => host.Draft.layeredMatchForegroundToBed);
            editorForegroundVisuals = ForegroundVisualButton(1016, 503, 116);
            listeningSite = LimitedLabel("Listening site and recording", 382, 542, 377, 31, 16, Muted);
            foregroundCoverage = LimitedLabel("Rendered foreground coverage", 766, 542, 366, 31, 16, Ink);
            foregroundCoverage.alignment = TextAnchor.MiddleRight;
            layoutRoot = editorLayer;

            Box("Transport rule", new Rect(24, 577, 1108, 2), Tile);
            Label("生成种子", 24, 587, 157, 22, 16, Muted);
            seedValue = Label("", 24, 611, 163, 29, 21, Ink, bold: true);
            generate = Button("同种子生成", 198, 593, 155, 46, () => {
                if (host.Busy) host.CancelRender(); else host.Generate();
            }, () => !host.Playing, () => true, Mint);
            variation = Button("新种子生成", 361, 593, 153, 46, host.NewVariation, CanEdit);
            play = Button("播放全程", 555, 593, 167, 46, host.TogglePlayback, CanPlay, () => true, Ink);
            Button("导出 WAV", 779, 593, 145, 46, host.Export, () => !host.Busy && host.Tracks != null);
            Button("载入上次实录", 932, 593, 200, 46, () => host.RestoreLastExport(), () => !host.Busy && !host.Playing && host.CanRestoreExport);
            status = LimitedLabel("Render status", 24, 648, 658, 36, 17, Muted);
            help = LimitedLabel("Editing help", 687, 648, 445, 36, 16, Muted);
            help.alignment = TextAnchor.MiddleRight;

            layoutRoot = sceneLayer;
            sceneTransport = sceneLayer.gameObject.AddComponent<CanvasGroup>();
            Box("Playback strip", new Rect(329, 597, 502, 63), Recess);
            sceneEventStrip = Box("Foreground event strip", new Rect(329, 550, 502, 47), Recess);
            sceneEvent = LimitedLabel("Scene foreground event", 343, 555, 304, 36, 17, Paper);
            sceneForegroundVisuals = ForegroundVisualButton(653, 555, 163);
            sceneClock = Label("", 341, 602, 177, 51, 17, Paper, TextAnchor.MiddleCenter);
            scenePlay = Button("播放", 525, 607, 117, 40, host.TogglePlayback, CanPlay);
            Button("返回编辑", 653, 607, 163, 40, () => SetImmersive(false), () => true, () => true, Mint);
            sceneLayer.gameObject.SetActive(false);

            cursor = Area("Gaze reticle", new Rect(0, 0, 14, 14), panel);
            cursor.gameObject.SetActive(false);
            CursorBar("Vertical", 5, 0, 4, 14);
            CursorBar("Horizontal", 0, 5, 14, 4);
#if ENABLE_INPUT_SYSTEM
            trigger = new InputAction("Confirm affect route point", InputActionType.Button,
                binding: "<XRController>/triggerPressed");
            trigger.AddBinding("<XRController>/trigger");
            trigger.Enable();
#endif
            Refresh(true, null, XRSettings.isDeviceActive);
        }

        void NextTheme()
        {
            var ids = host.ThemeIds;
            if (ids.Length < 2) return;
            int next = (Array.IndexOf(ids, host.ThemeId) + 1) % ids.Length;
            host.SetTheme(ids[next]);
        }

        public void SetImmersive(bool active)
        {
            if (immersive == active) return;
            immersive = active;
            turningView = false;
            desktopLook = Vector2.zero;
            if (!XRSettings.isDeviceActive) viewer.transform.localRotation = Quaternion.identity;
            sceneTransport.alpha = 1;
            lastTransportUse = Time.unscaledTime;
            dragging = false;
            editorLayer.gameObject.SetActive(!active);
            sceneLayer.gameObject.SetActive(active);
            cursor.gameObject.SetActive(false);
            Refresh(true, null, XRSettings.isDeviceActive);
        }

        bool CanEdit() => !host.Busy && !host.Playing;
        bool CanPlay() => host.Playing || host.CanPlay;
        bool CanAdjustForeground() => CanEdit() && host.ForegroundDensity != LayeredForegroundDensity.Off;

        Control ForegroundVisualButton(int x, int y, int width)
        {
            return Button("声源动作", x, y, width, 36, host.ToggleForegroundVisuals,
                () => true, () => host.ShowForegroundVisuals, Mint);
        }

        Text LimitedLabel(string name, int x, int y, int width, int height, int size, Color color)
        {
            Text label = Label("", x, y, width, height, size, color);
            label.name = name;
            label.horizontalOverflow = HorizontalWrapMode.Wrap;
            label.resizeTextForBestFit = true;
            label.resizeTextMinSize = 13;
            label.resizeTextMaxSize = size;
            return label;
        }

        bool CanStepEvent() => sortedEvents.Length > 1 ||
            sortedEvents.Length == 1 && displayedEvent != sortedEvents[0];

        void StepEvent(int direction)
        {
            if (sortedEvents.Length == 0) return;
            int i = Array.IndexOf(sortedEvents, displayedEvent);
            if (i < 0 && displayedEvent != null)
            {
                int next = Array.FindIndex(sortedEvents,
                    e => ForegroundCuePlayer.StartOf(e) >= ForegroundCuePlayer.StartOf(displayedEvent));
                if (next < 0) next = sortedEvents.Length;
                i = direction > 0 ? next - 1 : next;
            }
            pinnedEvent = sortedEvents[(i + direction + sortedEvents.Length) % sortedEvents.Length];
        }

        void Audition()
        {
            if (host.Auditioning) host.TogglePlayback();
            else if (displayedEvent != null) host.AuditionEvent(displayedEvent);
        }

        void ToggleOmission()
        {
            if (host.HasEventOmission) host.UndoEventOmission();
            else if (displayedEvent != null) host.OmitEvent(displayedEvent);
        }

        void AddForegroundDensityButton(string title, int x, int width, LayeredForegroundDensity density)
        {
            Button(title, x, 503, width, 36,
                () => host.SetForegroundDensity(density), CanEdit, () => host.ForegroundDensity == density);
        }

        void GenerateEditedRoute()
        {
            if (host.ModelVariant == LayeredRouteAudio.Variant) host.Generate();
        }

        void SetDuration(int seconds)
        {
            if (host.Draft.seconds == seconds) return;
            host.Draft.seconds = seconds;
            host.Edited();
            GenerateEditedRoute();
        }

        void SelectVia()
        {
            selected = Point.Via;
            if (host.Draft.useVia) return;
            host.Draft.via = (host.Draft.start + host.Draft.end) * .5f;
            host.Draft.useVia = true;
            host.Edited();
            GenerateEditedRoute();
        }

        void RemoveVia()
        {
            host.Draft.useVia = false;
            if (selected == Point.Via) selected = Point.End;
            host.Edited();
            GenerateEditedRoute();
        }

        void PlacePoint(Vector2 pixel)
        {
            var xy = new Vector2(Mathf.Clamp((pixel.x - Grid.x) * 2 / Grid.width - 1, -1, 1),
                Mathf.Clamp(1 - (pixel.y - Grid.y) * 2 / Grid.height, -1, 1));
            xy.x = Mathf.Round(xy.x * 100) / 100;
            xy.y = Mathf.Round(xy.y * 100) / 100;
            var d = host.Draft;
            Vector2 current = selected == Point.Start ? d.start : selected == Point.End ? d.end : d.via;
            if (xy == current) return;
            if (selected == Point.Start) d.start = xy;
            else if (selected == Point.End) d.end = xy;
            else d.via = xy;
            host.Edited();
            dragEdited = true;
        }

        static bool DevicePress(XRNode hand)
        {
            var device = InputDevices.GetDeviceAtXRNode(hand);
            return device.TryGetFeatureValue(UnityEngine.XR.CommonUsages.triggerButton, out bool pressed) && pressed ||
                   device.TryGetFeatureValue(UnityEngine.XR.CommonUsages.trigger, out float amount) && amount > .65f;
        }

        static bool DeviceReturn(XRNode hand)
        {
            var device = InputDevices.GetDeviceAtXRNode(hand);
            return device.TryGetFeatureValue(UnityEngine.XR.CommonUsages.secondaryButton, out bool secondary) && secondary ||
                   device.TryGetFeatureValue(UnityEngine.XR.CommonUsages.menuButton, out bool menu) && menu;
        }

        void Update()
        {
            if (!host || !panel || !sceneTransport || controls.Count == 0) return;
            bool xr = XRSettings.isDeviceActive;
            bool back = xr && (DeviceReturn(XRNode.LeftHand) || DeviceReturn(XRNode.RightHand));
#if ENABLE_INPUT_SYSTEM
            back |= Keyboard.current?.escapeKey.isPressed == true;
#else
            back |= Input.GetKey(KeyCode.Escape);
#endif
            if (immersive && !xr)
            {
#if ENABLE_INPUT_SYSTEM
                var lookMouse = Mouse.current;
                bool look = lookMouse != null && lookMouse.rightButton.isPressed;
                Vector2 pointer = lookMouse == null ? Vector2.zero : lookMouse.position.ReadValue();
#else
                bool look = Input.GetMouseButton(1);
                Vector2 pointer = Input.mousePosition;
#endif
                if (look && turningView)
                {
                    Vector2 delta = (pointer - previousLookPointer) * (viewer.fieldOfView / Mathf.Max(1, Screen.height));
                    desktopLook.x = Mathf.Repeat(desktopLook.x + delta.x, 360);
                    desktopLook.y = Mathf.Clamp(desktopLook.y - delta.y, -75, 75);
                    viewer.transform.localRotation = Quaternion.Euler(desktopLook.y, desktopLook.x, 0);
                }
                previousLookPointer = pointer;
                turningView = look && Application.isFocused;
            }
            if (immersive && back && !returnHeld) SetImmersive(false);
            returnHeld = back;
            // Keep a stable physical VR size, and fit the desktop instrument to the spectator window.
            float size = .00182f;
            if (!xr)
            {
                float visibleHeight = 2 * 1.84f * Mathf.Tan(viewer.fieldOfView * Mathf.Deg2Rad * .5f);
                size = Mathf.Min(visibleHeight * .92f / Height, visibleHeight * viewer.aspect * .94f / Width);
            }
            if (!Mathf.Approximately(size, previousSize))
            {
                panel.localScale = Vector3.one * size;
                previousSize = size;
            }
            Ray ray;
            bool down;
            if (xr)
            {
                ray = new Ray(viewer.transform.position, viewer.transform.forward);
                down = DevicePress(XRNode.LeftHand) || DevicePress(XRNode.RightHand);
#if ENABLE_INPUT_SYSTEM
                down |= trigger?.IsPressed() == true;
#endif
            }
            else
            {
#if ENABLE_INPUT_SYSTEM
                var mouse = Mouse.current;
                ray = mouse == null ? new Ray(viewer.transform.position, -viewer.transform.forward)
                                    : viewer.ScreenPointToRay(mouse.position.ReadValue());
                down = mouse != null && mouse.leftButton.isPressed;
                var touch = Touchscreen.current?.primaryTouch;
                if (touch != null && touch.press.isPressed)
                {
                    ray = viewer.ScreenPointToRay(touch.position.ReadValue());
                    down = true;
                }
#else
                ray = viewer.ScreenPointToRay(Input.mousePosition);
                down = Input.GetMouseButton(0);
#endif
            }

            bool hit = new Plane(panel.forward, panel.position).Raycast(ray, out float distance);
            Vector2 pixel = Vector2.zero;
            if (hit)
            {
                Vector3 local = panel.InverseTransformPoint(ray.GetPoint(distance));
                pixel = new Vector2(local.x + Width * .5f, Height * .5f - local.y);
                hit = pixel.x >= 0 && pixel.x <= Width && pixel.y >= 0 && pixel.y <= Height;
            }
            if (immersive)
            {
                // The transport stays reachable in its original location when a listener looks back down.
                bool nearTransport = hit && SceneTransportBounds.Contains(pixel);
                bool moved = (pixel - lastScenePointer).sqrMagnitude > 1;
                lastScenePointer = pixel;
                if (!host.Playing || (nearTransport && (xr || moved || down)))
                    lastTransportUse = Time.unscaledTime;
                float target = Time.unscaledTime - lastTransportUse < 2.6f ? 1f : 0f;
                sceneTransport.alpha = Mathf.MoveTowards(sceneTransport.alpha, target,
                    Time.unscaledDeltaTime * (target > 0 ? 8f : 2f));
            }
            bool clicked = down && !held;
            Control hovered = null;
            if (hit)
                for (int i = 0; i < controls.Count; i++)
                    if (controls[i].background.isActiveAndEnabled && controls[i].hit.Contains(pixel))
                    { hovered = controls[i]; break; }
            bool showCursor = xr && hit && (!immersive || hovered != null);
            cursor.gameObject.SetActive(showCursor);
            if (showCursor) cursor.anchoredPosition = new Vector2(pixel.x - 7, -pixel.y + 7);
            if (clicked && hovered != null && hovered.enabled()) hovered.activate();
            if (clicked) dragging = !immersive && hovered == null && hit && Grid.Contains(pixel) && CanEdit();
            if (dragging && down && hit && CanEdit() && (clicked || !xr))
                PlacePoint(pixel);
            if (!down && dragging)
            {
                dragging = false;
                if (dragEdited) GenerateEditedRoute();
                dragEdited = false;
            }
            held = down;
            LayeredForegroundEvent inspected = null;
            if (hit && !immersive && WaveBounds.Contains(pixel))
            {
                for (int i = 0; i < captionCount; i++)
                    if (captionBounds[i].Contains(pixel)) { inspected = captionEvents[i]; break; }
                if (inspected == null)
                    inspected = wave.EventAt((pixel.x - WaveBounds.x) / WaveBounds.width,
                        1f - (pixel.y - WaveBounds.y) / WaveBounds.height);
            }
            if (clicked && inspected != null)
            {
                pinnedEvent = inspected;
                inspection = Inspection.Event;
            }
            if (clicked || (pinnedEvent == null && inspected != null && inspected != displayedEvent) || Time.unscaledTime >= nextFrame)
            {
                Refresh(false, hovered, xr, inspected);
                nextFrame = Time.unscaledTime + 1f / 15;
            }
        }

        void Refresh(bool force, Control hovered, bool xr, LayeredForegroundEvent preview = null)
        {
            var d = host.Draft;
            var tracks = host.Tracks;
            int ready = tracks?.ReadyVibrationSamples ?? 0;
            float fraction = Mathf.Clamp01(host.Progress);
            bool layered = host.ModelVariant == LayeredRouteAudio.Variant;
            var events = layered && ready > 0 ? tracks.Score.layeredForeground : null;
            var omitted = layered ? host.OmittedEvent : null;
            bool dataChanged = wave.showForeground != layered || lastForeground != events || lastTracks != tracks || omitted != lastOmitted;
            if (dataChanged)
            {
                libraryPage = 0;
                lastForeground = events;
                sortedEvents = events == null ? Array.Empty<LayeredForegroundEvent>() :
                    events.Where(e => e != null).OrderBy(ForegroundCuePlayer.StartOf).ToArray();
                // Undo returns the original event objects; a new render always gets fresh objects.
                pinnedEvent = omitted ?? (lastOmitted != null && Array.IndexOf(sortedEvents, lastOmitted) >= 0 ? lastOmitted : null);
                lastOmitted = omitted;
                preview = null;
            }
            bool geometryChanged = force || lastStart != d.start || lastEnd != d.end ||
                lastVia != d.via || lastUseVia != d.useVia;
            bool playheadMoved = force || !Mathf.Approximately(fraction, lastProgress);
            if (geometryChanged || playheadMoved)
            {
                map.route = d;
                map.progress = fraction;
                map.Redraw();
            }
            if (geometryChanged)
            {
                PlaceTag(startMark, d.start, false);
                PlaceTag(endMark, d.end, true);
                PlaceTag(viaMark, d.via, true);
                viaMark.gameObject.SetActive(d.useVia);
            }
            var activeEvent = pinnedEvent ?? preview;
            if (activeEvent == null && sortedEvents.Length > 0)
            {
                activeEvent = sortedEvents[0];
                if (host.Playing)
                {
                    float now = fraction * d.seconds;
                    foreach (var e in sortedEvents)
                    {
                        activeEvent = e;
                        if (ForegroundCuePlayer.EndOf(e, d.seconds) >= now) break;
                    }
                }
            }
            bool selectionChanged = displayedEvent != activeEvent;
            displayedEvent = activeEvent;
            if (force || dataChanged || ready != lastReadySamples || playheadMoved || selectionChanged)
            {
                wave.foregroundEvents = sortedEvents;
                wave.inspectedEvent = displayedEvent;
                wave.omittedEvent = omitted;
                wave.showForeground = layered;
                wave.audioSamples = tracks?.Audio;
                wave.readyAudio = tracks?.ReadyAudioSamples ?? 0;
                wave.samples = tracks?.Vibration;
                wave.rate = tracks?.Score.vibrationRate ?? 0;
                wave.readySamples = ready;
                wave.progress = fraction;
                wave.Redraw();
            }
            if (force || dataChanged || selectionChanged)
                LayoutEventCaptions();
            if (selected == Point.Via && !d.useVia) selected = Point.Start;
            SetText(startValue, "A  起点       V " + Signed(d.start.x) + "      A " + Signed(d.start.y));
            bool editingVia = selected == Point.Via && d.useVia;
            endValue.gameObject.SetActive(!editingVia);
            viaValue.gameObject.SetActive(editingVia);
            SetText(endValue, "B  终点       V " + Signed(d.end.x) + "      A " + Signed(d.end.y));
            SetText(viaValue, "M  途经       V " + Signed(d.via.x) + "      A " + Signed(d.via.y));
            if (force || xr != lastXR || dataChanged)
                SetText(help, xr ? "注视坐标或声段，扣扳机选择" : layered ? "松开坐标后重算路线，点选前景条查看声段" : "选择起点或终点，拖动坐标编辑路线");
            int elapsed = host.Busy && !host.EditingForeground && !host.Playing && wave.rate > 0 ? ready / wave.rate :
                Mathf.FloorToInt(fraction * d.seconds);
            string time = $"{elapsed} / {d.seconds} 秒";
            SetText(clock, time);
            for (int i = 0; i < ticks.Length; i++) SetText(ticks[i], $"{i * d.seconds / 4f:0.#} s");
            string theme = host.ThemeLabel(host.ThemeId);
            SetText(modelSelector.text, host.ModelLabel + "  ›");
            SetText(themeSelector.text, theme + "  ›");
            SetText(generate.text, host.Busy ? "取消生成" : "同种子生成");
            SetText(variation.text, layered && tracks?.Score.layeredSiteBoundBeds == true ? "换地点与种子" :
                host.ModelVariant == "solo" ? "换声源生成" : "新种子生成");
            SetText(seedValue, host.Seed.ToString());
            string transport = host.Playing ? "停止播放" : host.Busy ? "试听全程" : "播放全程";
            SetText(play.text, transport); SetText(scenePlay.text, transport);
            string place = layered && ready > 0 ? tracks.Score.layeredSiteName : null;
            SetText(sceneClock, (string.IsNullOrEmpty(place) ? theme : place) + "\n" + time);
            SetText(status, host.Status ?? "");
            var coverage = layered && ready > 0 ? tracks.Score.layeredForegroundCoverage : null;
            var pools = coverage?.siteValencePools;
            bool hasPools = pools != null && pools.Length == bandSelectors.Length;
            bool inspectLibrary = hasPools && inspection == Inspection.Library;
            bool inspectEvents = layered && inspection != Inspection.Reference && !inspectLibrary;
            eventInspector.gameObject.SetActive(inspectEvents);
            windowInspector.gameObject.SetActive(!inspectEvents && !inspectLibrary);
            libraryInspector.gameObject.SetActive(inspectLibrary);
            SetControlVisible(detailTab, layered);
            SetText(detailTab.text, inspection == Inspection.Reference ? "看声段" : "看参考窗");
            SetControlVisible(libraryTab, hasPools);
            SetText(libraryTab.text, inspectLibrary ? "看声段" : "效价分库");
            if (inspectLibrary)
            {
                for (int i = 0; i < pools.Length; i++)
                    SetText(bandSelectors[i].text, $"{BandNames[i]}  {pools[i]?.sourceIds?.Length ?? 0} 条");
                var pool = pools[selectedBand];
                var ids = pool?.sourceIds ?? Array.Empty<string>();
                libraryPageCount = (ids.Length + libraryEntries.Length - 1) / libraryEntries.Length;
                libraryPage = Mathf.Clamp(libraryPage, 0, Mathf.Max(0, libraryPageCount - 1));
                SetText(libraryRange, $"V ∈ {BandRanges[selectedBand]}");
                SetControlVisible(previousLibraryPage, libraryPageCount > 1);
                SetControlVisible(nextLibraryPage, libraryPageCount > 1);
                SetText(libraryPageNumber, libraryPageCount > 1 ? $"{libraryPage + 1} / {libraryPageCount}" : "");
                SetText(bandContents, ids.Length == 0 ? "此地点没有该区间的评分录音" : "");
                for (int i = 0; i < libraryEntries.Length; i++)
                {
                    int item = libraryPage * libraryEntries.Length + i;
                    string name = "";
                    if (item < ids.Length)
                    {
                        string label = pool.sourceLabels != null && item < pool.sourceLabels.Length ? pool.sourceLabels[item] : null;
                        if (string.IsNullOrEmpty(label)) label = ForegroundCueShapes.Label(ids[item]);
                        name = label == ids[item] ? label : $"{label} · {ids[item]}";
                    }
                    SetText(libraryEntries[i], name);
                }
            }
            layeredSettings.gameObject.SetActive(layered);
            eventLaneLabel.gameObject.SetActive(layered);
            SetControlVisible(sceneForegroundVisuals, layered);
            sceneEvent.gameObject.SetActive(layered);
            sceneEventStrip.gameObject.SetActive(layered);
            if (layered)
            {
                string recording = tracks?.Score.layeredBedName;
                if (string.IsNullOrEmpty(recording)) recording = tracks?.Score.layeredBed;
                SetText(listeningSite, ready > 0 ? $"{(string.IsNullOrEmpty(place) ? theme : place)}  ·  {recording}" : "");
                SetText(foregroundLevel, $"{d.layeredForegroundLevelDb:+0.#;-0.#;0} dB");
                string coverageSummary = "";
                if (coverage != null)
                {
                    if (tracks.Score.trackRendering == LayeredRouteAudio.Version ||
                        tracks.Score.trackRendering == "arousal-valence-layered-v16" ||
                        tracks.Score.trackRendering == "arousal-valence-layered-v17")
                    {
                        coverageSummary = $"实际前景 {coverage.actualSeconds:0.0} 秒（{coverage.actualFraction * 100:0.#}%）";
                        if (coverage.approximateCount > 0) coverageSummary += $"  ·  效价近似 {coverage.approximateCount} 段";
                    }
                    else coverageSummary = "旧版导出  ·  按原始排程回放";
                }
                SetText(foregroundCoverage, coverageSummary);
                SetText(foregroundMatch.text, d.layeredMatchForegroundToBed ? "背景匹配 开" : "背景匹配 关");
                SetText(editorForegroundVisuals.text, host.ShowForegroundVisuals ? "声源动作 开" : "声源动作 关");
                SetText(sceneForegroundVisuals.text, host.ShowForegroundVisuals ? "场景声源动作 开" : "场景声源动作 关");
                SetText(sceneEvent, host.ShowForegroundVisuals ? host.ForegroundEventSummary : "");
                bool inspectingOmission = omitted != null && displayedEvent == omitted;
                SetText(audition.text, host.Auditioning ? "停止试听" : inspectingOmission ? "试听此处" : "试听此声段");
                SetText(omission.text, host.HasEventOmission ? "撤销移除" : "移除此声");
                int n = sortedEvents.Length;
                var e = displayedEvent;
                string noEvents = host.Busy ? "正在生成" : tracks == null ? "等待生成" : "本次路线无前景";
                SetText(eventCount, inspectingOmission ? $"已移除    剩余 {n} 段" :
                    e == null ? "0 段" : $"{Array.IndexOf(sortedEvents, e) + 1} / {n} 段" + (e == pinnedEvent ? "    已选定" : ""));
                SetText(eventTitle, e == null ? noEvents : e.Label);
                SetText(eventTime, e == null ? "" : $"{ForegroundCuePlayer.StartOf(e):0.0} – {ForegroundCuePlayer.EndOf(e,d.seconds):0.0} 秒");
                SetText(eventTarget, e == null ? "—" : Signed(e.targetValence));
                SetText(eventRating, e == null ? "—" : Signed(e.clipValence));
                SetText(eventSource, EventSourceText(e, coverage));
            }
            RouteWindow window = null;
            if (tracks?.Score.windows != null)
            {
                int count = Mathf.Min(tracks.ReadyWindows, tracks.Score.windows.Length);
                for (int i = 0; i < count; i++)
                {
                    var item = tracks.Score.windows[i];
                    if (item == null || item.startSeconds > fraction * tracks.Score.seconds) break;
                    window = item;
                }
            }
            if (force || window != shownWindow)
            {
                SetText(windowTarget, window == null ? "—" : VA(window.target));
                SetText(windowReference, window == null ? "—" : VA(window.referenceVA));
                SetText(windowSound, window == null ? "—" : VA(window.audioVA));
                SetText(windowTouch, window == null ? "—" : VA(window.tactileVA));
                SetText(windowSource, window == null ? "" : host.ModelVariant switch
                {
                    LayeredRouteAudio.Variant => $"参考 {tracks.Score.referenceDataset}  /  {window.referenceId}     ·     底床 {window.sound}     ·     触觉锚点 {window.vibration}",
                    "grounded" => $"场景录音 {window.recordingSources}    ·    VA 参考 {window.referenceId}",
                    "solo" => $"目标声源 {SoloSourceName(window.sound)}    ·    VA 参考 {window.referenceId}",
                    _ => $"参考 {window.referenceId}    ·    场景声音 {window.sound}"
                });
                shownWindow = window;
            }
            wavePlaceholder.enabled = ready == 0;
            if (wavePlaceholder.enabled) SetText(wavePlaceholder, host.Busy ? "正在生成音触轨道…" : "生成后显示音触轨道");
            foreach (var c in controls)
            {
                if (!c.background.isActiveAndEnabled) continue;
                bool enabled = c.enabled();
                bool active = c.selected?.Invoke() == true;
                Color back = enabled && active ? c.accent : enabled ? Tile : new Color32(235, 236, 228, 255);
                if (c == hovered && enabled)
                    back = Color.Lerp(back, active ? Color.black : Mint, active ? .12f : .22f);
                Color fg = enabled && active ? Paper : enabled ? Ink : new Color32(106, 119, 109, 255);
                if (c.background.color != back) c.background.color = back;
                if (c.text.color != fg) c.text.color = fg;
            }
            lastTracks = tracks;
            lastReadySamples = ready;
            lastStart = d.start; lastEnd = d.end; lastVia = d.via; lastUseVia = d.useVia;
            lastProgress = fraction; lastXR = xr;
        }

        void LayoutEventCaptions()
        {
            int used = 0;
            if (displayedEvent != null && displayedEvent != wave.omittedEvent) AddCaption(displayedEvent, ref used);
            foreach (var e in sortedEvents)
            {
                if (used == eventCaptions.Length) break;
                if (e != displayedEvent) AddCaption(e, ref used);
            }
            captionCount = used;
            for (int i = used; i < eventCaptions.Length; i++)
                eventCaptions[i].gameObject.SetActive(false);
        }

        void AddCaption(LayeredForegroundEvent e, ref int used)
        {
            Vector2 center = wave.EventCenterNormalized(e);
            if (center.x < 0) return;
            Text caption = eventCaptions[used];
            string title = e.Label;
            float width = Mathf.Min(139, Mathf.Max(34, title.Length * caption.fontSize + 6));
            float x = Mathf.Clamp(WaveBounds.x + center.x * WaveBounds.width - width / 2,
                WaveBounds.x, WaveBounds.xMax - width);
            var bounds = new Rect(x, 227, width, 22);
            for (int i = 0; i < used; i++)
                if (captionBounds[i].xMax + 7 > bounds.x && bounds.xMax + 7 > captionBounds[i].x) return;
            captionEvents[used] = e;
            captionBounds[used++] = bounds;
            SetText(caption, title);
            caption.rectTransform.anchoredPosition = new Vector2(x, -bounds.y);
            caption.rectTransform.sizeDelta = bounds.size;
            caption.color = e == displayedEvent ? Color.white : AffectRoutePlot.EventColor;
            caption.gameObject.SetActive(true);
        }

        static readonly string[] BandNames = { "强负", "偏负", "近中性", "偏正", "强正" };
        static readonly string[] BandRanges = { "[−1, −0.6)", "[−0.6, −0.2)", "[−0.2, +0.2)", "[+0.2, +0.6)", "[+0.6, +1]" };

        static string EventSourceText(LayeredForegroundEvent e, LayeredForegroundCoverage coverage)
        {
            if (e == null) return "";
            string source = $"{e.ratingDataset} / {e.clipId}";
            var counts = coverage?.siteValenceBandCounts;
            if (counts == null || counts.Length != BandNames.Length ||
                (uint)e.targetValenceBand >= counts.Length || (uint)e.sourceValenceBand >= counts.Length)
                return source + (e.approximateValence ? "  ·  效价近似" : "");
            int target = e.targetValenceBand;
            string pool = $"{BandNames[target]}库 {counts[target]} 条";
            if (target == e.sourceValenceBand)
                return $"{source}  ·  {pool}" + (e.approximateValence ? "  ·  效价近似" : "");
            string reason = e.valenceBandFallbackReason switch {
                "slot-duration" => "时段放不下",
                "coverage-or-variety" => "占时或避重",
                _ => ""
            };
            return $"{source}  ·  {pool} → 借用{BandNames[e.sourceValenceBand]}库" +
                (reason.Length > 0 ? $"（{reason}）" : "");
        }

        static string Signed(float value) => value.ToString("+0.00;-0.00;0.00");

        static void PlaceTag(Text tag, Vector2 va, bool right)
        {
            float x = Grid.x + (va.x + 1) * .5f * Grid.width;
            float y = Grid.y + (1 - va.y) * .5f * Grid.height;
            tag.rectTransform.anchoredPosition = new Vector2(Mathf.Clamp(x + (right ? 5 : -27), Grid.x - 4, Grid.xMax - 18),
                -Mathf.Clamp(y + (right ? 5 : -26), Grid.y - 4, Grid.yMax - 19));
        }

        static void SetText(Text target, string value)
        {
            if (target.text != value) target.text = value;
        }

        static void SetControlVisible(Control control, bool visible)
        {
            control.background.gameObject.SetActive(visible);
            control.text.gameObject.SetActive(visible);
        }

        static string SoloSourceName(string source) => source switch
        {
            "sea_waves" => "海浪", "pouring_water" => "流水", "chirping_birds" => "鸟鸣",
            "crickets" => "蟋蟀鸣叫", "engine" => "发动机", "footsteps" => "脚步",
            "train" => "列车", "clock_alarm" => "闹钟", _ => source
        };

        static string VA(Vector2 point) =>
            $"{point.x:+0.00;-0.00;0.00} / {point.y:+0.00;-0.00;0.00}";

        RectTransform Area(string name, Rect rect, Transform parent = null)
        {
            var item = (RectTransform)new GameObject(name, typeof(RectTransform)).transform;
            item.SetParent(parent == null ? layoutRoot : parent, false);
            item.anchorMin = item.anchorMax = item.pivot = new Vector2(0, 1);
            item.anchoredPosition = new Vector2(rect.x, -rect.y);
            item.sizeDelta = rect.size;
            return item;
        }

        T Area<T>(string name, Rect rect) where T : Component => Area(name, rect).gameObject.AddComponent<T>();

        Image Box(string name, Rect rect, Color color)
        {
            var image = Area<Image>(name, rect);
            image.color = color;
            image.raycastTarget = false;
            return image;
        }

        void CursorBar(string name, int x, int y, int width, int height)
        {
            var line = Area(name, new Rect(x, y, width, height), cursor).gameObject.AddComponent<Image>();
            line.color = Color.white;
            line.raycastTarget = false;
        }

        Text Label(string content, int x, int y, float width, int height, int size, Color color,
            TextAnchor align = TextAnchor.MiddleLeft, bool bold = false)
        {
            var text = Area<Text>(string.IsNullOrEmpty(content) ? "Value" : content, new Rect(x, y, width, height));
            text.font = font;
            text.fontSize = size;
            text.fontStyle = bold ? FontStyle.Bold : FontStyle.Normal;
            text.color = color;
            text.alignment = align;
            text.horizontalOverflow = HorizontalWrapMode.Overflow;
            text.verticalOverflow = VerticalWrapMode.Truncate;
            text.raycastTarget = false;
            text.text = content;
            return text;
        }

        Control Button(string title, int x, int y, int width, int height, Action activate,
            Func<bool> enabled, Func<bool> isSelected = null, Color? accent = null)
        {
            Rect rect = new Rect(x, y, width, height);
            var button = new Control
            {
                hit = rect, background = Box(title + " button", rect, Tile),
                text = Label(title, x, y, width, height, height > 40 ? 20 : 17, Ink, TextAnchor.MiddleCenter),
                activate = activate, enabled = enabled, selected = isSelected, accent = accent ?? Mint
            };
            controls.Add(button);
            return button;
        }

        void OnDestroy()
        {
#if ENABLE_INPUT_SYSTEM
            trigger?.Dispose();
#endif
            if (panel) Destroy(panel.gameObject);
            if (ownsFont && font) Destroy(font);
        }
    }
}
