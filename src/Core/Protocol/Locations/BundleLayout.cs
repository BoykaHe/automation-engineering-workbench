#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TiaMcp.Versioning;
using TiaMcp.Core.Security;

namespace TiaMcp.Core.Protocol.Locations
{
#if TIA_CORE_PROTOCOL
    public enum BundleResource
#else
    internal enum BundleResource
#endif
    {
        PackageManifest,
        DeliveryManifest,
        OpennessGuides,
        OpennessProvenance,
        V21EcosystemCatalog,
        PlcToolsBridge,
        SimaticMlDecodeBridge,
        WriteGuardExecutable,
        PluginLauncherExecutable,
        Updater,
        Templates
    }

#if TIA_CORE_PROTOCOL
    public sealed class BundleResourceUnavailableException : IOException
#else
    internal sealed class BundleResourceUnavailableException : IOException
#endif
    {
        public string Resource { get; }
        public BundleResourceUnavailableException(string resource)
            : base("RESOURCE_UNAVAILABLE: Expected bundle resource at " + resource) { Resource = resource; }
    }

    // All linked copies share the startup selection using only BCL values.
#if TIA_CORE_PROTOCOL
    public static class BundleLayout
#else
    internal static class BundleLayout
#endif
    {
        private const string SelectionKey = "TiaOpenness.Shared.BundleLayout.v4";

        public static string ExtractRootOption(string[] args, out string[] remaining)
        {
            string root = null;
            var rest = new List<string>();
            for (int i = 0; i < args.Length; i++)
            {
                if (!string.Equals(args[i], "--bundle-root", StringComparison.OrdinalIgnoreCase))
                { rest.Add(args[i]); continue; }
                if (root != null) throw new ArgumentException("Repeated option: --bundle-root.");
                if (++i == args.Length || string.IsNullOrWhiteSpace(args[i]) || args[i].StartsWith("--", StringComparison.Ordinal))
                    throw new ArgumentException("--bundle-root requires an absolute path.");
                root = args[i];
                if (!IsAbsolute(root)) throw new ArgumentException("--bundle-root requires an absolute path: " + root);
            }
            remaining = rest.ToArray();
            return root;
        }

        public static string Initialize(string baseDirectory, string explicitRoot = null)
        {
            var root = ResolveRoot(baseDirectory, explicitRoot, Environment.GetEnvironmentVariable("TIA_MCP_BUNDLE_ROOT"));
            if (root == null) throw new BundleResourceUnavailableException(Combine(baseDirectory, RelativePath(BundleResource.PackageManifest)));
            AppDomain.CurrentDomain.SetData(SelectionKey, root);
            Environment.SetEnvironmentVariable("TIA_MCP_BUNDLE_ROOT", root);
            return root;
        }

        // The root launcher is not the GUI image. Development hosts pair only
        // with the GUI from the same checkout and build configuration.
        public static string WorkbenchControlImagePath(string root, string baseDirectory)
        {
            foreach (var configuration in DevelopmentOutput.Configurations)
                foreach (var anchor in new[] { DevelopmentOutput.FoundationHost, DevelopmentOutput.FoundationHostTests })
                    if (SameRoot(FromAnchor(new DirectoryInfo(Path.GetFullPath(baseDirectory)), anchor.Folder(configuration)), root))
                        return Combine(root, DevelopmentOutput.WorkbenchApp.Folder(configuration) + "/TiaOpenness.exe");
            return Combine(root, "runtime/studio/TiaOpenness.exe");
        }

        // Development output folders: the only place in this class that knows the artifacts/bin/<project>[.<release>]/<pivot>
        // shape (eng/msbuild/ArtifactsOutput.props; pivot = lowercase configuration). Every development anchor below reads it from here.
        private sealed class DevelopmentOutput
        {
            public static readonly string[] Configurations = { "release", "debug" };
            public static readonly DevelopmentOutput PlcWorker = new DevelopmentOutput("TiaMcp.PlcWorker", true);
            public static readonly DevelopmentOutput WorkbenchApp = new DevelopmentOutput("TiaOpenness.Gui");
            public static readonly DevelopmentOutput FoundationHost = new DevelopmentOutput("TiaMcp.FoundationHost");
            public static readonly DevelopmentOutput Harness = new DevelopmentOutput("TiaMcp.Harness");
            public static readonly DevelopmentOutput FoundationHostTests = new DevelopmentOutput("TiaMcp.FoundationHost.Tests");
            public static readonly DevelopmentOutput[] WorkbenchTests =
            {
                new DevelopmentOutput("TiaOpenness.Core.Tests"),
                new DevelopmentOutput("TiaOpenness.Gui.Tests"),
                new DevelopmentOutput("TiaOpenness.Configuration.Tests")
            };

            private readonly string project;
            private readonly bool releaseKeyed;

            private DevelopmentOutput(string project, bool releaseKeyed = false)
            {
                this.project = project;
                this.releaseKeyed = releaseKeyed;
            }

            public string Folder(string configuration, string releaseKey = null)
            {
                return "artifacts/bin/" + project + (releaseKeyed ? "." + releaseKey : "") + "/" + configuration;
            }
        }

        public static string RequireRoot(string baseDirectory, string explicitRoot = null)
        {
            return FindRoot(baseDirectory, explicitRoot)
                ?? throw new BundleResourceUnavailableException(Combine(baseDirectory, RelativePath(BundleResource.PackageManifest)));
        }

        // Update commands describe the host installation, never its session worker directory.
        public static string FindInstallRoot(string hostBaseDirectory, string explicitRoot = null)
        {
            var root = FindRoot(hostBaseDirectory, explicitRoot);
            if (root == null) return null;
            var directory = new DirectoryInfo(hostBaseDirectory);
            if (!string.Equals(directory.Parent?.FullName, Path.Combine(root, "runtime"), StringComparison.OrdinalIgnoreCase)
                || !TiaVersionCatalog.Runnable.Any(v => string.Equals(v.RuntimeDirectory, directory.Name, StringComparison.OrdinalIgnoreCase)))
                return null;
            // A checkout's own runtime/vK (release chain, check-all) is a development layout, not an installed bundle:
            // only a package places the updater in runtime/tools, and no package carries the package map or eng/msbuild/Version.props
            // (the package-mode rule of prepare). Packages are unaffected; the development layout answers like the bin layout.
            if (!File.Exists(Combine(root, RelativePath(BundleResource.Updater))) && IsCheckoutFolder(root))
                return null;
            RequirePath(root, "manifest/delivery.json");
            return root;
        }

        // Pure selection inputs support the complete precedence matrix without process mutations.
        public static string ResolveRoot(string baseDirectory, string explicitRoot, string environmentRoot)
        {
            string configured = explicitRoot ?? environmentRoot;
            if (configured != null)
            {
                if (!IsAbsolute(configured)) throw new ArgumentException("Bundle root must be an absolute path: " + configured);
                var marker = Combine(configured, RelativePath(BundleResource.PackageManifest));
                if (!Directory.Exists(configured) || !File.Exists(marker)) throw new BundleResourceUnavailableException(marker);
                return configured;
            }
            return FindAnchorRoot(baseDirectory);
        }

        private static bool IsAbsolute(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path)) return false;
            string prefix = Path.GetPathRoot(path);
            return Path.DirectorySeparatorChar != '\\' || prefix.Length >= 3;
        }

        // BundleLayoutChecks checks this table against Git and the delivery resource list.
        private static readonly Dictionary<BundleResource, string> ResourcePaths =
            new Dictionary<BundleResource, string>
            {
                { BundleResource.PackageManifest, "manifest/package-manifest.json" },
                { BundleResource.DeliveryManifest, "manifest/delivery.json" },
                { BundleResource.OpennessGuides, "reference/siemens-openness/skills" },
                { BundleResource.OpennessProvenance, "reference/siemens-openness/UPSTREAM.json" },
                { BundleResource.V21EcosystemCatalog, "reference/v21-ecosystem.json" },
                { BundleResource.PlcToolsBridge, "scripts/ecosystem/plc_tools_bridge.py" },
                { BundleResource.SimaticMlDecodeBridge, "scripts/ecosystem/simaticml_decode_bridge.py" },
            { BundleResource.WriteGuardExecutable, "runtime/tools/TiaMcp.WriteGuard.exe" },
                { BundleResource.PluginLauncherExecutable, "runtime/tools/TiaMcp.PluginLauncher.exe" },
                { BundleResource.Updater, "runtime/tools/TiaMcp.Updater.exe" },
                { BundleResource.Templates, "templates" }
            };

        public static string RelativePath(BundleResource resource)
        {
            return ResourcePaths[resource];
        }

        // A source checkout keeps these package folders under content/ (eng/release/package-map.json rows; a release-tool
        // test pins this literal to them). Installed packages carry them at the root.
        private static readonly string[] ContentFolders = { "templates", "hooks", "plugin", "reference", "scripts/ecosystem", "scripts/operations" };

        // The package map is the development marker: the mapping depends on it and no package ever carried it
        // (older packages did ship TiaPortalOpenness.slnx, so the solution file cannot mark a checkout).
        public static bool IsDevelopmentRoot(string root)
        {
            return !string.IsNullOrWhiteSpace(root) && File.Exists(Path.Combine(root, "eng", "release", "package-map.json"));
        }

        // Package-relative path -> file system path under the selected root, for both layouts.
        public static string ResolvePath(string root, string relative)
        {
            relative = relative.Replace('\\', '/');
            if (IsDevelopmentRoot(root))
                foreach (var folder in ContentFolders)
                    if (relative == folder || relative.StartsWith(folder + "/", StringComparison.Ordinal))
                        return Combine(root, "content/" + relative);
            return Combine(root, relative);
        }

        public static string FindResource(BundleResource resource, string baseDirectory, string explicitRoot = null)
        {
            var relative = RelativePath(resource);
            var root = FindRoot(baseDirectory, explicitRoot);
            if (root == null) return null;
            var path = ResolvePath(root, relative);
            bool directory = resource == BundleResource.OpennessGuides || resource == BundleResource.Templates;
            return (directory ? Directory.Exists(path) : File.Exists(path)) ? path : null;
        }

        public static string FindRoot(string baseDirectory, string explicitRoot = null)
        {
            if (explicitRoot == null && AppDomain.CurrentDomain.GetData(SelectionKey) is string selected) return selected;
            return ResolveRoot(baseDirectory, explicitRoot, Environment.GetEnvironmentVariable("TIA_MCP_BUNDLE_ROOT"));
        }

        // The workbench keeps its pre-P6-37 null/error policy until P6-38. Do not consume
        // the engine's startup selection or environment override at this entry point.
        public static string FindRootForWorkbench(string baseDirectory, string explicitRoot = null)
        {
            if (!string.IsNullOrWhiteSpace(explicitRoot)) return HasMarker(explicitRoot) ? explicitRoot : null;
            return FindAnchorRoot(baseDirectory, true);
        }

        public static string FindResourceForWorkbench(BundleResource resource, string baseDirectory, string explicitRoot = null)
        {
            var root = FindRootForWorkbench(baseDirectory, explicitRoot);
            if (root == null) return null;
            var path = ResolvePath(root, RelativePath(resource));
            bool directory = resource == BundleResource.OpennessGuides || resource == BundleResource.Templates;
            return (directory ? Directory.Exists(path) : File.Exists(path)) ? path : null;
        }

        private static string FindAnchorRoot(string baseDirectory, bool studio = false)
        {
            if (string.IsNullOrWhiteSpace(baseDirectory) || !Path.IsPathRooted(baseDirectory)) return null;

            var directory = new DirectoryInfo(baseDirectory);
            if (!studio && HasMarker(directory.FullName)) return directory.FullName == directory.Root.FullName ? directory.FullName
                : directory.FullName.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            foreach (var version in TiaVersionCatalog.Runnable)
            {
                var root = FromAnchor(directory, "runtime/" + version.RuntimeDirectory);
                if (root != null) return root;
                root = FromAnchor(directory, "runtime/" + version.RuntimeDirectory + "/worker");
                if (root != null) return root;
            }
            var toolsRoot = FromAnchor(directory, "runtime/tools");
            if (toolsRoot != null) return toolsRoot;
            var studioRoot = FromAnchor(directory, "runtime/studio");
            if (studioRoot != null) return studioRoot;

            foreach (var configuration in DevelopmentOutput.Configurations)
            {
                foreach (var version in TiaVersionCatalog.Runnable)
                {
                    var workerRoot = FromAnchor(directory, DevelopmentOutput.PlcWorker.Folder(configuration, version.Key));
                    if (workerRoot != null) return workerRoot;
                }
                var gui = DevelopmentOutput.WorkbenchApp.Folder(configuration);
                var guiRoot = FromAnchor(directory, gui);
                if (guiRoot != null) return guiRoot;
                if (!studio)
                {
                    var foundationRoot = FromAnchor(directory, DevelopmentOutput.FoundationHost.Folder(configuration));
                    if (foundationRoot != null) return foundationRoot;
                    foreach (var harness in new[] {
                        DevelopmentOutput.Harness.Folder(configuration),
                        DevelopmentOutput.FoundationHostTests.Folder(configuration) })
                    {
                        var harnessRoot = FromAnchor(directory, harness);
                        if (harnessRoot != null) return harnessRoot;
                    }
                }
            }
            return null;
        }

        public static string RequireResource(BundleResource resource, string baseDirectory, string explicitRoot = null)
        {
            return RequirePath(RequireRoot(baseDirectory, explicitRoot), RelativePath(resource),
                resource == BundleResource.OpennessGuides || resource == BundleResource.Templates);
        }

        public static string RequirePath(string root, string relative, bool directory = false)
        {
            var path = ResolvePath(root, relative);
            var full = Path.GetFullPath(path);
            var prefix = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!PathContainment.IsWithin(full, prefix, allowRoot: false,
                Path.DirectorySeparatorChar == '\\' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                throw new ArgumentException("Bundle resource must be under the selected root: " + path);
            if (!(directory ? Directory.Exists(path) : File.Exists(path))) throw new BundleResourceUnavailableException(path);
            return path;
        }

        public static string HostExecutablePath(string root, string releaseKey, string baseDirectory)
        {
            var version = TiaVersionCatalog.RequireRunnable(releaseKey);
            string name = GetProduct(releaseKey).Executable;
            var output = new DirectoryInfo(baseDirectory);
            foreach (var configuration in DevelopmentOutput.Configurations)
            {
                var host = DevelopmentOutput.FoundationHost.Folder(configuration);
                foreach (var sourceVersion in TiaVersionCatalog.Runnable)
                {
                    if (SameRoot(FromAnchor(output, DevelopmentOutput.PlcWorker.Folder(configuration, sourceVersion.Key)), root))
                        return Combine(root, host + "/" + name);
                }
                if (SameRoot(FromAnchor(output, host), root))
                    return Combine(root, host + "/" + name);
            }
            return Combine(root, "runtime/" + version.RuntimeDirectory + "/" + name);
        }

        public static string RequireHost(string releaseKey, string baseDirectory, string explicitRoot = null)
        {
            var path = HostExecutablePath(RequireRoot(baseDirectory, explicitRoot), releaseKey, baseDirectory);
            if (!File.Exists(path)) throw new BundleResourceUnavailableException(path);
            return path;
        }

        public sealed class Product
        {
            public string ReleaseKey { get; private set; }
            public string RuntimeDirectory { get; private set; }
            public string Executable { get; private set; }
            public string VersionOption { get; private set; }
            public string WorkerExecutable { get { return "TiaMcp.PlcWorker." + ReleaseKey + ".exe"; } }
            public Product(string key, string executable, string option)
            {
                ReleaseKey = key;
                RuntimeDirectory = TiaVersionCatalog.RequireRunnable(key).RuntimeDirectory;
                Executable = executable;
                VersionOption = option;
            }
        }

        // Workbench commands and health checks consume this release-to-product table.
        private static readonly Dictionary<string, Product> Products = new Dictionary<string, Product>
        {
            { "14sp1", new Product("14sp1", "TiaMcp.FoundationHost.exe", "--release-key") },
            { "15.1", new Product("15.1", "TiaMcp.FoundationHost.exe", "--release-key") },
            { "16", new Product("16", "TiaMcp.FoundationHost.exe", "--release-key") },
            { "17", new Product("17", "TiaMcp.FoundationHost.exe", "--release-key") },
            { "18", new Product("18", "TiaMcp.FoundationHost.exe", "--release-key") },
            { "19", new Product("19", "TiaMcp.FoundationHost.exe", "--release-key") },
            { "20", new Product("20", "TiaMcp.FoundationHost.exe", "--release-key") },
            { "21", new Product("21", "TiaMcp.FoundationHost.exe", "--release-key") }
        };

        public static Product GetProduct(string releaseKey)
        {
            TiaVersionCatalog.RequireRunnable(releaseKey);
            return Products[releaseKey];
        }

        public static string ResolveWorkbenchRoot(string baseDirectory, string explicitRoot, string environmentRoot)
        {
            var root = ResolveRoot(baseDirectory, explicitRoot, environmentRoot);
            if (root != null || explicitRoot != null || environmentRoot != null) return root;
            foreach (var configuration in DevelopmentOutput.Configurations)
                if ((root = WorkbenchDevelopmentRoot(baseDirectory, configuration)) != null) return root;
            return null;
        }

        public static string RequireWorkbenchRoot(string baseDirectory, string explicitRoot = null)
            => FindWorkbenchRoot(baseDirectory, explicitRoot)
                ?? throw new BundleResourceUnavailableException(Combine(baseDirectory, RelativePath(BundleResource.PackageManifest)));

        public static string FindWorkbenchRoot(string baseDirectory, string explicitRoot = null)
        {
            if (explicitRoot == null && AppDomain.CurrentDomain.GetData(SelectionKey) is string selected) return selected;
            return ResolveWorkbenchRoot(baseDirectory, explicitRoot, Environment.GetEnvironmentVariable("TIA_MCP_BUNDLE_ROOT"));
        }

        public static string InitializeWorkbench(string baseDirectory, string[] args, out string[] remaining)
        {
            var explicitRoot = ExtractRootOption(args, out remaining);
            var root = ResolveWorkbenchRoot(baseDirectory, explicitRoot, Environment.GetEnvironmentVariable("TIA_MCP_BUNDLE_ROOT"));
            if (root == null) throw new BundleResourceUnavailableException(Combine(baseDirectory, RelativePath(BundleResource.PackageManifest)));
            AppDomain.CurrentDomain.SetData(SelectionKey, root);
            Environment.SetEnvironmentVariable("TIA_MCP_BUNDLE_ROOT", root);
            return root;
        }

        private static string WorkbenchDevelopmentRoot(string baseDirectory, string configuration)
        {
            if (string.IsNullOrWhiteSpace(baseDirectory) || !Path.IsPathRooted(baseDirectory)) return null;
            var output = new DirectoryInfo(baseDirectory);
            var root = FromAnchor(output, DevelopmentOutput.WorkbenchApp.Folder(configuration));
            if (root != null) return root;
            foreach (var harness in DevelopmentOutput.WorkbenchTests)
            {
                root = FromAnchor(output, harness.Folder(configuration));
                if (root != null) return root;
            }
            return null;
        }

        public static string WorkbenchHostPath(string root, string releaseKey, string baseDirectory)
        {
            var product = GetProduct(releaseKey);
            var version = TiaVersionCatalog.RequireRunnable(releaseKey);
            foreach (var configuration in DevelopmentOutput.Configurations)
                if (SameRoot(WorkbenchDevelopmentRoot(baseDirectory, configuration), root))
                    return Combine(root, DevelopmentOutput.FoundationHost.Folder(configuration) + "/" + product.Executable);
            // Preserve the engine/CLI's formal development anchors as well.
            var enginePath = HostExecutablePath(root, releaseKey, baseDirectory);
            return Path.Combine(Path.GetDirectoryName(enginePath), product.Executable);
        }

        public static string WorkerPath(string root, string releaseKey)
        {
            var product = GetProduct(releaseKey);
            return Combine(root, "runtime/" + product.RuntimeDirectory + "/worker/" + product.WorkerExecutable);
        }

        public static string ResolveWorkerPath(string root, string releaseKey, string baseDirectory)
        {
            GetProduct(releaseKey);
            foreach (var configuration in DevelopmentOutput.Configurations)
                if (SameRoot(FromAnchor(new DirectoryInfo(baseDirectory), DevelopmentOutput.FoundationHost.Folder(configuration)), root)
                    || TiaVersionCatalog.Runnable.Any(source => SameRoot(FromAnchor(new DirectoryInfo(baseDirectory),
                        DevelopmentOutput.PlcWorker.Folder(configuration, source.Key)), root)))
                    return Combine(root, DevelopmentOutput.PlcWorker.Folder(configuration, releaseKey) + "/" + GetProduct(releaseKey).WorkerExecutable);
            return WorkerPath(root, releaseKey);
        }

        public static string RequireWorker(string releaseKey, string baseDirectory, string explicitRoot = null)
        {
            var path = ResolveWorkerPath(RequireRoot(baseDirectory, explicitRoot), releaseKey, baseDirectory);
            if (!File.Exists(path)) throw new BundleResourceUnavailableException(path);
            return path;
        }

        public static bool IsSourceCheckout(string root)
        {
            // Git worktrees use a .git file; source archives may have no Git metadata.
            for (var directory = new DirectoryInfo(root); directory != null; directory = directory.Parent)
                if (Directory.Exists(Path.Combine(directory.FullName, ".git")) || File.Exists(Path.Combine(directory.FullName, ".git"))
                    || IsCheckoutFolder(directory.FullName)
                    // A source archive may also carry Version.props at its root.
                    || (File.Exists(Path.Combine(directory.FullName, "CLAUDE.md"))
                        && File.Exists(Path.Combine(directory.FullName, "Version.props"))
                        && Directory.Exists(Path.Combine(directory.FullName, "src")))
                    || (File.Exists(Path.Combine(directory.FullName, "Version.props"))
                        && File.Exists(Path.Combine(directory.FullName, "src", "Workbench", "App", "TiaOpenness.Gui.csproj")))) return true;
            return false;
        }

        // A source tree without Git metadata: the package map or the version source, neither of which any package carries.
        private static bool IsCheckoutFolder(string root)
        {
            return IsDevelopmentRoot(root) || File.Exists(Path.Combine(root, "eng", "msbuild", "Version.props"));
        }

        private static bool SameRoot(string candidate, string root)
        {
            return candidate != null && string.Equals(Path.GetFullPath(candidate).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                Path.DirectorySeparatorChar == '\\' ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        }

        private static string FromAnchor(DirectoryInfo directory, string anchor)
        {
            var parts = anchor.Split('/');
            for (int index = parts.Length - 1; index >= 0; index--)
            {
                if (directory == null || !string.Equals(directory.Name, parts[index], StringComparison.OrdinalIgnoreCase))
                    return null;
                directory = directory.Parent;
            }
            return directory != null && HasMarker(directory.FullName) ? directory.FullName : null;
        }

        private static bool HasMarker(string root)
        {
            return Path.IsPathRooted(root) && File.Exists(Combine(root, RelativePath(BundleResource.PackageManifest)));
        }

        private static string Combine(string root, string relative)
        {
            // Match the callers' segment-wise Path.Combine, without another GetFullPath.
            foreach (var part in relative.Split('/')) root = Path.Combine(root, part);
            return root;
        }
    }
}
