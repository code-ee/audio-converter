using AudioConverter.Core.Formats;

namespace AudioConverter.Tests.Support;

/// <summary>
/// Small audio fixtures generated once per test run with the bundled FFmpeg (lavfi sources), shared by the
/// integration tests through an xUnit collection fixture.
/// </summary>
public sealed class AudioFixtures : IAsyncLifetime
{
    public const string Title = "Fixture Title ✓";
    public const string Artist = "Fixture Artist";
    public const string Album = "Fixture Album";

    public string Root { get; } = TestTools.NewTempDirectory();

    /// <summary>3 s, 44.1 kHz, stereo, 16-bit PCM WAV with title/artist/album tags.</summary>
    public string Stereo16Wav => P("stereo16.wav");

    /// <summary>2 s, 96 kHz, stereo, 24-bit PCM WAV.</summary>
    public string Hi24Wav => P("hires24.wav");

    /// <summary>2 s, 48 kHz, stereo, 32-bit float WAV.</summary>
    public string Float32Wav => P("float32.wav");

    /// <summary>2 s, 22.05 kHz mono 16-bit WAV.</summary>
    public string Mono22Wav => P("mono22k.wav");

    /// <summary>2 s, 48 kHz, 5.1(side) 16-bit WAV.</summary>
    public string Surround51Wav => P("surround51side.wav");

    /// <summary>Each output format produced from <see cref="Stereo16Wav"/> by plain FFmpeg, used as conversion inputs.</summary>
    public IReadOnlyDictionary<OutputFormatId, string> EncodedInputs { get; private set; } = new Dictionary<OutputFormatId, string>();

    public string WaveAlias => P("alias.wave");

    public string AifAlias => P("alias.aif");

    public string CoverArtMp3 => P("cover-art.mp3");

    public string CoverArtFlac => P("cover-art.flac");

    public string OggWithStreamTags => P("stream-tags.ogg");

    public string VideoMp4 => P("video.mp4");

    public string MultiTrackMka => P("multitrack.mka");

    /// <summary>One hour of 8 kHz mono audio (FLAC) for long-recording and cancellation tests.</summary>
    public string LongFlac => P("long-recording.flac");

    public string RandomBytesMp3 => P("random-bytes.mp3");

    public string TextAsWav => P("text-file.wav");

    public string EmptyFlac => P("empty.flac");

    public string TruncatedFlac => P("truncated.flac");

    public string PngAsMp3 => P("picture.mp3");

