using System.Globalization;
using System.Text.RegularExpressions;
using AudioConverter.Core.Conversion;
using AudioConverter.Core.Infrastructure;
using AudioConverter.Core.Media;
using AudioConverter.Core.Processes;

namespace AudioConverter.Tests.Support;

/// <summary>Helpers that drive the real bundled FFmpeg/ffprobe from the test output folder.</summary>
public static partial class TestTools
{
    public static FfmpegTools Tools { get; } = FfmpegTools.FromApplicationDirectory(AppContext.BaseDirectory);

    public static ProcessRunner Runner { get; } = new();

    public static MediaInspector NewInspector() => new(Tools, Runner, NullLog.Instance);

    public static ConversionEngine NewEngine() => new(Tools, Runner, NullLog.Instance);

    public static FfmpegCapabilityProvider NewCapabilities() => new(Tools, Runner, NullLog.Instance);

    /// <summary>Runs ffmpeg with the given arguments and fails the test if it doesn't succeed.</summary>
    public static async Task<ProcessResult> FfmpegAsync(params string[] args)
    {
        var all = new List<string> { "-hide_banner", "-nostdin", "-y" };
        all.AddRange(args);
        var result = await Runner.RunAsync(new ProcessRequest(Tools.FfmpegPath, all) { Timeout = TimeSpan.FromMinutes(5) }, CancellationToken.None);
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException($"ffmpeg {string.Join(' ', all)} failed:\n{result.StandardError}");
        }

        return result;
    }

    public static async Task<ProbedFile> ProbeAsync(string path)
    {
        var result = await Runner.RunAsync(
            new ProcessRequest(Tools.FfprobePath,
            [
                "-v", "error", "-print_format", "json", "-show_format", "-show_streams",
                "-count_frames", "-read_intervals", "%+5", "-i", "file:" + path,
            ]) { Timeout = TimeSpan.FromMinutes(2) },
            CancellationToken.None);
        Assert.True(result.ExitCode == 0, $"ffprobe failed for {path}: {result.StandardError}");
        return ProbeParser.Parse(result.StandardOutput);
    }

    /// <summary>Exact duration measured by decoding the whole file.</summary>
    public static async Task<double> DecodedDurationSecondsAsync(string path)
    {
        var result = await FfmpegAsync("-v", "info", "-stats", "-i", "file:" + path, "-map", "0:a:0", "-f", "null", "-");
        var matches = TimeRegex().Matches(result.StandardError);
        Assert.NotEmpty(matches);
        var last = matches[^1];
        return TimeSpan.Parse(last.Groups[1].Value, CultureInfo.InvariantCulture).TotalSeconds;
    }

    /// <summary>MD5 of the decoded audio samples, converted to the given PCM codec.</summary>
    public static async Task<string> PcmHashAsync(string path, string pcmCodec)
    {
        var result = await FfmpegAsync("-v", "error", "-i", "file:" + path, "-map", "0:a:0", "-c:a", pcmCodec, "-f", "md5", "-");
        return result.StandardOutput.Trim();
    }

    /// <summary>Mean volume in dBFS (volumedetect), to prove a file contains real, audible audio.</summary>
    public static async Task<double> MeanVolumeAsync(string path)
    {
        var result = await FfmpegAsync("-v", "info", "-nostats", "-i", "file:" + path, "-map", "0:a:0", "-af", "volumedetect", "-f", "null", "-");
        var m = MeanVolumeRegex().Match(result.StandardError);
        Assert.True(m.Success, "volumedetect output missing:\n" + result.StandardError);
        return double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
    }

    public static string NewTempDirectory()
    {
        var dir = Path.Combine(Path.GetTempPath(), "AudioConverterTests", Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static void DeleteDirectory(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    public static string Sha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream));
    }

    [GeneratedRegex(@"time=(\d+:\d+:\d+\.\d+)")]
    private static partial Regex TimeRegex();

    [GeneratedRegex(@"mean_volume:\s*(-?[\d.]+) dB")]
    private static partial Regex MeanVolumeRegex();
}
