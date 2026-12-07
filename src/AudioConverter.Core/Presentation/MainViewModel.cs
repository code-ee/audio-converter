using System.Collections.ObjectModel;
using AudioConverter.Core.Conversion;
using AudioConverter.Core.Formats;
using AudioConverter.Core.Infrastructure;
using AudioConverter.Core.Media;

namespace AudioConverter.Core.Presentation;

public interface IShellService
{
    void OpenFile(string path);

    void ShowInFolder(string path);

    void OpenFolder(string path);
}

/// <summary>
/// GUI state for the single-window workflow. UI-framework independent so it can be unit tested; all members are
/// expected to be called on the UI thread (await continuations return there via the captured context).
/// </summary>
public sealed class MainViewModel : ObservableObject
{
    private readonly IMediaInspector _inspector;
    private readonly IConversionEngine _engine;
    private readonly ICapabilityProvider _capabilityProvider;
    private readonly IShellService _shell;
    private readonly ISettingsStore _settings;
    private readonly IAppLog _log;

    private CapabilitySet? _capabilities;
    private MediaInfo? _media;
    private ConversionPlan? _plan;
    private CancellationTokenSource? _inspectionCts;
    private CancellationTokenSource? _conversionCts;
    private TaskCompletionSource _idle = CompletedSource();
    private int _selectionVersion;
    private int _conversionVersion;

    private AppState _state = AppState.Starting;
    private IReadOnlyList<FormatOption> _formats;
    private FormatOption _selectedFormat;
    private TrackOption? _selectedTrack;
    private string? _inputPath;
    private string? _inputFileName;
    private IReadOnlyList<DetailItem> _inputDetails = [];
    private string? _destinationFolder;
    private bool _isCustomDestination;
    private string? _proposedFileName;
    private string? _proposedPath;
    private string? _planSummary;
    private IReadOnlyList<string> _planNotes = [];
    private string? _qualityNote;
    private string? _planProblem;
    private string _statusTitle = "Starting";
    private string _statusMessage = "Checking the conversion engine…";
    private StatusSeverity _statusSeverity = StatusSeverity.Busy;
    private string? _errorDetails;
    private bool _showProgress;
    private bool _isProgressIndeterminate = true;
    private double _progressPercent;
    private string? _progressText;
    private string? _outputPath;
    private string? _actionMessage;

    public MainViewModel(
        IMediaInspector inspector,
        IConversionEngine engine,
        ICapabilityProvider capabilityProvider,
        IShellService shell,
        ISettingsStore settings,
        IAppLog log)
    {
        _inspector = inspector;
        _engine = engine;
        _capabilityProvider = capabilityProvider;
        _shell = shell;
        _settings = settings;
        _log = log;

        _formats = FormatCatalog.All.Select(f => new FormatOption(f, true)).ToList();
        var remembered = FormatCatalog.TryParse(settings.Load().LastOutputFormat) ?? FormatCatalog.Default;
        _selectedFormat = _formats.First(f => f.Format.Id == remembered.Id);

        ConvertCommand = new AsyncRelayCommand(ConvertAsync, () => CanConvert);
        CancelCommand = new AsyncRelayCommand(CancelConversionAsync, () => State == AppState.Converting);
        OpenOutputCommand = new RelayCommand(() => RunShellAction(() => _shell.OpenFile(OutputPath!)), () => HasOutput);
        ShowOutputInFolderCommand = new RelayCommand(() => RunShellAction(() => _shell.ShowInFolder(OutputPath!)), () => HasOutput);
        UseSourceFolderCommand = new RelayCommand(UseSourceFolder, () => IsCustomDestination && !IsBusy);
        OpenLogFolderCommand = new RelayCommand(
            () => RunShellAction(() => _shell.OpenFolder(Path.GetDirectoryName(_log.LogFilePath!)!)),
            () => _log.LogFilePath is not null);
    }

    // ---- Commands -------------------------------------------------------------------------------------------------

    public AsyncRelayCommand ConvertCommand { get; }

