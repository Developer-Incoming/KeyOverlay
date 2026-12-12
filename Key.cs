using System;
using System.Collections.Generic;
using System.Globalization;
using SFML.Graphics;

namespace KeyOverlay
{
    public sealed class KeyBar
    {
        public long StartTicks { get; }
        public long? EndTicks { get; set; }

        public KeyBar(long startTicks)
        {
            StartTicks = startTicks;
        }

        public double GetDurationMs(long nowTicks)
        {
            long end = EndTicks ?? nowTicks;
            long delta = end - StartTicks;
            return delta > 0 ? HighResClock.TicksToMilliseconds(delta) : 0.0;
        }

        public static string FormatHoldMs(double holdMs)
        {
            double clamped = holdMs < 0.0 ? 0.0 : holdMs;
            return clamped < 9.95
                ? clamped.ToString("F1", CultureInfo.InvariantCulture) + "ms"
                : clamped.ToString("F0", CultureInfo.InvariantCulture) + "ms";
        }
    }

    public sealed class Key
    {
        public InputBinding Binding { get; }
        public string KeyName { get; set; }
        public string KeyLetter { get; set; }
        public Color OutlineColor { get; private set; }
        public Color PressedFillColor { get; private set; }
        public uint SizeMultiplier { get; private set; } = 1;

        public bool IsPressed { get; private set; }
        public long LastPressTicks { get; private set; }
        public long LastReleaseTicks { get; private set; }
        public long SessionCounter { get; set; }
        public long GlobalCounter { get; set; }
        public List<KeyBar> Bars { get; } = new();
        public KeyBar ActiveBar { get; private set; }

        public Key(string rawKey)
        {
            Binding = InputBinding.Parse(rawKey);
            KeyName = rawKey?.Trim() ?? string.Empty;
            KeyLetter = Binding.DefaultDisplay;
            SetColor(Color.White);
        }

        public void SetKeyLetter(string key)
        {
            if (key != null)
                KeyLetter = key;
        }

        public void SetColor(Color c)
        {
            OutlineColor = c;
            byte pressedAlpha = (byte)Math.Clamp((int)Math.Round(c.A / 1.618), 0, 255);
            PressedFillColor = new Color(c.R, c.G, c.B, pressedAlpha);
        }

        public void SetSize(uint size)
        {
            SizeMultiplier = Math.Max(1u, size);
        }

        public void OnPress(long timestampTicks)
        {
            if (IsPressed)
                return;

            IsPressed = true;
            LastPressTicks = timestampTicks;
            SessionCounter++;

            var bar = new KeyBar(timestampTicks);
            Bars.Add(bar);
            ActiveBar = bar;
        }

        public void OnRelease(long timestampTicks)
        {
            if (!IsPressed)
                return;

            IsPressed = false;
            long releaseTicks = timestampTicks >= LastPressTicks ? timestampTicks : LastPressTicks;
            LastReleaseTicks = releaseTicks;

            if (ActiveBar != null)
            {
                ActiveBar.EndTicks = releaseTicks;
                ActiveBar = null;
            }
        }

        public void ResetSession()
        {
            IsPressed = false;
            LastPressTicks = 0;
            LastReleaseTicks = 0;
            SessionCounter = 0;
            Bars.Clear();
            ActiveBar = null;
        }
    }
}
