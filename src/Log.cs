namespace Moonlight;

/// <summary>The mod's log: My Games/Kitten Space Agency/logs/Moonlight.log, one line per event.</summary>
internal static class Log
{
    private static readonly object Gate = new();
    public static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "My Games", "Kitten Space Agency", "logs", "Moonlight.log");
    private static bool _started;

    public static void Info(string m) => Write("INFO", m);
    public static void Warn(string m) => Write("WARN", m);
    public static void Error(string m) => Write("ERROR", m);

    private static void Write(string level, string m)
    {
        try
        {
            lock (Gate)
            {
                if (!_started)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                    File.WriteAllText(FilePath, "");
                    _started = true;
                }
                File.AppendAllText(FilePath, $"{DateTime.Now:HH:mm:ss.fff} [{level}] {m}\n");
            }
        }
        catch
        {
            // A log that cannot be written must never take the game down with it.
        }
    }
}