    public AsyncRelayCommand CancelCommand { get; }

    public RelayCommand OpenOutputCommand { get; }

    public RelayCommand ShowOutputInFolderCommand { get; }

    public RelayCommand UseSourceFolderCommand { get; }

    public RelayCommand OpenLogFolderCommand { get; }

    // ---- State ----------------------------------------------------------------------------------------------------

    public AppState State
    {
        get => _state;
        private set
        {
            if (Set(ref _state, value))
            {
                OnPropertyChanged(nameof(IsBusy));
                OnPropertyChanged(nameof(CanChangeInput));
                OnPropertyChanged(nameof(CanEditOptions));
                OnPropertyChanged(nameof(IsInspecting));
                OnPropertyChanged(nameof(IsConverting));
                RefreshCommands();
            }
        }
    }

    public bool IsBusy => State is AppState.Converting or AppState.Canceling;

    public bool IsConverting => IsBusy;

    public bool IsInspecting => State == AppState.Inspecting;

    public bool CanChangeInput => !IsBusy && State != AppState.Starting && State != AppState.EngineError;

    public bool CanEditOptions => !IsBusy && HasInput;

    public bool CanConvert =>
        !IsBusy
        && State is AppState.Ready or AppState.Succeeded or AppState.Failed or AppState.Canceled
        && _capabilities is { LoadError: null }
        && _media is not null
        && _plan is not null
        && PlanProblem is null
        && SelectedFormat.IsAvailable;

    // ---- Input ----------------------------------------------------------------------------------------------------

    public string? InputPath { get => _inputPath; private set => Set(ref _inputPath, value); }

    public string? InputFileName
    {
        get => _inputFileName;
        private set
        {
            if (Set(ref _inputFileName, value))
            {
                OnPropertyChanged(nameof(HasInputName));
            }
        }
    }

    public bool HasInputName => InputFileName is not null;

    public bool HasInput => _media is not null;

    public IReadOnlyList<DetailItem> InputDetails { get => _inputDetails; private set => Set(ref _inputDetails, value); }

    public ObservableCollection<TrackOption> Tracks { get; } = [];

    public bool ShowTrackSelector => Tracks.Count > 1;

    public TrackOption? SelectedTrack
    {
        get => _selectedTrack;
        set
        {
            if (value is null || IsBusy)
            {
                return;
            }

            if (Set(ref _selectedTrack, value))
            {
                UpdateInputDetails();
                RefreshPreview();
            }
        }
    }

    // ---- Output options -------------------------------------------------------------------------------------------

    public IReadOnlyList<FormatOption> Formats { get => _formats; private set => Set(ref _formats, value); }

    public FormatOption SelectedFormat
    {
        get => _selectedFormat;
        set
        {
            if (value is null || IsBusy)
            {
                return;
            }

            if (Set(ref _selectedFormat, value))
            {
                _settings.Save(_settings.Load() with { LastOutputFormat = value.Format.Id.ToString() });
                RefreshPreview();
            }
        }
    }

    public string? DestinationFolder { get => _destinationFolder; private set => Set(ref _destinationFolder, value); }

    public bool IsCustomDestination
    {
        get => _isCustomDestination;
        private set
        {
            if (Set(ref _isCustomDestination, value))
            {
                RefreshCommands();
            }
        }
    }

    public string? ProposedFileName { get => _proposedFileName; private set => Set(ref _proposedFileName, value); }

    public string? ProposedPath { get => _proposedPath; private set => Set(ref _proposedPath, value); }

    public string? PlanSummary { get => _planSummary; private set => Set(ref _planSummary, value); }

    public IReadOnlyList<string> PlanNotes
    {
        get => _planNotes;
        private set
        {
            if (Set(ref _planNotes, value))
            {
                OnPropertyChanged(nameof(HasPlanNotes));
            }
        }
    }

    public bool HasPlanNotes => PlanNotes.Count > 0;

    public string? QualityNote { get => _qualityNote; private set => Set(ref _qualityNote, value); }

