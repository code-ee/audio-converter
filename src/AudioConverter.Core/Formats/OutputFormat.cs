namespace AudioConverter.Core.Formats;

public enum OutputFormatId
{
    Mp3,
    Wav,
    Flac,
    M4a,
    Aac,
    Ogg,
    Opus,
    Aiff,
    Wma,
}

public enum EncodingFamily
{
    /// <summary>Lossy perceptual codec (MP3, AAC, Vorbis, Opus, WMA).</summary>
    Lossy,

    /// <summary>Lossless compression (FLAC).</summary>
    Lossless,

    /// <summary>Uncompressed PCM (WAV, AIFF).</summary>
    Pcm,
}

/// <summary>
/// One entry of the "Output format" dropdown: the container/extension, the FFmpeg muxer, and the encoder.
/// </summary>
public sealed class OutputFormat
{
    internal OutputFormat(
        OutputFormatId id,
        string label,
        string token,
        string muxer,
        string? encoder,
        string description,
        EncodingFamily family,
        string probeFormatName)
    {
        Id = id;
        Label = label;
        Token = token;
        Muxer = muxer;
        Encoder = encoder;
        Description = description;
        Family = family;
        ProbeFormatName = probeFormatName;
    }

    public OutputFormatId Id { get; }

    /// <summary>Text shown in the dropdown, e.g. "M4A (AAC)".</summary>
    public string Label { get; }

    /// <summary>Lowercase token used in the output filename and as the extension (without a dot).</summary>
    public string Token { get; }

    /// <summary>File extension including the leading dot.</summary>
    public string Extension => "." + Token;

    /// <summary>FFmpeg muxer passed explicitly with -f.</summary>
    public string Muxer { get; }

    /// <summary>FFmpeg encoder, or null for PCM formats whose encoder depends on the source precision.</summary>
    public string? Encoder { get; }

    /// <summary>Encoder used to check that the bundled FFmpeg can produce this format.</summary>
    public string CapabilityEncoder => Encoder ?? (Id == OutputFormatId.Aiff ? "pcm_s16be" : "pcm_s16le");

    public string Description { get; }

    public EncodingFamily Family { get; }

    public bool IsLossless => Family != EncodingFamily.Lossy;

    /// <summary>Name that must appear in ffprobe's comma-separated format_name for a produced file.</summary>
    public string ProbeFormatName { get; }

    public override string ToString() => Label;
}
