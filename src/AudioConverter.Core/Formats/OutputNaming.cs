namespace AudioConverter.Core.Formats;

/// <summary>
/// Implements the output naming rule:
/// <c>&lt;original filename without its final extension&gt; (&lt;token&gt;).&lt;extension&gt;</c>, with a collision counter
/// inserted before the format token: <c>My Song (2) (mp3).mp3</c>.
/// </summary>
public static class OutputNaming
{
    /// <summary>Longest file name (single path component) NTFS and most Windows file systems allow.</summary>
    public const int MaxFileNameLength = 255;

    /// <summary>Upper bound on collision counters tried before giving up.</summary>
    public const int MaxCounter = 9999;

    /// <summary>The source filename without its final extension. Earlier dots, spaces and Unicode are kept.</summary>
    public static string GetStem(string sourcePath) => Path.GetFileNameWithoutExtension(sourcePath);

    public static string BuildFileName(string stem, OutputFormat format, int counter = 1)
    {
        ArgumentNullException.ThrowIfNull(stem);
        ArgumentNullException.ThrowIfNull(format);
        ArgumentOutOfRangeException.ThrowIfLessThan(counter, 1);

        return counter == 1
            ? $"{stem} ({format.Token}){format.Extension}"
            : $"{stem} ({counter}) ({format.Token}){format.Extension}";
    }

    /// <summary>
    /// Returns the first available output path in <paramref name="folder"/>: one that is not an existing file, folder,
    /// or the source file itself. This is a preview only; <see cref="CommitWithoutOverwrite"/> rechecks at save time.
    /// </summary>
    public static string FindAvailablePath(string folder, string stem, OutputFormat format, string? sourcePath = null)
    {
        for (var counter = 1; counter <= MaxCounter; counter++)
        {
            var candidate = Path.Combine(folder, BuildFileName(stem, format, counter));
            if (!IsTaken(candidate, sourcePath))
            {
                return candidate;
            }
        }

        throw new IOException($"No free output name found after {MaxCounter} attempts in '{folder}'.");
    }

    /// <summary>
    /// Renames <paramref name="tempPath"/> to the first available final name without ever overwriting an existing file.
    /// The existence check is advisory; the rename itself fails atomically if another process created the name first,
    /// in which case the next counter is tried.
    /// </summary>
    public static string CommitWithoutOverwrite(string tempPath, string folder, string stem, OutputFormat format, string? sourcePath)
    {
        for (var counter = 1; counter <= MaxCounter; counter++)
        {
            var candidate = Path.Combine(folder, BuildFileName(stem, format, counter));
            if (IsTaken(candidate, sourcePath))
            {
                continue;
            }

            try
            {
                File.Move(tempPath, candidate, overwrite: false);
                return candidate;
            }
            catch (IOException) when (IsTaken(candidate, sourcePath))
            {
                // Lost a race with another process; try the next counter.
            }
        }

        throw new IOException($"No free output name found after {MaxCounter} attempts in '{folder}'.");
    }

    /// <summary>Returns a problem description if the file name cannot be used on Windows, otherwise null.</summary>
    public static string? ValidateFileName(string fileName)
    {
        if (fileName.Length > MaxFileNameLength)
        {
            return "The output filename would be longer than Windows allows. Rename the source file to something shorter.";
        }

        if (fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            return "The output filename contains characters Windows doesn't allow.";
        }

        return null;
    }

    private static bool IsTaken(string candidate, string? sourcePath) =>
        File.Exists(candidate)
        || Directory.Exists(candidate)
        || (sourcePath is not null && string.Equals(Path.GetFullPath(candidate), Path.GetFullPath(sourcePath), StringComparison.OrdinalIgnoreCase));
}
