using System.Globalization;
using System.Text.Json;

namespace AudioConverter.Core.Media;

public sealed record ProbedStream
{
    public int Index { get; init; }
    public string CodecType { get; init; } = "";
    public string? CodecName { get; init; }
    public string? CodecLongName { get; init; }
    public string? CodecTag { get; init; }
    public int SampleRate { get; init; }
    public int Channels { get; init; }
    public string? ChannelLayout { get; init; }
    public string? SampleFormat { get; init; }
    public int BitsPerRawSample { get; init; }
    public int BitsPerSample { get; init; }
    public long? BitRate { get; init; }
    public TimeSpan? Duration { get; init; }
    public long? FrameCount { get; init; }
    public long? ReadFrames { get; init; }
    public bool AttachedPicture { get; init; }
    public bool IsDefault { get; init; }
    public IReadOnlyDictionary<string, string> Tags { get; init; } = new Dictionary<string, string>();
}

public sealed record ProbedFile
{
    public string FormatName { get; init; } = "";
    public string? FormatLongName { get; init; }
    public TimeSpan? Duration { get; init; }
    public long? BitRate { get; init; }
    public IReadOnlyList<ProbedStream> Streams { get; init; } = [];
    public IReadOnlyDictionary<string, string> Tags { get; init; } = new Dictionary<string, string>();
}

/// <summary>Parses <c>ffprobe -print_format json -show_format -show_streams</c> output.</summary>
public static class ProbeParser
{
    private static readonly HashSet<string> StillImageCodecs = new(StringComparer.OrdinalIgnoreCase)
    {
        "mjpeg", "png", "bmp", "gif", "webp", "tiff", "jpeg2000", "jpegls", "ljpeg",
    };

    public static ProbedFile Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        var streams = new List<ProbedStream>();
        if (root.TryGetProperty("streams", out var streamArray) && streamArray.ValueKind == JsonValueKind.Array)
        {
            foreach (var s in streamArray.EnumerateArray())
            {
                streams.Add(ParseStream(s));
            }
        }

        var file = new ProbedFile { Streams = streams };
        if (root.TryGetProperty("format", out var format) && format.ValueKind == JsonValueKind.Object)
        {
            file = file with
            {
                FormatName = GetString(format, "format_name") ?? "",
                FormatLongName = GetString(format, "format_long_name"),
                Duration = GetSeconds(format, "duration"),
                BitRate = GetLong(format, "bit_rate"),
                Tags = GetTags(format),
            };
        }

        return file;
    }

    /// <summary>
    /// True for a picture embedded as cover art (attached picture, or a single-frame still-image stream).
    /// Such streams must not cause an audio file to be treated as video.
    /// </summary>
    public static bool IsCoverArt(ProbedStream stream) =>
        stream.CodecType == "video"
        && (stream.AttachedPicture
            || (stream.CodecName is not null && StillImageCodecs.Contains(stream.CodecName) && stream.FrameCount is null or <= 1));

    public static bool IsRealVideo(ProbedStream stream) => stream.CodecType == "video" && !IsCoverArt(stream);

    private static ProbedStream ParseStream(JsonElement s)
    {
        var disposition = s.TryGetProperty("disposition", out var d) && d.ValueKind == JsonValueKind.Object ? d : default;
        return new ProbedStream
        {
            Index = (int)(GetLong(s, "index") ?? 0),
            CodecType = GetString(s, "codec_type") ?? "",
            CodecName = GetString(s, "codec_name"),
            CodecLongName = GetString(s, "codec_long_name"),
            CodecTag = GetString(s, "codec_tag_string"),
            SampleRate = (int)(GetLong(s, "sample_rate") ?? 0),
            Channels = (int)(GetLong(s, "channels") ?? 0),
            ChannelLayout = GetString(s, "channel_layout"),
            SampleFormat = GetString(s, "sample_fmt"),
            BitsPerRawSample = (int)(GetLong(s, "bits_per_raw_sample") ?? 0),
            BitsPerSample = (int)(GetLong(s, "bits_per_sample") ?? 0),
            BitRate = GetLong(s, "bit_rate"),
            Duration = GetSeconds(s, "duration"),
            FrameCount = GetLong(s, "nb_frames"),
            ReadFrames = GetLong(s, "nb_read_frames"),
            AttachedPicture = disposition.ValueKind == JsonValueKind.Object && GetLong(disposition, "attached_pic") == 1,
            IsDefault = disposition.ValueKind == JsonValueKind.Object && GetLong(disposition, "default") == 1,
            Tags = GetTags(s),
        };
    }

    private static Dictionary<string, string> GetTags(JsonElement element)
    {
        var tags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (element.TryGetProperty("tags", out var t) && t.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in t.EnumerateObject())
            {
                if (p.Value.ValueKind == JsonValueKind.String)
                {
                    tags[p.Name] = p.Value.GetString() ?? "";
                }
            }
        }

        return tags;
    }

    private static string? GetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static long? GetLong(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var v))
        {
            return null;
        }

        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n))
        {
            return n;
        }

        if (v.ValueKind == JsonValueKind.String && long.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }

        return null;
    }

    private static TimeSpan? GetSeconds(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var v))
        {
            return null;
        }

        double seconds;
        if (v.ValueKind == JsonValueKind.Number)
        {
            seconds = v.GetDouble();
        }
        else if (v.ValueKind != JsonValueKind.String
                 || !double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out seconds))
        {
            return null;
        }

        return double.IsFinite(seconds) && seconds > 0 && seconds < TimeSpan.MaxValue.TotalSeconds
            ? TimeSpan.FromSeconds(seconds)
            : null;
    }
}
