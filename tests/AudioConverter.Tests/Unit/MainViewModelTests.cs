using AudioConverter.Core.Conversion;
using AudioConverter.Core.Formats;
using AudioConverter.Core.Infrastructure;
using AudioConverter.Core.Media;
using AudioConverter.Core.Presentation;
using AudioConverter.Tests.Support;

namespace AudioConverter.Tests.Unit;

public sealed class MainViewModelTests : IDisposable
{
    private readonly string _dir = TestTools.NewTempDirectory();
    private readonly FakeInspector _inspector = new();
    private readonly FakeEngine _engine = new();
    private readonly InMemorySettingsStore _settings = new();

    public void Dispose() => TestTools.DeleteDirectory(_dir);

    [Fact]
    public async Task StartsIdleWithMp3AndConvertDisabled()
    {
        var vm = await CreateAsync();
        Assert.Equal(AppState.Idle, vm.State);
        Assert.Equal(OutputFormatId.Mp3, vm.SelectedFormat.Format.Id);
        Assert.False(vm.CanConvert);
        Assert.False(vm.ConvertCommand.CanExecute(null));
    }

    [Fact]
    public async Task ValidFileBecomesReadyWithPreviewInSourceFolder()
    {
        var vm = await CreateAsync();
        var file = CreateFile("My Song.wav");

        await vm.SelectInputAsync([file]);

        Assert.Equal(AppState.Ready, vm.State);
        Assert.True(vm.CanConvert);
        Assert.Equal(_dir, vm.DestinationFolder);
        Assert.Equal("My Song (mp3).mp3", vm.ProposedFileName);
        Assert.Contains(vm.InputDetails, d => d.Label == "Sample rate" && d.Value == "44.1 kHz");
        Assert.False(vm.ShowTrackSelector);
    }

    [Fact]
    public async Task PreviewReflectsCollisions()
    {
        var vm = await CreateAsync();
        var file = CreateFile("My Song.wav");
        File.WriteAllText(Path.Combine(_dir, "My Song (mp3).mp3"), "x");

        await vm.SelectInputAsync([file]);

        Assert.Equal("My Song (2) (mp3).mp3", vm.ProposedFileName);
    }

    [Fact]
    public async Task MultipleFilesAreRejectedWithoutPickingOne()
    {
        var vm = await CreateAsync();
        await vm.SelectInputAsync([CreateFile("a.wav"), CreateFile("b.wav")]);

        Assert.Equal(AppState.InputError, vm.State);
        Assert.Contains("one audio file at a time", vm.StatusMessage);
        Assert.Null(vm.InputFileName);
        Assert.Equal(0, _inspector.Calls);
    }

    [Fact]
    public async Task FoldersAreRejected()
    {
        var vm = await CreateAsync();
        await vm.SelectInputAsync([_dir]);

        Assert.Equal(AppState.InputError, vm.State);
        Assert.Contains("Folders", vm.StatusMessage);
        Assert.Equal(0, _inspector.Calls);
    }

    [Fact]
    public async Task StaleProbeResultCannotOverwriteNewerSelection()
    {
        var vm = await CreateAsync();
        var first = CreateFile("first.wav");
        var second = CreateFile("second.wav");
        _inspector.Hold(first);
        _inspector.Hold(second);

        var firstTask = vm.SelectInputAsync([first]);
        Assert.Equal(AppState.Inspecting, vm.State);
        var secondTask = vm.SelectInputAsync([second]);

        _inspector.Release(second);
        await secondTask;
        _inspector.Release(first); // Completes late; its token was canceled, and its result must be ignored.
        await firstTask;

        Assert.Equal("second.wav", vm.InputFileName);
        Assert.Equal("second (mp3).mp3", vm.ProposedFileName);
        Assert.Equal(AppState.Ready, vm.State);
    }

    [Fact]
    public async Task InspectionErrorIsShownAndAppStaysUsable()
    {
        var vm = await CreateAsync();
        var bad = CreateFile("bad.mp3");
        _inspector.Fail(bad, new AudioConverterException(ErrorKind.NotAudio, "ffprobe: Invalid data"));

        await vm.SelectInputAsync([bad]);
        Assert.Equal(AppState.InputError, vm.State);
        Assert.Equal(ErrorMessages.For(ErrorKind.NotAudio), vm.StatusMessage);
        Assert.Equal("ffprobe: Invalid data", vm.ErrorDetails);
        Assert.False(vm.CanConvert);

        await vm.SelectInputAsync([CreateFile("good.wav")]);
        Assert.Equal(AppState.Ready, vm.State);
        Assert.Null(vm.ErrorDetails);
    }

