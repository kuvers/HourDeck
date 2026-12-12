using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace HourDeck.Tests;

public sealed class UpdateServiceTests
{
    [Theory]
    [InlineData("v1.0.1", 1, 0, 1, 0)]
    [InlineData("1.2.3", 1, 2, 3, 0)]
    [InlineData("v2.10.4.5", 2, 10, 4, 5)]
    [InlineData("v1.5.0-beta.1", 1, 5, 0, 0)]
    public void ParseVersion_ValidInputs_NormalizesCorrectly(string raw, int maj, int min, int bld, int rev)
    {
        var parsed = UpdateService.ParseVersion(raw);
        Assert.NotNull(parsed);
        Assert.Equal(new Version(maj, min, bld, rev), parsed);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-a-version")]
    public void ParseVersion_InvalidInputs_ReturnsNull(string? raw)
    {
        Assert.Null(UpdateService.ParseVersion(raw));
    }

    [Fact]
    public void IsNewerVersion_ComparesNormalizedVersionsAccurately()
    {
        Assert.True(UpdateService.IsNewerVersion(new Version(1, 0, 0, 0), new Version(1, 0, 1, 0)));
        Assert.True(UpdateService.IsNewerVersion(new Version(1, 2, 0), new Version(1, 10, 0)));
        Assert.False(UpdateService.IsNewerVersion(new Version(1, 0, 0, 0), new Version(1, 0, 0)));
        Assert.False(UpdateService.IsNewerVersion(new Version(1, 2, 0, 0), new Version(1, 1, 9, 0)));
    }

    [Fact]
    public void ParseGitHubReleaseJson_ExtractsAssetsAndReleaseNotes()
    {
        const string json = """
        {
          "tag_name": "v1.0.1",
          "name": "HourDeck v1.0.1",
          "draft": false,
          "prerelease": false,
          "html_url": "https://github.com/kuvers/HourDeck/releases/tag/v1.0.1",
          "body": "- Fixed reconnect timing\n- Added auto-update UI",
          "assets": [
            {
              "name": "HourDeck-Setup.exe",
              "size": 65000000,
              "browser_download_url": "https://example.com/HourDeck-Setup.exe"
            },
            {
              "name": "HourDeck-Setup.exe.sha256",
              "size": 84,
              "browser_download_url": "https://example.com/HourDeck-Setup.exe.sha256"
            },
            {
              "name": "HourDeck-win-x64.zip",
              "size": 62000000,
              "browser_download_url": "https://example.com/HourDeck-win-x64.zip"
            },
            {
              "name": "HourDeck-win-x64.zip.sha256",
              "size": 86,
              "browser_download_url": "https://example.com/HourDeck-win-x64.zip.sha256"
            }
          ]
        }
        """;

        var info = UpdateService.ParseGitHubReleaseJson(json);
        Assert.NotNull(info);
        Assert.Equal(new Version(1, 0, 1, 0), info.Version);
        Assert.Equal("v1.0.1", info.TagName);
        Assert.Contains("Fixed reconnect timing", info.ReleaseNotes);
        Assert.Equal("https://example.com/HourDeck-Setup.exe", info.InstallerUrl);
        Assert.Equal("https://example.com/HourDeck-Setup.exe.sha256", info.InstallerSha256Url);
        Assert.Equal("https://example.com/HourDeck-win-x64.zip", info.PortableZipUrl);
        Assert.Equal("https://example.com/HourDeck-win-x64.zip.sha256", info.PortableZipSha256Url);
    }

    [Fact]
    public void ParseGitHubReleaseJson_IgnoresDraftOrPrerelease()
    {
        const string draftJson = """{"tag_name":"v1.0.2","draft":true,"prerelease":false,"assets":[]}""";
        const string preJson = """{"tag_name":"v1.0.2","draft":false,"prerelease":true,"assets":[]}""";

        Assert.Null(UpdateService.ParseGitHubReleaseJson(draftJson));
        Assert.Null(UpdateService.ParseGitHubReleaseJson(preJson));
    }

    [Fact]
    public async Task ParseSha256TextAndVerifyFile_ValidatesRealFileHash()
    {
        var tempFile = Path.GetTempFileName();
        try
        {
            var payload = Encoding.UTF8.GetBytes("HourDeck update binary payload");
            await File.WriteAllBytesAsync(tempFile, payload);

            var expectedHash = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
            var shaContent = $"{expectedHash}  HourDeck-Setup.exe\n";

            var parsed = UpdateService.ParseSha256Text(shaContent, "HourDeck-Setup.exe");
            Assert.Equal(expectedHash, parsed);
            Assert.True(await UpdateService.VerifyFileSha256Async(tempFile, parsed!));
            Assert.False(await UpdateService.VerifyFileSha256Async(tempFile, new string('0', 64)));
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public void ExtractChangelogForVersion_ReturnsMatchingSection()
    {
        const string md = """
        # HourDeck Changelog

        ## v1.0.1
        - Added built-in updater
        - Improved log clarity

        ## v1.0.0
        - Initial release
        """;

        var v101 = UpdateService.ExtractChangelogForVersion(md, new Version(1, 0, 1, 0));
        Assert.Contains("Added built-in updater", v101);
        Assert.DoesNotContain("Initial release", v101);

        var v100 = UpdateService.ExtractChangelogForVersion(md, new Version(1, 0, 0, 0));
        Assert.Equal("- Initial release", v100);
    }

    [Fact]
    public void Lang_AllSupportedLanguages_ContainUpdateStrings()
    {
        string[] keys =
        [
            "about_whats_new", "update_check_btn", "update_checking", "update_up_to_date",
            "update_available", "update_badge", "update_badge_tip", "update_none_yet",
            "update_error", "update_download_btn", "update_downloading", "update_verifying",
            "update_installing", "update_failed", "update_auto_chk", "update_no_notes"
        ];

        var original = Lang.Current;
        try
        {
            foreach (var lang in Lang.Supported)
            {
                Lang.Set(lang.Code);
                foreach (var key in keys)
                {
                    var val = Lang.T(key);
                    Assert.False(string.IsNullOrWhiteSpace(val), $"Missing '{key}' for '{lang.Code}'");
                    Assert.NotEqual(key, val);
                }
            }
        }
        finally
        {
            Lang.Set(original);
        }
    }
}
