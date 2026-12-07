# Verification report

Date: 2026-12-06 · Machine: Windows 11 Home 10.0.26300, x64, 1920×1080 at 100 % scaling, dark theme ·
.NET SDK 10.0.404 (per-user install) · bundled FFmpeg 9.1 (gyan.dev essentials).
The machine-wide .NET install had only 6.0, and no FFmpeg was on `PATH`.

## 1. Automated tests (xUnit): 192 passed, 0 failed

```powershell
pwsh -File scripts\Publish.ps1      # runs: dotnet test tests\AudioConverter.Tests -c Release, then publishes
```

Result of the final run: `Passed! - Failed: 0, Passed: 192, Skipped: 0, Total: 192, Duration: 31 s`.

**Unit tests (102):** no FFmpeg involved.

| Area | What is checked |
| --- | --- |
| Output naming | The four spec examples; spaces, multiple dots, Unicode/emoji, `' & % ^ ; , = !`, existing parentheses, names without an extension; the counter goes before the token (`(2) (mp3)`); existing files and folders are skipped; a file created after the preview is not overwritten (atomic rename moves on to the next counter); same-format names never equal the source; names over 255 characters are rejected |
| Format mapping | Label, extension, token, muxer, and encoder for all nine formats; table order; MP3 is the default; the file dialog filter includes the aliases |
| Planner | Bitrate defaults (stereo/mono); PCM precision kept for WAV/AIFF (u8/s16/s24/s32/f32, lossy → s16); FLAC s16/s24, plus a notice for float/32-bit; 96 k → 48 k and 88.2 k → 44.1 k for MP3; 44.1 k → 48 k for Opus, with notes; 5.1 downmixed only for MP3/WMA; `5.1(side)` → `5.1` for Opus/Vorbis/AAC; lossless formats keep surround; quality notes for lossy sources; AIFF above 4 GB blocked; WAV uses RF64; MP3 bitrate cap at low sample rates |
| Arguments | Paths passed as single `file:` arguments; only the selected stream is mapped; `-vn -sn -dn -map_chapters -1`; explicit muxer; `-progress pipe:1`; stream-tag fallback for metadata |
| Parsers | FFmpeg `-progress` parsing (fraction, end, unknown duration); `-h encoder`, `-muxers`, `-layouts`; ffprobe JSON including cover-art detection; precision classification |
| View model | Idle start with MP3 and Convert disabled; ready state with a preview in the source folder; the preview reflects collisions; multiple files and folders rejected without inspection; **a stale probe result can't overwrite a newer selection**; an inspection error is recoverable; the destination resets for each new input; a missing destination disables Convert; success, then another format; a failure is recoverable and clears stale details; cancel; progress; multi-track selector; format remembered; a broken engine is reported |

**Integration tests (90):** these run the real bundled `ffmpeg.exe` and `ffprobe.exe` on fixtures generated with FFmpeg lavfi.

