using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using SFML.Graphics;
using SFML.System;
using SFML.Window;

namespace KeyOverlay
{
    public sealed class AppWindow : IDisposable
    {
        private sealed class ModeSessionData
        {
            public Dictionary<string, long> LaneCounts { get; } = new(StringComparer.OrdinalIgnoreCase);
            public long SessionTotal { get; set; }
            public int PeakKps { get; set; }
        }

        private RenderWindow _window;
        private View _view;
        private Vector2u _currentSize;
        private readonly Config _config;
        private readonly GlobalCountStore _globalCounts;
        private readonly InputMonitor _inputMonitor;
        private readonly bool _ownsInputMonitor;
        private readonly FadingTexture _fadingOverlay = new();

        private readonly Dictionary<string, ModeSessionData> _modeSessions = new(StringComparer.OrdinalIgnoreCase);
        private ModeSessionData _activeSession;
        private string _activeModeTag = "0K";

        private List<Key> _keyList = new();
        private OverlayLayout _layout = new();

        // Reusable SFML drawables to prevent per-frame native memory leaks
        private readonly List<RectangleShape> _keyShapes = new();
        private readonly List<Text> _keyLabelTexts = new();
        private readonly List<Text> _sessionCounterTexts = new();
        private readonly List<Text> _globalCounterTexts = new();
        private readonly List<RectangleShape> _barShapePool = new();
        private readonly List<Text> _barTimeTextPool = new();
        private readonly List<Text> _statsTextPool = new();
        private BarRenderInfo[] _barInfoScratch = new BarRenderInfo[64];

        // Config parameters
        private float _baseBarSpeed = 600f;
        private float _baseKeySize = 70f;
        private float _baseMargin = 25f;
        private float _baseOutlineThickness = 5f;
        private int _keyFadeTime = 7;
        private float _keyFadeExp = 1.0f;
        private Color _backgroundColor = Color.Black;
        private Color _fontColor = Color.White;
        private uint _maxFPS = 180;
        private bool _fading = true;
        private bool _counter = true;
        private bool _globalCounter = true;
        private bool _showStatsText = true;
        private bool _showBarTime = true;
        private bool _capsLockCounter;

        private uint _lastConfigWidth;
        private uint _lastConfigHeight;

        // Global count autosave
        private bool _pendingSave;
        private long _lastInputTicks;

        // KPS & CapsLock tracking
        private readonly List<long> _kpsTimestampsTicks = new();
        private long _capsLockSessionCount;
        private bool _capsLockPressed;

        public OverlayLayout CurrentLayout => _layout;
        public string ActiveModeTag => _activeModeTag;
        public string ActivePresetName => _config.ActivePresetName;
        public long ActiveSessionTotal => _activeSession?.SessionTotal ?? 0;
        public long ActiveGlobalModeTotal => _globalCounts.GetModeTotal(_activeModeTag);
        public long CapsLockSessionCount => _capsLockSessionCount;
        public long CapsLockGlobalCount => _globalCounts.GetCapsLockCount();
        public int PeakKps => _activeSession?.PeakKps ?? 0;
        public IReadOnlyList<Key> Keys => _keyList;

        public AppWindow()
            : this("config.ini", "global_counts.dat", inputMonitor: null, createWindow: true, enableConfigWatcher: true)
        {
        }

        public AppWindow(
            string configPath,
            string datFilePath,
            InputMonitor inputMonitor = null,
            bool createWindow = true,
            bool enableConfigWatcher = true)
        {
            _globalCounts = new GlobalCountStore(datFilePath);
            _config = new Config(configPath, enableConfigWatcher);
            _ownsInputMonitor = inputMonitor == null;
            _inputMonitor = inputMonitor ?? new InputMonitor();

            ReloadFromConfig(resizeWindowToConfig: true, allowCreateWindow: createWindow);
        }

