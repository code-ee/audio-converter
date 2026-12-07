using System.ComponentModel;
using System.Text.Json;
using AudioConverter.Core.Conversion;
using AudioConverter.Core.Infrastructure;
using AudioConverter.Core.Processes;

namespace AudioConverter.Core.Media;

public interface IMediaInspector
{
    /// <summary>Validates the file's actual content with ffprobe. Throws <see cref="AudioConverterException"/>.</summary>
    Task<MediaInfo> InspectAsync(string path, CancellationToken cancellationToken);
}

public sealed class MediaInspector(FfmpegTools tools, IProcessRunner runner, IAppLog log) : IMediaInspector
{
    public static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan DecodeCheckTimeout = TimeSpan.FromSeconds(60);

    private static readonly string[] ProtectedCodecTags = ["drms", "drmi", "enca", "encv"];

    public async Task<MediaInfo> InspectAsync(string path, CancellationToken cancellationToken)
    {
        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new AudioConverterException(ErrorKind.FileMissing, ex.Message, ex);
        }

        var file = CheckReadableFile(fullPath);

        var probeJson = await RunProbeAsync(
            [
                "-hide_banner", "-v", "warning",
                "-print_format", "json",
                "-show_format", "-show_streams",
                "-i", FfmpegArguments.ToFileUrl(fullPath),
            ],
            ProbeTimeout,
            fullPath,
            cancellationToken).ConfigureAwait(false);

        ProbedFile probed;
        try
        {
            probed = ProbeParser.Parse(probeJson.StandardOutput);
        }
        catch (JsonException ex)
        {
            throw new AudioConverterException(ErrorKind.NotAudio, Details("ffprobe returned unreadable output", probeJson), ex);
        }

        if (probed.Streams.Any(ProbeParser.IsRealVideo))
        {
            throw new AudioConverterException(ErrorKind.Video, Describe(probed));
        }

        var audio = probed.Streams.Where(s => s.CodecType == "audio").ToList();
        if (audio.Count == 0)
        {
            throw new AudioConverterException(ErrorKind.NotAudio, Describe(probed));
        }

        var looksProtected = audio.Any(s => s.CodecTag is not null && ProtectedCodecTags.Contains(s.CodecTag, StringComparer.OrdinalIgnoreCase))
                             || MentionsProtection(probeJson.StandardError);

        // Decode the first few seconds of every audio stream to prove the content is really decodable.
        var decodeCheck = await RunProbeAsync(
            [
                "-hide_banner", "-v", "error",
                "-select_streams", "a",
                "-count_frames", "-read_intervals", "%+5",
                "-show_entries", "stream=index,nb_read_frames",
                "-print_format", "json",
                "-i", FfmpegArguments.ToFileUrl(fullPath),
            ],
            DecodeCheckTimeout,
            fullPath,
            cancellationToken).ConfigureAwait(false);

        var readFrames = new Dictionary<int, long>();
        try
        {
            foreach (var s in ProbeParser.Parse(decodeCheck.StandardOutput).Streams)
            {
                readFrames[s.Index] = s.ReadFrames ?? 0;
            }
        }
        catch (JsonException)
        {
            // Treated as "nothing decoded" below.
        }

        var decodable = new List<AudioStreamInfo>();
        for (var ordinal = 0; ordinal < audio.Count; ordinal++)
        {
            var s = audio[ordinal];
            var ok = !string.IsNullOrEmpty(s.CodecName) && s.CodecName != "none"
                     && s.SampleRate > 0 && s.Channels > 0
                     && readFrames.TryGetValue(s.Index, out var frames) && frames > 0;
            if (!ok)
            {
                log.Warn($"Audio stream {s.Index} ({s.CodecName ?? "unknown"}) in '{fullPath}' could not be decoded.");
                continue;
            }

            decodable.Add(new AudioStreamInfo
            {
                StreamIndex = s.Index,
                AudioOrdinal = ordinal,
                CodecName = s.CodecName!,
                CodecLongName = s.CodecLongName,
                CodecTag = s.CodecTag,
                SampleRate = s.SampleRate,
                Channels = s.Channels,
                ChannelLayout = string.IsNullOrWhiteSpace(s.ChannelLayout) ? null : s.ChannelLayout,
                SampleFormat = s.SampleFormat,
                BitsPerRawSample = s.BitsPerRawSample,
                BitsPerSample = s.BitsPerSample,
                BitRate = s.BitRate,
                Duration = s.Duration,
                Language = s.Tags.GetValueOrDefault("language"),
                Title = s.Tags.GetValueOrDefault("title"),
                IsDefault = s.IsDefault,
                Tags = s.Tags,
            });
        }

