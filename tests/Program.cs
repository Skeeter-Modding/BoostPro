using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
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
string builtVersion = UpdateRelease.FormatApplicationVersion(new Version(1, 2, 1, 0));
Check(builtVersion == "1.2.1" && !CoreLogic.IsNewerVersion("1.2.1", builtVersion),
    "v1.2.1 assembly version is displayed and compared consistently");
Check(CoreLogic.FormatBytes(1536) == "1.5 KB", "byte formatting");

string releaseJson = """
{
  "tag_name": "v1.2.0",
  "assets": [{
    "name": "BoostPro_Setup.exe",
    "browser_download_url": "https://github.com/Skeeter-Modding/BoostPro/releases/download/1.2/BoostPro_Setup.exe",
    "size": 4,
    "digest": "sha256:9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08"
  }]
}
""";
Check(UpdateRelease.TryParseLatest(releaseJson, "1.1.0", out var update) &&
      update?.Version == "1.2.0" && update.Size == 4,
    "newer release with a GitHub SHA-256 digest is accepted");
Check(!UpdateRelease.TryParseLatest(releaseJson, "1.2.1", out _),
    "current release does not trigger an update");
Check(!UpdateRelease.TryParseLatest(releaseJson.Replace(
        "v1.2.0", "v1.2", StringComparison.Ordinal), "1.2.0", out _),
    "two-part GitHub tag matches the three-part application version");
Check(UpdateRelease.VerifySha256(Encoding.UTF8.GetBytes("test"),
        "9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08"),
    "installer SHA-256 matches expected digest");
Check(!UpdateRelease.VerifySha256(Encoding.UTF8.GetBytes("tampered"),
        "9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08"),
    "installer with incorrect SHA-256 is rejected");
Check(!UpdateRelease.TryParseLatest(releaseJson.Replace(
        "https://github.com/", "http://github.com/", StringComparison.Ordinal), "1.1.0", out _),
    "non-HTTPS update URL is rejected");
Check(!UpdateRelease.TryParseLatest(releaseJson.Replace(
        "sha256:", "md5:", StringComparison.Ordinal), "1.1.0", out _),
    "release without SHA-256 digest is rejected");
Check(!UpdateRelease.TryParseLatest(releaseJson.Replace(
        "\"size\": 4", "\"size\": 536870913", StringComparison.Ordinal), "1.1.0", out _),
    "oversized installer is rejected");

string updateTestDirectory = Path.Combine(Path.GetTempPath(), "BoostProUpdateTests-" + Guid.NewGuid().ToString("N"));
try
{
    Directory.CreateDirectory(updateTestDirectory);
    using (var client = new HttpClient(new StubHttpMessageHandler(Encoding.UTF8.GetBytes("test"))))
    {
        string installer = await update!.DownloadInstallerAsync(client, updateTestDirectory);
        Check(File.Exists(installer) && File.ReadAllText(installer) == "test",
            "downloaded installer is saved only after digest verification");
    }

    string rejectedDirectory = Path.Combine(updateTestDirectory, "rejected");
    using (var client = new HttpClient(new StubHttpMessageHandler(Encoding.UTF8.GetBytes("bad!"))))
    {
        bool rejected = false;
        try { await update!.DownloadInstallerAsync(client, rejectedDirectory); }
        catch (InvalidDataException) { rejected = true; }
        Check(rejected && !Directory.GetFiles(rejectedDirectory).Any(),
            "download with mismatched digest is rejected and temporary file removed");
    }
}
finally
{
    if (Directory.Exists(updateTestDirectory))
        Directory.Delete(updateTestDirectory, recursive: true);
}

Console.WriteLine(failures == 0 ? "ALL PASS" : $"{failures} FAILURE(S)");
return failures;

sealed class StubHttpMessageHandler(byte[] responseBody) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken) =>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(responseBody)
        });
}