        public void Run()
        {
            if (_window == null)
                throw new InvalidOperationException("Cannot call Run() without a RenderWindow.");

            _window.SetFramerateLimit(0);
            long renderIntervalTicks = Math.Max(1L, HighResClock.SecondsToTicks(1.0 / Math.Max(1u, _maxFPS)));
            long saveDelayTicks = HighResClock.SecondsToTicks(3.0);
            long nextRenderTicks = HighResClock.NowTicks;

            while (_window.IsOpen)
            {
                _window.DispatchEvents();

                if (_config.PollReloadIfDue())
                {
                    try
                    {
                        ReloadFromConfig(resizeWindowToConfig: false, allowCreateWindow: false);
                        renderIntervalTicks = Math.Max(1L, HighResClock.SecondsToTicks(1.0 / Math.Max(1u, _maxFPS)));
                    }
                    catch (Exception ex)
                    {
                        Console.Error.WriteLine($"Config reload failed: {ex.Message}");
                    }
                }

                ProcessInputEvents();

                long nowTicks = HighResClock.NowTicks;
                if (nowTicks >= nextRenderTicks)
                {
                    RenderFrame(nowTicks);

                    // Advance without drift; catch up cleanly if a frame lagged far behind
                    nextRenderTicks += renderIntervalTicks;
                    if (nextRenderTicks <= nowTicks)
                        nextRenderTicks = nowTicks + renderIntervalTicks;
                }

                if (_pendingSave && (nowTicks - _lastInputTicks) >= saveDelayTicks)
                {
                    SaveGlobalCounts();
                }

                long ticksRemaining = nextRenderTicks - HighResClock.NowTicks;
                if (ticksRemaining > 0)
                {
                    double msRemaining = HighResClock.TicksToMilliseconds(ticksRemaining);
                    if (msRemaining >= 1.2)
                        Thread.Sleep(1);
                    else
                        Thread.Yield();
                }
            }
        }

        public void StepOnce(long nowTicks)
        {
            if (_window != null && _window.IsOpen)
                _window.DispatchEvents();

            ProcessInputEvents();
            RenderFrame(nowTicks);
        }

        public void SimulateResize(uint width, uint height)
        {
            _currentSize = new Vector2u(Math.Max(120u, width), Math.Max(180u, height));
            if (_window != null)
            {
                _window.Size = _currentSize;
                UpdateWindowView(_currentSize.X, _currentSize.Y);
            }
            RebuildLayoutAndStaticResources();
        }

        public void ResetActiveSession()
        {
            foreach (var key in _keyList)
                key.ResetSession();

            if (_activeSession != null)
            {
                _activeSession.LaneCounts.Clear();
                _activeSession.SessionTotal = 0;
                _activeSession.PeakKps = 0;
            }

            _kpsTimestampsTicks.Clear();
            _capsLockSessionCount = 0;
            _capsLockPressed = false;
        }

        public bool SwitchPreset(int direction)
        {
            if (!_config.CyclePreset(direction))
                return false;

            ReloadFromConfig(resizeWindowToConfig: true, allowCreateWindow: false);
            return true;
        }

        public void ProcessInputEvents()
        {
            if (_inputMonitor.RequiresMainThreadFallback)
                _inputMonitor.PollMainThreadFallback();

            while (_inputMonitor.TryDequeue(out var ev))
            {
                if (_capsLockCounter && ev.Binding.Kind == InputKind.CapsLock)
                {
                    _capsLockPressed = ev.IsDown;
                    if (ev.IsDown)
                    {
                        _capsLockSessionCount++;
                        _globalCounts.IncrementCapsLock();
                        _pendingSave = true;
                        _lastInputTicks = ev.TimestampTicks;
                    }
                }

                for (int i = 0; i < _keyList.Count; i++)
                {
                    var key = _keyList[i];
                    if (key.Binding != ev.Binding)
                        continue;

                    if (ev.IsDown)
                    {
                        if (!key.IsPressed)
                        {
                            key.OnPress(ev.TimestampTicks);
                            key.GlobalCounter = _globalCounts.IncrementLane(_activeModeTag, key.KeyName);
                            _activeSession.LaneCounts[key.KeyName] = key.SessionCounter;
                            _activeSession.SessionTotal++;

                            _kpsTimestampsTicks.Add(ev.TimestampTicks);
                            int liveKps = CountAndPruneKps(ev.TimestampTicks);
                            if (liveKps > _activeSession.PeakKps)
                                _activeSession.PeakKps = liveKps;

                            _pendingSave = true;
                            _lastInputTicks = ev.TimestampTicks;
                        }
                    }
                    else
                    {
                        if (key.IsPressed)
                            key.OnRelease(ev.TimestampTicks);
                    }
                }
            }
        }

