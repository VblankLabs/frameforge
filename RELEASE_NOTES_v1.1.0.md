# FrameForge v1.1.0 — Live Bilingual UI (EN / ES) & FFmpeg 8+ Support

### What's New
- **Live Bilingual Interface (`EN` / `ES`)**:
  - Instant 1-click **`EN` / `ES`** language switcher in the top header — updates all open windows, dialogs (Export, PiP, Shortcuts), color presets, inspector labels, status bar, and Skia timeline track/clip labels immediately without restarting.
  - Automatic OS locale detection on first launch (Spanish on Spanish systems, English everywhere else), persisted in user preferences.
  - CLI override via `--lang en` or `--lang es`.
- **FFmpeg 8+ Export Compatibility**:
  - Upgraded the GPU/CPU video export pipeline to work seamlessly with FFmpeg 8+ (where `-filter_complex_script` was removed), while maintaining backwards compatibility with older FFmpeg versions via automatic `-/filter_complex` detection.
- **Updated Documentation & Visual Showcase**:
  - Refreshed README with full 1080p synchronized A/B showcase screenshots, Feedback Notes composite snapshot tour, and GPU Side-by-Side export preview.

### Quick Start (Windows x64)
1. Download `FrameForge-1.1.0-win-x64-portable.zip` below.
2. Extract anywhere and launch `FrameForge.exe` — no `.NET`, `FFmpeg`, or `mpv` installation required.
3. Verify integrity optionally with the `.sha256` file.

*(Note: Unsigned open-source build — Windows SmartScreen may ask for confirmation on first run.)*
