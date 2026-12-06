# FrameForge v1.0.0 — First Public Release

**FrameForge** is a native, GPU-accelerated video analysis and A/B comparison editor built with **.NET 9, Avalonia UI 11, `libmpv` (OpenGL FBO), SkiaSharp, FFmpeg, and OpenAL Soft**.

### Highlights
- **Dual A/B GPU playback (`libmpv`)**: opens H.264, HEVC/H.265, AV1, ProRes, MKV, MOV, MXF, and 10-bit footage directly on GPU with exact frame-stepping and non-blocking *latest-wins* async scrubbing.
- **Anchored A/B Sync**: set A/B frame anchors, choose driver side, monitor drift in ms/frames, and keep playback locked smoothly without seek stutter.
- **Unified SkiaSharp Vector Engine**: 9 annotation tools (`1–9`), direct resize/rotate/arrow-tip handles, in-place text editing, opacity, quick color swatches, Z-order, grouping, presets, and resolution-scaled Copy/Paste A↔B — with pixel-identical video export.
- **Full-Width Skia NLE Timeline (`60–120 fps`)**: audio waveforms, keyframe filmstrips, 1-click clip drag, direct edge trimming, magnetic snap guides, `1×–64×` zoom, scrollbar, and A–B loop ranges.
- **Complete Review Toolkit**: low-latency `OpenAL Soft` audio markers, structured feedback notes with composite snapshots + Markdown/JSON report export, native FFmpeg screen/webcam quick recorder, standalone always-on-top PiP window, and GPU-accelerated MP4/MOV/WebM export (single viewer or **Side-by-Side A+B**).
- **Portable & Zero-Setup**: self-contained Windows x64 archive bundling `.NET 9`, `libmpv`, `FFmpeg`, `FFprobe`, and `OpenAL Soft`.

### Quick Start (Windows x64)
1. Download `FrameForge-1.0.0-win-x64-portable.zip` below.
2. Extract and run `FrameForge.exe`.
3. Verify integrity optionally with the `.sha256` file.

*(Note: Unsigned open-source build — Windows SmartScreen may ask for confirmation on first run.)*
