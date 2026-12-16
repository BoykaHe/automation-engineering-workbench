using System.Runtime.CompilerServices;

namespace TiaOpenness.Gui.Common;

/// <summary>
/// A record shown as one row of a list whose rows are rebuilt. Two rows are never equal, even with the same content: WPF finds the
/// automation peer of a row by equality through weak keys, and throws when an equal row that was replaced is collected meanwhile.
/// </summary>
public abstract record ListRow
{
    public virtual bool Equals(ListRow? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

/// <summary>
/// The rows of a list that is compared by content: equal content is always the same instance, also after the row was gone for a while.
/// The pool keeps the rows, so WPF never looks up one that was collected (see <see cref="ListRow"/>). For short lists with few contents.
/// </summary>
internal sealed class RowPool<T> where T : class
{
    private readonly System.Collections.Generic.HashSet<T> _rows = [];

    internal T Keep(T row)
    {
        if (_rows.TryGetValue(row, out var known)) return known;
        _rows.Add(row);
        return row;
    }
}
