using System;
using System.Collections.Generic;
using SFML.Graphics;

namespace KeyOverlay
{
    public readonly record struct LayoutInput(
        uint WindowWidth,
        uint WindowHeight,
        IReadOnlyList<uint> KeyWidthMultipliers,
        float BaseKeySize,
        float BaseMargin,
        float BaseOutlineThickness,
        float BaseBarSpeed,
        bool ShowSessionCounter,
        bool ShowGlobalCounter,
        bool ShowStatsText,
        bool ShowCapsLockCounter);

    public readonly record struct KeySlotLayout(
        FloatRect OuterBounds,
        FloatRect InnerBounds,
        float CenterX,
        float TopEdgeY,
        uint KeyLabelMaxFontSize,
        float KeyLabelMaxWidth,
        float CounterMaxWidth);

    public readonly record struct StatsCellLayout(
        float X,
        float Y,
        float MaxWidth,
        float Height,
        bool RightAlign);

    public sealed class OverlayLayout
    {
        public float WindowWidth { get; init; }
        public float WindowHeight { get; init; }
        public float Scale { get; init; }
        public float EffectiveBarSpeed { get; init; }
        public float OutlineThickness { get; init; }
        public float Margin { get; init; }
        public KeySlotLayout[] Keys { get; init; } = Array.Empty<KeySlotLayout>();
        public float KeyTopEdgeY { get; init; }
        public float BarAreaHeight { get; init; }
        public float FadeOverlayHeight { get; init; }
        public bool HasSessionCounterRow { get; init; }
        public float SessionCounterY { get; init; }
        public float SessionCounterHeight { get; init; }
        public uint SessionCounterFontSize { get; init; }
        public bool HasGlobalCounterRow { get; init; }
        public float GlobalCounterY { get; init; }
        public float GlobalCounterHeight { get; init; }
        public uint GlobalCounterFontSize { get; init; }
        public int StatsColumns { get; init; }
        public uint StatsFontSize { get; init; }
        public StatsCellLayout[] StatsCells { get; init; } = Array.Empty<StatsCellLayout>();
    }

    public static class LayoutEngine
    {
        public static int GetStatsItemCount(bool showStatsText, bool showGlobalCounter, bool showCapsLockCounter)
        {
            int count = 0;
            if (showStatsText)
            {
                count += 2; // KPS + Peak, Mode Session
                if (showGlobalCounter)
                    count += 1; // Mode Total
            }
            if (showCapsLockCounter)
                count += 1; // CapsLock
            return count;
        }

        public static float ComputeBaseReferenceWidth(
            IReadOnlyList<uint> keyWidthMultipliers,
            float baseKeySize,
            float baseMargin,
            float baseOutlineThickness)
        {
            if (keyWidthMultipliers == null || keyWidthMultipliers.Count == 0)
                return 240f;

            float width = baseMargin;
            for (int i = 0; i < keyWidthMultipliers.Count; i++)
            {
                uint mult = Math.Max(1u, keyWidthMultipliers[i]);
                width += baseKeySize * mult + baseOutlineThickness * 2f + baseMargin;
            }
            return Math.Max(120f, width);
        }

