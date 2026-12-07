# Build and install a personal Windows 11 audio converter

Build a complete, working Windows 11 desktop application called **Audio Converter** for my personal use. Implement it in the current project, test it, publish a Release build, and install it for my current Windows user. Do the work; do not stop at a plan, mockup, code snippets, or installation instructions.

## 1. Scope and technical approach

This is a simple tool: select one local audio file, choose an output format, and convert it. Keep the interface intuitive and slightly polished, with a Windows 11 look and feel.

- Prefer C# with WPF on a currently supported .NET LTS release, using FFmpeg and ffprobe for conversion and inspection. Inspect the existing project and installed tools first; retain an appropriate existing stack if one is already established.
- Use a genuine desktop window with native file and folder dialogs. No browser, local web server, cloud service, account, subscription, or telemetry.
- Conversion must work offline after installation. Bundle the required FFmpeg/ffprobe binaries and application dependencies. Users should not have to install FFmpeg, edit PATH, run commands, open the IDE, or install a development SDK to use the finished app.
- Keep the implementation straightforward and maintainable. Separate conversion/process handling, filename generation, and GUI state enough to test them without introducing unnecessary architecture.
- This version converts one file at a time. Do not add batch conversion, a timeline, audio editing, recording, normalization, effects, or an integrated audio player.

## 2. Main workflow

1. Launch **Audio Converter** from the Start menu.
2. Drag one audio file from File Explorer onto a prominent drop area, or click **Choose audio file…** to select it with a native Windows file dialog.
3. Show the selected filename and useful information from ffprobe, such as duration, format, sample rate, and channels. Keep long paths readable using truncation plus a tooltip or an expandable detail.
4. Choose the destination format from a dropdown labeled **Output format**. Default to MP3 on first launch.
5. Show the destination folder and the exact proposed output filename before conversion. Default to the input file's folder each time a new input is selected. Include **Change folder…** so I can save elsewhere.
6. Click **Convert**. Display real progress when duration is known and an honest indeterminate progress indicator otherwise. Keep the GUI responsive and offer **Cancel**.
7. On success, clearly show the saved filename and location, with **Open file** and **Show in folder** actions. Let me immediately select another file or convert the same input to another format.

Use the same validation and conversion workflow for drag and drop and the file picker. If multiple files or a folder are dropped, explain that this version accepts one audio file at a time; do not silently choose an arbitrary file.

## 3. Supported audio formats

Include these output choices. Labels must distinguish the container/file extension from the codec where that matters:

| Dropdown label | Extension and filename token | Encoding |
| --- | --- | --- |
| MP3 | `.mp3`, `mp3` | MP3 using LAME |
| WAV | `.wav`, `wav` | Uncompressed PCM |
| FLAC | `.flac`, `flac` | FLAC lossless compression |
| M4A (AAC) | `.m4a`, `m4a` | AAC audio in an MPEG-4 audio container |
| AAC | `.aac`, `aac` | AAC audio in an ADTS container |
| OGG (Vorbis) | `.ogg`, `ogg` | Vorbis audio in an Ogg container |
| Opus | `.opus`, `opus` | Opus audio in an Ogg container |
| AIFF | `.aiff`, `aiff` | Uncompressed PCM |
| WMA | `.wma`, `wma` | Windows Media Audio 2 in an ASF container |

- Accept these formats as inputs too, including common aliases such as `.wave` and `.aif`, when the bundled engine can decode the actual content.
- Validate actual media content using ffprobe; a matching extension alone does not make a file valid. A renamed or corrupt file must fail gracefully.
- Choose a bundled FFmpeg build with the encoders, decoders, and muxers needed for all nine output choices. Confirm capabilities and test each choice. Do not ship a dropdown containing options that cannot work with the installed binaries.
- Keep codec settings out of the main workflow. Use sensible high-quality defaults: approximately 256 kbps for stereo MP3 and AAC, Vorbis quality 5, approximately 160 kbps for stereo Opus, 192 kbps for stereo WMA, and a normal FLAC compression level. Adapt bitrate where necessary for mono or codec restrictions and document the final defaults.
- Preserve sample rate, channel layout, and PCM precision where the destination supports them. Do not arbitrarily resample, normalize, or downmix. If compatibility requires changing sample rate, precision, or channel layout, explain the change clearly before converting. Use an appropriate PCM representation for WAV/AIFF and supported integer precision for FLAC rather than silently truncating everything to 16-bit.
- Include a short, unobtrusive explanation that converting lossy audio to WAV or FLAC does not restore lost quality, and re-encoding into another lossy format can reduce quality. Do not present lossless conversion as an audio enhancement.
- Preserve ordinary text metadata where the destination supports it. Handle unsupported metadata without crashing. Artwork preservation is optional; do not let an attached cover image cause an otherwise valid audio file to be rejected as a video.
- This is an audio converter. Clearly reject video files containing actual moving-image streams and files with no decodable audio. Do not add video-to-audio extraction or DRM circumvention. If an audio container has multiple audio streams, show a simple track selector only when needed rather than silently converting an arbitrary track.

