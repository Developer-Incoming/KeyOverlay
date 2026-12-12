using System;
using System.Globalization;
using System.IO;
using System.Linq;
using SFML.Graphics;
using SFML.System;

namespace KeyOverlay
{
    public readonly record struct BarRenderInfo(
        float TopY,
        float BottomY,
        float VisualHeight,
        double HoldMs);

    public readonly record struct BarLabelRenderInfo(
        float CenterX,
        float CenterY,
        string Text,
        uint FontSize,
        bool InsideBar);

    public static class CreateItems
    {
        public static readonly Font _font = new(
            AppPaths.ResolveExistingOrDefault(Path.Combine("Resources", "consolab.ttf")));

        public static void ConfigureCenteredText(
            Text text,
            string content,
            uint maxFontSize,
            float maxWidth,
            float centerX,
            float centerY,
            Color color,
            uint minFontSize = 6,
            float outlineThickness = 0f,
            Color? outlineColor = null)
        {
            text.Font = _font;
            text.DisplayedString = content ?? string.Empty;
            text.Style = Text.Styles.Bold;
            text.FillColor = color;
            text.OutlineThickness = outlineThickness;
            text.OutlineColor = outlineColor ?? new Color(0, 0, 0, 210);
            text.CharacterSize = Math.Max(minFontSize, maxFontSize);

            var bounds = text.GetLocalBounds();
            if (maxWidth > 0f && bounds.Width > maxWidth && text.CharacterSize > minFontSize)
            {
                uint estimated = (uint)Math.Max(minFontSize, Math.Floor(text.CharacterSize * (maxWidth / bounds.Width)));
                text.CharacterSize = estimated;
                bounds = text.GetLocalBounds();
                while (text.CharacterSize > minFontSize && bounds.Width > maxWidth)
                {
                    text.CharacterSize--;
                    bounds = text.GetLocalBounds();
                }
            }

            text.Origin = new Vector2f(bounds.Left + bounds.Width * 0.5f, bounds.Top + bounds.Height * 0.5f);
            text.Position = new Vector2f(centerX, centerY);
        }

        public static void ConfigureStatsText(
            Text text,
            string content,
            uint maxFontSize,
            in StatsCellLayout cell,
            Color color,
            uint minFontSize = 7)
        {
            text.Font = _font;
            text.DisplayedString = content ?? string.Empty;
            text.Style = Text.Styles.Bold;
            text.FillColor = color;
            text.OutlineThickness = 0f;
            text.CharacterSize = Math.Max(minFontSize, maxFontSize);

            var bounds = text.GetLocalBounds();
            if (cell.MaxWidth > 0f && bounds.Width > cell.MaxWidth && text.CharacterSize > minFontSize)
            {
                uint estimated = (uint)Math.Max(minFontSize, Math.Floor(text.CharacterSize * (cell.MaxWidth / bounds.Width)));
                text.CharacterSize = estimated;
                bounds = text.GetLocalBounds();
                while (text.CharacterSize > minFontSize && bounds.Width > cell.MaxWidth)
                {
                    text.CharacterSize--;
                    bounds = text.GetLocalBounds();
                }
            }

            float centerY = cell.Y + cell.Height * 0.5f;
            if (cell.RightAlign)
            {
                text.Origin = new Vector2f(bounds.Left + bounds.Width, bounds.Top + bounds.Height * 0.5f);
                text.Position = new Vector2f(cell.X + cell.MaxWidth, centerY);
            }
            else
            {
                text.Origin = new Vector2f(bounds.Left, bounds.Top + bounds.Height * 0.5f);
                text.Position = new Vector2f(cell.X, centerY);
            }
        }

        public static BarRenderInfo ComputeBarRenderInfo(
            KeyBar bar,
            long nowTicks,
            float keyTopEdgeY,
            float effectiveBarSpeed)
        {
            double startElapsedSec = bar.StartTicks <= nowTicks
                ? HighResClock.TicksToSeconds(nowTicks - bar.StartTicks)
                : 0.0;
            double endElapsedSec = bar.EndTicks.HasValue && bar.EndTicks.Value <= nowTicks
                ? HighResClock.TicksToSeconds(nowTicks - bar.EndTicks.Value)
                : 0.0;

            float exactTopY = keyTopEdgeY - (float)(startElapsedSec * effectiveBarSpeed);
            float bottomY = keyTopEdgeY - (float)(endElapsedSec * effectiveBarSpeed);
            float exactHeight = Math.Max(0f, bottomY - exactTopY);
            float visualHeight = Math.Max(exactHeight, 2f);
            float visualTopY = bottomY - visualHeight;

            return new BarRenderInfo(
                visualTopY,
                bottomY,
                visualHeight,
                bar.GetDurationMs(nowTicks));
        }

        public static bool TryComputeNonOverlappingBarLabel(
            in BarRenderInfo barInfo,
            uint fontSize,
            ref float occupiedTopY,
            out BarLabelRenderInfo placement,
            float laneCenterX = 0f)
        {
            float approxLabelHeight = fontSize * 1.05f;
            bool inside = barInfo.VisualHeight >= approxLabelHeight + 8f;
            float centerY = inside
                ? barInfo.BottomY - approxLabelHeight * 0.5f - 4f
                : barInfo.TopY - approxLabelHeight * 0.5f - 3f;

            float labelTopY = centerY - approxLabelHeight * 0.5f;
            float labelBottomY = centerY + approxLabelHeight * 0.5f;

            if (labelBottomY + 2f > occupiedTopY || labelTopY < -approxLabelHeight)
            {
                placement = default;
                return false;
            }

            occupiedTopY = Math.Min(occupiedTopY, labelTopY);
            placement = new BarLabelRenderInfo(
                laneCenterX,
                centerY,
                KeyBar.FormatHoldMs(barInfo.HoldMs),
                fontSize,
                inside);
            return true;
        }

        public static Color CreateColor(string s)
            => CreateColor(s, Color.White);

        public static Color CreateColor(string s, Color fallback)
        {
            if (string.IsNullOrWhiteSpace(s))
                return fallback;

            var parts = s.Split(',')
                .Select(p => int.Parse(p.Trim(), CultureInfo.InvariantCulture))
                .Select(v => (byte)Math.Clamp(v, 0, 255))
                .ToArray();

            if (parts.Length == 3)
                return new Color(parts[0], parts[1], parts[2], 255);
            if (parts.Length >= 4)
                return new Color(parts[0], parts[1], parts[2], parts[3]);

            throw new FormatException($"Invalid RGBA color string: '{s}'");
        }
    }
}
