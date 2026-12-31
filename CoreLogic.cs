using System;
using System.Collections.Generic;
using System.Linq;

namespace BoostProUI
{
    public enum RiskLevel { Safe, Moderate, Aggressive }

    public enum ProfileKind { Safe, Gaming, Aggressive, Custom }

    /// <summary>Pure, testable logic: tweak catalog, profiles, safety lists, summaries.
    /// No WinForms / registry / service dependencies so it can be unit-tested anywhere.</summary>
    public static class CoreLogic
    {
        public sealed class TweakDef
        {
            public string Id = "";
            public string Label = "";
            public RiskLevel Risk;
            public string ExpectedEffect = "";
            public bool InSafe;
            public bool InGaming;
            public bool InAggressive;
        }

        public static readonly TweakDef[] Tweaks =
        {
            new TweakDef { Id="services", Label="Stop background services (snapshot-restored)", Risk=RiskLevel.Moderate,
                ExpectedEffect="Frees the RAM/CPU those services were using; restored exactly from snapshot.",
                InSafe=true, InGaming=true, InAggressive=true },
            new TweakDef { Id="temp", Label="Clear temp files older than 1 day", Risk=RiskLevel.Safe,
                ExpectedEffect="Frees disk space. Does not speed up a running game.",
                InSafe=true, InGaming=true, InAggressive=true },
            new TweakDef { Id="startup", Label="Disable my startup items (folder + HKCU Run)", Risk=RiskLevel.Moderate,
                ExpectedEffect="Faster sign-in and less background load after reboot. Fully restored from snapshot.",
                InSafe=false, InGaming=true, InAggressive=true },
            new TweakDef { Id="backgroundapps", Label="Disable background apps", Risk=RiskLevel.Safe,
                ExpectedEffect="Stops UWP apps running when closed; small RAM/CPU saving.",
                InSafe=true, InGaming=true, InAggressive=true },
            new TweakDef { Id="visualfx", Label="Reduce visual effects", Risk=RiskLevel.Safe,
                ExpectedEffect="Less DWM/GPU work for animations; most noticeable on low-end GPUs.",
                InSafe=false, InGaming=true, InAggressive=true },
            new TweakDef { Id="gamedvr", Label="Disable Game DVR capture", Risk=RiskLevel.Safe,
                ExpectedEffect="Stops background recording overhead; you lose Xbox clip capture.",
                InSafe=false, InGaming=true, InAggressive=true },
            new TweakDef { Id="fullscreen", Label="Disable fullscreen optimizations", Risk=RiskLevel.Moderate,
                ExpectedEffect="Can reduce input latency in some games; can hurt others. Test per game.",
                InSafe=false, InGaming=false, InAggressive=true },
            new TweakDef { Id="gpusched", Label="GPU hardware scheduling (restart)", Risk=RiskLevel.Moderate,
                ExpectedEffect="May reduce latency on supported GPUs/drivers; may cause issues on old drivers.",
                InSafe=false, InGaming=true, InAggressive=true },
            new TweakDef { Id="power", Label="High Performance power plan", Risk=RiskLevel.Safe,
                ExpectedEffect="CPU boosts sooner and stays higher; more heat/power. Prior plan restored from snapshot.",
                InSafe=false, InGaming=true, InAggressive=false },
            new TweakDef { Id="ultimatepower", Label="Ultimate Performance power plan", Risk=RiskLevel.Moderate,
                ExpectedEffect="Like High Performance with fewer power-saving transitions; more heat/power.",
                InSafe=false, InGaming=false, InAggressive=true },
            new TweakDef { Id="coreparking", Label="Disable CPU core parking (AC)", Risk=RiskLevel.Moderate,
                ExpectedEffect="Can reduce wake-up stutter; higher idle power/heat.",
                InSafe=false, InGaming=false, InAggressive=true },
            new TweakDef { Id="timerres", Label="Hold 0.5 ms timer resolution while BoostPro is open", Risk=RiskLevel.Moderate,
                ExpectedEffect="Only active while BoostPro stays open. Higher power use; benefit is system-dependent.",
                InSafe=false, InGaming=true, InAggressive=true },
            new TweakDef { Id="gamepriority", Label="Raise foreground game priority (Above Normal)", Risk=RiskLevel.Moderate,
                ExpectedEffect="Gives the focused game more CPU share under contention. Restored from snapshot.",
                InSafe=false, InGaming=true, InAggressive=true },
            new TweakDef { Id="network", Label="Disable Nagle per interface + network throttling", Risk=RiskLevel.Aggressive,
                ExpectedEffect="May lower latency for small-packet games; can increase CPU/network overhead. Test it.",
                InSafe=false, InGaming=false, InAggressive=true },
            new TweakDef { Id="telemetry", Label="Reduce telemetry / advertising ID / activity history", Risk=RiskLevel.Safe,
                ExpectedEffect="Privacy tweak, negligible performance effect. AllowTelemetry is ignored on Home/Pro.",
                InSafe=true, InGaming=true, InAggressive=true },
            new TweakDef { Id="killbloat", Label="Close listed background apps (asks first)", Risk=RiskLevel.Aggressive,
                ExpectedEffect="Immediately frees whatever RAM/CPU those apps were using. Unsaved work in them is lost.",
                InSafe=false, InGaming=false, InAggressive=true },
            new TweakDef { Id="trim", Label="Trim working set of listed background apps", Risk=RiskLevel.Aggressive,
                ExpectedEffect="Moves their pages to standby; frees 'used' RAM on paper, may cause reload stutter.",
                InSafe=false, InGaming=false, InAggressive=true },
            new TweakDef { Id="standby", Label="Purge standby memory list", Risk=RiskLevel.Aggressive,
                ExpectedEffect="Empties cached pages; usually unnecessary and can slow subsequent app launches.",
                InSafe=false, InGaming=false, InAggressive=true },
            new TweakDef { Id="memcompression", Label="Disable memory compression (restart)", Risk=RiskLevel.Aggressive,
                ExpectedEffect="Saves compression CPU, costs more paging on low-RAM systems. Often a net loss under 16 GB.",
                InSafe=false, InGaming=false, InAggressive=true },
        };

