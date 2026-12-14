using System;
using System.IO;
using System.Reflection;
using TiaMcp.Adapters.Contracts;

namespace TiaMcp.Adapters.Native.Optional;

internal static class OptionalAssemblyAdmission
{
    internal static HardwareAddressingReply Run(string release, string assembly, Func<HardwareAddressingReply> operation,
        Func<AssemblyName, Assembly>? load = null)
        => RunAs(release, assembly, operation, refusal => refusal, load);

    // The same admission for a facade with another reply type (Teamcenter): the typed refusal is converted by the caller.
    internal static T RunAs<T>(string release, string assembly, Func<T> operation, Func<HardwareAddressingReply, T> convert,
        Func<AssemblyName, Assembly>? load = null)
    {
        if (TiaRelease.Find(release) is { SplitAssemblies: true } row)
        {
            try { (load ?? Assembly.Load)(OpennessAssemblyNames.Sibling(row.CoreAssemblyIdentity, assembly)); }
            catch (FileNotFoundException)
            {
                /* swallow(probe-optional): expected resolution failures return a typed refusal before native calls. */
                var refusal = OptionalEngineeringCapabilities.Refusal(
                    "Official optional component is not installed: " + assembly + " is not in the selected PublicAPI folder.");
                refusal.Meta["unsupportedBy"] = "installation";
                return convert(refusal);
            }
            catch (Exception error) when (error is FileLoadException || error is BadImageFormatException)
            {
                /* swallow(probe-optional): load failures retain the native reason in a typed refusal before native calls. */
                var refusal = OptionalEngineeringCapabilities.LoadFailure(assembly, error);
                refusal.Meta["unsupportedBy"] = "installation";
                return convert(refusal);
            }
        }
        return operation();
    }
}
