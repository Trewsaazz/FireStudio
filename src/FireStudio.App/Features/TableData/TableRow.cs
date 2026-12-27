using System.ComponentModel;
using System.Windows.Data;

namespace FireStudio.App.Features.TableData;

// One row of a table data grid: the values as loaded (or blank, for a row just added in the
// grid), plus whatever cell edits, and new/deleted state, are still staged and not yet committed.
public sealed class TableRow : INotifyPropertyChanged
{
    private readonly object?[] _values;
    private readonly object?[]? _original; // Null for a row added in the grid; never loaded.
    private readonly HashSet<int> _dirty = [];

    public TableRow(object?[] values, bool isNew)
    {
        _values = values;
        _original = isNew ? null : (object?[])values.Clone();
        IsNew = isNew;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool IsNew { get; }

    public bool IsDeleted { get; private set; }

    // True while Commit would need to send something for this row: it's new, marked for
    // deletion, or has edited cells.
    public bool IsDirty => IsNew || IsDeleted || _dirty.Count > 0;

    public object? this[int index]
    {
        get => _values[index];
        set
        {
            if (ValueEquals(_values[index], value))
                return;

            _values[index] = value;
            if (_original is not null && ValueEquals(value, _original[index]))
                _dirty.Remove(index);
            else
                _dirty.Add(index);
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(Binding.IndexerName));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsDirty)));
        }
    }

    private static bool ValueEquals(object? left, object? right) =>
        left is byte[] leftBytes && right is byte[] rightBytes
            ? leftBytes.AsSpan().SequenceEqual(rightBytes)
            : Equals(left, right);

    public bool IsColumnDirty(int index) => _dirty.Contains(index);

    public object?[] CloneValues() => (object?[])_values.Clone();

    public int[] DirtyColumns() => [.. _dirty];

    public void RestoreState(object?[] values, bool isDeleted, IEnumerable<int> dirtyColumns)
    {
        Array.Copy(values, _values, Math.Min(values.Length, _values.Length));
        IsDeleted = isDeleted;
        _dirty.Clear();
        foreach (var c in dirtyColumns)
            _dirty.Add(c);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(Binding.IndexerName));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsDeleted)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsDirty)));
    }

    // The value as loaded, before any edit - what a WHERE clause targets, even if the column
    // itself was since edited. Null for a row that was never loaded (IsNew).
    public object? Original(int index) => _original?[index];

    // Flips whether this row is staged for deletion. Calling it again undoes the delete.
    public void ToggleDeleted()
    {
        IsDeleted = !IsDeleted;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsDeleted)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsDirty)));
    }

    // Discards every staged edit and the deleted flag, restoring the row to how it was loaded.
    // Meaningless for a new row - the caller removes those from Rows instead (see Rollback).
    public void Reset()
    {
        if (_original is null)
            return;

        foreach (var index in _dirty)
            _values[index] = _original[index];
        _dirty.Clear();
        IsDeleted = false;

        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(Binding.IndexerName));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsDeleted)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsDirty)));
    }
}
