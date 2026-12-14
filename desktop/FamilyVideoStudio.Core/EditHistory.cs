namespace FamilyVideoStudio.Core;

/// <summary>
/// Undo and redo of draft edits (Ticket 13). Each entry is a snapshot of the state before or after an edit.
/// A new edit clears the redo steps.
/// </summary>
public sealed class EditHistory<T>
{
    private readonly Stack<T> _undo = new();
    private readonly Stack<T> _redo = new();

    public int UndoCount => _undo.Count;
    public int RedoCount => _redo.Count;

    /// <summary>Records the state before a new edit.</summary>
    public void Record(T before)
    {
        _undo.Push(before);
        _redo.Clear();
    }

    /// <summary>Returns the state to go back to and keeps <paramref name="current"/> for redo.</summary>
    public bool TryUndo(T current, out T previous)
    {
        if (!_undo.TryPop(out previous!)) return false;
        _redo.Push(current);
        return true;
    }

    /// <summary>Returns the state to go forward to and keeps <paramref name="current"/> for undo.</summary>
    public bool TryRedo(T current, out T next)
    {
        if (!_redo.TryPop(out next!)) return false;
        _undo.Push(current);
        return true;
    }

    /// <summary>Puts back an undo step whose restore failed, so nothing is lost.</summary>
    public void CancelUndo(T previous)
    {
        if (_redo.Count > 0) _redo.Pop();
        _undo.Push(previous);
    }

    /// <summary>Puts back a redo step whose restore failed.</summary>
    public void CancelRedo(T next)
    {
        if (_undo.Count > 0) _undo.Pop();
        _redo.Push(next);
    }

    public void Clear()
    {
        _undo.Clear();
        _redo.Clear();
    }
}
