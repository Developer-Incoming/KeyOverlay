using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace KeyOverlay
{
    public sealed class GlobalCountStore
    {
        private const string MetaSection = "Meta";
        private const string CapsLockKey = "CapsLock";

        private readonly object _gate = new();
        private readonly string _path;
        private readonly Dictionary<string, Dictionary<string, long>> _modeCounts = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, long> _legacyFlatCounts = new(StringComparer.OrdinalIgnoreCase);
        private long _capsLockCount;

        public string FilePath => _path;

        public GlobalCountStore(string path)
        {
            _path = AppPaths.ResolveExistingOrDefault(path);
            Load();
        }

        public static string NormalizeModeTag(string modeTag)
        {
            if (string.IsNullOrWhiteSpace(modeTag))
                return "0K";

            string trimmed = modeTag.Trim().ToUpperInvariant();
            return trimmed.EndsWith("K", StringComparison.Ordinal) ? trimmed : trimmed + "K";
        }

        public void Load()
        {
            lock (_gate)
            {
                _modeCounts.Clear();
                _legacyFlatCounts.Clear();
                _capsLockCount = 0;

                if (!File.Exists(_path))
                    return;

                string currentSection = null;
                foreach (string rawLine in File.ReadAllLines(_path))
                {
                    string line = rawLine.Trim();
                    if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#'))
                        continue;

                    if (line.StartsWith('[') && line.EndsWith(']') && line.Length >= 3)
                    {
                        currentSection = line.Substring(1, line.Length - 2).Trim();
                        if (!currentSection.Equals(MetaSection, StringComparison.OrdinalIgnoreCase))
                        {
                            string normalized = NormalizeModeTag(currentSection);
                            if (!_modeCounts.ContainsKey(normalized))
                                _modeCounts[normalized] = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
                            currentSection = normalized;
                        }
                        continue;
                    }

                    int eq = line.IndexOf('=');
                    if (eq <= 0)
                        continue;

                    string key = line.Substring(0, eq).Trim();
                    string valStr = line.Substring(eq + 1).Trim();
                    if (!long.TryParse(valStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out long count))
                        continue;
                    if (count < 0)
                        count = 0;

                    if (currentSection == null)
                    {
                        _legacyFlatCounts[key] = _legacyFlatCounts.TryGetValue(key, out long existing)
                            ? existing + count
                            : count;
                    }
                    else if (currentSection.Equals(MetaSection, StringComparison.OrdinalIgnoreCase))
                    {
                        if (key.Equals(CapsLockKey, StringComparison.OrdinalIgnoreCase))
                            _capsLockCount = count;
                    }
                    else
                    {
                        var dict = _modeCounts[currentSection];
                        dict[key] = count;
                    }
                }
            }
        }

        public bool EnsureLegacyMigrated(string activeModeTag)
        {
            lock (_gate)
            {
                if (_legacyFlatCounts.Count == 0)
                    return false;

                string normalized = NormalizeModeTag(activeModeTag);
                if (!_modeCounts.TryGetValue(normalized, out var dict))
                {
                    dict = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
                    _modeCounts[normalized] = dict;
                }

                foreach (var kv in _legacyFlatCounts)
                {
                    dict[kv.Key] = dict.TryGetValue(kv.Key, out long existing)
                        ? existing + kv.Value
                        : kv.Value;
                }

                _legacyFlatCounts.Clear();
                return true;
            }
        }

        public long GetLaneCount(string modeTag, string laneKey)
        {
            lock (_gate)
            {
                string normalized = NormalizeModeTag(modeTag);
                if (_modeCounts.TryGetValue(normalized, out var dict) &&
                    dict.TryGetValue(laneKey, out long count))
                {
                    return count;
                }
                return 0;
            }
        }

        public long IncrementLane(string modeTag, string laneKey)
        {
            lock (_gate)
            {
                string normalized = NormalizeModeTag(modeTag);
                if (!_modeCounts.TryGetValue(normalized, out var dict))
                {
                    dict = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
                    _modeCounts[normalized] = dict;
                }

                long next = dict.TryGetValue(laneKey, out long current) ? current + 1 : 1;
                dict[laneKey] = next;
                return next;
            }
        }

        public long GetModeTotal(string modeTag)
        {
            lock (_gate)
            {
                string normalized = NormalizeModeTag(modeTag);
                if (!_modeCounts.TryGetValue(normalized, out var dict))
                    return 0;

                long total = 0;
                foreach (long val in dict.Values)
                    total += val;
                return total;
            }
        }

        public long GetCapsLockCount()
        {
            lock (_gate)
            {
                return _capsLockCount;
            }
        }

        public long IncrementCapsLock()
        {
            lock (_gate)
            {
                _capsLockCount++;
                return _capsLockCount;
            }
        }

        public IReadOnlyList<string> GetModeTags()
        {
            lock (_gate)
            {
                return _modeCounts.Keys
                    .OrderBy(ModeSortKey)
                    .ToArray();
            }
        }

        public void Save()
        {
            lock (_gate)
            {
                var lines = new List<string>();

                foreach (var kv in _legacyFlatCounts.OrderBy(k => LaneSortKey(k.Key)))
                {
                    lines.Add($"{kv.Key}={kv.Value.ToString(CultureInfo.InvariantCulture)}");
                }

                if (_legacyFlatCounts.Count > 0 && (_modeCounts.Count > 0 || _capsLockCount > 0))
                    lines.Add(string.Empty);

                foreach (string modeTag in _modeCounts.Keys.OrderBy(ModeSortKey))
                {
                    var dict = _modeCounts[modeTag];
                    if (dict.Count == 0)
                        continue;

                    lines.Add($"[{modeTag}]");
                    foreach (var kv in dict.OrderBy(k => LaneSortKey(k.Key)))
                    {
                        lines.Add($"{kv.Key}={kv.Value.ToString(CultureInfo.InvariantCulture)}");
                    }
                    lines.Add(string.Empty);
                }

                if (_capsLockCount > 0 || File.Exists(_path))
                {
                    lines.Add($"[{MetaSection}]");
                    lines.Add($"{CapsLockKey}={_capsLockCount.ToString(CultureInfo.InvariantCulture)}");
                }

                while (lines.Count > 0 && lines[lines.Count - 1].Length == 0)
                    lines.RemoveAt(lines.Count - 1);

                string dir = Path.GetDirectoryName(Path.GetFullPath(_path));
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);

                string tmpPath = _path + ".tmp";
                File.WriteAllLines(tmpPath, lines);
                File.Move(tmpPath, _path, overwrite: true);
            }
        }

        private static (int num, string raw) ModeSortKey(string modeTag)
        {
            var m = Regex.Match(modeTag, @"^(\d+)");
            return m.Success && int.TryParse(m.Groups[1].Value, out int n)
                ? (n, modeTag)
                : (int.MaxValue, modeTag);
        }

        private static (int prefixOrder, int num, string raw) LaneSortKey(string laneKey)
        {
            var m = Regex.Match(laneKey, @"^([A-Za-z]+)(\d+)$");
            if (m.Success && int.TryParse(m.Groups[2].Value, out int n))
                return (0, n, laneKey);
            return (1, int.MaxValue, laneKey);
        }
    }
}
