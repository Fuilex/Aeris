using System.Security.Cryptography;
using System.Text.Json;
using Aeris.Core.Models;

namespace Aeris.Core.Services;

public sealed record ReleaseAssetDigest(
    string FileName,
    string DownloadUrl,
    string? ExpectedSha256Hex);

public sealed record UpdateCheckResult(
    bool UpdateAvailable,
    string CurrentVersion,
    string LatestVersion,
    bool IsPrerelease,
    string ReleaseNotes,
    string ReleasePageUrl,
    ReleaseAssetDigest? InstallerAsset,
    bool IsCompatibleWithService,
    string CompatibilityNote);

public sealed record UpdateInstallReadiness(
    bool CanInstallNow,
    bool DeferredByActiveCall,
    bool ChecksumVerified,
    string Reason);

/// <summary>
/// Verified update check, channel selection (Stable/Beta), SHA-256 checksum validation,
/// app/service protocol compatibility checks, and active-call deferral guard (W21).
/// </summary>
public static class UpdateVerificationService
{
    public const int MinimumCompatibleServiceProtocol = 3;

    public static UpdateCheckResult ParseGitHubReleaseJson(
        string json,
        string currentVersion,
        UpdateChannel channel,
        ushort runningServiceProtocolVersion = 3)
    {
        using var doc = JsonDocument.Parse(json);
        JsonElement selected = default;
        bool found = false;

        if (doc.RootElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var rel in doc.RootElement.EnumerateArray())
            {
                bool draft = rel.TryGetProperty("draft", out var d) && d.GetBoolean();
                if (draft) continue;
                bool pre = rel.TryGetProperty("prerelease", out var p) && p.GetBoolean();
                if (channel == UpdateChannel.Stable && pre) continue;
                selected = rel;
                found = true;
                break;
            }
        }
        else if (doc.RootElement.ValueKind == JsonValueKind.Object)
        {
            bool pre = doc.RootElement.TryGetProperty("prerelease", out var p) && p.GetBoolean();
            if (channel == UpdateChannel.Beta || !pre)
            {
                selected = doc.RootElement;
                found = true;
            }
        }

        if (!found)
        {
            return new UpdateCheckResult(
                false, currentVersion, currentVersion, false, string.Empty,
                "https://github.com/Fuilex/Aeris/releases", null, true, "No matching release on channel.");
        }

        string tag = selected.TryGetProperty("tag_name", out var tagEl) ? (tagEl.GetString() ?? string.Empty) : string.Empty;
        string cleanRemote = NormalizeSemVer(tag);
        string cleanLocal = NormalizeSemVer(currentVersion);
        bool isPre = selected.TryGetProperty("prerelease", out var preEl) && preEl.GetBoolean();
        string body = selected.TryGetProperty("body", out var bodyEl) ? (bodyEl.GetString() ?? string.Empty) : string.Empty;
        string htmlUrl = selected.TryGetProperty("html_url", out var urlEl) ? (urlEl.GetString() ?? "https://github.com/Fuilex/Aeris/releases") : "https://github.com/Fuilex/Aeris/releases";