| Area | What is checked (all inspected with ffprobe, not inferred from extension or size) |
| --- | --- |
| Every output format (9) | Container `format_name`, codec, exactly one audio stream, 2 channels, sample rate (44.1 k; 48 k for Opus), decoded duration between 2.95 and 3.1 s for a 3 s source, mean volume above −30 dBFS, no temporary files left |
| Every input format (9) | Each format decoded back to WAV/FLAC with the right duration and audible content; the `.wave` and `.aif` aliases accepted |
| Representative pairs | WAV→MP3, MP3→WAV, FLAC→M4A, M4A→WAV, OGG→Opus, WMA→AIFF, AIFF→FLAC, AAC→WMA |
| Bit-exactness | 16-bit and 24-bit/96 kHz PCM → FLAC → WAV: decoded-sample MD5s identical; FLAC `bits_per_raw_sample` is 16 and 24 |
| Precision/rates | 24-bit → AIFF `pcm_s24be` at 96 kHz; float32 WAV → WAV `pcm_f32le` (sample-identical); 96 k → MP3 at 48 k, with the note; 5.1(side) → WMA stereo, with the note; → Opus and → FLAC keep 6 channels; mono stays mono for MP3/M4A/WMA/Opus |
| Metadata | Title and artist preserved for all nine output formats; Ogg stream-level tags carried into MP3 |
| Cover art | MP3 and FLAC with attached pictures are accepted as audio, and the output contains audio streams only |
| Multi-track | Two-track MKA: both tracks listed with language and title; converting track 2 yields its stereo/44.1 k audio |
| File names | Unicode/emoji, special characters, multiple dots, leading/double spaces, leading dash: exact output name, and the source's SHA-256 and timestamp unchanged |
| Collisions | An existing `My Song (mp3).mp3` is left untouched; outputs become `(2)` and `(3)`; same-format conversion creates a separate file; another destination folder works |
| Long recording | 1-hour file: progress updates are monotonic and end at 1.0; decoded duration 3599–3601 s |
| Rejections | Video MP4 → Video; random bytes `.mp3` → NotAudio; text file `.wav` → NotAudio; 0-byte → EmptyFile; PNG renamed `.mp3` → NotAudio; truncated FLAC → undecodable; missing file; locked file → Unreadable |
| Failures and cleanup | Cancel mid-conversion: prompt, the FFmpeg process has exited, only the source remains; a forced FFmpeg failure (bad encoder / bad option) leaves no output or temp file and gives a classified error; a folder with a write-deny ACL gives "Audio Converter cannot write to this folder. Choose another destination."; a disconnected drive (`Q:\`) gives DestinationUnavailable; a source deleted or changed after inspection is reported; missing `ffmpeg.exe`/`ffprobe.exe` gives ToolsMissing; a blocked plan never starts; a process-runner timeout kills the process |
| Engine capabilities | The bundled build reports every encoder and muxer needed by all nine formats |

## 2. Desktop GUI checks (automated with UI Automation and real mouse input): 17/17 passed

```powershell
powershell -ExecutionPolicy Bypass -File scripts\Test-Gui.ps1 -ExePath artifacts\publish\win-x64\AudioConverter.exe  # before install
powershell -ExecutionPolicy Bypass -File scripts\Test-Gui.ps1 -UseShortcut          # installed copy via the .lnk
powershell -ExecutionPolicy Bypass -File scripts\Test-Gui.ps1 -UseStartMenuSearch   # Win key, type "Audio Converter", Enter
```

All three runs passed every check. The final run used the final installed build launched through its shortcut.

| Check | Observed |
| --- | --- |
| Launch | Process path `%LOCALAPPDATA%\Programs\Audio Converter\AudioConverter.exe` (shortcut and Start search) |
| File picker (native Open dialog) | Selected `GUI Test Song.wav`; proposed `GUI Test Song (mp3).mp3` |
| Format change | Proposed name became `GUI Test Song (flac).flac` |
| Convert (FLAC) | Status "Conversion complete"; the file exists; ffprobe codec `flac` |
| Success actions | **Open file** and **Show in folder** shown; the preview advanced to `GUI Test Song (2) (flac).flac` |
| Drag and drop from File Explorer | Real mouse drag of `Dragged Ünïcødé song.wav` selected it and converted it to `Dragged Ünïcødé song (mp3).mp3` |
| Two files dragged together | Rejected: "Audio Converter accepts one audio file at a time. Drop or choose a single audio file." |
| Non-audio file | "This file does not contain readable audio. Choose a supported audio file." with a Technical details expander |
| Real progress | `1% · 1:57 of 2:00:00 → 3% · 3:55 of 2:00:00` on a 2-hour file |
| Cancel | "Conversion canceled"; no output or `.partial` file; no FFmpeg child process |
| Resize | The minimum size is enforced (440×460); a large size of 1100×900 works; content scrolls with the footer kept visible (screenshots reviewed) |
| Close during conversion | Confirmation dialog shown; after "Yes" the app exited, no partial file remained, and no FFmpeg process kept running |

Additional checks on the installed copy, launched through the shortcut from `C:\Windows` with `DOTNET_ROOT` unset:

- Loaded `hostfxr.dll`, `coreclr.dll`, `PresentationFramework*.dll`, and `wpfgfx_cor3.dll` all came from the install
  folder. The FFmpeg child process ran from `…\Audio Converter\ffmpeg\ffmpeg.exe`. A 10-minute FLAC converted to an MP3 with a
  600.0 s duration.
- **Show in folder** opened a File Explorer window on the output folder. Whether the file was highlighted could not
  be read through UI Automation.
- **Open file** launched the default handler (Windows Media Player), which opened the output file.
- Visual review of screenshots: idle, ready, converting, success, error, required-change notice (96 kHz 5.1 →
  MP3 shows the resample and downmix notes), minimum size, and large size.

## 3. Install, update, uninstall

| Step | Observed |
| --- | --- |
| `pwsh -File scripts\Install.ps1` | Installed to `%LOCALAPPDATA%\Programs\Audio Converter`. Shortcut `…\Start Menu\Programs\Audio Converter.lnk` → `AudioConverter.exe`, working directory = install folder, icon = the exe. HKCU Settings > Apps entry created |
| Reinstall (update) | "Updated Audio Converter 1.0.0"; one shortcut; no staging or backup folders left; `settings.json` and the log kept |
| `Uninstall.ps1` (default) | Shortcut, program folder, and registry entry removed; `%LOCALAPPDATA%\Audio Converter` kept; other folders in `%LOCALAPPDATA%\Programs` untouched |
| Reinstall after uninstall | Program and shortcut restored. This is the current state |

## 4. Not verified

- **Display scaling above 100 %.** The app declares Per-Monitor V2 DPI awareness and uses WPF's resolution-independent
  layout, but it was only run at 100 %; changing the system scale was out of scope.
- **Light theme and high-contrast themes.** The app follows the system theme through WPF Fluent `ThemeMode="System"`,
  but only dark mode was observed, because the system theme was not changed.
- **Real DRM-protected files** (e.g. protected WMA or M4P). None was available. The detection heuristics
  (`drms`/`enca` codec tags, DRM/encryption messages) and the generic "can't be decoded" path are covered by code
  and tests, but not with a real protected file.
- **A genuinely full disk.** The pre-conversion free-space check and the disk-full error mapping (`ERROR_DISK_FULL`,
  FFmpeg "No space left on device") are unit-tested; no volume was actually filled.
- **A physically disconnected drive mid-conversion.** A nonexistent drive letter was tested instead.
- **Keyboard-only operation** (Tab order, Ctrl+O, Esc to cancel) is implemented with standard WPF controls and key
  bindings but was not exercised by an automated check. Screen-reader output was not tested.
- **Files over 4 GB.** WAV/RF64 and the AIFF limit are covered by planner unit tests; no multi-gigabyte conversion was run.
