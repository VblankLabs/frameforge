using FrameForge.Core.Models;

namespace FrameForge.Core.Commands;

public interface IEditorCommand
{
    string Label { get; }
    ProjectDocument Execute(ProjectDocument document);
    ProjectDocument Undo(ProjectDocument document);
}

public sealed class FunctionalCommand : IEditorCommand
{
    private readonly Func<ProjectDocument, ProjectDocument> _execute;
    private readonly Func<ProjectDocument, ProjectDocument> _undo;

    public string Label { get; }

    public FunctionalCommand(
        string label,
        Func<ProjectDocument, ProjectDocument> execute,
        Func<ProjectDocument, ProjectDocument> undo)
    {
        Label = label;
        _execute = execute;
        _undo = undo;
    }

    public ProjectDocument Execute(ProjectDocument document) => _execute(document);
    public ProjectDocument Undo(ProjectDocument document) => _undo(document);
}

/// <summary>
/// Manages the immutable ProjectDocument with O(1) structural-sharing Undo/Redo
/// and explicit gesture transactions (so drags create exactly one history entry).
/// </summary>
public sealed class ProjectHistoryStore
{
    private readonly int _maxHistory;
    private readonly List<IEditorCommand> _undoStack = [];
    private readonly List<IEditorCommand> _redoStack = [];
    private ProjectDocument? _transactionBaseline;
    private string? _transactionLabel;

    public ProjectDocument Document { get; private set; }
    public long Revision { get; private set; }
    public bool IsInTransaction => _transactionBaseline is not null;
    public bool CanUndo => _undoStack.Count > 0;
    public bool CanRedo => _redoStack.Count > 0;
    public string? NextUndoLabel => _undoStack.Count > 0 ? _undoStack[^1].Label : null;
    public string? NextRedoLabel => _redoStack.Count > 0 ? _redoStack[^1].Label : null;

    public event Action<ProjectDocument>? DocumentChanged;

    public ProjectHistoryStore(ProjectDocument? initial = null, int maxHistory = 200)
    {
        Document = initial ?? ProjectDocument.CreateEmpty();
        _maxHistory = Math.Max(10, maxHistory);
    }

    public void Reset(ProjectDocument document)
    {
        _transactionBaseline = null;
        _transactionLabel = null;
        _undoStack.Clear();
        _redoStack.Clear();
        Document = document;
        Revision++;
        DocumentChanged?.Invoke(Document);
    }

    /// <summary>
    /// Applies a transient or non-history mutation (e.g. zoom/pan or metadata hydration).
    /// </summary>
    public void ApplyWithoutHistory(Func<ProjectDocument, ProjectDocument> transform, bool markDirty = false)
    {
        var next = transform(Document);
        if (ReferenceEquals(next, Document) || next.Equals(Document)) return;
        Document = next;
        if (markDirty) Revision++;
        DocumentChanged?.Invoke(Document);
    }

    public void BeginTransaction(string label)
    {
        if (_transactionBaseline is not null) return;
        _transactionBaseline = Document;
        _transactionLabel = label;
    }

    public void UpdateTransaction(Func<ProjectDocument, ProjectDocument> transform)
    {
        var next = transform(Document);
        if (ReferenceEquals(next, Document) || next.Equals(Document)) return;
        Document = next;
        Revision++;
        DocumentChanged?.Invoke(Document);
    }

    public void CommitTransaction()
    {
        if (_transactionBaseline is null) return;
        var before = _transactionBaseline;
        var after = Document;
        var label = _transactionLabel ?? "Editar";
        _transactionBaseline = null;
        _transactionLabel = null;

        if (ReferenceEquals(before, after) || before.Equals(after)) return;

        PushCommand(new FunctionalCommand(label, _ => after, _ => before));
    }

    public void CancelTransaction()
    {
        if (_transactionBaseline is null) return;
        Document = _transactionBaseline;
        _transactionBaseline = null;
        _transactionLabel = null;
        Revision++;
        DocumentChanged?.Invoke(Document);
    }

    public void Execute(string label, Func<ProjectDocument, ProjectDocument> transform)
    {
        if (_transactionBaseline is not null)
        {
            UpdateTransaction(transform);
            return;
        }

        var before = Document;
        var after = transform(before);
        if (ReferenceEquals(before, after) || before.Equals(after)) return;

        Document = after;
        Revision++;
        PushCommand(new FunctionalCommand(label, _ => after, _ => before));
        DocumentChanged?.Invoke(Document);
    }

    public void ExecuteCommand(IEditorCommand command)
    {
        var next = command.Execute(Document);
        if (ReferenceEquals(next, Document) || next.Equals(Document)) return;
        Document = next;
        Revision++;
        PushCommand(command);
        DocumentChanged?.Invoke(Document);
    }

    public bool Undo()
    {
        if (_transactionBaseline is not null) CommitTransaction();
        if (_undoStack.Count == 0) return false;

        var cmd = _undoStack[^1];
        _undoStack.RemoveAt(_undoStack.Count - 1);
        Document = cmd.Undo(Document);
        _redoStack.Add(cmd);
        Revision++;
        DocumentChanged?.Invoke(Document);
        return true;
    }

    public bool Redo()
    {
        if (_redoStack.Count == 0) return false;

        var cmd = _redoStack[^1];
        _redoStack.RemoveAt(_redoStack.Count - 1);
        Document = cmd.Execute(Document);
        _undoStack.Add(cmd);
        Revision++;
        DocumentChanged?.Invoke(Document);
        return true;
    }

    private void PushCommand(IEditorCommand command)
    {
        _undoStack.Add(command);
        if (_undoStack.Count > _maxHistory)
            _undoStack.RemoveAt(0);
        _redoStack.Clear();
    }
}
