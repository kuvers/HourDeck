// HourDeck
// Created by Kuvers
// Copyright (c) 2026 Kuvers.
// All rights reserved.

using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace HourDeck;

public enum UpdateCheckStatus
{
    UpToDate,
    UpdateAvailable,
    NoReleases,
    Error
}

public sealed record ReleaseInfo(
    Version Version,
    string TagName,
    string Title,
    string ReleaseNotes,
    string HtmlUrl,
    string? InstallerUrl,
    string? InstallerSha256Url,
    long InstallerSizeBytes,
    string? PortableZipUrl,
    string? PortableZipSha256Url,
    long PortableZipSizeBytes);

public sealed record UpdateCheckResult(
    UpdateCheckStatus Status,
    ReleaseInfo? Release = null,
    string? ErrorMessage = null);

public static class UpdateService
{
    public const string LatestReleaseApiUrl = "https://api.github.com/repos/kuvers/HourDeck/releases/latest";
    public const string ReleasesPageUrl = "https://github.com/kuvers/HourDeck/releases";

    private static readonly HttpClient ApiClient = CreateClient(TimeSpan.FromSeconds(15));
    private static readonly HttpClient DownloadClient = CreateClient(TimeSpan.FromMinutes(15));

    private static HttpClient CreateClient(TimeSpan timeout)
    {
        var client = new HttpClient { Timeout = timeout };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("HourDeck-Updater/1.0");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    public static Version? ParseVersion(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var s = raw.Trim();
        if (s.StartsWith('v') || s.StartsWith('V'))
            s = s[1..];

        var dashIdx = s.IndexOfAny(['-', '+']);
        if (dashIdx >= 0)
            s = s[..dashIdx];

        if (!Version.TryParse(s, out var parsed))
            return null;

        return NormalizeVersion(parsed);
    }

    public static Version NormalizeVersion(Version v)
    {
        var build = v.Build >= 0 ? v.Build : 0;
        var rev = v.Revision >= 0 ? v.Revision : 0;
        return new Version(v.Major, v.Minor, build, rev);
    }

    public static bool IsNewerVersion(Version current, Version latest)
        => NormalizeVersion(latest) > NormalizeVersion(current);

    public static string FormatVersion(Version v)
    {
        var norm = NormalizeVersion(v);
        return norm.Revision > 0
            ? $"{norm.Major}.{norm.Minor}.{norm.Build}.{norm.Revision}"
            : $"{norm.Major}.{norm.Minor}.{norm.Build}";
    }

    public static ReleaseInfo? ParseGitHubReleaseJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        if (root.TryGetProperty("draft", out var draftProp) && draftProp.ValueKind == JsonValueKind.True)
            return null;
        if (root.TryGetProperty("prerelease", out var preProp) && preProp.ValueKind == JsonValueKind.True)
            return null;

        var tagName = root.TryGetProperty("tag_name", out var tagProp) ? tagProp.GetString() ?? "" : "";
        var version = ParseVersion(tagName);
        if (version is null) return null;

        var title = root.TryGetProperty("name", out var nameProp) ? nameProp.GetString() ?? tagName : tagName;
        var body = root.TryGetProperty("body", out var bodyProp) ? bodyProp.GetString() ?? "" : "";
        var htmlUrl = root.TryGetProperty("html_url", out var htmlProp) ? htmlProp.GetString() ?? ReleasesPageUrl : ReleasesPageUrl;

        string? installerUrl = null;
        string? installerShaUrl = null;
        long installerSize = 0;
        string? zipUrl = null;
        string? zipShaUrl = null;
        long zipSize = 0;

        if (root.TryGetProperty("assets", out var assetsProp) && assetsProp.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assetsProp.EnumerateArray())
            {
                var assetName = asset.TryGetProperty("name", out var an) ? an.GetString() ?? "" : "";
                var dlUrl = asset.TryGetProperty("browser_download_url", out var du) ? du.GetString() : null;
                var size = asset.TryGetProperty("size", out var sz) && sz.TryGetInt64(out var s) ? s : 0;
                if (string.IsNullOrWhiteSpace(dlUrl)) continue;

                if (assetName.Equals("HourDeck-Setup.exe", StringComparison.OrdinalIgnoreCase))
                {
                    installerUrl = dlUrl;
                    installerSize = size;
                }
                else if (assetName.Equals("HourDeck-Setup.exe.sha256", StringComparison.OrdinalIgnoreCase))
                {
                    installerShaUrl = dlUrl;
                }
                else if (assetName.Equals("HourDeck-win-x64.zip", StringComparison.OrdinalIgnoreCase))
                {
                    zipUrl = dlUrl;
                    zipSize = size;
                }
                else if (assetName.Equals("HourDeck-win-x64.zip.sha256", StringComparison.OrdinalIgnoreCase))
                {
                    zipShaUrl = dlUrl;
                }
            }
        }

