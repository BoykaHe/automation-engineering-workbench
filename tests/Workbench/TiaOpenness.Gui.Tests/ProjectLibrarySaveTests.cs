using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using TiaMcp.Core.Protocol.Locations;
using TiaOpenness.Contracts.Models;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Services;
using TiaOpenness.Gui.ViewModels;
using TiaOpenness.Gui.Views;
using Xunit;

namespace TiaOpenness.Gui.Tests;

/// <summary>"存入外挂库" on the Project page: closure export, preview review, publish with the plan hash, staging lifetime.</summary>
[Collection(WpfCollection.Name)]
public sealed class ProjectLibrarySaveTests(WpfContext wpf)
{
    private const string Plc = "Line/PLC";
    private static readonly string PlanHash = new('c', 64);
    private static readonly string FileHash = new('a', 64);

    /// <summary>An operator session that answers the export, type inventory and component library tools synchronously.</summary>
    private sealed class LibrarySession : IMcpSessionClient
    {
        internal readonly List<(string Tool, IReadOnlyDictionary<string, object?> Args)> Calls = [];
        internal readonly HashSet<string> Tools = ["ListPlcBlocks", "ExportPlcBlock", "ExportPlcType", "ListPlcTypes", "ExtractComponentLibrary"];
        /// <summary>The missing closure members the candidate report lists in each round (1-based).</summary>
        internal Func<int, (string Name, string Kind)[]> Missing = _ => [];
        internal string? PreviewRefusal, PublishRefusal;
        internal string BlockGroup = "Program blocks/", TypeGroup = "Types/";
        internal int Rounds;
        /// <summary>The candidate report of this round runs after another client bound another project.</summary>
        internal int RebindAtRound;
        /// <summary>Changes the bound project file when a round's candidate report runs.</summary>
        internal Func<int, string?>? BindAtRound;
        internal string BoundFile = @"D:\Fixture\Line.ap21";
        public string SessionKey => "fixture";
        public JsonObject State => new() { ["releaseKey"] = "21",
            ["binding"] = new JsonObject { ["projectFile"] = BoundFile, ["processId"] = 4204, ["bindingEpoch"] = 1 } };
        public JsonObject? ToolSchema(string tool)
        {
            if (!Tools.Contains(tool)) return null;
            string[] parameters = tool switch {
                "ExportPlcBlock" => ["softwarePath", "blockPath", "exportPath", "preservePath", "dryRun", "stripVolatile"],
                "ExportPlcType" => ["softwarePath", "typePath", "exportPath", "preservePath", "dryRun", "stripVolatile"],
                "ExtractComponentLibrary" => ["sourceDirectory", "blockNames", "packageId", "version", "dryRun", "expectedPlanHash"],
                _ => ["softwarePath"] };
            var properties = new JsonObject();
            foreach (var p in parameters) properties[p] = new JsonObject();
            return new() { ["properties"] = properties };
        }

