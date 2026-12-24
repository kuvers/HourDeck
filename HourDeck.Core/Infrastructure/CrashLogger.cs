using System.IO;
using System.Text.RegularExpressions;

namespace HourDeck;

public static partial class CrashLogger
{
    private const long MaxLogBytes = 1 * 1024 * 1024; // 1 MB rotation limit
    private static readonly object Sync = new();

    public static string DefaultLogPath => Path.Combine(Storage.DefaultConfigDir, "error.log");

    public static string Sanitize(string input)
    {
        if (string.IsNullOrEmpty(input))
            return string.Empty;

        // Redact JWT-like Steam refresh tokens (eyJ...) if any ever appear in exception messages
        return JwtRegex().Replace(input, "[REDACTED_TOKEN]");
    }

    public static void Log(string source, Exception? ex, string? logPath = null)
    {
        if (ex is null) return;
        try
        {
            var path = logPath ?? DefaultLogPath;
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{source}] {Sanitize(ex.ToString())}\n\n";
            lock (Sync)
            {
                if (File.Exists(path))
                {
                    var info = new FileInfo(path);
                    if (info.Length >= MaxLogBytes)
                    {
                        var oldPath = path + ".old";
                        File.Move(path, oldPath, overwrite: true);
                    }
                }
                File.AppendAllText(path, line);
            }
        }
        catch { /* ignore logging failure */ }
    }

    [GeneratedRegex(@"eyJ[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}")]
    private static partial Regex JwtRegex();
}