    /// <summary>Why Convert is unavailable for the current selection, or null.</summary>
    public string? PlanProblem { get => _planProblem; private set => Set(ref _planProblem, value); }

    // ---- Status ---------------------------------------------------------------------------------------------------

    public string StatusTitle { get => _statusTitle; private set => Set(ref _statusTitle, value); }

    public string StatusMessage { get => _statusMessage; private set => Set(ref _statusMessage, value); }

    public StatusSeverity StatusSeverity { get => _statusSeverity; private set => Set(ref _statusSeverity, value); }

    public string? ErrorDetails
    {
        get => _errorDetails;
        private set
        {
            if (Set(ref _errorDetails, value))
            {
                OnPropertyChanged(nameof(HasErrorDetails));
            }
        }
    }

    public bool HasErrorDetails => !string.IsNullOrWhiteSpace(ErrorDetails);

    public bool ShowProgress { get => _showProgress; private set => Set(ref _showProgress, value); }

    public bool IsProgressIndeterminate { get => _isProgressIndeterminate; private set => Set(ref _isProgressIndeterminate, value); }

    public double ProgressPercent { get => _progressPercent; private set => Set(ref _progressPercent, value); }

    public string? ProgressText { get => _progressText; private set => Set(ref _progressText, value); }

    public string? OutputPath
    {
        get => _outputPath;
        private set
        {
            if (Set(ref _outputPath, value))
            {
                OnPropertyChanged(nameof(HasOutput));
                OnPropertyChanged(nameof(OutputFileName));
                OnPropertyChanged(nameof(OutputFolder));
                RefreshCommands();
            }
        }
    }

    public bool HasOutput => OutputPath is not null;

    public string? OutputFileName => OutputPath is null ? null : Path.GetFileName(OutputPath);

    public string? OutputFolder => OutputPath is null ? null : Path.GetDirectoryName(OutputPath);

    /// <summary>Feedback from Open file / Show in folder (e.g. the file was moved), or null.</summary>
    public string? ActionMessage { get => _actionMessage; private set => Set(ref _actionMessage, value); }

    // ---- Operations -----------------------------------------------------------------------------------------------

    public async Task InitializeAsync()
    {
        var caps = await _capabilityProvider.GetAsync(CancellationToken.None);
        _capabilities = caps;
        Formats = FormatCatalog.All.Select(f => new FormatOption(f, caps.IsAvailable(f))).ToList();
        var preferred = Formats.First(f => f.Format.Id == _selectedFormat.Format.Id);
        _selectedFormat = preferred.IsAvailable ? preferred : Formats.FirstOrDefault(f => f.IsAvailable) ?? preferred;
        OnPropertyChanged(nameof(SelectedFormat));

        if (caps.LoadError is not null)
        {
            State = AppState.EngineError;
            SetStatus("Conversion engine unavailable", ErrorMessages.For(ErrorKind.ToolsMissing), StatusSeverity.Error, caps.LoadError);
            return;
        }

        if (State == AppState.Starting)
        {
            State = AppState.Idle;
            SetStatus("Ready for a file", "Drop an audio file here, or choose one to get started.", StatusSeverity.Neutral);
        }
        else
        {
            RefreshPreview();
        }
    }