## 4. Exact output naming and file safety

The normal output filename must be:

`<original filename without its final extension> (<format>).<new extension>`

Use the lowercase filename token from the table above inside parentheses, without a leading dot. Preserve the original stem, including spaces, punctuation, Unicode, earlier dots, and any existing parenthetical text. Do not alter or remove the source file.

Examples:

- `My Song.wav` → MP3 → `My Song (mp3).mp3`
- `Voice Recording.mp3` → FLAC → `Voice Recording (flac).flac`
- `Track.final.v2.flac` → M4A → `Track.final.v2 (m4a).m4a`
- `Piano.aif` → WAV → `Piano (wav).wav`

Handle name collisions automatically and safely. Keep the format token at the end of the stem by inserting a counter before it:

- `My Song (mp3).mp3`
- `My Song (2) (mp3).mp3`
- `My Song (3) (mp3).mp3`

The preview must reflect this rule. Recheck at commit time because another process could create a conflicting file after the preview. Never overwrite an existing file, including a source file, and never rely only on an initial existence check. Same-format input/output is allowed and still creates a separately named output.

Write to a uniquely named temporary file in the destination folder. Use the intended muxer explicitly or retain a valid media extension so a temporary suffix does not confuse FFmpeg. After successful conversion and validation, move/rename it to the available final name without overwrite. Failed or canceled conversions must not leave a misleading final output. Clean up only temporary files owned by this operation; never delete unrelated files.

## 5. Interface and interaction

- Use a compact, resizable window with clear spacing, readable typography, a subtle accent color, and a simple application icon.
- Prefer standard Windows-style controls, clear focus indicators, sensible keyboard navigation, accessible labels, and good behavior with display scaling and long filenames. Support the system theme where practical, including usable contrast.
- Make the drop area visibly respond to dragging a file over it. Use plain labels such as **Choose audio file…**, **Output format**, **Convert**, and **Cancel**.
- Keep Convert disabled until the selected file and destination are valid. Show validation/probing status without freezing the interface.
- While converting, prevent conflicting actions and duplicate conversions. If I close the window during conversion, ask whether to cancel and close; cancel and clean up correctly if I agree.
- Clearly distinguish idle, inspecting, ready, converting, canceled, successful, and failed states. Clear stale success/error messages when I start a new operation. A recoverable error must leave the app usable without restarting.
- If a newer selection replaces an earlier one while probing, discard stale probe results so they cannot overwrite the current file's state.

## 6. Errors and process handling

Show concise, actionable messages in the GUI for at least:

- Unsupported input, corrupt/empty input, or a file with no decodable audio.
- Video files, protected/encrypted files that cannot be decoded, and unsupported input codecs.
- Missing or broken conversion binaries or an unavailable output encoder.
- Files deleted, moved, or made unreadable after selection.
- An unwritable destination, insufficient disk space, a disconnected drive, or an invalid/overlong path.
- An FFmpeg failure, an invalid/empty output, or inability to finish saving the result.

Explain what happened and what I can do next. For example: **“This file does not contain readable audio. Choose a supported audio file.”** or **“Audio Converter cannot write to this folder. Choose another destination.”** Do not show a raw stack trace or a wall of FFmpeg output as the main error. Provide expandable/copyable technical details or a local log for diagnosis. Cancellation is a normal outcome, not an error.

Implementation requirements:

- Launch ffprobe and FFmpeg directly with structured arguments, such as `ProcessStartInfo.ArgumentList`, rather than building a shell command from filenames. Handle spaces, Unicode, quotes, and special characters correctly.
- Use absolute paths to the bundled binaries and assets, resolved relative to the installed application. Do not depend on the current working directory or a globally installed FFmpeg.
- Run probing/conversion asynchronously, hide console windows, read redirected stdout/stderr without deadlocks, and bound diagnostic buffers/logs.
- Use FFmpeg's machine-readable progress output for progress reporting. Do not fabricate progress with timers. Only show successful completion after the conversion process has exited successfully, the result is validated, and the final file is saved.
- Map only the intended audio stream. Do not accidentally include video, subtitles, or attachments in an audio-only output.
- Support cancellation during probing and conversion, stop the child process/process tree, and release file handles promptly. Use a sensible probe timeout, but do not impose a short total timeout on legitimate long conversions.
- Stream conversion through the engine; do not load an entire large audio file into application memory. Handle long recordings and supported large-file container limits clearly.
- Store any settings and diagnostic logs in an appropriate per-user app-data folder, outside the installed program folder. Keep the source file's folder as the default output location unless I explicitly choose a different destination for that conversion.

## 7. Verification before installation

Run meaningful automated tests for filename generation/collisions, format-to-codec/container mapping, argument handling, and cancellation/failure cleanup. Use real conversion integration tests with the actual bundled FFmpeg/ffprobe, not only mocked process results.

Generate small local audio fixtures as needed. Verify:

