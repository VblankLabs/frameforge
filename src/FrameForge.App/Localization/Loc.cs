using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using FrameForge.Core.Models;
using FrameForge.Rendering.Timeline;

namespace FrameForge.App.Localization;

/// <summary>
/// Live bilingual (EN / ES) localization service backed by a dynamic Avalonia ResourceDictionary.
/// Switching language updates every {DynamicResource ...} binding across all open windows immediately
/// without restarting the application.
/// </summary>
public static class Loc
{
    private static ResourceDictionary? _activeDict;

    public static string CurrentLanguage { get; private set; } = "en";
    public static bool IsSpanish => CurrentLanguage == "es";
    public static event Action? LanguageChanged;

    private static readonly Dictionary<string, (string En, string Es)> Strings = new(StringComparer.Ordinal)
    {
        // Window titles
        ["Win_MainTitle"] = ("FrameForge · Video Analysis & A/B Comparison Studio", "FrameForge · Editor de Análisis de Vídeo"),
        ["Win_ExportTitle"] = ("Export Video · FrameForge", "Exportar vídeo · FrameForge"),
        ["Win_ShortcutsTitle"] = ("Keyboard Shortcuts · FrameForge", "Atajos de teclado · FrameForge"),
        ["Win_PipTitle"] = ("FrameForge · PiP Viewer {0}", "FrameForge · PiP Visor {0}"),
        ["Win_FatalTitle"] = ("FrameForge — Error", "FrameForge — Error"),

        // Header & File controls
        ["Btn_New"] = ("New", "Nuevo"),
        ["Tip_New"] = ("New project (Ctrl+N)", "Nuevo proyecto (Ctrl+N)"),
        ["Btn_Open"] = ("Open", "Abrir"),
        ["Tip_Open"] = ("Open project (Ctrl+O)", "Abrir proyecto (Ctrl+O)"),
        ["Btn_Recent"] = ("Recent ▾", "Recientes ▾"),
        ["Tip_Recent"] = ("Recent projects", "Proyectos recientes"),
        ["Lbl_RecentProjects"] = ("Recent projects", "Proyectos recientes"),
        ["Lbl_NoRecentProjects"] = ("No recent projects yet", "Sin proyectos recientes todavía"),
        ["Btn_Save"] = ("Save", "Guardar"),
        ["Tip_Save"] = ("Save project (Ctrl+S)", "Guardar proyecto (Ctrl+S)"),
        ["Btn_SaveAs"] = ("Save As", "Copia"),
        ["Tip_SaveAs"] = ("Save As (Ctrl+Shift+S)", "Guardar como (Ctrl+Shift+S)"),
        ["Tip_Undo"] = ("Undo (Ctrl+Z)", "Deshacer (Ctrl+Z)"),
        ["Tip_Redo"] = ("Redo (Ctrl+Y)", "Rehacer (Ctrl+Y)"),

        // View modes & Sync bar
        ["Btn_ViewAB"] = ("A | B", "A | B"),
        ["Btn_ViewSingleA"] = ("Only A", "Solo A"),
        ["Btn_ViewSingleB"] = ("Only B", "Solo B"),
        ["Lbl_Sync"] = ("SYNC", "SYNC"),
        ["Tip_SetAnchorA"] = ("Set sync anchor at Viewer A current frame", "Fijar ancla en el fotograma actual de A"),
        ["Tip_SetAnchorB"] = ("Set sync anchor at Viewer B current frame", "Fijar ancla en el fotograma actual de B"),
        ["Tip_SyncDriver"] = ("Viewer driving synchronized playback", "Vídeo que dirige la sincronización"),
        ["Cmb_DriverA"] = ("A drives", "A dirige"),
        ["Cmb_DriverB"] = ("B drives", "B dirige"),
        ["Btn_SyncOn"] = ("Sync ON", "Sync ON"),
        ["Btn_SyncOff"] = ("Sync", "Sincronizar"),
        ["Btn_JumpAnchors"] = ("Go to anchors", "Ir a anclas"),
        ["Btn_Realign"] = ("Align", "Alinear"),
        ["Tip_ClearSync"] = ("Clear sync anchors", "Limpiar anclas"),
        ["Btn_AddNote"] = ("+ Note (F)", "+ Nota (F)"),
        ["Btn_Report"] = ("Report", "Informe"),
        ["Btn_ExportVideo"] = ("Export video", "Exportar vídeo"),
        ["Btn_Inspector"] = ("Inspector", "Inspector"),
        ["Tip_Shortcuts"] = ("Keyboard shortcuts (?)", "Atajos de teclado (?)"),
        ["Tip_SwitchLanguage"] = ("Switch interface language (EN / ES)", "Cambiar idioma de la interfaz (EN / ES)"),

        // Autosave banner
        ["Lbl_AutosaveFound"] = ("An unsaved autosave draft was found.", "Se encontró un borrador autoguardado sin confirmar."),
        ["Btn_RestoreDraft"] = ("Restore draft", "Restaurar borrador"),
        ["Btn_Discard"] = ("Discard", "Descartar"),

        // Left tool rail tooltips
        ["Tip_ToolCursor"] = ("Cursor / Select (1)", "Cursor / Seleccionar (1)"),
        ["Tip_ToolHand"] = ("Hand / Pan zoom (2)", "Mano / Desplazar zoom (2)"),
        ["Tip_ToolMarker"] = ("Rectangle (3)", "Rectángulo (3)"),
        ["Tip_ToolText"] = ("In-place Text (4)", "Texto in-place (4)"),
        ["Tip_ToolPencil"] = ("Freehand Pencil (5)", "Lápiz mano alzada (5)"),
        ["Tip_ToolArrow"] = ("Editable-endpoint Arrow (6)", "Flecha con extremos editables (6)"),
        ["Tip_ToolEllipse"] = ("Circle / Ellipse (7)", "Círculo / Elipse (7)"),
        ["Tip_ToolCheck"] = ("Checkmark (8)", "Marca de acierto (8)"),
        ["Tip_ToolCross"] = ("Cross (9)", "Marca de error / cruz (9)"),

        // Viewers A & B
        ["Lbl_DropPrompt"] = ("Drop a video here or click Import", "Arrastra un vídeo aquí o pulsa Importar"),
        ["Btn_Import"] = ("Import", "Importar"),
        ["Btn_Proxy"] = ("Proxy", "Proxy"),
        ["Tip_ProxyA"] = ("Generate smooth 1080p proxy for A", "Generar proxy fluido 1080p"),
        ["Tip_ProxyB"] = ("Generate smooth 1080p proxy for B", "Generar proxy fluido 1080p"),
        ["Btn_Pip"] = ("PiP", "PiP"),
        ["Tip_PipA"] = ("Open floating PiP window for A", "Abrir ventana flotante PiP de A"),
        ["Tip_PipB"] = ("Open floating PiP window for B", "Abrir ventana flotante PiP de B"),
        ["Lbl_ViewerAEmptyTitle"] = ("Viewer A · Reference", "Visor A · Referencia"),
        ["Lbl_ViewerAEmptySub"] = ("Drop a file (MP4, MOV, MKV, HEVC, AV1, ProRes…) or click Import", "Arrastra un archivo (MP4, MOV, MKV, HEVC, AV1, ProRes…) o pulsa Importar"),
        ["Lbl_ViewerBEmptyTitle"] = ("Viewer B · Comparison", "Visor B · Comparación"),
        ["Lbl_ViewerBEmptySub"] = ("Drop another video or record directly from the Record tab", "Arrastra otro vídeo o graba directamente desde la pestaña Grabar"),

        // Transport bar
        ["Tip_PrevFrame"] = ("Previous frame", "Fotograma anterior"),
        ["Tip_NextFrame"] = ("Next frame", "Fotograma siguiente"),
        ["Btn_ClearLoop"] = ("Clear", "Limpiar"),
        ["Tip_TimeRuler"] = ("Frame stopwatch", "Cronómetro de frames"),
        ["Tip_AddAudioA"] = ("Add audio marker on A", "Añadir marcador de audio en A"),
        ["Tip_AddAudioB"] = ("Add audio marker on B", "Añadir marcador de audio en B"),
        ["Tip_ResetView"] = ("Reset zoom & framing", "Restablecer zoom y encuadre"),
        ["Tip_MuteA"] = ("Mute / unmute Viewer A video audio (M)", "Silenciar / activar audio del vídeo A (M)"),
        ["Tip_MuteB"] = ("Mute / unmute Viewer B video audio (M)", "Silenciar / activar audio del vídeo B (M)"),
        ["Tip_VolA"] = ("Viewer A video volume", "Volumen vídeo A"),
        ["Tip_VolB"] = ("Viewer B video volume", "Volumen vídeo B"),
        ["Tip_MuteMarkersA"] = ("Mute / unmute Viewer A audio markers (Shift+M)", "Silenciar / activar marcadores de audio A (Shift+M)"),
        ["Tip_MuteMarkersB"] = ("Mute / unmute Viewer B audio markers (Shift+M)", "Silenciar / activar marcadores de audio B (Shift+M)"),
        ["Tip_MarkersVolA"] = ("Viewer A audio markers volume", "Volumen marcadores de audio A"),
        ["Tip_MarkersVolB"] = ("Viewer B audio markers volume", "Volumen marcadores de audio B"),

        // Unified Timeline
        ["Lbl_UnifiedTimeline"] = ("UNIFIED TIMELINE", "TIMELINE UNIFICADA"),
        ["Chk_ShowAB"] = ("Show A + B", "Mostrar A + B"),
        ["Chk_Snap"] = ("Snap", "Imán"),
        ["Btn_GroupSelection"] = ("Group selection", "Agrupar selección"),
        ["Btn_ZoomAll"] = ("Fit", "Todo"),
        ["Tip_TimelineScroll"] = ("Scroll zoomed timeline view", "Desplazar vista ampliada de la timeline"),

        // Inspector Tabs
        ["Tab_Selection"] = ("Selection", "Selección"),
        ["Tab_Notes"] = ("Notes", "Notas"),
        ["Tab_Audio"] = ("Audio", "Audio"),
        ["Tab_Media"] = ("Media", "Medios"),
        ["Tab_Record"] = ("Record", "Grabar"),

        // Tab 0: Selection & Style
        ["Lbl_AnnotationEditing"] = ("Annotation Editing", "Edición de anotaciones"),
        ["Lbl_QuickPresets"] = ("Quick Styles (Presets)", "Estilos rápidos (Presets)"),
        ["Wmk_NewPreset"] = ("New preset…", "Nuevo preset…"),
        ["Lbl_TimeInterval"] = ("Time interval", "Intervalo temporal"),
        ["Chk_Frames"] = ("Frames", "Fotogramas"),
        ["Lbl_Start"] = ("Start", "Inicio"),
        ["Lbl_End"] = ("End", "Fin"),
        ["Wmk_DurationSec"] = ("Duration (s)", "Duración (s)"),
        ["Btn_ApplyDuration"] = ("Apply duration", "Aplicar duración"),
        ["Btn_ScaleDown"] = ("Scale −10%", "Escala −10%"),
        ["Btn_ScaleUp"] = ("Scale +10%", "Escala +10%"),
        ["Lbl_Appearance"] = ("Appearance", "Apariencia"),
        ["Lbl_ColorHex"] = ("Color (#HEX)", "Color (#HEX)"),
        ["Lbl_StrokeFont"] = ("Stroke / Font (px)", "Grosor / Fuente (px)"),
        ["Lbl_Opacity"] = ("Opacity", "Opacidad"),
        ["Lbl_TextContent"] = ("Text content", "Contenido de texto"),
        ["Btn_Copy"] = ("Copy", "Copiar"),
        ["Btn_Duplicate"] = ("Duplicate", "Duplicar"),
        ["Btn_PasteOther"] = ("Paste to other viewer", "Pegar en otro visor"),
        ["Btn_Group"] = ("Group", "Agrupar"),
        ["Btn_Ungroup"] = ("Ungroup", "Desagrupar"),
        ["Btn_BringFront"] = ("Bring front", "Al frente"),
        ["Btn_SendBack"] = ("Send back", "Atrás"),
        ["Btn_Delete"] = ("Delete", "Eliminar"),

        // Tab 1: Feedback Notes
        ["Btn_NewNote"] = ("+ New note (F)", "+ Nueva nota (F)"),
        ["Btn_ExportReport"] = ("Export report", "Exportar informe"),
        ["Lbl_NoComment"] = ("(No comment)", "(Sin comentario)"),
        ["Lbl_StartSec"] = ("Start (s)", "Inicio (s)"),
        ["Lbl_OptionalEndSec"] = ("Optional end (s)", "Fin opcional (s)"),
        ["Wmk_DefaultPlus3s"] = ("+3s by default", "+3s por defecto"),
        ["Wmk_NoteComment"] = ("Write your review note…", "Escribe tu comentario de análisis…"),
        ["Chk_Resolved"] = ("Resolved", "Resuelta"),
        ["Btn_Recapture"] = ("Recapture", "Recapturar"),

        // Tab 2: Audio Markers
        ["Btn_AddAudioA"] = ("+ Audio on A", "+ Audio en A"),
        ["Btn_AddAudioB"] = ("+ Audio on B", "+ Audio en B"),
        ["Lbl_SelectedMarkerSettings"] = ("Selected marker settings", "Ajustes del marcador seleccionado"),
        ["Wmk_StartTimeSec"] = ("Start time (s)", "Tiempo inicio (s)"),
        ["Lbl_Volume"] = ("Volume", "Volumen"),
        ["Btn_PreviewSound"] = ("▶ Preview sound", "▶ Probar sonido"),
        ["Btn_DeleteMarker"] = ("Delete marker", "Eliminar marcador"),

        // Tab 3: Media Metadata & Relink
        ["Lbl_TechMetadata"] = ("Technical metadata (ffprobe)", "Metadatos técnicos (ffprobe)"),
        ["Lbl_ViewerA"] = ("Viewer A", "Visor A"),
        ["Lbl_ViewerB"] = ("Viewer B", "Visor B"),
        ["Lbl_NoVideoLoaded"] = ("No video loaded", "Sin vídeo cargado"),
        ["Lbl_Maintenance"] = ("Maintenance & diagnostics", "Mantenimiento y diagnóstico"),
        ["Btn_ClearCache"] = ("Clear cache", "Vaciar caché"),
        ["Btn_OpenLogs"] = ("Open logs", "Abrir logs"),
        ["Lbl_MissingFiles"] = ("Missing files (Relink)", "Archivos faltantes (Relink)"),
        ["Btn_Relink"] = ("Relink file", "Volver a vincular"),

        // Tab 4: Quick Recorder
        ["Lbl_NativeRecTitle"] = ("Native Quick Recorder (FFmpeg → Disk)", "Grabación rápida nativa (FFmpeg → Disco)"),
        ["Lbl_NativeRecDesc"] = ("Records screen or webcam straight to MKV/H.264 with zero RAM buildup and loads the take automatically into Viewer B.", "Graba pantalla o cámara directo a MKV/H.264 sin consumir RAM y carga automáticamente la toma en el Visor B."),
        ["Rad_Screen"] = ("Screen", "Pantalla"),
        ["Rad_Camera"] = ("Camera", "Cámara"),
        ["Chk_IncludeAudio"] = ("Include audio (camera/microphone)", "Incluir audio (cámara/micrófono)"),
        ["Lbl_RecFolder"] = ("Recordings folder", "Carpeta de grabaciones"),
        ["Btn_ChangeFolder"] = ("Change folder…", "Cambiar carpeta…"),
        ["Btn_RecordStart"] = ("● Record", "● Grabar"),
        ["Btn_RecordStop"] = ("■ Stop recording", "■ Detener grabación"),

        // Export Dialog
        ["Exp_Header"] = ("GPU-Accelerated Video Export", "Exportar vídeo con aceleración GPU"),
        ["Exp_Mode"] = ("Mode", "Modo"),
        ["Exp_ModeSingle"] = ("Active single viewer (A or B)", "Visor activo individual (A o B)"),
        ["Exp_ModeSideBySide"] = ("Side-by-Side Comparison (A + B)", "Comparación lado a lado (A + B)"),
        ["Exp_Format"] = ("Format", "Formato"),
        ["Exp_FmtMp4"] = ("MP4 · H.264 (GPU NVENC / CPU)", "MP4 · H.264 (GPU NVENC / CPU)"),
        ["Exp_FmtMov"] = ("MOV · H.264 (GPU NVENC / CPU)", "MOV · H.264 (GPU NVENC / CPU)"),
        ["Exp_FmtWebm"] = ("WebM · VP9 + Opus", "WebM · VP9 + Opus"),
        ["Exp_RangeOnly"] = ("Export marked A–B loop range only", "Exportar solo el rango A–B marcado"),
        ["Exp_RangeOnlyFmt"] = ("Export A–B range only ({0:F2}s – {1:F2}s · {2:F2}s)", "Exportar solo rango A–B ({0:F2}s – {1:F2}s · {2:F2}s)"),
        ["Exp_UseHardware"] = ("Use GPU hardware encoding when available", "Usar codificación acelerada por GPU cuando esté disponible"),
        ["Exp_DefaultStatus"] = ("Includes Skia annotations, notes, volume, playback rate, zoom/framing, and audio markers.", "Incluye anotaciones Skia, notas, volumen, velocidad, zoom/encuadre y marcadores de audio."),
        ["Btn_Cancel"] = ("Cancel", "Cancelar"),
        ["Btn_Close"] = ("Close", "Cerrar"),
        ["Exp_StartBtn"] = ("Choose destination & export", "Elegir destino y exportar"),
        ["Exp_DetectedEncoder"] = ("Detected encoder: {0}", "Codificador detectado: {0}"),
        ["Exp_PickerTitle"] = ("Export video", "Exportar vídeo"),
        ["Exp_Rendering"] = ("Rendering Skia overlays and encoding video…", "Renderizando overlays Skia y codificando vídeo…"),
        ["Exp_Progress"] = ("Exporting… {0:F0}%", "Exportando… {0:F0}%"),
        ["Exp_Done"] = ("Export complete: {0}", "Exportación completada: {0}"),
        ["Exp_BannerDone"] = ("Video exported to {0}", "Vídeo exportado en {0}"),
        ["Exp_Cancelled"] = ("Export cancelled (previous files preserved).", "Exportación cancelada (archivos previos conservados)."),
        ["Exp_Cancelling"] = ("Cancelling export…", "Cancelando exportación…"),

        // PiP Window
        ["Tip_PipMute"] = ("Mute PiP (M)", "Silenciar PiP (M)"),
        ["Btn_ClosePip"] = ("Close PiP", "Cerrar PiP"),

        // Shortcuts Dialog
        ["Sh_Header"] = ("Keyboard Shortcuts", "Atajos de teclado"),
        ["Sh_PlaybackTitle"] = ("Playback & Navigation", "Reproducción y Navegación"),
        ["Sh_PlaybackBody"] = (
            "Space / K — Play or pause (synced if Sync is ON)\n← / → or , / . — Step 1 exact frame backward / forward\nShift+← / Shift+→ — Jump ±1 second\nJ / L — Jump ±5 seconds\nBackspace — Return to start (0.0s)\n[ / ] — Decrease / increase playback speed\nI / O / P — Set Loop In (A), Out (B), clear A–B loop\nM / Shift+M — Mute video / mute audio markers",
            "Espacio / K — Reproducir o pausar (sincronizado si Sync está activo)\n← / → o , / . — Retroceder / avanzar 1 fotograma exacto\nShift+← / Shift+→ — Saltar ±1 segundo\nJ / L — Retroceder / avanzar 5 segundos\nBackspace — Volver al inicio (0.0s)\n[ / ] — Disminuir / aumentar velocidad de reproducción\nI / O / P — Marcar inicio A, marcar fin B, limpiar bucle A–B\nM / Shift+M — Silenciar vídeo / silenciar marcadores de audio"),
        ["Sh_ToolsTitle"] = ("Annotation Tools (1–9)", "Herramientas de Anotación (1–9)"),
        ["Sh_ToolsBody"] = (
            "1 Cursor (select, handles, rotate, double-click text) · 2 Hand (pan)\n3 Rectangle · 4 Text · 5 Pencil · 6 Arrow · 7 Ellipse · 8 Check · 9 Cross\nMouse wheel in viewer — Crisp GPU zoom (1×–6×) · Escape — Cancel drawing",
            "1 Cursor (seleccionar, handles, rotación, doble clic texto) · 2 Mano (pan)\n3 Rectángulo · 4 Texto · 5 Lápiz · 6 Flecha · 7 Elipse · 8 Acierto · 9 Cruz\nRueda del ratón en visor — Zoom nítido GPU (1×–6×) · Escape — Cancelar dibujo"),
        ["Sh_EditTitle"] = ("Editing, Timeline & Project", "Edición, Timeline y Proyecto"),
        ["Sh_EditBody"] = (
            "Ctrl+Z / Ctrl+Y (or Ctrl+Shift+Z) — Undo / Redo\nCtrl+C / Ctrl+V / Ctrl+D — Copy, paste to active viewer (scaled), duplicate\nCtrl+G / Ctrl+Shift+G — Group / ungroup annotations\nAlt+Arrows (Shift = 10px) — Nudge selection precisely\nDelete — Delete selection · F — New feedback note with snapshot\nCtrl+Wheel on timeline — Cursor-anchored zoom (1×–64×)\nCtrl+N / Ctrl+O / Ctrl+S / Ctrl+Shift+S — New, Open, Save, Save As",
            "Ctrl+Z / Ctrl+Y (o Ctrl+Shift+Z) — Deshacer / Rehacer\nCtrl+C / Ctrl+V / Ctrl+D — Copiar, pegar en visor activo (escalado), duplicar\nCtrl+G / Ctrl+Shift+G — Agrupar / desagrupar anotaciones\nAlt+Flechas (Shift = 10px) — Mover selección con precisión\nSupr — Eliminar selección · F — Nueva nota de feedback con captura\nCtrl+Rueda en timeline — Zoom temporal centrado en cursor (1×–64×)\nCtrl+N / Ctrl+O / Ctrl+S / Ctrl+Shift+S — Nuevo, Abrir, Guardar, Guardar como"),

        // Dynamic ViewModel & Code-behind strings
        ["Vm_UnsavedProject"] = ("Untitled project", "Proyecto sin guardar"),
        ["Vm_Saved"] = ("Saved", "Guardado"),
        ["Vm_UnsavedChanges"] = ("Unsaved changes", "Cambios sin guardar"),
        ["Vm_Saving"] = ("Saving…", "Guardando…"),
        ["Vm_SaveError"] = ("Save error", "Error al guardar"),
        ["Vm_ReadyBanner"] = ("FrameForge ready · GPU libmpv + SkiaSharp engine", "FrameForge listo · Motor GPU libmpv + SkiaSharp"),
        ["Vm_DetectingGpu"] = ("Detecting GPU…", "Detectando GPU..."),
        ["Vm_GpuEncoderFooter"] = ("GPU Encoder: {0}", "Encoder GPU: {0}"),
        ["Vm_CacheSizeFmt"] = ("Media cache (proxies/waveforms/thumbnails): {0}", "Caché multimedia (proxies/waveforms/miniaturas): {0}"),
        ["Vm_SyncUnconfigured"] = ("Not set", "Sin configurar"),
        ["Vm_SyncLocked"] = ("Synced", "Sincronizado"),
        ["Vm_SyncDriftFmt"] = ("Drift {0:+0.0;-0.0;0.0} ms", "Deriva {0:+0.0;-0.0;0.0} ms"),
        ["Vm_SyncTipUnconfigured"] = ("Set anchors A and B to enable sync", "Fija las anclas A y B para activar la sincronización"),
        ["Vm_SyncTipDetail"] = ("Drift: {0:+0.0;-0.0;0.0} ms ({1:+0.00;-0.00;0.00} f) · Tolerance: ±{2:F0} ms", "Deriva: {0:+0.0;-0.0;0.0} ms ({1:+0.00;-0.00;0.00} f) · Tolerancia: ±{2:F0} ms"),
        ["Vm_NoSelection"] = ("No selection (click in viewer or timeline)", "Sin selección (elige en el visor o timeline)"),
        ["Vm_GroupSelection"] = ("Active group ({0} items)", "Grupo activo ({0} elementos)"),
        ["Vm_MultiSelection"] = ("{0} annotations selected", "{0} anotaciones seleccionadas"),
        ["Vm_SingleSelection"] = ("Selected item ({0})", "Elemento seleccionado ({0})"),
        ["Vm_MpvInitError"] = ("Error initializing libmpv: {0}", "Error iniciando libmpv: {0}"),
        ["Vm_MpvMissing"] = ("libmpv-2.dll not found. Run scripts/fetch-native-deps.ps1 to enable GPU video.", "libmpv-2.dll no encontrado. Ejecuta scripts/fetch-native-deps.ps1 para habilitar vídeo GPU."),
        ["Vm_OpenedFromLibrary"] = ("Project opened: {0}", "Proyecto abierto desde Biblioteca: {0}"),
        ["Vm_LoadingFile"] = ("Loading {0}…", "Cargando {0}…"),
        ["Vm_LoadedNoProbe"] = ("Video loaded (without ffprobe metadata: {0})", "Vídeo cargado (sin metadatos ffprobe: {0})"),
        ["Vm_GeneratingProxy"] = ("Generating smooth 1080p proxy…", "Generando proxy fluido 1080p…"),
        ["Vm_ProxyActive"] = ("Smooth proxy active (export always uses the original video).", "Proxy fluido activo (la exportación siempre usa el vídeo original)."),
        ["Vm_ProxyError"] = ("Could not generate proxy: {0}", "No se pudo generar proxy: {0}"),
        ["Vm_CopiedAnnotations"] = ("{0} annotation(s) copied.", "{0} anotación(es) copiada(s)."),
        ["Vm_PresetApplied"] = ("Style «{0}» applied to tools.", "Estilo «{0}» aplicado a las herramientas."),
        ["Vm_PresetSaved"] = ("Style «{0}» saved.", "Estilo «{0}» guardado."),
        ["Vm_RecordingSaved"] = ("Recording saved and loaded in Viewer B: {0}", "Grabación guardada y cargada en Visor B: {0}"),
        ["Vm_RecordingEmpty"] = ("Recording stopped (no file generated).", "Grabación detenida (sin archivo generado)."),
        ["Vm_RecordingActive"] = ("Recording directly to disk…", "Grabando directamente a disco…"),
        ["Vm_RecordingError"] = ("Error starting recording: {0}", "Error al iniciar grabación: {0}"),
        ["Vm_ProjectSaved"] = ("Project saved (with .bak backup): {0}", "Proyecto guardado (con copia .bak): {0}"),
        ["Vm_ProjectSaveError"] = ("Error saving project: {0}", "Error guardando proyecto: {0}"),
        ["Vm_NewProjectCreated"] = ("New project created.", "Nuevo proyecto creado."),
        ["Vm_CacheCleared"] = ("Proxy, waveform, and thumbnail cache cleared.", "Caché de proxies, waveforms y miniaturas vaciada."),
        ["Vm_DraftRestored"] = ("Autosave draft restored; save to keep it.", "Borrador recuperado; guárdalo para conservarlo."),
        ["Vm_ReportExported"] = ("Report exported to {0}", "Informe exportado en {0}"),
        ["Vm_LanguageSwitched"] = ("Language switched to English.", "Idioma cambiado a Español."),

        // Confirm dialogs & pickers
        ["Dlg_UnsavedTitle"] = ("Unsaved changes", "Cambios sin guardar"),
        ["Dlg_UnsavedPrompt"] = ("There are unsaved changes. Save the project before {0}?", "Hay cambios sin guardar. ¿Quieres guardar el proyecto antes de {0}?"),
        ["Dlg_ActNewProject"] = ("creating a new project", "crear un nuevo proyecto"),
        ["Dlg_ActOpenProject"] = ("opening another project", "abrir otro proyecto"),
        ["Dlg_ActOpenRecent"] = ("opening this recent project", "abrir este proyecto reciente"),
        ["Dlg_ActCloseApp"] = ("closing FrameForge", "cerrar FrameForge"),
        ["Pick_OpenProject"] = ("Open FrameForge project", "Abrir proyecto FrameForge"),
        ["Pick_SaveProject"] = ("Save FrameForge project", "Guardar proyecto FrameForge"),
        ["Pick_ProjectFileType"] = ("FrameForge Project", "Proyecto FrameForge"),
        ["Pick_ImportVideo"] = ("Import video into Viewer {0}", "Importar vídeo en Visor {0}"),
        ["Pick_VideoFiles"] = ("Videos", "Vídeos"),
        ["Pick_AddAudio"] = ("Add audio marker", "Añadir marcador de audio"),
        ["Pick_AudioFiles"] = ("Audio", "Audio"),
        ["Pick_ReportFolder"] = ("Choose folder to export report", "Elegir carpeta para exportar informe"),
        ["Pick_RecordingsFolder"] = ("Choose recordings folder", "Elegir carpeta de grabaciones"),
        ["Pick_RelinkFile"] = ("Relink {0}", "Volver a vincular {0}"),
        ["Meta_Format"] = ("{0}\n{1}×{2} · {3:F3} fps ({4}/{5})\nCodec: {6} ({7}) · Audio: {8} ({9})\nDuration: {10:F2}s{11}{12}", "{0}\n{1}×{2} · {3:F3} fps ({4}/{5})\nCódec: {6} ({7}) · Audio: {8} ({9})\nDuración: {10:F2}s{11}{12}"),
        ["Meta_NoAudio"] = ("no audio", "sin audio"),
        ["Meta_ProxyNote"] = ("\nProxy active (exports from original)", "\nProxy activo (exporta desde original)"),

        // Built-in preset names
        ["Preset_ivory"] = ("Ivory", "Marfil"),
        ["Preset_sky"] = ("Mist Blue", "Azul niebla"),
        ["Preset_sand"] = ("Sand", "Arena"),
        ["Preset_sage"] = ("Sage", "Salvia"),
        ["Preset_coral"] = ("Coral", "Coral"),
        ["Preset_amber"] = ("Amber", "Ámbar"),
    };

