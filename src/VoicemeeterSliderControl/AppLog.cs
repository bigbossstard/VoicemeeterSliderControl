using System;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace VoicemeeterSliderControl;

internal static class AppLog
{
    private const long MaximumLogSize = 1_000_000;
    private const int RetainedArchives = 3;

    private static readonly object Sync = new();

    private static readonly string LogDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "VoicemeeterSliderControl",
        "Logs");

    public static string LogFilePath =>
        Path.Combine(LogDirectory, "application.log");

    public static void Info(string message) =>
        Write("INFO", message, null);

    public static void Warning(string message) =>
        Write("WARN", message, null);

    public static void Error(string message, Exception exception) =>
        Write("ERROR", message, exception);

    private static void Write(
        string level,
        string message,
        Exception exception)
    {
        string entry =
            $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff zzz} [{level}] {message}" +
            (exception == null
                ? string.Empty
                : $"{Environment.NewLine}{exception}") +
            Environment.NewLine;

        lock (Sync)
        {
            try
            {
                Directory.CreateDirectory(LogDirectory);
                RotateIfNeeded();
                File.AppendAllText(
                    LogFilePath,
                    entry,
                    new UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Unable to write application log: {ex}");
                Debug.WriteLine(entry);
            }
        }
    }

    private static void RotateIfNeeded()
    {
        var file = new FileInfo(LogFilePath);

        if (!file.Exists || file.Length < MaximumLogSize)
            return;

        for (int index = RetainedArchives; index >= 1; index--)
        {
            string source = index == 1
                ? LogFilePath
                : $"{LogFilePath}.{index - 1}";

            string destination = $"{LogFilePath}.{index}";

            if (!File.Exists(source))
                continue;

            if (File.Exists(destination))
                File.Delete(destination);

            File.Move(source, destination);
        }
    }
}