        public int GetLiveKps(long nowTicks) => CountAndPruneKps(nowTicks);

        public void RenderFrame(long nowTicks)
        {
            if (_window == null)
                return;

            _window.Clear(_backgroundColor);

            float effectiveSpeed = _layout.EffectiveBarSpeed;
            float keyTopEdgeY = _layout.KeyTopEdgeY;
            double fadeDurationSec = _keyFadeTime <= 0 ? 0.0 : _keyFadeTime / 60.0;

            int barPoolIdx = 0;
            int barTextPoolIdx = 0;
            uint barLabelFontSize = (uint)Math.Clamp(MathF.Round(_layout.StatsFontSize * 0.90f), 7f, 22f);

            // 1. Draw bars + bar hold-time labels (behind key squares and top fade)
            for (int i = 0; i < _keyList.Count && i < _layout.Keys.Length; i++)
            {
                var key = _keyList[i];
                var slot = _layout.Keys[i];
                var square = _keyShapes[i];

                // Update key square fill color (pressed or smooth time-based release fade)
                float fadeFactor;
                if (key.IsPressed)
                {
                    fadeFactor = 1f;
                }
                else if (fadeDurationSec > 0.0 && key.LastReleaseTicks > 0)
                {
                    double elapsed = HighResClock.TicksToSeconds(Math.Max(0L, nowTicks - key.LastReleaseTicks));
                    if (elapsed < fadeDurationSec)
                    {
                        double remainingRatio = Math.Clamp(1.0 - elapsed / fadeDurationSec, 0.0, 1.0);
                        fadeFactor = MathF.Pow((float)remainingRatio, _keyFadeExp);
                    }
                    else
                    {
                        fadeFactor = 0f;
                    }
                }
                else
                {
                    fadeFactor = 0f;
                }

                square.FillColor = BlendColor(_backgroundColor, key.PressedFillColor, fadeFactor);

                // Compute bar rects and prune bars scrolled completely off-screen
                if (_barInfoScratch.Length < key.Bars.Count)
                    _barInfoScratch = new BarRenderInfo[Math.Max(key.Bars.Count, _barInfoScratch.Length * 2)];
                int firstVisibleIdx = key.Bars.Count;

                for (int b = 0; b < key.Bars.Count; b++)
                {
                    var bar = key.Bars[b];
                    var info = CreateItems.ComputeBarRenderInfo(bar, nowTicks, keyTopEdgeY, effectiveSpeed);
                    _barInfoScratch[b] = info;

                    if (info.BottomY >= -40f)
                    {
                        if (b < firstVisibleIdx)
                            firstVisibleIdx = b;

                        var rect = AcquireBarShape(barPoolIdx++);
                        rect.Size = new Vector2f(slot.OuterBounds.Width, info.VisualHeight);
                        rect.Position = new Vector2f(slot.OuterBounds.Left, info.TopY);
                        rect.FillColor = key.PressedFillColor;
                        _window.Draw(rect);
                    }
                }

                if (_showBarTime && key.Bars.Count > 0)
                {
                    float occupiedTopY = keyTopEdgeY;
                    for (int b = key.Bars.Count - 1; b >= firstVisibleIdx; b--)
                    {
                        if (_barInfoScratch[b].BottomY < -10f)
                            break;

                        if (CreateItems.TryComputeNonOverlappingBarLabel(
                            _barInfoScratch[b],
                            barLabelFontSize,
                            ref occupiedTopY,
                            out var placement,
                            slot.CenterX))
                        {
                            var label = AcquireBarTimeText(barTextPoolIdx++);
                            CreateItems.ConfigureCenteredText(
                                label,
                                placement.Text,
                                placement.FontSize,
                                Math.Max(12f, slot.OuterBounds.Width + _layout.Margin * 0.5f),
                                placement.CenterX,
                                placement.CenterY,
                                new Color(255, 255, 255, 235),
                                minFontSize: 6,
                                outlineThickness: 1f,
                                outlineColor: new Color(0, 0, 0, 210));
                            _window.Draw(label);
                        }
                    }
                }

                if (firstVisibleIdx > 0)
                {
                    key.Bars.RemoveRange(0, firstVisibleIdx);
                }
            }

            // 2. Top gradient fade applies strictly over bars so key borders & footer stay crisp
            if (_fading)
            {
                _window.Draw(_fadingOverlay);
            }

            // 3. Draw key boxes, labels, and per-key counters
            for (int i = 0; i < _keyList.Count && i < _layout.Keys.Length; i++)
            {
                var key = _keyList[i];
                var slot = _layout.Keys[i];

                _window.Draw(_keyShapes[i]);
                _window.Draw(_keyLabelTexts[i]);

                if (_counter && _layout.HasSessionCounterRow)
                {
                    var sessionText = _sessionCounterTexts[i];
                    CreateItems.ConfigureCenteredText(
                        sessionText,
                        key.SessionCounter.ToString(CultureInfo.InvariantCulture),
                        _layout.SessionCounterFontSize,
                        slot.CounterMaxWidth,
                        slot.CenterX,
                        _layout.SessionCounterY,
                        Color.White,
                        minFontSize: 6);
                    _window.Draw(sessionText);
                }

                if (_globalCounter && _layout.HasGlobalCounterRow)
                {
                    var globalText = _globalCounterTexts[i];
                    CreateItems.ConfigureCenteredText(
                        globalText,
                        key.GlobalCounter.ToString(CultureInfo.InvariantCulture),
                        _layout.GlobalCounterFontSize,
                        slot.CounterMaxWidth,
                        slot.CenterX,
                        _layout.GlobalCounterY,
                        new Color(180, 180, 180, 210),
                        minFontSize: 6);
                    _window.Draw(globalText);
                }
            }

            // 4. Draw adaptive stats footer
            DrawStatsFooter(nowTicks);

            _window.Display();
        }

