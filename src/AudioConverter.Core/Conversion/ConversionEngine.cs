using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.Json;
using AudioConverter.Core.Formats;
using AudioConverter.Core.Infrastructure;
using AudioConverter.Core.Media;
using AudioConverter.Core.Processes;

namespace AudioConverter.Core.Conversion;

public sealed record ConversionRequest(MediaInfo Source, ConversionPlan Plan, string DestinationFolder);

public sealed record ConversionResult(string OutputPath, TimeSpan Elapsed);

public interface IConversionEngine
{
    /// <summary>
    /// Converts into a unique temporary file in the destination folder, validates it, then renames it to the first
    /// free output name without overwriting anything. Throws <see cref="AudioConverterException"/> for expected
    /// failures and <see cref="OperationCanceledException"/> when canceled; neither leaves a final output file.
    /// </summary>
    Task<ConversionResult> ConvertAsync(ConversionRequest request, IProgress<ConversionProgress>? progress, CancellationToken cancellationToken);
}

public sealed partial class ConversionEngine(FfmpegTools tools, IProcessRunner runner, IAppLog log) : IConversionEngine
{
    public const string TempPrefix = ".audioconverter-";
    public const string TempMarker = ".partial";

    private static readonly TimeSpan ValidationTimeout = TimeSpan.FromSeconds(60);

    /// <summary>Test hook: receives the FFmpeg process id once it starts.</summary>
    public Action<int>? ProcessStarted { get; set; }

    /// <summary>Test hook: lets tests replace the argument list (e.g. to force an FFmpeg failure).</summary>
    internal Func<IReadOnlyList<string>, IReadOnlyList<string>>? ArgumentsOverride { get; set; }

    public static bool IsTemporaryFileName(string fileName) =>
        fileName.StartsWith(TempPrefix, StringComparison.Ordinal) && fileName.Contains(TempMarker, StringComparison.Ordinal);

    public async Task<ConversionResult> ConvertAsync(ConversionRequest request, IProgress<ConversionProgress>? progress, CancellationToken cancellationToken)
    {
        var started = DateTime.UtcNow;
        var source = request.Source;
        var plan = request.Plan;
        if (plan.BlockingProblem is { } problem)
        {
            throw new AudioConverterException(ErrorKind.TooLargeForFormat, problem, userMessage: problem);
        }

        EnsureSourceUnchanged(source);
        var destination = ResolveDestination(request.DestinationFolder);
        var stem = OutputNaming.GetStem(source.Path);
        if (OutputNaming.ValidateFileName(OutputNaming.BuildFileName(stem, plan.Format, OutputNaming.MaxCounter)) is { } nameProblem)
        {
            throw new AudioConverterException(ErrorKind.PathTooLong, nameProblem, userMessage: nameProblem);
        }

        EnsureFreeSpace(destination, plan.EstimatedOutputBytes);
        cancellationToken.ThrowIfCancellationRequested();

        var tempPath = ReserveTemporaryFile(destination, plan.Format);
        var committed = false;
        try
        {
            var arguments = FfmpegArguments.BuildConversion(source, plan, source.Path, tempPath);
            arguments = ArgumentsOverride?.Invoke(arguments) ?? arguments;
            log.Info($"Converting '{source.Path}' → {plan.Format.Label} ({plan.Summary}).\nffmpeg {string.Join(" ", arguments.Select(a => a.Contains(' ') ? $"\"{a}\"" : a))}");

            var parser = new ProgressParser(source.DurationFor(plan.Stream), p => progress?.Report(p));
            ProcessResult result;
            try
            {
                result = await runner.RunAsync(
                    new ProcessRequest(tools.FfmpegPath, arguments)
                    {
                        OnStandardOutputLine = parser.Feed,
                        OnStarted = pid => ProcessStarted?.Invoke(pid),
                    },
                    cancellationToken).ConfigureAwait(false);
            }
            catch (Win32Exception ex)
            {
                log.Error($"Could not start FFmpeg at '{tools.FfmpegPath}'.", ex);
                throw new AudioConverterException(ErrorKind.ToolsMissing, $"{tools.FfmpegPath}\n{ex.Message}", ex);
            }

            if (result.ExitCode != 0)
            {
                var kind = ClassifyFfmpegFailure(result.StandardError, source.Path, destination);
                log.Warn($"FFmpeg failed with exit code {result.ExitCode} ({kind}).\n{result.StandardError}");
                throw new AudioConverterException(kind, $"FFmpeg exited with code {result.ExitCode}.\n\n{result.StandardError.Trim()}");
            }

