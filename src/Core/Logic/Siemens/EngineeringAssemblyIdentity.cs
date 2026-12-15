using System;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;

namespace TiaMcp.Logic.Siemens
{
    internal static class EngineeringAssemblyIdentity
    {
        internal static void RequireMatch(AssemblyName requested, AssemblyName actual, string path)
        {
            if (!string.Equals(requested.FullName, actual.FullName, StringComparison.OrdinalIgnoreCase))
                throw new FileLoadException("TIA Portal Openness assembly identity mismatch. Requested "
                    + requested.FullName + "; found " + actual.FullName + ". Select the matching engine and PublicAPI directory.", path);
        }
    }
}