        public static OverlayLayout Compute(in LayoutInput input)
        {
            float W = Math.Max(120f, input.WindowWidth);
            float H = Math.Max(180f, input.WindowHeight);

            var mults = input.KeyWidthMultipliers;
            int n = mults?.Count ?? 0;
            if (n == 0)
            {
                return new OverlayLayout
                {
                    WindowWidth = W,
                    WindowHeight = H,
                    Scale = 1f,
                    EffectiveBarSpeed = input.BaseBarSpeed,
                    BarAreaHeight = H
                };
            }

            float baseKeySize = Math.Max(16f, input.BaseKeySize);
            float baseMargin = Math.Max(0f, input.BaseMargin);
            float baseOutline = Math.Max(0f, input.BaseOutlineThickness);
            float baseRefWidth = ComputeBaseReferenceWidth(mults, baseKeySize, baseMargin, baseOutline);

            int statsItemCount = GetStatsItemCount(
                input.ShowStatsText,
                input.ShowGlobalCounter,
                input.ShowCapsLockCounter);

            float estFooterRows = statsItemCount == 0 ? 0f : (statsItemCount > 2 ? 2f : (statsItemCount == 2 && baseRefWidth >= 380f ? 1f : statsItemCount));
            float unscaledCounters =
                (input.ShowSessionCounter ? 28f : 0f) +
                (input.ShowGlobalCounter ? 20f : 0f) +
                ((input.ShowSessionCounter || input.ShowGlobalCounter) ? 8f : 0f);
            float unscaledFooter = statsItemCount > 0 ? estFooterRows * 22f + 16f : 8f;
            float unscaledBottomStack = (baseKeySize + 2f * baseOutline) + unscaledCounters + unscaledFooter + 8f;

            float sx = W / baseRefWidth;
            float syMax = (0.55f * H) / Math.Max(1f, unscaledBottomStack);
            float scale = Math.Clamp(Math.Min(sx, syMax), 0.20f, 4.0f);
            float uiUnit = Math.Clamp((baseKeySize * scale) / 70f, 0.30f, 3.5f);

            // Compute footer geometry from bottom edge upward
            float outerPadX = Math.Clamp(MathF.Round(10f * uiUnit), 4f, 28f);
            float bottomPad = Math.Clamp(MathF.Round(6f * uiUnit), 3f, 20f);
            uint minReadableStatsFont = W >= 200f ? 10u : 8u;
            uint statsFontSize = (uint)Math.Clamp(MathF.Round(15f * uiUnit), minReadableStatsFont, 34f);
            float footerW = Math.Max(20f, W - 2f * outerPadX);

            int statsCols = (statsItemCount >= 2 && footerW >= Math.Max(300f, 25f * statsFontSize)) ? 2 : 1;
            int statsRows = statsItemCount == 0 ? 0 : (int)Math.Ceiling(statsItemCount / (double)statsCols);
            float statsLineStep = MathF.Round(statsFontSize * 1.38f);
            float statsHeight = statsRows * statsLineStep;

            float cursorY = H - bottomPad;
            var statsCells = new StatsCellLayout[statsItemCount];
            if (statsItemCount > 0)
            {
                float statsTopY = cursorY - statsHeight;
                float colGap = Math.Clamp(MathF.Round(10f * uiUnit), 4f, 24f);
                float col0W = statsCols == 2 ? Math.Max(10f, (footerW - colGap) * 0.50f) : footerW;
                float col1W = statsCols == 2 ? Math.Max(10f, footerW - colGap - col0W) : footerW;

                for (int idx = 0; idx < statsItemCount; idx++)
                {
                    int row = idx / statsCols;
                    int col = idx % statsCols;
                    float y = statsTopY + row * statsLineStep;

                    if (statsCols == 1)
                    {
                        statsCells[idx] = new StatsCellLayout(outerPadX, y, footerW, statsLineStep, false);
                    }
                    else if (col == 0)
                    {
                        statsCells[idx] = new StatsCellLayout(outerPadX, y, col0W, statsLineStep, false);
                    }
                    else
                    {
                        statsCells[idx] = new StatsCellLayout(outerPadX + col0W + colGap, y, col1W, statsLineStep, true);
                    }
                }

                cursorY = statsTopY - Math.Clamp(MathF.Round(8f * uiUnit), 4f, 18f);
            }

            // Per-key global counter row
            uint globalFontSize = (uint)Math.Clamp(MathF.Round(14f * uiUnit), 7f, 34f);
            float globalRowH = input.ShowGlobalCounter ? MathF.Round(globalFontSize * 1.35f) : 0f;
            float globalCounterY = 0f;
            if (input.ShowGlobalCounter)
            {
                globalCounterY = cursorY - globalRowH * 0.5f;
                cursorY -= globalRowH;
            }

            // Per-key session counter row
            uint sessionFontSize = (uint)Math.Clamp(MathF.Round(20f * uiUnit), 8f, 48f);
            float sessionRowH = input.ShowSessionCounter ? MathF.Round(sessionFontSize * 1.35f) : 0f;
            float sessionCounterY = 0f;
            if (input.ShowSessionCounter)
            {
                sessionCounterY = cursorY - sessionRowH * 0.5f;
                cursorY -= sessionRowH;
            }

            if (input.ShowSessionCounter || input.ShowGlobalCounter)
            {
                cursorY -= Math.Clamp(MathF.Round(6f * uiUnit), 3f, 16f);
            }

            // Horizontal key layout guaranteed to stay within [0, W]
            float outline = baseOutline <= 0f ? 0f : Math.Max(1f, MathF.Round(baseOutline * scale));
            float margin = baseMargin <= 0f ? 0f : Math.Max(1f, baseMargin * scale);
            float keyHeight = Math.Max(8f, baseKeySize * scale);

            float totalMult = 0f;
            for (int i = 0; i < n; i++)
                totalMult += Math.Max(1u, mults[i]);

            float overheadW = margin + n * (2f * outline + margin);
            if (overheadW + keyHeight * totalMult > W)
            {
                float ratio = W / Math.Max(1f, overheadW + keyHeight * totalMult);
                margin = baseMargin <= 0f ? 0f : Math.Max(1f, margin * ratio);
                outline = baseOutline <= 0f ? 0f : Math.Max(1f, MathF.Floor(outline * ratio));
                overheadW = margin + n * (2f * outline + margin);
                if (overheadW >= W - n * 4f)
                {
                    outline = baseOutline <= 0f ? 0f : Math.Min(outline, Math.Max(0f, MathF.Floor((W - n * 6f) / (2f * n))));
                    margin = Math.Max(0f, MathF.Floor((W - n * (2f * outline + 4f)) / (n + 1)));
                    overheadW = margin + n * (2f * outline + margin);
                }
                keyHeight = Math.Max(4f, (W - overheadW) / Math.Max(1f, totalMult));
            }

            // Vertical safety cap: preserve at least 42% height for bars when window is short
            float maxKeyBoxHeight = Math.Max(8f, cursorY - H * 0.42f);
            if (keyHeight + 2f * outline > maxKeyBoxHeight)
            {
                keyHeight = Math.Max(4f, maxKeyBoxHeight - 2f * outline);
            }

            float keyBottomOuterY = cursorY;
            float keyTopOuterY = Math.Max(20f, keyBottomOuterY - (keyHeight + 2f * outline));
            float innerTopY = keyTopOuterY + outline;

            float totalRowWidth = margin + totalMult * keyHeight + n * (2f * outline + margin);
            float xCursor = Math.Max(0f, (W - totalRowWidth) * 0.5f) + margin + outline;

            uint keyLabelMaxFont = (uint)Math.Clamp(MathF.Round(keyHeight * 0.36f), 6f, 64f);
            var keySlots = new KeySlotLayout[n];
            for (int i = 0; i < n; i++)
            {
                uint mult = Math.Max(1u, mults[i]);
                float innerWidth = keyHeight * mult;
                var innerBounds = new FloatRect(xCursor, innerTopY, innerWidth, keyHeight);
                var outerBounds = new FloatRect(
                    xCursor - outline,
                    keyTopOuterY,
                    innerWidth + 2f * outline,
                    keyHeight + 2f * outline);

                float maxLabelW = Math.Max(4f, innerWidth - Math.Max(4f, 6f * uiUnit));
                float maxCounterW = Math.Max(6f, outerBounds.Width + margin * 0.7f);

                keySlots[i] = new KeySlotLayout(
                    outerBounds,
                    innerBounds,
                    xCursor + innerWidth * 0.5f,
                    keyTopOuterY,
                    keyLabelMaxFont,
                    maxLabelW,
                    maxCounterW);

                xCursor += innerWidth + 2f * outline + margin;
            }

            float barAreaHeight = Math.Max(20f, keyTopOuterY);
            float fadeHeight = Math.Clamp(barAreaHeight * 0.45f, 16f, barAreaHeight * 0.75f);
            float effectiveScale = keyHeight / baseKeySize;

            return new OverlayLayout
            {
                WindowWidth = W,
                WindowHeight = H,
                Scale = effectiveScale,
                EffectiveBarSpeed = Math.Max(20f, input.BaseBarSpeed * effectiveScale),
                OutlineThickness = outline,
                Margin = margin,
                Keys = keySlots,
                KeyTopEdgeY = keyTopOuterY,
                BarAreaHeight = barAreaHeight,
                FadeOverlayHeight = fadeHeight,
                HasSessionCounterRow = input.ShowSessionCounter,
                SessionCounterY = sessionCounterY,
                SessionCounterHeight = sessionRowH,
                SessionCounterFontSize = sessionFontSize,
                HasGlobalCounterRow = input.ShowGlobalCounter,
                GlobalCounterY = globalCounterY,
                GlobalCounterHeight = globalRowH,
                GlobalCounterFontSize = globalFontSize,
                StatsColumns = statsCols,
                StatsFontSize = statsFontSize,
                StatsCells = statsCells
            };
        }
    }
}