            progress?.Report(new ConversionProgress(ConversionPhase.Finalizing, source.DurationFor(plan.Stream) ?? TimeSpan.Zero, 1.0, null));
            await ValidateOutputAsync(tempPath, plan, source, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            string finalPath;
            try
            {
                finalPath = OutputNaming.CommitWithoutOverwrite(tempPath, destination, stem, plan.Format, source.Path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new AudioConverterException(MapIOException(ex, ErrorKind.SaveFailed), ex.Message, ex);
            }

            committed = true;
            log.Info($"Saved '{finalPath}' in {DateTime.UtcNow - started:g}.");
            return new ConversionResult(finalPath, DateTime.UtcNow - started);
        }
        finally
        {
            if (!committed)
            {
                await DeleteTemporaryFileAsync(tempPath).ConfigureAwait(false);
            }
        }
    }

    private static void EnsureSourceUnchanged(MediaInfo source)
    {
        var file = MediaInspector.CheckReadableFile(source.Path);
        if (file.Length != source.FileSize || file.LastWriteTimeUtc != source.LastWriteTimeUtc)
        {
            throw new AudioConverterException(ErrorKind.FileChanged, $"Size {source.FileSize} → {file.Length}, modified {source.LastWriteTimeUtc:o} → {file.LastWriteTimeUtc:o}");
        }
    }

    private static string ResolveDestination(string folder)
    {
        string full;
        try
        {
            full = Path.GetFullPath(folder);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new AudioConverterException(ErrorKind.PathTooLong, ex.Message, ex);
        }

        if (!Directory.Exists(full))
        {
            throw new AudioConverterException(ErrorKind.DestinationUnavailable, $"Folder not found: {full}");
        }

        return full;
    }

    private void EnsureFreeSpace(string folder, long? estimatedBytes)
    {
        if (estimatedBytes is not { } needed || !GetDiskFreeSpaceExW(folder, out var available, out _, out _))
        {
            return;
        }

        if ((long)Math.Min(available, long.MaxValue) < needed)
        {
            log.Warn($"Not enough space in '{folder}': {available} bytes free, about {needed} needed.");
            throw new AudioConverterException(
                ErrorKind.DiskFull,
                $"About {Display.FileSize(needed)} is needed, but only {Display.FileSize((long)Math.Min(available, long.MaxValue))} is free in {folder}.");
        }
    }

    private static string ReserveTemporaryFile(string folder, OutputFormat format)
    {
        var path = Path.Combine(folder, $"{TempPrefix}{Guid.NewGuid():N}{TempMarker}{format.Extension}");
        try
        {
            // CreateNew both proves the folder is writable and claims a name no other file can have.
            using var _ = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new AudioConverterException(MapIOException(ex, ErrorKind.DestinationUnwritable), $"{path}\n{ex.Message}", ex);
        }
    }

    private async Task ValidateOutputAsync(string tempPath, ConversionPlan plan, MediaInfo source, CancellationToken ct)
    {
        var file = new FileInfo(tempPath);
        if (!file.Exists || file.Length == 0)
        {
            throw new AudioConverterException(ErrorKind.OutputInvalid, "FFmpeg reported success, but the output file is empty.");
        }

        ProcessResult result;
        try
        {
            result = await runner.RunAsync(
                new ProcessRequest(tools.FfprobePath,
                [
                    "-hide_banner", "-v", "error", "-print_format", "json", "-show_format", "-show_streams",
                    "-count_frames", "-read_intervals", "%+5",
                    "-i", FfmpegArguments.ToFileUrl(tempPath),
                ]) { Timeout = ValidationTimeout },
                ct).ConfigureAwait(false);
        }
        catch (Win32Exception ex)
        {
            throw new AudioConverterException(ErrorKind.ToolsMissing, $"{tools.FfprobePath}\n{ex.Message}", ex);
        }
        catch (TimeoutException ex)
        {
            throw new AudioConverterException(ErrorKind.OutputInvalid, ex.Message, ex);
        }

        ProbedFile probed;
        try
        {
            probed = result.ExitCode == 0 ? ProbeParser.Parse(result.StandardOutput) : throw new JsonException(result.StandardError);
        }
        catch (JsonException ex)
        {
            throw new AudioConverterException(ErrorKind.OutputInvalid, $"The output could not be read back.\n{result.StandardError}", ex);
        }

        var problems = OutputValidator.FindProblems(probed, plan);
        if (problems.Count > 0)
        {
            throw new AudioConverterException(ErrorKind.OutputInvalid, string.Join("\n", problems) + "\n" + result.StandardError);
        }

        var stream = probed.Streams[0];
        var expected = source.DurationFor(plan.Stream);
        var actual = stream.Duration ?? probed.Duration;
        if (expected is { } e && actual is { } a && Math.Abs((e - a).TotalSeconds) > Math.Max(1.0, e.TotalSeconds * 0.02))
        {
            log.Warn($"Output duration {a} differs from the source's reported duration {e}.");
        }
    }