    /// <summary>Entry point for both drag-and-drop and the file picker.</summary>
    public async Task SelectInputAsync(IReadOnlyList<string> paths)
    {
        if (!CanChangeInput)
        {
            return;
        }

        _inspectionCts?.Cancel();
        var version = ++_selectionVersion;
        ClearInput();
        ClearOutcome();

        if (paths.Count != 1)
        {
            RejectSelection(paths.Count == 0
                ? "Nothing was selected. Choose a single audio file."
                : "Audio Converter accepts one audio file at a time. Drop or choose a single audio file.");
            return;
        }

        var path = paths[0];
        if (Directory.Exists(path))
        {
            RejectSelection("Folders can't be converted. This version accepts one audio file at a time. Choose a single audio file.");
            return;
        }

        InputPath = path;
        InputFileName = Path.GetFileName(path);
        State = AppState.Inspecting;
        SetStatus("Inspecting", $"Checking “{InputFileName}”…", StatusSeverity.Busy);
        ShowProgress = true;
        IsProgressIndeterminate = true;
        ProgressText = null;

        using var cts = new CancellationTokenSource();
        _inspectionCts = cts;
        try
        {
            var media = await _inspector.InspectAsync(path, cts.Token);
            if (version != _selectionVersion)
            {
                return; // A newer selection replaced this one; discard the stale result.
            }

            ApplyMedia(media);
        }
        catch (OperationCanceledException) when (version != _selectionVersion)
        {
            // Superseded by a newer selection.
        }
        catch (Exception ex) when (version == _selectionVersion)
        {
            _log.Error($"Inspection of '{path}' failed.", ex);
            var (message, details) = Describe(ex);
            State = AppState.InputError;
            SetStatus("Can't use this file", message, StatusSeverity.Error, details);
        }
        catch (Exception ex)
        {
            _log.Warn($"Ignoring failure of superseded inspection of '{path}': {ex.Message}");
        }
        finally
        {
            if (ReferenceEquals(_inspectionCts, cts))
            {
                _inspectionCts = null;
            }

            if (version == _selectionVersion)
            {
                ShowProgress = false;
            }
        }
    }

    public void SetDestinationFolder(string folder)
    {
        if (IsBusy || _media is null)
        {
            return;
        }

        DestinationFolder = folder;
        IsCustomDestination = !string.Equals(
            Path.GetFullPath(folder).TrimEnd('\\'),
            Path.GetDirectoryName(_media.Path)?.TrimEnd('\\'),
            StringComparison.OrdinalIgnoreCase);
        RefreshPreview();
    }

    /// <summary>Recomputes the plan and the proposed name (e.g. after the window regains focus).</summary>
    public void RefreshPreview()
    {
        if (IsBusy || _media is null || SelectedTrack is null)
        {
            RefreshCommands();
            return;
        }

        var format = SelectedFormat.Format;
        _plan = ConversionPlanner.Plan(_media, SelectedTrack.Stream, format, _capabilities ?? CapabilitySet.AllowAll());
        PlanSummary = _plan.Summary;
        PlanNotes = _plan.ChangeNotes;
        QualityNote = _plan.QualityNote;

        string? problem = null;
        if (!SelectedFormat.IsAvailable)
        {
            problem = ErrorMessages.For(ErrorKind.EncoderUnavailable);
        }
        else if (_plan.BlockingProblem is not null)
        {
            problem = _plan.BlockingProblem;
        }

        var stem = OutputNaming.GetStem(_media.Path);
        ProposedFileName = OutputNaming.BuildFileName(stem, format);
        ProposedPath = null;
        if (string.IsNullOrEmpty(DestinationFolder) || !Directory.Exists(DestinationFolder))
        {
            problem ??= ErrorMessages.For(ErrorKind.DestinationUnavailable);
        }
        else
        {
            try
            {
                ProposedPath = OutputNaming.FindAvailablePath(DestinationFolder, stem, format, _media.Path);
                ProposedFileName = Path.GetFileName(ProposedPath);
                problem ??= OutputNaming.ValidateFileName(ProposedFileName);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                problem ??= ErrorMessages.For(ErrorKind.PathTooLong);
                _log.Warn($"Could not compute output path in '{DestinationFolder}': {ex.Message}");
            }
        }

        PlanProblem = problem;
        if (State is AppState.Ready or AppState.NotReady or AppState.Inspecting)
        {
            State = problem is null ? AppState.Ready : AppState.NotReady;
            if (problem is null)
            {
                SetStatus("Ready to convert", $"Click Convert to save “{ProposedFileName}”.", StatusSeverity.Neutral);
            }
            else
            {
                SetStatus("Can't convert yet", problem, StatusSeverity.Warning);
            }
        }

        RefreshCommands();
    }

