namespace Meridian.Shell;

internal static class Diagnostics
{
    private static readonly object Gate = new();
    private static readonly string LogDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Meridian", "logs");

    public static string LogFilePath => Path.Combine(LogDir, $"shell-{DateTime.UtcNow:yyyyMMdd}.log");

    public static void Log(string category, string message)
    {
        try
        {
            Directory.CreateDirectory(LogDir);
            var line = $"{DateTime.UtcNow:O} [{category}] {message}{Environment.NewLine}";
            lock (Gate)
            {
                File.AppendAllText(LogFilePath, line);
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
        Log("CRASH", $"{source}: {ex}");
    }
}
