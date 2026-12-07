using System.Globalization;
using System.Text;

namespace AudioConverter.Core.Infrastructure;

public interface IAppLog
{
    void Info(string message);

    void Warn(string message);

    void Error(string message, Exception? exception = null);

    string? LogFilePath { get; }
}

public sealed class NullLog : IAppLog
{
    public static NullLog Instance { get; } = new();

    public string? LogFilePath => null;

    public void Info(string message) { }

    public void Warn(string message) { }

    public void Error(string message, Exception? exception = null) { }
}

/// <summary>
/// Local diagnostic log. Bounded: when the file exceeds <see cref="MaxBytes"/> it is rotated to a single ".1" backup.
/// Never throws to callers.
/// </summary>
public sealed class FileLog : IAppLog
{
    public const long MaxBytes = 1024 * 1024;
    private const int MaxEntryChars = 32 * 1024;
    private readonly object _gate = new();

    public FileLog(string logFilePath)
    {
        LogFilePath = logFilePath;
    }

    public string? LogFilePath { get; }

    public void Info(string message) => Write("INFO", message);

    public void Warn(string message) => Write("WARN", message);

    public void Error(string message, Exception? exception = null) =>
        Write("ERROR", exception is null ? message : $"{message}\n{exception}");

    private void Write(string level, string message)
    {
        if (LogFilePath is null)
        {
            return;
        }

        if (message.Length > MaxEntryChars)
        {
            message = message[..MaxEntryChars] + " …[truncated]";
        }

        var line = $"{DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)} [{level}] {message}{Environment.NewLine}";
        lock (_gate)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LogFilePath)!);
                var info = new FileInfo(LogFilePath);
                if (info.Exists && info.Length > MaxBytes)
                {
                    File.Move(LogFilePath, LogFilePath + ".1", overwrite: true);
                }

                File.AppendAllText(LogFilePath, line, Encoding.UTF8);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Logging must never break the app.
            }
        }
    }
}
