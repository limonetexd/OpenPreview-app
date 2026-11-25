namespace OpenPreview.Editing;

/// <summary>What an <see cref="UndoManager"/> change means for the document's change count (NSDocument's change types).</summary>
public enum UndoChange { Done, Undone, Redone, Cleared }

/// <summary>
/// The subset of NSUndoManager the image document uses: one named action per step. An undo action registers its own
/// redo while it runs (so it lands on the redo stack), exactly like <c>registerUndo(withTarget:)</c> in ImageDocument.swift.
/// Action names come from reference/current/strings-UndoStrings.en.txt.
/// </summary>
public sealed class UndoManager
{
    private readonly List<(string Name, Action Action)> _undo = [];
    private readonly List<(string Name, Action Action)> _redo = [];

    public bool IsUndoing { get; private set; }
    public bool IsRedoing { get; private set; }
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public string? UndoActionName => CanUndo ? _undo[^1].Name : null;
    public string? RedoActionName => CanRedo ? _redo[^1].Name : null;

    /// <summary>Raised after every registration, undo, redo or clear.</summary>
    public event EventHandler<UndoChange>? Changed;

    /// <summary>Menu titles: "Undo Rotate Left", or plain "Undo" when there is nothing to undo.</summary>
    public string UndoMenuTitle => UndoActionName is { Length: > 0 } n ? $"Undo {n}" : "Undo";
    public string RedoMenuTitle => RedoActionName is { Length: > 0 } n ? $"Redo {n}" : "Redo";

    public void Register(string name, Action undo)
    {
        if (IsUndoing)
        {
            _redo.Add((name, undo));
            return;
        }
        _undo.Add((name, undo));
        if (!IsRedoing)
        {
            _redo.Clear();
            Changed?.Invoke(this, UndoChange.Done);
        }
    }

    public void Undo()
    {
        if (!CanUndo || IsUndoing || IsRedoing) return;
        var (_, action) = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        IsUndoing = true;
        try { action(); }
        finally { IsUndoing = false; }
        Changed?.Invoke(this, UndoChange.Undone);
    }

    public void Redo()
    {
        if (!CanRedo || IsUndoing || IsRedoing) return;
        var (_, action) = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        IsRedoing = true;
        try { action(); }
        finally { IsRedoing = false; }
        Changed?.Invoke(this, UndoChange.Redone);
    }

    public void RemoveAll()
    {
        _undo.Clear();
        _redo.Clear();
        Changed?.Invoke(this, UndoChange.Cleared);
    }
}
