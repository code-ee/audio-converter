namespace AudioConverter.Core.Formats;

public static class FormatCatalog
{
    public static IReadOnlyList<OutputFormat> All { get; } =
    [
        new(OutputFormatId.Mp3, "MP3", "mp3", "mp3", "libmp3lame", "MP3 using LAME", EncodingFamily.Lossy, "mp3"),
        new(OutputFormatId.Wav, "WAV", "wav", "wav", null, "Uncompressed PCM", EncodingFamily.Pcm, "wav"),
        new(OutputFormatId.Flac, "FLAC", "flac", "flac", "flac", "FLAC lossless compression", EncodingFamily.Lossless, "flac"),
        new(OutputFormatId.M4a, "M4A (AAC)", "m4a", "ipod", "aac", "AAC audio in an MPEG-4 audio container", EncodingFamily.Lossy, "m4a"),
        new(OutputFormatId.Aac, "AAC", "aac", "adts", "aac", "AAC audio in an ADTS container", EncodingFamily.Lossy, "aac"),
        new(OutputFormatId.Ogg, "OGG (Vorbis)", "ogg", "ogg", "libvorbis", "Vorbis audio in an Ogg container", EncodingFamily.Lossy, "ogg"),
        new(OutputFormatId.Opus, "Opus", "opus", "opus", "libopus", "Opus audio in an Ogg container", EncodingFamily.Lossy, "ogg"),
        new(OutputFormatId.Aiff, "AIFF", "aiff", "aiff", null, "Uncompressed PCM", EncodingFamily.Pcm, "aiff"),
        new(OutputFormatId.Wma, "WMA", "wma", "asf", "wmav2", "Windows Media Audio 2 in an ASF container", EncodingFamily.Lossy, "asf"),
    ];

    public static OutputFormat Default => Get(OutputFormatId.Mp3);

    public static OutputFormat Get(OutputFormatId id) => All.First(f => f.Id == id);

    public static OutputFormat? TryParse(string? id) =>
        Enum.TryParse<OutputFormatId>(id, ignoreCase: true, out var parsed) ? Get(parsed) : null;

    /// <summary>
    /// Extensions offered by the file picker. Content is always validated with ffprobe; the extension alone never
    /// makes a file acceptable.
    /// </summary>
    public static IReadOnlyList<string> InputExtensions { get; } =
    [
        ".mp3", ".wav", ".wave", ".flac", ".m4a", ".aac", ".ogg", ".oga", ".opus", ".aiff", ".aif", ".aifc", ".wma",
    ];

    /// <summary>Filter string for the Windows open-file dialog.</summary>
    public static string OpenFileDialogFilter
    {
        get
        {
            var patterns = string.Join(";", InputExtensions.Select(e => "*" + e));
            return $"Audio files ({string.Join(", ", InputExtensions.Select(e => e.TrimStart('.')).Distinct())})|{patterns}|All files (*.*)|*.*";
        }
    }

    /// <summary>The codec name ffprobe reports for a stream produced by the given FFmpeg encoder.</summary>
    public static string ProbeCodecForEncoder(string encoder) => encoder switch
    {
        "libmp3lame" => "mp3",
        "libvorbis" => "vorbis",
        "libopus" => "opus",
        _ => encoder, // aac, flac, wmav2, pcm_* report their own names
    };
}
