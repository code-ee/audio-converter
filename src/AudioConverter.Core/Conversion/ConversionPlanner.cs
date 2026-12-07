using System.Globalization;
using AudioConverter.Core.Formats;
using AudioConverter.Core.Media;

namespace AudioConverter.Core.Conversion;

/// <summary>Everything decided before FFmpeg runs: encoder, settings, and any unavoidable changes to the audio.</summary>
public sealed record ConversionPlan
{
    public required OutputFormat Format { get; init; }

    public required AudioStreamInfo Stream { get; init; }

    public required string Encoder { get; init; }

    /// <summary>Codec options, e.g. ["-b:a", "256k"].</summary>
    public required IReadOnlyList<string> EncoderArguments { get; init; }

    /// <summary>Muxer options, e.g. ["-id3v2_version", "3"].</summary>
    public required IReadOnlyList<string> MuxerArguments { get; init; }

    public required int OutputSampleRate { get; init; }

    /// <summary>Set only when a sample-rate change is required.</summary>
    public int? ResampleTo { get; init; }

    public required int OutputChannels { get; init; }

    /// <summary>Set only when the channel layout must be set explicitly.</summary>
    public string? ChannelLayoutArgument { get; init; }

    /// <summary>FFmpeg sample format forced with -sample_fmt (FLAC), or null.</summary>
    public string? SampleFormatArgument { get; init; }

    public SamplePrecision OutputPrecision { get; init; } = SamplePrecision.Unknown;

    /// <summary>Bitrate in kbps for bitrate-based codecs.</summary>
    public int? BitrateKbps { get; init; }

    /// <summary>Clear explanations of required resampling, downmixing, or precision changes. Empty if none.</summary>
    public IReadOnlyList<string> ChangeNotes { get; init; } = [];

    /// <summary>Reminder about lossy sources, or null.</summary>
    public string? QualityNote { get; init; }

    /// <summary>When set, this conversion cannot be started (e.g. a container size limit).</summary>
    public string? BlockingProblem { get; init; }

    public long? EstimatedOutputBytes { get; init; }

    /// <summary>One-line description of the encoding settings, e.g. "MP3 (LAME) · 256 kbps · 44.1 kHz · Stereo".</summary>
    public required string Summary { get; init; }
}

public static class ConversionPlanner
{
    public const long FourGiB = 4L * 1024 * 1024 * 1024;

    /// <summary>Encoders whose channel order is fixed per channel count (Vorbis channel mapping).</summary>
    private static readonly IReadOnlyDictionary<int, string> VorbisLayouts = new Dictionary<int, string>
    {
        [1] = "mono", [2] = "stereo", [3] = "3.0", [4] = "quad", [5] = "5.0", [6] = "5.1", [7] = "6.1", [8] = "7.1",
    };

    private static readonly IReadOnlyDictionary<int, string> AacLayouts = new Dictionary<int, string>
    {
        [1] = "mono", [2] = "stereo", [3] = "3.0", [4] = "4.0", [5] = "5.0", [6] = "5.1", [8] = "7.1",
    };

    /// <summary>Hard limits FFmpeg does not advertise through <c>-h encoder</c>.</summary>
    private static int MaxChannels(string encoder) => encoder switch
    {
        "libmp3lame" or "wmav2" => 2,
        "aac" or "libvorbis" or "libopus" or "flac" => 8,
        _ => int.MaxValue,
    };

    private static int MaxSampleRate(string encoder) => encoder switch
    {
        "wmav2" => 48000,
        "flac" => 655350,
        _ => int.MaxValue,
    };