        private void DrawStatsFooter(long nowTicks)
        {
            if (_layout.StatsCells.Length == 0)
                return;

            int liveKps = CountAndPruneKps(nowTicks);
            if (liveKps > _activeSession.PeakKps)
                _activeSession.PeakKps = liveKps;

            int cellIndex = 0;
            if (_showStatsText)
            {
                DrawStatsCell(
                    cellIndex++,
                    $"KPS: {liveKps} (Max: {_activeSession.PeakKps})",
                    Color.White);

                DrawStatsCell(
                    cellIndex++,
                    $"{_activeModeTag} Session: {_activeSession.SessionTotal}",
                    new Color(210, 210, 210, 230));

                if (_globalCounter)
                {
                    long modeTotal = _globalCounts.GetModeTotal(_activeModeTag);
                    DrawStatsCell(
                        cellIndex++,
                        $"{_activeModeTag} Total: {modeTotal}",
                        new Color(165, 165, 165, 200));
                }
            }

            if (_capsLockCounter)
            {
                Color capsColor = _capsLockPressed
                    ? new Color(255, 215, 120, 255)
                    : new Color(175, 210, 255, 220);

                string capsText = _globalCounter
                    ? $"Caps: {_capsLockSessionCount} ({_globalCounts.GetCapsLockCount()})"
                    : $"Caps: {_capsLockSessionCount}";

                DrawStatsCell(cellIndex++, capsText, capsColor);
            }
        }

        private void DrawStatsCell(int cellIndex, string content, Color color)
        {
            if (cellIndex >= _layout.StatsCells.Length)
                return;

            var text = AcquireStatsText(cellIndex);
            CreateItems.ConfigureStatsText(
                text,
                content,
                _layout.StatsFontSize,
                _layout.StatsCells[cellIndex],
                color,
                minFontSize: 6);
            _window.Draw(text);
        }

