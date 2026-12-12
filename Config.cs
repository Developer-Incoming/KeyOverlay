using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace KeyOverlay
{
    public sealed class Config : IDisposable
    {
        public const string DefaultPresetName = "Default";

        private readonly string _path;
        private readonly object _gate = new();
        private Dictionary<string, Dictionary<string, string>> _sections = new(StringComparer.OrdinalIgnoreCase);
        private FileSystemWatcher _watcher;
        private volatile bool _pendingReload;
        private long _lastWatcherChangeTicks;
        private long _suppressWatcherUntilTicks;

        public string FilePath => _path;
        public string ActivePresetName { get; private set; } = DefaultPresetName;
        public IReadOnlyList<string> AvailablePresets { get; private set; } = Array.Empty<string>();
        public Dictionary<string, string> ActiveKeys { get; private set; } = new(StringComparer.OrdinalIgnoreCase);
        public int ActiveGameplayKeyCount => ActiveKeys.Count;
        public string ActiveModeTag => $"{ActiveGameplayKeyCount}K";

        public Config(string name = "config.ini", bool enableWatcher = true)
        {
            _path = AppPaths.ResolveExistingOrDefault(name);
            Load();

            if (enableWatcher)
            {
                StartWatcher();
            }
        }

        public Dictionary<string, string> this[string section]
        {
            get
            {
                lock (_gate)
                {
                    if (_sections.TryGetValue(section, out var dict))
                        return dict;
                    return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                }
            }
        }

        public Dictionary<string, string> General => this["General"];

        public void Load()
        {
            lock (_gate)
            {
                var parsed = ParseIni(_path);
                ValidateAndResolve(parsed, requestedModeOverride: null);
                _sections = parsed;
            }
        }

        public bool PollReloadIfDue()
        {
            if (!_pendingReload)
                return false;

            long now = HighResClock.NowTicks;
            if (now < _suppressWatcherUntilTicks)
            {
                _pendingReload = false;
                return false;
            }

            if (HighResClock.TicksToMilliseconds(now - _lastWatcherChangeTicks) < 150.0)
                return false;

            _pendingReload = false;
            try
            {
                Load();
                return true;
            }
            catch (IOException)
            {
                // Transient lock while editor finishes writing; retry on next poll.
                _lastWatcherChangeTicks = HighResClock.NowTicks;
                _pendingReload = true;
                return false;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Config reload skipped due to error: {ex.Message}");
                return false;
            }
        }

        public bool CyclePreset(int direction)
        {
            lock (_gate)
            {
                if (AvailablePresets.Count <= 1)
                    return false;

                int currentIdx = -1;
                for (int i = 0; i < AvailablePresets.Count; i++)
                {
                    if (AvailablePresets[i].Equals(ActivePresetName, StringComparison.OrdinalIgnoreCase))
                    {
                        currentIdx = i;
                        break;
                    }
                }

                if (currentIdx < 0)
                    currentIdx = 0;

                int nextIdx = ((currentIdx + direction) % AvailablePresets.Count + AvailablePresets.Count) % AvailablePresets.Count;
                string nextPreset = AvailablePresets[nextIdx];

                ValidateAndResolve(_sections, requestedModeOverride: nextPreset);
                _sections["General"]["keyMode"] = ActivePresetName;
                PersistKeyModeToFile(ActivePresetName);
                return true;
            }
        }

        public bool SetPreset(string presetName)
        {
            lock (_gate)
            {
                if (string.IsNullOrWhiteSpace(presetName))
                    return false;

                ValidateAndResolve(_sections, requestedModeOverride: presetName);
                _sections["General"]["keyMode"] = ActivePresetName;
                PersistKeyModeToFile(ActivePresetName);
                return true;
            }
        }

        public string GetLaneDisplay(string laneKey)
            => GetLayeredLaneSetting("Display", laneKey);

        public string GetLaneColor(string laneKey)
            => GetLayeredLaneSetting("Colors", laneKey);

        public string GetLaneSize(string laneKey)
            => GetLayeredLaneSetting("Size", laneKey);

        public bool GetBool(string key, bool defaultValue = false)
        {
            lock (_gate)
            {
                if (!_sections.TryGetValue("General", out var general) ||
                    !general.TryGetValue(key, out string raw))
                {
                    return defaultValue;
                }

                if (raw.Equals("yes", StringComparison.OrdinalIgnoreCase) ||
                    raw.Equals("true", StringComparison.OrdinalIgnoreCase) ||
                    raw.Equals("1", StringComparison.Ordinal))
                    return true;

                if (raw.Equals("no", StringComparison.OrdinalIgnoreCase) ||
                    raw.Equals("false", StringComparison.OrdinalIgnoreCase) ||
                    raw.Equals("0", StringComparison.Ordinal))
                    return false;

                return defaultValue;
            }
        }

        public int GetInt(string key, int defaultValue, int min = int.MinValue, int max = int.MaxValue)
        {
            lock (_gate)
            {
                if (_sections.TryGetValue("General", out var general) &&
                    general.TryGetValue(key, out string raw) &&
                    int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int val))
                {
                    return Math.Clamp(val, min, max);
                }
                return Math.Clamp(defaultValue, min, max);
            }
        }

        public uint GetUInt(string key, uint defaultValue, uint min = uint.MinValue, uint max = uint.MaxValue)
        {
            lock (_gate)
            {
                if (_sections.TryGetValue("General", out var general) &&
                    general.TryGetValue(key, out string raw) &&
                    uint.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out uint val))
                {
                    return Math.Clamp(val, min, max);
                }
                return Math.Clamp(defaultValue, min, max);
            }
        }

        public float GetFloat(string key, float defaultValue, float min = float.MinValue, float max = float.MaxValue)
        {
            lock (_gate)
            {
                if (_sections.TryGetValue("General", out var general) &&
                    general.TryGetValue(key, out string raw) &&
                    float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out float val) &&
                    float.IsFinite(val))
                {
                    return Math.Clamp(val, min, max);
                }
                return Math.Clamp(defaultValue, min, max);
            }
        }

        private string GetLayeredLaneSetting(string baseSection, string laneKey)
        {
            lock (_gate)
            {
                if (!string.Equals(ActivePresetName, DefaultPresetName, StringComparison.OrdinalIgnoreCase))
                {
                    string scoped = $"{baseSection}:{ActivePresetName}";
                    if (_sections.TryGetValue(scoped, out var scopedDict) &&
                        scopedDict.TryGetValue(laneKey, out string scopedVal))
                    {
                        return scopedVal;
                    }
                }

                if (_sections.TryGetValue(baseSection, out var baseDict) &&
                    baseDict.TryGetValue(laneKey, out string baseVal))
                {
                    return baseVal;
                }

                return null;
            }
        }

        private static Dictionary<string, Dictionary<string, string>> ParseIni(string filePath)
        {
            var dict = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
            string currentSection = null;

            foreach (string rawLine in File.ReadAllLines(filePath))
            {
                string line = rawLine.Trim();
                if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#'))
                    continue;

                if (line.StartsWith('[') && line.EndsWith(']') && line.Length >= 3)
                {
                    currentSection = line.Substring(1, line.Length - 2).Trim();
                    if (!dict.ContainsKey(currentSection))
                        dict[currentSection] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    continue;
                }

                if (currentSection == null)
                    continue;

                int eqIdx = line.IndexOf('=');
                if (eqIdx <= 0)
                    continue;

                string key = line.Substring(0, eqIdx).Trim();
                string value = line.Substring(eqIdx + 1).Trim();
                dict[currentSection][key] = value;
            }

            return dict;
        }

        private void ValidateAndResolve(Dictionary<string, Dictionary<string, string>> parsed, string requestedModeOverride)
        {
            if (!parsed.ContainsKey("General"))
                throw new InvalidDataException("Missing required [General] section from config file");

            string[] baseOptional = { "Display", "Size", "Colors" };
            foreach (string opt in baseOptional)
            {
                if (!parsed.ContainsKey(opt))
                    parsed[opt] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            }

            var presets = new List<string>();
            var presetToSection = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            foreach (var kv in parsed)
            {
                if (kv.Key.StartsWith("Keys:", StringComparison.OrdinalIgnoreCase) && kv.Value.Count > 0)
                {
                    string presetName = kv.Key.Substring("Keys:".Length).Trim();
                    if (presetName.Length > 0 && !presetToSection.ContainsKey(presetName))
                    {
                        presets.Add(presetName);
                        presetToSection[presetName] = kv.Key;
                    }
                }
            }

            bool hasBaseKeys = parsed.TryGetValue("Keys", out var baseKeys) && baseKeys.Count > 0;
            if (hasBaseKeys && !presetToSection.ContainsKey(DefaultPresetName))
            {
                // Keep plain [Keys] accessible as Default when mixed with [Keys:NK] presets,
                // or as the sole active map when no [Keys:NK] presets exist.
                if (presets.Count > 0)
                    presets.Insert(0, DefaultPresetName);
                else
                    presets.Add(DefaultPresetName);
                presetToSection[DefaultPresetName] = "Keys";
            }

            if (presets.Count == 0)
                throw new InvalidDataException("Missing required [Keys] or [Keys:<Mode>] data from config file");

            string requestedMode = requestedModeOverride;
            if (string.IsNullOrWhiteSpace(requestedMode))
            {
                parsed["General"].TryGetValue("keyMode", out requestedMode);
            }

            string resolvedPreset = ResolvePresetName(requestedMode, presets, presetToSection, parsed, hasBaseKeys);
            string resolvedSection = presetToSection[resolvedPreset];

            ActivePresetName = resolvedPreset;
            AvailablePresets = presets.ToArray();
            ActiveKeys = new Dictionary<string, string>(parsed[resolvedSection], StringComparer.OrdinalIgnoreCase);
        }

        private static string ResolvePresetName(
            string requestedMode,
            List<string> presets,
            Dictionary<string, string> presetToSection,
            Dictionary<string, Dictionary<string, string>> parsed,
            bool hasBaseKeys)
        {
            if (!string.IsNullOrWhiteSpace(requestedMode))
            {
                string trimmed = requestedMode.Trim();
                if (presetToSection.ContainsKey(trimmed))
                {
                    return presets.First(p => p.Equals(trimmed, StringComparison.OrdinalIgnoreCase));
                }

                string withK = trimmed.EndsWith("K", StringComparison.OrdinalIgnoreCase) ? trimmed : trimmed + "K";
                if (presetToSection.ContainsKey(withK))
                {
                    return presets.First(p => p.Equals(withK, StringComparison.OrdinalIgnoreCase));
                }

                // Match requested "4K" against plain [Keys] if [Keys] has 4 keys
                if (hasBaseKeys && parsed["Keys"].Count + "K" is string baseTag &&
                    baseTag.Equals(withK, StringComparison.OrdinalIgnoreCase))
                {
                    return DefaultPresetName;
                }
            }

            if (hasBaseKeys)
                return DefaultPresetName;

            return presets[0];
        }

        private void PersistKeyModeToFile(string newMode)
        {
            try
            {
                if (!File.Exists(_path))
                    return;

                string[] existingLines = File.ReadAllLines(_path);
                var output = new List<string>(existingLines.Length + 1);
                bool inGeneral = false;
                bool generalSeen = false;
                bool replaced = false;

                foreach (string rawLine in existingLines)
                {
                    string trimmed = rawLine.Trim();
                    if (trimmed.StartsWith('[') && trimmed.EndsWith(']') && trimmed.Length >= 3)
                    {
                        if (inGeneral && !replaced)
                        {
                            output.Add($"keyMode={newMode}");
                            replaced = true;
                        }

                        string sec = trimmed.Substring(1, trimmed.Length - 2).Trim();
                        inGeneral = sec.Equals("General", StringComparison.OrdinalIgnoreCase);
                        if (inGeneral)
                            generalSeen = true;

                        output.Add(rawLine);
                        continue;
                    }

                    if (inGeneral && !trimmed.StartsWith(';') && !trimmed.StartsWith('#'))
                    {
                        int eqIdx = trimmed.IndexOf('=');
                        if (eqIdx > 0)
                        {
                            string key = trimmed.Substring(0, eqIdx).Trim();
                            if (key.Equals("keyMode", StringComparison.OrdinalIgnoreCase))
                            {
                                if (!replaced)
                                {
                                    output.Add($"keyMode={newMode}");
                                    replaced = true;
                                }
                                continue;
                            }
                        }
                    }

                    output.Add(rawLine);
                }

                if (generalSeen && inGeneral && !replaced)
                    output.Add($"keyMode={newMode}");

                _suppressWatcherUntilTicks = HighResClock.NowTicks + HighResClock.MillisecondsToTicks(500.0);
                string tmpPath = _path + ".tmp";
                File.WriteAllLines(tmpPath, output);
                File.Move(tmpPath, _path, overwrite: true);
            }
            catch
            {
                // Non-fatal if config.ini is read-only.
            }
        }

        private void StartWatcher()
        {
            try
            {
                string fullPath = Path.GetFullPath(_path);
                string dir = Path.GetDirectoryName(fullPath);
                string fileName = Path.GetFileName(fullPath);
                if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(fileName) || !Directory.Exists(dir))
                    return;

                _watcher = new FileSystemWatcher(dir, fileName)
                {
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName | NotifyFilters.CreationTime,
                    EnableRaisingEvents = true
                };
                _watcher.Changed += OnWatcherEvent;
                _watcher.Created += OnWatcherEvent;
                _watcher.Renamed += OnWatcherEvent;
            }
            catch
            {
                // Hot reload watcher is optional; ignore if filesystem doesn't support it.
            }
        }

        private void OnWatcherEvent(object sender, FileSystemEventArgs e)
        {
            long now = HighResClock.NowTicks;
            if (now < _suppressWatcherUntilTicks)
                return;

            _lastWatcherChangeTicks = now;
            _pendingReload = true;
        }

        public void Dispose()
        {
            if (_watcher != null)
            {
                _watcher.EnableRaisingEvents = false;
                _watcher.Changed -= OnWatcherEvent;
                _watcher.Created -= OnWatcherEvent;
                _watcher.Renamed -= OnWatcherEvent;
                _watcher.Dispose();
                _watcher = null;
            }
        }
    }
}
