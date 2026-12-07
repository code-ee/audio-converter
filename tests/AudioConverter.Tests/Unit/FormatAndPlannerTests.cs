using AudioConverter.Core.Conversion;
using AudioConverter.Core.Formats;
using AudioConverter.Core.Media;

namespace AudioConverter.Tests.Unit;

public sealed class FormatCatalogTests
{
    [Theory]
    [InlineData(OutputFormatId.Mp3, "MP3", ".mp3", "mp3", "mp3", "libmp3lame")]
    [InlineData(OutputFormatId.Wav, "WAV", ".wav", "wav", "wav", null)]
    [InlineData(OutputFormatId.Flac, "FLAC", ".flac", "flac", "flac", "flac")]
    [InlineData(OutputFormatId.M4a, "M4A (AAC)", ".m4a", "m4a", "ipod", "aac")]
    [InlineData(OutputFormatId.Aac, "AAC", ".aac", "aac", "adts", "aac")]
    [InlineData(OutputFormatId.Ogg, "OGG (Vorbis)", ".ogg", "ogg", "ogg", "libvorbis")]
    [InlineData(OutputFormatId.Opus, "Opus", ".opus", "opus", "opus", "libopus")]
    [InlineData(OutputFormatId.Aiff, "AIFF", ".aiff", "aiff", "aiff", null)]
    [InlineData(OutputFormatId.Wma, "WMA", ".wma", "wma", "asf", "wmav2")]
    public void MapsFormatToContainerAndCodec(OutputFormatId id, string label, string ext, string token, string muxer, string? encoder)
    {
        var f = FormatCatalog.Get(id);
        Assert.Equal(label, f.Label);
        Assert.Equal(ext, f.Extension);
        Assert.Equal(token, f.Token);
        Assert.Equal(muxer, f.Muxer);
        Assert.Equal(encoder, f.Encoder);
    }

    [Fact]
    public void HasNineFormatsInTableOrderWithMp3Default()
    {
        Assert.Equal(
            ["MP3", "WAV", "FLAC", "M4A (AAC)", "AAC", "OGG (Vorbis)", "Opus", "AIFF", "WMA"],
            FormatCatalog.All.Select(f => f.Label));
        Assert.Equal(OutputFormatId.Mp3, FormatCatalog.Default.Id);
    }

    [Fact]
    public void FileDialogFilterIncludesAliases()
    {
        var filter = FormatCatalog.OpenFileDialogFilter;
        Assert.Contains("*.wave", filter);
        Assert.Contains("*.aif;", filter);
        Assert.Contains("All files (*.*)|*.*", filter);
    }
}

public sealed class ConversionPlannerTests
{
    private static readonly CapabilitySet Caps = RealisticCaps();

    [Theory]
    [InlineData(OutputFormatId.Mp3, 2, "-b:a", "256k")]
    [InlineData(OutputFormatId.Mp3, 1, "-b:a", "128k")]
    [InlineData(OutputFormatId.M4a, 2, "-b:a", "256k")]
    [InlineData(OutputFormatId.Aac, 1, "-b:a", "128k")]
    [InlineData(OutputFormatId.Ogg, 2, "-q:a", "5")]
    [InlineData(OutputFormatId.Opus, 2, "-b:a", "160k")]
    [InlineData(OutputFormatId.Opus, 1, "-b:a", "96k")]
    [InlineData(OutputFormatId.Wma, 2, "-b:a", "192k")]
    [InlineData(OutputFormatId.Wma, 1, "-b:a", "96k")]
    [InlineData(OutputFormatId.Flac, 2, "-compression_level", "5")]
    public void UsesDocumentedDefaults(OutputFormatId id, int channels, string option, string value)
    {
        var plan = PlanFor(Stream("pcm_s16le", 48000, channels), id);
        var args = plan.EncoderArguments.ToList();
        var i = args.IndexOf(option);
        Assert.True(i >= 0, $"{option} missing from {string.Join(' ', args)}");
        Assert.Equal(value, args[i + 1]);
    }

