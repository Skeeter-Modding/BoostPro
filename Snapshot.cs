using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace BoostProUI
{
    public sealed class RegistrySnapshotEntry
    {
        public string Hive { get; set; } = "";        // HKCU / HKLM
        public string Path { get; set; } = "";
        public string Name { get; set; } = "";
        public bool Existed { get; set; }
        public string Kind { get; set; } = "";        // RegistryValueKind name
        public string? Value { get; set; }            // string form; DWord/QWord parse back
    }

    public sealed class ServiceSnapshotEntry
    {
        public string Name { get; set; } = "";
        public bool WasRunning { get; set; }
    }

    public sealed class MovedFileEntry
    {
        public string OriginalPath { get; set; } = "";
        public string BackupPath { get; set; } = "";
    }

    public sealed class Snapshot
    {
        public string CreatedUtc { get; set; } = DateTime.UtcNow.ToString("o");
        public string Profile { get; set; } = "";
        public List<RegistrySnapshotEntry> Registry { get; set; } = new List<RegistrySnapshotEntry>();
        public List<ServiceSnapshotEntry> Services { get; set; } = new List<ServiceSnapshotEntry>();
        public List<MovedFileEntry> MovedFiles { get; set; } = new List<MovedFileEntry>();
        public string? ActivePowerSchemeGuid { get; set; }
        public Dictionary<string, string> PowerCfgAcValues { get; set; } = new Dictionary<string, string>();
        public bool? MemoryCompressionWasEnabled { get; set; }
        public int? GameProcessId { get; set; }
        public string? GameProcessName { get; set; }
        public string? GamePriorPriority { get; set; }
        public string? MetricsBefore { get; set; }
        public string? MetricsAfter { get; set; }

        public static string SnapshotDir =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "BoostPro");
        public static string SnapshotPath => Path.Combine(SnapshotDir, "snapshot.json");

        public void Save()
        {
            Directory.CreateDirectory(SnapshotDir);
            string tmp = SnapshotPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            if (File.Exists(SnapshotPath)) File.Delete(SnapshotPath);
            File.Move(tmp, SnapshotPath);
        }

        public static Snapshot? Load()
        {
            if (!File.Exists(SnapshotPath)) return null;
            return JsonSerializer.Deserialize<Snapshot>(File.ReadAllText(SnapshotPath));
        }
    }

    /// <summary>Registry writes that record the prior value in the snapshot exactly once,
    /// so Restore can put back the true original state (including "value did not exist").</summary>
    public sealed class SnapshotRegistry
    {
        private readonly Snapshot _snapshot;
        private readonly HashSet<string> _recorded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public SnapshotRegistry(Snapshot snapshot)
        {
            _snapshot = snapshot;
            foreach (var e in snapshot.Registry)
                _recorded.Add(Key(e.Hive, e.Path, e.Name));
        }

        private static string Key(string hive, string path, string name) => hive + "|" + path + "|" + name;

        private static RegistryKey Root(string hive) =>
            hive == "HKLM" ? Registry.LocalMachine : Registry.CurrentUser;

        public void Set(string hive, string path, string name, object value, RegistryValueKind kind)
        {
            string key = Key(hive, path, name);
            if (!_recorded.Contains(key))
            {
                using var existing = Root(hive).OpenSubKey(path);
                object? prior = existing?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                _snapshot.Registry.Add(new RegistrySnapshotEntry
                {
                    Hive = hive,
                    Path = path,
                    Name = name,
                    Existed = prior != null,
                    Kind = prior != null && existing != null ? existing.GetValueKind(name).ToString() : kind.ToString(),
                    Value = prior?.ToString()
                });
                _recorded.Add(key);
            }
            using var k = Root(hive).CreateSubKey(path);
            if (k == null) throw new InvalidOperationException($"Could not open registry key {hive}\\{path}");
            k.SetValue(name, value, kind);
        }

        public void DeleteValue(string hive, string path, string name)
        {
            string key = Key(hive, path, name);
            if (!_recorded.Contains(key))
            {
                using var existing = Root(hive).OpenSubKey(path);
                object? prior = existing?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                if (prior == null) return; // nothing to delete, nothing to restore
                _snapshot.Registry.Add(new RegistrySnapshotEntry
                {
                    Hive = hive, Path = path, Name = name, Existed = true,
                    Kind = existing!.GetValueKind(name).ToString(), Value = prior.ToString()
                });
                _recorded.Add(key);
            }
            using var k = Root(hive).OpenSubKey(path, writable: true);
            k?.DeleteValue(name, throwOnMissingValue: false);
        }

        /// <summary>Restore every recorded value. Returns per-entry results; never throws for one bad entry.</summary>
        public static List<CoreLogic.StepResult> RestoreAll(Snapshot snapshot)
        {
            var results = new List<CoreLogic.StepResult>();
            foreach (var e in snapshot.Registry)
            {
                try
                {
                    if (!e.Existed)
                    {
                        using var k = Root(e.Hive).OpenSubKey(e.Path, writable: true);
                        k?.DeleteValue(e.Name, throwOnMissingValue: false);
                    }
                    else
                    {
                        var kind = Enum.TryParse<RegistryValueKind>(e.Kind, out var parsed) ? parsed : RegistryValueKind.String;
                        object value = kind switch
                        {
                            RegistryValueKind.DWord => int.Parse(e.Value ?? "0"),
                            RegistryValueKind.QWord => long.Parse(e.Value ?? "0"),
                            _ => e.Value ?? ""
                        };
                        using var k = Root(e.Hive).CreateSubKey(e.Path);
                        if (k == null) throw new InvalidOperationException("key unavailable");
                        k.SetValue(e.Name, value, kind);
                    }
                    results.Add(new CoreLogic.StepResult { Step = $"registry {e.Hive}\\{e.Path}\\{e.Name}", Success = true });
                }
                catch (Exception ex)
                {
                    results.Add(new CoreLogic.StepResult { Step = $"registry {e.Hive}\\{e.Path}\\{e.Name}", Success = false, Detail = ex.Message });
                }
            }
            return results;
        }
    }
}
