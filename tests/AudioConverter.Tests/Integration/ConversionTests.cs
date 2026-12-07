using AudioConverter.Core.Conversion;
using AudioConverter.Core.Formats;
using AudioConverter.Core.Media;
using AudioConverter.Tests.Support;

namespace AudioConverter.Tests.Integration;

[Collection(FixtureCollection.Name)]
public sealed class ConversionTests(AudioFixtures fx)
{
    private readonly MediaInspector _inspector = TestTools.NewInspector();
    private readonly ConversionEngine _engine = TestTools.NewEngine();

    public static TheoryData<OutputFormatId> AllFormats() => new(FormatCatalog.All.Select(f => f.Id));

    /// <summary>Every advertised output format is really produced: container, codec, rate, channels, duration, audio.</summary>
    [Theory]
    [MemberData(nameof(AllFormats))]
    public async Task ProducesEveryOutputFormat(OutputFormatId id)
    {
        var source = fx.CopyToNewFolder(fx.Stereo16Wav, "My Song.wav");
        var result = await ConvertAsync(source, id);
        var format = FormatCatalog.Get(id);

        Assert.Equal(Path.Combine(Path.GetDirectoryName(source)!, $"My Song ({format.Token}){format.Extension}"), result.OutputPath);
        var probed = await TestTools.ProbeAsync(result.OutputPath);
        Assert.Contains(format.ProbeFormatName, probed.FormatName.Split(','));
        var stream = Assert.Single(probed.Streams);
        Assert.Equal("audio", stream.CodecType);
        Assert.Equal(ExpectedCodec(id), stream.CodecName);
        Assert.Equal(2, stream.Channels);
        Assert.Equal(id == OutputFormatId.Opus ? 48000 : 44100, stream.SampleRate);

        var duration = await TestTools.DecodedDurationSecondsAsync(result.OutputPath);
        Assert.InRange(duration, 2.95, 3.1); // Lossy codecs may add up to a frame of padding.
        Assert.True(await TestTools.MeanVolumeAsync(result.OutputPath) > -30, "Output should contain audible audio.");
        AssertNoTemporaryFiles(Path.GetDirectoryName(source)!);
    }

    /// <summary>Every produced format is also a valid input: decode it back to WAV.</summary>
    [Theory]
    [MemberData(nameof(AllFormats))]
    public async Task DecodesEverySupportedInputFormat(OutputFormatId id)
    {
        var source = fx.CopyToNewFolder(fx.EncodedInputs[id]);
        var target = id == OutputFormatId.Wav ? OutputFormatId.Flac : OutputFormatId.Wav;
        var result = await ConvertAsync(source, target);

        var duration = await TestTools.DecodedDurationSecondsAsync(result.OutputPath);
        Assert.InRange(duration, 2.95, 3.1);
        Assert.True(await TestTools.MeanVolumeAsync(result.OutputPath) > -30);
    }

    [Theory]
    [InlineData(OutputFormatId.Wav, OutputFormatId.Mp3)]
    [InlineData(OutputFormatId.Mp3, OutputFormatId.Wav)]
    [InlineData(OutputFormatId.Flac, OutputFormatId.M4a)]
    [InlineData(OutputFormatId.M4a, OutputFormatId.Wav)]
    [InlineData(OutputFormatId.Ogg, OutputFormatId.Opus)]
    [InlineData(OutputFormatId.Wma, OutputFormatId.Aiff)]
    [InlineData(OutputFormatId.Aiff, OutputFormatId.Flac)]
    [InlineData(OutputFormatId.Aac, OutputFormatId.Wma)]
    public async Task RepresentativeConversions(OutputFormatId from, OutputFormatId to)
    {
        var source = fx.CopyToNewFolder(fx.EncodedInputs[from]);
        var result = await ConvertAsync(source, to);
        var probed = await TestTools.ProbeAsync(result.OutputPath);
        Assert.Equal(ExpectedCodec(to), probed.Streams[0].CodecName);
        // Two lossy generations (e.g. ADTS AAC priming + WMA padding) may add a few frames.
        Assert.InRange(await TestTools.DecodedDurationSecondsAsync(result.OutputPath), 2.95, 3.15);
    }

