# Audio Converter

A small Windows 11 desktop app that converts **one audio file at a time** between nine common formats. It is
a native WPF window with the system (Fluent) theme, native file and folder dialogs, and drag and drop. It works
fully offline: FFmpeg and ffprobe ship inside the app. There's no account, cloud service, or telemetry.

## Using it

1. Press the Windows key, type **Audio Converter**, and press Enter.
2. Drop an audio file on the drop area, or click **Choose audio file…** (Ctrl+O).
3. Check the details shown for the file: length, codec, sample rate, channels, bit depth, container, and size.
   If the file has several audio tracks, pick one.
4. Choose the **Output format** (MP3 on first launch; your last choice is remembered).
5. Check **Save to** (the input file's folder by default; **Change folder…** picks another) and the exact
   **File name** that will be written.
6. Click **Convert**. Progress shows percent and time converted. **Cancel** (or Esc) stops the conversion and
   removes the partial file.
7. When it finishes, use **Open file** or **Show in folder**, convert the same file to another format, or pick a new file.

Dropping several files or a folder shows an explanation; the app never picks one for you. If you close the window
during a conversion, it asks whether to cancel. If you agree, it stops FFmpeg and removes the partial file first.

## Formats and default settings

| Output format | File | Encoding | Default settings |
| --- | --- | --- | --- |
| MP3 | `.mp3` | MP3 (LAME) | 256 kbps stereo, 128 kbps mono (160 kbps max below 32 kHz); ID3v2.3 tags |
| WAV | `.wav` | Uncompressed PCM | Same precision as the source (8/16/24/32-bit integer, 32/64-bit float); 16-bit for lossy sources; RF64 automatically above 4 GB |
| FLAC | `.flac` | FLAC lossless | Compression level 5; 16-bit or 24-bit (sources above 24-bit or floating point are stored as 24-bit, with a notice) |
| M4A (AAC) | `.m4a` | AAC-LC in MPEG-4 | 256 kbps stereo, 128 kbps mono, 96 kbps per channel for surround (capped by the AAC frame limit) |
| AAC | `.aac` | AAC-LC in ADTS | Same as M4A; tags written as ID3v2 |
| OGG (Vorbis) | `.ogg` | Vorbis in Ogg | Quality 5 (VBR, about 160 kbps for stereo) |
| Opus | `.opus` | Opus in Ogg | 160 kbps stereo, 96 kbps mono, 64 kbps per channel for surround |
| AIFF | `.aiff` | Uncompressed PCM (big-endian) | Same precision as the source; 16-bit for lossy sources |
| WMA | `.wma` | WMA 2 in ASF | 192 kbps stereo, 96 kbps mono |

Inputs: the same nine formats, including the `.wave`, `.aif`/`.aifc`, and `.oga` aliases. The file's real
content is checked with ffprobe, and its first seconds are decoded. The extension alone doesn't count, so renamed,
empty, corrupt, or non-audio files are rejected with a plain explanation. Video files are refused. Embedded cover
art doesn't make an audio file count as video.

**What is preserved:** the sample rate, channel layout, and PCM precision whenever the target format supports them,
plus ordinary text tags (title, artist, album, and so on) wherever the format can store them. Cover art, chapters,
and extra streams are not copied. Only the selected audio track is written.

**Unavoidable changes are announced before you convert.** They appear in an amber note under the output options:

- Sample rates a format can't store are resampled. MP3 and WMA max out at 48 kHz, and Opus uses 8/12/16/24/48 kHz,
  so 44.1 kHz becomes 48 kHz for Opus. High rates step down within the same family (88.2 → 44.1 kHz).
- Surround audio is downmixed to stereo only for MP3 and WMA, which support at most two channels. Opus, Vorbis, and
  AAC store a fixed speaker order, so for example `5.1(side)` is stored as `5.1`.
- Precision drops only for FLAC sources above 24-bit or floating point.

Converting lossy audio (MP3, AAC, Vorbis, Opus, WMA) to WAV or FLAC does not restore lost quality; the file only gets
bigger. Re-encoding one lossy format into another can reduce quality a little. The app shows a short note when
either applies.

## Output naming and file safety

```
<original filename without its final extension> (<format>).<extension>
My Song.wav          → My Song (mp3).mp3
Track.final.v2.flac  → Track.final.v2 (m4a).m4a
Piano.aif            → Piano (wav).wav
```

If the name already exists, a counter goes before the format: `My Song (2) (mp3).mp3`, `My Song (3) (mp3).mp3`.
The preview shows the exact name. The app checks again at save time, and the final rename fails atomically
instead of overwriting anything, so a file created in the meantime is never replaced. Neither is the source.
Converting to the same format is allowed and still creates a separate file.

FFmpeg writes to a uniquely named temporary file in the destination folder (`.audioconverter-<id>.partial.<ext>`,
muxer set explicitly). That file is validated with ffprobe: container, codec, channels, sample rate, decodable
audio, and duration. Only then is it renamed to the final name. Failed or canceled conversions delete only their own
temporary file. FFmpeg runs inside a Windows job object, so it can't outlive the app.

## Files and locations

| What | Where |
| --- | --- |
| Program (self-contained .NET 10 + FFmpeg) | `%LOCALAPPDATA%\Programs\Audio Converter` |
| Start menu shortcut | `%APPDATA%\Microsoft\Windows\Start Menu\Programs\Audio Converter.lnk` |
| Settings (last output format) | `%LOCALAPPDATA%\Audio Converter\settings.json` |
| Diagnostic log (1 MB, one rotated backup) | `%LOCALAPPDATA%\Audio Converter\Logs\audio-converter.log` |

Errors show a short message with an expandable **Technical details** panel. The details can be copied, and
**Open log folder** opens the log.

## Building, installing, updating, uninstalling

Requirements: Windows 10/11 x64 and a .NET 10 SDK. The scripts find the SDK on `PATH` or in the per-user location
`%LOCALAPPDATA%\Microsoft\dotnet`. Run the commands from the repository root in PowerShell 7 (`pwsh`) or
Windows PowerShell.

```powershell
# Download the pinned FFmpeg 9.1 build (SHA-256 verified), run all tests, publish self-contained win-x64
pwsh -File scripts\Publish.ps1            # output: artifacts\publish\win-x64

# Install or update for the current user (no admin rights); -Build publishes first
pwsh -File scripts\Install.ps1            # or: pwsh -File scripts\Install.ps1 -Build

# Uninstall (keeps settings/logs and never touches converted audio)
pwsh -File "$env:LOCALAPPDATA\Programs\Audio Converter\Uninstall.ps1"
pwsh -File "$env:LOCALAPPDATA\Programs\Audio Converter\Uninstall.ps1" -RemoveUserData   # also delete settings/logs
```

You can also uninstall from **Settings > Apps > Installed apps > Audio Converter**. Reinstalling updates the
same folder and shortcut: the new copy is staged and then swapped in, the shortcut is rewritten in place, and
settings are kept. The installer refuses to overwrite a folder it didn't create, and the uninstaller removes only
its own marked folder and a shortcut that points to it.

Other scripts:

- `scripts\Test-Gui.ps1`: automated desktop GUI checks with UI Automation and real mouse drag and drop (Windows
  PowerShell 5.1). Use `-UseShortcut` or `-UseStartMenuSearch` to launch the installed copy those ways.
- `scripts\New-AppIcon.ps1`: regenerates `assets\AppIcon.ico`.

Tests only: `dotnet test tests\AudioConverter.Tests`. It needs `scripts\Get-FFmpeg.ps1` to have run, because the
integration tests use the real bundled FFmpeg.

## Project layout

```
src/AudioConverter.Core     formats & naming, ffprobe inspection, conversion planning, FFmpeg process handling,
                            conversion engine, view model (UI-framework independent, unit tested)
src/AudioConverter.App      WPF window, dialogs, drag and drop, shell actions, app icon, manifest
tests/AudioConverter.Tests  unit tests + integration tests against the bundled FFmpeg/ffprobe
scripts/                    Get-FFmpeg, Publish, Install, Uninstall, Test-Gui, New-AppIcon
third_party/ffmpeg          pinned FFmpeg binaries (downloaded by Get-FFmpeg.ps1; not committed)
```

## Limitations

- One file at a time, by design: no batch conversion, editing, normalization, effects, or playback.
- No codec settings in the UI; the defaults above are fixed.
- Cover art and chapters are not copied to the output.
- Protected (DRM) files are rejected, and so are files whose audio can't be decoded. Detection relies on FFmpeg's
  reports, so an unusual protected file may be described as "damaged" instead.
- AIFF output is limited to 4 GB; the app blocks the conversion and suggests WAV or FLAC instead. WAV switches to
  RF64 above 4 GB, which some older apps can't read.
- The FFmpeg build is GPLv3. See `THIRD-PARTY-NOTICES.md`.
