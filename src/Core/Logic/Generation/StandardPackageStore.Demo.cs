using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace TiaMcp.Logic.Generation
{
    // The built-in demo component package: repository-own MIT sources of tiamcp.basic plus generated manifests. Never pre-installed;
    // the workbench installs it on request, disabled for the AI.
    public sealed partial class StandardPackageStore
    {
        public const string DemoPackageId = "tiamcp.demo-components";
        public const string DemoPackageVersion = "1.1.0";
        private const string DemoSourcePackage = "tiamcp.basic";
        private const string DemoNextStep = "Repeat with dryRun=false and expectedPlanHash set to planHash.";

        // Five blocks of tiamcp.basic and the PLC data types their interfaces use.
        internal static readonly IReadOnlyList<string> DemoTypeIds = new[] {
            "fb.valve2Pos", "fb.motorDol", "fb.digitalSensor", "fb.analogIn", "fc.scaleLimit",
            "udt.valve2poshmi", "udt.valve2posstatus", "udt.motordolhmi", "udt.motordolstatus", "udt.digitalsensorhmi", "udt.digitalsensorstatus",
            "udt.analoginhmi", "udt.analoginstatus", "udt.basicStatus" };

        // Plant-model templates of the two demo actuators. The times are typical values, not measured ones.
        private static readonly IReadOnlyDictionary<string, string> DemoSimulations = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["fb.motorDol"] = "{\"components\":[{\"kind\":\"feedback\",\"command\":{\"pin\":\"Run\"},\"feedback\":{\"pin\":\"Feedback\"},"
                + "\"onDelayMs\":100,\"offDelayMs\":100}],"
                + "\"smoke\":[{\"cycles\":2},{\"assert\":{\"Run\":false,\"Feedback\":false},\"note\":\"Without a start command the motor is off.\"}],"
                + "\"note\":\"The contactor reports back 100 ms after the command.\"}",
            ["fb.valve2Pos"] = "{\"components\":[{\"kind\":\"cylinder\",\"extend\":{\"pin\":\"OpenCommand\"},\"retract\":{\"pin\":\"CloseCommand\"},"
                + "\"extendedSensor\":{\"pin\":\"OpenFeedback\"},\"retractedSensor\":{\"pin\":\"ClosedFeedback\"},\"travelMs\":1000}],"
                + "\"smoke\":[{\"cycles\":2},{\"assert\":{\"OpenFeedback\":false,\"ClosedFeedback\":true},"
                + "\"note\":\"Without an open command the valve stays closed.\"}],"
                + "\"note\":\"The valve starts closed and travels for 1 s.\"}"
        };

        // Runs after the state file marks the demo disabled and before the package directory is published; tests observe the order.
        internal Action? DemoBeforePublish { get; set; }

        /// <summary>
        /// Previews or installs the demo component package in the user store. The state switch is written before the package appears,
        /// under the library state lock, so the AI never sees the demo enabled.
        /// </summary>
        public JsonObject InstallDemoComponents(bool dryRun, string expectedPlanHash)
        {
            var package = DemoPackage();
            string target = DemoTarget();
            RequireDemoAbsent(target);
            var index = LibraryInterfaceIndexer.Index(package);
            var plan = new JsonObject { ["action"] = "installDemo",
                ["target"] = new JsonObject { ["store"] = "user", ["path"] = DemoPackageId + "/" + DemoPackageVersion },
                ["contentHash"] = package.ContentHash, ["enabledForAi"] = false };
            string hash = CanonicalJson.Hash(CanonicalJson.Parse(plan.ToJsonString()));
            var result = Summary(package);
            result["action"] = "installDemo"; result["targetPath"] = target; result["dryRun"] = dryRun; result["executed"] = false;
            result["planHash"] = hash;
            result["enabledForAi"] = false;
            result["cards"] = new JsonArray(index.Cards.Select(c => (JsonNode)c.Json.DeepClone()).ToArray());
            RequirePlan(dryRun, expectedPlanHash, hash);
            if (dryRun)
            {
                result["nextStep"] = DemoNextStep;
                return result;
            }
            WithLibraryStateLock(true, () =>
            {
                RequireDemoAbsent(target);
                var state = ReadLibraryState();
                // Rewriting an unreadable state file would enable every other library; recovery goes through enable/disable.
                if (state.Error != null)
                    throw new IOException("The component library state cannot be read; repair it with ManageStandardPackage enable or disable first: "
                        + (string?)state.Error["message"]);
                state.Disabled.Add(LibraryKey(package));
                Safe(UserRoot);
                Directory.CreateDirectory(UserRoot);
                WriteLibraryState(state);
                DemoBeforePublish?.Invoke();
                Publish(package, target);
                return true;
            });
            result["executed"] = true;
            return result;
        }

        private string DemoTarget()
        {
            string target = Path.Combine(UserRoot, DemoPackageId, DemoPackageVersion);
            Safe(target);
            return target;
        }

        private void RequireDemoAbsent(string target)
        {
            if (Inventory().Any(e => e.Package.Manifest.Id == DemoPackageId) || File.Exists(target) || Directory.Exists(target))
                throw new ArgumentException("The demo component package is already installed.");
        }

        // Built in memory from the loaded (hash-checked) repository package; equal inputs give an equal content hash.
        internal StandardPackage DemoPackage()
        {
            var basic = Inventory().SingleOrDefault(e => e.Repository && e.Package.Manifest.Id == DemoSourcePackage)?.Package
                ?? throw new InvalidOperationException("The repository package " + DemoSourcePackage + " is not installed.");
            var sourceTypes = JsonNode.Parse(basic.Documents[basic.Manifest.Parts.Library!].GetRawText())!["types"]!.AsArray()
                .ToDictionary(t => (string)t!["id"]!, t => t!.AsObject(), StringComparer.Ordinal);
            var files = new Dictionary<string, byte[]>(StringComparer.Ordinal) { ["LICENSE"] = basic.ReadFile("LICENSE") };
            var types = new JsonArray();
            var sources = new JsonArray();
            foreach (string id in DemoTypeIds)
            {
                var source = sourceTypes[id];
                var implementations = source["implementations"]!.DeepClone().AsArray();
                foreach (string file in implementations.SelectMany(i => i!["files"]!.AsArray()).Select(f => (string)f!))
                {
                    if (!file.StartsWith("sources/plc/", StringComparison.Ordinal) || !file.EndsWith(".scl", StringComparison.Ordinal))
                        throw new InvalidOperationException("Demo type " + id + " must use SCL sources under sources/plc/.");
                    files[file] = basic.ReadFile(file);
                }
                // The declared interface carries the bilingual pin comments; the index checks it against the source.
                var pins = source["interface"]!.DeepClone().AsObject();
                // A caller does not connect the static members of a block; only a data type lists them.
                if ((string?)source["kind"] != "UDT") pins.Remove("static");
                var type = new JsonObject { ["id"] = id, ["kind"] = source["kind"]!.DeepClone(), ["version"] = source["version"]!.DeepClone(),
                    ["interface"] = pins, ["implementations"] = implementations };
                if (DemoSimulations.TryGetValue(id, out var simulation)) type["simulation"] = JsonNode.Parse(simulation);
                types.Add(type);
            }
            foreach (var file in files.OrderBy(f => f.Key, StringComparer.Ordinal))
                sources.Add(new JsonObject { ["path"] = file.Key, ["source"] = DemoSourcePackage + "/" + file.Key, ["license"] = "MIT",
                    ["sha256"] = CanonicalJson.HashBytes(file.Value) });
            AddDocument(files, "library.json", new JsonObject { ["types"] = types, ["libraries"] = new JsonArray() });
            AddDocument(files, "sources.json", new JsonObject { ["format"] = "tiamcp.demo-components/1", ["package"] = DemoSourcePackage,
                ["packageVersion"] = basic.Manifest.Version, ["files"] = sources });
            var manifest = JsonNode.Parse(basic.Documents["package.json"].GetRawText())!.AsObject();
            manifest["kind"] = "componentLibrary";
            manifest["id"] = DemoPackageId;
            manifest["version"] = DemoPackageVersion;
            manifest["title"] = new JsonObject { ["en-US"] = "Demo components", ["zh-CN"] = "演示组件" };
            manifest["license"] = "MIT";
            manifest["targets"]!["hmi"] = new JsonArray();
            manifest["parts"] = new JsonObject { ["library"] = "library.json" };
            manifest["files"] = new JsonArray(files.OrderBy(f => f.Key, StringComparer.Ordinal)
                .Select(f => (JsonNode)new JsonObject { ["path"] = f.Key, ["sha256"] = CanonicalJson.HashBytes(f.Value) }).ToArray());
            AddDocument(files, "package.json", manifest);
            RequireLimits(files, new PackageLoadLimits());
            var package = StandardPackageLoader.Finish(files);
            var index = LibraryInterfaceIndexer.Index(package);
            if (index.Errors.Count != 0 || index.Cards.Count != DemoTypeIds.Count || index.Cards.Any(c => (string?)c.Json["interfaceSource"] != "declared"))
                throw new InvalidOperationException("The demo component package does not index with its declared interface for every type.");
            return package;

            static void AddDocument(Dictionary<string, byte[]> files, string name, JsonObject value)
                => files.Add(name, CanonicalJson.Encode(CanonicalJson.Parse(value.ToJsonString())));
        }
    }
}