    [Theory]
    [InlineData("pcm_s16le", null, 0, OutputFormatId.Wav, "pcm_s16le")]
    [InlineData("pcm_s24le", null, 0, OutputFormatId.Wav, "pcm_s24le")]
    [InlineData("pcm_s32le", null, 0, OutputFormatId.Wav, "pcm_s32le")]
    [InlineData("pcm_f32le", null, 0, OutputFormatId.Wav, "pcm_f32le")]
    [InlineData("pcm_u8", null, 0, OutputFormatId.Wav, "pcm_u8")]
    [InlineData("flac", "s32", 24, OutputFormatId.Wav, "pcm_s24le")]
    [InlineData("flac", "s16", 16, OutputFormatId.Aiff, "pcm_s16be")]
    [InlineData("pcm_s24le", null, 0, OutputFormatId.Aiff, "pcm_s24be")]
    [InlineData("pcm_f32le", null, 0, OutputFormatId.Aiff, "pcm_f32be")]
    [InlineData("mp3", "fltp", 0, OutputFormatId.Wav, "pcm_s16le")]
    [InlineData("aac", "fltp", 0, OutputFormatId.Aiff, "pcm_s16be")]
    public void PreservesPcmPrecision(string codec, string? sampleFmt, int rawBits, OutputFormatId target, string expectedEncoder)
    {
        var plan = PlanFor(Stream(codec, 44100, 2, sampleFmt, rawBits), target);
        Assert.Equal(expectedEncoder, plan.Encoder);
        Assert.Empty(plan.ChangeNotes);
    }

    [Theory]
    [InlineData("pcm_s16le", null, 0, "s16", false)]
    [InlineData("pcm_s24le", null, 0, "s32", false)]
    [InlineData("flac", "s32", 24, "s32", false)]
    [InlineData("mp3", "fltp", 0, "s16", false)]
    [InlineData("pcm_f32le", null, 0, "s32", true)]
    [InlineData("pcm_s32le", null, 0, "s32", true)]
    public void FlacUsesSupportedIntegerPrecision(string codec, string? sampleFmt, int rawBits, string expectedFmt, bool expectNote)
    {
        var plan = PlanFor(Stream(codec, 44100, 2, sampleFmt, rawBits), OutputFormatId.Flac);
        Assert.Equal(expectedFmt, plan.SampleFormatArgument);
        Assert.Equal(expectNote, plan.ChangeNotes.Any(n => n.Contains("24-bit", StringComparison.Ordinal)));
    }

    [Fact]
    public void Resamples96kForMp3WithExplanation()
    {
        var plan = PlanFor(Stream("pcm_s24le", 96000, 2), OutputFormatId.Mp3);
        Assert.Equal(48000, plan.ResampleTo);
        Assert.Contains(plan.ChangeNotes, n => n.Contains("96 kHz") && n.Contains("48 kHz"));
    }

    [Fact]
    public void Resamples88_2kTo44_1kForMp3()
    {
        var plan = PlanFor(Stream("pcm_s24le", 88200, 2), OutputFormatId.Mp3);
        Assert.Equal(44100, plan.ResampleTo);
    }

    [Fact]
    public void Opus44_1kIsResampledTo48kWithExplanation()
    {
        var plan = PlanFor(Stream("pcm_s16le", 44100, 2), OutputFormatId.Opus);
        Assert.Equal(48000, plan.ResampleTo);
        Assert.Single(plan.ChangeNotes);
    }

    [Fact]
    public void KeepsSampleRateWhenSupported()
    {
        foreach (var format in FormatCatalog.All)
        {
            var plan = PlanFor(Stream("pcm_s16le", 48000, 2), format.Id);
            Assert.Null(plan.ResampleTo);
            Assert.Null(plan.ChannelLayoutArgument);
            Assert.Empty(plan.ChangeNotes);
            Assert.Equal(48000, plan.OutputSampleRate);
        }
    }

    [Theory]
    [InlineData(OutputFormatId.Mp3)]
    [InlineData(OutputFormatId.Wma)]
    public void DownmixesSurroundOnlyWhenTheFormatRequiresIt(OutputFormatId id)
    {
        var plan = PlanFor(Stream("pcm_s16le", 48000, 6, layout: "5.1(side)"), id);
        Assert.Equal(2, plan.OutputChannels);
        Assert.Equal("stereo", plan.ChannelLayoutArgument);
        Assert.Contains(plan.ChangeNotes, n => n.Contains("downmixed to stereo"));
    }

    [Theory]
    [InlineData(OutputFormatId.Opus, "5.1")]
    [InlineData(OutputFormatId.Ogg, "5.1")]
    [InlineData(OutputFormatId.M4a, "5.1")]
    public void RemapsSideSurroundToTheCodecLayout(OutputFormatId id, string expected)
    {
        var plan = PlanFor(Stream("pcm_s16le", 48000, 6, layout: "5.1(side)"), id);
        Assert.Equal(6, plan.OutputChannels);
        Assert.Equal(expected, plan.ChannelLayoutArgument);
        Assert.Contains(plan.ChangeNotes, n => n.Contains("5.1(side)"));
    }

