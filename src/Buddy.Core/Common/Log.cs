using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Buddy.Core.Common;

/// <summary>
/// Tiny size-capped file logger. Every line passes through <see cref="Sanitizer"/> so API keys never reach disk.
/// Raw microphone audio and transcripts are never logged by the app.
/// </summary>
public static class Log
{
    private const long MaxBytes = 1_000_000;
    private static readonly object Gate = new();
    private static string? _path;

    public static void Init(string logDirectory)
    {
        Directory.CreateDirectory(logDirectory);
        _path = Path.Combine(logDirectory, "buddy.log");
    }

    public static void Info(string message) => Write("INF", message);
    public static void Warn(string message) => Write("WRN", message);

    public static void Error(string message, Exception? ex = null) =>
        Write("ERR", ex is null ? message : $"{message}: {ex.GetType().Name}: {ex.Message}");

    private static void Write(string level, string message)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {level} {Sanitizer.Clean(message)}";
        Debug.WriteLine(line);
        var path = _path;
        if (path is null) return;
        lock (Gate)
        {
            try
            {
                var info = new FileInfo(path);
                if (info.Exists && info.Length > MaxBytes) File.Move(path, path + ".1", overwrite: true);
                File.AppendAllText(path, line + Environment.NewLine);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}

public static partial class Sanitizer
{
    [GeneratedRegex(@"([?&](?:key|access_token)=)[^&\s""']+", RegexOptions.IgnoreCase)]
    private static partial Regex KeyParameter();

    [GeneratedRegex(@"AIza[0-9A-Za-z_\-]{20,}")]
    private static partial Regex GoogleApiKey();

    public static string Clean(string text) =>
        GoogleApiKey().Replace(KeyParameter().Replace(text, "$1***"), "AIza***");
}