1. Every advertised output format can actually be produced and decoded. Inspect the real container, codec, duration, sample rate, and channel count; a renamed extension or nonempty file is not sufficient evidence.
2. Representative conversions in both directions, including WAV → MP3, MP3 → WAV, FLAC → M4A, M4A → WAV, and decoding each supported input format.
3. Duration is within a codec-appropriate tolerance and the result contains usable audio. For unchanged-precision PCM → FLAC → PCM, verify decoded audio samples match. Use appropriate checks for lossy codecs rather than expecting sample identity.
4. Exact output naming, names with multiple dots/spaces/Unicode/special characters, existing filename collisions, and same-format conversion. Confirm existing/source files remain untouched.
5. Corrupt input, unsupported input, inaccessible output, cancellation, and conversion failure recover cleanly without a bogus final output or orphaned conversion process.
6. Metadata-bearing files, audio with attached cover art, and a long recording do not break the workflow. Check any required resampling/downmix warning with a fixture that needs it.
7. The GUI's file picker and drag/drop paths both reach the working workflow. Check resizing, display scaling, progress, cancellation, success actions, and errors where desktop interaction is available.

Fix failures and repeat the relevant checks. Keep a short verification report with commands and observed results. Distinguish automated checks from manual GUI checks. If a check cannot be performed with the available tools, state that precisely; do not claim it passed.

## 8. Publish and actually install the finished application

After implementation is complete and the required checks pass, install the tested Release/publish build for my current Windows user as part of this task. Installation is explicitly requested; do not merely tell me how to install it.

1. For an ordinary executable/publish-folder application, copy the complete deployable application to:

   `%LOCALAPPDATA%\Programs\Audio Converter`

   Resolve the current user's actual folders rather than hardcoding a username. This per-user location avoids requiring an administrator installation. Preserve the source project and build outputs.

2. Publish for the machine's architecture, normally `win-x64`, with the runtime and dependencies needed to run independently of development tools. A self-contained .NET publish folder is appropriate. Include FFmpeg, ffprobe, icons, and required assets. Do not copy only the main executable if other files are needed.

3. Create or update a genuine Windows `.lnk` shortcut named **Audio Converter** in the current user's Start menu Programs folder, normally:

   `%APPDATA%\Microsoft\Windows\Start Menu\Programs\Audio Converter.lnk`

   Resolve the known folder through Windows APIs where practical. Point the shortcut to the installed executable with the correct working directory and icon. I must be able to press the Windows key, type **Audio Converter**, and launch the app. Do not pin it or create a desktop shortcut unless requested.

4. If this project already uses a proper installer or MSIX package, use its supported per-user installation and native Start menu registration instead. Copying an installer or package into a program folder does not count as installing it. Do not introduce a complex installer framework just for this tool.

5. Include repeatable install/update and uninstall scripts or supported installer commands. Reinstallation must update the same app and shortcut without duplicates. Preserve user settings and converted audio during updates and by default during uninstall. Never delete an entire shared parent directory or unrelated files.

6. Launch the **installed copy** through its shortcut and verify a core conversion workflow using the bundled tools. Confirm it works independently of the source checkout, development environment, and globally installed dependencies. If desktop interaction is available, verify Start menu search finds and launches it. Report exactly which checks you could not perform.

## 9. Deliverables and working style

Provide:

- Complete application source and project files.
- A tested Release/publish build and the installed working application.
- Reproducible build/publish/install/update/uninstall commands or scripts.
- A short README covering use, format defaults, output naming, build steps, and limitations.
- Meaningful tests and the verification results.
- A record of bundled dependency versions, download sources, and relevant license notices. Obtain Windows FFmpeg builds through a reputable source linked by FFmpeg's official download page and pin the chosen build for reproducibility.

Inspect the project and applicable instructions first, briefly state the approach, and then implement it. Make reasonable routine decisions without stopping for approval. Continue through testing, publishing, and the authorized per-user installation. Respect actual tool/permission restrictions; if a genuine blocker prevents an action, complete the independent work and clearly identify what remains.

At the end, report the installed executable path, Start menu display name, supported formats, default output location/naming, test results, any unverified manual checks, and exact update/uninstall commands. Do not describe the application as fully verified if you could not run it.

## Official references

Use current official documentation when resolving implementation details:

- FFmpeg formats: https://ffmpeg.org/ffmpeg-formats.html
- FFmpeg codecs: https://ffmpeg.org/ffmpeg-codecs.html
- FFmpeg command-line options: https://ffmpeg.org/ffmpeg.html
- FFmpeg general codec/format support: https://ffmpeg.org/general.html
- FFmpeg downloads: https://ffmpeg.org/download.html
- .NET publishing: https://learn.microsoft.com/en-us/dotnet/core/deploying/
- Windows known folders: https://learn.microsoft.com/en-us/windows/win32/shell/knownfolderid
- Start menu shortcuts: https://learn.microsoft.com/en-us/windows/win32/shell/how-to-add-shortcuts-to-the-start-menu
