using System.Collections.Generic;
using System.Linq;
using SFML.Graphics;
using Xunit;

namespace KeyOverlay.Tests
{
    public class LayoutEngineTests
    {
        public static IEnumerable<object[]> LayoutMatrix()
        {
            var sizes = new (uint w, uint h)[]
            {
                (160u, 260u),
                (240u, 480u),
                (445u, 1000u),
                (750u, 900u),
                (1280u, 360u),
                (300u, 1200u),
                (1920u, 1080u)
            };

            var keyConfigs = new uint[][]
            {
                new[] { 1u, 1u },
                new[] { 1u, 1u, 1u, 1u },
                new[] { 1u, 1u, 1u, 1u, 1u, 1u, 1u },
                new[] { 1u, 1u, 1u, 1u, 3u, 1u, 1u, 1u, 1u, 1u }
            };

            var flagCombos = new (bool session, bool global, bool stats, bool caps)[]
            {
                (true, true, true, true),
                (true, true, true, false),
                (true, false, true, false),
                (false, false, false, true),
                (false, false, false, false)
            };

            foreach (var (w, h) in sizes)
            {
                foreach (var keys in keyConfigs)
                {
                    foreach (var (s, g, st, c) in flagCombos)
                    {
                        yield return new object[] { w, h, keys, s, g, st, c };
                    }
                }
            }
        }

        [Theory]
        [MemberData(nameof(LayoutMatrix))]
        public void AllElementsStayWithinBoundsAndNeverOverlap(
            uint width,
            uint height,
            uint[] mults,
            bool showSession,
            bool showGlobal,
            bool showStats,
            bool showCaps)
        {
            var layout = LayoutEngine.Compute(new LayoutInput(
                width,
                height,
                mults,
                BaseKeySize: 70f,
                BaseMargin: 25f,
                BaseOutlineThickness: 5f,
                BaseBarSpeed: 600f,
                ShowSessionCounter: showSession,
                ShowGlobalCounter: showGlobal,
                ShowStatsText: showStats,
                ShowCapsLockCounter: showCaps));

            Assert.Equal(mults.Length, layout.Keys.Length);
            Assert.True(layout.BarAreaHeight >= height * 0.40f, $"BarAreaHeight {layout.BarAreaHeight} too small for H={height}");
            Assert.True(layout.EffectiveBarSpeed > 0f);

            // Key slots fit strictly inside [0, W] x [0, H] and do not overlap horizontally
            for (int i = 0; i < layout.Keys.Length; i++)
            {
                var slot = layout.Keys[i];
                Assert.True(slot.OuterBounds.Left >= -0.01f);
                Assert.True(slot.OuterBounds.Left + slot.OuterBounds.Width <= layout.WindowWidth + 0.01f);
                Assert.True(slot.OuterBounds.Top >= 0f);
                Assert.True(slot.OuterBounds.Top + slot.OuterBounds.Height <= layout.WindowHeight);
                Assert.InRange(slot.InnerBounds.Width / slot.InnerBounds.Height, mults[i] - 0.01f, mults[i] + 0.01f);

                if (i > 0)
                {
                    var prev = layout.Keys[i - 1].OuterBounds;
                    Assert.True(slot.OuterBounds.Left >= prev.Left + prev.Width - 0.01f);
                }
            }

            float keyBottom = layout.Keys.Max(k => k.OuterBounds.Top + k.OuterBounds.Height);

            // Per-key counter bands sit cleanly below keys and above footer without overlap
            float lastRowBottom = keyBottom;
            if (layout.HasSessionCounterRow)
            {
                float top = layout.SessionCounterY - layout.SessionCounterHeight * 0.5f;
                float bottom = layout.SessionCounterY + layout.SessionCounterHeight * 0.5f;
                Assert.True(top >= lastRowBottom - 0.01f);
                Assert.True(bottom <= layout.WindowHeight);
                lastRowBottom = bottom;
            }

            if (layout.HasGlobalCounterRow)
            {
                float top = layout.GlobalCounterY - layout.GlobalCounterHeight * 0.5f;
                float bottom = layout.GlobalCounterY + layout.GlobalCounterHeight * 0.5f;
                Assert.True(top >= lastRowBottom - 0.01f);
                Assert.True(bottom <= layout.WindowHeight);
                lastRowBottom = bottom;
            }

            // Stats footer cells stay inside bounds, below counters, and pairwise disjoint
            for (int i = 0; i < layout.StatsCells.Length; i++)
            {
                var cell = layout.StatsCells[i];
                Assert.True(cell.X >= 0f);
                Assert.True(cell.X + cell.MaxWidth <= layout.WindowWidth + 0.01f);
                Assert.True(cell.Y >= lastRowBottom - 0.01f);
                Assert.True(cell.Y + cell.Height <= layout.WindowHeight + 0.01f);

                for (int j = i + 1; j < layout.StatsCells.Length; j++)
                {
                    var other = layout.StatsCells[j];
                    var rectA = new FloatRect(cell.X, cell.Y, cell.MaxWidth, cell.Height);
                    var rectB = new FloatRect(other.X, other.Y, other.MaxWidth, other.Height);
                    Assert.False(rectA.Intersects(rectB), $"Stats cells {i} and {j} overlap");
                }
            }
        }

        [Fact]
        public void StatsFooter_AdaptsBetweenOneAndTwoColumnsWithWidth()
        {
            var mults = new[] { 1u, 1u, 1u, 1u };
            var wide = LayoutEngine.Compute(new LayoutInput(500u, 900u, mults, 70f, 25f, 5f, 600f, true, true, true, true));
            var narrow = LayoutEngine.Compute(new LayoutInput(200u, 900u, mults, 70f, 25f, 5f, 600f, true, true, true, true));

            Assert.Equal(2, wide.StatsColumns);
            Assert.Equal(1, narrow.StatsColumns);
            Assert.Equal(4, wide.StatsCells.Length);
            Assert.Equal(4, narrow.StatsCells.Length);
        }
    }
}
