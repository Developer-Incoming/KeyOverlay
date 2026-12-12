using System;
using Xunit;

namespace KeyOverlay.Tests
{
    public class TimingAndBarTests
    {
        [Theory]
        [InlineData(0.0, "0.0ms")]
        [InlineData(0.84, "0.8ms")]
        [InlineData(4.24, "4.2ms")]
        [InlineData(9.94, "9.9ms")]
        [InlineData(9.96, "10ms")]
        [InlineData(24.4, "24ms")]
        [InlineData(24.6, "25ms")]
        [InlineData(150.2, "150ms")]
        public void FormatHoldMs_UsesOneDecimalUnderTenMsAndWholeMsAbove(double holdMs, string expected)
        {
            Assert.Equal(expected, KeyBar.FormatHoldMs(holdMs));
        }

        [Fact]
        public void KeyBar_DurationIsExactInTicks_IndependentOfVisualClampAndBarSpeed()
        {
            long start = HighResClock.MillisecondsToTicks(10_000.0);
            long end = start + HighResClock.MillisecondsToTicks(0.8);

            var key = new Key("A");
            key.OnPress(start);
            key.OnRelease(end);

            Assert.Single(key.Bars);
            var bar = key.Bars[0];
            double durationMs = bar.GetDurationMs(end + HighResClock.MillisecondsToTicks(500.0));
            Assert.InRange(durationMs, 0.79, 0.81);
            Assert.Equal("0.8ms", KeyBar.FormatHoldMs(durationMs));

            // Even at low barSpeed where exact pixel height < 2px, visual height clamps to 2px while HoldMs stays 0.8ms
            long renderNow = end + HighResClock.MillisecondsToTicks(100.0); // 0.1s after release
            var infoSlow = CreateItems.ComputeBarRenderInfo(bar, renderNow, keyTopEdgeY: 800f, effectiveBarSpeed: 200f);
            Assert.Equal(2f, infoSlow.VisualHeight);
            Assert.Equal(780f, infoSlow.BottomY, precision: 2); // 800 - 0.1 * 200
            Assert.InRange(infoSlow.HoldMs, 0.79, 0.81);

            var infoFast = CreateItems.ComputeBarRenderInfo(bar, renderNow, keyTopEdgeY: 800f, effectiveBarSpeed: 1200f);
            Assert.Equal(680f, infoFast.BottomY, precision: 2); // 800 - 0.1 * 1200
            Assert.InRange(infoFast.HoldMs, 0.79, 0.81);
        }

        [Fact]
        public void KeyBar_ActiveHoldPinsBottomToKeyTopEdge()
        {
            long start = HighResClock.MillisecondsToTicks(5_000.0);
            var key = new Key("S");
            key.OnPress(start);

            long frame1 = start + HighResClock.MillisecondsToTicks(25.0);
            var info1 = CreateItems.ComputeBarRenderInfo(key.Bars[0], frame1, keyTopEdgeY: 700f, effectiveBarSpeed: 600f);
            Assert.Equal(700f, info1.BottomY, precision: 2);
            Assert.InRange(info1.VisualHeight, 14.9f, 15.1f); // 0.025s * 600 = 15px
            Assert.InRange(info1.HoldMs, 24.9, 25.1);

            // Release between frames at 37.5ms; render at 50ms
            long release = start + HighResClock.MillisecondsToTicks(37.5);
            key.OnRelease(release);

            long frame2 = start + HighResClock.MillisecondsToTicks(50.0);
            var info2 = CreateItems.ComputeBarRenderInfo(key.Bars[0], frame2, keyTopEdgeY: 700f, effectiveBarSpeed: 600f);
            // Bottom moved up for 12.5ms = 7.5px; height = 37.5ms * 600 = 22.5px
            Assert.InRange(info2.BottomY, 692.4f, 692.6f);
            Assert.InRange(info2.VisualHeight, 22.4f, 22.6f);
            Assert.InRange(info2.HoldMs, 37.4, 37.6);
        }

        [Fact]
        public void BarLabelCollisionFilter_SkipsOverlappingLabelsOnRapidJacks()
        {
            long baseTicks = HighResClock.MillisecondsToTicks(1_000.0);
            var key = new Key("A");

            // Three rapid 4ms taps spaced 8ms apart (4ms gap between bars -> ~2.4px at 600 px/s)
            for (int i = 0; i < 3; i++)
            {
                long p = baseTicks + HighResClock.MillisecondsToTicks(i * 8.0);
                key.OnPress(p);
                key.OnRelease(p + HighResClock.MillisecondsToTicks(4.0));
            }

            long nowTicks = baseTicks + HighResClock.MillisecondsToTicks(30.0);
            float occupiedTopY = 800f;
            int drawnCount = 0;

            for (int i = key.Bars.Count - 1; i >= 0; i--)
            {
                var info = CreateItems.ComputeBarRenderInfo(key.Bars[i], nowTicks, 800f, 600f);
                if (CreateItems.TryComputeNonOverlappingBarLabel(info, fontSize: 13, ref occupiedTopY, out _))
                    drawnCount++;
            }

            // Newest tap draws, tightly packed overlapping older taps are skipped cleanly
            Assert.Equal(1, drawnCount);

            // Spaced-out taps (80ms apart = 48px at 600 px/s) all draw without collision
            var keySpaced = new Key("S");
            for (int i = 0; i < 3; i++)
            {
                long p = baseTicks + HighResClock.MillisecondsToTicks(i * 80.0);
                keySpaced.OnPress(p);
                keySpaced.OnRelease(p + HighResClock.MillisecondsToTicks(15.0));
            }

            long nowSpaced = baseTicks + HighResClock.MillisecondsToTicks(250.0);
            float occupiedSpaced = 800f;
            int spacedDrawn = 0;
            for (int i = keySpaced.Bars.Count - 1; i >= 0; i--)
            {
                var info = CreateItems.ComputeBarRenderInfo(keySpaced.Bars[i], nowSpaced, 800f, 600f);
                if (CreateItems.TryComputeNonOverlappingBarLabel(info, fontSize: 13, ref occupiedSpaced, out _))
                    spacedDrawn++;
            }

            Assert.Equal(3, spacedDrawn);
        }

        [Fact]
        public void Key_IgnoresDuplicatePressesAndClampsOutOfOrderRelease()
        {
            long t1 = HighResClock.MillisecondsToTicks(1_000.0);
            var key = new Key("D");
            key.OnPress(t1);
            key.OnPress(t1 + HighResClock.MillisecondsToTicks(5.0)); // Ignored while held
            Assert.Equal(1, key.SessionCounter);
            Assert.Single(key.Bars);

            // Out-of-order release earlier than press clamps safely to LastPressTicks
            key.OnRelease(t1 - HighResClock.MillisecondsToTicks(5.0));
            Assert.False(key.IsPressed);
            Assert.Equal(0.0, key.Bars[0].GetDurationMs(t1));
        }
    }
}
