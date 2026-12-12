using System.Xml;
using Xunit;

namespace HourDeck.Tests;

public sealed class LocalSteamParserTests
{
    [Fact]
    public void ParseAppManifest_ValidAcf_ReturnsGameEntry()
    {
        const string acf = """
            "AppState"
            {
                "appid"     "730"
                "Universe"  "1"
                "name"      "Counter-Strike 2"
                "StateFlags" "4"
            }
            """;

        var entry = LocalSteamWorker.ParseAppManifest(acf);

        Assert.NotNull(entry);
        Assert.Equal(730u, entry!.AppId);
        Assert.Equal("Counter-Strike 2", entry.Name);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\"AppState\" { \"appid\" \"0\" \"name\" \"Invalid\" }")]
    [InlineData("\"AppState\" { \"name\" \"MissingId\" }")]
    public void ParseAppManifest_InvalidOrEmpty_ReturnsNull(string acf)
    {
        Assert.Null(LocalSteamWorker.ParseAppManifest(acf));
    }

    [Fact]
    public void ParseLibraryFolders_ExtractsAllUnescapedPaths()
    {
        const string vdf = """
            "libraryfolders"
            {
                "0"
                {
                    "path"      "C:\\Program Files (x86)\\Steam"
                }
                "1"
                {
                    "path"      "D:\\SteamLibrary"
                }
            }
            """;

        var paths = LocalSteamWorker.ParseLibraryFolders(vdf);

        Assert.Equal(2, paths.Count);
        Assert.Equal(@"C:\Program Files (x86)\Steam", paths[0]);
        Assert.Equal(@"D:\SteamLibrary", paths[1]);
    }

    [Fact]
    public void GetStubEventName_FormatsDeterministicName()
    {
        var name = LocalSteamWorker.GetStubEventName(1234, 730);
        Assert.Equal(@"Local\HourDeck_Stub_1234_730", name);
    }

    [Fact]
    public void ParseSteamCommunityGamesXml_ValidXml_ExtractsGames()
    {
        const string xml = """
            <gamesList>
              <games>
                <game>
                  <appID>730</appID>
                  <name><![CDATA[Counter-Strike 2]]></name>
                </game>
                <game>
                  <appID>570</appID>
                  <name>Dota 2</name>
                </game>
              </games>
            </gamesList>
            """;

        var games = LocalSteamWorker.ParseSteamCommunityGamesXml(xml);
        Assert.Equal(2, games.Count);
        Assert.Equal(730u, games[0].AppId);
        Assert.Equal("Counter-Strike 2", games[0].Name);
    }

    [Fact]
    public void ParseSteamCommunityGamesXml_WithDtd_ThrowsXmlException()
    {
        const string xxe = """
            <!DOCTYPE foo [<!ENTITY xxe SYSTEM "file:///etc/passwd">]>
            <gamesList><games><game><appID>730</appID><name>&xxe;</name></game></games></gamesList>
            """;

        Assert.Throws<XmlException>(() => LocalSteamWorker.ParseSteamCommunityGamesXml(xxe));
    }

    [Fact]
    public void StubEventWaitHandle_SignalsGracefulExit()
    {
        var evName = LocalSteamWorker.GetStubEventName(99999, 730);
        using var parent = new EventWaitHandle(false, EventResetMode.ManualReset, evName);
        using var child = EventWaitHandle.OpenExisting(evName);

        Assert.False(child.WaitOne(0));
        parent.Set();
        Assert.True(child.WaitOne(100));
    }

    [Fact]
    public void IsPrivateProfileXml_DetectsPrivateErrorNode()
    {
        const string privateXml = """
            <response>
              <error><![CDATA[This profile is private.]]></error>
            </response>
            """;
        const string publicXml = """
            <gamesList>
              <games>
                <game><appID>730</appID><name>Counter-Strike 2</name></game>
              </games>
            </gamesList>
            """;

        Assert.True(LocalSteamWorker.IsPrivateProfileXml(privateXml));
        Assert.False(LocalSteamWorker.IsPrivateProfileXml(publicXml));
        Assert.False(LocalSteamWorker.IsPrivateProfileXml(string.Empty));
    }

    [Fact]
    public async Task LocalSteamWorker_StopAsyncAndDispose_AreIdempotent()
    {
        var worker = new LocalSteamWorker();
        await worker.StopAsync();
        await worker.StopAsync();
        worker.Dispose();
        worker.Dispose();
        Assert.False(worker.IsRunning);
    }
}
