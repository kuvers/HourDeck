// HourDeck
// Created by Kuvers
// Copyright (c) 2026 Kuvers.
// All rights reserved.

using Xunit;

namespace HourDeck.Tests;

public class GameNameHelperTests
{
    [Fact]
    public void BuildNameIndex_PrefersPrimaryLibraryAndCrossAccountNames()
    {
        var config = new AppConfig
        {
            LocalLibrary = [new GameEntry { AppId = 730, Name = "App 730" }],
            Accounts =
            [
                new AccountConfig
                {
                    Library = [new GameEntry { AppId = 12345, Name = "My Custom Game" }]
                }
            ]
        };
        var primary = new[] { new GameEntry { AppId = 12345, Name = "Primary Override" } };

        var index = GameNameHelper.BuildNameIndex(config, primary);

        Assert.Equal("Primary Override", GameNameHelper.ResolveGameName(12345, index));
        Assert.Equal("Counter-Strike 2", GameNameHelper.ResolveGameName(730, index));
        Assert.Equal("App 999999", GameNameHelper.ResolveGameName(999999, index));
    }

    [Fact]
    public void BuildNameIndex_SameAppIdAcrossSources_UsesHighestPriority()
    {
        var config = new AppConfig
        {
            LocalLibrary = [new GameEntry { AppId = 55555, Name = "From LocalLibrary" }],
            LocalGames = [new GameEntry { AppId = 55555, Name = "From LocalGames" }],
            Accounts =
            [
                new AccountConfig
                {
                    Library = [new GameEntry { AppId = 55555, Name = "From Account Library" }],
                    Games = [new GameEntry { AppId = 55555, Name = "From Account Games" }]
                }
            ]
        };

        var primary = new[] { new GameEntry { AppId = 55555, Name = "From Primary" } };
        Assert.Equal("From Primary", GameNameHelper.ResolveGameName(55555, GameNameHelper.BuildNameIndex(config, primary)));
        Assert.Equal("From LocalLibrary", GameNameHelper.ResolveGameName(55555, GameNameHelper.BuildNameIndex(config, null)));
    }

    [Fact]
    public void ResolveGameName_KeepsExistingNonPlaceholderName()
    {
        var index = new Dictionary<uint, string> { [730] = "Counter-Strike 2" };
        Assert.Equal("Custom CS2 Label", GameNameHelper.ResolveGameName(730, index, "Custom CS2 Label"));
    }

    [Fact]
    public void BuildNameIndex_HandlesNullAndEmptyLibraries()
    {
        var config = new AppConfig();
        var index = GameNameHelper.BuildNameIndex(config, primaryLibrary: null);
        Assert.Empty(index);
        Assert.Equal("App 424242", GameNameHelper.ResolveGameName(424242, index));
    }

    [Fact]
    public void ResolveGameName_UnknownAppId_FallsBackToPlaceholder()
    {
        var index = GameNameHelper.BuildNameIndex(new AppConfig());
        Assert.Equal("App 888888", GameNameHelper.ResolveGameName(888888, index));
    }

    [Fact]
    public void ResolveGameName_LegacyOverload_RemainsCompatible()
    {
        var config = new AppConfig
        {
            Accounts = [new AccountConfig { Library = [new GameEntry { AppId = 77777, Name = "Legacy Match" }] }]
        };
        Assert.Equal("Legacy Match", GameNameHelper.ResolveGameName(77777, config));
        Assert.Equal("Direct Name", GameNameHelper.ResolveGameName(77777, config, null, "Direct Name"));
        Assert.Equal("Counter-Strike 2", GameNameHelper.ResolveGameName(730, config));
    }

    [Theory]
    [InlineData("Counter-Strike 2", 730, "cs2", true)]
    [InlineData("Counter-Strike 2", 730, "counter 2", true)]
    [InlineData("PUBG: BATTLEGROUNDS", 578080, "pubg", true)]
    [InlineData("Grand Theft Auto V", 271590, "gta5", true)]
    [InlineData("Dota 2", 570, "570", true)]
    [InlineData("Dota 2", 570, "valorant", false)]
    public void MatchesSearch_SupportsAliasesTokensAndAppId(string name, uint appId, string query, bool expected)
    {
        Assert.Equal(expected, GameNameHelper.MatchesSearch(name, appId, query));
    }

    [Theory]
    [InlineData("https://store.steampowered.com/app/730/CounterStrike_2/", 730, "CounterStrike 2")]
    [InlineData("https://store.steampowered.com/app/570/Dota_2/?l=russian", 570, "Dota 2")]
    [InlineData("https://store.steampowered.com/app/730/CounterStrike_2/", 570, null)]
    [InlineData("730", 730, null)]
    public void TryExtractNameFromStoreUrl_ParsesValidMatchingUrls(string input, uint appId, string? expected)
    {
        Assert.Equal(expected, GameNameHelper.TryExtractNameFromStoreUrl(input, appId));
    }
}
