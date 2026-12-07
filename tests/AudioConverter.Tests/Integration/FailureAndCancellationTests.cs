using System.Diagnostics;
using System.Security.Principal;
using AudioConverter.Core.Conversion;
using AudioConverter.Core.Formats;
using AudioConverter.Core.Media;
using AudioConverter.Core.Processes;
using AudioConverter.Tests.Support;

namespace AudioConverter.Tests.Integration;

[Collection(FixtureCollection.Name)]
public sealed class FailureAndCancellationTests(AudioFixtures fx)
{
    private readonly MediaInspector _inspector = TestTools.NewInspector();

    [Fact]
    public async Task CancelKillsFfmpegAndLeavesNoOutput()
    {
        var source = fx.CopyToNewFolder(fx.LongFlac, "Long.flac");
        var dir = Path.GetDirectoryName(source)!;
        var engine = TestTools.NewEngine();
        var pid = 0;
        engine.ProcessStarted = id => pid = id;
        var (plan, info) = await PlanAsync(source, OutputFormatId.Mp3);
        using var cts = new CancellationTokenSource();
        var progress = new SynchronousProgress(p =>
        {
            if (p.Fraction > 0.01)
            {
                cts.Cancel();
            }
        });

        var stopwatch = Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            engine.ConvertAsync(new ConversionRequest(info, plan, dir), progress, cts.Token));

        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(30), "Cancellation should be prompt.");
        Assert.NotEqual(0, pid);
        Assert.True(ProcessHasExited(pid), "FFmpeg must not keep running after cancellation.");
        Assert.Equal(["Long.flac"], Directory.GetFiles(dir).Select(Path.GetFileName));
    }

    [Fact]
    public async Task FfmpegFailureLeavesNoOutputAndExplains()
    {
        var source = fx.CopyToNewFolder(fx.Stereo16Wav, "Fail.wav");
        var dir = Path.GetDirectoryName(source)!;
        var engine = TestTools.NewEngine();
        engine.ArgumentsOverride = args => args.Select(a => a == "libmp3lame" ? "nonexistent_encoder" : a).ToList();
        var (plan, info) = await PlanAsync(source, OutputFormatId.Mp3);

        var ex = await Assert.ThrowsAsync<AudioConverterException>(() =>
            engine.ConvertAsync(new ConversionRequest(info, plan, dir), null, CancellationToken.None));

        Assert.Equal(ErrorKind.EncoderUnavailable, ex.Kind);
        Assert.Contains("nonexistent_encoder", ex.TechnicalDetails);
        Assert.Equal(["Fail.wav"], Directory.GetFiles(dir).Select(Path.GetFileName));
    }

    [Fact]
    public async Task GenericFfmpegFailureIsReportedAsConversionFailed()
    {
        var source = fx.CopyToNewFolder(fx.Stereo16Wav, "Fail2.wav");
        var dir = Path.GetDirectoryName(source)!;
        var engine = TestTools.NewEngine();
        engine.ArgumentsOverride = args => args.Select(a => a == "256k" ? "-5k" : a).ToList();
        var (plan, info) = await PlanAsync(source, OutputFormatId.Mp3);

        var ex = await Assert.ThrowsAsync<AudioConverterException>(() =>
            engine.ConvertAsync(new ConversionRequest(info, plan, dir), null, CancellationToken.None));

        Assert.Equal(ErrorKind.ConversionFailed, ex.Kind);
        ConversionTests.AssertNoTemporaryFiles(dir);
        Assert.Single(Directory.GetFiles(dir));
    }

    [Fact]
    public async Task UnwritableDestinationIsReported()
    {
        var source = fx.CopyToNewFolder(fx.Stereo16Wav, "Song.wav");
        var locked = fx.NewWorkDirectory();
        var sid = WindowsIdentity.GetCurrent().User!.Value;
        await Icacls(locked, "/deny", $"*{sid}:(OI)(CI)(W)");
        try
        {
            var (plan, info) = await PlanAsync(source, OutputFormatId.Flac);
            var ex = await Assert.ThrowsAsync<AudioConverterException>(() =>
                TestTools.NewEngine().ConvertAsync(new ConversionRequest(info, plan, locked), null, CancellationToken.None));

            Assert.Equal(ErrorKind.DestinationUnwritable, ex.Kind);
            Assert.Equal("Audio Converter cannot write to this folder. Choose another destination.", ex.UserMessage);
        }
        finally
        {
            await Icacls(locked, "/remove:d", $"*{sid}");
        }

        Assert.Empty(Directory.GetFiles(locked));
    }

    [Fact]
    public async Task MissingDestinationIsReported()
    {
        var source = fx.CopyToNewFolder(fx.Stereo16Wav);
        var (plan, info) = await PlanAsync(source, OutputFormatId.Mp3);
        var ex = await Assert.ThrowsAsync<AudioConverterException>(() =>
            TestTools.NewEngine().ConvertAsync(new ConversionRequest(info, plan, @"Q:\Disconnected Drive\Folder"), null, CancellationToken.None));
        Assert.Equal(ErrorKind.DestinationUnavailable, ex.Kind);
    }

    [Fact]
    public async Task SourceDeletedAfterInspectionIsReported()
    {
        var source = fx.CopyToNewFolder(fx.Stereo16Wav, "Gone.wav");
        var (plan, info) = await PlanAsync(source, OutputFormatId.Mp3);
        File.Delete(source);

        var ex = await Assert.ThrowsAsync<AudioConverterException>(() =>
            TestTools.NewEngine().ConvertAsync(new ConversionRequest(info, plan, Path.GetDirectoryName(source)!), null, CancellationToken.None));

        Assert.Equal(ErrorKind.FileMissing, ex.Kind);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(source)!));
    }

    [Fact]
    public async Task SourceChangedAfterInspectionIsReported()
    {
        var source = fx.CopyToNewFolder(fx.Stereo16Wav, "Changed.wav");
        var (plan, info) = await PlanAsync(source, OutputFormatId.Mp3);
        await File.AppendAllTextAsync(source, "extra");

        var ex = await Assert.ThrowsAsync<AudioConverterException>(() =>
            TestTools.NewEngine().ConvertAsync(new ConversionRequest(info, plan, Path.GetDirectoryName(source)!), null, CancellationToken.None));

        Assert.Equal(ErrorKind.FileChanged, ex.Kind);
    }

    [Fact]
    public async Task LockedSourceIsReportedAsUnreadable()
    {
        var source = fx.CopyToNewFolder(fx.Stereo16Wav, "Locked.wav");
        using (new FileStream(source, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var ex = await Assert.ThrowsAsync<AudioConverterException>(() => _inspector.InspectAsync(source, CancellationToken.None));
            Assert.Equal(ErrorKind.FileUnreadable, ex.Kind);
        }
    }

    [Fact]
    public async Task MissingFfmpegIsReportedAsToolsMissing()
    {
        var source = fx.CopyToNewFolder(fx.Stereo16Wav);
        var (plan, info) = await PlanAsync(source, OutputFormatId.Mp3);
        var engine = new ConversionEngine(new FfmpegTools(@"C:\nowhere\ffmpeg.exe", TestTools.Tools.FfprobePath), TestTools.Runner, AudioConverter.Core.Infrastructure.NullLog.Instance);

        var ex = await Assert.ThrowsAsync<AudioConverterException>(() =>
            engine.ConvertAsync(new ConversionRequest(info, plan, Path.GetDirectoryName(source)!), null, CancellationToken.None));

        Assert.Equal(ErrorKind.ToolsMissing, ex.Kind);
        ConversionTests.AssertNoTemporaryFiles(Path.GetDirectoryName(source)!);
    }

    [Fact]
    public async Task BlockedPlanIsNotStarted()
    {
        var source = fx.CopyToNewFolder(fx.Stereo16Wav);
        var (plan, info) = await PlanAsync(source, OutputFormatId.Aiff);
        plan = plan with { BlockingProblem = "too large" };

        var ex = await Assert.ThrowsAsync<AudioConverterException>(() =>
            TestTools.NewEngine().ConvertAsync(new ConversionRequest(info, plan, Path.GetDirectoryName(source)!), null, CancellationToken.None));

        Assert.Equal(ErrorKind.TooLargeForFormat, ex.Kind);
    }

    [Fact]
    public void MapsDiskAndPathErrors()
    {
        Assert.Equal(ErrorKind.DiskFull, ConversionEngine.MapIOException(new IOException("full", unchecked((int)0x80070070)), ErrorKind.SaveFailed));
        Assert.Equal(ErrorKind.DestinationUnavailable, ConversionEngine.MapIOException(new IOException("gone", unchecked((int)0x80070035)), ErrorKind.SaveFailed));
        Assert.Equal(ErrorKind.DestinationUnwritable, ConversionEngine.MapIOException(new UnauthorizedAccessException(), ErrorKind.SaveFailed));
        Assert.Equal(ErrorKind.PathTooLong, ConversionEngine.MapIOException(new PathTooLongException(), ErrorKind.SaveFailed));
        Assert.Equal(ErrorKind.DiskFull, ConversionEngine.ClassifyFfmpegFailure("av_interleaved_write_frame(): No space left on device", @"C:\Windows\notepad.exe", @"C:\"));
    }

    [Fact]
    public async Task ProcessRunnerTimeoutKillsProcess()
    {
        var pid = 0;
        var request = new ProcessRequest(TestTools.Tools.FfmpegPath,
            ["-hide_banner", "-nostdin", "-re", "-f", "lavfi", "-i", "sine=d=60", "-f", "null", "-"])
        {
            Timeout = TimeSpan.FromSeconds(1),
            OnStarted = id => pid = id,
        };

        await Assert.ThrowsAsync<TimeoutException>(() => TestTools.Runner.RunAsync(request, CancellationToken.None));
        Assert.True(ProcessHasExited(pid));
    }

    private static bool ProcessHasExited(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return p.HasExited;
        }
        catch (ArgumentException)
        {
            return true;
        }
    }

    private static Task Icacls(string path, params string[] args) =>
        TestTools.Runner.RunAsync(new ProcessRequest(Path.Combine(Environment.SystemDirectory, "icacls.exe"), [path, .. args]), CancellationToken.None)
            .ContinueWith(t => Assert.Equal(0, t.Result.ExitCode));

    private async Task<(ConversionPlan Plan, MediaInfo Info)> PlanAsync(string source, OutputFormatId id)
    {
        var info = await _inspector.InspectAsync(source, CancellationToken.None);
        var caps = await TestTools.NewCapabilities().GetAsync(CancellationToken.None);
        return (ConversionPlanner.Plan(info, info.AudioStreams[0], FormatCatalog.Get(id), caps), info);
    }
}
