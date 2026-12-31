using System;
using System.Linq;
using BoostProUI;

// Dependency-free checks for the pure logic. Run: dotnet run --project tests
int failures = 0;
void Check(bool condition, string name)
{
    Console.WriteLine((condition ? "PASS " : "FAIL ") + name);
    if (!condition) failures++;
}

var safe = CoreLogic.ProfileSelection(ProfileKind.Safe);
Check(!safe.Contains("killbloat") && !safe.Contains("standby") && !safe.Contains("memcompression"),
    "Safe profile excludes aggressive steps");
Check(CoreLogic.ProfileSelection(ProfileKind.Gaming).Contains("gamedvr"),
    "Gaming profile includes Game DVR off");
Check(CoreLogic.ProfileSelection(ProfileKind.Aggressive).Contains("network"),
    "Aggressive profile includes network tweak");

foreach (string banned in CoreLogic.NeverTouchProcesses)
    Check(!CoreLogic.IsSafeToClose(banned), $"never closes {banned}");
Check(CoreLogic.IsSafeToClose("Widgets"), "Widgets may be closed after confirmation");
Check(!CoreLogic.IsSafeToClose("Spotify"), "Spotify is never closed");
Check(!CoreLogic.IsSafeToClose("SomeRandomApp"), "unknown apps are never closed");

Check(!CoreLogic.ServicesFor(ProfileKind.Aggressive).Contains("RemoteRegistry"),
    "RemoteRegistry is never in a service list");
Check(!CoreLogic.ServicesFor(ProfileKind.Aggressive).Contains("WbioSrvc"),
    "WbioSrvc (Windows Hello) is never stopped");
Check(!CoreLogic.ServicesFor(ProfileKind.Safe).Contains("Spooler"),
    "Safe profile keeps printing");

var summary = CoreLogic.Summarize(new[]
{
    new CoreLogic.StepResult { Step = "a", Success = true },
    new CoreLogic.StepResult { Step = "b", Success = true, Skipped = true },
    new CoreLogic.StepResult { Step = "c", Success = false }
});
Check(summary.Contains("1 succeeded") && summary.Contains("1 skipped") && summary.Contains("1 failed"),
    "summary counts ok/skip/fail honestly");

Check(CoreLogic.IsNewerVersion("1.2.0", "1.1.0") && !CoreLogic.IsNewerVersion("1.1.0", "1.1.0"),
    "version comparison");
Check(CoreLogic.FormatBytes(1536) == "1.5 KB", "byte formatting");

Console.WriteLine(failures == 0 ? "ALL PASS" : $"{failures} FAILURE(S)");
return failures;