        private void ReloadFromConfig(bool resizeWindowToConfig, bool allowCreateWindow)
        {
            var newKeys = new List<Key>();
            string nextModeTag = _config.ActiveModeTag;

            foreach (var item in _config.ActiveKeys)
            {
                var key = new Key(item.Value)
                {
                    KeyName = item.Key
                };

                string display = _config.GetLaneDisplay(item.Key);
                if (!string.IsNullOrEmpty(display))
                    key.SetKeyLetter(display);

                string colorStr = _config.GetLaneColor(item.Key);
                if (!string.IsNullOrEmpty(colorStr))
                    key.SetColor(CreateItems.CreateColor(colorStr));

                string sizeStr = _config.GetLaneSize(item.Key);
                if (!string.IsNullOrEmpty(sizeStr) && uint.TryParse(sizeStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out uint mult))
                    key.SetSize(mult);

                newKeys.Add(key);
            }

            bool modeChanged = !string.Equals(_activeModeTag, nextModeTag, StringComparison.OrdinalIgnoreCase);
            _activeModeTag = nextModeTag;

            if (_globalCounts.EnsureLegacyMigrated(_activeModeTag))
            {
                _pendingSave = true;
                _lastInputTicks = HighResClock.NowTicks;
            }

            _activeSession = GetOrCreateModeSession(_activeModeTag);
            if (modeChanged)
                _kpsTimestampsTicks.Clear();

            foreach (var key in newKeys)
            {
                key.SessionCounter = _activeSession.LaneCounts.TryGetValue(key.KeyName, out long sc) ? sc : 0;
                key.GlobalCounter = _globalCounts.GetLaneCount(_activeModeTag, key.KeyName);
            }

            _keyList = newKeys;

            _baseBarSpeed = _config.GetFloat("barSpeed", 600f, 50f, 10000f);
            _backgroundColor = _config.General.TryGetValue("backgroundColor", out string bgRaw)
                ? CreateItems.CreateColor(bgRaw, Color.Black)
                : Color.Black;
            _maxFPS = _config.GetUInt("fps", 180u, 15u, 1000u);
            _keyFadeTime = _config.GetInt("keyFadeTime", 7, 0, 600);
            _keyFadeExp = _config.GetFloat("keyFadeExp", 1.0f, 0.2f, 5.0f);
            _baseKeySize = _config.GetFloat("keySize", 70f, 16f, 500f);
            _baseMargin = _config.GetFloat("margin", 25f, 0f, 200f);
            _baseOutlineThickness = _config.GetFloat("outlineThickness", 5f, 0f, 50f);

            _fading = _config.GetBool("fading", true);
            _counter = _config.GetBool("counter", true);
            _globalCounter = _config.GetBool("globalCounter", true);
            _showStatsText = _config.GetBool("showStatsText", true);
            _showBarTime = _config.GetBool("showBarTime", true);
            _capsLockCounter = _config.GetBool("capsLockCounter", false);

            var mults = _keyList.Select(k => k.SizeMultiplier).ToArray();
            uint rawConfigW = _config.GetUInt("width", 0u, 0u, 7680u);
            uint configW = rawConfigW == 0u
                ? (uint)MathF.Round(LayoutEngine.ComputeBaseReferenceWidth(mults, _baseKeySize, _baseMargin, _baseOutlineThickness))
                : Math.Max(120u, rawConfigW);

            uint configH = _config.GetUInt("height", 1000u, 180u, 4320u);

            bool widthChanged = configW != _lastConfigWidth;
            bool heightChanged = configH != _lastConfigHeight;
            _lastConfigWidth = configW;
            _lastConfigHeight = configH;

            if (_window == null && allowCreateWindow)
            {
                _currentSize = new Vector2u(configW, configH);
                _window = new RenderWindow(new VideoMode(_currentSize.X, _currentSize.Y), "Key Overlay", Styles.Default);
                _window.Closed += OnClose;
                _window.Resized += OnResized;
                _window.KeyPressed += OnWindowKeyPressed;
                _view = new View(new FloatRect(0f, 0f, _currentSize.X, _currentSize.Y));
                _window.SetView(_view);
            }
            else if (widthChanged || heightChanged || (resizeWindowToConfig && rawConfigW == 0u && modeChanged))
            {
                uint targetW = (widthChanged || (resizeWindowToConfig && rawConfigW == 0u && modeChanged)) ? configW : _currentSize.X;
                uint targetH = heightChanged ? configH : _currentSize.Y;
                _currentSize = new Vector2u(Math.Max(120u, targetW), Math.Max(180u, targetH));
                if (_window != null)
                {
                    _window.Size = _currentSize;
                    UpdateWindowView(_currentSize.X, _currentSize.Y);
                }
            }

            if (_currentSize.X == 0 || _currentSize.Y == 0)
                _currentSize = new Vector2u(configW, configH);

            var tracked = _keyList.Select(k => k.Binding).ToList();
            if (_capsLockCounter)
                tracked.Add(InputBinding.CapsLock);
            _inputMonitor.SetTrackedBindings(tracked);

            RebuildLayoutAndStaticResources();
        }

