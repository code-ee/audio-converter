using System.Globalization;

namespace AudioConverter.Core.Media;

/// <summary>Human-readable formatting for durations, rates, sizes and channel counts.</summary>
public static class Display
{
    private static readonly CultureInfo Culture = CultureInfo.CurrentCulture;

    public static string Duration(TimeSpan? duration)
    {
        if (duration is not { } d)
        {
            return "Unknown length";
        }

        return d.TotalHours >= 1
            ? $"{(int)d.TotalHours}:{d.Minutes:00}:{d.Seconds:00}"
            : $"{d.Minutes}:{d.Seconds:00}";
    }

    public static string SampleRate(int hz) =>
        (hz / 1000.0).ToString(hz % 1000 == 0 ? "0" : "0.0##", Culture) + " kHz";

    public static string Channels(int channels, string? layout) => channels switch
    {
        1 => "Mono",
        2 => "Stereo",
        _ when !string.IsNullOrEmpty(layout) && !layout.Contains("channels", StringComparison.Ordinal) => $"{layout} ({channels} channels)",
        _ => $"{channels} channels",
    };

    public static string Bitrate(long bitsPerSecond) => $"{Math.Round(bitsPerSecond / 1000.0).ToString("0", Culture)} kbps";

    public static string FileSize(long bytes)
    {
        string[] units = ["bytes", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0 ? $"{bytes} bytes" : $"{value.ToString(value < 10 ? "0.0" : "0", Culture)} {units[unit]}";
    }
}
