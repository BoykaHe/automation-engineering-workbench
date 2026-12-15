using TiaMcp.Tests.Shared;
using System;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using TiaMcp.Logic.Generation;
using TiaMcp.Core.Protocol.Audit;
using TiaMcp.Core.Protocol.Settings;
using TiaMcp.Core.Protocol.V4;
using Xunit;
using TiaMcp.Shared;

namespace TiaMcp.Offline.Tests
{
    internal static class ApprovalTestDataRoot
    {
        internal static string Root { get; private set; } = "";

        [ModuleInitializer]
        internal static void Initialize()
        {
            Root = Path.Combine(Path.GetTempPath(), "tia-engine-approval-tests-" + Guid.NewGuid().ToString("N"));
            var config = Path.Combine(Root, "config"); Directory.CreateDirectory(config);
            File.WriteAllText(Path.Combine(config, "approval.settings"), "enabled=true\ntimeoutSeconds=1\n", new UTF8Encoding(false));
            Environment.SetEnvironmentVariable("TIA_MCP_DATA_DIRECTORY", Root);
            AppDomain.CurrentDomain.ProcessExit += (_, _) =>
            {
                try { Directory.Delete(Root, true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            };
        }
    }

    public sealed class ApprovalTests
    {
        public sealed class BatchGateProbe
        {
            [global::ModelContextProtocol.Server.McpServerTool(Name = "CreateApprovalFixture"), TiaMcp.Logic.ModelContextProtocol.ToolClassification("L2", "Meta", "WRITE", batchWrite: true)]
            public static global::ModelContextProtocol.Protocol.CallToolResult Write(string target, bool dryRun = true, string outcome = "success")
            {
                InfrastructureContractsTests.BatchProbes.Calls.Add(target + ":" + dryRun);
                if (!dryRun && outcome == "throw") throw new InvalidOperationException("private fixture input");
                if (!dryRun && outcome == "cancel") throw new OperationCanceledException("private fixture input");
                if (!dryRun && outcome == "refusal") return TiaMcp.ToolPipeline.ModelContextProtocol.McpServer.V4Reject("CreateApprovalFixture",
                    new Error("Fixture rejected.", new PreconditionFailedDetails("fixture", null)));
                if (!dryRun && outcome == "failure") return TiaMcp.ToolPipeline.ModelContextProtocol.McpServer.V4Result("CreateApprovalFixture", null,
                    new Error("Fixture failed.", new InternalErrorDetails(null)), Outcome.Failed, Execution.Completed, Completeness.None);
                if (!dryRun && outcome == "unknown") return TiaMcp.ToolPipeline.ModelContextProtocol.McpServer.TargetFailure("CreateApprovalFixture",
                    new IOException("Fixture I/O interruption; token=private-fixture-input"), true);
                return TiaMcp.ToolPipeline.ModelContextProtocol.McpServer.V4Result("CreateApprovalFixture",
                    new System.Text.Json.Nodes.JsonObject { ["target"] = target }, completed: !dryRun);
            }
        }
        public static class SessionApprovalProbe
        {
            internal static int Calls;
            [global::ModelContextProtocol.Server.McpServerTool(Name = "SaveProject"), TiaMcp.Logic.ModelContextProtocol.ToolClassification("L0", "Project", "SESSION")]
            public static global::ModelContextProtocol.Protocol.CallToolResult SaveProject(string mode = "preview", bool confirm = false,
                string expectedPlanHash = "", string expectedProjectFile = "") => Entered("SaveProject");
            [global::ModelContextProtocol.Server.McpServerTool(Name = "SaveProjectCopy"), TiaMcp.Logic.ModelContextProtocol.ToolClassification("L0", "Project", "SESSION")]
            public static global::ModelContextProtocol.Protocol.CallToolResult SaveProjectCopy(string newProjectPath, string mode = "preview", bool confirm = false,
                string expectedPlanHash = "", string expectedProjectFile = "") => Entered("SaveProjectCopy");
            [global::ModelContextProtocol.Server.McpServerTool(Name = "CloseProject"), TiaMcp.Logic.ModelContextProtocol.ToolClassification("L0", "Project", "SESSION")]
            public static global::ModelContextProtocol.Protocol.CallToolResult CloseProject(bool saveChanges = false, bool discardChanges = false,
                bool confirmDiscard = false, string mode = "preview", bool confirm = false, string expectedPlanHash = "", string expectedProjectFile = "")
                => Entered("CloseProject");
            private static global::ModelContextProtocol.Protocol.CallToolResult Entered(string name)
            { Calls++; return TiaMcp.ToolPipeline.ModelContextProtocol.McpServer.V4Result(name, new System.Text.Json.Nodes.JsonObject { ["called"] = true }); }
        }
        private static string Scratch() => Path.GetFullPath(Path.Combine("bin-build", "P6-44", "approval-tests", Guid.NewGuid().ToString("N")));
        private static PendingApproval Request(int seconds = 3) => PendingApproval.Create("engine", "21", "WriteFixture",
            "{\"blockPath\":\"PLC/Block\",\"password\":\"private-input\"}", "{\"projectFile\":\"P.ap21\",\"bindingEpoch\":1}", seconds);

        private static Task<global::ModelContextProtocol.Protocol.CallToolResult> CallToolWithDecision(string name, string arguments)
        {
            var previous = TiaMcp.ToolPipeline.ModelContextProtocol.McpServer.ApprovalWaitOverrideForTests;
            TiaMcp.ToolPipeline.ModelContextProtocol.McpServer.ApprovalWaitOverrideForTests = (pending, _, _) =>
            {
                Assert.Equal(name, pending.Tool);
                return Task.FromResult(new ApprovalOutcome(pending, false, null));
            };
            try { return Task.FromResult(TiaMcp.ToolPipeline.ModelContextProtocol.McpServer.CallTool(name, Args(arguments))); }
            finally { TiaMcp.ToolPipeline.ModelContextProtocol.McpServer.ApprovalWaitOverrideForTests = previous; }
        }

        private static TiaMcp.Logic.V4.Inputs.ToolArguments Args(string json)
            => new TiaMcp.Logic.V4.Inputs.ToolArguments(System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(json));

        [Theory]
        [InlineData("--isolate-openness")]
        [InlineData("--no-isolate-openness")]
        [InlineData("--openness-worker-child")]
        [InlineData("--transport")]
        [InlineData("--http-prefix")]
        public void Engine_refuses_retired_host_modes(string option)
        {
            var error = Assert.Throws<ArgumentException>(() => TiaMcp.Logic.CliOptions.ParseArgs(new[] { option }));
            Assert.Contains("FoundationHost", error.Message);
        }
        [Fact]
        public async Task Approval_frames_refuse_oversize_truncation_and_self_decision_shape()
        {
            using var oversized = new MemoryStream(BitConverter.GetBytes(ApprovalFrames.MaximumBytes + 1));
            await Assert.ThrowsAsync<InvalidDataException>(() => ApprovalFrames.Read<ApprovalDecision>(oversized, CancellationToken.None));
            using var shortFrame = new MemoryStream(new byte[] { 10, 0, 0, 0, 1 });
            await Assert.ThrowsAsync<EndOfStreamException>(() => ApprovalFrames.Read<ApprovalDecision>(shortFrame, CancellationToken.None));
            using var selfApprove = new MemoryStream(); await ApprovalFrames.Write(selfApprove, new ApprovalDecision { Decision = "granted" }, CancellationToken.None);
            selfApprove.Position = 0;
            await Assert.ThrowsAsync<InvalidDataException>(() => ApprovalFrames.Read<PendingApproval>(selfApprove, CancellationToken.None));
            using var missingVersion = new MemoryStream();
            byte[] missing = System.Text.Encoding.UTF8.GetBytes("{\"RequestId\":\"r1\",\"PlanHash\":\"hash\",\"ArgumentDigest\":\"digest\",\"Decision\":\"granted\"}");
            missingVersion.Write(BitConverter.GetBytes(missing.Length)); missingVersion.Write(missing); missingVersion.Position = 0;
            await Assert.ThrowsAsync<InvalidDataException>(() => ApprovalFrames.Read<ApprovalDecision>(missingVersion, CancellationToken.None));
        }
        [Theory]
        [InlineData("request")]
        [InlineData("hash")]
        [InlineData("arguments")]
        [InlineData("version")]
        public void A_decision_cannot_authorize_another_request_or_plan(string mismatch)
        {
            var request = Request(); var decision = new ApprovalDecision { RequestId = request.RequestId, PlanHash = request.PlanHash,
                ArgumentDigest = request.ArgumentDigest, Decision = "granted" };
            Assert.True(decision.Matches(request));
            switch (mismatch) { case "request": decision.RequestId = "other"; break; case "hash": decision.PlanHash = new string('b', 64); break;
                case "arguments": decision.ArgumentDigest = new string('c', 64); break; default: decision.Version = 2; break; }
            Assert.False(decision.Matches(request));
        }
        [Theory]
        [InlineData("denied")]
        [InlineData("timeout")]
        [InlineData("workbench-unavailable")]
        [InlineData("plan-confirmation")]
        public void Confirmation_details_are_closed_and_roundtrip(string reason)
        {
            var details = new ConfirmationRequiredDetails(reason, new string('a', 64), "r1");
            var error = V4Json.Deserialize<Error>(V4Json.Serialize(new Error("Refused.", details)));
            Assert.Equal(reason, Assert.IsType<ConfirmationRequiredDetails>(error.Details).Reason);
            Assert.Throws<ArgumentException>(() => new ConfirmationRequiredDetails("unknown", details.PlanHash, "r1"));
            Assert.Throws<ArgumentException>(() => new ConfirmationRequiredDetails("denied", null, "r1"));
            Assert.Throws<System.Text.Json.JsonException>(() => V4Json.Deserialize<Error>("{\"code\":\"CONFIRMATION_REQUIRED\",\"message\":\"Refused.\",\"details\":{\"planHash\":null}}"));
        }
        [Fact]
        public void Audit_start_failure_refuses_writes_and_leaves_the_approval_switch_enabled()
        {
            string folder = Scratch();
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, "approval.settings");
            File.WriteAllText(path, "enabled=true\ntimeoutSeconds=120\n");
            var unavailable = new AuditLog(path);
            using var scope = AuditInvocation.UseLog(unavailable);
            Assert.Null(AuditInvocation.Begin(false, "fixture", "21", "GetProjectTree"));
            using var write = AuditInvocation.Begin(true, "fixture", "21", "SaveProject")!;
            Assert.Contains("audit start", Assert.Throws<AuditStartException>(write.Start).Message);
            Assert.Throws<AuditStartException>(write.Start);
            Assert.Contains("audit record", Assert.Throws<IOException>(() => new ApprovalSettings(false).Save(path, unavailable)).Message);
            Assert.True(ApprovalSettings.Load(path).Enabled);
            File.WriteAllText(path, "enabled=false\ninvalid timeout\n");
            Assert.Throws<IOException>(() => new ApprovalSettings(false).Save(path, unavailable));
            Assert.Equal("enabled=false\ninvalid timeout\n", File.ReadAllText(path));
            new ApprovalSettings(false).Save(path, new AuditLog(folder));
            Assert.False(ApprovalSettings.Load(path).Enabled);
            new ApprovalSettings(true).Save(path, unavailable);
            Assert.True(ApprovalSettings.Load(path).Enabled);
        }

        [Fact]
        public void Approval_masks_nested_credentials_and_preserves_both_escaped_display_keys()
        {
            var nested = new System.Text.Json.Nodes.JsonObject {
                ["moduleAccessPassword"] = "private-fixture", ["A\u202e"] = 1, ["A(U+202E)"] = 2 };
            var args = new System.Text.Json.Nodes.JsonObject { ["items"] = new System.Text.Json.Nodes.JsonArray(nested) };
            PendingApproval Card() => PendingApproval.Create("fixture", "21", "DownloadPlc", args.ToJsonString(), null, 30);
            var card = Card();
            Assert.DoesNotContain("private-fixture", card.ParametersJson);
            var shown = System.Text.Json.Nodes.JsonNode.Parse(card.ParametersJson)!["items"]![0]!;
            Assert.Equal(1, (int)shown["A(U+202E)"]!);
            Assert.Equal(2, (int)shown["A(U+202E) [2]"]!);
            Assert.Equal(CallJournalPayload.Hidden, (string?)shown["moduleAccessPassword"]);
            Assert.DoesNotContain("private-fixture", System.Text.Json.JsonSerializer.Serialize(card));
            Assert.Equal("private-fixture", (string?)nested["moduleAccessPassword"]);
            nested["moduleAccessPassword"] = "changed-fixture";
            Assert.NotEqual(card.ArgumentDigest, Card().ArgumentDigest);
        }

        [Theory]
        [InlineData("Door_Key")]
        [InlineData("TokenCount")]
        public void Approval_binds_values_in_the_digest_and_masks_only_declared_credentials(string name)
        {
            PendingApproval Tag(int n) => PendingApproval.Create("fixture", "21", "WriteUnifiedRuntimeTags",
                System.Text.Json.JsonSerializer.Serialize(new { writes = new[] { new { name, value = n } } }), null, 30);
            var card = Tag(41);
            Assert.Equal(41, (int)System.Text.Json.Nodes.JsonNode.Parse(card.ParametersJson)!["writes"]![0]!["value"]!);
            Assert.NotEqual(card.ArgumentDigest, Tag(42).ArgumentDigest);
            PendingApproval Download(string password) => PendingApproval.Create("fixture", "21", "DownloadPlc",
                System.Text.Json.JsonSerializer.Serialize(new { password }), null, 30);
            Assert.DoesNotContain("test-credential", Download("test-credential").ParametersJson);
            Assert.NotEqual(Download("first").ArgumentDigest, Download("second").ArgumentDigest);
        }

        [Fact]
        public void Embedded_approval_json_uses_stable_indentation_and_preserves_message_line_endings()
        {
            const string note = "a\rb\nc\r\nd";
            var embedded = JsonSerializer.Serialize(new { note, password = "private-fixture" });
            var arguments = JsonSerializer.Serialize(new { details = embedded });
            var sanitised = JsonNode.Parse(CallJournalPayload.SanitizeApprovalCard(arguments))!;
            var details = sanitised["details"]!.GetValue<string>();
            Assert.Equal("{\r\n  \"note\": \"a\\rb\\nc\\r\\nd\",\r\n  \"password\": \"••••\"\r\n}", details);
            Assert.Equal(note, (string?)JsonNode.Parse(details)!["note"]);
        }

        // Pins the journal row text Windows has always written: CRLF indentation at both levels, the embedded document's CRLF shown
        // as visible code points, and CR, LF and CRLF inside the user's message kept as distinct JSON escapes.
        [Fact]
        public void Journal_text_keeps_the_windows_line_breaks_on_every_platform()
        {
            var embedded = JsonSerializer.Serialize(new { note = "a\rb\nc\r\nd", count = 1 });
            var journal = CallJournalPayload.Redact(JsonSerializer.Serialize(new { details = embedded }));
            Assert.Equal("{\r\n  \"details\": \"{(U+000D)(U+000A)  \\\"note\\\": \\\"a\\\\rb\\\\nc\\\\r\\\\nd\\\","
                + "(U+000D)(U+000A)  \\\"count\\\": 1(U+000D)(U+000A)}\"\r\n}", journal);
        }

        [Fact]
        public void Approval_card_shows_user_data_with_key_like_names()
        {
            var writes = new[] { new { name = "Door_Key", value = 41 }, new { name = "TokenCount", value = 72 } };
            const string propertiesJson = """[{"key":"WebPassword","value":"private-attribute"},{"key":"Door_Key","value":19}]""";
            var args = new { writes, password = "controller-password", moduleAccessPassword = "module-password", propertiesJson };
            var identity = new { previewToken = "preview-17", password = "identity-password" };
            var card = PendingApproval.Create("fixture", "21", "WriteFixture", JsonSerializer.Serialize(args),
                JsonSerializer.Serialize(identity), 30);
            var shown = JsonNode.Parse(card.ParametersJson)!;
            Assert.True(JsonNode.DeepEquals(JsonSerializer.SerializeToNode(writes), shown["writes"]));
            Assert.Equal(CallJournalPayload.Hidden, (string?)shown["password"]);
            Assert.Equal(CallJournalPayload.Hidden, (string?)shown["moduleAccessPassword"]);
            var expectedAttributes = new object[] { new { key = "WebPassword", value = CallJournalPayload.Hidden }, new { key = "Door_Key", value = 19 } };
            var formatted = JsonSerializer.Serialize(expectedAttributes, new JsonSerializerOptions {
                WriteIndented = true, NewLine = "\r\n", Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
            Assert.Equal(CallJournalPayload.DisplayText(formatted), (string?)shown["propertiesJson"]);
            var project = JsonNode.Parse(card.ProjectIdentity)!;
            Assert.Equal(CallJournalPayload.Hidden, (string?)project["previewToken"]);
            Assert.Equal(CallJournalPayload.Hidden, (string?)project["password"]);
        }

        [Fact]
        public void Online_write_card_shows_a_value_named_like_a_credential_in_full()
        {
            var writes = new[] { new { name = "Door_Key", value = 41 }, new { name = "TokenCount", value = 72 } };
            const string propertiesJson = """[{"key":"WebPassword","value":"private-attribute"},{"key":"Door_Key","value":19}]""";
            var args = new { writes, password = "controller-password", moduleAccessPassword = "module-password", propertiesJson };
            var card = PendingApproval.Create("fixture", "21", "WriteUnifiedRuntimeTags", JsonSerializer.Serialize(args), null, 30);
            var shown = JsonNode.Parse(card.ParametersJson)!;
            Assert.True(JsonNode.DeepEquals(JsonSerializer.SerializeToNode(writes), shown["writes"]));
            Assert.Equal(CallJournalPayload.Hidden, (string?)shown["password"]);
            Assert.Equal(CallJournalPayload.Hidden, (string?)shown["moduleAccessPassword"]);
            var expectedAttributes = new object[] { new { key = "WebPassword", value = "private-attribute" }, new { key = "Door_Key", value = 19 } };
            var formatted = JsonSerializer.Serialize(expectedAttributes, new JsonSerializerOptions {
                WriteIndented = true, NewLine = "\r\n", Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
            Assert.Equal(CallJournalPayload.DisplayText(formatted), (string?)shown["propertiesJson"]);
            var target = Assert.Single(card.Operations).Target;
            foreach (var write in writes)
            {
                Assert.Contains(write.name, target);
                Assert.Contains(JsonSerializer.Serialize(write.value), target);
            }
        }

        [Fact]
        public void Batch_card_masks_sensitive_string_parameters_and_shows_string_tag_values()
        {
            var operations = new object[] {
                new { name = "GetProjectSettings", arguments = new { customIdentityKey = "fixture-identity" } },
                new { name = "WriteUnifiedRuntimeTags", arguments = new { writes = new[] { new { name = "Door_Key", value = "open" } } } }
            };
            var card = PendingApproval.Create("fixture", "21", "PreviewToolBatch", JsonSerializer.Serialize(new { operations }), null, 30);
            var shown = JsonNode.Parse(card.ParametersJson)!["operations"]!;
            Assert.Equal(CallJournalPayload.Hidden, (string?)shown[0]!["arguments"]!["customIdentityKey"]);
            Assert.Equal("open", (string?)shown[1]!["arguments"]!["writes"]![0]!["value"]);
            Assert.DoesNotContain("fixture-identity", JsonSerializer.Serialize(card));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("arguments")]
        [InlineData("ArGuMeNtS")]
        public void Card_masks_sensitive_arguments_of_each_shape(string? argumentKey)
        {
            var fields = new JsonObject { ["apiKeys"] = new JsonArray("array-secret"), ["authToken"] = new JsonObject { ["id"] = "object-secret" },
                ["xxxKey"] = 1234, ["description"] = "array-secret object-secret 1234", ["instanceName"] = "Fixture" };
            var args = argumentKey == null ? fields : new JsonObject {
                ["operations"] = new JsonArray(new JsonObject { ["name"] = "WriteFixture", [argumentKey] = fields }) };
            var card = PendingApproval.Create("fixture", "21", argumentKey == null ? "WriteFixture" : "PreviewToolBatch", args.ToJsonString(), null, 30);
            var shown = JsonNode.Parse(card.ParametersJson)!;
            if (argumentKey != null) shown = shown["operations"]![0]![argumentKey]!;
            foreach (string field in new[] { "apiKeys", "authToken", "xxxKey" })
                Assert.Equal(CallJournalPayload.Hidden, (string?)shown[field]);
            Assert.Equal(string.Join(" ", Enumerable.Repeat(CallJournalPayload.Hidden, 3)), (string?)shown["description"]);
            Assert.Equal("Fixture", (string?)shown["instanceName"]);
        }

        [Theory]
        [InlineData("note password=", "")]
        [InlineData("note token: ", "")]
        [InlineData("", "{broken:")]
        public void Masked_text_changes_all_approval_digests(string prefix, string fragment)
        {
            string Note(string value) => prefix + fragment + value;
            var args = new JsonObject { ["note"] = Note("first") };
            PendingApproval Card() => PendingApproval.Create("fixture", "21", "WriteFixture", args.ToJsonString(), null, 30);
            var approved = Card();
            var protectedSpan = PendingApproval.DigestArguments(new JsonObject { ["password"] = fragment + "first" });
            Assert.Equal(prefix + (string?)protectedSpan["password"], (string?)PendingApproval.DigestArguments(args)["note"]);
            Assert.Equal(prefix + CallJournalPayload.Hidden, (string?)JsonNode.Parse(approved.ParametersJson)!["note"]);
            args["note"] = Note("second");
            var changed = Card();
            Assert.Equal(approved.ParametersJson, changed.ParametersJson);
            Assert.NotEqual(approved.ArgumentDigest, changed.ArgumentDigest);
            Assert.NotEqual(approved.InvocationArgumentsDigest, changed.InvocationArgumentsDigest);
            Assert.NotEqual(approved.PlanHash, changed.PlanHash);
        }

        [Theory]
        [InlineData("deep note")]
        [InlineData("{\"note\":\"deep note\"}")]
        public void Text_beyond_card_review_depth_is_bound_as_a_whole(string note)
        {
            var value = new JsonObject { ["note"] = note };
            JsonNode nested = value;
            for (int i = 0; i < 17; i++) nested = new JsonArray(nested);
            var args = new JsonObject { ["data"] = nested };
            var expected = PendingApproval.DigestArguments(new JsonObject { ["password"] = note });
            var protectedValue = PendingApproval.DigestArguments(args)["data"]!;
            for (int i = 0; i < 17; i++) protectedValue = protectedValue[0]!;
            Assert.Equal((string?)expected["password"], (string?)protectedValue["note"]);
            var card = PendingApproval.Create("fixture", "21", "WriteFixture", args.ToJsonString(), null, 30);
            Assert.DoesNotContain("deep note", card.ParametersJson);
            value["note"] = note + "changed";
            Assert.NotEqual(card.ArgumentDigest, PendingApproval.Create("fixture", "21", "WriteFixture", args.ToJsonString(), null, 30).ArgumentDigest);
        }

        [Fact]
        public void Approval_binds_credentials_beyond_the_text_scan_limit()
        {
            string note = new string('x', CallJournalPayload.ArgumentTextLimit) + " password=first";
            var args = new JsonObject { ["note"] = note };
            var protectedNote = PendingApproval.DigestArguments(args);
            var expected = PendingApproval.DigestArguments(new JsonObject { ["password"] = note });
            Assert.Equal((string?)expected["password"], (string?)protectedNote["note"]);
            args["note"] = note.Replace("first", "second");
            Assert.NotEqual((string?)protectedNote["note"], (string?)PendingApproval.DigestArguments(args)["note"]);
        }

        [Fact]
        public void Grant_refuses_a_changed_credential_after_approval()
        {
            string root = TestPaths.RepositoryRoot(AppContext.BaseDirectory);
            var plan = GenerationDocuments.Load<GenerationPlan>(File.ReadAllText(Path.Combine(root,
                "tests/Core/TiaMcp.Generation.Tests/Examples/plan.json")));
            var step = plan.Steps.Single();
            step.Tool = "DownloadPlc";
            var arguments = new JsonObject { ["softwarePath"] = "PLC_1", ["password"] = "a" };
            step.Arguments = arguments.Deserialize<System.Collections.Generic.Dictionary<string, JsonElement>>()!;
            step.ArgumentDigest = CanonicalJson.ArgumentHash(JsonSerializer.SerializeToElement(arguments));
            plan.PlanHash = GenerationDocuments.PlanHash(GenerationDocuments.Canonical(plan));
            var request = PendingApproval.Create("foundation", "21", "ApplyGenerationPlan", "{}", "{}", 30);
            request.Kind = "plan";
            request.PlanHash = plan.PlanHash;
            request.PlanJson = GenerationDocuments.Canonical(plan);
            var session = new object();
            using var grant = GenerationStepApproval.Enter(new ApprovalOutcome(request, false, null), step, arguments, sessionKey: session, runId: "run");
            Assert.True(GenerationStepApproval.Allows(session, "run", "21", step.Tool, arguments.ToJsonString(), dispatched: false));
            arguments["password"] = "b";
            Assert.False(GenerationStepApproval.Allows(session, "run", "21", step.Tool, arguments.ToJsonString(), dispatched: false));
            var changed = PendingApproval.Create("foundation", "21", step.Tool, arguments.ToJsonString(), "{}", 30);
            Assert.Equal("denied", GenerationStepApproval.Match(changed)!.Reason);
        }

        [Theory]
        [InlineData("password")]
        [InlineData("blockBindingPassword")]
        [InlineData("masterSecretPassword")]
        [InlineData("moduleAccessPassword")]
        [InlineData("newPassword")]
        [InlineData("umacPassword")]
        [InlineData("serverPassword")]
        public void Digest_never_contains_the_plain_hash_of_a_secret(string field)
        {
            const string secret = "weak-fixture-password";
            var args = new JsonObject { [field] = secret };
            PendingApproval Card() => PendingApproval.Create("fixture", "21", "WriteFixture", args.ToJsonString(), "{}", 30);
            var card = Card();
            foreach (string evidence in new[] { card.ArgumentDigest, card.PlanHash, card.ParametersJson, JsonSerializer.Serialize(card) })
            {
                Assert.DoesNotContain(secret, evidence);
                Assert.DoesNotContain(PendingApproval.Hash(secret), evidence);
                Assert.DoesNotContain(PendingApproval.Hash(PendingApproval.Canonical(args)), evidence);
            }
            args[field] = "another-fixture-password";
            Assert.NotEqual(card.ArgumentDigest, Card().ArgumentDigest);
        }

        [Fact]
        public void Approval_escapes_controls_direction_marks_and_tags_in_project_text()
        {
            const string name = "PLC\u202e\u0085\U000e0061";
            string args = System.Text.Json.JsonSerializer.Serialize(new { softwarePath = name });
            var card = PendingApproval.Create("fixture", "21", "CreatePlcTag", args, args, 30);
            const string shown = "PLC(U+202E)(U+0085)(U+E0061)";
            Assert.Equal(shown, (string?)System.Text.Json.Nodes.JsonNode.Parse(card.ParametersJson)!["softwarePath"]);
            Assert.Contains(shown, card.Operations.Single().Target);
            Assert.Equal(shown, (string?)System.Text.Json.Nodes.JsonNode.Parse(card.ProjectIdentity)!["softwarePath"]);
            var displayResult = CallJournalPayload.Redact(args);
            Assert.Equal(shown, (string?)System.Text.Json.Nodes.JsonNode.Parse(displayResult)!["softwarePath"]);
            Assert.NotEqual(card.ArgumentDigest, PendingApproval.Create("fixture", "21", "CreatePlcTag",
                System.Text.Json.JsonSerializer.Serialize(new { softwarePath = shown }), args, 30).ArgumentDigest);
        }

        [Fact]
        public void Approval_preserves_source_diff_line_boundaries_and_escapes_other_project_controls()
        {
            const string source = "one\r\ntwo\u202e\nthree\t";
            var args = new System.Text.Json.Nodes.JsonObject { ["before"] = source, ["after"] = source, ["name"] = source };
            var card = PendingApproval.Create("fixture", "21", "ImportPlcBlock", args.ToJsonString(), null, 30);
            foreach (var json in new[] { card.ParametersJson, CallJournalPayload.Redact(args.ToJsonString()) })
            {
                var shown = System.Text.Json.Nodes.JsonNode.Parse(json)!;
                Assert.Equal("one\r\ntwo(U+202E)\nthree(U+0009)", (string?)shown["before"]);
                Assert.Equal((string?)shown["before"], (string?)shown["after"]);
                Assert.Equal("one(U+000D)(U+000A)two(U+202E)(U+000A)three(U+0009)", (string?)shown["name"]);
            }
        }

        [Fact]
        public void Digest_binds_identity_and_redacted_arguments_and_redacts_display_only()
        {
            var request = Request();
            Assert.DoesNotContain("private-input", request.ParametersJson);
            Assert.NotEqual(request.ArgumentDigest, PendingApproval.Create("engine", "21", "WriteFixture",
                "{\"blockPath\":\"PLC/Block\",\"password\":\"changed\"}", "{\"projectFile\":\"P.ap21\",\"bindingEpoch\":1}", 3).ArgumentDigest);
            Assert.NotEqual(request.ArgumentDigest, PendingApproval.Create("engine", "21", "WriteFixture", "{\"blockPath\":\"PLC/Block\",\"password\":\"private-input\"}", "{\"projectFile\":\"Other.ap21\",\"bindingEpoch\":1}", 3).ArgumentDigest);
            Assert.Equal(PendingApproval.Create("engine", "21", "WriteFixture", "{\"a\":1,\"b\":2}", null, 3).PlanHash,
                PendingApproval.Create("engine", "21", "WriteFixture", "{\"b\":2,\"a\":1}", null, 3).PlanHash);
        }
        [Theory]
        [InlineData("granted", "none")]
        [InlineData("denied", "none")]
        [InlineData("granted", "request")]
        [InlineData("granted", "hash")]
        [InlineData("granted", "arguments")]
        [InlineData("granted", "version")]
        public async Task Pipe_decision_is_bound_once(string decision, string mismatch)
        {
            if (!OperatingSystem.IsWindows()) return;
            string name = "tia-approval-test-" + Guid.NewGuid().ToString("N");
            using var server = ApprovalPipe.CreateServer(name, ApprovalPipe.CurrentSid, true);
            var request = Request(); var audit = new AuditLog(Scratch());
            using var traceText = new StringWriter(); using var trace = new System.Diagnostics.TextWriterTraceListener(traceText);
            System.Diagnostics.Trace.Listeners.Add(trace);
            var response = Task.Run(async () =>
            {
                await server.WaitForConnectionAsync();
                var frame = await ApprovalFrames.Read<PendingApproval>(server, CancellationToken.None);
                Assert.True(ApprovalPipe.PeerIsCurrentUser(server, ApprovalPipe.CurrentSid));
                await ApprovalFrames.Write(server, new ApprovalDecision { RequestId = mismatch == "request" ? "other" : frame.RequestId,
                    PlanHash = mismatch == "hash" ? new string('b', 64) : frame.PlanHash,
                    ArgumentDigest = mismatch == "arguments" ? new string('c', 64) : frame.ArgumentDigest,
                    Version = mismatch == "version" ? 2 : 1, Decision = decision }, CancellationToken.None);
            });
            ApprovalOutcome result;
            try { result = await ApprovalClient.Wait(request, new ApprovalSettings(), CancellationToken.None, name, audit); }
            finally { System.Diagnostics.Trace.Listeners.Remove(trace); }
            Assert.False(result.Reason == "workbench-unavailable", traceText.ToString());
            await response.WaitAsync(TestDeadlines.Hang);
            Assert.Equal(decision == "granted" && mismatch == "none" ? null : "denied", result.Reason);
            Assert.Equal("denied", (await ApprovalClient.Wait(request, new ApprovalSettings(), CancellationToken.None, name, audit)).Reason);
            Assert.True(audit.Verify().Passed);
        }
        [Fact]
        public async Task Expired_request_times_out_without_contacting_the_workbench()
        {
            if (!OperatingSystem.IsWindows()) return;
            string name = "tia-approval-test-" + Guid.NewGuid().ToString("N");
            using var server = ApprovalPipe.CreateServer(name, ApprovalPipe.CurrentSid, true);
            var connected = server.WaitForConnectionAsync();
            var request = Request(); var audit = new AuditLog(Scratch());
            request.Deadline = DateTimeOffset.UtcNow.AddSeconds(-1);
            Assert.Equal("timeout", (await ApprovalClient.Wait(request, new ApprovalSettings(), CancellationToken.None, name, audit)).Reason);
            Assert.False(connected.IsCompleted);
            Assert.Equal(new[] { "approval-timeout" }, audit.Read().Where(r => r.RequestId == request.RequestId).Select(r => r.Event));
            Assert.True(audit.Verify().Passed);
        }
        [Fact]
        public async Task Replay_store_refuses_an_id_until_its_deadline_and_then_forgets_it()
        {
            if (!OperatingSystem.IsWindows()) return;
            // No server: a wait finds no Workbench, which still consumes the id. Deadlines are set explicitly before each step.
            string name = "tia-approval-test-" + Guid.NewGuid().ToString("N");
            var request = Request(); var audit = new AuditLog(Scratch());
            var deadline = DateTimeOffset.UtcNow.AddSeconds(5);
            request.Deadline = deadline;
            Assert.Equal("workbench-unavailable", (await ApprovalClient.Wait(request, new ApprovalSettings(), CancellationToken.None, name, audit)).Reason);
            Assert.Equal("denied", (await ApprovalClient.Wait(request, new ApprovalSettings(), CancellationToken.None, name, audit)).Reason);
            var left = deadline - DateTimeOffset.UtcNow;
            if (left > TimeSpan.Zero) await Task.Delay(left + TimeSpan.FromMilliseconds(50));
            Assert.Equal("timeout", (await ApprovalClient.Wait(request, new ApprovalSettings(), CancellationToken.None, name, audit)).Reason);
            // The used id was dropped once its deadline passed: a fresh window reaches the channel again instead of a replay refusal.
            request.Deadline = DateTimeOffset.UtcNow.AddSeconds(5);
            Assert.Equal("workbench-unavailable", (await ApprovalClient.Wait(request, new ApprovalSettings(), CancellationToken.None, name, audit)).Reason);
            Assert.Equal(new[] { "approval-denied", "approval-denied", "approval-timeout", "approval-denied" },
                audit.Read().Where(r => r.RequestId == request.RequestId).Select(r => r.Event));
            Assert.True(audit.Verify().Passed);
        }
        [Fact]
        public void Protected_acl_grants_only_current_sid_and_refuses_another_sid_simulation()
        {
            if (!OperatingSystem.IsWindows()) return;
            string sid = ApprovalPipe.CurrentSid;
            var security = new RawSecurityDescriptor(ApprovalPipe.SecurityDescriptor(sid));
            Assert.True((security.ControlFlags & ControlFlags.DiscretionaryAclProtected) != 0);
            Assert.Equal(new SecurityIdentifier(sid), security.Owner);
            var ace = Assert.IsType<CommonAce>(Assert.Single(security.DiscretionaryAcl!.Cast<GenericAce>()));
            Assert.Equal(new SecurityIdentifier(sid), ace.SecurityIdentifier);
            Assert.Equal(AceQualifier.AccessAllowed, ace.AceQualifier);
            Assert.NotEqual(new SecurityIdentifier("S-1-5-21-1-2-3-1001"), ace.SecurityIdentifier);
            Assert.NotEqual(ApprovalPipe.Name(Scratch(), sid), ApprovalPipe.Name(Scratch(), "S-1-5-21-1-2-3-1001"));
        }

        // Saved generation plans keep their digest when their step arguments hold none of the names FIX-REDACT-1 added.
        [Fact]
        public void Plan_argument_digest_without_newly_covered_names_is_stable()
        {
            var arguments = JsonNode.Parse("""
                {"blockName":"Motor_FB","password":"p1","apiKey":"k1","task":"Cyclic","skip":false,"releaseKey":"21",
                 "settings":{"token":"t1","comment":"plain text","clientCookie":"c-17"},"note":"user=admin password=p2"}
                """);
            Assert.Equal("sha256:aa68795bdbf1980d8723eaceb574a5d1dd5218aeb6e6d2566d853a59dfb94843",
                CanonicalJson.ArgumentHash(JsonSerializer.SerializeToElement(arguments)));
        }
    }
}