    [Theory]
    [InlineData("pcm_s16le", nameof(AudioFixtures.Stereo16Wav))]
    [InlineData("pcm_s24le", nameof(AudioFixtures.Hi24Wav))]
    public async Task PcmToFlacToPcmIsBitExact(string pcm, string fixture)
    {
        var original = (string)typeof(AudioFixtures).GetProperty(fixture)!.GetValue(fx)!;
        var source = fx.CopyToNewFolder(original);
        var flac = await ConvertAsync(source, OutputFormatId.Flac);
        var back = await ConvertAsync(fx.CopyToNewFolder(flac.OutputPath), OutputFormatId.Wav);

        var flacProbe = await TestTools.ProbeAsync(flac.OutputPath);
        Assert.Equal(pcm == "pcm_s24le" ? 24 : 16, flacProbe.Streams[0].BitsPerRawSample);
        Assert.Equal(pcm, (await TestTools.ProbeAsync(back.OutputPath)).Streams[0].CodecName);
        var expected = await TestTools.PcmHashAsync(original, pcm);
        Assert.Equal(expected, await TestTools.PcmHashAsync(flac.OutputPath, pcm));
        Assert.Equal(expected, await TestTools.PcmHashAsync(back.OutputPath, pcm));
    }

    [Fact]
    public async Task HighResolutionPcmIsPreservedForWavAndAiff()
    {
        var source = fx.CopyToNewFolder(fx.Hi24Wav);
        var aiff = await TestTools.ProbeAsync((await ConvertAsync(source, OutputFormatId.Aiff)).OutputPath);
        Assert.Equal("pcm_s24be", aiff.Streams[0].CodecName);
        Assert.Equal(96000, aiff.Streams[0].SampleRate);

        var flt = fx.CopyToNewFolder(fx.Float32Wav);
        var wav = await TestTools.ProbeAsync((await ConvertAsync(flt, OutputFormatId.Wav)).OutputPath);
        Assert.Equal("pcm_f32le", wav.Streams[0].CodecName);
        Assert.Equal(await TestTools.PcmHashAsync(fx.Float32Wav, "pcm_f32le"), await TestTools.PcmHashAsync(Path.Combine(Path.GetDirectoryName(flt)!, "float32 (wav).wav"), "pcm_f32le"));
    }

    [Fact]
    public async Task ResamplingAndDownmixAreAnnouncedAndApplied()
    {
        var hires = fx.CopyToNewFolder(fx.Hi24Wav);
        var (mp3Plan, _) = await PlanAsync(hires, OutputFormatId.Mp3);
        Assert.Contains(mp3Plan.ChangeNotes, n => n.Contains("96 kHz") && n.Contains("48 kHz"));
        var mp3 = await ConvertAsync(hires, OutputFormatId.Mp3);
        Assert.Equal(48000, (await TestTools.ProbeAsync(mp3.OutputPath)).Streams[0].SampleRate);

        var surround = fx.CopyToNewFolder(fx.Surround51Wav);
        var (wmaPlan, _) = await PlanAsync(surround, OutputFormatId.Wma);
        Assert.Contains(wmaPlan.ChangeNotes, n => n.Contains("downmixed to stereo"));
        var wma = await ConvertAsync(surround, OutputFormatId.Wma);
        Assert.Equal(2, (await TestTools.ProbeAsync(wma.OutputPath)).Streams[0].Channels);

        // Opus rejects 5.1(side) unless remapped; the planner remaps and keeps all six channels.
        var opus = await ConvertAsync(surround, OutputFormatId.Opus);
        Assert.Equal(6, (await TestTools.ProbeAsync(opus.OutputPath)).Streams[0].Channels);
        var flac = await ConvertAsync(surround, OutputFormatId.Flac);
        Assert.Equal(6, (await TestTools.ProbeAsync(flac.OutputPath)).Streams[0].Channels);
    }

    [Fact]
    public async Task MonoStaysMono()
    {
        var mono = fx.CopyToNewFolder(fx.Mono22Wav);
        foreach (var id in new[] { OutputFormatId.Mp3, OutputFormatId.M4a, OutputFormatId.Wma, OutputFormatId.Opus })
        {
            var result = await ConvertAsync(mono, id);
            Assert.Equal(1, (await TestTools.ProbeAsync(result.OutputPath)).Streams[0].Channels);
        }
    }

