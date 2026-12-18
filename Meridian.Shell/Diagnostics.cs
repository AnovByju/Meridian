namespace Meridian.Shell;

internal static class Diagnostics
{
    private static readonly object Gate = new();
    private static DateOnly? _lastPrune;
    private static readonly string LogDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Meridian", "logs");

    public static string LogFilePath => Path.Combine(LogDir, $"shell-{DateTime.UtcNow:yyyyMMdd}.log");

    public static void Log(string category, string message)
    {
        try
        {
            Directory.CreateDirectory(LogDir);
            if (message.Length > 400) message = message[..400];
            message = string.Concat(message.Select(c => char.IsControl(c) ? ' ' : c));
            var line = $"{DateTime.UtcNow:O} [{category}] {message}{Environment.NewLine}";
            lock (Gate)
            {
                if ((File.GetAttributes(LogDir) & FileAttributes.ReparsePoint) != 0) return;
                var day = DateOnly.FromDateTime(DateTime.UtcNow);
                if (_lastPrune != day)
                {
                    _lastPrune = day;
                    foreach (var file in new DirectoryInfo(LogDir).EnumerateFiles("shell-????????.log"))
                    {
                        if ((file.Attributes & FileAttributes.ReparsePoint) == 0 && file.Name.Length == 18 &&
                            DateOnly.TryParseExact(file.Name.AsSpan(6, 8), "yyyyMMdd",
                                System.Globalization.CultureInfo.InvariantCulture,
                                System.Globalization.DateTimeStyles.None, out var logged) &&
                            logged < day.AddDays(-7))
                        {
                            try { file.Delete(); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                        }
                    }
                }
                var current = new FileInfo(LogFilePath);
                if (current.Exists && (current.Length >= 256 * 1024 ||
                    (current.Attributes & FileAttributes.ReparsePoint) != 0)) return;
                File.AppendAllText(current.FullName, line);
            }
        }
        catch
        {
            // Never throw from diagnostics
        }
    }

    public static void LogException(string source, Exception? ex)
    {
        if (ex is null) return;
        Log("CRASH", $"{source}: {ex.GetType().Name} (0x{ex.HResult:X8})");
    }
}
