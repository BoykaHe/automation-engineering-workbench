using System.Reflection;

namespace TiaMcp.Adapters.Contracts;

public static class OpennessAssemblyNames
{
    public static AssemblyName V21Core => TiaRelease.Get(OpennessApi.SplitAssemblyRelease).CoreAssemblyIdentity;

    public static AssemblyName Sibling(AssemblyName core, string simpleName)
    {
        var sibling = new AssemblyName {
            Name = simpleName,
            Version = core.Version,
            CultureInfo = core.CultureInfo
        };
        sibling.SetPublicKeyToken(core.GetPublicKeyToken());
        return sibling;
    }
}
