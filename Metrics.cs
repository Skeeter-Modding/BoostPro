using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using Microsoft.Win32;

namespace BoostProUI
{
    /// <summary>Honest before/after measurement using only built-in counters.
    /// These numbers describe the machine state; they are not a promise of FPS.</summary>
    public static class Metrics
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct MEMORYSTATUSEX
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

        public sealed class Sample
        {
            public ulong TotalRamBytes;
            public ulong AvailableRamBytes;
            public double CpuPercent;
            public int ProcessCount;
            public int RunningServiceCount;
            public int StartupItemCount;
            public long TempBytesOlderThanOneDay;

            public string Describe() =>
                $"RAM available {CoreLogic.FormatBytes((long)AvailableRamBytes)} of {CoreLogic.FormatBytes((long)TotalRamBytes)} | " +
                $"CPU {CpuPercent:F0}% (1s sample) | processes {ProcessCount} | running services {RunningServiceCount} | " +
                $"startup items {StartupItemCount} | old temp files {CoreLogic.FormatBytes(TempBytesOlderThanOneDay)}";
        }

        public static Sample Capture()
        {
            var s = new Sample();
            var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            if (GlobalMemoryStatusEx(ref mem))
            {
                s.TotalRamBytes = mem.ullTotalPhys;
                s.AvailableRamBytes = mem.ullAvailPhys;
            }
            s.CpuPercent = SampleCpuPercent();
            var procs = Process.GetProcesses();
            s.ProcessCount = procs.Length;
            foreach (var p in procs) p.Dispose();
            try { s.RunningServiceCount = ServiceController.GetServices().Count(x => x.Status == ServiceControllerStatus.Running); }
            catch { s.RunningServiceCount = -1; }
            s.StartupItemCount = CountStartupItems();
            s.TempBytesOlderThanOneDay = TempBytes(olderThan: TimeSpan.FromDays(1), countOnly: true, out _);
            return s;
        }

        /// <summary>Cheap label stats for the UI timer: no 1-second CPU sample, no temp walk.</summary>
        public static string QuickStats()
        {
            var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            if (!GlobalMemoryStatusEx(ref mem)) return "RAM: unavailable";
            var procs = Process.GetProcesses();
            int count = procs.Length;
            foreach (var proc in procs) proc.Dispose();
            return $"RAM available {CoreLogic.FormatBytes((long)mem.ullAvailPhys)} of " +
                   $"{CoreLogic.FormatBytes((long)mem.ullTotalPhys)} | processes {count}";
        }

        private static double SampleCpuPercent()
        {
            if (!GetSystemTimes(out long idle1, out long kernel1, out long user1)) return -1;
            System.Threading.Thread.Sleep(1000);
            if (!GetSystemTimes(out long idle2, out long kernel2, out long user2)) return -1;
            long idle = idle2 - idle1;
            long total = (kernel2 - kernel1) + (user2 - user1);
            if (total <= 0) return -1;
            return Math.Max(0, Math.Min(100, (1.0 - (double)idle / total) * 100.0));
        }

        public static int CountStartupItems()
        {
            int count = 0;
            try
            {
                string folder = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
                if (Directory.Exists(folder)) count += Directory.GetFiles(folder).Length;
            }
            catch { /* counted as zero; surfaced by caller if needed */ }
            foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
            {
                try
                {
                    using var key = hive.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
                    if (key != null) count += key.GetValueNames().Length;
                }
                catch { /* ignore unreadable hive */ }
            }
            return count;
        }

        /// <summary>Walk temp recursively. countOnly=true measures; otherwise deletes files
        /// older than the cutoff and reports freed bytes. Locked files are skipped, not hidden.</summary>
        public static long TempBytes(TimeSpan olderThan, bool countOnly, out int fileCount)
        {
            long bytes = 0; fileCount = 0;
            string root = Path.GetTempPath();
            var cutoff = DateTime.UtcNow - olderThan;
            try
            {
                foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                {
                    try
                    {
                        var info = new FileInfo(file);
                        if (info.LastWriteTimeUtc > cutoff) continue;
                        long len = info.Length;
                        if (!countOnly) File.Delete(file);
                        bytes += len; fileCount++;
                    }
                    catch { /* locked/in-use: skip */ }
                }
            }
            catch { /* enumeration failure: return what we have */ }
            return bytes;
        }
    }
}