        public Task<JsonObject> CallAsync(string tool, IReadOnlyDictionary<string, object?> arguments, CancellationToken token = default)
        {
            Calls.Add((tool, new Dictionary<string, object?>(arguments)));
            bool apply = arguments.TryGetValue("dryRun", out var dry) && dry is false;
            JsonNode data;
            string? refusal = null;
            switch (tool)
            {
                case "ListPlcBlocks":
                    data = new JsonObject { ["items"] = new JsonArray(Block("FB_Motor", "FB"), Block("FC_Scale", "FC"), Block("FB_Helper", "FB"),
                        Block("DB_Data", "GlobalDB"), Block("Main", "OB"), Block("FB_Inner", "FB")) };
                    break;
                case "ExportPlcBlock" or "ExportPlcType":
                    string path = (string)arguments[tool == "ExportPlcBlock" ? "blockPath" : "typePath"]!;
                    string root = (string)arguments["exportPath"]!;
                    string[] names = path.Split('/').Select(Uri.UnescapeDataString).ToArray();
                    if (names.Length > 64 || names.Any(n => string.IsNullOrWhiteSpace(n) || n is "." or ".."
                        || n.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
                        throw new InvalidDataException("Invalid object name");
                    string relative = arguments["preservePath"] is true ? Path.Combine(names) : names[^1];
                    string file = Path.GetFullPath(Path.Combine(root, relative + ".xml"));
                    if (!Directory.Exists(root) || !Directory.Exists(Path.GetDirectoryName(file)) || File.Exists(file))
                        refusal = "Choose a new XML file in an existing directory.";
                    else if (apply) File.WriteAllText(file, "<Document/>");
                    data = new JsonObject { ["outputFile"] = file };
                    break;
                case "ListPlcTypes":
                    data = new JsonObject { ["items"] = new JsonArray(Enumerable.Range(1, 9)
                        .Select(i => (JsonNode)new JsonObject { ["name"] = "UDT_" + i, ["path"] = TypeGroup + "UDT_" + i })
                        .Append(new JsonObject { ["name"] = "UDT_Motor", ["path"] = TypeGroup + "UDT_Motor" }).ToArray()) };
                    break;
                case "ExtractComponentLibrary" when arguments["blockNames"] is string[] { Length: 0 }:
                    var missing = Missing(++Rounds);
                    if (Rounds == RebindAtRound) BoundFile = @"D:\Fixture\Other.ap21";
                    if (BindAtRound?.Invoke(Rounds) is { } bound) BoundFile = bound;
                    data = new JsonObject { ["candidates"] = new JsonArray(new JsonObject { ["name"] = "FB_Motor",
                        ["missing"] = new JsonArray(missing.Select(m => (JsonNode)new JsonObject { ["name"] = m.Name, ["kind"] = m.Kind,
                            ["from"] = "FB_Motor", ["reason"] = "Not in the supplied exports" }).ToArray()) }) };
                    break;
                case "ExtractComponentLibrary" when !apply:
                    refusal = PreviewRefusal;
                    data = Preview((string)arguments["packageId"]!, (string)arguments["version"]!);
                    break;
                case "ExtractComponentLibrary":
                    refusal = PublishRefusal;
                    data = Preview((string)arguments["packageId"]!, (string)arguments["version"]!);
                    data["dryRun"] = false; data["executed"] = true;
                    break;
                default: throw new InvalidOperationException(tool);
            }
            return Task.FromResult(refusal != null
                ? new JsonObject { ["schemaVersion"] = 4, ["ok"] = false, ["data"] = null,
                    ["error"] = new JsonObject { ["code"] = "INVALID_ARGUMENT", ["message"] = refusal }, ["meta"] = new JsonObject { ["tool"] = tool } }
                : new JsonObject { ["schemaVersion"] = 4, ["ok"] = true, ["data"] = data, ["error"] = null,
                    ["meta"] = new JsonObject { ["tool"] = tool, ["paging"] = null } });
        }

        private JsonObject Block(string name, string kind) => new() { ["name"] = name, ["path"] = BlockGroup + name, ["typeName"] = kind };

        private static JsonObject Preview(string packageId, string version) => JsonNode.Parse($$"""
            {"id":"{{packageId}}","version":"{{version}}","targetPath":"D:\\Data\\standards\\{{packageId}}\\{{version}}","dryRun":true,
             "executed":false,"planHash":"{{PlanHash}}","blocks":["FB_Motor"],
             "sources":[{"source":"FB_Motor.xml","path":"plc/FB_Motor.xml","sha256":"{{FileHash}}"}],
             "cards":[{"name":"FB_Motor","kind":"FB","interface":{"input":[{"name":"Start","type":"Bool"}],"output":[{"name":"Running","type":"Bool"}]},
                       "interfaceSource":"source"}],
             "indexErrors":[],"warnings":["FB_Motor: The declared interface differs from the source at input."],"emptyCards":[]}
            """)!.AsObject();

        public event EventHandler<JsonObject>? StateChanged { add { } remove { } }
        public event EventHandler? Detached { add { } remove { } }
        public Task<IReadOnlyList<OperatorSession>> DiscoverAsync(string releaseKey, CancellationToken token = default) => throw new NotSupportedException();
        public Task AttachAsync(OperatorSession session, CancellationToken token = default) => throw new NotSupportedException();
        public Task CreateAsync(string releaseKey, CancellationToken token = default) => throw new NotSupportedException();
        public Task DetachAsync() => Task.CompletedTask;
        public void CancelPending() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed record Run(EngineeringViewModel Model, WorkbenchActivity Activity, string Root, List<LibrarySaveReview> Reviews,
        List<ComponentLibraryChangedEventArgs> Changes)
    {
        internal string[] StagingDirectories => Directory.Exists(Root) ? Directory.GetDirectories(Root) : [];
    }

    private void WithPage(LibrarySession session, Action<Run> test, bool approve = true, bool name = true, string focus = "FB_Motor")
    {
        string root = Path.Combine(McpOperatorFixture.RepositoryRoot, "bin-build", "library-save-" + Guid.NewGuid().ToString("N"));
        try
        {
            wpf.Run(() =>
            {
                var activity = new WorkbenchActivity();
                var reviews = new List<LibrarySaveReview>();
                var dialogs = new FakeDialogService { IdentityAnswer = proposal => name ? proposal : null,
                    ReviewAnswer = review => { reviews.Add(review); return approve; } };
                using var model = new EngineeringViewModel(new McpProjectClient(session), dialogs, activity);
                var run = new Run(model, activity, root, reviews, []);
                model.LibraryStagingRoot = root;
                model.ComponentLibraryChanged += (_, change) => run.Changes.Add(change);
                var device = new DeviceInfo { Id = Plc, Name = "PLC", Category = "Plc" };
                model.Devices.Add(device);
                model.SelectedDevice = device;
                Assert.Equal(6, model.Blocks.Count);
                model.FocusedBlock = model.Blocks.Single(row => row.Name == focus);
                test(run);
                activity.Dispose();
            });
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
    }

    private static void Execute(Run run)
    {
        Assert.True(run.Model.SaveToLibrary.CanExecute(null), run.Model.SaveToLibraryHint);
        run.Model.SaveToLibrary.Execute(null);
        // The fake session answers synchronously, so the command has completed.
        Assert.False(run.Model.SaveToLibrary.IsRunning);
    }

    [Fact]
    public void Closure_loop_exports_a_missing_FB_and_UDT_then_publishes_the_reviewed_preview_and_deletes_staging()
    {
        var session = new LibrarySession { Missing = round => round == 1 ? [("FB_Helper", "block"), ("UDT_Motor", "type")] : [] };
        WithPage(session, run =>
        {
            Execute(run);
            var exports = session.Calls.Where(c => c.Tool is "ExportPlcBlock" or "ExportPlcType" && Equals(c.Args["dryRun"], false)).ToArray();
            Assert.Equal(new[] { "Program blocks/FB_Motor", "Program blocks/FB_Helper", "Types/UDT_Motor" },
                exports.Select(c => (string)(c.Args.GetValueOrDefault("blockPath") ?? c.Args["typePath"])!));
            Assert.All(exports, c => Assert.Equal(true, c.Args["stripVolatile"]));
            string staging = (string)exports[0].Args["exportPath"]!;
            Assert.Equal(Path.Combine(run.Root, Path.GetFileName(Path.GetDirectoryName(staging))!, "exports"), staging);
            Assert.StartsWith("library-extract-", Path.GetFileName(Path.GetDirectoryName(staging)), StringComparison.Ordinal);
            Assert.Equal(2, session.Rounds);
            var extract = session.Calls.Where(c => c.Tool == "ExtractComponentLibrary").ToArray();
            Assert.All(extract, c => Assert.Equal(staging, c.Args["sourceDirectory"]));
            var preview = extract[2]; var publish = extract[3];
            Assert.Equal(true, preview.Args["dryRun"]);
            Assert.Equal(new[] { "FB_Motor" }, (string[])preview.Args["blockNames"]!);
            Assert.Equal("components.fb_motor", preview.Args["packageId"]);
            Assert.Equal("1.0.0", preview.Args["version"]);
            Assert.Equal(false, publish.Args["dryRun"]);
            Assert.Equal(PlanHash, publish.Args["expectedPlanHash"]);
            Assert.Equal(4, extract.Length);

            var review = Assert.Single(run.Reviews);
            Assert.Equal(new LibrarySource("plc/FB_Motor.xml", FileHash), Assert.Single(review.Sources));
            var card = Assert.Single(review.Cards);
            Assert.Equal(new[] { "input Start : Bool", "output Running : Bool" }, card.Pins);
            Assert.Single(review.Warnings);
            Assert.Empty(review.EmptyCards);
            var sections = LibrarySaveDialog.Sections(review);
            Assert.Contains(sections.SelectMany(s => s.Lines), line => line == FileHash + "  plc/FB_Motor.xml");
            Assert.Contains(sections.SelectMany(s => s.Lines), line => line == "    input Start : Bool");

            var change = Assert.Single(run.Changes);
            Assert.Equal(("components.fb_motor", "1.0.0"), (change.PackageId, change.Version));
            Assert.Empty(run.StagingDirectories);
            Assert.Equal(Loc.Current.T("Project.LibrarySaved", "components.fb_motor", "1.0.0"), run.Activity.Status);
        });
    }

    [Fact]
    public void Closure_loop_stops_at_the_round_cap_and_keeps_staging_without_a_preview()
    {
        // Every round reports another missing data type, so the loop never closes on its own.
        var session = new LibrarySession { Missing = round => [("UDT_" + round, "type")] };
        WithPage(session, run =>
        {
            Execute(run);
            Assert.Equal(McpProjectClient.LibraryClosureRounds, session.Rounds);
            Assert.Equal(McpProjectClient.LibraryClosureRounds - 1, session.Calls.Count(c => c.Tool == "ExportPlcType" && Equals(c.Args["dryRun"], false)));
            Assert.DoesNotContain(session.Calls, c => c.Tool == "ExtractComponentLibrary" && c.Args.ContainsKey("packageId"));
            Assert.Empty(run.Reviews);
            Assert.Empty(run.Changes);
            Assert.Equal(Loc.Current.T("Project.LibraryClosureMissing", 6, "UDT_6"), run.Activity.Status);
            Assert.Single(run.StagingDirectories);
        });
    }

    [Fact]
    public void Closure_stops_across_rounds_when_the_project_binding_changes_and_keeps_staging_without_a_preview()
    {
        // Round 1 asks for FB_Helper, round 2 for UDT_Motor; another project is bound before round 2's report returns.
        var session = new LibrarySession { RebindAtRound = 2,
            Missing = round => round switch { 1 => [("FB_Helper", "block")], 2 => [("UDT_Motor", "type")], _ => [] } };
        WithPage(session, run =>
        {
            Execute(run);
            Assert.Equal(2, session.Rounds);
            var exports = session.Calls.Where(c => c.Tool is "ExportPlcBlock" or "ExportPlcType").ToArray();
            Assert.Equal(new[] { "Program blocks/FB_Motor", "Program blocks/FB_Motor", "Program blocks/FB_Helper", "Program blocks/FB_Helper" },
                exports.Select(c => (string?)c.Args.GetValueOrDefault("blockPath")));
            int report = session.Calls.FindLastIndex(c => c.Tool == "ExtractComponentLibrary");
            Assert.DoesNotContain(session.Calls.Skip(report + 1), c => c.Tool != "ExtractComponentLibrary");
            Assert.DoesNotContain(session.Calls, c => c.Tool == "ListPlcTypes");
            Assert.DoesNotContain(session.Calls, c => c.Tool == "ExtractComponentLibrary" && c.Args.ContainsKey("packageId"));
            Assert.Empty(run.Reviews);
            Assert.Empty(run.Changes);
            Assert.Equal(Loc.Current["Project.BindingChanged"], run.Activity.Status);
            Assert.Single(run.StagingDirectories);
        });
    }

    [Fact]
    public void Closure_pins_a_binding_that_appears_mid_run_and_stops_when_it_then_changes()
    {
        // The selected block exports unbound; round 1 finds a bound project and round 2 another one.
        var session = new LibrarySession { BoundFile = "",
            BindAtRound = round => round == 1 ? @"D:\Fixture\Line.ap21" : @"D:\Fixture\Other.ap21",
            Missing = round => round switch { 1 => [("FB_Helper", "block")], 2 => [("UDT_Motor", "type")], _ => [] } };
        WithPage(session, run =>
        {
            Execute(run);
            Assert.Equal(2, session.Rounds);
            var exports = session.Calls.Where(c => c.Tool is "ExportPlcBlock" or "ExportPlcType").ToArray();
            Assert.Equal(new[] { "Program blocks/FB_Motor", "Program blocks/FB_Motor", "Program blocks/FB_Helper", "Program blocks/FB_Helper" },
                exports.Select(c => (string?)c.Args.GetValueOrDefault("blockPath")));
            Assert.DoesNotContain(session.Calls, c => c.Tool == "ListPlcTypes");
            Assert.Empty(run.Reviews);
            Assert.Equal(Loc.Current["Project.BindingChanged"], run.Activity.Status);
            Assert.Single(run.StagingDirectories);
        });
    }

    [Theory, InlineData(true), InlineData(false)]
    public void Nested_block_and_type_groups_are_ready_before_preview_and_decoded_once(bool groupedBlocks)
    {
        string prefix = groupedBlocks ? "Line%201/A%252F/" : "";
        var session = new LibrarySession { BlockGroup = prefix, TypeGroup = "Types/Motor%25/",
            Missing = round => round == 1 ? [("FB_Helper", "block"), ("UDT_Motor", "type")] : [], PublishRefusal = "keep staging" };
        WithPage(session, run =>
        {
            Execute(run);
            var calls = session.Calls.Where(c => c.Tool is "ExportPlcBlock" or "ExportPlcType").ToArray();
            Assert.Equal(new[] { true, false, true, false, true, false }, calls.Select(c => (bool)c.Args["dryRun"]!));
            Assert.Equal(new[] { prefix + "FB_Motor", prefix + "FB_Helper", "Types/Motor%25/UDT_Motor" },
                calls.Where(c => c.Args["dryRun"] is true).Select(c => c.Args.GetValueOrDefault("blockPath") ?? c.Args["typePath"]));
            string exports = Path.Combine(Assert.Single(run.StagingDirectories), "exports");
            Assert.All(calls, c => { Assert.Equal(exports, c.Args["exportPath"]); Assert.Equal(true, c.Args["preservePath"]); });
            string blocks = groupedBlocks ? Path.Combine(exports, "Line 1", "A%2F") : exports;
            Assert.True(File.Exists(Path.Combine(blocks, "FB_Motor.xml")));
            Assert.True(File.Exists(Path.Combine(blocks, "FB_Helper.xml")));
            Assert.True(File.Exists(Path.Combine(exports, "Types", "Motor%", "UDT_Motor.xml")));
            Assert.Single(run.Reviews);
        });
    }

    [Fact]
    public void Read_only_bundle_uses_the_reports_fallback_and_cleans_only_its_own_staging()
    {
        var session = new LibrarySession();
        WithPage(session, run =>
        {
            var locations = ProjectPageTestSupport.ReadOnlyBundle(run.Root);
            Assert.Null(locations.Root);
            var previous = DataLocations.OverrideForTests.Value;
            try
            {
                DataLocations.OverrideForTests.Value = locations;
                run.Model.LibraryStagingRoot = null;
                Execute(run);
                Assert.Single(run.Changes);
                var applied = Assert.Single(session.Calls, c => c.Tool == "ExportPlcBlock" && c.Args["dryRun"] is false);
                string reports = Path.Combine(run.Root, "temp", "TiaMcpReports");
                Assert.Equal(reports, Path.GetDirectoryName(Path.GetDirectoryName((string)applied.Args["exportPath"]!)));
                Assert.Empty(Directory.GetFileSystemEntries(reports));
                Assert.Equal("blocked", File.ReadAllText(Path.Combine(run.Root, "bundle", "data")));
            }
            finally { DataLocations.OverrideForTests.Value = previous; }
        });
    }

    [Fact]
    public async Task Missing_export_root_is_not_created_for_a_grouped_block()
    {
        var session = new LibrarySession();
        using var client = new McpProjectClient(session);
        var dir = Directory.CreateTempSubdirectory("project-missing-");
        try
        {
            string absent = Path.Combine(dir.FullName, "missing");
            await Assert.ThrowsAsync<InvalidOperationException>(() => client.ExportBlockXmlAsync(Plc, "Group/FB", absent, null, false, preservePath: true));
            Assert.Equal(true, Assert.Single(session.Calls).Args["dryRun"]);
            Assert.Empty(dir.GetFileSystemInfos());
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void A_round_without_progress_stops_with_the_member_that_stayed_missing()
    {
        var session = new LibrarySession { Missing = _ => [("FB_Unknown", "block")] };
        WithPage(session, run =>
        {
            Execute(run);
            Assert.Equal(1, session.Rounds);
            Assert.Equal(Loc.Current.T("Project.LibraryClosureMissing", 1, "FB_Unknown"), run.Activity.Status);
            Assert.Empty(run.Reviews);
        });
    }

    [Theory, InlineData(false, true), InlineData(true, false)]
    public void Cancel_publishes_nothing_and_removes_staging(bool name, bool approve)
    {
        var session = new LibrarySession();
        WithPage(session, run =>
        {
            Execute(run);
            Assert.DoesNotContain(session.Calls, c => c.Tool == "ExtractComponentLibrary" && Equals(c.Args.GetValueOrDefault("dryRun"), false));
            Assert.Equal(name ? 1 : 0, run.Reviews.Count);
            Assert.Empty(run.Changes);
            Assert.Empty(run.StagingDirectories);
            Assert.Equal(Loc.Current["Project.LibraryCancelled"], run.Activity.Status);
        }, approve, name);
    }

    [Theory, InlineData(true), InlineData(false)]
    public void A_refusal_appears_verbatim_and_staging_is_kept_for_diagnosis(bool atPublish)
    {
        const string refusal = "The package cannot be published while interface cards list no pins or static members read from the source: FB_Motor.";
        var session = new LibrarySession { PublishRefusal = atPublish ? refusal : null, PreviewRefusal = atPublish ? null : refusal,
            BlockGroup = "" };
        WithPage(session, run =>
        {
            Execute(run);
            Assert.Contains(refusal, run.Activity.Status, StringComparison.Ordinal);
            Assert.Empty(run.Changes);
            string staging = Assert.Single(run.StagingDirectories);
            Assert.True(File.Exists(Path.Combine(staging, "exports", "FB_Motor.xml")));
            Assert.Empty(Directory.GetDirectories(Path.Combine(staging, "exports")));
            Assert.Contains(run.Activity.Entries, entry => entry.Key == "Project.LibraryStagingKept");
            Assert.Equal(atPublish ? 1 : 0, run.Reviews.Count);
        });
    }

    [Theory, InlineData(true), InlineData(false)]
    public void A_refusal_retains_the_grouped_export_without_a_flat_copy(bool atPublish)
    {
        const string refusal = "The package cannot be published while interface cards list no pins or static members read from the source: FB_Motor.";
        var session = new LibrarySession { PublishRefusal = atPublish ? refusal : null, PreviewRefusal = atPublish ? null : refusal };
        WithPage(session, run =>
        {
            Execute(run);
            Assert.Contains(refusal, run.Activity.Status, StringComparison.Ordinal);
            Assert.Empty(run.Changes);
            string staging = Assert.Single(run.StagingDirectories);
            Assert.True(File.Exists(Path.Combine(staging, "exports", "Program blocks", "FB_Motor.xml")));
            Assert.False(File.Exists(Path.Combine(staging, "exports", "FB_Motor.xml")));
            Assert.Contains(run.Activity.Entries, entry => entry.Key == "Project.LibraryStagingKept");
            Assert.Equal(atPublish ? 1 : 0, run.Reviews.Count);
        });
    }

    [Fact]
    public void The_command_is_disabled_with_a_reason_for_DB_OB_selections_and_without_the_tools()
    {
        var session = new LibrarySession();
        WithPage(session, run =>
        {
            var model = run.Model;
            Assert.True(model.SaveToLibrary.CanExecute(null));
            Assert.Equal(Loc.Current["Project.SaveToLibraryHelp"], model.SaveToLibraryHint);
            foreach (string name in new[] { "DB_Data", "Main" })
            {
                model.FocusedBlock = model.Blocks.Single(row => row.Name == name);
                Assert.False(model.SaveToLibrary.CanExecute(null));
                Assert.Equal(Loc.Current["Project.LibraryNeedsFbFc"], model.SaveToLibraryHint);
            }
            model.FocusedBlock = model.Blocks.Single(row => row.Name == "FC_Scale");
            Assert.True(model.SaveToLibrary.CanExecute(null));
            // Ticked blocks take precedence over the focused one; a ticked DB disables the command.
            model.Blocks.Single(row => row.Name == "FB_Motor").Selected = true;
            Assert.True(model.SaveToLibrary.CanExecute(null));
            model.Blocks.Single(row => row.Name == "DB_Data").Selected = true;
            Assert.False(model.SaveToLibrary.CanExecute(null));
            model.Blocks.Single(row => row.Name == "DB_Data").Selected = false;
            foreach (string tool in new[] { "ListPlcTypes", "ExtractComponentLibrary", "ExportPlcBlock", "ExportPlcType" })
            {
                session.Tools.Remove(tool);
                Assert.False(model.SaveToLibrary.CanExecute(null));
                Assert.Equal(Loc.Current["Project.LibraryNeedsSession"], model.SaveToLibraryHint);
                session.Tools.Add(tool);
            }
            Assert.True(model.SaveToLibrary.CanExecute(null));
            model.SaveToLibrary.Execute(null);
            Assert.Equal(new[] { "Program blocks/FB_Motor" }, session.Calls.Where(c => c.Tool == "ExportPlcBlock" && Equals(c.Args["dryRun"], false))
                .Select(c => (string)c.Args["blockPath"]!));
        }, focus: "FB_Motor");
    }

    [Fact]
    public void A_multi_instance_FB_reported_as_a_type_is_exported_as_a_block_and_the_closure_completes()
    {
        // The extractor reports a static multi-instance (inst : "FB_Inner") without a call edge as a missing "type".
        var session = new LibrarySession { Missing = round => round == 1 ? [("FB_Inner", "type")] : [] };
        WithPage(session, run =>
        {
            Execute(run);
            Assert.Contains(session.Calls, c => c.Tool == "ListPlcTypes");
            Assert.DoesNotContain(session.Calls, c => c.Tool == "ExportPlcType");
            Assert.Equal(new[] { "Program blocks/FB_Motor", "Program blocks/FB_Inner" }, session.Calls
                .Where(c => c.Tool == "ExportPlcBlock" && Equals(c.Args["dryRun"], false)).Select(c => (string)c.Args["blockPath"]!));
            Assert.Equal(2, session.Rounds);
            Assert.Single(run.Changes);
        });
    }

    [Fact]
    public void A_member_reported_again_under_another_kind_is_not_exported_twice()
    {
        // Round 1 reports FB_Inner as a type (exported as a block); round 2 still lists it, now as a block. A second export would hit
        // the host's never-overwrite refusal, so the loop stops and reports the member as missing.
        var session = new LibrarySession { Missing = round => round == 1 ? [("FB_Inner", "type")] : [("fb_inner", "block")] };
        WithPage(session, run =>
        {
            Execute(run);
            Assert.Single(session.Calls, c => c.Tool == "ExportPlcBlock" && Equals(c.Args["dryRun"], false)
                && (string)c.Args["blockPath"]! == "Program blocks/FB_Inner");
            Assert.Equal(2, session.Rounds);
            Assert.Equal(Loc.Current.T("Project.LibraryClosureMissing", 2, "fb_inner"), run.Activity.Status);
            Assert.Empty(run.Reviews);
        });
    }

    [Fact]
    public void Ticked_non_FB_rows_hidden_by_the_filter_are_named_in_the_reason()
    {
        WithPage(new LibrarySession(), run =>
        {
            var model = run.Model;
            model.Blocks.Single(row => row.Name == "FB_Motor").Selected = true;
            model.Blocks.Single(row => row.Name == "DB_Data").Selected = true;
            Assert.Equal(Loc.Current["Project.LibraryNeedsFbFc"], model.SaveToLibraryHint);
            model.BlockFilter = "FB_";
            Assert.False(model.SaveToLibrary.CanExecute(null));
            Assert.Equal(Loc.Current.T("Project.LibraryHiddenSelection", "DB_Data"), model.SaveToLibraryHint);
            model.BlockFilter = "";
            Assert.Equal(Loc.Current["Project.LibraryNeedsFbFc"], model.SaveToLibraryHint);
        });
    }

    [Fact]
    public void A_failing_change_subscriber_leaves_the_publish_reported_as_succeeded()
    {
        var session = new LibrarySession();
        WithPage(session, run =>
        {
            run.Model.ComponentLibraryChanged += (_, _) => throw new InvalidOperationException("Libraries page unavailable");
            bool later = false;
            run.Model.ComponentLibraryChanged += (_, _) => later = true;
            Execute(run);
            Assert.Equal(Loc.Current.T("Project.LibrarySaved", "components.fb_motor", "1.0.0"), run.Activity.Status);
            Assert.Contains(run.Activity.Entries, entry => entry.Key == "Project.LibraryNotifyFailed"
                && entry.Message.Contains("Libraries page unavailable", StringComparison.Ordinal));
            Assert.True(later);
            Assert.Single(run.Changes);
            Assert.Empty(run.StagingDirectories);
        });
    }

    [Fact]
    public void Staging_is_only_reported_as_kept_when_it_exists()
    {
        var session = new LibrarySession();
        WithPage(session, run =>
        {
            // A file where the staging parent should be makes the export fail before any staging directory exists.
            string blocked = Path.Combine(run.Root, "file");
            Directory.CreateDirectory(run.Root);
            File.WriteAllText(blocked, "");
            run.Model.LibraryStagingRoot = blocked;
            Execute(run);
            Assert.Empty(run.Changes);
            Assert.DoesNotContain(run.Activity.Entries, entry => entry.Key == "Project.LibraryStagingKept");
            Assert.Contains(run.Activity.Entries, entry => entry.Key == "Log.Error");
        });
    }

    [Theory, InlineData(true, false), InlineData(false, true), InlineData(false, false)]
    public void Review_disables_Publish_when_the_host_would_refuse_and_explains_why(bool emptyCard, bool indexError)
    {
        var review = new LibrarySaveReview("components.fb_motor", "1.0.0", "", PlanHash, ["FB_Motor"], [new("plc/FB_Motor.xml", FileHash)],
            [new("FB_Motor", "FB", [])], [], indexError ? ["library.json: unknown type"] : [], emptyCard ? ["FB_Motor"] : []);
        wpf.Run(() =>
        {
            var dialog = LibrarySaveDialog.ForReview(review);
            try
            {
                bool blocked = emptyCard || indexError;
                Assert.Equal(!blocked, dialog.ApplyAction.IsEnabled);
                Assert.Equal(Loc.Current[blocked ? "Project.LibraryPublishBlocked" : "Project.LibraryReviewBody"], dialog.Body.Text);
                var lines = ((IEnumerable<LibraryReviewSection>)dialog.SectionList.ItemsSource).SelectMany(s => s.Lines).ToArray();
                if (emptyCard) Assert.Contains("FB_Motor", lines);
                if (indexError) Assert.Contains("library.json: unknown type", lines);
            }
            finally { dialog.Close(); }
        });
    }

    [Theory]
    [InlineData("FB_Motor", "components.fb_motor")]
    [InlineData("Ventil 2/Auf", "components.ventil_2_auf")]
    [InlineData("_Hidden", "components.x_hidden")]
    public void Default_package_id_follows_the_package_id_rules(string block, string expected)
        => Assert.Equal(expected, EngineeringViewModel.DefaultLibraryPackageId(block));

    [Fact]
    public void Library_save_sources_have_no_async_void_and_no_FindName()
    {
        string app = Path.Combine(McpOperatorFixture.RepositoryRoot, "src", "Workbench", "App");
        foreach (string file in new[] { "Services/McpProjectClient.Library.cs", "Pages/Project/EngineeringViewModel.Library.cs",
            "Pages/Project/LibrarySaveDialog.xaml.cs" })
        {
            string text = File.ReadAllText(Path.Combine(app, file));
            Assert.DoesNotContain("async void", text, StringComparison.Ordinal);
            Assert.DoesNotContain("FindName(", text, StringComparison.Ordinal);
        }
        // The view model reaches the dialogs through IDialogService only.
        Assert.DoesNotContain("Views.", File.ReadAllText(Path.Combine(app, "Pages/Project/EngineeringViewModel.Library.cs")), StringComparison.Ordinal);
    }
}
