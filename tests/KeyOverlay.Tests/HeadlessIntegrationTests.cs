using System;
using System.IO;
using Xunit;

namespace KeyOverlay.Tests
{
    public class HeadlessIntegrationTests : IDisposable
    {
        private readonly string _tempDir;

        public HeadlessIntegrationTests()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "KeyOverlayIntTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
        }

        public void Dispose()
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }

        [Fact]
        public void EndToEnd_AppWindow_CountsTimingPresetsCapsLockResizeAndPersistence()
        {
            bool hasDisplay = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"));

            string cfgPath = Path.Combine(_tempDir, "config.ini");
            string datPath = Path.Combine(_tempDir, "global_counts.dat");

            File.WriteAllText(cfgPath, """
                [General]
                height=800
                keySize=70
                keyFadeTime=7
                barSpeed=600
                backgroundColor=0,0,0,255
                margin=25
                outlineThickness=5
                fading=yes
                counter=yes
                globalCounter=yes
                showStatsText=yes
                showBarTime=yes
                capsLockCounter=yes
                fps=180
                keyMode=4K

                [Keys:4K]
                key1=A
                key2=S
                key3=Semicolon
                key4=Quote

                [Keys:7K]
                key1=S
                key2=D
                key3=F
                key4=Space
                key5=J
                key6=K
                key7=L
                """);

            using var monitor = new InputMonitor(startMonitorThread: false);
            using var app = new AppWindow(
                cfgPath,
                datPath,
                inputMonitor: monitor,
                createWindow: hasDisplay,
                enableConfigWatcher: false);

            Assert.Equal("4K", app.ActiveModeTag);
            Assert.Equal(4, app.Keys.Count);

            long t0 = HighResClock.NowTicks;
            var keyA = InputBinding.Parse("A");
            var keyS = InputBinding.Parse("S");
            var caps = InputBinding.CapsLock;

            // Simulate 12.5ms tap on A, 4.2ms tap on S, and 2 CapsLock taps
            monitor.EnqueueSimulated(keyA, true, t0);
            monitor.EnqueueSimulated(keyA, false, t0 + HighResClock.MillisecondsToTicks(12.5));
            monitor.EnqueueSimulated(keyS, true, t0 + HighResClock.MillisecondsToTicks(20.0));
            monitor.EnqueueSimulated(keyS, false, t0 + HighResClock.MillisecondsToTicks(24.2));
            monitor.EnqueueSimulated(caps, true, t0 + HighResClock.MillisecondsToTicks(30.0));
            monitor.EnqueueSimulated(caps, false, t0 + HighResClock.MillisecondsToTicks(35.0));
            monitor.EnqueueSimulated(caps, true, t0 + HighResClock.MillisecondsToTicks(40.0));
            monitor.EnqueueSimulated(caps, false, t0 + HighResClock.MillisecondsToTicks(45.0));

            app.StepOnce(t0 + HighResClock.MillisecondsToTicks(60.0));

            // CapsLock must NOT inflate gameplay KPS, Peak KPS, 4K Session, or 4K Total
            Assert.Equal(2, app.ActiveSessionTotal);
            Assert.Equal(2, app.ActiveGlobalModeTotal);
            Assert.Equal(2, app.GetLiveKps(t0 + HighResClock.MillisecondsToTicks(60.0)));
            Assert.Equal(2, app.PeakKps);
            Assert.Equal(2, app.CapsLockSessionCount);
            Assert.Equal(2, app.CapsLockGlobalCount);

            Assert.Single(app.Keys[0].Bars);
            Assert.InRange(app.Keys[0].Bars[0].GetDurationMs(t0 + HighResClock.MillisecondsToTicks(60.0)), 12.4, 12.6);
            Assert.Single(app.Keys[1].Bars);
            Assert.InRange(app.Keys[1].Bars[0].GetDurationMs(t0 + HighResClock.MillisecondsToTicks(60.0)), 4.1, 4.3);

            // Resize across diverse resolutions and render frames
            app.SimulateResize(240u, 480u);
            app.RenderFrame(t0 + HighResClock.MillisecondsToTicks(70.0));
            Assert.Equal(1, app.CurrentLayout.StatsColumns);

            app.SimulateResize(900u, 500u);
            app.RenderFrame(t0 + HighResClock.MillisecondsToTicks(80.0));
            Assert.Equal(2, app.CurrentLayout.StatsColumns);

            // Switch to 7K preset: isolated session/global counts for 7K
            Assert.True(app.SwitchPreset(1));
            Assert.Equal("7K", app.ActiveModeTag);
            Assert.Equal(7, app.Keys.Count);
            Assert.Equal(0, app.ActiveSessionTotal);
            Assert.Equal(0, app.ActiveGlobalModeTotal);

            var keySpace = InputBinding.Parse("Space");
            monitor.EnqueueSimulated(keySpace, true, t0 + HighResClock.MillisecondsToTicks(90.0));
            monitor.EnqueueSimulated(keySpace, false, t0 + HighResClock.MillisecondsToTicks(96.0));
            app.StepOnce(t0 + HighResClock.MillisecondsToTicks(100.0));

            Assert.Equal(1, app.ActiveSessionTotal);
            Assert.Equal(1, app.ActiveGlobalModeTotal);

            // Switch back to 4K: 4K session & global preserved independently
            Assert.True(app.SwitchPreset(1));
            Assert.Equal("4K", app.ActiveModeTag);
            Assert.Equal(2, app.ActiveSessionTotal);
            Assert.Equal(2, app.ActiveGlobalModeTotal);

            // Reset active session clears 4K session & CapsLock session without erasing global counts
            app.ResetActiveSession();
            Assert.Equal(0, app.ActiveSessionTotal);
            Assert.Equal(0, app.PeakKps);
            Assert.Equal(0, app.CapsLockSessionCount);
            Assert.Equal(2, app.ActiveGlobalModeTotal);
            Assert.Equal(2, app.CapsLockGlobalCount);

            app.SaveGlobalCounts();
            var verifiedStore = new GlobalCountStore(datPath);
            Assert.Equal(2, verifiedStore.GetModeTotal("4K"));
            Assert.Equal(1, verifiedStore.GetModeTotal("7K"));
            Assert.Equal(2, verifiedStore.GetCapsLockCount());
        }
    }
}