        private void RebuildLayoutAndStaticResources()
        {
            var mults = _keyList.Select(k => k.SizeMultiplier).ToArray();
            var input = new LayoutInput(
                _currentSize.X,
                _currentSize.Y,
                mults,
                _baseKeySize,
                _baseMargin,
                _baseOutlineThickness,
                _baseBarSpeed,
                _counter,
                _globalCounter,
                _showStatsText,
                _capsLockCounter);

            _layout = LayoutEngine.Compute(input);
            _fadingOverlay.Update(_backgroundColor, _layout.WindowWidth, _layout.FadeOverlayHeight);

            EnsureDrawableListCount(_keyShapes, _keyList.Count, () => new RectangleShape());
            EnsureDrawableListCount(_keyLabelTexts, _keyList.Count, () => new Text(string.Empty, CreateItems._font));
            EnsureDrawableListCount(_sessionCounterTexts, _keyList.Count, () => new Text(string.Empty, CreateItems._font));
            EnsureDrawableListCount(_globalCounterTexts, _keyList.Count, () => new Text(string.Empty, CreateItems._font));

            for (int i = 0; i < _keyList.Count && i < _layout.Keys.Length; i++)
            {
                var key = _keyList[i];
                var slot = _layout.Keys[i];
                var square = _keyShapes[i];

                square.Size = new Vector2f(slot.InnerBounds.Width, slot.InnerBounds.Height);
                square.Origin = new Vector2f(0f, 0f);
                square.Position = new Vector2f(slot.InnerBounds.Left, slot.InnerBounds.Top);
                square.OutlineThickness = _layout.OutlineThickness;
                square.OutlineColor = key.OutlineColor;
                square.FillColor = new Color(0, 0, 0, 0);

                CreateItems.ConfigureCenteredText(
                    _keyLabelTexts[i],
                    key.KeyLetter,
                    slot.KeyLabelMaxFontSize,
                    slot.KeyLabelMaxWidth,
                    slot.CenterX,
                    slot.InnerBounds.Top + slot.InnerBounds.Height * 0.5f,
                    _fontColor,
                    minFontSize: 6,
                    outlineThickness: 1f,
                    outlineColor: new Color(0, 0, 0, 200));
            }
        }

        private void UpdateWindowView(uint width, uint height)
        {
            if (_window == null || _view == null)
                return;

            _view.Reset(new FloatRect(0f, 0f, width, height));
            _window.SetView(_view);
        }

        private void OnResized(object sender, SizeEventArgs e)
        {
            uint clampedW = Math.Max(120u, e.Width);
            uint clampedH = Math.Max(180u, e.Height);
            _currentSize = new Vector2u(clampedW, clampedH);
            UpdateWindowView(clampedW, clampedH);
            RebuildLayoutAndStaticResources();
        }

