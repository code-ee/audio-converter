using AudioConverter.Core.Conversion;
using AudioConverter.Core.Formats;
using AudioConverter.Core.Media;

namespace AudioConverter.Tests.Unit;

public sealed class FfmpegArgumentsTests
{
    private const string Input = @"C:\Music\it's 'odd' & 100% ^ ; ünï 🎵 name (live).flac";
    private const string Output = @"D:\Out Folder\.audioconverter-abc.partial.mp3";

    [Fact]
    public void PassesPathsAsSingleArgumentsWithFileProtocol()
    {
        var plan = Plan(OutputFormatId.Mp3, streamIndex: 0);
        var args = FfmpegArguments.BuildConversion(ConversionPlannerTests.Media(plan.Stream), plan, Input, Output);

        Assert.Equal("file:" + Input, args[args.ToList().IndexOf("-i") + 1]);
        Assert.Equal("file:" + Output, args[^1]);
        Assert.DoesNotContain(args, a => a.Contains('"'));
    }

    [Fact]
    public void MapsOnlyTheSelectedAudioStreamAndDropsEverythingElse()
    {
        var plan = Plan(OutputFormatId.M4a, streamIndex: 3);
        var args = FfmpegArguments.BuildConversion(ConversionPlannerTests.Media(plan.Stream), plan, Input, Output).ToList();

        Assert.Single(args, a => a == "-map");
        Assert.Equal("0:3", args[args.IndexOf("-map") + 1]);
        Assert.Contains("-vn", args);
        Assert.Contains("-sn", args);
        Assert.Contains("-dn", args);
        Assert.Equal("-1", args[args.IndexOf("-map_chapters") + 1]);
    }

    [Fact]
    public void UsesExplicitMuxerAndMachineReadableProgress()
    {
        var plan = Plan(OutputFormatId.Opus, streamIndex: 0);
        var args = FfmpegArguments.BuildConversion(ConversionPlannerTests.Media(plan.Stream), plan, Input, Output).ToList();

        Assert.Equal("opus", args[args.IndexOf("-f") + 1]);
        Assert.Equal("pipe:1", args[args.IndexOf("-progress") + 1]);
        Assert.Contains("-nostdin", args);
        Assert.Equal("libopus", args[args.IndexOf("-c:a") + 1]);
    }

    [Fact]
    public void UsesStreamTagsWhenTheContainerHasNone()
    {
        var stream = ConversionPlannerTests.Stream("vorbis", 44100, 2, "fltp") with
        {
            StreamIndex = 0,
            Tags = new Dictionary<string, string> { ["title"] = "x" },
        };
        var media = ConversionPlannerTests.Media(stream);
        var plan = ConversionPlanner.Plan(media, stream, FormatCatalog.Get(OutputFormatId.Mp3), CapabilitySet.AllowAll());

        var args = FfmpegArguments.BuildConversion(media, plan, Input, Output).ToList();

        Assert.Equal("0:s:0", args[args.IndexOf("-map_metadata") + 1]);
    }

    private static ConversionPlan Plan(OutputFormatId id, int streamIndex)
    {
        var stream = ConversionPlannerTests.Stream("pcm_s16le", 48000, 2) with { StreamIndex = streamIndex };
        return ConversionPlanner.Plan(ConversionPlannerTests.Media(stream), stream, FormatCatalog.Get(id), CapabilitySet.AllowAll());
    }
}

public sealed class ProgressParserTests
{
    [Fact]
    public void ReportsFractionFromOutTime()
    {
        var reports = new List<ConversionProgress>();
        var parser = new ProgressParser(TimeSpan.FromSeconds(10), reports.Add);

        foreach (var line in new[] { "out_time_us=2500000", "speed=12.5x", "progress=continue", "out_time_us=N/A", "out_time_us=10000000", "progress=end" })
        {
            parser.Feed(line);
        }

        Assert.Equal(2, reports.Count);
        Assert.Equal(0.25, reports[0].Fraction!.Value, 3);
        Assert.Equal(12.5, reports[0].Speed);
        Assert.Equal(1.0, reports[1].Fraction);
        Assert.True(parser.Ended);
    }