        public static HashSet<string> ProfileSelection(ProfileKind profile)
        {
            var set = new HashSet<string>();
            foreach (var t in Tweaks)
            {
                bool on = profile == ProfileKind.Safe ? t.InSafe
                        : profile == ProfileKind.Gaming ? t.InGaming
                        : profile == ProfileKind.Aggressive ? t.InAggressive
                        : false;
                if (on) set.Add(t.Id);
            }
            return set;
        }

        // Services by tier. Deliberately absent at every tier: WbioSrvc (Windows Hello),
        // RemoteRegistry (never started by BoostPro), and anything shell/input/driver related.
        public static readonly string[] SafeServices =
        {
            "Fax", "RetailDemo", "MapsBroker", "WMPNetworkSvc", "wisvc",
            "dmwappushservice", "lfsvc", "PhoneSvc", "WalletService", "icssvc"
        };

        public static readonly string[] GamingServices =
        {
            "SysMain", "WSearch", "DiagTrack", "WerSvc", "WpcMonSvc",
            "XblAuthManager", "XblGameSave", "XboxGipSvc", "XboxNetApiSvc"
        };

        // Aggressive: stopping these has visible side effects, labeled in the UI.
        public static readonly string[] AggressiveServices =
        {
            "BITS",            // Windows Update background transfers pause
            "DoSvc",           // Delivery Optimization pauses
            "Spooler",         // printing stops
            "TabletInputService", // touch keyboard / handwriting stops
            "ClickToRunSvc"    // Office updates pause
        };

        public static string[] ServicesFor(ProfileKind profile)
        {
            if (profile == ProfileKind.Safe) return SafeServices;
            if (profile == ProfileKind.Aggressive)
                return SafeServices.Concat(GamingServices).Concat(AggressiveServices).ToArray();
            return SafeServices.Concat(GamingServices).ToArray(); // Gaming + Custom default
        }

        // Background apps that may be closed/trimmed after explicit confirmation.
        // Never shell, input, driver, security, sync, or embedded-webview hosts.
        public static readonly string[] ClosableApps =
        {
            "YourPhone", "PhoneExperienceHost", "GameBar", "GameBarPresenceWriter",
            "Cortana", "WidgetService", "Widgets",
            "AdobeARM", "AcroTray", "jusched", "iTunesHelper"
        };

        public static readonly string[] NeverTouchProcesses =
        {
            "explorer", "StartMenuExperienceHost", "SearchHost", "SearchApp", "CTFMon",
            "TextInputHost", "msedgewebview2", "nvcontainer", "NVDisplay.Container",
            "SecurityHealthSystray", "OneDrive", "Spotify", "dwm", "csrss", "winlogon"
        };

        public static bool IsSafeToClose(string processName)
        {
            if (string.IsNullOrWhiteSpace(processName)) return false;
            string name = processName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                ? processName.Substring(0, processName.Length - 4) : processName;
            if (NeverTouchProcesses.Any(p => string.Equals(p, name, StringComparison.OrdinalIgnoreCase)))
                return false;
            return ClosableApps.Any(p => string.Equals(p, name, StringComparison.OrdinalIgnoreCase));
        }

        public sealed class StepResult
        {
            public string Step = "";
            public bool Success;
            public bool Skipped;
            public string Detail = "";
        }

        public static string Summarize(IEnumerable<StepResult> results)
        {
            var list = results.ToList();
            int ok = list.Count(r => r.Success && !r.Skipped);
            int skipped = list.Count(r => r.Skipped);
            int failed = list.Count(r => !r.Success && !r.Skipped);
            return $"{ok} succeeded, {skipped} skipped, {failed} failed (of {list.Count} steps)";
        }

        public static bool IsNewerVersion(string latest, string current)
        {
            if (!Version.TryParse(latest, out var l) || !Version.TryParse(current, out var c))
                return false;
            return l > c;
        }

        public static string FormatBytes(long bytes)
        {
            string[] units = { "B", "KB", "MB", "GB", "TB" };
            double v = bytes; int u = 0;
            while (v >= 1024 && u < units.Length - 1) { v /= 1024; u++; }
            return $"{v:F1} {units[u]}";
        }
    }
}
