using System.IO;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace HourDeck.Tests;

public sealed class StorageTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "HourDeckTests_" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Fact]
    public void Load_MissingFile_ReturnsEmptyConfig()
    {
        var path = Path.Combine(_tempDir, "missing.json");
        var cfg = Storage.Load(path);

        Assert.NotNull(cfg);
        Assert.Empty(cfg.Accounts);
        Assert.Empty(cfg.LocalGames);
    }

    [Fact]
    public void SaveAndLoad_RoundTrip_PreservesDataWithoutPlaintextPasswords()
    {
        var path = Path.Combine(_tempDir, "config.json");
        var cfg = new AppConfig
        {
            Language = "ru",
            AutoResumeIdling = true,
            LocalWasRunning = true,
            LocalAutoStopMinutes = 120,
            Accounts =
            [
                new AccountConfig
                {
                    Username = "test_user",
                    EncryptedRefreshToken = Storage.ProtectToken("dummy_refresh_token_value"),
                    CustomGameTitle = "HourDeck Test",
                    WasRunning = true,
                    AutoStopMinutes = 360,
                    Games = [new GameEntry { AppId = 730, Name = "Counter-Strike 2" }]
                }
            ]
        };

        Assert.True(Storage.Save(cfg, path));
        Assert.False(File.Exists(path + ".tmp"));

        var rawJson = File.ReadAllText(path);
        Assert.DoesNotContain("dummy_refresh_token_value", rawJson);
        Assert.DoesNotContain("Password", rawJson, StringComparison.OrdinalIgnoreCase);

        var loaded = Storage.Load(path);
        Assert.Equal("ru", loaded.Language);
        Assert.True(loaded.AutoResumeIdling);
        Assert.True(loaded.LocalWasRunning);
        Assert.Equal(120, loaded.LocalAutoStopMinutes);
        Assert.True(loaded.Accounts[0].WasRunning);
        Assert.Equal(360, loaded.Accounts[0].AutoStopMinutes);
        Assert.Single(loaded.Accounts);
        Assert.Equal("test_user", loaded.Accounts[0].Username);
        Assert.Equal("dummy_refresh_token_value", Storage.UnprotectToken(loaded.Accounts[0].EncryptedRefreshToken));
    }

    [Fact]
    public void Load_CorruptedJson_CreatesBackupAndReturnsEmptyConfig()
    {
        Directory.CreateDirectory(_tempDir);
        var path = Path.Combine(_tempDir, "config.json");
        File.WriteAllText(path, "{ broken json !!!");

        var loaded = Storage.Load(path);

        Assert.NotNull(loaded);
        Assert.Empty(loaded.Accounts);
        Assert.True(File.Exists(path + ".corrupted.bak"));
    }


    [Fact]
    public void Load_CorruptedConfigWithValidBackup_RecoversFromBak()
    {
        Directory.CreateDirectory(_tempDir);
        var path = Path.Combine(_tempDir, "config.json");
        var original = new AppConfig
        {
            Language = "en",
            Accounts = [new AccountConfig { Username = "recovered_user" }]
        };

        Assert.True(Storage.Save(original, path));
        // Second save creates .bak from the first valid config.json
        original.Language = "de";
        Assert.True(Storage.Save(original, path));
        Assert.True(File.Exists(path + ".bak"));

        // Corrupt primary config.json
        File.WriteAllText(path, "{ corrupted !!!");

        var loaded = Storage.Load(path);
        Assert.True(File.Exists(path + ".corrupted.bak"));
        Assert.Single(loaded.Accounts);
        Assert.Equal("recovered_user", loaded.Accounts[0].Username);
    }

    [Fact]
    public void Load_LegacyConfigWithoutSchemaVersion_MigratesCleanly()
    {
        Directory.CreateDirectory(_tempDir);
        var path = Path.Combine(_tempDir, "config.json");
        File.WriteAllText(path, """{"language":"ru","accounts":[{"username":"legacy_acc"}]}""");

        var loaded = Storage.Load(path);
        Assert.Equal(AppConfig.CurrentSchemaVersion, loaded.SchemaVersion);
        Assert.Equal("ru", loaded.Language);
        Assert.Single(loaded.Accounts);
        Assert.Equal("legacy_acc", loaded.Accounts[0].Username);
    }


    [Fact]
    public void Load_BothPrimaryAndBackupCorrupted_ReturnsEmptyConfigAndPreservesCorruptedCopy()
    {
        Directory.CreateDirectory(_tempDir);
        var path = Path.Combine(_tempDir, "config.json");
        File.WriteAllText(path, "{ broken primary");
        File.WriteAllText(path + ".bak", "{ broken backup");

        var loaded = Storage.Load(path);

        Assert.NotNull(loaded);
        Assert.Empty(loaded.Accounts);
        Assert.True(File.Exists(path + ".corrupted.bak"));
    }

    [Fact]
    public async Task Save_ConcurrentCalls_RemainThreadSafeWithoutCorruption()
    {
        var path = Path.Combine(_tempDir, "config.json");
        var tasks = Enumerable.Range(0, 10).Select(i => Task.Run(() =>
        {
            var cfg = new AppConfig
            {
                Language = "en",
                Accounts = [new AccountConfig { Username = $"user_{i}" }]
            };
            Assert.True(Storage.Save(cfg, path));
        }));

        await Task.WhenAll(tasks);

        var loaded = Storage.Load(path);
        Assert.Single(loaded.Accounts);
        Assert.False(File.Exists(path + ".tmp"));
    }


    [Fact]
    public void Save_FutureSchemaVersionOnDiskOrConfig_DoesNotOverwriteOrDowngrade()
    {
        Directory.CreateDirectory(_tempDir);
        var path = Path.Combine(_tempDir, "config.json");
        var futureJson = "{\"SchemaVersion\":999,\"Language\":\"fr\",\"Accounts\":[{\"Username\":\"future_user\"}]}";
        File.WriteAllText(path, futureJson);

        var loaded = Storage.Load(path);
        Assert.Equal(999, loaded.SchemaVersion);

        // Attempting to save must refuse and preserve the future config intact
        Assert.False(Storage.Save(loaded, path));
        Assert.Equal(futureJson, File.ReadAllText(path));
    }

    [Fact]
    public void UnprotectToken_InvalidOrTamperedInput_ReturnsNull()
    {
        Assert.Null(Storage.UnprotectToken(""));
        Assert.Null(Storage.UnprotectToken("not_valid_base64!!!"));

        var protectedToken = Storage.ProtectToken("secret_token");
        var bytes = Convert.FromBase64String(protectedToken);
        bytes[^1] ^= 0xFF;
        var tampered = Convert.ToBase64String(bytes);

        Assert.Null(Storage.UnprotectToken(tampered));
    }

    [Fact]
    public void UnprotectToken_LegacyWithoutEntropy_RemainsReadable()
    {
        var raw = Encoding.UTF8.GetBytes("legacy_token_123");
        var legacyBytes = ProtectedData.Protect(raw, null, DataProtectionScope.CurrentUser);
        var legacyBase64 = Convert.ToBase64String(legacyBytes);

        Assert.Equal("legacy_token_123", Storage.UnprotectToken(legacyBase64));
    }
}
