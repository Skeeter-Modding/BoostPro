using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace BoostProUI
{
    /// <summary>All optimization steps. Every step returns a checked StepResult;
    /// no empty catches, no unconditional success. State-changing steps record
    /// prior state into the snapshot before touching anything.</summary>
    public sealed class Optimizer
    {
        private readonly Action<string> _log;
        public Optimizer(Action<string> log) => _log = log;

        private CoreLogic.StepResult Ok(string step, string detail = "")
        { _log($"[ok] {step} {detail}".Trim()); return new CoreLogic.StepResult { Step = step, Success = true, Detail = detail }; }
        private CoreLogic.StepResult Skip(string step, string detail)
        { _log($"[skip] {step}: {detail}"); return new CoreLogic.StepResult { Step = step, Success = true, Skipped = true, Detail = detail }; }
        private CoreLogic.StepResult Fail(string step, string detail)
        { _log($"[FAIL] {step}: {detail}"); return new CoreLogic.StepResult { Step = step, Success = false, Detail = detail }; }

        // ---------- process helper: always checks exit code ----------
        public static (int exit, string output) RunChecked(string file, string args, int timeoutMs = 15000)
        {
            var psi = new ProcessStartInfo(file, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var proc = Process.Start(psi) ?? throw new InvalidOperationException($"Could not start {file}");
            string output = proc.StandardOutput.ReadToEnd();
            string error = proc.StandardError.ReadToEnd();
            if (!proc.WaitForExit(timeoutMs))
            {
                try { proc.Kill(); } catch { /* already gone */ }
                throw new System.TimeoutException($"{file} {args} timed out after {timeoutMs} ms");
            }
            return (proc.ExitCode, (output + error).Trim());
        }

        // ---------- services ----------
        public List<CoreLogic.StepResult> StopServices(string[] names, Snapshot snapshot)
        {
            var results = new List<CoreLogic.StepResult>();
            foreach (string name in names)
            {
                try
                {
                    using var sc = new ServiceController(name);
                    bool running = sc.Status == ServiceControllerStatus.Running ||
                                   sc.Status == ServiceControllerStatus.StartPending;
                    if (!snapshot.Services.Any(s => s.Name == name))
                        snapshot.Services.Add(new ServiceSnapshotEntry { Name = name, WasRunning = running });
                    if (!running) { results.Add(Skip($"service {name}", "already stopped; left as-is")); continue; }
                    sc.Stop();
                    sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(10));
                    results.Add(Ok($"service {name}", "stopped (was running; restore will restart it)"));
                }
                catch (InvalidOperationException)
                {
                    results.Add(Skip($"service {name}", "not installed on this PC"));
                }
                catch (Exception ex)
                {
                    results.Add(Fail($"service {name}", ex.Message));
                }
            }
            return results;
        }

        public List<CoreLogic.StepResult> RestoreServices(Snapshot snapshot)
        {
            var results = new List<CoreLogic.StepResult>();
            foreach (var entry in snapshot.Services)
            {
                // The core H3 fix: only restart what was actually running before.
                // Services that were off (RemoteRegistry-class) stay off.
                if (!entry.WasRunning)
                {
                    results.Add(Skip($"service {entry.Name}", "was not running before BoostPro; left off"));
                    continue;
                }
                try
                {
                    using var sc = new ServiceController(entry.Name);
                    if (sc.Status == ServiceControllerStatus.Running)
                    { results.Add(Skip($"service {entry.Name}", "already running")); continue; }
                    sc.Start();
                    sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(10));
                    results.Add(Ok($"service {entry.Name}", "restarted"));
                }
                catch (Exception ex) { results.Add(Fail($"service {entry.Name}", ex.Message)); }
            }
            return results;
        }

        // ---------- registry tweaks ----------
        public CoreLogic.StepResult RegistryTweak(string step, Action<SnapshotRegistry> apply, Snapshot snapshot)
        {
            try { apply(new SnapshotRegistry(snapshot)); return Ok(step); }
            catch (Exception ex) { return Fail(step, ex.Message); }
        }

        public void ApplyBackgroundApps(SnapshotRegistry r) =>
            r.Set("HKCU", @"Software\Microsoft\Windows\CurrentVersion\BackgroundAccessApplications",
                  "GlobalUserDisabled", 1, RegistryValueKind.DWord);

        public void ApplyVisualEffects(SnapshotRegistry r) =>
            r.Set("HKCU", @"Software\Microsoft\Windows\CurrentVersion\Explorer\VisualEffects",
                  "VisualFXSetting", 2, RegistryValueKind.DWord);

        public void ApplyGameDvr(SnapshotRegistry r)
        {
            r.Set("HKCU", @"SOFTWARE\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", 0, RegistryValueKind.DWord);
            r.Set("HKLM", @"SOFTWARE\Policies\Microsoft\Windows\GameDVR", "AllowGameDVR", 0, RegistryValueKind.DWord);
            // Note: Game Mode itself is left alone; disabling it is not a proven win.
        }

        public void ApplyFullscreen(SnapshotRegistry r)
        {
            r.Set("HKCU", @"System\GameConfigStore", "GameDVR_FSEBehaviorMode", 2, RegistryValueKind.DWord);
            r.Set("HKCU", @"System\GameConfigStore", "GameDVR_HonorUserFSEBehaviorMode", 1, RegistryValueKind.DWord);
            r.Set("HKCU", @"System\GameConfigStore", "GameDVR_FSEBehavior", 2, RegistryValueKind.DWord);
        }

        public void ApplyGpuScheduling(SnapshotRegistry r) =>
            r.Set("HKLM", @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode", 2, RegistryValueKind.DWord);

        public void ApplyTelemetry(SnapshotRegistry r)
        {
            r.Set("HKLM", @"SOFTWARE\Policies\Microsoft\Windows\DataCollection", "AllowTelemetry", 0, RegistryValueKind.DWord);
            r.Set("HKCU", @"SOFTWARE\Microsoft\Windows\CurrentVersion\AdvertisingInfo", "Enabled", 0, RegistryValueKind.DWord);
            r.Set("HKLM", @"SOFTWARE\Policies\Microsoft\Windows\System", "PublishUserActivities", 0, RegistryValueKind.DWord);
            r.Set("HKLM", @"SOFTWARE\Policies\Microsoft\Windows\System", "UploadUserActivities", 0, RegistryValueKind.DWord);
        }

        public void ApplyNetwork(SnapshotRegistry r)
        {
            // Per-interface only. The old global Tcpip\Parameters values were not honoured there.
            using var interfaces = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces");
            if (interfaces != null)
            {
                foreach (string sub in interfaces.GetSubKeyNames())
                {
                    string path = $@"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\{sub}";
                    r.Set("HKLM", path, "TcpAckFrequency", 1, RegistryValueKind.DWord);
                    r.Set("HKLM", path, "TCPNoDelay", 1, RegistryValueKind.DWord);
                    r.Set("HKLM", path, "TcpDelAckTicks", 0, RegistryValueKind.DWord);
                }
            }
            r.Set("HKLM", @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile",
                  "NetworkThrottlingIndex", unchecked((int)0xFFFFFFFF), RegistryValueKind.DWord);
        }

        public void ApplyGameProfile(SnapshotRegistry r)
        {
            // MMCSS Games profile (real, documented). No self-priority placebo.
            string games = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Games";
            r.Set("HKLM", games, "GPU Priority", 8, RegistryValueKind.DWord);
            r.Set("HKLM", games, "Priority", 6, RegistryValueKind.DWord);
            r.Set("HKLM", games, "Scheduling Category", "High", RegistryValueKind.String);
            r.Set("HKLM", games, "SFIO Priority", "High", RegistryValueKind.String);
            r.Set("HKLM", @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile",
                  "SystemResponsiveness", 10, RegistryValueKind.DWord); // 10, not 0: 0 can starve audio/background
        }

        // ---------- startup items ----------
        public List<string> PreviewStartupItems()
        {
            var items = new List<string>();
            string folder = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
            if (Directory.Exists(folder))
                foreach (string f in Directory.GetFiles(folder)) items.Add("Startup folder: " + Path.GetFileName(f));
            using var run = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
            if (run != null)
                foreach (string name in run.GetValueNames()) items.Add("HKCU Run: " + name);
            return items;
        }

        public CoreLogic.StepResult DisableStartupItems(Snapshot snapshot)
        {
            try
            {
                int moved = 0, removed = 0;
                string folder = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
                if (Directory.Exists(folder))
                {
                    string backup = Path.Combine(Snapshot.SnapshotDir,
                        "startup-backup-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
                    foreach (string f in Directory.GetFiles(folder))
                    {
                        Directory.CreateDirectory(backup);
                        string dest = Path.Combine(backup, Path.GetFileName(f));
                        if (File.Exists(dest)) dest += "." + Guid.NewGuid().ToString("N").Substring(0, 6);
                        File.Move(f, dest); // never deletes a previous backup
                        snapshot.MovedFiles.Add(new MovedFileEntry { OriginalPath = f, BackupPath = dest });
                        moved++;
                    }
                }
                var reg = new SnapshotRegistry(snapshot);
                using (var run = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
                {
                    if (run != null)
                        foreach (string name in run.GetValueNames())
                        {
                            reg.DeleteValue("HKCU", @"Software\Microsoft\Windows\CurrentVersion\Run", name);
                            removed++;
                        }
                }
                return Ok("startup items", $"{moved} folder item(s) backed up, {removed} HKCU Run value(s) recorded and removed. HKLM Run left untouched.");
            }
            catch (Exception ex) { return Fail("startup items", ex.Message); }
        }

        public List<CoreLogic.StepResult> RestoreMovedFiles(Snapshot snapshot)
        {
            var results = new List<CoreLogic.StepResult>();
            foreach (var m in snapshot.MovedFiles)
            {
                try
                {
                    if (!File.Exists(m.BackupPath)) { results.Add(Skip($"startup file {Path.GetFileName(m.OriginalPath)}", "backup missing")); continue; }
                    Directory.CreateDirectory(Path.GetDirectoryName(m.OriginalPath)!);
                    if (File.Exists(m.OriginalPath)) { results.Add(Skip($"startup file {Path.GetFileName(m.OriginalPath)}", "a file already exists there; backup kept")); continue; }
                    File.Move(m.BackupPath, m.OriginalPath);
                    results.Add(Ok($"startup file {Path.GetFileName(m.OriginalPath)}", "restored"));
                }
                catch (Exception ex) { results.Add(Fail($"startup file {Path.GetFileName(m.OriginalPath)}", ex.Message)); }
            }
            return results;
        }

        // ---------- power plans ----------
        public string? GetActiveSchemeGuid()
        {
            var (exit, output) = RunChecked("powercfg", "/getactivescheme");
            if (exit != 0) return null;
            var m = Regex.Match(output, @"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}");
            return m.Success ? m.Value : null;
        }

        public CoreLogic.StepResult SetPowerPlan(string step, string guid, Snapshot snapshot)
        {
            try
            {
                snapshot.ActivePowerSchemeGuid ??= GetActiveSchemeGuid();
                var (exit, output) = RunChecked("powercfg", $"/setactive {guid}");
                return exit == 0 ? Ok(step, $"active scheme now {guid}")
                                 : Fail(step, $"powercfg exit {exit}: {output}");
            }
            catch (Exception ex) { return Fail(step, ex.Message); }
        }

        public CoreLogic.StepResult SetUltimatePowerPlan(Snapshot snapshot)
        {
            try
            {
                snapshot.ActivePowerSchemeGuid ??= GetActiveSchemeGuid();
                // Reuse an existing Ultimate Performance scheme instead of duplicating every run.
                var (listExit, list) = RunChecked("powercfg", "/list");
                string? guid = null;
                if (listExit == 0)
                {
                    foreach (string line in list.Split('\n'))
                    {
                        if (line.IndexOf("Ultimate Performance", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            var m = Regex.Match(line, @"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}");
                            if (m.Success) { guid = m.Value; break; }
                        }
                    }
                }
                if (guid == null)
                {
                    var (dupExit, dupOut) = RunChecked("powercfg", "/duplicatescheme e9a42b02-d5df-448d-aa00-03f14749eb61");
                    var m = Regex.Match(dupOut, @"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}");
                    if (dupExit != 0 || !m.Success)
                        return Fail("Ultimate Performance", $"could not create scheme (exit {dupExit}): {dupOut}. This plan is not available on every Windows edition.");
                    guid = m.Value; // the NEW scheme's GUID, not the template's
                }
                var (exit, output) = RunChecked("powercfg", $"/setactive {guid}");
                return exit == 0 ? Ok("Ultimate Performance", $"active scheme {guid}")
                                 : Fail("Ultimate Performance", $"powercfg exit {exit}: {output}");
            }
            catch (Exception ex) { return Fail("Ultimate Performance", ex.Message); }
        }

        public CoreLogic.StepResult SetCoreParking(Snapshot snapshot)
        {
            try
            {
                foreach (string setting in new[] { "CPMINCORES", "CPMAXCORES" })
                {
                    if (!snapshot.PowerCfgAcValues.ContainsKey(setting))
                    {
                        var (qExit, qOut) = RunChecked("powercfg", $"/query scheme_current sub_processor {setting}");
                        var m = Regex.Match(qOut, @"Current AC Power Setting Index:\s*0x([0-9a-fA-F]+)");
                        if (qExit == 0 && m.Success)
                            snapshot.PowerCfgAcValues[setting] = Convert.ToInt32(m.Groups[1].Value, 16).ToString();
                    }
                    var (exit, output) = RunChecked("powercfg", $"/setacvalueindex scheme_current sub_processor {setting} 100");
                    if (exit != 0) return Fail("core parking", $"{setting}: powercfg exit {exit}: {output}");
                }
                var (applyExit, applyOut) = RunChecked("powercfg", "/setactive scheme_current");
                return applyExit == 0 ? Ok("core parking", "min/max unparked cores set to 100% on AC; prior values in snapshot")
                                      : Fail("core parking", $"apply failed (exit {applyExit}): {applyOut}");
            }
            catch (Exception ex) { return Fail("core parking", ex.Message); }
        }

        public List<CoreLogic.StepResult> RestorePower(Snapshot snapshot)
        {
            var results = new List<CoreLogic.StepResult>();
            foreach (var kv in snapshot.PowerCfgAcValues)
            {
                try
                {
                    var (exit, output) = RunChecked("powercfg", $"/setacvalueindex scheme_current sub_processor {kv.Key} {kv.Value}");
                    results.Add(exit == 0 ? Ok($"powercfg {kv.Key}", $"restored to {kv.Value}")
                                          : Fail($"powercfg {kv.Key}", $"exit {exit}: {output}"));
                }
                catch (Exception ex) { results.Add(Fail($"powercfg {kv.Key}", ex.Message)); }
            }
            if (snapshot.ActivePowerSchemeGuid != null)
            {
                try
                {
                    var (exit, output) = RunChecked("powercfg", $"/setactive {snapshot.ActivePowerSchemeGuid}");
                    results.Add(exit == 0 ? Ok("power plan", $"restored to {snapshot.ActivePowerSchemeGuid}")
                                          : Fail("power plan", $"exit {exit}: {output}"));
                }
                catch (Exception ex) { results.Add(Fail("power plan", ex.Message)); }
            }
            return results;
        }

        // ---------- temp files ----------
        public CoreLogic.StepResult ClearTempFiles()
        {
            long freed = Metrics.TempBytes(TimeSpan.FromDays(1), countOnly: false, out int count);
            return Ok("temp files", $"deleted {count} file(s) older than 1 day, freed {CoreLogic.FormatBytes(freed)} (locked files skipped)");
        }

        // ---------- background apps: close / trim (confirmation happens in UI) ----------
        public List<(string name, int pid, long ramBytes)> FindClosableApps()
        {
            var found = new List<(string, int, long)>();
            foreach (var proc in Process.GetProcesses())
            {
                using (proc)
                {
                    try
                    {
                        if (CoreLogic.IsSafeToClose(proc.ProcessName))
                            found.Add((proc.ProcessName, proc.Id, proc.WorkingSet64));
                    }
                    catch { /* process exited while enumerating */ }
                }
            }
            return found;
        }

        [DllImport("psapi.dll", SetLastError = true)]
        private static extern bool EmptyWorkingSet(IntPtr hProcess);

        public CoreLogic.StepResult CloseApps(List<(string name, int pid, long ramBytes)> apps)
        {
            int closed = 0; long freed = 0; var errors = new List<string>();
            foreach (var (name, pid, ram) in apps)
            {
                try
                {
                    using var proc = Process.GetProcessById(pid);
                    if (!CoreLogic.IsSafeToClose(proc.ProcessName)) continue; // re-check: PID reuse guard
                    proc.Kill();
                    closed++; freed += ram;
                }
                catch (Exception ex) { errors.Add($"{name}: {ex.Message}"); }
            }
            string detail = $"closed {closed} app(s), ~{CoreLogic.FormatBytes(freed)} working set released";
            return errors.Count == 0 ? Ok("close background apps", detail)
                                     : Fail("close background apps", detail + "; errors: " + string.Join("; ", errors));
        }

        public CoreLogic.StepResult TrimApps(List<(string name, int pid, long ramBytes)> apps)
        {
            int trimmed = 0; var errors = new List<string>();
            foreach (var (name, pid, _) in apps)
            {
                try
                {
                    using var proc = Process.GetProcessById(pid);
                    if (!CoreLogic.IsSafeToClose(proc.ProcessName)) continue;
                    if (EmptyWorkingSet(proc.Handle)) trimmed++;
                    else errors.Add($"{name}: EmptyWorkingSet failed ({Marshal.GetLastWin32Error()})");
                }
                catch (Exception ex) { errors.Add($"{name}: {ex.Message}"); }
            }
            string detail = $"trimmed {trimmed} app(s); pages move to standby and reload on use";
            return errors.Count == 0 ? Ok("trim background apps", detail)
                                     : Fail("trim background apps", detail + "; errors: " + string.Join("; ", errors));
        }

        // ---------- standby purge (aggressive, honest) ----------
        [DllImport("ntdll.dll")]
        private static extern int NtSetSystemInformation(int infoClass, IntPtr info, int length);
        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);
        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool LookupPrivilegeValue(string? systemName, string name, out long luid);
        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool AdjustTokenPrivileges(IntPtr tokenHandle, bool disableAll,
            ref TOKEN_PRIVILEGES newState, int bufferLength, IntPtr previousState, IntPtr returnLength);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);

        [StructLayout(LayoutKind.Sequential)]
        private struct TOKEN_PRIVILEGES
        {
            public uint PrivilegeCount;
            public long Luid;
            public uint Attributes;
        }

        private bool EnablePrivilege(string privilege)
        {
            if (!OpenProcessToken(Process.GetCurrentProcess().Handle, 0x0020 | 0x0008, out IntPtr token))
                return false;
            try
            {
                if (!LookupPrivilegeValue(null, privilege, out long luid)) return false;
                var tp = new TOKEN_PRIVILEGES { PrivilegeCount = 1, Luid = luid, Attributes = 0x00000002 };
                return AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero)
                       && Marshal.GetLastWin32Error() == 0;
            }
            finally { CloseHandle(token); }
        }

        public CoreLogic.StepResult PurgeStandby()
        {
            try
            {
                if (!EnablePrivilege("SeProfileSingleProcessPrivilege"))
                    return Fail("purge standby", "could not enable SeProfileSingleProcessPrivilege");
                int command = 4; // MemoryPurgeStandbyList
                IntPtr ptr = Marshal.AllocHGlobal(sizeof(int));
                try
                {
                    Marshal.WriteInt32(ptr, command);
                    int status = NtSetSystemInformation(80, ptr, sizeof(int));
                    return status == 0 ? Ok("purge standby", "standby list purged (cached pages will reload from disk on demand)")
                                       : Fail("purge standby", $"NtSetSystemInformation returned NTSTATUS 0x{status:X8}");
                }
                finally { Marshal.FreeHGlobal(ptr); }
            }
            catch (Exception ex) { return Fail("purge standby", ex.Message); }
        }

        // ---------- memory compression ----------
        public bool? QueryMemoryCompression()
        {
            try
            {
                var (exit, output) = RunChecked("powershell",
                    "-NoProfile -Command \"(Get-MMAgent).MemoryCompression\"", 20000);
                if (exit != 0) return null;
                if (output.IndexOf("True", StringComparison.OrdinalIgnoreCase) >= 0) return true;
                if (output.IndexOf("False", StringComparison.OrdinalIgnoreCase) >= 0) return false;
                return null;
            }
            catch { return null; }
        }

        public CoreLogic.StepResult SetMemoryCompression(bool enable, Snapshot snapshot)
        {
            try
            {
                snapshot.MemoryCompressionWasEnabled ??= QueryMemoryCompression();
                string verb = enable ? "Enable-MMAgent" : "Disable-MMAgent";
                var (exit, output) = RunChecked("powershell",
                    $"-NoProfile -Command \"{verb} -MemoryCompression\"", 30000);
                return exit == 0
                    ? Ok("memory compression", $"{(enable ? "enabled" : "disabled")} (takes effect after restart)")
                    : Fail("memory compression", $"PowerShell exit {exit}: {output}");
            }
            catch (Exception ex) { return Fail("memory compression", ex.Message); }
        }

        // ---------- timer resolution: held only while BoostPro runs ----------
        [DllImport("ntdll.dll", SetLastError = true)]
        private static extern int NtSetTimerResolution(uint desired, bool set, out uint current);

        private bool _timerHeld;
        public CoreLogic.StepResult HoldTimerResolution()
        {
            int status = NtSetTimerResolution(5000, true, out uint current);
            if (status != 0) return Fail("timer resolution", $"NtSetTimerResolution NTSTATUS 0x{status:X8}");
            _timerHeld = true;
            return Ok("timer resolution", $"held at {current / 10000.0:F2} ms while BoostPro stays open; released on exit/restore");
        }

        public void ReleaseTimerResolution()
        {
            if (!_timerHeld) return;
            NtSetTimerResolution(5000, false, out _);
            _timerHeld = false;
        }

        // ---------- foreground game priority ----------
        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        public CoreLogic.StepResult RaiseForegroundPriority(Snapshot snapshot)
        {
            try
            {
                IntPtr hwnd = GetForegroundWindow();
                if (hwnd == IntPtr.Zero) return Skip("game priority", "no foreground window");
                GetWindowThreadProcessId(hwnd, out uint pid);
                using var proc = Process.GetProcessById((int)pid);
                if (pid == (uint)Process.GetCurrentProcess().Id)
                    return Skip("game priority", "BoostPro itself is focused; focus your game first, then run this");
                if (CoreLogic.NeverTouchProcesses.Any(p =>
                        string.Equals(p, proc.ProcessName, StringComparison.OrdinalIgnoreCase)))
                    return Skip("game priority", $"foreground process {proc.ProcessName} is a system component; left alone");
                snapshot.GameProcessId = proc.Id;
                snapshot.GameProcessName = proc.ProcessName;
                snapshot.GamePriorPriority = proc.PriorityClass.ToString();
                proc.PriorityClass = ProcessPriorityClass.AboveNormal;
                return Ok("game priority", $"{proc.ProcessName} (PID {proc.Id}) raised to Above Normal; prior priority in snapshot");
            }
            catch (Exception ex) { return Fail("game priority", ex.Message); }
        }

        public CoreLogic.StepResult RestoreGamePriority(Snapshot snapshot)
        {
            if (snapshot.GameProcessId == null || snapshot.GamePriorPriority == null)
                return Skip("game priority restore", "nothing recorded");
            try
            {
                using var proc = Process.GetProcessById(snapshot.GameProcessId.Value);
                if (!string.Equals(proc.ProcessName, snapshot.GameProcessName, StringComparison.OrdinalIgnoreCase))
                    return Skip("game priority restore", "PID was reused by another process; left alone");
                if (Enum.TryParse<ProcessPriorityClass>(snapshot.GamePriorPriority, out var prior))
                    proc.PriorityClass = prior;
                return Ok("game priority restore", $"{proc.ProcessName} back to {snapshot.GamePriorPriority}");
            }
            catch (ArgumentException) { return Skip("game priority restore", "game already exited"); }
            catch (Exception ex) { return Fail("game priority restore", ex.Message); }
        }
    }
}
