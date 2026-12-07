namespace AudioConverter.Core.Infrastructure;

/// <summary>Per-user data locations, outside the installed program folder.</summary>
public sealed class AppPaths
{
    public const string AppFolderName = "Audio Converter";

    public AppPaths(string dataDirectory)
    {
        DataDirectory = dataDirectory;
    }

    /// <summary>%LOCALAPPDATA%\Audio Converter</summary>
    public static AppPaths ForCurrentUser() =>
        new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppFolderName));

    public string DataDirectory { get; }

    public string SettingsFile => Path.Combine(DataDirectory, "settings.json");

    public string LogDirectory => Path.Combine(DataDirectory, "Logs");

    public string LogFile => Path.Combine(LogDirectory, "audio-converter.log");
}
