using AudioConverter.Core.Conversion;
using AudioConverter.Core.Formats;
using AudioConverter.Core.Media;
using AudioConverter.Tests.Support;

namespace AudioConverter.Tests.Integration;

[Collection(FixtureCollection.Name)]
public sealed class InspectionTests(AudioFixtures fx)
{
    private readonly MediaInspector _inspector = TestTools.NewInspector();

    [Theory]
    [InlineData(OutputFormatId.Mp3, "mp3")]
    [InlineData(OutputFormatId.Wav, "pcm_s16le")]
    [InlineData(OutputFormatId.Flac, "flac")]
    [InlineData(OutputFormatId.M4a, "aac")]
    [InlineData(OutputFormatId.Aac, "aac")]
    [InlineData(OutputFormatId.Ogg, "vorbis")]
    [InlineData(OutputFormatId.Opus, "opus")]
    [InlineData(OutputFormatId.Aiff, "pcm_s16be")]
    [InlineData(OutputFormatId.Wma, "wmav2")]
    public async Task InspectsEverySupportedInputFormat(OutputFormatId id, string codec)
    {
        var info = await _inspector.InspectAsync(fx.EncodedInputs[id], CancellationToken.None);

        var stream = Assert.Single(info.AudioStreams);
        Assert.Equal(codec, stream.CodecName);
        Assert.Equal(2, stream.Channels);
        Assert.InRange(info.DurationFor(stream)!.Value.TotalSeconds, 2.9, 3.2);
    }

    [Fact]
    public async Task AcceptsAliasExtensions()
    {
        Assert.Equal("wav", (await _inspector.InspectAsync(fx.WaveAlias, CancellationToken.None)).FormatName);
        Assert.Equal("aiff", (await _inspector.InspectAsync(fx.AifAlias, CancellationToken.None)).FormatName);
    }

    [Fact]
    public async Task ReportsPcmPrecision()
    {
        var hi = await _inspector.InspectAsync(fx.Hi24Wav, CancellationToken.None);
        Assert.Equal(SamplePrecision.Int(24), hi.AudioStreams[0].Precision);
        Assert.Equal(96000, hi.AudioStreams[0].SampleRate);

        var flt = await _inspector.InspectAsync(fx.Float32Wav, CancellationToken.None);
        Assert.Equal(SamplePrecision.Float(32), flt.AudioStreams[0].Precision);
    }

    [Theory]
    [InlineData(nameof(AudioFixtures.CoverArtMp3))]
    [InlineData(nameof(AudioFixtures.CoverArtFlac))]
    public async Task CoverArtIsNotTreatedAsVideo(string fixture)
    {
        var info = await _inspector.InspectAsync(Fixture(fixture), CancellationToken.None);
        Assert.True(info.HasCoverArt);
        Assert.Single(info.AudioStreams);
    }

    [Fact]
    public async Task ListsMultipleAudioTracks()
    {
        var info = await _inspector.InspectAsync(fx.MultiTrackMka, CancellationToken.None);
        Assert.Equal(2, info.AudioStreams.Count);
        Assert.Equal("eng", info.AudioStreams[0].Language);
        Assert.Equal("Commentary", info.AudioStreams[1].Title);
    }

    [Theory]
    [InlineData(nameof(AudioFixtures.VideoMp4), ErrorKind.Video)]
    [InlineData(nameof(AudioFixtures.RandomBytesMp3), ErrorKind.NotAudio)]
    [InlineData(nameof(AudioFixtures.TextAsWav), ErrorKind.NotAudio)]
    [InlineData(nameof(AudioFixtures.EmptyFlac), ErrorKind.EmptyFile)]
    [InlineData(nameof(AudioFixtures.PngAsMp3), ErrorKind.NotAudio)]
    public async Task RejectsInvalidInputs(string fixture, ErrorKind expected)
    {
        var ex = await Assert.ThrowsAsync<AudioConverterException>(() => _inspector.InspectAsync(Fixture(fixture), CancellationToken.None));
        Assert.Equal(expected, ex.Kind);
        Assert.False(string.IsNullOrWhiteSpace(ex.UserMessage));
    }

    [Fact]
    public async Task RejectsTruncatedFileAsUndecodable()
    {
        var ex = await Assert.ThrowsAsync<AudioConverterException>(() => _inspector.InspectAsync(fx.TruncatedFlac, CancellationToken.None));
        Assert.Contains(ex.Kind, new[] { ErrorKind.Corrupt, ErrorKind.NotAudio, ErrorKind.UnsupportedCodec });
    }

    [Fact]
    public async Task MissingFileIsReported()
    {
        var ex = await Assert.ThrowsAsync<AudioConverterException>(() =>
            _inspector.InspectAsync(Path.Combine(fx.Root, "nope.wav"), CancellationToken.None));
        Assert.Equal(ErrorKind.FileMissing, ex.Kind);
    }

    [Fact]
    public async Task MissingBinariesAreReportedAsToolsMissing()
    {
        var broken = new MediaInspector(
            new AudioConverter.Core.Processes.FfmpegTools(@"C:\nowhere\ffmpeg.exe", @"C:\nowhere\ffprobe.exe"),
            TestTools.Runner,
            AudioConverter.Core.Infrastructure.NullLog.Instance);
        var ex = await Assert.ThrowsAsync<AudioConverterException>(() => broken.InspectAsync(fx.Stereo16Wav, CancellationToken.None));
        Assert.Equal(ErrorKind.ToolsMissing, ex.Kind);
    }

    [Fact]
    public async Task CancellationStopsInspection()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _inspector.InspectAsync(fx.LongFlac, cts.Token));
    }

    [Fact]
    public async Task BundledEngineSupportsEveryAdvertisedFormat()
    {
        var caps = await TestTools.NewCapabilities().GetAsync(CancellationToken.None);
        Assert.Null(caps.LoadError);
        Assert.All(FormatCatalog.All, f => Assert.True(caps.IsAvailable(f), $"{f.Label} is not available"));
    }

    private string Fixture(string propertyName) =>
        (string)typeof(AudioFixtures).GetProperty(propertyName)!.GetValue(fx)!;
}