        if (decodable.Count == 0)
        {
            var details = Describe(probed) + "\n\nDecode check:\n" + decodeCheck.StandardError + probeJson.StandardError;
            if (looksProtected || MentionsProtection(decodeCheck.StandardError))
            {
                throw new AudioConverterException(ErrorKind.Protected, details);
            }

            var unsupported = audio.Any(s => string.IsNullOrEmpty(s.CodecName) || s.CodecName == "none")
                              || decodeCheck.StandardError.Contains("Decoder", StringComparison.OrdinalIgnoreCase)
                              || decodeCheck.StandardError.Contains("not supported", StringComparison.OrdinalIgnoreCase)
                              || decodeCheck.StandardError.Contains("unsupported", StringComparison.OrdinalIgnoreCase);
            throw new AudioConverterException(unsupported ? ErrorKind.UnsupportedCodec : ErrorKind.Corrupt, details);
        }

        var info = new MediaInfo
        {
            Path = fullPath,
            FileSize = file.Length,
            LastWriteTimeUtc = file.LastWriteTimeUtc,
            FormatName = probed.FormatName,
            FormatLongName = probed.FormatLongName,
            Duration = probed.Duration,
            BitRate = probed.BitRate,
            AudioStreams = decodable,
            HasCoverArt = probed.Streams.Any(ProbeParser.IsCoverArt),
            FormatTags = probed.Tags,
        };
        log.Info($"Inspected '{fullPath}': {info.FormatName}, {decodable.Count} audio stream(s), duration {info.Duration}, cover art: {info.HasCoverArt}.");
        return info;
    }

    /// <summary>Checks that the file exists, is not empty and can be opened for reading.</summary>
    public static FileInfo CheckReadableFile(string fullPath)
    {
        if (Directory.Exists(fullPath))
        {
            throw new AudioConverterException(ErrorKind.NotAudio, userMessage: "Folders can't be converted. Choose a single audio file.");
        }

        var file = new FileInfo(fullPath);
        if (!file.Exists)
        {
            throw new AudioConverterException(ErrorKind.FileMissing, $"File not found: {fullPath}");
        }

        if (file.Length == 0)
        {
            throw new AudioConverterException(ErrorKind.EmptyFile, $"File is 0 bytes: {fullPath}");
        }

        try
        {
            using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);
            _ = stream.ReadByte();
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or DriveNotFoundException)
        {
            throw new AudioConverterException(ErrorKind.FileMissing, ex.Message, ex);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            throw new AudioConverterException(ErrorKind.FileUnreadable, ex.Message, ex);
        }

        return file;
    }

    private async Task<ProcessResult> RunProbeAsync(IReadOnlyList<string> args, TimeSpan timeout, string fullPath, CancellationToken ct)
    {
        ProcessResult result;
        try
        {
            result = await runner.RunAsync(new ProcessRequest(tools.FfprobePath, args) { Timeout = timeout }, ct).ConfigureAwait(false);
        }
        catch (Win32Exception ex)
        {
            log.Error($"Could not start ffprobe at '{tools.FfprobePath}'.", ex);
            throw new AudioConverterException(ErrorKind.ToolsMissing, $"{tools.FfprobePath}\n{ex.Message}", ex);
        }
        catch (TimeoutException ex)
        {
            throw new AudioConverterException(ErrorKind.InspectionTimeout, ex.Message, ex);
        }

        if (result.ExitCode != 0)
        {
            var kind = ClassifyProbeFailure(result.StandardError, fullPath);
            log.Warn($"ffprobe failed for '{fullPath}' ({kind}): {result.StandardError.Trim()}");
            throw new AudioConverterException(kind, Details($"ffprobe exited with code {result.ExitCode}", result));
        }

        return result;
    }

    internal static ErrorKind ClassifyProbeFailure(string stderr, string fullPath)
    {
        if (!File.Exists(fullPath) || stderr.Contains("No such file", StringComparison.OrdinalIgnoreCase))
        {
            return ErrorKind.FileMissing;
        }

        if (stderr.Contains("Permission denied", StringComparison.OrdinalIgnoreCase))
        {
            return ErrorKind.FileUnreadable;
        }

        if (MentionsProtection(stderr))
        {
            return ErrorKind.Protected;
        }

        return ErrorKind.NotAudio;
    }

    private static bool MentionsProtection(string stderr) =>
        stderr.Contains("DRM", StringComparison.Ordinal)
        || stderr.Contains("encrypt", StringComparison.OrdinalIgnoreCase)
        || stderr.Contains("decryption", StringComparison.OrdinalIgnoreCase);

    private static string Details(string headline, ProcessResult result) =>
        $"{headline}\n{result.StandardError.Trim()}";

    private static string Describe(ProbedFile probed) =>
        $"Container: {probed.FormatName} ({probed.FormatLongName})\nStreams:\n"
        + string.Join("\n", probed.Streams.Select(s =>
            $"  #{s.Index} {s.CodecType} {s.CodecName ?? "unknown"}{(s.AttachedPicture ? " (attached picture)" : "")}"));
}
