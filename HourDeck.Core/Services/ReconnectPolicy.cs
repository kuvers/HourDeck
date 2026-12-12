// HourDeck
// Created by Kuvers
// Copyright (c) 2026 Kuvers.
// All rights reserved.

using System.Text.RegularExpressions;
using SteamKit2;

namespace HourDeck;

public static partial class ReconnectPolicy
{
    public const int MaxTotalSlots = 32;

    public static int GetBackoffSeconds(int attempt) => attempt switch
    {
        <= 1 => 5,
        2 => 15,
        3 => 30,
        _ => 60
    };

    public static bool IsFatalAuthError(EResult result) => result is
        EResult.InvalidPassword or
        EResult.AccessDenied or
        EResult.Expired or
        EResult.AccountDisabled or
        EResult.AccountLockedDown or
        EResult.AccountNotFound;

    public static bool IsRateLimited(EResult result) => result is
        EResult.RateLimitExceeded or
        EResult.AccountLoginDeniedThrottle;

    public static bool TryParseAppId(string? raw, out uint appId)
    {
        appId = 0;
        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var trimmed = raw.Trim();
        var urlMatch = SteamUrlRegex().Match(trimmed);
        if (urlMatch.Success)
            trimmed = urlMatch.Groups[1].Value;

        return uint.TryParse(trimmed, out appId) && appId > 0;
    }

    public static IReadOnlyList<uint> ParseBulkAppIds(string? raw)
    {
        var result = new List<uint>();
        if (string.IsNullOrWhiteSpace(raw))
            return result;

        var seen = new HashSet<uint>();
        foreach (Match m in SteamUrlRegex().Matches(raw))
        {
            if (uint.TryParse(m.Groups[1].Value, out uint id) && id > 0 && seen.Add(id))
                result.Add(id);
        }

        // Remove URLs before scanning plain numbers so we don't pick up trailing URL digits
        var cleaned = SteamUrlRegex().Replace(raw, " ");
        foreach (var token in cleaned.Split([',', ';', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (uint.TryParse(token.Trim(), out uint id) && id > 0 && seen.Add(id))
                result.Add(id);
        }
        return result;
    }

    public static int GetMaxGameSlots(string? customGameTitle) =>
        string.IsNullOrWhiteSpace(customGameTitle) ? MaxTotalSlots : MaxTotalSlots - 1;

    [GeneratedRegex(@"store\.steampowered\.com/app/(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex SteamUrlRegex();
}