    public static ConversionPlan Plan(MediaInfo source, AudioStreamInfo stream, OutputFormat format, CapabilitySet capabilities)
    {
        var notes = new List<string>();
        var precision = ChoosePrecision(format, stream.Precision, notes);
        var encoder = format.Encoder ?? PcmEncoder(format, precision);
        var caps = capabilities.For(encoder);

        // --- Sample rate -------------------------------------------------------------------------------------------
        var outputRate = ChooseSampleRate(stream.SampleRate, caps.SampleRates, MaxSampleRate(encoder));
        int? resampleTo = null;
        if (outputRate != stream.SampleRate)
        {
            resampleTo = outputRate;
            notes.Add($"{format.Label} can't store {Display.SampleRate(stream.SampleRate)} audio, so it will be resampled to {Display.SampleRate(outputRate)}.");
        }

        // --- Channels ----------------------------------------------------------------------------------------------
        var (outputChannels, layoutArgument, channelNote) = ChooseChannels(stream, encoder, format, caps, capabilities.LayoutChannelCounts);
        if (channelNote is not null)
        {
            notes.Add(channelNote);
        }

        // --- Encoder options ---------------------------------------------------------------------------------------
        var encoderArgs = new List<string>();
        var muxerArgs = new List<string>();
        string? sampleFormat = null;
        int? bitrate = null;
        string settings;

        switch (format.Id)
        {
            case OutputFormatId.Mp3:
                bitrate = outputChannels == 1 ? 128 : 256;
                if (outputRate < 32000)
                {
                    bitrate = Math.Min(bitrate.Value, 160); // MPEG-2/2.5 layer III maximum
                }

                encoderArgs.AddRange(["-b:a", $"{bitrate}k"]);
                muxerArgs.AddRange(["-id3v2_version", "3"]);
                settings = $"MP3 (LAME) · {bitrate} kbps";
                break;

            case OutputFormatId.M4a:
            case OutputFormatId.Aac:
                bitrate = outputChannels switch { 1 => 128, 2 => 256, _ => 96 * outputChannels };
                var aacMax = (int)(6144L * outputRate / 1024 * outputChannels / 1000); // AAC bits-per-frame limit
                bitrate = Math.Min(bitrate.Value, aacMax);
                encoderArgs.AddRange(["-b:a", $"{bitrate}k"]);
                if (format.Id == OutputFormatId.M4a)
                {
                    muxerArgs.AddRange(["-movflags", "+faststart"]);
                }
                else
                {
                    muxerArgs.AddRange(["-write_id3v2", "1"]);
                }

                settings = $"AAC-LC · {bitrate} kbps";
                break;

            case OutputFormatId.Ogg:
                encoderArgs.AddRange(["-q:a", "5"]);
                settings = "Vorbis · quality 5 (VBR, about 160 kbps for stereo)";
                break;

            case OutputFormatId.Opus:
                bitrate = outputChannels switch { 1 => 96, 2 => 160, _ => 64 * outputChannels };
                encoderArgs.AddRange(["-b:a", $"{bitrate}k"]);
                settings = $"Opus · {bitrate} kbps (VBR)";
                break;

            case OutputFormatId.Wma:
                bitrate = outputChannels == 1 ? 96 : 192;
                encoderArgs.AddRange(["-b:a", $"{bitrate}k"]);
                settings = $"WMA 2 · {bitrate} kbps";
                break;

            case OutputFormatId.Flac:
                sampleFormat = precision.Bits <= 16 ? "s16" : "s32";
                encoderArgs.AddRange(["-compression_level", "5", "-sample_fmt", sampleFormat]);
                settings = $"FLAC · level 5 · {precision}";
                break;

            case OutputFormatId.Wav:
                muxerArgs.AddRange(["-rf64", "auto"]);
                settings = $"WAV · {precision} PCM";
                break;

            case OutputFormatId.Aiff:
                muxerArgs.AddRange(["-write_id3v2", "1"]);
                settings = $"AIFF · {precision} PCM";
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(format), format.Id, null);
        }

        // --- Size estimate and container limits --------------------------------------------------------------------
        var duration = source.DurationFor(stream);
        long? estimate = null;
        string? blocking = null;
        if (duration is { } d)
        {
            var seconds = d.TotalSeconds;
            var pcmBytes = (long)(seconds * outputRate * outputChannels * Math.Max(1, precision.Bits / 8));
            estimate = format.Family switch
            {
                EncodingFamily.Pcm => pcmBytes,
                EncodingFamily.Lossless => (long)(pcmBytes * 0.8),
                _ => (long)(seconds * (bitrate ?? 160 * Math.Max(1, outputChannels)) * 1000 / 8),
            } + (64 * 1024);

            if (format.Id == OutputFormatId.Wav && estimate > FourGiB)
            {
                notes.Add("This recording will be larger than 4 GB as WAV, so it will be saved as RF64 (extended WAV). Some older apps can't open RF64 files.");
            }

            if (format.Id == OutputFormatId.Aiff && estimate > FourGiB)
            {
                blocking = "This recording would be larger than 4 GB, the maximum size of an AIFF file. Choose WAV or FLAC instead.";
            }
        }

