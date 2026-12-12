using System;
using System.Diagnostics;

namespace KeyOverlay
{
    public static class HighResClock
    {
        public static long NowTicks => Stopwatch.GetTimestamp();

        public static double TicksToSeconds(long deltaTicks)
            => (double)deltaTicks / Stopwatch.Frequency;

        public static double TicksToMilliseconds(long deltaTicks)
            => (double)deltaTicks * 1000.0 / Stopwatch.Frequency;

        public static long SecondsToTicks(double seconds)
            => (long)Math.Round(seconds * Stopwatch.Frequency);

        public static long MillisecondsToTicks(double ms)
            => (long)Math.Round(ms * Stopwatch.Frequency / 1000.0);
    }
}
