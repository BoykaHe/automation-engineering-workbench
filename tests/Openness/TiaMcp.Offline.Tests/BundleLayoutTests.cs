using System;
using System.Collections.Generic;
using System.IO;
using TiaMcp.Core.Protocol.Locations;
using Xunit;

namespace TiaMcp.Core.Protocol.Tests
{
    // Linked into both test projects; all selection inputs are explicit.
    public sealed class BundleLayoutTests : IDisposable
    {
        private readonly string scratch = Path.Combine(Path.GetTempPath(), "bundle 空格 " + Guid.NewGuid().ToString("N"));
        public BundleLayoutTests() { Directory.CreateDirectory(scratch); }
        private static string At(string root, string relative) => Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        private static void Put(string root, string relative)
        {
            string file = At(root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, "fixture");
        }
        private static string Output(string root, string relative) => Directory.CreateDirectory(At(root, relative)).FullName;
        private static void Bundle(string root) => Put(root, "manifest/package-manifest.json");

        public static IEnumerable<object[]> Anchors()
        {
            foreach (string key in new[] { "14sp1", "15.1", "16", "17", "18", "19", "20", "21" })
            {
                yield return new object[] { "runtime/v" + key };
                foreach (string configuration in new[] { "release", "debug" })
                    yield return new object[] { "artifacts/bin/TiaMcp.PlcWorker." + key + "/" + configuration };
            }
            yield return new object[] { "" };
            // Retired engine outputs keep their original configuration casing as negative inputs.
            foreach (string configuration in new[] { "Release", "Debug" })
                foreach (string output in new[] { "bin", "bin-v20" })
                    yield return new object[] { "src/Engine/" + output + "/" + configuration + "/net48" };
            foreach (string configuration in new[] { "release", "debug" })
            {
                yield return new object[] { "artifacts/bin/TiaMcp.FoundationHost/" + configuration };
                yield return new object[] { "artifacts/bin/TiaMcp.Harness/" + configuration };
                yield return new object[] { "artifacts/bin/TiaMcp.FoundationHost.Tests/" + configuration };
                yield return new object[] { "artifacts/bin/TiaOpenness.Gui/" + configuration };
            }
            yield return new object[] { "runtime/studio" };
        }

        [Theory]
        [MemberData(nameof(Anchors))]
        public void Only_formal_anchors_establish_a_root(string anchor)
        {
            Bundle(scratch);
            string output = Output(scratch, anchor);
            foreach (string suffix in new[] { "", Path.DirectorySeparatorChar.ToString(), "/" })
            {
                if (anchor.StartsWith("src/Engine/", StringComparison.Ordinal))
                    Assert.Null(BundleLayout.ResolveRoot(output + suffix, null!, null!));
                else
                    Assert.Equal(scratch, BundleLayout.ResolveRoot(output + suffix, null!, null!));
                Assert.Equal(scratch, BundleLayout.ResolveRoot(output + suffix, scratch, null!));
            }
        }

        public static IEnumerable<object[]> Matrix()
        {
            for (int inputs = 0; inputs < 8; inputs++) yield return new object[] { inputs };
        }

        [Theory]
        [MemberData(nameof(Matrix))]
        public void Cli_then_environment_then_anchor_for_every_combination(int inputs)
        {
            string anchor = Output(scratch, "anchor"), cli = Output(scratch, "CLI 中文"), environment = Output(scratch, "environment");
            if ((inputs & 1) != 0) Bundle(anchor);
            Bundle(cli); Bundle(environment);
            string output = Output(anchor, "runtime/v21");
            Assert.Equal((inputs & 4) != 0 ? cli : (inputs & 2) != 0 ? environment : (inputs & 1) != 0 ? anchor : null,
                BundleLayout.ResolveRoot(output, (inputs & 4) != 0 ? cli : null!, (inputs & 2) != 0 ? environment : null!));
        }

        [Theory]
        [InlineData("relative", true)]
        [InlineData("", true)]
        [InlineData(" ", true)]
        [InlineData("missing", false)]
        [InlineData("no-marker", false)]
        public void Invalid_cli_or_environment_never_falls_back(string value, bool syntax)
        {
            Bundle(scratch);
            string valid = Output(scratch, "valid"); Bundle(valid);
            string output = Output(scratch, "runtime/v20");
            string invalid = syntax ? value : At(scratch, value);
            if (value == "no-marker") Directory.CreateDirectory(invalid);
            foreach (bool cli in new[] { false, true })
            {
                var error = Record.Exception(() => BundleLayout.ResolveRoot(output, cli ? invalid : null!, cli ? valid : invalid));
                if (syntax) Assert.IsType<ArgumentException>(error);
                else Assert.Contains(At(invalid, "manifest/package-manifest.json"), Assert.IsType<BundleResourceUnavailableException>(error).Message);
            }
            Assert.Equal(valid, BundleLayout.ResolveRoot(output, valid, invalid));
        }

