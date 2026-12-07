using System.ComponentModel;
using System.Globalization;
using AudioConverter.Core.Formats;
using AudioConverter.Core.Infrastructure;
using AudioConverter.Core.Processes;

namespace AudioConverter.Core.Conversion;

/// <summary>What the bundled FFmpeg reports for one encoder (<c>ffmpeg -h encoder=NAME</c>).</summary>
public sealed record EncoderCapabilities(
    string Encoder,
    bool Available,
    IReadOnlyList<int>? SampleRates,
    IReadOnlyList<string>? SampleFormats,
    IReadOnlyList<string>? ChannelLayouts)
{
    public static EncoderCapabilities Unrestricted(string encoder) => new(encoder, true, null, null, null);

    public static EncoderCapabilities Missing(string encoder) => new(encoder, false, null, null, null);
}

/// <summary>Capabilities of the installed FFmpeg build, used to plan conversions and to filter the dropdown.</summary>
public sealed class CapabilitySet
{
    public CapabilitySet(
        IReadOnlyDictionary<string, EncoderCapabilities> encoders,
        IReadOnlySet<string> muxers,
        IReadOnlyDictionary<string, int> layoutChannelCounts,
        string? loadError = null)
    {
        Encoders = encoders;
        Muxers = muxers;
        LayoutChannelCounts = layoutChannelCounts;
        LoadError = loadError;
    }

    public IReadOnlyDictionary<string, EncoderCapabilities> Encoders { get; }

    public IReadOnlySet<string> Muxers { get; }

    /// <summary>Standard layout name → channel count, from <c>ffmpeg -layouts</c>.</summary>
    public IReadOnlyDictionary<string, int> LayoutChannelCounts { get; }

    /// <summary>Set when the binaries could not be run at all.</summary>
    public string? LoadError { get; }

    public static IReadOnlyList<string> RequiredEncoders { get; } =
        FormatCatalog.All.Select(f => f.CapabilityEncoder).Distinct().ToList();

    public EncoderCapabilities For(string encoder) =>
        Encoders.TryGetValue(encoder, out var caps) ? caps : EncoderCapabilities.Unrestricted(encoder);

    public bool IsAvailable(OutputFormat format) =>
        LoadError is null
        && Encoders.TryGetValue(format.CapabilityEncoder, out var caps) && caps.Available
        && Muxers.Contains(format.Muxer);

    /// <summary>A capability set that allows everything (used by unit tests).</summary>
    public static CapabilitySet AllowAll() => new(
        RequiredEncoders.ToDictionary(e => e, EncoderCapabilities.Unrestricted),
        FormatCatalog.All.Select(f => f.Muxer).ToHashSet(),
        DefaultLayoutCounts);

    internal static IReadOnlyDictionary<string, int> DefaultLayoutCounts { get; } = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["mono"] = 1, ["stereo"] = 2, ["2.1"] = 3, ["3.0"] = 3, ["3.0(back)"] = 3, ["4.0"] = 4, ["quad"] = 4,
        ["quad(side)"] = 4, ["3.1"] = 4, ["5.0"] = 5, ["5.0(side)"] = 5, ["4.1"] = 5, ["5.1"] = 6, ["5.1(side)"] = 6,
        ["6.0"] = 6, ["6.0(front)"] = 6, ["hexagonal"] = 6, ["6.1"] = 7, ["6.1(back)"] = 7, ["6.1(front)"] = 7,
        ["7.0"] = 7, ["7.0(front)"] = 7, ["7.1"] = 8, ["7.1(wide)"] = 8, ["7.1(wide-side)"] = 8, ["octagonal"] = 8,
    };
}

public interface ICapabilityProvider
{
    Task<CapabilitySet> GetAsync(CancellationToken cancellationToken);
}

/// <summary>Queries the bundled FFmpeg once and caches the result.</summary>
public sealed class FfmpegCapabilityProvider(FfmpegTools tools, IProcessRunner runner, IAppLog log) : ICapabilityProvider
{
    private static readonly TimeSpan QueryTimeout = TimeSpan.FromSeconds(30);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private CapabilitySet? _cached;