    public async Task ConvertAsync()
    {
        RefreshPreview(); // Recheck the destination and name right before starting.
        if (!CanConvert || _media is null || _plan is null || DestinationFolder is null)
        {
            return;
        }

        ClearOutcome();
        var version = ++_conversionVersion;
        using var cts = new CancellationTokenSource();
        _conversionCts = cts;
        var media = _media;
        var plan = _plan;
        var knownLength = media.DurationFor(plan.Stream) is not null;

        State = AppState.Converting;
        SetStatus("Converting", $"Converting to {plan.Format.Label}…", StatusSeverity.Busy);
        ShowProgress = true;
        IsProgressIndeterminate = !knownLength;
        ProgressPercent = 0;
        ProgressText = knownLength ? "0%" : "Length unknown — progress can't be estimated.";

        var progress = new Progress<ConversionProgress>(p => OnProgress(version, p, media.DurationFor(plan.Stream)));
        var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _idle = idle;
        try
        {
            var result = await _engine.ConvertAsync(new ConversionRequest(media, plan, DestinationFolder), progress, cts.Token);
            OutputPath = result.OutputPath;
            State = AppState.Succeeded;
            SetStatus("Conversion complete", $"Saved “{Path.GetFileName(result.OutputPath)}” in {Path.GetDirectoryName(result.OutputPath)}", StatusSeverity.Success);
        }
        catch (OperationCanceledException)
        {
            State = AppState.Canceled;
            SetStatus("Conversion canceled", "No file was saved. You can convert again whenever you're ready.", StatusSeverity.Neutral);
        }
        catch (Exception ex)
        {
            _log.Error("Conversion failed.", ex);
            var (message, details) = Describe(ex);
            State = AppState.Failed;
            SetStatus("Conversion failed", message, StatusSeverity.Error, details);
        }
        finally
        {
            _conversionCts = null;
            ShowProgress = false;
            ProgressText = null;
            RefreshPreview();
            idle.TrySetResult();
        }
    }

    /// <summary>Requests cancellation and waits until the conversion has stopped and cleaned up.</summary>
    public async Task CancelConversionAsync()
    {
        if (!IsBusy)
        {
            return;
        }

        State = AppState.Canceling;
        SetStatus("Canceling", "Stopping the conversion and removing the partial file…", StatusSeverity.Busy);
        _conversionCts?.Cancel();
        await WhenIdleAsync();
    }

    /// <summary>Completes when no conversion is running and its outcome has been applied.</summary>
    public Task WhenIdleAsync() => _idle.Task;

    private static TaskCompletionSource CompletedSource()
    {
        var source = new TaskCompletionSource();
        source.SetResult();
        return source;
    }

    // ---- Helpers --------------------------------------------------------------------------------------------------

    private void ApplyMedia(MediaInfo media)
    {
        _media = media;
        OnPropertyChanged(nameof(HasInput));
        OnPropertyChanged(nameof(CanEditOptions));
        InputPath = media.Path;
        InputFileName = Path.GetFileName(media.Path);

        Tracks.Clear();
        foreach (var stream in media.AudioStreams)
        {
            Tracks.Add(new TrackOption(stream, media.AudioStreams.Count));
        }

        OnPropertyChanged(nameof(ShowTrackSelector));
        _selectedTrack = Tracks.FirstOrDefault(t => t.Stream.IsDefault) ?? Tracks.First();
        OnPropertyChanged(nameof(SelectedTrack));

        // The default destination is the source file's folder, every time a new input is selected.
        DestinationFolder = Path.GetDirectoryName(media.Path);
        IsCustomDestination = false;
        UpdateInputDetails();
        RefreshPreview();
    }