        [Theory]
        [InlineData("runtime/v22")]
        [InlineData("runtime/v21/plugins")]
        [InlineData("src/Engine/bin/Custom/net48")]
        [InlineData("src/Engine/bin/Release/net10.0")]
        [InlineData("tools/other/bin/Release/net48")]
        [InlineData("custom/a/b")]
        [InlineData("tests/Other/TiaMcp.Harness/bin/Release/net48")]
        [InlineData("tests/Host/TiaMcp.Harness/bin/Custom/net48")]
        [InlineData("tests/Host/TiaMcp.Harness/bin/Release/net10.0")]
        [InlineData("tests/Host/TiaMcp.FoundationHost.Tests/bin/Release/net48")]
        // ARCH-6C-2: the project bin layout no longer anchors a checkout, and only the formal artifacts pivots do.
        [InlineData("src/Host/FoundationHost/bin/Release/net10.0")]
        [InlineData("src/Openness/PlcWorker/bin/21/Release/net48")]
        [InlineData("tests/Host/TiaMcp.Harness/bin/Debug/net48")]
        [InlineData("src/Workbench/App/bin/Release/net10.0-windows")]
        [InlineData("artifacts/bin/TiaMcp.FoundationHost/custom")]
        [InlineData("artifacts/bin/TiaMcp.FoundationHost/release_net10.0")]
        [InlineData("artifacts/bin/TiaMcp.FoundationHost/release/runtimes")]
        [InlineData("artifacts/bin/TiaMcp.PlcWorker/release")]
        [InlineData("artifacts/bin/TiaMcp.PlcWorker.22/release")]
        [InlineData("artifacts/bin/Other.Project/release")]
        [InlineData("artifacts/obj/TiaMcp.FoundationHost/release")]
        [InlineData("other/artifacts/bin/TiaMcp.FoundationHost/release")]
        public void Unknown_layouts_cannot_use_an_ancestor_bundle(string anchor)
        {
            Bundle(scratch);
            Assert.Null(BundleLayout.ResolveRoot(Output(scratch, anchor), null!, null!));
        }

        [Fact]
        public void Nested_staging_does_not_use_outer_resources()
        {
            Bundle(scratch); Put(scratch, "scripts/ecosystem/plc_tools_bridge.py");
            string stage = Output(scratch, "stage"); Bundle(stage);
            string output = Output(stage, "runtime/v21");
            Assert.Equal(stage, BundleLayout.ResolveRoot(output, null!, null!));
            var error = Assert.Throws<BundleResourceUnavailableException>(() => BundleLayout.RequireResource(BundleResource.PlcToolsBridge, output, stage));
            Assert.Equal(At(stage, "scripts/ecosystem/plc_tools_bridge.py"), error.Resource);
        }

        [Fact]
        public void Every_resource_requires_the_expected_path_in_the_selected_root()
        {
            Bundle(scratch);
            string output = Output(scratch, "runtime/v20");
            foreach (BundleResource resource in Enum.GetValues(typeof(BundleResource)))
            {
                string relative = BundleLayout.RelativePath(resource);
                bool directory = resource == BundleResource.OpennessGuides || resource == BundleResource.Templates;
                if (directory) Output(scratch, relative); else Put(scratch, relative);
                Assert.Equal(At(scratch, relative), BundleLayout.RequireResource(resource, output, scratch));
                if (resource == BundleResource.PackageManifest) continue;
                if (directory) Directory.Delete(At(scratch, relative)); else File.Delete(At(scratch, relative));
                Assert.Equal(At(scratch, relative), Assert.Throws<BundleResourceUnavailableException>(
                    () => BundleLayout.RequireResource(resource, output, scratch)).Resource);
            }
            Assert.Throws<ArgumentException>(() => BundleLayout.RequirePath(scratch, "../outside"));
        }

