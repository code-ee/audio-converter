namespace AudioConverter.Core.Processes;

/// <summary>Absolute paths of the bundled FFmpeg binaries.</summary>
public sealed record FfmpegTools(string FfmpegPath, string FfprobePath)
{
    public const string BundleFolderName = "ffmpeg";

    /// <summary>
    /// Resolves the binaries that ship next to the application (…\ffmpeg\ffmpeg.exe). Never uses PATH or the current
    /// working directory.
    /// </summary>
    public static FfmpegTools FromApplicationDirectory(string? baseDirectory = null)
    {
        var root = Path.GetFullPath(baseDirectory ?? AppContext.BaseDirectory);
        var folder = Path.Combine(root, BundleFolderName);
        return new FfmpegTools(Path.Combine(folder, "ffmpeg.exe"), Path.Combine(folder, "ffprobe.exe"));
    }

    public bool BinariesExist => File.Exists(FfmpegPath) && File.Exists(FfprobePath);
}