    [Theory]
    [MemberData(nameof(AllFormats))]
    public async Task PreservesTextMetadata(OutputFormatId id)
    {
        var source = fx.CopyToNewFolder(fx.EncodedInputs[OutputFormatId.Mp3]);
        var result = await ConvertAsync(source, id);
        var probed = await TestTools.ProbeAsync(result.OutputPath);
        var tags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in probed.Streams[0].Tags.Concat(probed.Tags))
        {
            tags[key] = value;
        }

        Assert.Equal(AudioFixtures.Title, tags.GetValueOrDefault("title"));
        Assert.Equal(AudioFixtures.Artist, tags.GetValueOrDefault("artist"));
    }

    [Fact]
    public async Task StreamLevelTagsFromOggReachContainerFormats()
    {
        var source = fx.CopyToNewFolder(fx.OggWithStreamTags);
        var result = await ConvertAsync(source, OutputFormatId.Mp3);
        Assert.Equal(AudioFixtures.Title, (await TestTools.ProbeAsync(result.OutputPath)).Tags.GetValueOrDefault("title"));
    }

    [Theory]
    [InlineData(nameof(AudioFixtures.CoverArtMp3), OutputFormatId.M4a)]
    [InlineData(nameof(AudioFixtures.CoverArtFlac), OutputFormatId.Mp3)]
    public async Task CoverArtFilesConvertToAudioOnlyOutput(string fixture, OutputFormatId id)
    {
        var source = fx.CopyToNewFolder((string)typeof(AudioFixtures).GetProperty(fixture)!.GetValue(fx)!);
        var result = await ConvertAsync(source, id);
        var probed = await TestTools.ProbeAsync(result.OutputPath);
        Assert.All(probed.Streams, s => Assert.Equal("audio", s.CodecType));
    }

    [Fact]
    public async Task ConvertsTheSelectedTrackOfAMultiTrackFile()
    {
        var source = fx.CopyToNewFolder(fx.MultiTrackMka);
        var info = await _inspector.InspectAsync(source, CancellationToken.None);
        var second = info.AudioStreams[1];
        var plan = ConversionPlanner.Plan(info, second, FormatCatalog.Get(OutputFormatId.Wav), await Caps());

        var result = await _engine.ConvertAsync(new ConversionRequest(info, plan, Path.GetDirectoryName(source)!), null, CancellationToken.None);

        var stream = Assert.Single((await TestTools.ProbeAsync(result.OutputPath)).Streams);
        Assert.Equal(2, stream.Channels);
        Assert.Equal(44100, stream.SampleRate);
    }

    [Theory]
    [InlineData("Ünïcødé – 日本語 🎵 song.wav")]
    [InlineData("it's & 100% ^caret; a,b=c !bang (live) [x].wav")]
    [InlineData("Track.final.v2.wav")]
    [InlineData("  two  spaces .wav")]
    [InlineData("-dash-start.wav")]
    [InlineData("pipe-like file;name.wav")]
    public async Task HandlesSpecialFileNamesAndKeepsSourceUntouched(string name)
    {
        var source = fx.CopyToNewFolder(fx.Stereo16Wav, name);
        var hash = TestTools.Sha256(source);
        var stamp = File.GetLastWriteTimeUtc(source);

        var result = await ConvertAsync(source, OutputFormatId.Mp3);

        Assert.Equal(Path.GetFileNameWithoutExtension(name) + " (mp3).mp3", Path.GetFileName(result.OutputPath));
        Assert.Equal(hash, TestTools.Sha256(source));
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(source));
        Assert.Equal("mp3", (await TestTools.ProbeAsync(result.OutputPath)).Streams[0].CodecName);
    }

    [Fact]
    public async Task CollisionsGetCountersAndExistingFilesAreUntouched()
    {
        var source = fx.CopyToNewFolder(fx.Stereo16Wav, "My Song.wav");
        var dir = Path.GetDirectoryName(source)!;
        var existing = Path.Combine(dir, "My Song (mp3).mp3");
        await File.WriteAllTextAsync(existing, "not really an mp3");
        var existingHash = TestTools.Sha256(existing);

        var second = await ConvertAsync(source, OutputFormatId.Mp3);
        var third = await ConvertAsync(source, OutputFormatId.Mp3);

        Assert.Equal(Path.Combine(dir, "My Song (2) (mp3).mp3"), second.OutputPath);
        Assert.Equal(Path.Combine(dir, "My Song (3) (mp3).mp3"), third.OutputPath);
        Assert.Equal(existingHash, TestTools.Sha256(existing));
    }

    [Fact]
    public async Task SameFormatConversionCreatesASeparateFile()
    {
        var source = fx.CopyToNewFolder(fx.EncodedInputs[OutputFormatId.Mp3], "Voice.mp3");
        var hash = TestTools.Sha256(source);

        var result = await ConvertAsync(source, OutputFormatId.Mp3);

        Assert.Equal("Voice (mp3).mp3", Path.GetFileName(result.OutputPath));
        Assert.Equal(hash, TestTools.Sha256(source));
    }

    [Fact]
    public async Task WritesToAnotherDestinationFolder()
    {
        var source = fx.CopyToNewFolder(fx.Stereo16Wav, "Piano.wav");
        var destination = fx.NewWorkDirectory();
        var (plan, info) = await PlanAsync(source, OutputFormatId.Flac);

        var result = await _engine.ConvertAsync(new ConversionRequest(info, plan, destination), null, CancellationToken.None);

        Assert.Equal(Path.Combine(destination, "Piano (flac).flac"), result.OutputPath);
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(source)!, "Piano (flac).flac")));
    }

    [Fact]
    public async Task LongRecordingConvertsWithMonotonicProgress()
    {
        var source = fx.CopyToNewFolder(fx.LongFlac);
        var (plan, info) = await PlanAsync(source, OutputFormatId.Opus);
        var fractions = new List<double>();
        var progress = new SynchronousProgress(p =>
        {
            if (p.Fraction is { } f)
            {
                lock (fractions)
                {
                    fractions.Add(f);
                }
            }
        });

        var result = await _engine.ConvertAsync(new ConversionRequest(info, plan, Path.GetDirectoryName(source)!), progress, CancellationToken.None);

        Assert.InRange(await TestTools.DecodedDurationSecondsAsync(result.OutputPath), 3599.0, 3601.0);
        Assert.True(fractions.Count >= 2, "Expected several progress updates.");
        Assert.Equal(fractions.OrderBy(f => f), fractions);
        Assert.Equal(1.0, fractions[^1], 3);
    }

    internal static string ExpectedCodec(OutputFormatId id, int pcmBits = 16) => id switch
    {
        OutputFormatId.Mp3 => "mp3",
        OutputFormatId.Wav => pcmBits == 24 ? "pcm_s24le" : "pcm_s16le",
        OutputFormatId.Flac => "flac",
        OutputFormatId.M4a or OutputFormatId.Aac => "aac",
        OutputFormatId.Ogg => "vorbis",
        OutputFormatId.Opus => "opus",
        OutputFormatId.Aiff => pcmBits == 24 ? "pcm_s24be" : "pcm_s16be",
        OutputFormatId.Wma => "wmav2",
        _ => throw new ArgumentOutOfRangeException(nameof(id)),
    };

    internal static void AssertNoTemporaryFiles(string dir) =>
        Assert.DoesNotContain(Directory.GetFiles(dir), f => ConversionEngine.IsTemporaryFileName(Path.GetFileName(f)));

    private static Task<CapabilitySet> Caps() => TestTools.NewCapabilities().GetAsync(CancellationToken.None);

    private async Task<(ConversionPlan Plan, MediaInfo Info)> PlanAsync(string source, OutputFormatId id)
    {
        var info = await _inspector.InspectAsync(source, CancellationToken.None);
        return (ConversionPlanner.Plan(info, info.AudioStreams[0], FormatCatalog.Get(id), await Caps()), info);
    }

    private async Task<ConversionResult> ConvertAsync(string source, OutputFormatId id)
    {
        var (plan, info) = await PlanAsync(source, id);
        return await _engine.ConvertAsync(new ConversionRequest(info, plan, Path.GetDirectoryName(source)!), null, CancellationToken.None);
    }
}

/// <summary>IProgress that invokes the callback inline (Progress&lt;T&gt; would post asynchronously).</summary>
public sealed class SynchronousProgress(Action<ConversionProgress> callback) : IProgress<ConversionProgress>
{
    public void Report(ConversionProgress value) => callback(value);
}
