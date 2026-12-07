using AudioConverter.Core.Formats;
using AudioConverter.Core.Media;

namespace AudioConverter.Core.Presentation;

public enum AppState
{
    /// <summary>Checking the bundled conversion engine.</summary>
    Starting,
    Idle,
    Inspecting,
    Ready,

    /// <summary>A valid file is selected but something (destination, format limits) prevents converting.</summary>
    NotReady,

    /// <summary>The selection was rejected or could not be inspected.</summary>
    InputError,
    Converting,
    Canceling,
    Canceled,
    Succeeded,
    Failed,

    /// <summary>The bundled FFmpeg is missing or broken.</summary>
    EngineError,
}

public enum StatusSeverity
{
    Neutral,
    Busy,
    Success,
    Warning,
    Error,
}

public sealed class FormatOption(OutputFormat format, bool isAvailable)
{
    public OutputFormat Format { get; } = format;

    public bool IsAvailable { get; } = isAvailable;

    public string DisplayName => IsAvailable ? Format.Label : $"{Format.Label} (unavailable)";

    public string Description => $"{Format.Extension} — {Format.Description}";

    public override string ToString() => DisplayName;
}

public sealed class TrackOption(AudioStreamInfo stream, int totalTracks)
{
    public AudioStreamInfo Stream { get; } = stream;

    public string Label
    {
        get
        {
            var parts = new List<string>
            {
                CodecClassifier.FriendlyCodecName(Stream.CodecName),
                Display.SampleRate(Stream.SampleRate),
                Display.Channels(Stream.Channels, Stream.ChannelLayout),
            };
            if (!string.IsNullOrWhiteSpace(Stream.Language) && Stream.Language != "und")
            {
                parts.Add(Stream.Language);
            }

            if (!string.IsNullOrWhiteSpace(Stream.Title))
            {
                parts.Add($"“{Stream.Title}”");
            }

            return $"Track {Stream.AudioOrdinal + 1}{(totalTracks > 1 && Stream.IsDefault ? " (default)" : "")}: {string.Join(" · ", parts)}";
        }
    }

    public override string ToString() => Label;
}

public sealed record DetailItem(string Label, string Value);
