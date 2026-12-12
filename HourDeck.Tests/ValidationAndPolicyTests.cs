using SteamKit2;
using Xunit;

namespace HourDeck.Tests;

public sealed class ValidationAndPolicyTests
{
    [Theory]
    [InlineData("730", true, 730u)]
    [InlineData("https://store.steampowered.com/app/570/Dota_2/", true, 570u)]
    [InlineData("0", false, 0u)]
    [InlineData("invalid", false, 0u)]
    public void TryParseAppId_ValidatesNumbersAndUrls(string input, bool expectedOk, uint expectedId)
    {
        var ok = ReconnectPolicy.TryParseAppId(input, out var id);
        Assert.Equal(expectedOk, ok);
        Assert.Equal(expectedId, id);
    }

    [Fact]
    public void GetMaxGameSlots_ReservesOneSlotWhenCustomTitleSet()
    {
        Assert.Equal(32, ReconnectPolicy.GetMaxGameSlots(null));
        Assert.Equal(32, ReconnectPolicy.GetMaxGameSlots("   "));
        Assert.Equal(31, ReconnectPolicy.GetMaxGameSlots("Custom Title"));
    }

    [Fact]
    public void ParseBulkAppIds_ParsesUrlsCommasSpacesAndDeduplicates()
    {
        var raw = "https://store.steampowered.com/app/730/CounterStrike_2/, 570 440; 730, invalid, 0";
        var ids = ReconnectPolicy.ParseBulkAppIds(raw);

        Assert.Equal([730u, 570u, 440u], ids);
    }

    [Fact]
    public void AccountConfig_LegacyInvisibleFlagMapsToPersonaMode()
    {
        var acc = new AccountConfig { Invisible = false };
        Assert.Equal(PersonaMode.Online, acc.Persona);
        acc.Invisible = true;
        Assert.Equal(PersonaMode.Invisible, acc.Persona);
    }

    [Fact]
    public void Lang_SupportsAllEightLanguagesWithoutMissingKeys()
    {
        Assert.Equal(8, Lang.Supported.Count);
        string[] requiredKeys =
        [
            "start", "pause", "opt_preventsleep", "streamer_mode", "relogin_btn",
            "local_err_nosteam", "local_err_nodll", "local_running", "local_no_games",
            "faq_q1", "faq_q13",
            "logs_title", "logs_btn", "logs_empty", "logs_clear",
            "log_started", "log_paused", "log_lib_updated", "log_lib_private",
            "log_lib_offline", "log_lib_need_start", "log_lib_refreshing",
            "log_stub_exited", "games_empty", "log_lib_empty", "local_private_empty", "local_offline_empty", "local_notsignedin_empty", "local_offline_banner", "about_btn", "about_title", "about_version", "about_author", "about_purpose", "about_copyright"
        ];

        foreach (var lang in Lang.Supported)
        {
            Lang.Set(lang.Code);
            foreach (var key in requiredKeys)
            {
                var val = Lang.T(key);
                Assert.False(string.IsNullOrWhiteSpace(val), $"Missing {key} for {lang.Code}");
                Assert.NotEqual(key, val);
            }
        }
    }
}