        // Parse optional SHA-256 digest embedded in release notes ("Aeris-Setup.exe: <64-hex>" or "<64-hex>  Aeris-Setup.exe")
        var digests = ParseChecksumsManifest(body);
        ReleaseAssetDigest? installer = null;
        if (selected.TryGetProperty("assets", out var assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assetsEl.EnumerateArray())
            {
                string name = asset.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? string.Empty) : string.Empty;
                string dl = asset.TryGetProperty("browser_download_url", out var dlEl) ? (dlEl.GetString() ?? string.Empty) : string.Empty;
                if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                    name.Contains("Setup", StringComparison.OrdinalIgnoreCase))
                {
                    digests.TryGetValue(name, out string? sha);
                    installer = new ReleaseAssetDigest(name, dl, sha);
                    break;
                }
            }
        }

        bool newer = IsRemoteNewer(cleanLocal, cleanRemote, isPre);
        bool svcCompatible = runningServiceProtocolVersion == 0 || runningServiceProtocolVersion >= MinimumCompatibleServiceProtocol;
        string compatNote = svcCompatible
            ? "App & AerisService protocol compatible."
            : $"Running AerisService protocol v{runningServiceProtocolVersion} will be upgraded alongside the installer.";

        return new UpdateCheckResult(
            newer,
            cleanLocal,
            cleanRemote,
            isPre,
            body.Length > 1200 ? body[..1200] + "..." : body,
            htmlUrl,
            installer,
            svcCompatible,
            compatNote);
    }

    public static Dictionary<string, string> ParseChecksumsManifest(string text)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(text)) return map;

        foreach (string rawLine in text.Split('\n'))
        {
            string line = rawLine.Trim().Replace("`", string.Empty, StringComparison.Ordinal);
            if (line.Length < 66) continue;

            // Format 1: "<64hex>  Aeris-Setup.exe" or "<64hex> *Aeris-Setup.exe"
            string[] parts = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && IsHex64(parts[0]))
            {
                string fname = parts[^1].TrimStart('*');
                map[fname] = parts[0].ToUpperInvariant();
                continue;
            }
            // Format 2: "Aeris-Setup.exe: <64hex>"
            int colon = line.IndexOf(':');
            if (colon > 0)
            {
                string left = line[..colon].Trim();
                string right = line[(colon + 1)..].Trim();
                if (IsHex64(right))
                    map[left] = right.ToUpperInvariant();
            }
        }
        return map;
    }

    public static bool VerifySha256(ReadOnlySpan<byte> content, string expectedSha256Hex)
    {
        if (!IsHex64(expectedSha256Hex)) return false;
        byte[] actual = SHA256.HashData(content);
        string actualHex = Convert.ToHexString(actual);
        return CryptographicOperations.FixedTimeEquals(
            System.Text.Encoding.ASCII.GetBytes(actualHex),
            System.Text.Encoding.ASCII.GetBytes(expectedSha256Hex.Trim().ToUpperInvariant()));
    }

    public static bool VerifyFileSha256(string filePath, string expectedSha256Hex)
    {
        if (!File.Exists(filePath) || !IsHex64(expectedSha256Hex)) return false;
        using var fs = File.OpenRead(filePath);
        byte[] actual = SHA256.HashData(fs);
        string actualHex = Convert.ToHexString(actual);
        return CryptographicOperations.FixedTimeEquals(
            System.Text.Encoding.ASCII.GetBytes(actualHex),
            System.Text.Encoding.ASCII.GetBytes(expectedSha256Hex.Trim().ToUpperInvariant()));
    }

    public static UpdateInstallReadiness EvaluateInstallReadiness(
        bool isCallActive,
        bool hasExpectedDigest,
        bool checksumVerified)
    {
        if (isCallActive)
        {
            return new UpdateInstallReadiness(
                CanInstallNow: false,
                DeferredByActiveCall: true,
                ChecksumVerified: checksumVerified,
                Reason: "Install deferred while a call/voice session is active.");
        }
        if (hasExpectedDigest && !checksumVerified)
        {
            return new UpdateInstallReadiness(
                CanInstallNow: false,
                DeferredByActiveCall: false,
                ChecksumVerified: false,
                Reason: "SHA-256 verification failed; refusing to launch unverified installer.");
        }
        return new UpdateInstallReadiness(
            CanInstallNow: true,
            DeferredByActiveCall: false,
            ChecksumVerified: checksumVerified,
            Reason: checksumVerified ? "Verified SHA-256; ready to install." : "Ready for user-confirmed install.");
    }

    private static string NormalizeSemVer(string tag)
    {
        string s = (tag ?? string.Empty).Trim().TrimStart('v', 'V');
        int dash = s.IndexOf('-');
        return dash >= 0 ? s[..dash] : s;
    }

    private static bool IsRemoteNewer(string localVer, string remoteVer, bool remoteIsPrerelease)
    {
        if (!Version.TryParse(localVer, out var l) || !Version.TryParse(remoteVer, out var r))
            return false;
        if (r > l) return true;
        return r == l && !remoteIsPrerelease && localVer.Contains('-');
    }

    private static bool IsHex64(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return false;
        string t = s.Trim();
        if (t.Length != 64) return false;
        foreach (char c in t)
        {
            bool hex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
            if (!hex) return false;
        }
        return true;
    }
}