    public async Task InitializeAsync()
    {
        const string tags = "-metadata";
        await TestTools.FfmpegAsync(
            "-f", "lavfi", "-i", "aevalsrc=0.4*sin(2*PI*440*t)+0.02*random(0)|0.4*sin(2*PI*660*t)+0.02*random(1):s=44100:d=3",
            tags, "title=" + Title, tags, "artist=" + Artist, tags, "album=" + Album,
            "-c:a", "pcm_s16le", Stereo16Wav);
        await TestTools.FfmpegAsync(
            "-f", "lavfi", "-i", "aevalsrc=0.3*sin(2*PI*1000*t)+0.01*random(0)|0.3*sin(2*PI*1500*t)+0.01*random(1):s=96000:d=2",
            "-c:a", "pcm_s24le", Hi24Wav);
        await TestTools.FfmpegAsync(
            "-f", "lavfi", "-i", "aevalsrc=0.5*sin(2*PI*300*t)|0.5*sin(2*PI*500*t):s=48000:d=2",
            "-c:a", "pcm_f32le", Float32Wav);
        await TestTools.FfmpegAsync(
            "-f", "lavfi", "-i", "sine=frequency=330:sample_rate=22050:duration=2",
            "-c:a", "pcm_s16le", Mono22Wav);
        await TestTools.FfmpegAsync(
            "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000:duration=2",
            "-filter_complex", "[0]asplit=6[a][b][c][d][e][f];[a][b][c][d][e][f]join=inputs=6:channel_layout=5.1(side)",
            "-c:a", "pcm_s16le", Surround51Wav);

        var encoded = new Dictionary<OutputFormatId, string>();
        foreach (var (id, file, codec) in new[]
                 {
                     (OutputFormatId.Mp3, "input.mp3", new[] { "-c:a", "libmp3lame", "-b:a", "192k" }),
                     (OutputFormatId.Wav, "input.wav", new[] { "-c:a", "pcm_s16le" }),
                     (OutputFormatId.Flac, "input.flac", new[] { "-c:a", "flac" }),
                     (OutputFormatId.M4a, "input.m4a", new[] { "-c:a", "aac", "-b:a", "192k" }),
                     (OutputFormatId.Aac, "input.aac", new[] { "-c:a", "aac", "-b:a", "192k" }),
                     (OutputFormatId.Ogg, "input.ogg", new[] { "-c:a", "libvorbis", "-q:a", "4" }),
                     (OutputFormatId.Opus, "input.opus", new[] { "-c:a", "libopus", "-b:a", "128k" }),
                     (OutputFormatId.Aiff, "input.aiff", new[] { "-c:a", "pcm_s16be" }),
                     (OutputFormatId.Wma, "input.wma", new[] { "-c:a", "wmav2", "-b:a", "160k" }),
                 })
        {
            await TestTools.FfmpegAsync(["-i", Stereo16Wav, .. codec, P(file)]);
            encoded[id] = P(file);
        }

        EncodedInputs = encoded;
        File.Copy(Stereo16Wav, WaveAlias);
        File.Copy(encoded[OutputFormatId.Aiff], AifAlias);

        // Attached cover art (a video stream flagged attached_pic) must not make audio look like video.
        var coverPng = P("cover.png");
        await TestTools.FfmpegAsync("-f", "lavfi", "-i", "color=c=red:s=64x64:d=1", "-frames:v", "1", "-c:v", "png", "-f", "image2", coverPng);
        await TestTools.FfmpegAsync(
            "-i", Stereo16Wav, "-i", coverPng, "-map", "0:a", "-map", "1:v", "-c:v", "copy", "-disposition:v", "attached_pic",
            "-c:a", "libmp3lame", "-id3v2_version", "3", CoverArtMp3);
        await TestTools.FfmpegAsync(
            "-i", Stereo16Wav, "-i", coverPng, "-map", "0:a", "-map", "1:v", "-c:v", "copy", "-disposition:v", "attached_pic",
            "-c:a", "flac", CoverArtFlac);

        // Ogg keeps tags on the stream rather than the container.
        await TestTools.FfmpegAsync("-i", Stereo16Wav, "-c:a", "libvorbis", OggWithStreamTags);

        await TestTools.FfmpegAsync(
            "-f", "lavfi", "-i", "testsrc=size=160x120:rate=10:duration=2",
            "-f", "lavfi", "-i", "sine=frequency=440:duration=2",
            "-c:v", "mpeg4", "-c:a", "aac", "-shortest", VideoMp4);

        await TestTools.FfmpegAsync(
            "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000:duration=2",
            "-f", "lavfi", "-i", "aevalsrc=0.3*sin(2*PI*880*t)|0.3*sin(2*PI*990*t):s=44100:d=2",
            "-map", "0:a", "-map", "1:a", "-c:a", "flac",
            "-metadata:s:a:0", "language=eng", "-metadata:s:a:0", "title=Main mix",
            "-metadata:s:a:1", "language=spa", "-metadata:s:a:1", "title=Commentary",
            MultiTrackMka);

        await TestTools.FfmpegAsync(
            "-f", "lavfi", "-i", "sine=frequency=500:sample_rate=8000:duration=3600",
            "-c:a", "flac", "-compression_level", "0", LongFlac);

        var random = new Random(1234);
        var bytes = new byte[64 * 1024];
        random.NextBytes(bytes);
        await File.WriteAllBytesAsync(RandomBytesMp3, bytes);
        await File.WriteAllTextAsync(TextAsWav, "This is a text file, not audio.\r\n");
        await File.WriteAllBytesAsync(EmptyFlac, []);
        var flac = await File.ReadAllBytesAsync(encoded[OutputFormatId.Flac]);
        await File.WriteAllBytesAsync(TruncatedFlac, flac[..Math.Min(flac.Length, 120)]);
        await TestTools.FfmpegAsync("-f", "lavfi", "-i", "color=c=green:s=32x32:d=1", "-frames:v", "1", "-c:v", "png", "-f", "image2", PngAsMp3);
    }

    public Task DisposeAsync()
    {
        TestTools.DeleteDirectory(Root);
        return Task.CompletedTask;
    }

    /// <summary>Copies a fixture into a fresh folder (optionally renamed) so a test can convert it in isolation.</summary>
    public string CopyToNewFolder(string fixture, string? newName = null)
    {
        var dir = NewWorkDirectory();
        var target = Path.Combine(dir, newName ?? Path.GetFileName(fixture));
        File.Copy(fixture, target);
        return target;
    }

    /// <summary>A fresh empty folder inside the fixture root (deleted with it).</summary>
    public string NewWorkDirectory()
    {
        var dir = Path.Combine(Root, "work", Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private string P(string name) => Path.Combine(Root, name);
}

[CollectionDefinition(Name)]
public sealed class FixtureCollection : ICollectionFixture<AudioFixtures>
{
    public const string Name = "Audio fixtures";
}
