// HourDeck
// Created by Kuvers
// Copyright (c) 2026 Kuvers.
// All rights reserved.

using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace HourDeck;

public static class Storage
{
    private static readonly object Sync = new();
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("HourDeck_DPAPI_v1");
    private static readonly byte[] LegacyEntropy = Encoding.UTF8.GetBytes("PureIdle_DPAPI_v1");

    public static readonly string LegacyConfigDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "PureIdle");

    public static readonly string DefaultConfigDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "HourDeck");

    public static readonly string DefaultConfigPath = Path.Combine(DefaultConfigDir, "config.json");

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static AppConfig Load()
    {
        TryMigrateLegacyDirectory();
        return Load(DefaultConfigPath);
    }

    private static void TryMigrateLegacyDirectory()
    {
        lock (Sync)
        {
            try
            {
                if (File.Exists(DefaultConfigPath))
                    return;

                var legacyConfigPath = Path.Combine(LegacyConfigDir, "config.json");
                if (!File.Exists(legacyConfigPath))
                    return;

                Directory.CreateDirectory(DefaultConfigDir);
                File.Copy(legacyConfigPath, DefaultConfigPath, overwrite: false);

                var legacyBak = legacyConfigPath + ".bak";
                var newBak = DefaultConfigPath + ".bak";
                if (File.Exists(legacyBak) && !File.Exists(newBak))
                    File.Copy(legacyBak, newBak, overwrite: false);

                var legacyLog = Path.Combine(LegacyConfigDir, "error.log");
                var newLog = Path.Combine(DefaultConfigDir, "error.log");
                if (File.Exists(legacyLog) && !File.Exists(newLog))
                    File.Copy(legacyLog, newLog, overwrite: false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                CrashLogger.Log("Storage.TryMigrateLegacyDirectory", ex);
            }
        }
    }

    public static AppConfig Load(string configPath)
    {
        lock (Sync)
        {
            if (TryReadConfig(configPath, out var config))
                return Migrate(config);

            var backupPath = configPath + ".bak";
            if (File.Exists(configPath))
                TryBackupCorrupted(configPath);

            if (File.Exists(backupPath) && TryReadConfig(backupPath, out var recovered))
            {
                CrashLogger.Log("Storage.Load", new IOException("Recovered configuration from last-known-good .bak"));
                return Migrate(recovered);
            }

            return new AppConfig();
        }
    }

    private static bool TryReadConfig(string path, out AppConfig config)
    {
        config = new AppConfig();
        try
        {
            if (!File.Exists(path))
                return false;

            var json = File.ReadAllText(path, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(json))
                return false;

            var parsed = JsonSerializer.Deserialize<AppConfig>(json, JsonOpts);
            if (parsed is null)
                return false;

            config = parsed;
            return true;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            CrashLogger.Log("Storage.TryReadConfig", ex);
            return false;
        }
    }

    private static AppConfig Migrate(AppConfig config)
    {
        config.Accounts ??= [];
        config.LocalGames ??= [];
        config.LocalLibrary ??= [];
        // Only upgrade older schemas; never downgrade future SchemaVersion
        if (config.SchemaVersion < AppConfig.CurrentSchemaVersion)
            config.SchemaVersion = AppConfig.CurrentSchemaVersion;
        return config;
    }

    public static bool Save(AppConfig config) => Save(config, DefaultConfigPath);

    public static bool Save(AppConfig config, string configPath)
    {
        lock (Sync)
        {
            try
            {
                if (config.SchemaVersion > AppConfig.CurrentSchemaVersion)
                {
                    CrashLogger.Log("Storage.Save", new InvalidOperationException($"Refusing to overwrite newer SchemaVersion {config.SchemaVersion}"));
                    return false;
                }

                if (File.Exists(configPath) && TryReadConfig(configPath, out var existing))
                {
                    if (existing.SchemaVersion > AppConfig.CurrentSchemaVersion)
                    {
                        CrashLogger.Log("Storage.Save", new InvalidOperationException($"Refusing to overwrite newer on-disk SchemaVersion {existing.SchemaVersion}"));
                        return false;
                    }

                    try { File.Copy(configPath, configPath + ".bak", overwrite: true); }
                    catch { /* non-fatal */ }
                }

                var dir = Path.GetDirectoryName(configPath);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);

                config.SchemaVersion = AppConfig.CurrentSchemaVersion;

                var tmp = configPath + ".tmp";
                var json = JsonSerializer.Serialize(config, JsonOpts);
                File.WriteAllText(tmp, json, Encoding.UTF8);
                File.Move(tmp, configPath, overwrite: true);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                CrashLogger.Log("Storage.Save", ex);
                return false;
            }
        }
    }

    private static void TryBackupCorrupted(string configPath)
    {
        try
        {
            if (!File.Exists(configPath)) return;
            File.Copy(configPath, configPath + ".corrupted.bak", overwrite: true);
        }
        catch { /* ignore backup error */ }
    }

    public static string ProtectToken(string token)
    {
        if (string.IsNullOrEmpty(token))
            return string.Empty;

        var bytes = Encoding.UTF8.GetBytes(token);
        var protectedBytes = ProtectedData.Protect(bytes, Entropy, DataProtectionScope.CurrentUser);
        return Convert.ToBase64String(protectedBytes);
    }

    public static string? UnprotectToken(string encryptedBase64)
    {
        if (string.IsNullOrEmpty(encryptedBase64))
            return null;

        try
        {
            var protectedBytes = Convert.FromBase64String(encryptedBase64);
            try
            {
                var bytes = ProtectedData.Unprotect(protectedBytes, Entropy, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(bytes);
            }
            catch (CryptographicException)
            {
                try
                {
                    var legacyBytes = ProtectedData.Unprotect(protectedBytes, LegacyEntropy, DataProtectionScope.CurrentUser);
                    return Encoding.UTF8.GetString(legacyBytes);
                }
                catch (CryptographicException)
                {
                    var unentropiedBytes = ProtectedData.Unprotect(protectedBytes, null, DataProtectionScope.CurrentUser);
                    return Encoding.UTF8.GetString(unentropiedBytes);
                }
            }
        }
        catch (CryptographicException)
        {
            return null;
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