        return new ReleaseInfo(
            Version: version,
            TagName: tagName,
            Title: title,
            ReleaseNotes: body.Trim(),
            HtmlUrl: htmlUrl,
            InstallerUrl: installerUrl,
            InstallerSha256Url: installerShaUrl,
            InstallerSizeBytes: installerSize,
            PortableZipUrl: zipUrl,
            PortableZipSha256Url: zipShaUrl,
            PortableZipSizeBytes: zipSize);
    }

    public static string? ParseSha256Text(string? content, string? expectedFileName = null)
    {
        if (string.IsNullOrWhiteSpace(content)) return null;
        var lines = content.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var line in lines)
        {
            var parts = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) continue;
            var candidate = parts[0].Trim();
            if (candidate.Length != 64 || !IsHex(candidate)) continue;

            if (!string.IsNullOrWhiteSpace(expectedFileName) && parts.Length > 1)
            {
                var filePart = parts[^1].TrimStart('*');
                if (!filePart.EndsWith(expectedFileName, StringComparison.OrdinalIgnoreCase))
                    continue;
            }

            return candidate.ToLowerInvariant();
        }
        return null;
    }

    private static bool IsHex(string s)
    {
        foreach (var c in s)
        {
            var ok = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
            if (!ok) return false;
        }
        return true;
    }

    public static async Task<bool> VerifyFileSha256Async(string filePath, string expectedHash, CancellationToken ct = default)
    {
        await using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        var hashBytes = await SHA256.HashDataAsync(fs, ct).ConfigureAwait(false);
        var actual = Convert.ToHexString(hashBytes);
        return actual.Equals(expectedHash.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    public static string ExtractChangelogForVersion(string? markdown, Version targetVersion)
    {
        if (string.IsNullOrWhiteSpace(markdown)) return string.Empty;

        var targetStr = FormatVersion(targetVersion);
        var lines = markdown.Split(['\r', '\n']);
        var sb = new StringBuilder();
        var collecting = false;
        var foundExact = false;

        foreach (var rawLine in lines)
        {
            var line = rawLine.TrimEnd();
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                if (collecting) break;
                var heading = line[3..].Trim();
                var parsed = ParseVersion(heading);
                if (parsed is not null && NormalizeVersion(parsed) == NormalizeVersion(targetVersion))
                {
                    collecting = true;
                    foundExact = true;
                }
                else if (heading.Contains(targetStr, StringComparison.OrdinalIgnoreCase))
                {
                    collecting = true;
                    foundExact = true;
                }
                continue;
            }

            if (collecting)
                sb.AppendLine(line);
        }

        if (foundExact)
            return sb.ToString().Trim();

        // Fallback: return the first ## section
        sb.Clear();
        collecting = false;
        foreach (var rawLine in lines)
        {
            var line = rawLine.TrimEnd();
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                if (collecting) break;
                collecting = true;
                continue;
            }
            if (collecting)
                sb.AppendLine(line);
        }
        return sb.ToString().Trim();
    }

    public static async Task<UpdateCheckResult> CheckForUpdatesAsync(Version currentVersion, CancellationToken ct = default)
    {
        try
        {
            using var resp = await ApiClient.GetAsync(LatestReleaseApiUrl, ct).ConfigureAwait(false);
            if (resp.StatusCode == HttpStatusCode.NotFound)
                return new UpdateCheckResult(UpdateCheckStatus.NoReleases);

            if (!resp.IsSuccessStatusCode)
                return new UpdateCheckResult(UpdateCheckStatus.Error, ErrorMessage: $"HTTP {(int)resp.StatusCode}");

            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var release = ParseGitHubReleaseJson(json);
            if (release is null)
                return new UpdateCheckResult(UpdateCheckStatus.NoReleases);

            return IsNewerVersion(currentVersion, release.Version)
                ? new UpdateCheckResult(UpdateCheckStatus.UpdateAvailable, release)
                : new UpdateCheckResult(UpdateCheckStatus.UpToDate, release);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult(UpdateCheckStatus.Error, ErrorMessage: ex.Message);
        }
    }

    public static async Task DownloadAndVerifyAsync(
        string downloadUrl,
        string? sha256Url,
        string expectedFileName,
        string destinationPath,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        var dir = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var tempPartPath = destinationPath + ".part";
        try
        {
            if (File.Exists(tempPartPath))
                File.Delete(tempPartPath);

            using (var resp = await DownloadClient.GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
            {
                resp.EnsureSuccessStatusCode();
                var totalBytes = resp.Content.Headers.ContentLength ?? -1L;

                await using var netStream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using var fileStream = new FileStream(tempPartPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);

                var buffer = new byte[81920];
                long totalRead = 0;
                int read;
                while ((read = await netStream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    await fileStream.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    totalRead += read;
                    if (totalBytes > 0)
                        progress?.Report(Math.Clamp(totalRead * 100.0 / totalBytes, 0, 100));
                }
                progress?.Report(100);
            }

            if (!string.IsNullOrWhiteSpace(sha256Url))
            {
                var shaText = await ApiClient.GetStringAsync(sha256Url, ct).ConfigureAwait(false);
                var expectedHash = ParseSha256Text(shaText, expectedFileName);
                if (string.IsNullOrEmpty(expectedHash))
                    throw new InvalidDataException("Invalid SHA-256 checksum file.");

                var valid = await VerifyFileSha256Async(tempPartPath, expectedHash, ct).ConfigureAwait(false);
                if (!valid)
                    throw new InvalidDataException("SHA-256 checksum verification failed.");
            }

            if (File.Exists(destinationPath))
                File.Delete(destinationPath);
            File.Move(tempPartPath, destinationPath);
        }
        catch
        {
            try
            {
                if (File.Exists(tempPartPath))
                    File.Delete(tempPartPath);
            }
            catch { }
            throw;
        }
    }

    public static bool IsInstalledBuild(string? baseDirectory = null)
    {
        var dir = baseDirectory ?? AppContext.BaseDirectory;
        return File.Exists(Path.Combine(dir, "unins000.exe"));
    }

    public static string PreparePortableUpdateScript(string zipPath, string targetDir, string exePath, int currentPid)
    {
        var workDir = Path.Combine(Path.GetTempPath(), "HourDeckUpdate");
        var stagingDir = Path.Combine(workDir, "staging");
        if (Directory.Exists(stagingDir))
            Directory.Delete(stagingDir, recursive: true);
        Directory.CreateDirectory(stagingDir);

        ZipFile.ExtractToDirectory(zipPath, stagingDir, overwriteFiles: true);

        var sourceDir = stagingDir;
        var nested = Path.Combine(stagingDir, "HourDeck");
        if (Directory.Exists(nested) && File.Exists(Path.Combine(nested, "HourDeck.exe")))
            sourceDir = nested;

        var scriptPath = Path.Combine(workDir, "apply-portable-update.cmd");
        var cleanSource = sourceDir.TrimEnd('\\');
        var cleanTarget = targetDir.TrimEnd('\\');

        var script = $"""
@echo off
setlocal
:waitloop
tasklist /FI "PID eq {currentPid}" 2>NUL | find /I "{currentPid}" >NUL
if not errorlevel 1 (
    timeout /t 1 /nobreak >NUL
    goto waitloop
)
robocopy "{cleanSource}" "{cleanTarget}" /E /IS /IT /R:5 /W:1 >NUL
start "" "{exePath}"
rmdir /S /Q "{stagingDir}" >NUL 2>&1
del /F /Q "{zipPath}" >NUL 2>&1
del /F /Q "%~f0" >NUL 2>&1
""";
        File.WriteAllText(scriptPath, script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return scriptPath;
    }
}