    [Fact]
    public async Task DestinationResetsToSourceFolderForEachNewInput()
    {
        var vm = await CreateAsync();
        var other = Directory.CreateDirectory(Path.Combine(_dir, "elsewhere")).FullName;
        await vm.SelectInputAsync([CreateFile("one.wav")]);
        vm.SetDestinationFolder(other);
        Assert.True(vm.IsCustomDestination);
        Assert.Equal(other, vm.DestinationFolder);

        await vm.SelectInputAsync([CreateFile("two.wav")]);

        Assert.False(vm.IsCustomDestination);
        Assert.Equal(_dir, vm.DestinationFolder);
    }

    [Fact]
    public async Task MissingDestinationDisablesConvert()
    {
        var vm = await CreateAsync();
        await vm.SelectInputAsync([CreateFile("one.wav")]);
        vm.SetDestinationFolder(Path.Combine(_dir, "does-not-exist"));

        Assert.Equal(AppState.NotReady, vm.State);
        Assert.False(vm.CanConvert);
        Assert.Equal(ErrorMessages.For(ErrorKind.DestinationUnavailable), vm.PlanProblem);
    }

    [Fact]
    public async Task SuccessfulConversionShowsResultAndAllowsAnotherFormat()
    {
        var vm = await CreateAsync();
        await vm.SelectInputAsync([CreateFile("song.wav")]);

        await vm.ConvertAsync();

        Assert.Equal(AppState.Succeeded, vm.State);
        Assert.Equal(Path.Combine(_dir, "song (mp3).mp3"), vm.OutputPath);
        Assert.True(vm.OpenOutputCommand.CanExecute(null));
        Assert.True(vm.CanConvert);
        Assert.Equal("song (2) (mp3).mp3", vm.ProposedFileName); // The new file now occupies the first name.

        vm.SelectedFormat = vm.Formats.First(f => f.Format.Id == OutputFormatId.Flac);
        Assert.Equal("song (flac).flac", vm.ProposedFileName);
        Assert.True(vm.CanConvert);
    }

    [Fact]
    public async Task FailedConversionIsRecoverable()
    {
        var vm = await CreateAsync();
        await vm.SelectInputAsync([CreateFile("song.wav")]);
        _engine.NextError = new AudioConverterException(ErrorKind.DestinationUnwritable, "Access denied");

        await vm.ConvertAsync();

        Assert.Equal(AppState.Failed, vm.State);
        Assert.Equal(ErrorMessages.For(ErrorKind.DestinationUnwritable), vm.StatusMessage);
        Assert.True(vm.HasErrorDetails);
        Assert.False(vm.IsBusy);
        Assert.True(vm.CanConvert);

        await vm.ConvertAsync();
        Assert.Equal(AppState.Succeeded, vm.State);
        Assert.False(vm.HasErrorDetails); // Stale error cleared by the new operation.
    }

    [Fact]
    public async Task CancelStopsConversionAndReportsCanceled()
    {
        var vm = await CreateAsync();
        await vm.SelectInputAsync([CreateFile("song.wav")]);
        _engine.BlockUntilCanceled = true;

        var convert = vm.ConvertAsync();
        await _engine.Started.Task;
        Assert.Equal(AppState.Converting, vm.State);
        Assert.True(vm.CancelCommand.CanExecute(null));
        Assert.False(vm.CanChangeInput);

        await vm.SelectInputAsync([CreateFile("ignored.wav")]); // Ignored while converting.
        Assert.Equal("song.wav", vm.InputFileName);

        await vm.CancelConversionAsync();
        await convert;

        Assert.Equal(AppState.Canceled, vm.State);
        Assert.False(vm.IsBusy);
        Assert.Null(vm.OutputPath);
        Assert.True(vm.CanConvert);
    }

    [Fact]
    public async Task ProgressIsReported()
    {
        var vm = await CreateAsync();
        await vm.SelectInputAsync([CreateFile("song.wav")]);
        _engine.BlockUntilCanceled = true;
        _engine.ProgressToReport = new ConversionProgress(ConversionPhase.Encoding, TimeSpan.FromSeconds(5), 0.5, 10);

        var convert = vm.ConvertAsync();
        await _engine.Started.Task;
        await Task.Delay(100); // Progress<T> posts asynchronously.

        Assert.True(vm.ShowProgress);
        Assert.False(vm.IsProgressIndeterminate);
        Assert.Equal(50, vm.ProgressPercent);

        await vm.CancelConversionAsync();
        await convert;
    }

    [Fact]
    public async Task MultipleTracksShowSelector()
    {
        var vm = await CreateAsync();
        var file = CreateFile("multi.mka");
        _inspector.StreamsFor[file] =
        [
            FakeInspector.Stream(0, 0, 1, isDefault: true),
            FakeInspector.Stream(1, 1, 2),
        ];

        await vm.SelectInputAsync([file]);

        Assert.True(vm.ShowTrackSelector);
        Assert.Equal(2, vm.Tracks.Count);
        Assert.Equal(0, vm.SelectedTrack!.Stream.StreamIndex);
        vm.SelectedTrack = vm.Tracks[1];
        Assert.Contains(vm.InputDetails, d => d.Label == "Channels" && d.Value == "Stereo");
    }

