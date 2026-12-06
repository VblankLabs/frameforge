using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using FrameForge.Core.Models;

namespace FrameForge.Core.Persistence;

public static class AtomicFileWriter
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> PathLocks = new(StringComparer.OrdinalIgnoreCase);

    public static async Task WriteAllTextAtomicAsync(
        string filePath,
        string content,
        bool keepBackup = true,
        CancellationToken cancellationToken = default)
    {
        var fullPath = Path.GetFullPath(filePath);
        var gate = PathLocks.GetOrAdd(fullPath, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            var tempPath = $"{fullPath}.{Guid.NewGuid():N}.tmp";
            try
            {
                await using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, useAsync: true))
                await using (var writer = new StreamWriter(fs, new UTF8Encoding(false)))
                {
                    await writer.WriteAsync(content.AsMemory(), cancellationToken).ConfigureAwait(false);
                    await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
                    await fs.FlushAsync(cancellationToken).ConfigureAwait(false);
                }

                if (keepBackup && File.Exists(fullPath))
                {
                    var backupPath = $"{fullPath}.bak";
                    File.Copy(fullPath, backupPath, overwrite: true);
                }

                File.Move(tempPath, fullPath, overwrite: true);
            }
            catch
            {
                TryDelete(tempPath);
                throw;
            }
        }
        finally
        {
            gate.Release();
        }
    }

    public static async Task DeleteSerializedAsync(string filePath, CancellationToken cancellationToken = default)
    {
        var fullPath = Path.GetFullPath(filePath);
        var gate = PathLocks.GetOrAdd(fullPath, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            TryDelete(fullPath);
        }
        finally
        {
            gate.Release();
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // Best-effort cleanup
        }
    }
}

public sealed record AutosaveDraft(DateTimeOffset SavedAt, ProjectDocument Project);

public sealed record UserPreferences
{
    public string Language { get; init; } = "auto";
    public string? RecordingsDirectory { get; init; }
    public Dictionary<AnnotationType, ToolStylePreference> ToolStyles { get; init; } = DefaultToolStyles();
    public List<StylePreset> StylePresets { get; init; } = DefaultPresets();
    public List<string> RecentProjects { get; init; } = [];
    public double SplitRatio { get; init; } = 0.5;
    public double TimelineHeight { get; init; } = 240;
    public double InspectorWidth { get; init; } = 320;

    public static Dictionary<AnnotationType, ToolStylePreference> DefaultToolStyles() => new()
    {
        [AnnotationType.Marker] = new("#F97316", 8),
        [AnnotationType.Text] = new("#F8FAFC", 42),
        [AnnotationType.Pencil] = new("#EF4444", 8),
        [AnnotationType.Arrow] = new("#38BDF8", 8),
        [AnnotationType.Ellipse] = new("#FACC15", 8),
        [AnnotationType.Check] = new("#22C55E", 10),
        [AnnotationType.Cross] = new("#EF4444", 10)
    };

    public static List<StylePreset> DefaultPresets() =>
    [
        new("preset-ivory", "Marfil", "#F8FAFC", 8, 42, true),
        new("preset-sky", "Azul niebla", "#7DD3FC", 8, 42, true),
        new("preset-sand", "Arena", "#FCD34D", 8, 42, true),
        new("preset-sage", "Salvia", "#86EFAC", 8, 42, true),
        new("preset-coral", "Coral", "#FB7185", 8, 42, true),
        new("preset-amber", "Ámbar", "#F97316", 10, 48, true)
    ];
}

