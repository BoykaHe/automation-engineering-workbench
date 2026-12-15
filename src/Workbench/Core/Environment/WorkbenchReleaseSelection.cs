using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TiaMcp.Versioning;

namespace TiaOpenness.Core.Environment
{
    public static class WorkbenchReleaseSelection
    {
        public static string DefaultKey(string? bundleRoot = null) => DefaultKey(bundleRoot, null);

        public static string DefaultKey(string? bundleRoot, IEnumerable<string>? installedVersions)
        {
            var root = bundleRoot ?? TiaMcp.Core.Protocol.Locations.BundleLayout.FindWorkbenchRoot(AppContext.BaseDirectory);
            var bundled = TiaVersionCatalog.Runnable.Where(v => root != null
                && File.Exists(TiaMcp.Core.Protocol.Locations.BundleLayout.WorkbenchHostPath(root, v.Key, root))
                && File.Exists(TiaMcp.Core.Protocol.Locations.BundleLayout.WorkerPath(root, v.Key))).Select(v => v.Key);
            return Select(installedVersions ?? OpennessLocator.FindAll().Select(i => i.Version).OfType<string>(), bundled);
        }

        public static string Select(IEnumerable<string> installedVersions, IEnumerable<string> bundledKeys)
        {
            var installed = new HashSet<string>(installedVersions, StringComparer.OrdinalIgnoreCase);
            var bundled = new HashSet<string>(bundledKeys, StringComparer.Ordinal);
            // With no installation or runtime, retain a catalogue selection so the environment page can explain repairs.
            // A release without a real-machine check is selected only when no verified one is available (ADR 0060).
            return (TiaVersionCatalog.SelectionOrder.FirstOrDefault(v => installed.Contains(v.ApiVersion)
                || installed.Contains(v.Key) || installed.Contains(v.DisplayName))
                ?? TiaVersionCatalog.SelectionOrder.FirstOrDefault(v => bundled.Contains(v.Key))
                ?? TiaVersionCatalog.SelectionOrder.First()).Key;
        }
    }
}
