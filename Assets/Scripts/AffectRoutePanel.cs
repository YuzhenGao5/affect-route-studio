using System;
using System.Collections.Generic;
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
        const float Width = 890, Height = 528;
        static readonly Rect Grid = new Rect(72, 171, 225, 225);
        static readonly Color Ink = new Color32(234, 242, 236, 255);
        static readonly Color Muted = new Color32(168, 193, 196, 255);
        static readonly Color Surface = new Color32(16, 35, 48, 248);
        static readonly Color Tile = new Color32(35, 61, 74, 255);
        static readonly Color Recess = new Color32(10, 26, 38, 255);
        static readonly Color Mint = new Color32(139, 225, 202, 255);
        static readonly Color Gold = new Color32(247, 192, 133, 255);
        enum Point { Start, End, Via }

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
        readonly List<Control> foregroundDensityButtons = new List<Control>();
        Text foregroundDensityLabel;
        Text sceneClock;
        Text coordinates, status, clock, help, wavePlaceholder, seedValue;
        Text windowTarget, windowReference, windowSound, windowTouch, windowSource;
        RouteWindow shownWindow;
        AffectRoutePlot map, wave;
        AffectRouteTracks lastTracks;
        Vector2 lastStart, lastEnd, lastVia;
        int lastReadySamples = -1;
        float lastProgress = -1, nextFrame;
        float previousSize;
        bool lastUseVia, lastXR, held, dragging, ownsFont, immersive, returnHeld;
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
            Box("Surface", new Rect(0, 0, Width, Height), Surface);
            Box("Header accent", new Rect(0, 0, Width, 3), Mint);
            Box("Header rule", new Rect(24, 68, Width - 48, 1), Tile);
            Box("Column rule", new Rect(366, 84, 1, 353), Tile);
            Label("音触路线编辑器", 24, 10, 272, 48, 32, Ink, bold: true);
            modelSelector = Button("声音模型", 284, 13, 184, 42, host.NextModel, () => !host.Playing);
            themeSelector = Button("切换主题", 478, 13, 214, 42, NextTheme,
                () => !host.Playing && host.ThemeIds.Length > 1);
            Button("观看场景", 706, 13, 158, 42, () => SetImmersive(true), () => true, () => true, Mint);

            Label("情绪路线", 24, 79, 310, 30, 22, Ink, bold: true);
            Button("A 起点", 24, 115, 74, 36, () => selected = Point.Start, CanEdit,
                () => selected == Point.Start, Gold);
            Button("B 终点", 104, 115, 74, 36, () => selected = Point.End, CanEdit,
                () => selected == Point.End, Mint);
            Button("途经点", 184, 115, 80, 36, SelectVia, CanEdit, () => selected == Point.Via, Ink);
            Button("移除", 270, 115, 72, 36, RemoveVia, () => CanEdit() && host.Draft.useVia);
            Box("VA surface", Grid, Recess);
            map = Area<AffectRoutePlot>("Valence-arousal route", Grid);
            map.raycastTarget = false;
            Label("高唤醒", 15, 160, 55, 26, 14, Muted, TextAnchor.MiddleRight);
            Label("低唤醒", 15, 378, 55, 26, 14, Muted, TextAnchor.MiddleRight);
            Label("不愉悦", 70, 397, 82, 25, 15, Muted);
            Label("愉悦", 214, 397, 84, 25, 15, Muted, TextAnchor.MiddleRight);
            coordinates = Label("", 24, 424, 327, 29, 16, Ink);

            Label("体验时长", 394, 79, 112, 30, 22, Ink, bold: true);
            foregroundMatch = Button("按背景选音源", 520, 78, 150, 32, host.ToggleLayeredForegroundMatch,
                () => CanEdit() && host.ForegroundDensity != LayeredForegroundDensity.Off,
                () => host.Draft.layeredMatchForegroundToBed);
            int[] durations = { 20, 60, 120 };
            for (int i = 0; i < durations.Length; i++)
            {
                int seconds = durations[i];
                Button(seconds + " 秒", 394 + i * 94, 115, 86, 36, () => SetDuration(seconds), CanEdit,
                    () => host.Draft.seconds == seconds, Mint);
            }
            Label("生成种子", 685, 79, 178, 30, 17, Muted, TextAnchor.MiddleRight);
            seedValue = Label("", 685, 115, 178, 36, 21, Ink, TextAnchor.MiddleRight);
            Label("震动波形", 394, 171, 90, 33, 22, Ink, bold: true);
            foregroundDensityLabel = Label("前景密度", 489, 171, 62, 33, 15, Muted);
            AddForegroundDensityButton("关", 555, 30, LayeredForegroundDensity.Off);
            AddForegroundDensityButton("稀", 589, 30, LayeredForegroundDensity.Sparse);
            AddForegroundDensityButton("标准", 623, 40, LayeredForegroundDensity.Standard);
            AddForegroundDensityButton("密", 667, 30, LayeredForegroundDensity.Dense);
            AddForegroundDensityButton("更密", 701, 40, LayeredForegroundDensity.ExtraDense);
            clock = Label("", 747, 170, 116, 33, 16, Muted, TextAnchor.MiddleRight);
            Box("Wave surface", new Rect(394, 214, 470, 121), Recess);
            Label("全程", 403, 228, 48, 30, 15, Mint);
            Label("局部", 403, 282, 48, 30, 15, Gold);
            wave = Area<AffectRoutePlot>("Full waveform and signed detail", new Rect(454, 219, 398, 109));
            wave.waveform = true;
            wave.raycastTarget = false;
            wavePlaceholder = Label("生成后预览波形", 514, 254, 242, 32, 16, Muted, TextAnchor.MiddleCenter);
            Label("目标 V / A", 394, 338, 110, 23, 15, Muted);
            Label("参考实评 V / A", 511, 338, 110, 23, 15, Muted);
            Label("声音估计 V / A", 628, 338, 110, 23, 15, Muted);
            Label("震动估计 V / A", 745, 338, 119, 23, 15, Muted);
            windowTarget = Label("—", 394, 359, 110, 22, 15, Ink);
            windowReference = Label("—", 511, 359, 110, 22, 15, Ink);
            windowSound = Label("—", 628, 359, 110, 22, 15, Mint);
            windowTouch = Label("—", 745, 359, 119, 22, 15, Gold);
            generate = Button("同种子生成", 394, 392, 124, 47, () => {
                if (host.Busy) host.Edited();
                else host.Generate();
            }, () => !host.Playing, () => true, Mint);
            variation = Button("新种子生成", 526, 392, 124, 47, host.NewVariation, CanEdit);
            play = Button("播放", 658, 392, 83, 47, host.TogglePlayback, CanPlay);
            Button("导出 WAV", 749, 392, 115, 47, host.Export, () => !host.Busy && host.Tracks != null);
            windowSource = Label("", 394, 439, 470, 19, 13, Muted);

            Box("Status rule", new Rect(24, 458, Width - 48, 1), Tile);
            status = Label("", 24, 466, 422, 55, 15, Muted);
            status.horizontalOverflow = HorizontalWrapMode.Wrap;
            status.resizeTextForBestFit = true;
            status.resizeTextMinSize = 11;
            status.resizeTextMaxSize = 15;

            help = Label("", 454, 466, 410, 55, 15, Muted, TextAnchor.MiddleRight);

            layoutRoot = sceneLayer;
            Box("Playback strip", new Rect(210, 454, 470, 66), Surface);
            sceneClock = Label("", 221, 464, 174, 46, 15, Ink, TextAnchor.MiddleCenter);
            scenePlay = Button("播放", 405, 464, 98, 46, host.TogglePlayback, CanPlay);
            Button("返回编辑", 516, 464, 153, 46, () => SetImmersive(false), () => true,
                () => true, Mint);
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
            dragging = false;
            editorLayer.gameObject.SetActive(!active);
            sceneLayer.gameObject.SetActive(active);
            cursor.gameObject.SetActive(false);
            Refresh(true, null, XRSettings.isDeviceActive);
        }

        bool CanEdit() => !host.Busy && !host.Playing;
        bool CanPlay() => host.Playing || host.CanPlay;

        void AddForegroundDensityButton(string title, int x, int width, LayeredForegroundDensity density)
        {
            foregroundDensityButtons.Add(Button(title, x, 169, width, 36,
                () => host.SetForegroundDensity(density), CanEdit, () => host.ForegroundDensity == density));
        }

        void SetDuration(int seconds)
        {
            if (host.Draft.seconds == seconds) return;
            host.Draft.seconds = seconds;
            host.Edited();
        }

        void SelectVia()
        {
            selected = Point.Via;
            if (host.Draft.useVia) return;
            host.Draft.via = (host.Draft.start + host.Draft.end) * .5f;
            host.Draft.useVia = true;
            host.Edited();
        }

        void RemoveVia()
        {
            host.Draft.useVia = false;
            if (selected == Point.Via) selected = Point.End;
            host.Edited();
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
            if (host == null || panel == null) return;
            bool xr = XRSettings.isDeviceActive;
            bool back = xr && (DeviceReturn(XRNode.LeftHand) || DeviceReturn(XRNode.RightHand));
#if ENABLE_INPUT_SYSTEM
            back |= Keyboard.current?.escapeKey.isPressed == true;
#else
            back |= Input.GetKey(KeyCode.Escape);
#endif
            if (immersive && back && !returnHeld) SetImmersive(false);
            returnHeld = back;
            // Keep a stable physical VR size, and fit the desktop instrument to the spectator window.
            float size = .00195f;
            if (!xr)
            {
                float visibleHeight = 2 * 1.84f * Mathf.Tan(viewer.fieldOfView * Mathf.Deg2Rad * .5f);
                size = Mathf.Min(visibleHeight * .76f / Height, visibleHeight * viewer.aspect * .84f / Width);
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
            if (!down) dragging = false;
            held = down;
            if (clicked || Time.unscaledTime >= nextFrame)
            {
                Refresh(false, hovered, xr);
                nextFrame = Time.unscaledTime + 1f / 15;
            }
        }

        void Refresh(bool force, Control hovered, bool xr)
        {
            var d = host.Draft;
            var tracks = host.Tracks;
            int readySamples = tracks?.ReadyVibrationSamples ?? 0;
            float fraction = Mathf.Clamp01(host.Progress);
            bool geometryChanged = force || lastStart != d.start || lastEnd != d.end ||
                lastVia != d.via || lastUseVia != d.useVia;
            bool playheadMoved = force || !Mathf.Approximately(fraction, lastProgress);
            if (force || xr != lastXR)
                SetText(help, xr ? "注视按钮或坐标点，扣扳机确认" : "选择起点或终点，在坐标图中点击或拖动");
            if (geometryChanged || playheadMoved)
            {
                map.route = d;
                map.progress = fraction;
                map.Redraw();
            }
            if (tracks != lastTracks || readySamples != lastReadySamples || playheadMoved)
            {
                wave.samples = tracks?.Vibration;
                wave.rate = tracks?.Score.vibrationRate ?? 0;
                wave.readySamples = readySamples;
                wave.progress = fraction;
                wave.Redraw();
            }
            var point = selected == Point.Start ? d.start : selected == Point.End ? d.end : d.via;
            string name = selected == Point.Start ? "A 起点" : selected == Point.End ? "B 终点" : "途经点";
            SetText(coordinates, $"{name}     效价 {point.x:+0.00;-0.00;0.00}    唤醒 {point.y:+0.00;-0.00;0.00}");
            bool showForegroundControls = host.ModelVariant == LayeredRouteAudio.Variant;
            bool generating = host.Busy && !host.Playing;
            int elapsed = generating ? (wave.rate > 0 ? readySamples / wave.rate : 0) :
                Mathf.FloorToInt(fraction * d.seconds);
            string elapsedText = $"{elapsed} / {d.seconds} 秒";
            string time = generating ? "已生成 " + elapsedText : elapsedText;
            SetText(clock, showForegroundControls ? elapsedText : time);
            string themeName = host.ThemeLabel(host.ThemeId);
            SetText(modelSelector.text, host.ModelLabel + "  ›");
            SetText(generate.text, host.Busy ? "取消生成" : "同种子生成");
            SetText(variation.text, host.ModelVariant == "solo" ? "换声源生成" : "新种子生成");
            SetText(themeSelector.text, themeName + "   ›");
            if (foregroundDensityLabel.gameObject.activeSelf != showForegroundControls)
            {
                foregroundDensityLabel.gameObject.SetActive(showForegroundControls);
                SetControlVisible(foregroundMatch, showForegroundControls);
                foreach (var button in foregroundDensityButtons)
                    SetControlVisible(button, showForegroundControls);
            }
            SetText(foregroundMatch.text, d.layeredMatchForegroundToBed ? "按背景选音源  开" : "按背景选音源  关");
            SetText(sceneClock, themeName + "\n" + time);
            SetText(seedValue, host.Seed.ToString());
            SetText(play.text, host.Playing ? "停止" : host.Busy ? "试听" : "播放");
            SetText(scenePlay.text, play.text.text);
            SetText(status, host.Status ?? "");
            RouteWindow window = null;
            if (tracks?.Score.windows != null)
            {
                int readyWindows = Mathf.Min(tracks.ReadyWindows, tracks.Score.windows.Length);
                for (int i = 0; i < readyWindows; i++)
                {
                    var item = tracks.Score.windows[i];
                    if (item.startSeconds > fraction * tracks.Score.seconds) break;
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
                    "grounded" => $"场景录音 {window.recordingSources}    ·    VA 参考 {window.referenceId}",
                    "solo" => $"目标声源 {SoloSourceName(window.sound)}    ·    目标 VA 参考 {window.referenceId}",
                    _ => $"参考 {window.referenceId}    →    场景声音 {window.sound}"
                });
                shownWindow = window;
            }
            wavePlaceholder.enabled = readySamples == 0;
            if (wavePlaceholder.enabled)
                SetText(wavePlaceholder, host.Busy ? "正在生成音景和震动…" : "生成后预览波形");
            foreach (var c in controls)
            {
                bool enabled = c.enabled();
                bool active = c.selected?.Invoke() == true;
                Color back = enabled && active ? c.accent : enabled ? Tile : Color.Lerp(Recess, Tile, .28f);
                if (c == hovered && enabled) back = Color.Lerp(back, Color.white, .16f);
                Color fg = enabled && active ? Recess : enabled ? Ink : Color.Lerp(Muted, Tile, .46f);
                if (c.background.color != back) c.background.color = back;
                if (c.text.color != fg) c.text.color = fg;
            }
            lastTracks = tracks;
            lastReadySamples = readySamples;
            lastStart = d.start;
            lastEnd = d.end;
            lastVia = d.via;
            lastUseVia = d.useVia;
            lastProgress = fraction;
            lastXR = xr;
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
            if (ownsFont) Destroy(font);
        }
    }
}