public sealed class ProjectPersistenceService
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    private readonly string _appDataDirectory;

    public ProjectPersistenceService(string? appDataDirectory = null)
    {
        _appDataDirectory = appDataDirectory
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FrameForge");
    }

    public string AutosavePath(string? linkedProjectPath = null) =>
        !string.IsNullOrWhiteSpace(linkedProjectPath)
            ? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(linkedProjectPath))!, "autosave.ffproj")
            : Path.Combine(_appDataDirectory, "autosave.ffproj");

    public string PreferencesPath => Path.Combine(_appDataDirectory, "preferences.json");

    public async Task SaveProjectAsync(string filePath, ProjectDocument document, CancellationToken ct = default)
    {
        var json = JsonSerializer.Serialize(document, JsonOptions);
        await AtomicFileWriter.WriteAllTextAtomicAsync(filePath, json, keepBackup: true, ct).ConfigureAwait(false);
    }

    public async Task<ProjectDocument> LoadProjectAsync(string filePath, CancellationToken ct = default)
    {
        var fullPath = Path.GetFullPath(filePath);
        var info = new FileInfo(fullPath);
        if (!info.Exists) throw new FileNotFoundException("El archivo de proyecto no existe.", fullPath);
        if (info.Length > 64 * 1024 * 1024) throw new InvalidDataException("El proyecto supera el límite de 64 MB.");

        var json = await File.ReadAllTextAsync(fullPath, ct).ConfigureAwait(false);
        var baseDir = Path.GetDirectoryName(fullPath)!;

        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.TryGetProperty("format", out var fmt) && fmt.GetString() == "biblioteca-material")
        {
            throw new InvalidDataException("Este archivo es una ficha de Biblioteca. Usa «Exportar a editor» para generar un proyecto con vídeo.");
        }

        // Support native FrameForge v2 projects seamlessly
        if (doc.RootElement.TryGetProperty("version", out var ver) && ver.ValueKind == JsonValueKind.Number && ver.GetInt32() >= 2)
        {
            var loaded = JsonSerializer.Deserialize<ProjectDocument>(json, JsonOptions)
                ?? throw new InvalidDataException("No se pudo interpretar el proyecto FrameForge.");
            return ResolveRelativePaths(loaded, baseDir);
        }

        // Fallback compatibility for Biblioteca-generated JSON payloads (videos.left / videos.right)
        if (doc.RootElement.TryGetProperty("videos", out var videosEl))
        {
            var leftPath = TryExtractMediaPath(videosEl, "left", baseDir);
            var rightPath = TryExtractMediaPath(videosEl, "right", baseDir);
            return ProjectDocument.CreateEmpty() with
            {
                Left = leftPath is not null
                    ? VideoSlot.Empty(ViewerSide.Left) with { FilePath = leftPath, DisplayName = Path.GetFileName(leftPath) }
                    : VideoSlot.Empty(ViewerSide.Left),
                Right = rightPath is not null
                    ? VideoSlot.Empty(ViewerSide.Right) with { FilePath = rightPath, DisplayName = Path.GetFileName(rightPath) }
                    : VideoSlot.Empty(ViewerSide.Right)
            };
        }

        throw new InvalidDataException("El archivo JSON no es un proyecto FrameForge válido.");
    }

    public static IReadOnlyList<MissingMediaItem> FindMissingMedia(ProjectDocument doc)
    {
        var missing = new List<MissingMediaItem>();

        foreach (var side in new[] { ViewerSide.Left, ViewerSide.Right })
        {
            var slot = doc.GetSlot(side);
            if (!string.IsNullOrWhiteSpace(slot.FilePath) && !File.Exists(slot.FilePath))
            {
                missing.Add(new MissingMediaItem(
                    $"video:{side}",
                    "video",
                    side,
                    slot.DisplayName ?? Path.GetFileName(slot.FilePath),
                    slot.FilePath));
            }
        }

        foreach (var marker in doc.AudioMarkers)
        {
            if (string.IsNullOrWhiteSpace(marker.FilePath) || !File.Exists(marker.FilePath))
            {
                missing.Add(new MissingMediaItem(
                    $"audio:{marker.Id}",
                    "audio",
                    marker.Side,
                    marker.FileName,
                    marker.FilePath));
            }
        }

        return missing;
    }

    public async Task SaveAutosaveAsync(ProjectDocument document, string? linkedProjectPath = null, CancellationToken ct = default)
    {
        var draft = new AutosaveDraft(DateTimeOffset.UtcNow, document);
        var json = JsonSerializer.Serialize(draft, JsonOptions);
        await AtomicFileWriter.WriteAllTextAtomicAsync(AutosavePath(linkedProjectPath), json, keepBackup: false, ct).ConfigureAwait(false);
    }

    public async Task<AutosaveDraft?> ReadAutosaveAsync(string? linkedProjectPath = null, CancellationToken ct = default)
    {
        var path = AutosavePath(linkedProjectPath);
        if (!File.Exists(path)) return null;
        try
        {
            var json = await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
            return JsonSerializer.Deserialize<AutosaveDraft>(json, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    public Task ClearAutosaveAsync(string? linkedProjectPath = null, CancellationToken ct = default) =>
        AtomicFileWriter.DeleteSerializedAsync(AutosavePath(linkedProjectPath), ct);

    public async Task<UserPreferences> LoadPreferencesAsync(CancellationToken ct = default)
    {
        if (!File.Exists(PreferencesPath)) return new UserPreferences();
        try
        {
            var json = await File.ReadAllTextAsync(PreferencesPath, ct).ConfigureAwait(false);
            var loaded = JsonSerializer.Deserialize<UserPreferences>(json, JsonOptions) ?? new UserPreferences();
            // Ensure all tool keys exist even after upgrades
            var defaults = UserPreferences.DefaultToolStyles();
            foreach (var kv in defaults)
            {
                if (!loaded.ToolStyles.ContainsKey(kv.Key))
                    loaded.ToolStyles[kv.Key] = kv.Value;
            }
            if (loaded.StylePresets.Count == 0)
                loaded.StylePresets.AddRange(UserPreferences.DefaultPresets());
            return loaded;
        }
        catch
        {
            return new UserPreferences();
        }
    }

    public async Task SavePreferencesAsync(UserPreferences preferences, CancellationToken ct = default)
    {
        var json = JsonSerializer.Serialize(preferences, JsonOptions);
        await AtomicFileWriter.WriteAllTextAtomicAsync(PreferencesPath, json, keepBackup: false, ct).ConfigureAwait(false);
    }

    public static string? ParseBibliotecaLaunchArg(string[] args)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], "--biblioteca-project", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(args[i + 1]))
            {
                return Path.GetFullPath(args[i + 1]);
            }
        }
        if (args.Length == 1 && args[0].EndsWith(".ffproj", StringComparison.OrdinalIgnoreCase) && File.Exists(args[0]))
        {
            return Path.GetFullPath(args[0]);
        }
        return null;
    }

    private static ProjectDocument ResolveRelativePaths(ProjectDocument doc, string baseDir)
    {
        static string? ResolvePath(string? p, string dir) =>
            string.IsNullOrWhiteSpace(p) ? p : Path.IsPathRooted(p) ? p : Path.GetFullPath(Path.Combine(dir, p));

        return doc with
        {
            Left = doc.Left with { FilePath = ResolvePath(doc.Left.FilePath, baseDir) },
            Right = doc.Right with { FilePath = ResolvePath(doc.Right.FilePath, baseDir) },
            AudioMarkers = doc.AudioMarkers.Select(m => m with { FilePath = ResolvePath(m.FilePath, baseDir) ?? m.FilePath }).ToList(),
            FeedbackNotes = doc.FeedbackNotes.Select(n => n with { SnapshotPath = ResolvePath(n.SnapshotPath, baseDir) }).ToList()
        };
    }

    private static string? TryExtractMediaPath(JsonElement videosEl, string prop, string baseDir)
    {
        if (!videosEl.TryGetProperty(prop, out var slotEl)) return null;
        if (!slotEl.TryGetProperty("filePath", out var pathEl)) return null;
        var raw = pathEl.GetString();
        if (string.IsNullOrWhiteSpace(raw)) return null;
        return Path.IsPathRooted(raw) ? raw : Path.GetFullPath(Path.Combine(baseDir, raw));
    }
}
