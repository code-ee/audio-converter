using AudioConverter.Core.Formats;
using AudioConverter.Tests.Support;

namespace AudioConverter.Tests.Unit;

public sealed class OutputNamingTests : IDisposable
{
    private readonly string _dir = TestTools.NewTempDirectory();

    public void Dispose() => TestTools.DeleteDirectory(_dir);

    [Theory]
    [InlineData("My Song.wav", OutputFormatId.Mp3, "My Song (mp3).mp3")]
    [InlineData("Voice Recording.mp3", OutputFormatId.Flac, "Voice Recording (flac).flac")]
    [InlineData("Track.final.v2.flac", OutputFormatId.M4a, "Track.final.v2 (m4a).m4a")]
    [InlineData("Piano.aif", OutputFormatId.Wav, "Piano (wav).wav")]
    [InlineData("Song (live) [2019].ogg", OutputFormatId.Opus, "Song (live) [2019] (opus).opus")]
    [InlineData("  Spaced  out  .wave", OutputFormatId.Aiff, "  Spaced  out   (aiff).aiff")]
    [InlineData("Ünïcødé – 日本語 🎵.flac", OutputFormatId.Ogg, "Ünïcødé – 日本語 🎵 (ogg).ogg")]
    [InlineData("it's & 100% ^caret; a,b=c !.wma", OutputFormatId.Aac, "it's & 100% ^caret; a,b=c ! (aac).aac")]
    [InlineData("song.mp3", OutputFormatId.Mp3, "song (mp3).mp3")]
    [InlineData("noext", OutputFormatId.Wma, "noext (wma).wma")]
    public void BuildsExactName(string source, OutputFormatId format, string expected)
    {
        var stem = OutputNaming.GetStem(Path.Combine(_dir, source));
        Assert.Equal(expected, OutputNaming.BuildFileName(stem, FormatCatalog.Get(format)));
    }

    [Fact]
    public void CounterGoesBeforeTheFormatToken()
    {
        var mp3 = FormatCatalog.Get(OutputFormatId.Mp3);
        Assert.Equal("My Song (2) (mp3).mp3", OutputNaming.BuildFileName("My Song", mp3, 2));
        Assert.Equal("My Song (3) (mp3).mp3", OutputNaming.BuildFileName("My Song", mp3, 3));
    }

    [Fact]
    public void FindAvailablePathSkipsExistingFilesAndFolders()
    {
        var mp3 = FormatCatalog.Get(OutputFormatId.Mp3);
        File.WriteAllText(Path.Combine(_dir, "My Song (mp3).mp3"), "existing");
        Directory.CreateDirectory(Path.Combine(_dir, "My Song (2) (mp3).mp3"));

        var path = OutputNaming.FindAvailablePath(_dir, "My Song", mp3, Path.Combine(_dir, "My Song.wav"));

        Assert.Equal(Path.Combine(_dir, "My Song (3) (mp3).mp3"), path);
    }

    [Fact]
    public void CommitNeverOverwritesAFileCreatedAfterThePreview()
    {
        var mp3 = FormatCatalog.Get(OutputFormatId.Mp3);
        var preview = OutputNaming.FindAvailablePath(_dir, "Race", mp3);
        Assert.EndsWith("Race (mp3).mp3", preview);

        // Another process creates the previewed name before the conversion finishes.
        File.WriteAllText(preview, "someone else's file");
        var temp = Path.Combine(_dir, ".audioconverter-test.partial.mp3");
        File.WriteAllText(temp, "converted");

        var final = OutputNaming.CommitWithoutOverwrite(temp, _dir, "Race", mp3, null);

        Assert.Equal(Path.Combine(_dir, "Race (2) (mp3).mp3"), final);
        Assert.Equal("someone else's file", File.ReadAllText(preview));
        Assert.Equal("converted", File.ReadAllText(final));
        Assert.False(File.Exists(temp));
    }

    [Fact]
    public void SameFormatOutputNeverTargetsTheSource()
    {
        var mp3 = FormatCatalog.Get(OutputFormatId.Mp3);
        var source = Path.Combine(_dir, "X (mp3).mp3");
        File.WriteAllText(source, "source");

        // Stem "X (mp3)" → "X (mp3) (mp3).mp3", a different file.
        var path = OutputNaming.FindAvailablePath(_dir, OutputNaming.GetStem(source), mp3, source);

        Assert.Equal(Path.Combine(_dir, "X (mp3) (mp3).mp3"), path);
    }

    [Fact]
    public void RejectsOverlongNames()
    {
        var name = new string('a', 250) + " (flac).flac";
        Assert.NotNull(OutputNaming.ValidateFileName(name));
        Assert.Null(OutputNaming.ValidateFileName("short (flac).flac"));
    }
}
