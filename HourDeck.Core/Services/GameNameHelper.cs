// HourDeck
// Created by Kuvers
// Copyright (c) 2026 Kuvers.
// All rights reserved.

using System.Text.RegularExpressions;

namespace HourDeck;

public static partial class GameNameHelper
{
    private static readonly Dictionary<uint, string> BuiltInNames = new()
    {
        [730] = "Counter-Strike 2",
        [570] = "Dota 2",
        [578080] = "PUBG: BATTLEGROUNDS",
        [271590] = "Grand Theft Auto V",
        [252490] = "Rust",
        [440] = "Team Fortress 2",
        [1172470] = "Apex Legends",
        [105600] = "Terraria",
        [4000] = "Garry's Mod",
        [230410] = "Warframe",
        [359550] = "Tom Clancy's Rainbow Six Siege",
        [1091500] = "Cyberpunk 2077",
        [1245620] = "ELDEN RING",
        [292030] = "The Witcher 3: Wild Hunt",
        [1085660] = "Destiny 2",
        [381210] = "Dead by Daylight",
        [413150] = "Stardew Valley",
        [550] = "Left 4 Dead 2",
        [10] = "Counter-Strike",
        [240] = "Counter-Strike: Source",
        [236390] = "War Thunder",
        [1174180] = "Red Dead Redemption 2",
        [250900] = "The Binding of Isaac: Rebirth",
        [620] = "Portal 2",
        [739630] = "Phasmophobia",
        [1938090] = "Call of Duty",
        [1599340] = "Lost Ark",
        [1623730] = "Palworld",
        [322330] = "Don't Starve Together",
        [892970] = "Valheim",
        [1203220] = "NARAKA: BLADEPOINT",
        [2357570] = "Overwatch 2"
    };

    private static readonly Dictionary<string, string[]> SearchAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["cs2"] = ["counter-strike 2", "730"],
        ["csgo"] = ["counter-strike 2", "730"],
        ["cs"] = ["counter-strike"],
        ["dota"] = ["dota 2", "570"],
        ["dota2"] = ["dota 2", "570"],
        ["pubg"] = ["pubg: battlegrounds", "578080"],
        ["gta5"] = ["grand theft auto v", "271590"],
        ["gtav"] = ["grand theft auto v", "271590"],
        ["tf2"] = ["team fortress 2", "440"],
        ["l4d2"] = ["left 4 dead 2", "550"],
        ["r6"] = ["rainbow six siege", "359550"],
        ["rdr2"] = ["red dead redemption 2", "1174180"],
        ["dst"] = ["don't starve together", "322330"],
        ["ow2"] = ["overwatch 2", "2357570"]
    };

    public static bool IsPlaceholderName(string? name, uint appId) =>
        string.IsNullOrWhiteSpace(name) ||
        string.Equals(name.Trim(), $"App {appId}", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Builds a single-pass AppId -> Name lookup index across the primary library,
    /// local lists, and all accounts so RefreshGamesList resolves names in O(1) per row.
    /// </summary>
    public static Dictionary<uint, string> BuildNameIndex(AppConfig config, IEnumerable<GameEntry>? primaryLibrary = null)
    {
        var index = new Dictionary<uint, string>();

        static void AddIfReal(Dictionary<uint, string> map, GameEntry entry)
        {
            if (!map.ContainsKey(entry.AppId) && !IsPlaceholderName(entry.Name, entry.AppId))
                map[entry.AppId] = entry.Name.Trim();
        }

        if (primaryLibrary is not null)
        {
            foreach (var g in primaryLibrary)
                AddIfReal(index, g);
        }

        foreach (var g in config.LocalLibrary)
            AddIfReal(index, g);
        foreach (var g in config.LocalGames)
            AddIfReal(index, g);

        foreach (var acc in config.Accounts)
        {
            foreach (var g in acc.Library)
                AddIfReal(index, g);
            foreach (var g in acc.Games)
                AddIfReal(index, g);
        }

        return index;
    }

    public static string ResolveGameName(uint appId, IReadOnlyDictionary<uint, string> nameIndex, string? currentName = null)
    {
        if (!IsPlaceholderName(currentName, appId))
            return currentName!.Trim();

        if (nameIndex.TryGetValue(appId, out var indexed))
            return indexed;

        if (BuiltInNames.TryGetValue(appId, out var builtIn))
            return builtIn;

        return $"App {appId}";
    }

    public static string ResolveGameName(uint appId, AppConfig config, IEnumerable<GameEntry>? primaryLibrary = null, string? currentName = null)
    {
        if (!IsPlaceholderName(currentName, appId))
            return currentName!.Trim();

        var index = BuildNameIndex(config, primaryLibrary);
        return ResolveGameName(appId, index, currentName);
    }

    public static bool MatchesSearch(string name, uint appId, string query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return true;

        var idText = appId.ToString();
        var trimmed = query.Trim();
        if (name.Contains(trimmed, StringComparison.OrdinalIgnoreCase) || idText.Contains(trimmed, StringComparison.Ordinal))
            return true;

        if (SearchAliases.TryGetValue(trimmed, out var aliasTargets))
        {
            foreach (var target in aliasTargets)
            {
                if (name.Contains(target, StringComparison.OrdinalIgnoreCase) || idText == target)
                    return true;
            }
        }

        var tokens = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0)
            return true;

        foreach (var token in tokens)
        {
            var matched = name.Contains(token, StringComparison.OrdinalIgnoreCase) ||
                          idText.Contains(token, StringComparison.Ordinal);

            if (!matched && SearchAliases.TryGetValue(token, out var tokenTargets))
            {
                matched = tokenTargets.Any(t =>
                    name.Contains(t, StringComparison.OrdinalIgnoreCase) || idText == t);
            }

            if (!matched)
                return false;
        }

        return true;
    }

    public static string? TryExtractNameFromStoreUrl(string input, uint appId)
    {
        if (string.IsNullOrWhiteSpace(input))
            return null;

        var match = StoreUrlNameRegex().Match(input);
        if (!match.Success)
            return null;

        if (!uint.TryParse(match.Groups[1].Value, out var urlId) || urlId != appId)
            return null;

        var rawSlug = Uri.UnescapeDataString(match.Groups[2].Value).Replace('_', ' ').Trim();
        return string.IsNullOrWhiteSpace(rawSlug) ? null : rawSlug;
    }

    [GeneratedRegex(@"store\.steampowered\.com/app/(\d+)/([^/?#\s]+)", RegexOptions.IgnoreCase)]
    private static partial Regex StoreUrlNameRegex();
}