    [Theory]
    [InlineData(OutputFormatId.Wav)]
    [InlineData(OutputFormatId.Flac)]
    [InlineData(OutputFormatId.Aiff)]
    public void LosslessFormatsKeepSurroundLayouts(OutputFormatId id)
    {
        var plan = PlanFor(Stream("pcm_s16le", 48000, 6, layout: "5.1(side)"), id);
        Assert.Equal(6, plan.OutputChannels);
        Assert.Null(plan.ChannelLayoutArgument);
        Assert.Empty(plan.ChangeNotes);
    }

    [Fact]
    public void LossyToLosslessExplainsNoQualityGain()
    {
        var plan = PlanFor(Stream("mp3", 44100, 2, "fltp"), OutputFormatId.Flac);
        Assert.Contains("doesn't restore", plan.QualityNote);
    }

    [Fact]
    public void LossyToLossyWarnsAboutReencoding()
    {
        var plan = PlanFor(Stream("aac", 44100, 2, "fltp"), OutputFormatId.Mp3);
        Assert.Contains("reduce quality", plan.QualityNote);
        Assert.Null(PlanFor(Stream("flac", 44100, 2, "s16", 16), OutputFormatId.Mp3).QualityNote);
    }

    [Fact]
    public void AiffOver4GiBIsBlockedAndWavUsesRf64()
    {
        // 4 hours of 96 kHz/24-bit stereo ≈ 8.3 GB of PCM.
        var stream = Stream("pcm_s24le", 96000, 2) with { Duration = TimeSpan.FromHours(4) };
        var media = Media(stream);
        var aiff = ConversionPlanner.Plan(media, stream, FormatCatalog.Get(OutputFormatId.Aiff), Caps);
        var wav = ConversionPlanner.Plan(media, stream, FormatCatalog.Get(OutputFormatId.Wav), Caps);

        Assert.NotNull(aiff.BlockingProblem);
        Assert.Null(wav.BlockingProblem);
        Assert.Contains(wav.ChangeNotes, n => n.Contains("RF64"));
        Assert.Contains("-rf64", wav.MuxerArguments);
    }

    [Fact]
    public void Mp3AtLowSampleRateRespectsMpeg2BitrateLimit()
    {
        var plan = PlanFor(Stream("pcm_s16le", 22050, 2), OutputFormatId.Mp3);
        Assert.Equal(160, plan.BitrateKbps);
    }

    private static ConversionPlan PlanFor(AudioStreamInfo stream, OutputFormatId id) =>
        ConversionPlanner.Plan(Media(stream), stream, FormatCatalog.Get(id), Caps);

    internal static AudioStreamInfo Stream(string codec, int rate, int channels, string? sampleFmt = null, int rawBits = 0, string? layout = null) => new()
    {
        StreamIndex = 0,
        AudioOrdinal = 0,
        CodecName = codec,
        SampleRate = rate,
        Channels = channels,
        ChannelLayout = layout ?? (channels == 1 ? "mono" : channels == 2 ? "stereo" : null),
        SampleFormat = sampleFmt,
        BitsPerRawSample = rawBits,
        Duration = TimeSpan.FromSeconds(10),
    };

    internal static MediaInfo Media(AudioStreamInfo stream) => new()
    {
        Path = @"C:\music\song.wav",
        FileSize = 1000,
        LastWriteTimeUtc = DateTime.UtcNow,
        FormatName = "wav",
        Duration = stream.Duration,
        AudioStreams = [stream],
    };

    /// <summary>Capabilities as reported by the bundled FFmpeg 9.1 build.</summary>
    internal static CapabilitySet RealisticCaps()
    {
        var encoders = CapabilitySet.RequiredEncoders.ToDictionary(e => e, EncoderCapabilities.Unrestricted);
        encoders["libmp3lame"] = new("libmp3lame", true, [44100, 48000, 32000, 22050, 24000, 16000, 11025, 12000, 8000], ["s32p", "fltp", "s16p"], ["mono", "stereo"]);
        encoders["aac"] = new("aac", true, [96000, 88200, 64000, 48000, 44100, 32000, 24000, 22050, 16000, 12000, 11025, 8000, 7350], ["fltp"], null);
        encoders["libopus"] = new("libopus", true, [48000, 24000, 16000, 12000, 8000], ["s16", "flt"], null);
        return new CapabilitySet(encoders, FormatCatalog.All.Select(f => f.Muxer).ToHashSet(), CapabilitySet.AllowAll().LayoutChannelCounts);
    }
}