    [Fact]
    public async Task RemembersOutputFormat()
    {
        var vm = await CreateAsync();
        vm.SelectedFormat = vm.Formats.First(f => f.Format.Id == OutputFormatId.Opus);

        var again = await CreateAsync();
        Assert.Equal(OutputFormatId.Opus, again.SelectedFormat.Format.Id);
    }

    [Fact]
    public async Task UnavailableEngineIsReported()
    {
        var vm = new MainViewModel(_inspector, _engine, new FakeCapabilities(broken: true), new FakeShell(), _settings, NullLog.Instance);
        await vm.InitializeAsync();

        Assert.Equal(AppState.EngineError, vm.State);
        Assert.Equal(ErrorMessages.For(ErrorKind.ToolsMissing), vm.StatusMessage);
        Assert.All(vm.Formats, f => Assert.False(f.IsAvailable));
        Assert.False(vm.CanChangeInput);
    }

    private async Task<MainViewModel> CreateAsync()
    {
        var vm = new MainViewModel(_inspector, _engine, new FakeCapabilities(), new FakeShell(), _settings, NullLog.Instance);
        await vm.InitializeAsync();
        return vm;
    }

    private string CreateFile(string name)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, "audio");
        return path;
    }

    private sealed class FakeInspector : IMediaInspector
    {
        private readonly Dictionary<string, TaskCompletionSource> _holds = new();
        private readonly Dictionary<string, Exception> _failures = new();

        public Dictionary<string, IReadOnlyList<AudioStreamInfo>> StreamsFor { get; } = new();

        public int Calls { get; private set; }

        public void Hold(string path) => _holds[path] = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Release(string path) => _holds[path].TrySetResult();

        public void Fail(string path, Exception ex) => _failures[path] = ex;

        public async Task<MediaInfo> InspectAsync(string path, CancellationToken cancellationToken)
        {
            Calls++;
            if (_holds.TryGetValue(path, out var hold))
            {
                await hold.Task; // Deliberately ignores cancellation to simulate a late result.
            }

            if (_failures.TryGetValue(path, out var ex))
            {
                throw ex;
            }

            var streams = StreamsFor.GetValueOrDefault(path) ?? [Stream(0, 0, 2)];
            return new MediaInfo
            {
                Path = path,
                FileSize = 5,
                LastWriteTimeUtc = File.GetLastWriteTimeUtc(path),
                FormatName = "wav",
                FormatLongName = "WAV / WAVE (Waveform Audio)",
                Duration = TimeSpan.FromSeconds(10),
                AudioStreams = streams,
            };
        }

        public static AudioStreamInfo Stream(int index, int ordinal, int channels, bool isDefault = false) => new()
        {
            StreamIndex = index,
            AudioOrdinal = ordinal,
            CodecName = "pcm_s16le",
            SampleRate = 44100,
            Channels = channels,
            ChannelLayout = channels == 1 ? "mono" : "stereo",
            Duration = TimeSpan.FromSeconds(10),
            IsDefault = isDefault,
        };
    }

    private sealed class FakeEngine : IConversionEngine
    {
        public Exception? NextError { get; set; }

        public bool BlockUntilCanceled { get; set; }

        public ConversionProgress? ProgressToReport { get; set; }

        public TaskCompletionSource Started { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<ConversionResult> ConvertAsync(ConversionRequest request, IProgress<ConversionProgress>? progress, CancellationToken cancellationToken)
        {
            Started.TrySetResult();
            if (ProgressToReport is { } p)
            {
                progress?.Report(p);
            }

            if (BlockUntilCanceled)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            if (NextError is { } error)
            {
                NextError = null;
                throw error;
            }

            var stem = OutputNaming.GetStem(request.Source.Path);
            var temp = Path.Combine(request.DestinationFolder, ".fake.partial");
            await File.WriteAllTextAsync(temp, "converted", cancellationToken);
            var final = OutputNaming.CommitWithoutOverwrite(temp, request.DestinationFolder, stem, request.Plan.Format, request.Source.Path);
            return new ConversionResult(final, TimeSpan.FromSeconds(1));
        }
    }

    private sealed class FakeCapabilities(bool broken = false) : ICapabilityProvider
    {
        public Task<CapabilitySet> GetAsync(CancellationToken cancellationToken) => Task.FromResult(
            broken
                ? new CapabilitySet(new Dictionary<string, EncoderCapabilities>(), new HashSet<string>(), CapabilitySet.AllowAll().LayoutChannelCounts, "ffmpeg.exe missing")
                : CapabilitySet.AllowAll());
    }

    private sealed class FakeShell : IShellService
    {
        public void OpenFile(string path) { }

        public void ShowInFolder(string path) { }

        public void OpenFolder(string path) { }
    }
}