    public async Task<CapabilitySet> GetAsync(CancellationToken cancellationToken)
    {
        if (_cached is not null)
        {
            return _cached;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return _cached ??= await LoadAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<CapabilitySet> LoadAsync(CancellationToken ct)
    {
        try
        {
            if (!File.Exists(tools.FfprobePath))
            {
                throw new FileNotFoundException("ffprobe.exe is missing.", tools.FfprobePath);
            }

            var encoderTasks = CapabilitySet.RequiredEncoders.ToDictionary(
                e => e,
                e => RunAsync(["-hide_banner", "-h", "encoder=" + e], ct));
            var muxersTask = RunAsync(["-hide_banner", "-muxers"], ct);
            var layoutsTask = RunAsync(["-hide_banner", "-layouts"], ct);
            await Task.WhenAll(encoderTasks.Values.Append(muxersTask).Append(layoutsTask)).ConfigureAwait(false);

            var encoders = encoderTasks.ToDictionary(kv => kv.Key, kv => CapabilityParser.ParseEncoderHelp(kv.Key, kv.Value.Result));
            var muxers = CapabilityParser.ParseMuxers(muxersTask.Result);
            var layouts = CapabilityParser.ParseLayouts(layoutsTask.Result);
            var set = new CapabilitySet(encoders, muxers, layouts.Count > 0 ? layouts : CapabilitySet.DefaultLayoutCounts);

            foreach (var format in FormatCatalog.All.Where(f => !set.IsAvailable(f)))
            {
                log.Warn($"Output format {format.Label} is unavailable (encoder {format.CapabilityEncoder}, muxer {format.Muxer}).");
            }

            return set;
        }
        catch (Exception ex) when (ex is Win32Exception or FileNotFoundException or TimeoutException or InvalidOperationException)
        {
            log.Error($"Could not query FFmpeg capabilities at '{tools.FfmpegPath}'.", ex);
            return new CapabilitySet(
                new Dictionary<string, EncoderCapabilities>(),
                new HashSet<string>(),
                CapabilitySet.DefaultLayoutCounts,
                $"{tools.FfmpegPath}\n{ex.Message}");
        }
    }

    private async Task<string> RunAsync(IReadOnlyList<string> args, CancellationToken ct)
    {
        var result = await runner.RunAsync(new ProcessRequest(tools.FfmpegPath, args) { Timeout = QueryTimeout }, ct).ConfigureAwait(false);
        return result.StandardOutput + "\n" + result.StandardError;
    }
}

public static class CapabilityParser
{
    public static EncoderCapabilities ParseEncoderHelp(string encoder, string text)
    {
        if (!text.Contains($"Encoder {encoder} ", StringComparison.Ordinal) || text.Contains("is not recognized", StringComparison.Ordinal))
        {
            return EncoderCapabilities.Missing(encoder);
        }

        IReadOnlyList<int>? rates = null;
        IReadOnlyList<string>? formats = null;
        IReadOnlyList<string>? layouts = null;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (TryValues(line, "Supported sample rates:") is { } r)
            {
                rates = r.Select(v => int.Parse(v, CultureInfo.InvariantCulture)).ToList();
            }
            else if (TryValues(line, "Supported sample formats:") is { } f)
            {
                formats = f;
            }
            else if (TryValues(line, "Supported channel layouts:") is { } l)
            {
                layouts = l;
            }
        }

        return new EncoderCapabilities(encoder, true, rates, formats, layouts);
    }

    public static IReadOnlySet<string> ParseMuxers(string text)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        var started = false;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd();
            if (line.Trim() == "---" || line.Trim().StartsWith("--", StringComparison.Ordinal))
            {
                started = true;
                continue;
            }

            if (!started)
            {
                continue;
            }

            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && parts[0].Contains('E', StringComparison.Ordinal))
            {
                foreach (var name in parts[1].Split(','))
                {
                    result.Add(name);
                }
            }
        }

        return result;
    }

    public static IReadOnlyDictionary<string, int> ParseLayouts(string text)
    {
        var result = new Dictionary<string, int>(StringComparer.Ordinal);
        var inStandard = false;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("Standard channel layouts", StringComparison.OrdinalIgnoreCase))
            {
                inStandard = true;
                continue;
            }

            if (!inStandard || line.Length == 0 || line.StartsWith("NAME", StringComparison.Ordinal))
            {
                continue;
            }

            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2)
            {
                result[parts[0]] = parts[1].Split('+').Length;
            }
        }

        return result;
    }

    private static List<string>? TryValues(string line, string prefix) =>
        line.StartsWith(prefix, StringComparison.Ordinal)
            ? line[prefix.Length..].Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList()
            : null;
}
