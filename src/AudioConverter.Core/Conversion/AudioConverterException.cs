namespace AudioConverter.Core.Conversion;

public enum ErrorKind
{
    NotAudio,
    EmptyFile,
    Video,
    Protected,
    UnsupportedCodec,
    Corrupt,
    FileMissing,
    FileUnreadable,
    FileChanged,
    InspectionTimeout,
    ToolsMissing,
    EncoderUnavailable,
    DestinationUnavailable,
    DestinationUnwritable,
    DiskFull,
    PathTooLong,
    TooLargeForFormat,
    ConversionFailed,
    OutputInvalid,
    SaveFailed,
    Unexpected,
}

/// <summary>
/// An expected, user-facing failure. <see cref="UserMessage"/> is short and actionable; <see cref="TechnicalDetails"/>
/// holds the diagnostic report (process output, exception text) shown in an expandable panel.
/// </summary>
public sealed class AudioConverterException : Exception
{
    public AudioConverterException(ErrorKind kind, string? technicalDetails = null, Exception? inner = null, string? userMessage = null)
        : base(userMessage ?? ErrorMessages.For(kind), inner)
    {
        Kind = kind;
        TechnicalDetails = technicalDetails;
    }

    public ErrorKind Kind { get; }

    public string UserMessage => Message;

    public string? TechnicalDetails { get; }
}

public static class ErrorMessages
{
    public static string For(ErrorKind kind) => kind switch
    {
        ErrorKind.NotAudio => "This file does not contain readable audio. Choose a supported audio file.",
        ErrorKind.EmptyFile => "This file is empty. Choose a supported audio file.",
        ErrorKind.Video => "This file contains video. Audio Converter only converts audio files. Choose an audio file instead.",
        ErrorKind.Protected => "This file is protected or encrypted, so its audio can't be decoded. Choose an unprotected audio file.",
        ErrorKind.UnsupportedCodec => "This file uses an audio encoding that Audio Converter can't decode. Choose a file in a supported format.",
        ErrorKind.Corrupt => "This file appears to be damaged, and its audio can't be decoded. Try another copy of the file.",
        ErrorKind.FileMissing => "The selected file can no longer be found. It may have been moved, renamed, or deleted. Choose the file again.",
        ErrorKind.FileUnreadable => "Audio Converter can't read this file. Make sure it isn't locked by another app and that you have permission to open it, then try again.",
        ErrorKind.FileChanged => "The selected file changed after it was inspected. Choose it again so it can be re-checked.",
        ErrorKind.InspectionTimeout => "Inspecting this file took too long. It may be on a slow or disconnected drive. Try again, or copy the file to this PC first.",
        ErrorKind.ToolsMissing => "Audio Converter's conversion engine is missing or damaged. Reinstall Audio Converter, then try again.",
        ErrorKind.EncoderUnavailable => "This output format isn't available in this installation. Choose another output format, or reinstall Audio Converter.",
        ErrorKind.DestinationUnavailable => "The destination folder isn't available. It may have been removed, or its drive disconnected. Choose another destination.",
        ErrorKind.DestinationUnwritable => "Audio Converter cannot write to this folder. Choose another destination.",
        ErrorKind.DiskFull => "There isn't enough free space in the destination folder. Free up some space or choose another destination.",
        ErrorKind.PathTooLong => "The output path is too long or invalid. Choose a destination with a shorter path, or rename the source file.",
        ErrorKind.TooLargeForFormat => "This recording is too long for the selected format. Choose another output format.",
        ErrorKind.ConversionFailed => "The conversion failed, and no file was saved. Try again or choose another output format. Technical details are available below.",
        ErrorKind.OutputInvalid => "The converted file didn't pass validation, so it was discarded. Try again or choose another output format.",
        ErrorKind.SaveFailed => "The converted audio couldn't be saved to the destination folder. Check the folder and try again, or choose another destination.",
        _ => "Something unexpected went wrong. Try again. Technical details are available below.",
    };
}
