<div align="center">

<img src="src/FrameForge.App/Assets/frameforge.png" alt="FrameForge Logo" width="84" />

# FrameForge

**Native GPU-accelerated A/B video comparison, frame-accurate annotation & review studio.**

Built with **.NET 9 · Avalonia UI 11 · `libmpv` (OpenGL FBO) · SkiaSharp · FFmpeg GPU · OpenAL Soft**

[![Release](https://img.shields.io/github/v/release/VblankLabs/frameforge?color=0284c7&style=flat-square)](https://github.com/VblankLabs/frameforge/releases/latest)
[![CI](https://img.shields.io/github/actions/workflow/status/VblankLabs/frameforge/ci.yml?branch=main&label=CI&style=flat-square)](https://github.com/VblankLabs/frameforge/actions/workflows/ci.yml)
[![License: GPL v3](https://img.shields.io/badge/License-GPLv3-22c55e?style=flat-square)](LICENSE)
[![Platform](https://img.shields.io/badge/Platform-Windows%20%7C%20Linux%20%7C%20macOS-475569?style=flat-square)](#download--run-windows-x64)

[Download Windows x64 Portable](https://github.com/VblankLabs/frameforge/releases/latest) · [Visual Tour](#visual-tour) · [Key Features](#key-features) · [Shortcuts](#essential-shortcuts)

</div>

<br />

![FrameForge — Synchronized A/B Video Comparison, Vector Telestration & Unified Skia Timeline](docs/screenshots/hero-ab-comparison.png)

<p align="center">
  <em>Real-time synchronized A/B basketball shot analysis (<code>⚓A 2.667s ↔ ⚓B 2.333s · 0.0 ms drift</code>), live SkiaSharp trajectory &amp; angle telestration with direct handles, unified NLE timeline with audio waveforms &amp; A–B loop ranges, and hardware-accelerated NVENC/GPU export.</em>
</p>

---

## What is FrameForge?

**FrameForge** lets you open **two videos side by side**, lock them on exact sync frames, draw **timed vector annotations** directly over the footage, attach **timestamped review notes & audio cues**, and export the annotated review (single viewer or **Side-by-Side A+B composite**) using your GPU.

It replaces slow browser-`<video>` tools with native hardware decoding for **4K, 60/120 fps, HEVC/H.265, AV1, ProRes, MKV, MOV, MXF, and 10-bit** footage:

- **Sports, Biomechanics & Esports Coaching** — Compare reference technique vs. athlete take frame-by-frame, trace motion arcs, loop key segments (`I`/`O`), and export annotated coaching clips.
- **Animation, VFX & Game-Dev Review** — Lock Draft v01 vs. Final v02 on exact frame anchors, mark silhouette/lighting notes with composite frame snapshots, and export Markdown/JSON review reports.
- **Side-by-Side QA & Video Production** — Inspect encode/color/compositing passes with smooth `1×–6×` GPU zoom/pan, exact frame-stepping, and an always-on-top **PiP** reference window.

---

## Visual Tour

### Structured Feedback Notes & Composite Snapshots
Attach categorized, severity-tagged feedback notes (`F`) with automatic composite frame captures (video + vector overlays baked in) and export complete **Markdown + JSON + snapshot** review reports.

![FrameForge — Feedback Notes & Composite Frame Snapshots](docs/screenshots/feedback-notes-review.png)

### Hardware-Accelerated Video Export (Single or Side-by-Side A+B)
Auto-detects **NVIDIA NVENC**, **Intel QuickSync**, **AMD AMF**, or **Apple VideoToolbox** (with automatic CPU fallback) and exports MP4, MOV, or WebM with pixel-identical SkiaSharp overlays, audio markers, speed ramps, zoom framing, and A–B loop trimming.

<p align="center">
  <img src="docs/screenshots/gpu-export-dialog.png" alt="FrameForge — GPU Hardware Export Dialog (NVENC / Side-by-Side A+B)" width="540" />
</p>

---

## Key Features

- **Dual A/B GPU Viewers (`libmpv` OpenGL FBO)**
  - Native hardware decoding (`d3d11va` / `nvdec` / `videotoolbox` / `vaapi`) with zero transcoding required.
  - Exact frame-stepping (`←/→` or `,/.`) and non-blocking *latest-wins* async scrubbing.
  - Smooth zero-allocation GPU zoom (`1×–6×`) and pan keeping vector annotations razor-sharp.
  - Standalone always-on-top **PiP Window** with seek, frame-step, mute, and live annotations.
- **Anchored A/B Synchronization**
  - Independent A/B sync anchors, selectable driver (A or B), live drift readout in milliseconds & frames, and smooth micro-speed lock during continuous playback.
- **Direct-Manipulation Vector Annotations (`SkiaSharp`)**
  - 9 tools (`1–9`): Cursor, Hand, Rectangle, In-Place Text (double-click to edit), Multi-stroke smoothed Pencil, Editable-endpoint Arrow, Ellipse, Check, and Cross.
  - 8 resize handles, rotation handle, multi-selection marquee, grouping/ungrouping, Z-order, opacity, quick color swatches, custom style presets, and resolution-scaled **Copy/Paste A↔B**.
  - Single unified Skia engine ensures **100% pixel parity** between live preview, snapshots, and exported video.
- **Full-Width Skia NLE Timeline (`60–120 fps`)**
  - Audio waveforms, async keyframe filmstrip thumbnails, 1-click clip drag, direct edge trimming, magnetic snapping with visual guides, `1×–64×` cursor-anchored zoom, horizontal scrollbar, and A–B loop ranges.
- **Audio Markers, Feedback Notes & Quick Capture**
  - Low-latency polyphonic audio triggers (`OpenAL Soft`) with independent mute/volume and live preview.
  - Structured feedback notes (category, severity, optional duration, composite frame capture) with **Markdown + JSON + snapshots** report export.
  - Crash-resilient screen & webcam recording via FFmpeg directly to disk (auto-loaded into Viewer B).
- **Hardware-Accelerated Export, Bilingual UI & Rock-Solid Persistence**
  - Export MP4/H.264, MOV/H.264, or WebM/VP9 with auto-detected GPU encoders (`NVENC`, `QuickSync`, `AMF`, `VideoToolbox`, CPU fallback) — single viewer or **Side-by-Side A+B** composite.
  - Instant live **English / Spanish (`EN` / `ES`)** interface switcher with automatic OS locale detection and `--lang en|es` CLI support.
  - Atomic `.ffproj` saves with automatic `.bak` backups, background autosave recovery, recent projects, missing-media relink, LRU cache management, and rolling crash logs.

---

## Download & Run (Windows x64)

1. Download **`FrameForge-1.1.0-win-x64-portable.zip`** from the [Releases](https://github.com/VblankLabs/frameforge/releases/latest) page.
2. Extract anywhere and launch **`FrameForge.exe`** — no `.NET`, `FFmpeg`, or `mpv` installation required.

> **Windows SmartScreen note:** Portable open-source builds are currently unsigned. Click *More info → Run anyway* on first launch, or verify the published `.sha256` checksum.

---

## Build from Source

Prerequisites: **.NET 9 SDK** (Windows / macOS / Linux).

```powershell
# 1. Fetch native binaries (libmpv-2.dll, ffmpeg.exe, ffprobe.exe on win-x64)
.\scripts\fetch-native-deps.ps1

# 2. Run all automated tests (Core, Rendering, and real FFmpeg/libmpv Media tests)
dotnet test FrameForge.sln -c Release

# 3. Run FrameForge
dotnet run --project src/FrameForge.App/FrameForge.App.csproj -c Release
```

### Build Portable Release Package (Windows x64)

```powershell
.\scripts\publish-win.ps1
```

Outputs `publish\win-x64\` and `publish\FrameForge-1.1.0-win-x64-portable.zip`.

---

## Essential Shortcuts

| Shortcut | Action |
| :--- | :--- |
| `Space` / `K` | Play / Pause (synced if Sync is ON) |
| `←` / `→` or `,` / `.` | Step 1 exact frame backward / forward |
| `Shift+←` / `Shift+→` | Jump ±1 second |
| `J` / `L` | Jump ±5 seconds |
| `I` / `O` / `P` | Set Loop In (A) / Out (B) / Clear Loop |
| `M` / `Shift+M` | Mute video / Mute audio markers |
| `1` – `9` | Cursor, Hand, Rect, Text, Pencil, Arrow, Ellipse, Check, Cross |
| `Ctrl+G` / `Ctrl+Shift+G` | Group / Ungroup selection |
| `Ctrl+C` / `Ctrl+V` / `Ctrl+D` | Copy / Paste (auto-scaled A↔B) / Duplicate |
| `F` | New Feedback Note with composite snapshot |
| `Ctrl+N` / `Ctrl+O` / `Ctrl+S` | New / Open / Save project |
| `?` | Open full keyboard shortcuts reference |

---

## License & Support

FrameForge is licensed under the **GNU General Public License v3.0 (GPL-3.0-or-later)**. See [LICENSE](LICENSE) and [THIRD-PARTY-LICENSES.txt](THIRD-PARTY-LICENSES.txt).

If FrameForge saves you time in coaching, review, or analysis, star the repository or consider supporting signed installers and macOS/Linux builds!

<sub>Demo sports footage shown in screenshots: <em>Basketball Shot Types and Shot Success</em> (PLOS ONE / University of Ljubljana Faculty of Sport, CC BY 4.0 via Wikimedia Commons).</sub>