        [Fact]
        public void Installed_root_reads_package_folders_at_the_root()
        {
            Bundle(scratch);
            string output = Output(scratch, "runtime/v21");
            Output(scratch, "templates/standards"); Put(scratch, "hooks/hooks.json"); Put(scratch, "plugin/skill/SKILL.md");
            // Older packages shipped the solution file; a stray copy does not turn an installed root into a checkout.
            Put(scratch, "TiaPortalOpenness.slnx");
            Assert.False(BundleLayout.IsDevelopmentRoot(scratch));
            Assert.Equal(At(scratch, "templates"), BundleLayout.RequireResource(BundleResource.Templates, output, scratch));
            Assert.Equal(At(scratch, "templates"), BundleLayout.FindResourceForWorkbench(BundleResource.Templates, output, scratch));
            Assert.Equal(At(scratch, "templates/standards"), BundleLayout.RequirePath(scratch, "templates/standards", true));
            Assert.Equal(At(scratch, "hooks/hooks.json"), BundleLayout.RequirePath(scratch, "hooks/hooks.json"));
            Assert.Equal(At(scratch, "plugin/skill/SKILL.md"), BundleLayout.ResolvePath(scratch, "plugin/skill/SKILL.md"));
        }

        [Fact]
        public void Development_root_reads_package_folders_from_content()
        {
            Bundle(scratch); Put(scratch, "eng/release/package-map.json"); Put(scratch, "manifest/delivery.json");
            Output(scratch, "content/templates/standards"); Put(scratch, "content/hooks/hooks.json"); Put(scratch, "content/plugin/skill/SKILL.md");
            Put(scratch, "templatesX/file.json");
            string output = Output(scratch, "artifacts/bin/TiaMcp.FoundationHost/debug");
            Assert.True(BundleLayout.IsDevelopmentRoot(scratch));
            Assert.Equal(At(scratch, "content/templates"), BundleLayout.RequireResource(BundleResource.Templates, output, scratch));
            Assert.Equal(At(scratch, "content/templates"), BundleLayout.FindResource(BundleResource.Templates, output, scratch));
            Assert.Equal(At(scratch, "content/templates"), BundleLayout.FindResourceForWorkbench(BundleResource.Templates, output, scratch));
            Assert.Equal(At(scratch, "content/templates/standards"), BundleLayout.RequirePath(scratch, "templates/standards", true));
            Assert.Equal(At(scratch, "content/hooks/hooks.json"), BundleLayout.RequirePath(scratch, "hooks\\hooks.json"));
            Assert.Equal(At(scratch, "content/plugin/skill/SKILL.md"), BundleLayout.RequirePath(scratch, "plugin/skill/SKILL.md"));
            Assert.Equal(At(scratch, "templatesX/file.json"), BundleLayout.RequirePath(scratch, "templatesX/file.json"));
            Assert.Equal(At(scratch, "manifest/delivery.json"), BundleLayout.RequirePath(scratch, "manifest/delivery.json"));
            // A checkout never falls back to a stray root copy of a package folder.
            Put(scratch, "hooks/other.json");
            Assert.Equal(At(scratch, "content/hooks/other.json"),
                Assert.Throws<BundleResourceUnavailableException>(() => BundleLayout.RequirePath(scratch, "hooks/other.json")).Resource);
            Assert.Throws<ArgumentException>(() => BundleLayout.RequirePath(scratch, "templates/../../../outside"));
        }

        [Fact]
        public void Installed_root_reads_reference_data_at_the_root()
        {
            Bundle(scratch);
            string output = Output(scratch, "runtime/v21");
            Output(scratch, "reference/siemens-openness/skills"); Put(scratch, "reference/siemens-openness/UPSTREAM.json");
            Put(scratch, "reference/v21-ecosystem.json");
            Assert.False(BundleLayout.IsDevelopmentRoot(scratch));
            Assert.Equal(At(scratch, "reference/siemens-openness/skills"), BundleLayout.RequireResource(BundleResource.OpennessGuides, output, scratch));
            Assert.Equal(At(scratch, "reference/siemens-openness/UPSTREAM.json"),
                BundleLayout.RequireResource(BundleResource.OpennessProvenance, output, scratch));
            Assert.Equal(At(scratch, "reference/v21-ecosystem.json"), BundleLayout.FindResource(BundleResource.V21EcosystemCatalog, output, scratch));
            Assert.Equal(At(scratch, "reference/siemens-openness/skills"), BundleLayout.RequirePath(scratch, "reference/siemens-openness/skills", true));
        }