        return new ConversionPlan
        {
            Format = format,
            Stream = stream,
            Encoder = encoder,
            EncoderArguments = encoderArgs,
            MuxerArguments = muxerArgs,
            OutputSampleRate = outputRate,
            ResampleTo = resampleTo,
            OutputChannels = outputChannels,
            ChannelLayoutArgument = layoutArgument,
            SampleFormatArgument = sampleFormat,
            OutputPrecision = precision,
            BitrateKbps = bitrate,
            ChangeNotes = notes,
            QualityNote = QualityNote(stream, format),
            BlockingProblem = blocking,
            EstimatedOutputBytes = estimate,
            Summary = $"{settings} · {Display.SampleRate(outputRate)} · {Display.Channels(outputChannels, layoutArgument ?? stream.ChannelLayout)}",
        };
    }

    internal static string? QualityNote(AudioStreamInfo stream, OutputFormat format)
    {
        if (stream.IsLosslessSource)
        {
            return null;
        }

        var source = CodecClassifier.FriendlyCodecName(stream.CodecName);
        return format.IsLossless
            ? $"Converting lossy {source} audio to {format.Label} doesn't restore quality that was already lost. The file will just be larger."
            : $"Re-encoding lossy {source} audio as {format.Label} can reduce quality slightly.";
    }

    private static SamplePrecision ChoosePrecision(OutputFormat format, SamplePrecision source, List<string> notes)
    {
        switch (format.Family)
        {
            case EncodingFamily.Pcm:
                if (!source.IsKnown)
                {
                    return SamplePrecision.Int(16); // Lossy source: no inherent precision; 16-bit is standard.
                }

                if (source.Kind == SampleKind.Float)
                {
                    return SamplePrecision.Float(source.Bits >= 64 ? 64 : 32);
                }

                var bits = source.Bits switch { <= 8 => 8, <= 16 => 16, <= 24 => 24, _ => 32 };
                if (source.Bits > 32)
                {
                    notes.Add($"{format.Label} stores at most 32-bit integer samples, so {source} audio will be reduced to 32-bit.");
                }

                return SamplePrecision.Int(bits);

            case EncodingFamily.Lossless:
                if (!source.IsKnown || (source.Kind == SampleKind.Integer && source.Bits <= 16))
                {
                    return SamplePrecision.Int(16);
                }

                if (source.Kind == SampleKind.Integer && source.Bits <= 24)
                {
                    return SamplePrecision.Int(24);
                }

                notes.Add(source.Kind == SampleKind.Float
                    ? $"FLAC can't store floating-point samples, so {source} audio will be stored as 24-bit integer audio."
                    : $"FLAC is limited to 24-bit here, so {source} audio will be stored as 24-bit.");
                return SamplePrecision.Int(24);

            default:
                return SamplePrecision.Unknown;
        }
    }

    internal static string PcmEncoder(OutputFormat format, SamplePrecision precision)
    {
        var bigEndian = format.Id == OutputFormatId.Aiff;
        var suffix = bigEndian ? "be" : "le";
        return precision switch
        {
            { Kind: SampleKind.Float, Bits: 64 } => $"pcm_f64{suffix}",
            { Kind: SampleKind.Float } => $"pcm_f32{suffix}",
            { Bits: 8 } => bigEndian ? "pcm_s8" : "pcm_u8", // AIFF is signed 8-bit; WAV is unsigned 8-bit.
            { Bits: 24 } => $"pcm_s24{suffix}",
            { Bits: 32 } => $"pcm_s32{suffix}",
            _ => $"pcm_s16{suffix}",
        };
    }

    internal static int ChooseSampleRate(int sourceRate, IReadOnlyList<int>? supported, int maxRate)
    {
        IEnumerable<int> candidates = supported ?? [];
        if (supported is null)
        {
            if (sourceRate <= maxRate)
            {
                return sourceRate;
            }

            candidates = new[] { 48000, 44100, 32000, 24000, 22050, 16000, 12000, 11025, 8000 }.Where(r => r <= maxRate);
        }
        else if (supported.Contains(sourceRate) && sourceRate <= maxRate)
        {
            return sourceRate;
        }

        var list = candidates.Where(r => r <= maxRate).OrderBy(r => r).ToList();
        if (list.Count == 0)
        {
            return sourceRate;
        }

        var higher = list.FirstOrDefault(r => r >= sourceRate);
        if (higher != 0)
        {
            return higher;
        }

        // Downsampling is unavoidable: prefer the highest rate of the same family (44.1 kHz vs 48 kHz multiples).
        var sameFamily = list.Where(r => r % 11025 == 0 == (sourceRate % 11025 == 0)).ToList();
        return (sameFamily.Count > 0 ? sameFamily : list).Max();
    }

    private static (int Channels, string? LayoutArgument, string? Note) ChooseChannels(
        AudioStreamInfo stream,
        string encoder,
        OutputFormat format,
        EncoderCapabilities caps,
        IReadOnlyDictionary<string, int> layoutCounts)
    {
        var channels = stream.Channels;
        var layout = stream.ChannelLayout;
        var description = Display.Channels(channels, layout);

        var maxChannels = MaxChannels(encoder);
        if (caps.ChannelLayouts is { Count: > 0 } advertised)
        {
            maxChannels = Math.Min(maxChannels, advertised.Max(l => layoutCounts.GetValueOrDefault(l, 0)));
        }

        if (channels > maxChannels)
        {
            var target = maxChannels >= 2 ? "stereo" : "mono";
            return (maxChannels >= 2 ? 2 : 1, target,
                $"{format.Label} supports at most {maxChannels} channel{(maxChannels == 1 ? "" : "s")}, so the {description} audio will be downmixed to {target}.");
        }

        var fixedLayouts = encoder switch
        {
            "libvorbis" or "libopus" => VorbisLayouts,
            "aac" => AacLayouts,
            _ => null,
        };
        if (fixedLayouts is not null && channels > 2 && fixedLayouts.TryGetValue(channels, out var canonical) && layout != canonical)
        {
            var known = layout is not null && layoutCounts.ContainsKey(layout);
            return (channels, canonical, known
                ? $"{format.Label} uses a fixed speaker order, so the {layout} channel layout will be stored as {canonical}."
                : null);
        }

        return (channels, null, null);
    }
}
