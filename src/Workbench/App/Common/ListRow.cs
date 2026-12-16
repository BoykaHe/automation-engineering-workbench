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
