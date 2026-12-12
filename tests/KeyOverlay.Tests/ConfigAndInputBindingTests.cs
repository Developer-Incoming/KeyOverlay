using System;
using System.IO;
using SFML.Window;
using Xunit;

namespace KeyOverlay.Tests
{
    public class ConfigAndInputBindingTests : IDisposable
    {
        private readonly string _tempDir;

        public ConfigAndInputBindingTests()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "KeyOverlayCfgTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
        }

        public void Dispose()
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }

        [Theory]
        [InlineData("A", InputKind.KeyboardKey, Keyboard.Key.A, Mouse.Button.Left, "A")]
        [InlineData("a", InputKind.KeyboardKey, Keyboard.Key.A, Mouse.Button.Left, "A")]
        [InlineData("Semicolon", InputKind.KeyboardKey, Keyboard.Key.Semicolon, Mouse.Button.Left, "Semicolon")]
        [InlineData("SemiColon", InputKind.KeyboardKey, Keyboard.Key.Semicolon, Mouse.Button.Left, "Semicolon")]
        [InlineData("CapsLock", InputKind.CapsLock, Keyboard.Key.Unknown, Mouse.Button.Left, "CapsLock")]
        [InlineData("caps", InputKind.CapsLock, Keyboard.Key.Unknown, Mouse.Button.Left, "CapsLock")]
        [InlineData("mLeft", InputKind.MouseButton, Keyboard.Key.Unknown, Mouse.Button.Left, "mLeft")]
        [InlineData("mXButton2", InputKind.MouseButton, Keyboard.Key.Unknown, Mouse.Button.XButton2, "mXButton2")]
        public void InputBinding_ParsesKeyboardMouseAndCapsLock(
            string raw,
            InputKind expectedKind,
            Keyboard.Key expectedKey,
            Mouse.Button expectedMouse,
            string expectedCanonical)
        {
            var parsed = InputBinding.Parse(raw);
            Assert.Equal(expectedKind, parsed.Kind);
            Assert.Equal(expectedKey, parsed.KeyboardKey);
            Assert.Equal(expectedMouse, parsed.MouseButton);
            Assert.Equal(expectedCanonical, parsed.CanonicalName);
        }

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("1")]
        [InlineData("-1")]
        [InlineData("m0")]
        [InlineData("Unknown")]
        [InlineData("KeyCount")]
        [InlineData("NotARealKey")]
        [InlineData("mNotAMouseButton")]
        public void InputBinding_RejectsNumericTrapAndInvalidKeys(string raw)
        {
            Assert.Throws<InvalidOperationException>(() => InputBinding.Parse(raw));
        }

        [Fact]
        public void Config_SupportsLegacyKeysAndDisplayEqualsSign()
        {
            string cfgPath = Path.Combine(_tempDir, "legacy.ini");
            File.WriteAllText(cfgPath, """
                ; Comment line
                [General]
                height=900
                fps=240
                capsLockCounter=yes

                [Keys]
                key1=A
                key2=Equal
                key3=mLeft
                key4=CapsLock

                [Display]
                key2==
                """);

            using var cfg = new Config(cfgPath, enableWatcher: false);
            Assert.Equal("4K", cfg.ActiveModeTag);
            Assert.Equal(4, cfg.ActiveGameplayKeyCount);
            Assert.Equal("=", cfg.GetLaneDisplay("key2"));
            Assert.True(cfg.GetBool("capsLockCounter"));
            Assert.Equal(900, cfg.GetInt("height", 1000));
            Assert.Equal(240u, cfg.GetUInt("fps", 180u));
        }

        [Fact]
        public void Config_SupportsMultiModePresetsWithLayeredOverridesAndPersistsCycle()
        {
            string cfgPath = Path.Combine(_tempDir, "presets.ini");
            File.WriteAllText(cfgPath, """
                ; Preserve this header comment
                [General]
                height=1000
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

                [Display]
                key1=BASE1

                [Display:7K]
                key4=SPC
                """);

            using var cfg = new Config(cfgPath, enableWatcher: false);
            Assert.Equal(new[] { "4K", "7K" }, cfg.AvailablePresets);
            Assert.Equal("4K", cfg.ActivePresetName);
            Assert.Equal("4K", cfg.ActiveModeTag);
            Assert.Equal("BASE1", cfg.GetLaneDisplay("key1"));

            Assert.True(cfg.CyclePreset(1));
            Assert.Equal("7K", cfg.ActivePresetName);
            Assert.Equal("7K", cfg.ActiveModeTag);
            Assert.Equal(7, cfg.ActiveGameplayKeyCount);
            Assert.Equal("SPC", cfg.GetLaneDisplay("key4"));
            Assert.Equal("BASE1", cfg.GetLaneDisplay("key1"));

            // Reload from disk verifies keyMode=7K persisted while comments stayed intact
            string raw = File.ReadAllText(cfgPath);
            Assert.Contains("; Preserve this header comment", raw);
            Assert.Contains("keyMode=7K", raw);

            using var reloaded = new Config(cfgPath, enableWatcher: false);
            Assert.Equal("7K", reloaded.ActivePresetName);
            Assert.Equal(7, reloaded.ActiveGameplayKeyCount);
        }
    }
}
