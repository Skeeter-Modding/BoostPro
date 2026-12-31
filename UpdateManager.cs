using System;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace BoostProUI
{
    public sealed class UpdateRelease
    {
        private const long MaximumInstallerSize = 512L * 1024 * 1024;

        private UpdateRelease(string version, string downloadUrl, long size, string sha256)
        {
            Version = version;
            DownloadUrl = downloadUrl;
            Size = size;
            Sha256 = sha256;
        }

        public string Version { get; }
        public string DownloadUrl { get; }
        public long Size { get; }
        public string Sha256 { get; }

        public static string FormatApplicationVersion(System.Version version) =>
            $"{version.Major}.{version.Minor}.{Math.Max(version.Build, 0)}";

        private static System.Version NormalizeVersion(System.Version version) =>
            new System.Version(
                version.Major, version.Minor, Math.Max(version.Build, 0), Math.Max(version.Revision, 0));

        public static bool TryParseLatest(string json, string currentVersion, out UpdateRelease? release)
        {
            release = null;
            try
            {
                using var document = JsonDocument.Parse(json);
                var root = document.RootElement;
                if (!root.TryGetProperty("tag_name", out var tagElement) ||
                    !System.Version.TryParse((tagElement.GetString() ?? "").TrimStart('v', 'V'), out var parsedLatest) ||
                    !System.Version.TryParse(currentVersion, out var parsedCurrent))
                    return false;
                var latest = NormalizeVersion(parsedLatest);
                var current = NormalizeVersion(parsedCurrent);
                if (latest <= current)
                    return false;
                if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
                    return false;

                foreach (var asset in assets.EnumerateArray())
                {
                    if (!asset.TryGetProperty("name", out var nameElement) ||
                        nameElement.GetString() != "BoostPro_Setup.exe" ||
                        !asset.TryGetProperty("browser_download_url", out var urlElement) ||
                        !Uri.TryCreate(urlElement.GetString(), UriKind.Absolute, out var uri) ||
                        uri.Scheme != Uri.UriSchemeHttps ||
                        !string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase) ||
                        !uri.AbsolutePath.Contains("/releases/download/", StringComparison.Ordinal) ||
                        !string.Equals(Path.GetFileName(uri.AbsolutePath), "BoostPro_Setup.exe", StringComparison.Ordinal) ||
                        !asset.TryGetProperty("size", out var sizeElement) ||
                        !sizeElement.TryGetInt64(out long size) || size <= 0 || size > MaximumInstallerSize ||
                        !asset.TryGetProperty("digest", out var digestElement) ||
                        !TryParseSha256(digestElement.GetString(), out string sha256))
                        continue;

                    string releaseVersion = latest.Revision == 0
                        ? latest.ToString(3)
                        : latest.ToString();
                    release = new UpdateRelease(releaseVersion, uri.AbsoluteUri, size, sha256);
                    return true;
                }
            }
            catch (JsonException)
            {
                return false;
            }
            catch (InvalidOperationException)
            {
                return false;
            }

            return false;
        }

        public static bool VerifySha256(byte[] content, string expectedSha256)
        {
            if (!TryParseSha256("sha256:" + expectedSha256, out string parsed))
                return false;

            byte[] expected = Convert.FromHexString(parsed);
            byte[] actual = SHA256.HashData(content);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }

        private static bool TryParseSha256(string? digest, out string sha256)
        {
            sha256 = "";
            if (digest == null || !digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                return false;

            string value = digest.Substring("sha256:".Length);
            if (value.Length != 64)
                return false;
            foreach (char c in value)
                if (!Uri.IsHexDigit(c))
                    return false;

            sha256 = value.ToLowerInvariant();
            return true;
        }

        public async Task<string> DownloadInstallerAsync(
            HttpClient client, string destinationDirectory, CancellationToken cancellationToken = default)
        {
            Directory.CreateDirectory(destinationDirectory);
            string destination = Path.Combine(destinationDirectory, $"BoostPro_Setup_{Version}.exe");
            if (File.Exists(destination))
            {
                if (await VerifyFileAsync(destination, cancellationToken).ConfigureAwait(false))
                    return destination;
                throw new IOException($"An existing update file failed verification and was left untouched: {destination}");
            }

            string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".download";
            try
            {
                using var response = await client.GetAsync(
                    DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                if (response.Content.Headers.ContentLength.HasValue &&
                    response.Content.Headers.ContentLength.Value != Size)
                    throw new InvalidDataException("The update download size did not match the release metadata.");

                using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                using var file = new FileStream(
                    temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[81920];
                long total = 0;
                int read;
                while ((read = await source.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken)
                           .ConfigureAwait(false)) != 0)
                {
                    total += read;
                    if (total > Size)
                        throw new InvalidDataException("The update download was larger than the release metadata.");
                    hash.AppendData(buffer, 0, read);
                    await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                }

                await file.FlushAsync(cancellationToken).ConfigureAwait(false);
                await file.DisposeAsync().ConfigureAwait(false);
                byte[] actual = hash.GetHashAndReset();
                byte[] expected = Convert.FromHexString(Sha256);
                if (total != Size || !CryptographicOperations.FixedTimeEquals(actual, expected))
                    throw new InvalidDataException("The downloaded update failed its size or SHA-256 verification.");

                File.Move(temporary, destination);
                return destination;
            }
            finally
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
            }
        }

        private async Task<bool> VerifyFileAsync(string path, CancellationToken cancellationToken)
        {
            var info = new FileInfo(path);
            if (info.Length != Size)
                return false;

            await using var file = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[81920];
            int read;
            while ((read = await file.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken)
                       .ConfigureAwait(false)) != 0)
                hash.AppendData(buffer, 0, read);

            byte[] expected = Convert.FromHexString(Sha256);
            return CryptographicOperations.FixedTimeEquals(hash.GetHashAndReset(), expected);
        }
    }
}