    [Fact]
    public void UnknownDurationGivesNoFraction()
    {
        ConversionProgress? last = null;
        var parser = new ProgressParser(null, p => last = p);
        parser.Feed("out_time_us=1000000");
        parser.Feed("progress=continue");
        Assert.Null(last!.Fraction);
        Assert.Equal(TimeSpan.FromSeconds(1), last.Processed);
    }
}

public sealed class CapabilityParserTests
{
    [Fact]
    public void ParsesEncoderHelp()
    {
        const string help = """
            Encoder libmp3lame [libmp3lame MP3 (MPEG audio layer 3)]:
                General capabilities: dr1 delay small
                Threading capabilities: none
                Supported sample rates: 44100 48000 32000 22050 24000 16000 11025 12000 8000
                Supported sample formats: s32p fltp s16p
                Supported channel layouts: mono stereo
            """;
        var caps = CapabilityParser.ParseEncoderHelp("libmp3lame", help);
        Assert.True(caps.Available);
        Assert.Contains(44100, caps.SampleRates!);
        Assert.Equal(["mono", "stereo"], caps.ChannelLayouts);
    }

    [Fact]
    public void DetectsMissingEncoder()
    {
        Assert.False(CapabilityParser.ParseEncoderHelp("bogus", "Codec 'bogus' is not recognized by FFmpeg.").Available);
    }

    [Fact]
    public void ParsesMuxersAndLayouts()
    {
        const string muxers = """
            File formats:
             D. = Demuxing supported
             .E = Muxing supported
             ---
              E  adts            ADTS AAC (Advanced Audio Coding)
              E  ipod            iPod H.264 MP4 (MPEG-4 Part 14)
            """;
        Assert.Equal(new HashSet<string> { "adts", "ipod" }, CapabilityParser.ParseMuxers(muxers));

        const string layouts = """
            Standard channel layouts:
            NAME           DECOMPOSITION
            mono           FC
            5.1(side)      FL+FR+FC+LFE+SL+SR
            """;
        var parsed = CapabilityParser.ParseLayouts(layouts);
        Assert.Equal(1, parsed["mono"]);
        Assert.Equal(6, parsed["5.1(side)"]);
    }
}

public sealed class ProbeParserTests
{
    [Fact]
    public void ParsesStreamsAndRecognizesCoverArt()
    {
        const string json = """
            {
              "streams": [
                { "index": 0, "codec_name": "mp3", "codec_type": "audio", "sample_fmt": "fltp", "sample_rate": "44100",
                  "channels": 2, "channel_layout": "stereo", "duration": "3.024000", "bit_rate": "256000",
                  "disposition": { "default": 1, "attached_pic": 0 }, "tags": { "title": "T" } },
                { "index": 1, "codec_name": "png", "codec_type": "video", "disposition": { "default": 0, "attached_pic": 1 } }
              ],
              "format": { "format_name": "mp3", "format_long_name": "MP2/3", "duration": "3.024000", "tags": { "artist": "A" } }
            }
            """;
        var file = ProbeParser.Parse(json);

        Assert.Equal("mp3", file.FormatName);
        Assert.Equal(2, file.Streams.Count);
        Assert.Equal(44100, file.Streams[0].SampleRate);
        Assert.Equal(3.024, file.Streams[0].Duration!.Value.TotalSeconds, 3);
        Assert.True(ProbeParser.IsCoverArt(file.Streams[1]));
        Assert.False(ProbeParser.IsRealVideo(file.Streams[1]));
        Assert.Equal("A", file.Tags["artist"]);
    }

    [Theory]
    [InlineData("pcm_s16le", null, 0, SampleKind.Integer, 16)]
    [InlineData("pcm_s24be", null, 0, SampleKind.Integer, 24)]
    [InlineData("pcm_f64le", null, 0, SampleKind.Float, 64)]
    [InlineData("pcm_mulaw", null, 0, SampleKind.Integer, 16)]
    [InlineData("flac", "s32", 24, SampleKind.Integer, 24)]
    [InlineData("alac", "s16p", 0, SampleKind.Integer, 16)]
    [InlineData("mp3", "fltp", 0, SampleKind.Unknown, 0)]
    public void ClassifiesPrecision(string codec, string? fmt, int raw, SampleKind kind, int bits)
    {
        var p = CodecClassifier.GetPrecision(codec, fmt, raw, 0);
        Assert.Equal(kind, p.Kind);
        Assert.Equal(bits, p.Bits);
    }
}