        [Fact]
        public void Development_root_reads_reference_data_from_content()
        {
            Bundle(scratch); Put(scratch, "eng/release/package-map.json");
            Output(scratch, "content/reference/siemens-openness/skills"); Put(scratch, "content/reference/siemens-openness/UPSTREAM.json");
            Put(scratch, "content/reference/v21-ecosystem.json"); Put(scratch, "referenceX/file.json");
            string output = Output(scratch, "artifacts/bin/TiaMcp.FoundationHost/debug");
            Assert.True(BundleLayout.IsDevelopmentRoot(scratch));
            Assert.Equal(At(scratch, "content/reference/siemens-openness/skills"),
                BundleLayout.RequireResource(BundleResource.OpennessGuides, output, scratch));
            Assert.Equal(At(scratch, "content/reference/siemens-openness/UPSTREAM.json"),
                BundleLayout.FindResource(BundleResource.OpennessProvenance, output, scratch));
            Assert.Equal(At(scratch, "content/reference/v21-ecosystem.json"),
                BundleLayout.FindResourceForWorkbench(BundleResource.V21EcosystemCatalog, output, scratch));
            Assert.Equal(At(scratch, "content/reference/siemens-openness/skills"),
                BundleLayout.RequirePath(scratch, "reference/siemens-openness/skills", true));
            Assert.Equal(At(scratch, "referenceX/file.json"), BundleLayout.RequirePath(scratch, "referenceX/file.json"));
            // A stray root copy of reference data is never read from a checkout.
            Put(scratch, "reference/tool-examples/calls.json");
            Assert.Equal(At(scratch, "content/reference/tool-examples/calls.json"), Assert.Throws<BundleResourceUnavailableException>(
                () => BundleLayout.RequirePath(scratch, "reference/tool-examples/calls.json")).Resource);
        }

        [Fact]
        public void Sample_project_resolves_from_the_checkout_and_the_package()
        {
            const string manifest = "reference/samples/aew-sample-v21/sample.json";
            // Also linked into projects without the shared test paths: the checkout is the first development root above the output.
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (!BundleLayout.IsDevelopmentRoot(root.FullName)) root = root.Parent!;
            Assert.True(File.Exists(At(root.FullName, "content/" + manifest)));
            Assert.Equal(At(root.FullName, "content/" + manifest),
                BundleLayout.RequirePath(root.FullName, BundleLayout.RelativePath(BundleResource.SampleProject)));
            Bundle(scratch);
            string output = Output(scratch, "runtime/studio");
            Put(scratch, manifest);
            Assert.False(BundleLayout.IsDevelopmentRoot(scratch));
            Assert.Equal(At(scratch, manifest), BundleLayout.FindResourceForWorkbench(BundleResource.SampleProject, output, scratch));
        }

        [Fact]
        public void Installed_root_reads_the_shipped_scripts_at_the_root()
        {
            Bundle(scratch);
            string output = Output(scratch, "runtime/v21");
            Put(scratch, "scripts/ecosystem/plc_tools_bridge.py"); Put(scratch, "scripts/ecosystem/simaticml_decode_bridge.py");
            Put(scratch, "scripts/operations/delivery-files.json");
            Assert.False(BundleLayout.IsDevelopmentRoot(scratch));
            Assert.Equal(At(scratch, "scripts/ecosystem/plc_tools_bridge.py"), BundleLayout.RequireResource(BundleResource.PlcToolsBridge, output, scratch));
            Assert.Equal(At(scratch, "scripts/ecosystem/simaticml_decode_bridge.py"),
                BundleLayout.FindResource(BundleResource.SimaticMlDecodeBridge, output, scratch));
            Assert.Equal(At(scratch, "scripts/ecosystem/plc_tools_bridge.py"), BundleLayout.RequirePath(scratch, "scripts/ecosystem/plc_tools_bridge.py"));
            Assert.Equal(At(scratch, "scripts/operations/delivery-files.json"), BundleLayout.RequirePath(scratch, "scripts/operations/delivery-files.json"));
        }