    private void UpdateInputDetails()
    {
        if (_media is null || SelectedTrack is null)
        {
            InputDetails = [];
            return;
        }

        var s = SelectedTrack.Stream;
        var items = new List<DetailItem>
        {
            new("Length", Display.Duration(_media.DurationFor(s))),
            new("Audio", CodecClassifier.FriendlyCodecName(s.CodecName)),
            new("Sample rate", Display.SampleRate(s.SampleRate)),
            new("Channels", Display.Channels(s.Channels, s.ChannelLayout)),
        };
        if (s.Precision.IsKnown)
        {
            items.Add(new("Bit depth", s.Precision.ToString()));
        }
        else if ((s.BitRate ?? _media.BitRate) is { } bitrate)
        {
            items.Add(new("Bitrate", Display.Bitrate(bitrate)));
        }

        items.Add(new("Container", _media.FormatLongName ?? _media.FormatName));
        items.Add(new("Size", Display.FileSize(_media.FileSize)));
        if (_media.HasCoverArt)
        {
            items.Add(new("Artwork", "Embedded picture (not copied)"));
        }

        InputDetails = items;
    }

    private void OnProgress(int version, ConversionProgress p, TimeSpan? total)
    {
        if (version != _conversionVersion || State != AppState.Converting)
        {
            return;
        }

        if (p.Phase == ConversionPhase.Finalizing)
        {
            IsProgressIndeterminate = true;
            ProgressText = "Checking and saving the result…";
            return;
        }

        if (p.Fraction is { } fraction)
        {
            IsProgressIndeterminate = false;
            ProgressPercent = Math.Round(fraction * 100, 1);
            ProgressText = $"{Math.Floor(fraction * 100):0}% · {Display.Duration(p.Processed)} of {Display.Duration(total)}";
        }
        else
        {
            ProgressText = $"{Display.Duration(p.Processed)} converted";
        }
    }

    private void UseSourceFolder()
    {
        if (_media is not null)
        {
            SetDestinationFolder(Path.GetDirectoryName(_media.Path)!);
        }
    }

    private void RejectSelection(string message)
    {
        State = AppState.InputError;
        SetStatus("One audio file at a time", message, StatusSeverity.Warning);
    }

    private void ClearInput()
    {
        _media = null;
        _plan = null;
        OnPropertyChanged(nameof(HasInput));
        OnPropertyChanged(nameof(CanEditOptions));
        InputPath = null;
        InputFileName = null;
        InputDetails = [];
        Tracks.Clear();
        _selectedTrack = null;
        OnPropertyChanged(nameof(SelectedTrack));
        OnPropertyChanged(nameof(ShowTrackSelector));
        DestinationFolder = null;
        IsCustomDestination = false;
        ProposedFileName = null;
        ProposedPath = null;
        PlanSummary = null;
        PlanNotes = [];
        QualityNote = null;
        PlanProblem = null;
    }

    private void ClearOutcome()
    {
        OutputPath = null;
        ErrorDetails = null;
        ActionMessage = null;
    }

    private void SetStatus(string title, string message, StatusSeverity severity, string? details = null)
    {
        StatusTitle = title;
        StatusMessage = message;
        StatusSeverity = severity;
        ErrorDetails = details;
    }

    private void RunShellAction(Action action)
    {
        ActionMessage = null;
        try
        {
            if (OutputPath is not null && !File.Exists(OutputPath))
            {
                ActionMessage = "The converted file is no longer there. It may have been moved or deleted.";
                return;
            }

            action();
        }
        catch (Exception ex)
        {
            _log.Warn($"Shell action failed: {ex.Message}");
            ActionMessage = $"Windows couldn't open it: {ex.Message}";
        }
    }

    private static (string Message, string? Details) Describe(Exception ex) => ex switch
    {
        AudioConverterException ace => (ace.UserMessage, ace.TechnicalDetails),
        _ => (ErrorMessages.For(ErrorKind.Unexpected), ex.ToString()),
    };

    private void RefreshCommands()
    {
        OnPropertyChanged(nameof(CanConvert));
        ConvertCommand.RaiseCanExecuteChanged();
        CancelCommand.RaiseCanExecuteChanged();
        OpenOutputCommand.RaiseCanExecuteChanged();
        ShowOutputInFolderCommand.RaiseCanExecuteChanged();
        UseSourceFolderCommand.RaiseCanExecuteChanged();
    }
}
