using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Adapters.Contracts.Candidates;
using TiaMcp.Core.Security;
using TiaMcp.Logic.Generation;
using TiaMcp.Logic.V4;
using TiaMcp.Core.Protocol.Audit;
using TiaMcp.Core.Protocol.Locations;
using TiaMcp.Core.Protocol.Settings;
using TiaMcp.Core.Protocol.V4;
using TiaMcp.Logic.V4.Inputs;
using TiaMcp.Shared;
using TiaMcpServer.ModelContextProtocol;
using TiaMcp.McpSdk;

namespace TiaMcp.ToolPipeline.ModelContextProtocol
{
    internal sealed partial class GenerationExecutionSession
    {
        internal CallToolResult Plan(StandardPackage package, string machineJson, string[]? adopt = null)
        {
            MachineDescription machine;
            try { machine = package.ValidateMachine(machineJson); }
            catch (GenerationValidationException ex)
            {
                throw new GenerationValidationException(ex.Errors.Select(e => new GenerationValidationError("/machine" + e.Path, e.Rule, e.Message)));
            }
            new GenerationArtifacts(root()).ExpireUnreferenced(now());
            string release = McpServer.ReleaseKey;
            if (machine.Target.Release != release)
                throw new GenerationValidationException(new[] { new GenerationValidationError("/machine/target/release", "release",
                    "Select the TIA Portal version used by this session.") });
            bool newProject = machine.Target.Project.Mode == "new";
            var before = Target(allowUnbound: newProject);
            if (newProject ? before.Project.Length != 0 : GenerationProjectPath.CanonicalIdentity(machine.Target.Project.ProjectIdentity!)
                != GenerationProjectPath.CanonicalIdentity(before.Project))
                throw new GenerationCallRejectionException(new Error(newProject ? "New-project planning requires a connected portal without a bound project."
                            : "Bind the intended existing project first and supply its exact project file.",
                            new PreconditionFailedDetails("generation-project", before.Project,
                                newProject ? null : "/machine/target/project/projectIdentity")));
            string project = newProject ? GenerationProjectPath.CreationFile(release, machine.Target.Project.Directory!, machine.Target.Project.Name!) : before
                .Project;
            var options = new GenerationPlanningOptions {
                ArtifactRoot = Path.Combine(root(), "artifacts"), Lineage = Records.TryGetLineage(project, release, out var lineage) ? lineage : null,
                RecordPath = GenerationRecordFile.DefaultPath(project), Adopt = (adopt ?? Array.Empty<string>()).ToList() };
            foreach (var station in machine.Stations) options.SoftwarePaths[station.Id] = machine.Target.Project.SoftwarePath ?? station.Id;
            var observed = newProject ? new ProjectModel { ProjectIdentity = project } : Observe(machine, before.Project, options);
            LoadOwnership(project, release, observed, options);
            var result = GenerationPlanner.Build(package, machineJson, observed, options, useBoundProjectIdentity: true);
            // Only plans that place library objects read libraries; every other plan keeps its observation sequence.
            if (result.LibraryRequests.Count != 0)
            {
                options.LibraryObservations = ObserveLibraries(result.LibraryRequests);
                result = GenerationPlanner.Build(package, machineJson, observed, options, useBoundProjectIdentity: true);
            }
            result.Plan.PlanId = "gen-"
                + Digest(CanonicalJson.Hash(JsonSerializer.SerializeToElement(new { plannerId = result.Plan.PlanId, binding = before.Binding })));
            foreach (var record in result.Plan.Steps.Where(s => s.Tool == "PublishGenerationRecord")) record.Arguments["planId"] = JsonSerializer
                .SerializeToElement(result.Plan.PlanId);
            PrepareArguments(result.Plan, project);
            if (Target(allowUnbound: newProject) != before)
                throw new GenerationCallRejectionException(new Error("Project binding changed during readback.",
                        new PlanStaleDetails(Digest(result.Plan.PlanHash), "identity")));
            result.Plan.PlanHash = GenerationDocuments.PlanHash(GenerationDocuments.Canonical(result.Plan));
            result.StageArtifacts();
            foreach (var backup in result.Plan.Steps.Where(s => s.Tool == "ArchiveSavedProject"))
                Directory.CreateDirectory(Path.GetDirectoryName(backup.Arguments["archivePath"].GetString()!)!);
            var pending = Pending(result.Plan, result.Plan.Steps, before.Binding, "preview", new ApprovalSettings(true, 120));
            int approvalBytes = JsonSerializer.SerializeToUtf8Bytes(pending).Length;
            if (approvalBytes > ApprovalFrames.MaximumBytes)
                throw new GenerationCallRejectionException(new Error("The generated plan exceeds the Workbench approval frame budget. Split the machine.",
                    new LimitExceededDetails("approval-frame", ApprovalFrames.MaximumBytes, approvalBytes)));
            lock (sync)
            {
                foreach (var id in plans.Where(p => p.Value.Expires < now()).Select(p => p.Key).ToArray()) plans.Remove(id);
                if (plans.Count >= 32 && !plans.ContainsKey(result.Plan.PlanId))
                    throw new GenerationCallRejectionException(new Error("The session already holds 32 unexpired plans.",
                            new LimitExceededDetails("session-plans", 32, plans.Count + 1)));
                plans[result.Plan.PlanId] = new Stored(result, before.Binding, project, release, now().AddMinutes(10), before.Project, options.SoftwarePaths);
            }
            return McpServer.V4Result("PlanProjectGeneration", new JsonObject { ["plan"] = JsonNode.Parse(result.CanonicalPlan), ["expectedProject"] = project,
                ["expiresUtc"] = now().AddMinutes(10).ToString("O") });
        }
        private void PrepareArguments(GenerationPlan plan, string project)
        {
            var unavailable = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
            void Unavailable(string phase, string reason)
            {
                if (!unavailable.TryGetValue(phase, out var reasons)) unavailable[phase] = reasons = new SortedSet<string>(StringComparer.Ordinal);
                reasons.Add(reason);
            }
            foreach (var step in plan.Steps)
            {
                var tool = descriptor(step.Tool);
                if (tool == null) {
                    step.Availability.Tool = "absent"; Unavailable(step.Phase, "Tool " + step.Tool + " is not registered on this release."); continue; }
                step.Availability.Tool = "present";
                var schema = tool.ImplementationSchema.GetProperty("properties");
                if (schema.TryGetProperty("expectedProjectFile", out _)) step.Arguments["expectedProjectFile"] = JsonSerializer.SerializeToElement(project);
                if (schema.TryGetProperty("confirm", out _)) step.Arguments["confirm"] = JsonSerializer.SerializeToElement(true);
                if (schema.TryGetProperty("plc", out _) && step.Arguments.TryGetValue("softwarePath", out var plc))
                { step.Arguments.Remove("softwarePath"); step.Arguments["plc"] = plc; }
                if (schema.TryGetProperty("group", out _) && step.Arguments.TryGetValue("groupPath", out var group))
                { step.Arguments.Remove("groupPath"); step.Arguments["group"] = group; }
                if (schema.TryGetProperty("mode", out _)) {
                    step.Arguments.Remove("dryRun"); step.Arguments["mode"] = JsonSerializer.SerializeToElement("apply"); }
                if (schema.TryGetProperty("expectedPlanHash", out _) && !step.Arguments.ContainsKey("expectedPlanHash"))
                    if (!StepReviewRules.Supports(step) || schema.TryGetProperty("mode", out _))
                        Unavailable(step.Phase, "Tool " + step.Tool
                                + " has no reviewed current-policy preview rule; replan after its prerequisites are complete.");
                var validationArguments = JsonSerializer.SerializeToNode(step.Arguments)!.AsObject();
                if (StepReviewRules.Supports(step)) validationArguments["expectedPlanHash"] = new string('0', 64);
                var prepared = TiaMcp.FoundationHost.CanonicalParameterTool.ApplyDefaults(step.Tool,
                    new ToolArguments(JsonSerializer.SerializeToElement(validationArguments)), out var error, prepareDirectory: false);
                error ??= new InputSchema(tool.Tool.InputSchema).Validate(
                    TiaMcp.FoundationHost.CanonicalParameterTool.PublicArguments(tool, prepared).Json, "arguments");
                if (error != null) Unavailable(step.Phase, "Tool " + step.Tool + " cannot bind the planner arguments: " + error.Message);
                step.ArgumentDigest = CanonicalJson.ArgumentHash(JsonSerializer.SerializeToElement(step.Arguments));
            }
            bool changed;
            do
            {
                changed = false;
                foreach (var step in plan.Steps.Where(s => !unavailable.ContainsKey(s.Phase)))
                    if (step.DependsOn.Any(id => plan.Steps.Any(s => s.Id == id && unavailable.ContainsKey(s.Phase))))
                    { Unavailable(step.Phase, "A required phase is unavailable; replan after its prerequisites are complete."); changed = true; }
            } while (changed);
            foreach (var pair in unavailable) plan.Unavailable
                .Add(new GenerationPlanUnavailableItem { Phase = pair.Key, Reason = string.Join(" ", pair.Value) });
            plan.Steps.RemoveAll(s => unavailable.ContainsKey(s.Phase));
            // Final actions must not create the impression of compiling/saving an otherwise empty generation.
            if (plan.Adopt.Count == 0 && plan.Steps.All(s => s.Phase == "compile" || s.Phase == "save" || s.Phase == "record" || s.Key == "project/backup"))
                plan.Steps.Clear();
        }
        private ProjectModel Observe(MachineDescription machine, string identity, GenerationPlanningOptions options)
        {
            var observed = new ProjectModel { ProjectIdentity = identity };
            var tree = Read("GetProjectTree");
            foreach (var station in machine.Stations)
            {
                var nodes = Walk(tree).Where(n => (string?)n["name"] == station.Id).ToArray();
                foreach (var node in nodes.Where(n => (string?)n["kind"] == "device" || n["deviceItems"] != null))
                    observed.Devices.Add(new ProjectDevice { Station = station.Id, Name = station.Id,
                        Article = (string?)node["articleNumber"] ?? "", Firmware = (string?)node["version"] ?? "" });
                string? textTree = (string?)tree["tree"] ?? (string?)tree["value"];
                if (nodes.Length == 0 && textTree != null)
                    ObserveTextStation(textTree, station.Id, observed);
                if (!machine.Devices.Any(d => d.Station == station.Id)) continue;
                string software = machine.Target.Project.SoftwarePath ?? station.Id;
                var softwareTree = Read("GetSoftwareTree", new JsonObject { ["softwarePath"] = software });
                string exactSoftware = (string?)softwareTree["meta"]?["softwarePath"] ?? (string?)softwareTree["softwarePath"] ?? software;
                options.SoftwarePaths[station.Id] = exactSoftware;
                software = exactSoftware;
                var paths = (softwareTree["paths"] ?? softwareTree["meta"]?["paths"]) as JsonArray;
                if (paths == null)
                    throw new GenerationCallRejectionException(new Error("Software readback has no complete canonical path inventory.",
                            new PreconditionFailedDetails("generation-readback", software)));
                foreach (var row in paths.OfType<JsonObject>())
                {
                    string name = (string)row["name"]!;
                    string objectPath = (string)row["objectPath"]!;
                    string path = Uri.UnescapeDataString(objectPath);
                    string group = path.Contains('/') ? path.Substring(0, path.LastIndexOf('/')) : "";
                    string? unit = (string?)row["unitName"];
                    bool inUnit = !string.IsNullOrEmpty(unit);
                    if (inUnit)
                    {
                        // ProjectModel indexes blocks and types by station and name, independently of their group.
                        string scope = "units/" + ObjectPathEncoding.EncodeSegment(unit!);
                        path = objectPath.Length == 0 ? scope : scope + "/" + objectPath;
                        name = path;
                        group = "";
                    }
                    switch ((string?)row["kind"])
                    {
                        case "block": observed.Blocks.Add(new ProjectBlock { Station = station.Id, Name = name, Group = group }); break;
                        case "type": observed.Types.Add(new ProjectType { Station = station.Id, Name = name, Group = group }); break;
                        case "block-group": if (path.Length != 0) observed.Groups
                            .Add(new ProjectGroup { Station = station.Id, Name = path, Kind = inUnit ? "unit-blocks" : "blocks" });
                        break;
                        case "type-group": if (path.Length != 0) observed.Groups
                            .Add(new ProjectGroup { Station = station.Id, Name = path, Kind = inUnit ? "unit-types" : "types" });
                        break;
                        case "unit": case "tag-table": case "tag-group": case "external-source": case "source-group": break;
                        default: throw new GenerationCallRejectionException(new Error(
                            $"The selected PLC software returned an unrecognized inventory row '{row["kind"]}' at '{objectPath}'.",
                            new PreconditionFailedDetails("generation-readback", software, "/machine/target/project/softwarePath")));
                    }
                }
                foreach (var item in Items(Read("ListPlcExternalSources", new JsonObject { ["softwarePath"] = software })))
                    observed.ExternalSources.Add(new ProjectExternalSource { Station = station.Id, Name = Name(item) });
                foreach (var item in Items(Read("ListPlcTagTables", new JsonObject { ["softwarePath"] = software })))
                {
                    string table = Name(item); observed.TagTables.Add(new ProjectTagTable { Station = station.Id, Name = table });
                    foreach (var tag in Items(Read("ListPlcTags", new JsonObject { ["plc"] = software, ["table"] = table })))
                        observed.Tags
                            .Add(new ProjectTag {
                                Station = station.Id, Table = table, Name = Name(tag), DataType = (string?)tag?["dataType"]
                                    ?? throw new ArgumentException("Missing tag type."), Address = (string?)tag?["value"]
                                    ?? throw new ArgumentException("Missing tag address.")
                            });
                }
            }
            return observed;
        }
        // READ-only library facts (Q1, Q5): the open global libraries, every version of each library type, and each master copy. Nothing is
        // opened, upgraded, saved or archived; the planner turns missing facts into precise unavailable reasons.
        private GenerationLibraryObservations ObserveLibraries(IReadOnlyList<GenerationLibraryRequest> requests)
        {
            var observations = new GenerationLibraryObservations();
            var list = ReadData("ManageGlobalLibrary", new JsonObject { ["action"] = "list" }, false, out var listBody);
            var open = list == null ? null : Records(list).OfType<JsonObject>()
                .Select(r => (string?)r["values"]?["Name"] ?? (string?)r["name"]).Where(n => !string.IsNullOrEmpty(n)).Select(n => n!).ToArray();
            foreach (var library in requests.GroupBy(r => r.Library, StringComparer.Ordinal))
            {
                string file = library.First().FileName;
                if (open == null)
                {
                    observations.Failures[library.Key] = "ManageGlobalLibrary(action=list) could not read the open global libraries"
                        + Failure(listBody) + "; replan when the read succeeds.";
                    continue;
                }
                string stem = Path.GetFileNameWithoutExtension(file.Replace('\\', '/').Split('/').Last());
                var matches = open.Where(n => string.Equals(n, stem, StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.Ordinal).ToArray();
                if (matches.Length > 1)
                    observations.Failures[library.Key] = "ManageGlobalLibrary(action=list) shows several open libraries named " + stem + " ("
                        + string.Join(", ", matches) + "); the list has no file paths, so libraries are matched by name (the file name " + file
                        + " without extension). Close all but the one for " + file + " and replan.";
                if (matches.Length != 1) continue;
                string name = matches[0];
                observations.OpenLibraries[library.Key] = name;
                // One overview per library with master copies: its master-copy tree lists each copy's ContentDescriptions.
                (List<(string[] Segments, List<string> Contents)> Copies, bool Truncated, string? Failure)? copies =
                    library.Any(r => r.Kind == "masterCopy") ? MasterCopyContents(name) : null;
                foreach (var request in library)
                {
                    string key = GenerationLibraryObservations.Key(request.Library, request.Path);
                    if (request.Kind == "masterCopy")
                    {
                        var copy = ReadData("ManageLibraryMasterCopy", new JsonObject { ["sourcePath"] = request.Path, ["action"] = "read",
                            ["libraryName"] = name }, false, out var body);
                        if (copy == null)
                            observations.Failures[key] = "ManageLibraryMasterCopy(action=read) did not find master copy " + request.Path + " in library "
                                + name + Failure(body) + ".";
                        else if (copies!.Value.Failure != null) observations.Failures[key] = copies.Value.Failure;
                        else if (copies.Value.Copies.Where(c => SameMasterCopyPath(c.Segments, request.Path)).ToArray() is { Length: > 0 } found)
                        {
                            if (found.Length > 1) observations.Failures[key] = "GetLibraryOverview lists several master copies at " + request.Path
                                + " in library " + name + " (names compare case-insensitively); rename them and replan.";
                            else
                            {
                                observations.MasterCopies.Add(key);
                                observations.MasterCopyContents[key] = found[0].Contents;
                            }
                        }
                        else observations.Failures[key] = copies.Value.Truncated
                            ? "GetLibraryOverview listed only part of the master copies of library " + name + " (more than 5000 items or 16 folder levels)"
                                + " and not " + request.Path + "; move the master copy higher or split the library and replan."
                            : "GetLibraryOverview does not list master copy " + request.Path + " in library " + name
                                + " although ManageLibraryMasterCopy(action=read) found it; replan.";
                        continue;
                    }
                    var type = ReadData("GetLibraryType", new JsonObject { ["libraryName"] = name, ["typePath"] = request.Path, ["limit"] = 500 }, false,
                        out var typeBody);
                    if (type == null || (bool?)type["evidence"]?["truncated"] == true)
                    {
                        observations.Failures[key] = "GetLibraryType did not return every version of " + request.Path + " in library " + name
                            + Failure(typeBody) + ".";
                        continue;
                    }
                    observations.TypeVersions[key] = Records(type).OfType<JsonObject>().Select(v => new GenerationLibraryTypeVersion {
                        Version = (string?)v["versionNumber"] ?? "", State = (string?)v["state"] ?? "" }).ToList();
                }
            }
            return observations;

            // GetLibraryOverview evidence.masterCopyFolder: { name, masterCopies: [{ name, contents: [{ contentName }] }], folders: [...] }, with
            // *Truncated flags and evidence.truncated when maxDepth/maxItems cut the tree. Each copy keeps its folder and own names as segments:
            // the tree's joined `path` text is not escaped, so a name containing '/' would be ambiguous there.
            (List<(string[] Segments, List<string> Contents)> Copies, bool Truncated, string? Failure) MasterCopyContents(string library)
            {
                var overview = ReadData("GetLibraryOverview", new JsonObject { ["libraryName"] = library, ["includeTypes"] = false,
                    ["includeMasterCopies"] = true, ["maxDepth"] = 16, ["maxItems"] = 5000 }, false, out var body);
                var copies = new List<(string[] Segments, List<string> Contents)>();
                if (overview?["evidence"]?["masterCopyFolder"] is not JsonObject root)
                    return (copies, false, "GetLibraryOverview could not list the master copies of library " + library + Failure(body)
                        + "; replan when the read succeeds.");
                bool truncated = (bool?)overview["evidence"]?["truncated"] == true;
                var folders = new Stack<(JsonObject Folder, string[] Segments)>(new[] { (root, Array.Empty<string>()) });
                while (folders.Count != 0)
                {
                    var (folder, segments) = folders.Pop();
                    truncated |= folder.Any(p => p.Key.EndsWith("Truncated", StringComparison.Ordinal) && (bool?)p.Value == true);
                    foreach (var copy in (folder["masterCopies"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
                        copies.Add((segments.Append((string)copy["name"]!).ToArray(),
                            (copy["contents"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().Select(c => (string?)c["contentName"] ?? "").ToList()));
                    foreach (var child in (folder["folders"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
                        folders.Push((child, segments.Append((string)child["name"]!).ToArray()));
                }
                return (copies, truncated, null);
            }
            // ManageLibraryMasterCopy sourcePath has no segment escaping: the adapter splits it at '/' and '\' (HardwarePath.Parts) and finds
            // each folder and the copy by exact name, ignoring case (PlcGroupOperations.Find). A name that contains a separator therefore
            // never matches, and '%' is an ordinary character.
            static bool SameMasterCopyPath(string[] segments, string sourcePath)
                => sourcePath.Replace('\\', '/').Split('/').SequenceEqual(segments, StringComparer.OrdinalIgnoreCase);
            static JsonArray Records(JsonObject data) => (data["evidence"]?["records"] ?? data["records"]) as JsonArray ?? new JsonArray();
            static string Failure(JsonObject? body) => (string?)body?["error"]?["message"] is { Length: > 0 } message ? " (" + message + ")" : "";
        }
        private void ObserveTextStation(string tree, string station, ProjectModel observed)
        {
            var lines = tree.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].TrimEnd();
                if (line.TrimStart() != "Device: " + station) continue;
                var device = new ProjectDevice { Station = station, Name = station };
                observed.Devices.Add(device);
                int indent = line.Length - line.TrimStart().Length;
                var paths = new List<string>();
                while (i + 1 < lines.Length)
                {
                    string child = lines[i + 1].TrimEnd();
                    if (child.Length - child.TrimStart().Length <= indent) break;
                    i++;
                    const string marker = " [softwarePath=";
                    int start = child.LastIndexOf(marker, StringComparison.Ordinal);
                    if (start >= 0 && child.TrimStart().StartsWith("PlcSoftware: ", StringComparison.Ordinal)
                            && child.EndsWith("]", StringComparison.Ordinal))
                        paths.Add(child.Substring(start + marker.Length, child.Length - start - marker.Length - 1));
                }
                if (paths.Count != 1) continue;
                // An existing station with unreadable catalog identity will conflict with the requested device.
                var item = ReadData("GetDeviceItemInfo", new JsonObject { ["deviceItemPath"] = paths[0] }, true, out _);
                if (item?["attributes"] is not JsonArray attributes) continue;
                string Value(string name) => (string?)attributes.OfType<JsonObject>().SingleOrDefault(a => (string?)a["name"] == name)?["value"] ?? "";
                device.Article = Value("OrderNumber");
                device.Firmware = Value("FirmwareVersion");
            }
        }

        private static IEnumerable<JsonObject> Walk(JsonNode? node)
        {
            if (node is JsonObject obj) { yield return obj; foreach (var pair in obj) foreach (var child in Walk(pair.Value)) yield return child; }
            else if (node is JsonArray array) foreach (var item in array) foreach (var child in Walk(item)) yield return child;
        }
        private static JsonArray Items(JsonObject data) => data["items"] as JsonArray ?? throw new ArgumentException("Complete item inventory is missing.");
        private static string Name(JsonNode? item) => item is JsonValue value ? value.GetValue<string>() : (string?)(item?["name"] ?? item?["Name"])
            ?? throw new ArgumentException("Inventory name is missing.");
        private static JsonObject? Body(CallToolResult result) =>
            (result.Structured() ?? JsonNode.Parse((result.Content.FirstOrDefault() as TextContentBlock)?.Text ?? "null")) as JsonObject;
    }
}
