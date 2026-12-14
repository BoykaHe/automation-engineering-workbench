using System;
using System.IO;

namespace TiaMcp.Core.Security;

// Callers normalize paths and enforce their own volume and link policies. A prepared directory prefix
// already includes its separator. allowRoot additionally admits the exact root without that separator.
public static class PathContainment
{
    public static bool IsWithin(string path, string root, bool allowRoot, StringComparison comparison)
    {
        if (allowRoot && path.Equals(root, comparison)) return true;
        string prefix = root.Length > 0 && root[root.Length - 1] == Path.DirectorySeparatorChar ? root : root + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, comparison);
    }
}
