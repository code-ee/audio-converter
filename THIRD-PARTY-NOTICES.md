# Third-party components

Audio Converter bundles the following components in its installed folder.

## FFmpeg 9.1 (ffmpeg.exe, ffprobe.exe)

| | |
| --- | --- |
| Version | 9.1 (`9.1-essentials_build-www.gyan.dev`), win64, statically linked |
| Build | gyan.dev "essentials" release build. gyan.dev is one of the Windows build providers linked from the official download page, https://ffmpeg.org/download.html |
| Download (pinned) | https://github.com/GyanD/codexffmpeg/releases/download/9.1/ffmpeg-9.1-essentials_build.zip (gyan.dev's official GitHub release mirror) |
| SHA-256 | `b9bbbb3acece000cbeec994f856649354e52c773807841e78908374b24d658fd` (checked by `scripts\Get-FFmpeg.ps1`) |
| License | GNU General Public License v3 (the build uses `--enable-gpl --enable-version3`). The full text ships as `ffmpeg\LICENSE.txt`, and the build's component list as `ffmpeg\README.txt` |
| Source code | FFmpeg 9.1: https://ffmpeg.org/releases/ffmpeg-9.1.tar.xz · build scripts and component sources: https://www.gyan.dev/ffmpeg/builds/ |

Audio libraries in that build that this app uses:

- **LAME** (MP3 encoding): LGPL-2.0-or-later. https://lame.sourceforge.io/
- **libvorbis / libogg** (Vorbis encoding): BSD-3-Clause, Xiph.Org Foundation. https://xiph.org/vorbis/
- **libopus** (Opus encoding): BSD-3-Clause, Xiph.Org Foundation and contributors. https://opus-codec.org/
- FFmpeg's native AAC, FLAC, PCM, and WMA 2 encoders, plus all decoders, demuxers, and muxers: LGPL-2.1-or-later
  as part of FFmpeg, distributed here under the GPLv3 terms of the combined build.

FFmpeg is a trademark of Fabrice Bellard, originator of the FFmpeg project. This app is not affiliated with the
FFmpeg project or gyan.dev.

## .NET 10 runtime and WPF (self-contained)

| | |
| --- | --- |
| Version | Microsoft.NETCore.App and Microsoft.WindowsDesktop.App 10.0.15, published with .NET SDK 10.0.404 |
| License | MIT License, © .NET Foundation and Contributors. https://github.com/dotnet/runtime/blob/main/LICENSE.TXT and https://github.com/dotnet/wpf/blob/main/LICENSE.TXT |
| Third-party notices | https://github.com/dotnet/runtime/blob/main/THIRD-PARTY-NOTICES.TXT · https://github.com/dotnet/wpf/blob/main/THIRD-PARTY-NOTICES.TXT |

## Test-only dependencies (not shipped)

xUnit 2.9.3 and xunit.runner.visualstudio 3.1.4 (Apache-2.0); Microsoft.NET.Test.Sdk 17.14.1 (MIT).
