# Contributing to FrameForge

Contributions, bug reports, hardware feedback (AMD/Intel/macOS/Linux), and PRs are very welcome!

## Development Setup

1. Install [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0).
2. On Windows, run `.\scripts\fetch-native-deps.ps1` to download `libmpv-2.dll`, `ffmpeg.exe`, and `ffprobe.exe` into `native/win-x64/`.
3. On macOS/Linux, install `mpv` (`libmpv`) and `ffmpeg` via Homebrew or your system package manager.
4. Run `dotnet test FrameForge.sln -c Release` to verify everything compiles and passes.

## Architecture Boundaries

- **`FrameForge.Core`**: Pure immutable domain models, command history, sync math, persistence, reports. **No UI or native library dependencies.**
- **`FrameForge.Rendering`**: Pure `SkiaSharp` rendering & hit-testing shared identically by live preview, snapshots, and export. **No Avalonia dependencies.**
- **`FrameForge.Media`**: Native P/Invoke (`libmpv`, OpenAL) and FFmpeg/FFprobe pipelines.
- **`FrameForge.App`**: Avalonia UI 11 workspace, custom OpenGL/Skia controls, ViewModels, dialogs.

Please include unit tests for Core/Rendering logic changes and ensure `dotnet build -c Release` produces **0 warnings and 0 errors**.
