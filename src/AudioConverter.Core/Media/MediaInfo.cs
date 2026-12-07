using System.Text.RegularExpressions;

namespace AudioConverter.Core.Media;

public enum SampleKind
{
    /// <summary>No defined PCM precision (lossy codecs).</summary>
    Unknown,
    Integer,
    Float,
}

public readonly record struct SamplePrecision(SampleKind Kind, int Bits)
{
    public static SamplePrecision Unknown { get; } = new(SampleKind.Unknown, 0);

    public static SamplePrecision Int(int bits) => new(SampleKind.Integer, bits);

    public static SamplePrecision Float(int bits) => new(SampleKind.Float, bits);

    public bool IsKnown => Kind != SampleKind.Unknown && Bits > 0;

    public override string ToString() => Kind switch
    {
        SampleKind.Integer => $"{Bits}-bit",
        SampleKind.Float => $"{Bits}-bit float",
        _ => "unknown",
    };
}

public sealed record AudioStreamInfo
{
    /// <summary>Absolute stream index in the container (used with -map 0:N).</summary>
    public required int StreamIndex { get; init; }

    /// <summary>Zero-based position among the file's audio streams.</summary>
    public required int AudioOrdinal { get; init; }

    public required string CodecName { get; init; }

    public string? CodecLongName { get; init; }

    public string? CodecTag { get; init; }

    public required int SampleRate { get; init; }

    public required int Channels { get; init; }

    /// <summary>FFmpeg channel layout name (e.g. "stereo", "5.1(side)"), or null if unknown.</summary>
    public string? ChannelLayout { get; init; }

    public string? SampleFormat { get; init; }

    public int BitsPerRawSample { get; init; }

    public int BitsPerSample { get; init; }

    public long? BitRate { get; init; }

    public TimeSpan? Duration { get; init; }

    public string? Language { get; init; }

    public string? Title { get; init; }

    public bool IsDefault { get; init; }

    public IReadOnlyDictionary<string, string> Tags { get; init; } = new Dictionary<string, string>();

    public SamplePrecision Precision => CodecClassifier.GetPrecision(CodecName, SampleFormat, BitsPerRawSample, BitsPerSample);

    /// <summary>True for PCM and lossless codecs; false for lossy codecs.</summary>
    public bool IsLosslessSource => CodecClassifier.IsLossless(CodecName);
}

public sealed record MediaInfo
{
    public required string Path { get; init; }

    public required long FileSize { get; init; }

    public required DateTime LastWriteTimeUtc { get; init; }

    public required string FormatName { get; init; }

    public string? FormatLongName { get; init; }

    public TimeSpan? Duration { get; init; }

    public long? BitRate { get; init; }

    public required IReadOnlyList<AudioStreamInfo> AudioStreams { get; init; }

    public bool HasCoverArt { get; init; }

    public IReadOnlyDictionary<string, string> FormatTags { get; init; } = new Dictionary<string, string>();

    /// <summary>Duration used for progress: the selected stream's own duration, else the container's.</summary>
    public TimeSpan? DurationFor(AudioStreamInfo stream) =>
        stream.Duration is { TotalSeconds: > 0 } d ? d : Duration is { TotalSeconds: > 0 } f ? f : null;
}

public static partial class CodecClassifier
{
    private static readonly HashSet<string> LosslessCodecs = new(StringComparer.OrdinalIgnoreCase)
    {
        "flac", "alac", "wavpack", "ape", "tta", "mlp", "truehd", "shorten", "tak", "wmalossless", "s302m",
    };

    public static bool IsLossless(string codecName) =>
        codecName.StartsWith("pcm_", StringComparison.OrdinalIgnoreCase) || LosslessCodecs.Contains(codecName);

    public static SamplePrecision GetPrecision(string codecName, string? sampleFormat, int bitsPerRawSample, int bitsPerSample)
    {
        if (codecName is "pcm_alaw" or "pcm_mulaw" or "pcm_vidc")
        {
            return SamplePrecision.Int(16); // Companded 8-bit codes decode to 16-bit linear PCM.
        }

        if (PcmCodecRegex().Match(codecName) is { Success: true } m)
        {
            var bits = int.Parse(m.Groups["bits"].Value, System.Globalization.CultureInfo.InvariantCulture);
            return m.Groups["kind"].Value == "f" ? SamplePrecision.Float(bits) : SamplePrecision.Int(bits);
        }

        if (!IsLossless(codecName))
        {
            return SamplePrecision.Unknown;
        }

        var fmt = (sampleFormat ?? string.Empty).TrimEnd('p');
        if (fmt is "flt")
        {
            return SamplePrecision.Float(32);
        }

        if (fmt is "dbl")
        {
            return SamplePrecision.Float(64);
        }

        if (bitsPerRawSample > 0)
        {
            return SamplePrecision.Int(bitsPerRawSample);
        }

        return fmt switch
        {
            "u8" => SamplePrecision.Int(8),
            "s16" => SamplePrecision.Int(16),
            "s32" => SamplePrecision.Int(bitsPerSample is > 0 and <= 32 ? bitsPerSample : 32),
            "s64" => SamplePrecision.Int(64),
            _ => SamplePrecision.Unknown,
        };
    }

    public static string FriendlyCodecName(string codecName) => codecName switch
    {
        "mp3" or "mp3float" => "MP3",
        "aac" => "AAC",
        "aac_latm" => "AAC (LATM)",
        "flac" => "FLAC",
        "vorbis" => "Vorbis",
        "opus" => "Opus",
        "wmav1" => "WMA 1",
        "wmav2" => "WMA 2",
        "wmapro" => "WMA Pro",
        "wmalossless" => "WMA Lossless",
        "alac" => "ALAC",
        "ac3" => "AC-3",
        "eac3" => "E-AC-3",
        "dts" => "DTS",
        "pcm_alaw" => "A-law PCM",
        "pcm_mulaw" => "µ-law PCM",
        _ when codecName.StartsWith("pcm_", StringComparison.Ordinal) => "PCM",
        _ => codecName.ToUpperInvariant(),
    };

    [GeneratedRegex("^pcm_(?<kind>[suf])(?<bits>\\d+)")]
    private static partial Regex PcmCodecRegex();
}
