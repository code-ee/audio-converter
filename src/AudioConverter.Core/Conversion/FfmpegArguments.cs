using System.Globalization;
using AudioConverter.Core.Media;

namespace AudioConverter.Core.Conversion;

/// <summary>
/// Builds FFmpeg argument lists. Each element is passed as one argument through ProcessStartInfo.ArgumentList, so
/// filenames never pass through a shell and need no quoting.
/// </summary>
public static class FfmpegArguments
{
    /// <summary>
    /// Prefixes a path with FFmpeg's "file:" protocol so names containing ':' or starting with a protocol-like word
    /// are always treated as local files.
    /// </summary>
    public static string ToFileUrl(string fullPath) => "file:" + fullPath;

    public static IReadOnlyList<string> BuildConversion(MediaInfo source, ConversionPlan plan, string inputPath, string outputPath)
    {
        var stream = plan.Stream;
        var args = new List<string>
        {
            "-hide_banner", "-nostdin",
            "-loglevel", "warning",
            "-nostats", "-progress", "pipe:1", "-stats_period", "0.5",
            "-y", // Only ever targets the unique temporary file this operation created.
            "-i", ToFileUrl(inputPath),
            "-map", "0:" + stream.StreamIndex.ToString(CultureInfo.InvariantCulture),
        };

        // Metadata: container tags by default; if the container has none (e.g. Ogg, where tags live on the stream),
        // use the selected stream's tags as the file's tags.
        if (source.FormatTags.Count == 0 && stream.Tags.Count > 0)
        {
            args.AddRange(["-map_metadata", "0:s:" + stream.StreamIndex.ToString(CultureInfo.InvariantCulture)]);
        }

        // Audio only: no chapters (MP4 would add a text track), video, subtitles or data.
        args.AddRange(["-map_chapters", "-1", "-vn", "-sn", "-dn"]);

        args.AddRange(["-c:a", plan.Encoder]);
        args.AddRange(plan.EncoderArguments);
        if (plan.ResampleTo is { } rate)
        {
            args.AddRange(["-ar", rate.ToString(CultureInfo.InvariantCulture)]);
        }

        if (plan.ChannelLayoutArgument is { } layout)
        {
            args.AddRange(["-ch_layout", layout]);
        }

        args.AddRange(["-f", plan.Format.Muxer]);
        args.AddRange(plan.MuxerArguments);
        args.Add(ToFileUrl(outputPath));
        return args;
    }
}

public enum ConversionPhase
{
    Encoding,
    Finalizing,
}

public sealed record ConversionProgress(ConversionPhase Phase, TimeSpan Processed, double? Fraction, double? Speed);

/// <summary>Parses FFmpeg's machine-readable <c>-progress</c> key=value output.</summary>
public sealed class ProgressParser(TimeSpan? totalDuration, Action<ConversionProgress> onProgress)
{
    private TimeSpan _processed;
    private double? _speed;

    public bool Ended { get; private set; }

    public void Feed(string line)
    {
        var eq = line.IndexOf('=');
        if (eq <= 0)
        {
            return;
        }

        var key = line[..eq].Trim();
        var value = line[(eq + 1)..].Trim();
        switch (key)
        {
            case "out_time_us":
            case "out_time_ms": // Despite its name this is also microseconds.
                if (long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var us) && us >= 0)
                {
                    _processed = TimeSpan.FromMicroseconds(us);
                }

                break;
            case "speed":
                _speed = double.TryParse(value.TrimEnd('x'), NumberStyles.Float, CultureInfo.InvariantCulture, out var s) ? s : null;
                break;
            case "progress":
                Ended = value == "end";
                onProgress(new ConversionProgress(ConversionPhase.Encoding, _processed, Fraction(), _speed));
                break;
        }
    }

    private double? Fraction()
    {
        if (totalDuration is not { TotalSeconds: > 0 } total)
        {
            return null;
        }

        return Ended ? 1.0 : Math.Clamp(_processed.TotalSeconds / total.TotalSeconds, 0, 1);
    }
}
