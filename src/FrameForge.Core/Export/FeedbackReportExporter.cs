using System.Text;
using System.Text.Json;
using FrameForge.Core.Models;
using FrameForge.Core.Persistence;

namespace FrameForge.Core.Export;

public static class FeedbackReportExporter
{
    public static string BuildMarkdown(ProjectDocument doc)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Informe de Análisis — FrameForge");
        sb.AppendLine();
        sb.AppendLine($"- **Fecha**: {DateTimeOffset.Now:yyyy-MM-dd HH:mm}");
        sb.AppendLine($"- **Vídeo A**: {doc.Left.DisplayName ?? doc.Left.FilePath ?? "Sin cargar"}");
        sb.AppendLine($"- **Vídeo B**: {doc.Right.DisplayName ?? doc.Right.FilePath ?? "Sin cargar"}");

        if (doc.Sync.CanEnable)
        {
            sb.AppendLine($"- **Sincronización**: Ancla A = `{doc.Sync.AnchorLeft:F3}s` · Ancla B = `{doc.Sync.AnchorRight:F3}s` · Activa: {(doc.Sync.Enabled ? "Sí" : "No")}");
        }

        sb.AppendLine();
        sb.AppendLine($"## Notas de feedback ({doc.FeedbackNotes.Count})");
        sb.AppendLine();

        foreach (var note in doc.FeedbackNotes.OrderBy(n => n.Side).ThenBy(n => n.StartTime))
        {
            var sideLabel = note.Side == ViewerSide.Left ? "Visor A" : "Visor B";
            var range = note.EndTime.HasValue && note.EndTime.Value > note.StartTime
                ? $"{note.StartTime:F3}s – {note.EndTime.Value:F3}s"
                : $"{note.StartTime:F3}s";
            var status = note.Resolved ? "[Resuelta]" : "[Abierta]";

            sb.AppendLine($"### {status} {sideLabel} · `{range}` · {note.Category} ({note.Severity})");
            sb.AppendLine();
            sb.AppendLine(string.IsNullOrWhiteSpace(note.Comment) ? "_Sin comentario_" : note.Comment.Trim());
            sb.AppendLine();
            if (!string.IsNullOrWhiteSpace(note.SnapshotPath))
            {
                sb.AppendLine($"![Captura {note.Id}](snapshots/{note.Id}.png)");
                sb.AppendLine();
            }
        }

        return sb.ToString();
    }

    public static async Task ExportToDirectoryAsync(
        ProjectDocument doc,
        string outputDirectory,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(outputDirectory);
        var snapshotsDir = Path.Combine(outputDirectory, "snapshots");
        Directory.CreateDirectory(snapshotsDir);

        var markdown = BuildMarkdown(doc);
        await AtomicFileWriter.WriteAllTextAtomicAsync(
            Path.Combine(outputDirectory, "report.md"), markdown, keepBackup: false, ct).ConfigureAwait(false);

        var payload = new
        {
            exportedAt = DateTimeOffset.UtcNow,
            videoA = new { doc.Left.DisplayName, doc.Left.FilePath, doc.Left.Duration, fps = doc.Left.FrameRate.Value },
            videoB = new { doc.Right.DisplayName, doc.Right.FilePath, doc.Right.Duration, fps = doc.Right.FrameRate.Value },
            sync = doc.Sync,
            notes = doc.FeedbackNotes
        };
        var json = JsonSerializer.Serialize(payload, ProjectPersistenceService.JsonOptions);
        await AtomicFileWriter.WriteAllTextAtomicAsync(
            Path.Combine(outputDirectory, "report.json"), json, keepBackup: false, ct).ConfigureAwait(false);

        foreach (var note in doc.FeedbackNotes)
        {
            if (!string.IsNullOrWhiteSpace(note.SnapshotPath) && File.Exists(note.SnapshotPath))
            {
                var target = Path.Combine(snapshotsDir, $"{note.Id}.png");
                File.Copy(note.SnapshotPath, target, overwrite: true);
            }
        }
    }
}
