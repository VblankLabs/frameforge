# FrameForge

**GPU-accelerated video analysis and A/B comparison editor** built natively with **.NET 9, Avalonia UI 11, `libmpv` (OpenGL FBO), SkiaSharp, FFmpeg (NVENC/QSV/AMF/VideoToolbox), and OpenAL Soft**.

Designed for sports & technique breakdown, animation/VFX review, esports coaching, and side-by-side training feedback — with zero browser-`<video>` limitations and instant playback of 4K, HEVC, AV1, ProRes, MKV, MOV, and 10-bit footage.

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
- **Hardware-Accelerated Export & Rock-Solid Persistence**
  - Export MP4/H.264, MOV/H.264, or WebM/VP9 with auto-detected GPU encoders (`NVENC`, `QuickSync`, `AMF`, `VideoToolbox`, CPU fallback) — single viewer or **Side-by-Side A+B** composite.
  - Atomic `.ffproj` saves with automatic `.bak` backups, background autosave recovery, recent projects, missing-media relink, LRU cache management, and rolling crash logs.

---

## Download & Run (Windows x64)

1. Download **`FrameForge-1.0.0-win-x64-portable.zip`** from the [Releases](../../releases) page.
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

Outputs `publish\win-x64\` and `publish\FrameForge-1.0.0-win-x64-portable.zip`.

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
