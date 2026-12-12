using System;
using System.IO;
using Xunit;

namespace KeyOverlay.Tests
{
    public class GlobalCountStoreTests : IDisposable
    {
        private readonly string _tempDir;

        public GlobalCountStoreTests()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "KeyOverlayTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
        }

        public void Dispose()
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }

        [Fact]
        public void SeparatesCountsByNKeyModeAndCapsLock()
        {
            string datPath = Path.Combine(_tempDir, "global_counts.dat");
            var store = new GlobalCountStore(datPath);

            store.IncrementLane("4K", "key1");
            store.IncrementLane("4K", "key1");
            store.IncrementLane("4K", "key2");
            store.IncrementLane("7K", "key1");
            store.IncrementLane("7K", "key5");
            store.IncrementCapsLock();
            store.IncrementCapsLock();
            store.IncrementCapsLock();
            store.Save();

            var reloaded = new GlobalCountStore(datPath);
            Assert.Equal(2, reloaded.GetLaneCount("4K", "key1"));
            Assert.Equal(1, reloaded.GetLaneCount("4K", "key2"));
            Assert.Equal(3, reloaded.GetModeTotal("4K"));

            Assert.Equal(1, reloaded.GetLaneCount("7K", "key1"));
            Assert.Equal(1, reloaded.GetLaneCount("7K", "key5"));
            Assert.Equal(2, reloaded.GetModeTotal("7K"));

            // CapsLock is stored under [Meta] and never contaminates gameplay mode totals
            Assert.Equal(3, reloaded.GetCapsLockCount());
            Assert.Equal(0, reloaded.GetLaneCount("4K", "CapsLock"));
            Assert.Equal(new[] { "4K", "7K" }, reloaded.GetModeTags());
        }

        [Fact]
        public void MigratesLegacyFlatCountsIntoActiveModeOnly()
        {
            string datPath = Path.Combine(_tempDir, "legacy.dat");
            File.WriteAllLines(datPath, new[]
            {
                "key1=150",
                "key2=240",
                "key3=310",
                "key4=400"
            });

            var store = new GlobalCountStore(datPath);
            Assert.True(store.EnsureLegacyMigrated("4K"));
            Assert.False(store.EnsureLegacyMigrated("7K"));
            store.Save();

            var reloaded = new GlobalCountStore(datPath);
            Assert.Equal(150, reloaded.GetLaneCount("4K", "key1"));
            Assert.Equal(1100, reloaded.GetModeTotal("4K"));
            Assert.Equal(0, reloaded.GetModeTotal("7K"));
        }

        [Fact]
        public void SupportsLarge64BitCountsAcrossSaveReload()
        {
            string datPath = Path.Combine(_tempDir, "large.dat");
            File.WriteAllLines(datPath, new[]
            {
                "[6K]",
                "key1=3000000000",
                "key2=2000000000",
                "[Meta]",
                "CapsLock=2500000000"
            });

            var store = new GlobalCountStore(datPath);
            store.IncrementLane("6K", "key1");
            store.IncrementCapsLock();
            store.Save();

            var reloaded = new GlobalCountStore(datPath);
            Assert.Equal(3_000_000_001L, reloaded.GetLaneCount("6K", "key1"));
            Assert.Equal(5_000_000_001L, reloaded.GetModeTotal("6K"));
            Assert.Equal(2_500_000_001L, reloaded.GetCapsLockCount());
            Assert.False(File.Exists(datPath + ".tmp"));
        }
    }
}