    private async Task DeleteTemporaryFileAsync(string tempPath)
    {
        // Only ever deletes the temporary file this operation created. A killed FFmpeg may hold the handle briefly.
        for (var attempt = 0; attempt < 20 && File.Exists(tempPath); attempt++)
        {
            try
            {
                File.Delete(tempPath);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(100).ConfigureAwait(false);
            }
        }

        if (File.Exists(tempPath))
        {
            log.Warn($"Could not delete temporary file '{tempPath}'.");
        }
    }

    internal static ErrorKind ClassifyFfmpegFailure(string stderr, string sourcePath, string destination)
    {
        if (stderr.Contains("No space left", StringComparison.OrdinalIgnoreCase)
            || stderr.Contains("not enough space", StringComparison.OrdinalIgnoreCase))
        {
            return ErrorKind.DiskFull;
        }

        if (!File.Exists(sourcePath))
        {
            return ErrorKind.FileMissing;
        }

        if (!Directory.Exists(destination))
        {
            return ErrorKind.DestinationUnavailable;
        }

        if (stderr.Contains("Unknown encoder", StringComparison.OrdinalIgnoreCase)
            || stderr.Contains("Encoder not found", StringComparison.OrdinalIgnoreCase))
        {
            return ErrorKind.EncoderUnavailable;
        }

        if (stderr.Contains("Permission denied", StringComparison.OrdinalIgnoreCase))
        {
            return ErrorKind.DestinationUnwritable;
        }

        return ErrorKind.ConversionFailed;
    }

    internal static ErrorKind MapIOException(Exception ex, ErrorKind fallback)
    {
        const int ErrorHandleDiskFull = 0x27;
        const int ErrorDiskFull = 0x70;
        const int ErrorNotReady = 0x15;
        const int ErrorBadNetPath = 0x35;
        const int ErrorNetNameDeleted = 0x40;

        return ex switch
        {
            UnauthorizedAccessException => ErrorKind.DestinationUnwritable,
            PathTooLongException => ErrorKind.PathTooLong,
            DirectoryNotFoundException or DriveNotFoundException => ErrorKind.DestinationUnavailable,
            IOException io when (io.HResult & 0xFFFF) is ErrorHandleDiskFull or ErrorDiskFull => ErrorKind.DiskFull,
            IOException io when (io.HResult & 0xFFFF) is ErrorNotReady or ErrorBadNetPath or ErrorNetNameDeleted => ErrorKind.DestinationUnavailable,
            _ => fallback,
        };
    }

    [LibraryImport("kernel32.dll", EntryPoint = "GetDiskFreeSpaceExW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetDiskFreeSpaceExW(string directory, out ulong freeBytesAvailable, out ulong totalBytes, out ulong totalFreeBytes);
}

public static class OutputValidator
{
    /// <summary>Checks a probed output file against the plan. Returns human-readable problems; empty when valid.</summary>
    public static IReadOnlyList<string> FindProblems(ProbedFile probed, ConversionPlan plan)
    {
        var problems = new List<string>();
        var formats = probed.FormatName.Split(',');
        if (!formats.Contains(plan.Format.ProbeFormatName, StringComparer.OrdinalIgnoreCase))
        {
            problems.Add($"Container is '{probed.FormatName}', expected '{plan.Format.ProbeFormatName}'.");
        }

        if (probed.Streams.Count != 1 || probed.Streams[0].CodecType != "audio")
        {
            problems.Add($"Expected exactly one audio stream, found: {string.Join(", ", probed.Streams.Select(s => s.CodecType))}.");
            return problems;
        }

        var stream = probed.Streams[0];
        var expectedCodec = FormatCatalog.ProbeCodecForEncoder(plan.Encoder);
        if (!string.Equals(stream.CodecName, expectedCodec, StringComparison.OrdinalIgnoreCase))
        {
            problems.Add($"Codec is '{stream.CodecName}', expected '{expectedCodec}'.");
        }

        if (stream.Channels != plan.OutputChannels)
        {
            problems.Add($"Output has {stream.Channels} channels, expected {plan.OutputChannels}.");
        }

        // Ogg Opus always reports 48 kHz playback rate regardless of the encoded rate.
        if (plan.Format.Id != OutputFormatId.Opus && stream.SampleRate != plan.OutputSampleRate)
        {
            problems.Add($"Output sample rate is {stream.SampleRate} Hz, expected {plan.OutputSampleRate} Hz.");
        }

        if (stream.ReadFrames is null or 0)
        {
            problems.Add("No audio could be decoded from the output.");
        }

        if ((stream.Duration ?? probed.Duration) is null)
        {
            problems.Add("The output has no measurable duration.");
        }

        return problems;
    }
}