    public static string ResolveLanguageCode(string? preference)
    {
        if (string.Equals(preference, "en", StringComparison.OrdinalIgnoreCase)) return "en";
        if (string.Equals(preference, "es", StringComparison.OrdinalIgnoreCase)) return "es";
        var ui = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        return string.Equals(ui, "es", StringComparison.OrdinalIgnoreCase) ? "es" : "en";
    }

    public static string? ParseLanguageLaunchArg(string[] args)
    {
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i].Equals("--lang", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                return args[i + 1];
            if (args[i].StartsWith("--lang=", StringComparison.OrdinalIgnoreCase))
                return args[i]["--lang=".Length..];
        }
        return null;
    }

    public static void SetLanguage(string? preferenceOrCode)
    {
        var resolved = ResolveLanguageCode(preferenceOrCode);
        CurrentLanguage = resolved;

        var app = Application.Current;
        if (app is not null)
        {
            var dict = new ResourceDictionary();
            foreach (var (key, pair) in Strings)
                dict[key] = resolved == "es" ? pair.Es : pair.En;

            if (_activeDict is not null)
                app.Resources.MergedDictionaries.Remove(_activeDict);

            app.Resources.MergedDictionaries.Add(dict);
            _activeDict = dict;
        }

        LanguageChanged?.Invoke();
    }

    public static string ToggleLanguage()
    {
        var next = IsSpanish ? "en" : "es";
        SetLanguage(next);
        return next;
    }

    public static string T(string key)
    {
        if (Strings.TryGetValue(key, out var pair))
            return IsSpanish ? pair.Es : pair.En;
        return key;
    }

    public static string F(string key, params object?[] args) =>
        string.Format(CultureInfo.CurrentCulture, T(key), args);

    public static TimelineLabels GetTimelineLabels() =>
        IsSpanish ? TimelineLabels.Spanish : TimelineLabels.English;

    public static StylePreset LocalizePreset(StylePreset preset)
    {
        if (!preset.IsBuiltIn) return preset;
        var key = preset.Id switch
        {
            "preset-ivory" => "Preset_ivory",
            "preset-sky" => "Preset_sky",
            "preset-sand" => "Preset_sand",
            "preset-sage" => "Preset_sage",
            "preset-coral" => "Preset_coral",
            "preset-amber" => "Preset_amber",
            _ => null
        };
        return key is null ? preset : preset with { Name = T(key) };
    }
}