        [Fact]
        public void Development_root_reads_the_shipped_scripts_from_content()
        {
            Bundle(scratch); Put(scratch, "eng/release/package-map.json");
            Put(scratch, "content/scripts/ecosystem/plc_tools_bridge.py"); Put(scratch, "content/scripts/ecosystem/simaticml_decode_bridge.py");
            Put(scratch, "content/scripts/operations/delivery-files.json"); Put(scratch, "eng/scripts/checks/check.py");
            string output = Output(scratch, "artifacts/bin/TiaMcp.FoundationHost/debug");
            Assert.True(BundleLayout.IsDevelopmentRoot(scratch));
            Assert.Equal(At(scratch, "content/scripts/ecosystem/plc_tools_bridge.py"),
                BundleLayout.RequireResource(BundleResource.PlcToolsBridge, output, scratch));
            Assert.Equal(At(scratch, "content/scripts/ecosystem/simaticml_decode_bridge.py"),
                BundleLayout.FindResourceForWorkbench(BundleResource.SimaticMlDecodeBridge, output, scratch));
            Assert.Equal(At(scratch, "content/scripts/operations/delivery-files.json"),
                BundleLayout.RequirePath(scratch, "scripts/operations/delivery-files.json"));
            // Only the two shipped script folders are mapped; other script paths and stray root copies are never read from content/.
            Assert.Equal(At(scratch, "scripts/checks/check.py"), BundleLayout.ResolvePath(scratch, "scripts/checks/check.py"));
            Put(scratch, "scripts/ecosystem/other.py");
            Assert.Equal(At(scratch, "content/scripts/ecosystem/other.py"),
                Assert.Throws<BundleResourceUnavailableException>(() => BundleLayout.RequirePath(scratch, "scripts/ecosystem/other.py")).Resource);
        }

        [Theory]
        [InlineData("help", "--bundle-root", "relative")]
        [InlineData("--bundle-root")]
        [InlineData("--bundle-root", "")]
        [InlineData("--bundle-root", "--profile", "full")]
        public void Root_option_rejects_syntax_before_selection(params string[] args)
            => Assert.Throws<ArgumentException>(() => BundleLayout.ExtractRootOption(args, out _));

        [Fact]
        public void Root_option_can_precede_or_follow_the_command_and_rejects_duplicates()
        {
            foreach (var args in new[] { new[] { "--bundle-root", scratch, "gen", "spec.json" }, new[] { "gen", "spec.json", "--bundle-root", scratch } })
            {
                Assert.Equal(scratch, BundleLayout.ExtractRootOption(args, out var remaining));
                Assert.Equal(new[] { "gen", "spec.json" }, remaining);
            }
            Assert.Throws<ArgumentException>(() => BundleLayout.ExtractRootOption(new[] { "--bundle-root", scratch, "--bundle-root", scratch }, out _));
        }

        [Fact]
        public void Resource_resolution_needs_only_read_access()
        {
            Bundle(scratch); Put(scratch, "manifest/delivery.json");
            string output = Output(scratch, "runtime/v21");
            string manifest = At(scratch, "manifest/package-manifest.json");
            File.SetAttributes(manifest, FileAttributes.ReadOnly);
            try
            {
                using (File.Open(manifest, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    Assert.Equal(scratch, BundleLayout.ResolveRoot(output, null!, null!));
                    Assert.Equal(At(scratch, "manifest/delivery.json"), BundleLayout.RequirePath(scratch, "manifest/delivery.json"));
                    Assert.False(Directory.Exists(At(scratch, "data")));
                }
            }
            finally { File.SetAttributes(manifest, FileAttributes.Normal); }
        }

        [Fact]
        public void Studio_entry_point_keeps_the_original_optional_root_and_resource_policy()
        {
            Bundle(scratch);
            string output = Output(scratch, "runtime/studio");
            Assert.Equal(scratch, BundleLayout.FindRootForWorkbench(output));
            Assert.Equal(scratch, BundleLayout.FindRootForWorkbench(output, " "));
            Assert.Null(BundleLayout.FindRootForWorkbench(scratch));
            Assert.Null(BundleLayout.FindRootForWorkbench(output, At(scratch, "unmarked")));
            Assert.Null(BundleLayout.FindRootForWorkbench(output, "relative"));
            Assert.Null(BundleLayout.FindResourceForWorkbench(BundleResource.DeliveryManifest, output));
            Put(scratch, "manifest/delivery.json");
            Assert.Equal(At(scratch, "manifest/delivery.json"), BundleLayout.FindResourceForWorkbench(BundleResource.DeliveryManifest, output));
            foreach (string anchor in new[] { "artifacts/bin/TiaMcp.FoundationHost/release", "artifacts/bin/TiaMcp.Harness/release" })
                Assert.Null(BundleLayout.FindRootForWorkbench(Output(scratch, anchor)));
        }

        public void Dispose() => Directory.Delete(scratch, true);
    }
}