        private void OnWindowKeyPressed(object sender, KeyEventArgs e)
        {
            if (_window == null || !_window.HasFocus())
                return;

            if (e.Control && e.Code == Keyboard.Key.R)
            {
                ResetActiveSession();
            }
            else if (e.Control && e.Code == Keyboard.Key.Tab)
            {
                SwitchPreset(e.Shift ? -1 : 1);
            }
        }

        private void OnClose(object sender, EventArgs e)
        {
            SaveGlobalCounts();
            _window?.Close();
        }

        public void SaveGlobalCounts()
        {
            _globalCounts?.Save();
            _pendingSave = false;
        }

        private ModeSessionData GetOrCreateModeSession(string modeTag)
        {
            if (!_modeSessions.TryGetValue(modeTag, out var session))
            {
                session = new ModeSessionData();
                _modeSessions[modeTag] = session;
            }
            return session;
        }

        private int CountAndPruneKps(long referenceTicks)
        {
            long cutoff = referenceTicks - HighResClock.SecondsToTicks(1.0);
            _kpsTimestampsTicks.RemoveAll(t => t < cutoff);
            return _kpsTimestampsTicks.Count;
        }

        private static Color BlendColor(Color bg, Color fg, float factor)
        {
            if (factor <= 0f)
                return bg;

            float clampedFactor = Math.Clamp(factor, 0f, 1f);
            float effectiveAlpha = (fg.A / 255f) * clampedFactor;
            byte outAlpha = bg.A == 255
                ? (byte)255
                : (byte)Math.Clamp((int)MathF.Round(bg.A + (fg.A - bg.A) * clampedFactor), 0, 255);

            return new Color(
                (byte)Math.Clamp((int)MathF.Round(bg.R + (fg.R - bg.R) * effectiveAlpha), 0, 255),
                (byte)Math.Clamp((int)MathF.Round(bg.G + (fg.G - bg.G) * effectiveAlpha), 0, 255),
                (byte)Math.Clamp((int)MathF.Round(bg.B + (fg.B - bg.B) * effectiveAlpha), 0, 255),
                outAlpha);
        }

        private RectangleShape AcquireBarShape(int index)
        {
            while (_barShapePool.Count <= index)
                _barShapePool.Add(new RectangleShape());
            return _barShapePool[index];
        }

        private Text AcquireBarTimeText(int index)
        {
            while (_barTimeTextPool.Count <= index)
                _barTimeTextPool.Add(new Text(string.Empty, CreateItems._font));
            return _barTimeTextPool[index];
        }

        private Text AcquireStatsText(int index)
        {
            while (_statsTextPool.Count <= index)
                _statsTextPool.Add(new Text(string.Empty, CreateItems._font));
            return _statsTextPool[index];
        }

        private static void EnsureDrawableListCount<T>(List<T> list, int targetCount, Func<T> factory) where T : IDisposable
        {
            while (list.Count < targetCount)
                list.Add(factory());

            while (list.Count > targetCount)
            {
                int last = list.Count - 1;
                list[last].Dispose();
                list.RemoveAt(last);
            }
        }

        public void Dispose()
        {
            if (_pendingSave)
                SaveGlobalCounts();

            _config.Dispose();
            if (_ownsInputMonitor)
                _inputMonitor.Dispose();

            _fadingOverlay.Dispose();
            DisposeDrawableList(_keyShapes);
            DisposeDrawableList(_keyLabelTexts);
            DisposeDrawableList(_sessionCounterTexts);
            DisposeDrawableList(_globalCounterTexts);
            DisposeDrawableList(_barShapePool);
            DisposeDrawableList(_barTimeTextPool);
            DisposeDrawableList(_statsTextPool);

            _view?.Dispose();
            if (_window != null)
            {
                _window.Closed -= OnClose;
                _window.Resized -= OnResized;
                _window.KeyPressed -= OnWindowKeyPressed;
                _window.Dispose();
                _window = null;
            }
        }

        private static void DisposeDrawableList<T>(List<T> list) where T : IDisposable
        {
            foreach (var item in list)
                item.Dispose();
            list.Clear();
        }
    }
}
