using TiaMcp.Tests.Shared;
using TiaMcp.Core.Protocol;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using System.Collections.Concurrent;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using TiaOpenness.Contracts.Models;
using TiaOpenness.Gui.Services;
using TiaOpenness.Gui.Services.Stubs;
using TiaOpenness.Gui.ViewModels;
using Xunit;

namespace TiaOpenness.Gui.Tests;

[Collection(WpfCollection.Name)]
public sealed class McpPanelTests(WpfContext wpf)
{
    [Fact]
    public async Task Workbench_client_accepts_the_PLC_preset_value_when_the_parameter_is_hidden()
    {
        const string software = "devices/Station/PLC_1";
        await using var host = new McpOperatorFixture { Presets = new Dictionary<string, string> { ["softwarePath"] = software } };
        await using var client = host.Client();
        await Attach(client, host);
        Assert.Null(client.ToolSchema("ListPlcBlocks")!["properties"]!["softwarePath"]);
        using var project = new McpProjectClient(client);
        var blocks = await project.ListBlocksAsync(software);
        Assert.Single(blocks);
        Assert.Equal(software, (string?)Assert.Single(host.Calls).Arguments["softwarePath"]);
        var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => project.ListBlocksAsync("devices/Other/PLC"));
        Assert.Contains("INVALID_ARGUMENT", refusal.Message);
        Assert.Single(host.Calls);
    }
    [Theory, InlineData("attach"), InlineData("create")]
    public async Task Workbench_pins_the_pipe_handshake_receives_pushes_and_cancels_only_the_pending_call(string action)
    {
        var requests = new ConcurrentQueue<JsonRpcRequest>();
        var responses = new ConcurrentQueue<JsonRpcResponse>();
        var cancelled = new TaskCompletionSource<JsonRpcNotification>(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopped = new TaskCompletionSource<RequestId>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var host = new McpOperatorFixture { HoldApproval = true };
        host.ConfigureServer = options => {
            options.Filters.Message.IncomingFilters.Add(next => (context, token) => {
                if (context.JsonRpcMessage is JsonRpcRequest request) requests.Enqueue(request);
                if (context.JsonRpcMessage is JsonRpcNotification { Method: "notifications/cancelled" } notice)
                    cancelled.TrySetResult(notice);
                return next(context, token);
            });
            options.Filters.Message.OutgoingFilters.Add(next => (context, token) => {
                if (context.JsonRpcMessage is JsonRpcResponse response) responses.Enqueue(response);
                return next(context, token);
            });
            options.Filters.Request.CallToolFilters.Add(next => async (request, token) => {
                // Observe cancellation as the handler unwinds, independent of WaitAsync's token callback order.
                try { return await next(request, token); }
                finally { if (token.IsCancellationRequested) stopped.TrySetResult(request.JsonRpcRequest.Id); }
            });
        };
        await using var client = host.Client();
        if (action == "create") await client.CreateAsync(host.Host.ReleaseKey);
        else await Attach(client, host);
        Assert.Equal(action, host.Actions.Last());
        var initialize = Assert.Single(requests, r => r.Method == "initialize");
        Assert.Same(initialize, requests.First());
        Assert.Equal("2025-06-18", (string?)initialize.Params!["protocolVersion"]);
        Assert.Equal("TiaOpenness Workbench", (string?)initialize.Params["clientInfo"]?["name"]);
        Assert.Equal("2025-06-18", (string?)Assert.Single(responses, r => r.Id == initialize.Id).Result!["protocolVersion"]);
        Assert.Equal("2025-06-18", host.Server!.NegotiatedProtocolVersion);

        // A direct pipe push cannot be observed by the registration-file poller.
        var update = host.Snapshot();
        long revision = (long)update["revision"]! + 1;
        update["revision"] = revision;
        update["worker"]!["state"] = "busy";
        var pushed = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.StateChanged += (_, state) => { if ((long?)state["revision"] == revision) pushed.TrySetResult(state); };
        await host.Server.SendNotificationAsync(OperatorProtocol.SessionStateNotification, update);
        Assert.True(JsonNode.DeepEquals(update, await pushed.Task.WaitAsync(TestDeadlines.Hang)));
        Assert.True(JsonNode.DeepEquals(update, client.State));

        using var project = new McpProjectClient(client) { ExpectedProjectFile = @"D:\fixture\Line.ap19" };
        var pending = project.SaveProjectAsync();
        await host.Pending.Task.WaitAsync(TestDeadlines.Hang);
        Assert.False(pending.IsCompleted);
        var write = Assert.Single(requests, r => r.Method == "tools/call" && (string?)r.Params?["name"] == "SaveProject"
            && (bool?)r.Params?["arguments"]?["dryRun"] == false);
        client.CancelPending();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(TestDeadlines.Hang));
        var notice = await cancelled.Task.WaitAsync(TestDeadlines.Hang);
        Assert.True(JsonNode.DeepEquals(System.Text.Json.JsonSerializer.SerializeToNode(write.Id.Id), notice.Params?["requestId"]));
        Assert.Equal(write.Id, await stopped.Task.WaitAsync(TestDeadlines.Hang));
        Assert.Equal(0, host.ExecutedWrites);

        var tree = await client.CallAsync("GetProjectTree", new Dictionary<string, object?>());
        var read = Assert.Single(requests, r => r.Method == "tools/call" && (string?)r.Params?["name"] == "GetProjectTree");
        var result = Assert.Single(responses, r => r.Id == read.Id).Result!;
        Assert.True(JsonNode.DeepEquals(tree, result["structuredContent"]));
        Assert.Equal(4, (int?)tree["schemaVersion"]);
        Assert.True((bool?)tree["ok"]);
        Assert.Equal("GetProjectTree", (string?)tree["meta"]?["tool"]);
        Assert.Contains("PLC_1", (string?)tree["data"]?["value"]);
        Assert.DoesNotContain(requests, request => request.Method is "server/discover" or "subscriptions/listen");
    }

    private static async Task Attach(McpSessionClient client, McpOperatorFixture host)
        => await client.AttachAsync(Assert.Single(await client.DiscoverAsync(host.Host.ReleaseKey)));

    [Fact]
    public void Session_item_keeps_the_entire_project_name_available_when_its_label_trims() => wpf.Run(() =>
    {
        string file = new string('W', 60) + ".ap21";
        var project = new ProjectInfo { Name = Path.GetFileNameWithoutExtension(file), Path = @"D:\fixture\" + file };
        var client = new FakeProjectClient { AttachedProject = project };
        var model = new MainViewModel(client, new FakeDialogService(), versionControl: client) { SelectedReleaseKey = "21" };
        model.Session.Connect.Execute(null);
        var window = new MainWindow(model, false);
        try
        {
            WorkbenchRenderTests.CreateHost(window, 1024, 640);
            var text = window.SessionStatus;
            var runs = text.Inlines.Cast<System.Windows.Documents.Run>().ToArray();
            Assert.Equal(2, runs.Length);
            Assert.Equal("V21 · MTA", runs[0].Text.TrimEnd());
            Assert.Equal(FontWeights.SemiBold, runs[0].FontWeight);
            Assert.Same(text.FindResource("Ui.FontMono"), runs[0].FontFamily);
            Assert.Equal(file, runs[1].Text);
            Assert.Equal(FontWeights.Normal, runs[1].FontWeight);
            Assert.Same(text.FindResource("Ui.Font"), runs[1].FontFamily);
            Assert.Equal(TextTrimming.CharacterEllipsis, text.TextTrimming);
            var prefix = new TextBlock { Text = runs[0].Text, FontFamily = runs[0].FontFamily, FontWeight = runs[0].FontWeight, FontSize = runs[0].FontSize };
            System.Windows.Media.TextOptions.SetTextFormattingMode(prefix, System.Windows.Media.TextOptions.GetTextFormattingMode(text));
            prefix.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Assert.InRange(text.MaxWidth - prefix.DesiredSize.Width, 169, 171);
            Assert.InRange(text.ActualWidth - prefix.DesiredSize.Width, 169, 171);
            Assert.Equal(text.Text, new System.Windows.Automation.Peers.ButtonAutomationPeer(window.SessionStatusButton).GetName());
            Assert.EndsWith(file, Assert.IsType<string>(window.SessionStatusButton.ToolTip));
        }
        finally { window.Close(); }
    });

    [Fact]
    public async Task Status_identifies_the_attached_client_and_reports_the_bound_portal_process()
    {
        await using var host = new McpOperatorFixture();
        await host.Notify(state => state["binding"] = new JsonObject { ["processId"] = 2468 });
        var client = host.Client();
        await Attach(client, host);
        wpf.Run(() =>
        {
            var model = new MainViewModel(new McpProjectClient(client), new FakeDialogService());
            var window = new MainWindow(model, false, FeaturePageFixtures.Approvals(false));
            try
            {
                WpfContext.Complete(model.Session.ApplySharedStateAsync(host.Snapshot()));
                Assert.Equal(Visibility.Visible, window.ParticipantStatus.Visibility);
                Assert.Equal("fixture AI (stdio) " + Localization.Loc.Current["Session.Unverified"], window.ClientStatus.Text);
                Assert.Equal(Visibility.Visible, window.TiaProcessStatus.Visibility);
                Assert.Contains("2468", window.TiaProcessStatus.Text);
                Assert.DoesNotContain("123", window.TiaProcessStatus.Text);
                WpfContext.Complete(model.Session.ApplySharedStateAsync(null));
                Assert.Equal(Visibility.Collapsed, window.TiaProcessStatus.Visibility);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void Receipt_label_keeps_the_middle_dot_separator()
        => Assert.Equal("ListPlcBlocks · result", new McpProjectClient.Receipt("ListPlcBlocks", "result", "{}").Label);

    [Fact]
    public async Task Running_call_shows_reported_dialog_and_window_in_both_languages()
    {
        await using var host = new McpOperatorFixture();
        await host.Notify(state => {
            state["running"] = new JsonObject { ["tool"] = "SaveProject", ["requestId"] = "dialog-request",
                ["sinceUtc"] = "2026-11-13T00:00:00Z", ["dialog"] = new JsonObject {
                    ["utc"] = "2026-11-13T00:00:01Z", ["caption"] = "Export confirmation", ["text"] = "Choose an option" },
                ["window"] = new JsonObject { ["mainWindowDisabled"] = true, ["titles"] = new JsonArray("Project text export") } };
        });
        var client = host.Client(); await Attach(client, host);
        wpf.Run(() =>
        {
            var previous = TiaOpenness.Gui.Localization.Loc.Current.Language;
            try
            {
                using var model = new MainViewModel(new McpProjectClient(client), new FakeDialogService());
                WpfContext.Complete(model.Session.ApplySharedStateAsync(host.Snapshot()));
                foreach (var language in Enum.GetValues<TiaOpenness.Gui.Localization.AppLanguage>())
                {
                    TiaOpenness.Gui.Localization.Loc.Current.Language = language;
                    WpfContext.Drain();
                    Assert.Contains("Export confirmation", model.Panel!.Lane);
                    Assert.Contains("Choose an option", model.Panel.Lane);
                    Assert.Contains("2026-11-13T00:00:01Z", model.Panel.Lane);
                    Assert.Contains("Project text export", model.Panel.Lane);
                    Assert.Contains(language == TiaOpenness.Gui.Localization.AppLanguage.English
                        ? "may still be open" : "可能仍打开", model.Panel.Lane);
                }
            }
            finally { TiaOpenness.Gui.Localization.Loc.Current.Language = previous; }
        });
    }

    [Fact]
    public async Task Running_call_shows_its_tool_request_time_and_actor()
    {
        await using var host = new McpOperatorFixture();
        await host.Notify(state => {
            state["running"] = new JsonObject { ["tool"] = "SaveProject", ["requestId"] = "running-request",
                ["sinceUtc"] = "2026-11-12T00:00:00Z" };
            state["lane"] = new JsonObject { ["actor"] = "mcp", ["tool"] = "older-tool" };
        });
        var client = host.Client(); await Attach(client, host);
        wpf.Run(() =>
        {
            using var model = new MainViewModel(new McpProjectClient(client), new FakeDialogService());
            WpfContext.Complete(model.Session.ApplySharedStateAsync(host.Snapshot()));
            WpfContext.Drain();
            Assert.Contains("SaveProject", model.Panel!.Lane);
            Assert.Contains("running-request", model.Panel.Lane);
            Assert.Contains("2026-11-12T00:00:00Z", model.Panel.Lane);
            Assert.Contains("mcp", model.Panel.Lane);
            Assert.DoesNotContain("older-tool", model.Panel.Lane);
        });
    }

    [Fact]
    public async Task Unsettled_count_shows_and_operations_stay_enabled()
    {
        await using var host = new McpOperatorFixture();
        await host.Notify(state => {
            state["binding"] = new JsonObject { ["processId"] = 123, ["projectFile"] = @"D:\fixture\Line.ap19", ["bindingEpoch"] = 1 };
            state["sessionState"]!["unsettled"] = new JsonArray(new JsonObject { ["requestId"] = "unknown", ["tool"] = "SaveProject" });
        });
        var client = host.Client(); await Attach(client, host);
        wpf.Run(() =>
        {
            using var model = new MainViewModel(new McpProjectClient(client), new FakeDialogService());
            WpfContext.Complete(model.Session.ApplySharedStateAsync(host.Snapshot()));
            WpfContext.Drain();
            using var presentation = new TiaOpenness.Gui.Controls.ResultPresentation(model);
            Assert.Equal(1, model.Panel!.UnsettledCount);
            Assert.Contains("1", model.Panel.Unsettled);
            Assert.True(presentation.CanOperate);
            Assert.True(model.Engineering.Save.CanExecute(null));
        });
    }

    [Fact]
    public async Task Registration_reader_allows_concurrent_write_and_keeps_the_previous_record_until_replaced()
    {
        await using var host = new McpOperatorFixture();
        var reader = McpSessionClient.OpenRegistration(host.Host.RegistrationPath);
        // The production reader must allow write access and deletion while its handle stays open.
        using (var writer = new FileStream(host.Host.RegistrationPath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
            Assert.True(writer.CanWrite);
        // Classic Windows rename semantics still refuse replacing a file with an open handle (access denied, also with
        // FILE_SHARE_DELETE); HostRegistration retries that case. The reader keeps the complete previous record, and the
        // replace succeeds once the poll's handle is closed.
        var temporary = host.Host.RegistrationPath + ".new";
        File.WriteAllText(temporary, "{\"replacement\":true}");
        Assert.Equal(1, (int)JsonNode.Parse(reader)!["version"]!);
        reader.Dispose();
        File.Move(temporary, host.Host.RegistrationPath, overwrite: true);
        Assert.True((bool)JsonNode.Parse(File.ReadAllText(host.Host.RegistrationPath))!["replacement"]!);
    }

    [Theory, InlineData("missing"), InlineData("partial"), InlineData("incomplete"), InlineData("locked")]
    public async Task Registration_watch_retries_transient_file_failure_on_the_next_poll(string failure)
    {
        await using var host = new McpOperatorFixture(); await using var client = host.Client(); await Attach(client, host);
        var record = JsonNode.Parse(File.ReadAllText(host.Host.RegistrationPath))!;
        bool detached = false; client.Detached += (_, _) => detached = true;
        FileStream? blocker = null;
        try
        {
            if (failure == "missing") File.Delete(host.Host.RegistrationPath);
            else if (failure == "locked") blocker = new FileStream(host.Host.RegistrationPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            else File.WriteAllText(host.Host.RegistrationPath, failure == "partial" ? "{\"version\":" : "{\"version\":1}");
            await Task.Delay(1100);
            Assert.False(detached); Assert.Equal(host.Key, client.SessionKey);
        }
        finally { blocker?.Dispose(); }
        var updated = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.StateChanged += (_, state) => { if ((long?)state["revision"] == 100) updated.TrySetResult(true); };
        record["sessions"]![0]!["revision"] = 100L;
        File.WriteAllText(host.Host.RegistrationPath, record.ToJsonString());
        await updated.Task.WaitAsync(TestDeadlines.Hang);
        Assert.False(detached); Assert.Equal(host.Key, client.SessionKey);
        var ended = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.Detached += (_, _) => ended.TrySetResult(true);
        record["sessions"] = new JsonArray();
        File.WriteAllText(host.Host.RegistrationPath, record.ToJsonString());
        await ended.Task.WaitAsync(TestDeadlines.Hang);
        Assert.Null(client.SessionKey);
    }

    [Theory, InlineData("14sp1"), InlineData("15.1"), InlineData("16"), InlineData("17"), InlineData("18"), InlineData("19"), InlineData("20"), InlineData("21")]
    public async Task Every_release_discovers_and_attaches_without_launch_and_detaches_without_disconnect(string release)
    {
        await using var host = new McpOperatorFixture(release); await using var client = host.Client();
        Assert.Empty(await client.DiscoverAsync(release == "19" ? "21" : "19"));
        var session = Assert.Single(await client.DiscoverAsync(release));
        Assert.Contains("unverified", session.DisplayName);
        await client.AttachAsync(session);
        Assert.Equal(host.Key, client.SessionKey);
        await client.CallAsync("GetProjectTree", new Dictionary<string, object?>());
        await client.DetachAsync();
        Assert.Null(client.SessionKey); Assert.DoesNotContain(host.Calls, c => c.Name == "DisconnectPortal");
        Assert.Null(host.Start); Assert.Equal(new[] { "list", "attach" }, host.Actions);
    }
    [Theory, InlineData("SaveProject"), InlineData("OpenProject"), InlineData("ExportPlcBlock"), InlineData("ImportPlcBlock"), InlineData("CompilePlcSoftware")]
    [InlineData("ImportPlcType"), InlineData("ImportPlcTagTable")]
    public async Task Every_write_previews_then_waits_for_a_separate_approval(string tool)
    {
        await using var host = new McpOperatorFixture { HoldApproval = true }; await using var client = host.Client(); await Attach(client, host);
        using var project = new McpProjectClient(client) { ExpectedProjectFile = @"D:\fixture\Line.ap19" };
        var args = tool switch { "OpenProject" => new Dictionary<string, object?> { ["path"] = @"D:\fixture\Other.ap19" },
            "ExportPlcBlock" => new() { ["softwarePath"] = "devices/Station/PLC_1", ["blockPath"] = "Main", ["exportPath"] = host.Root },
            "ImportPlcBlock" or "ImportPlcType" => new() { ["softwarePath"] = "devices/Station/PLC_1", ["groupPath"] = "",
                ["importPath"] = Path.Combine(host.Root, "Main.xml") },
            "ImportPlcTagTable" => new() { ["softwarePath"] = "devices/Station/PLC_1", ["folderPath"] = "",
                ["importPath"] = Path.Combine(host.Root, "Tags.xml") },
            "CompilePlcSoftware" => new() { ["softwarePath"] = "devices/Station/PLC_1" }, _ => new() };
        var pending = project.Write(tool, args);
        await host.Pending.Task.WaitAsync(TestDeadlines.Hang);
        Assert.False(pending.IsCompleted); Assert.Equal(0, host.ExecutedWrites);
        Assert.Equal(new[] { true, false }, host.Calls.Select(c => (bool)c.Arguments["dryRun"]!));
        Assert.Equal(new[] { false, true }, host.Calls.Select(c => (bool)c.Arguments["confirm"]!));
        Assert.All(host.Calls, c => Assert.Equal(project.ExpectedProjectFile, (string?)c.Arguments["expectedProjectFile"]));
        host.Approval.SetResult(true); await pending;
        Assert.Equal(1, host.ExecutedWrites); Assert.Contains("\"schemaVersion\": 4", project.LastEnvelope);
    }
    [Theory, InlineData(true), InlineData(false)]
    public async Task Failed_preview_or_stale_apply_is_rendered_without_replaying(bool preview)
    {
        await using var host = new McpOperatorFixture { RejectPreview = preview, RejectApply = !preview };
        await using var client = host.Client(); await Attach(client, host); using var project = new McpProjectClient(client);
        await Assert.ThrowsAsync<InvalidOperationException>(() => project.SaveProjectAsync());
        Assert.Equal(preview ? 1 : 2, host.Calls.Count); Assert.Equal(0, host.ExecutedWrites);
        Assert.Contains(preview ? "PRECONDITION_FAILED" : "PLAN_STALE", project.LastEnvelope);
    }
    [Fact]
    public async Task Identity_failure_precedes_every_handshake_byte()
    {
        await using var host = new McpOperatorFixture();
        await using var client = new McpSessionClient(Directory.GetCurrentDirectory(), host.Root,
            (_, _) => throw new UnauthorizedAccessException("PID/SID/image mismatch"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => client.AttachAsync(new(host.Host, host.Key, host.Snapshot())));
        Assert.Empty(host.Actions); Assert.Empty(host.Calls);
        // Production checks also refuse this registration: its pipe name cannot match the computed identity.
        await using var production = new McpSessionClient(Directory.GetCurrentDirectory(), host.Root);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => production.AttachAsync(new(host.Host, host.Key, host.Snapshot())));
        Assert.Empty(host.Actions);
    }
    [Theory, InlineData("SESSION_NOT_FOUND"), InlineData("ACCESS_DENIED"), InlineData("UNSUPPORTED_VERSION")]
    public async Task Handshake_refusal_never_initializes_MCP(string code)
    {
        await using var host = new McpOperatorFixture { HandshakeError = code }; await using var client = host.Client();
        await Assert.ThrowsAsync<IOException>(() => client.AttachAsync(new(host.Host, host.Key, host.Snapshot())));
        Assert.Null(client.SessionKey); Assert.Empty(host.Calls);
    }
    [Fact]
    public async Task Wrong_session_identity_in_the_response_is_refused()
    {
        await using var host = new McpOperatorFixture { ReturnedKey = Guid.NewGuid().ToString("N") }; await using var client = host.Client();
        await Assert.ThrowsAsync<InvalidDataException>(() => client.AttachAsync(new(host.Host, host.Key, host.Snapshot())));
        Assert.Empty(host.Calls);
    }
    [Fact]
    public async Task Notifications_merge_by_revision_and_keep_endedBy_without_following_a_new_key()
    {
        await using var host = new McpOperatorFixture(); await using var client = host.Client(); await Attach(client, host);
        var seen = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.StateChanged += (_, s) => { if ((s["sessionState"]?["unsettled"] as JsonArray)?.Count == 1) seen.TrySetResult(true); };
        await host
            .Notify(s => {
                s["sessionState"]!["unsettled"] = new JsonArray(new JsonObject { ["requestId"] = "unknown", ["tool"] = "SaveProject" }); s["worker"]!["state"] =
                    "idle"; s["lane"] = new JsonObject { ["tool"] = "CompilePlcSoftware", ["actor"] = "mcp" };
            });
        await seen.Task.WaitAsync(TestDeadlines.Hang);
        var old = host.Snapshot(); old["revision"] = 1L; old["sessionState"]!["unsettled"] = new JsonArray(); client.Merge(old);
        Assert.Single(client.State!["sessionState"]!["unsettled"]!.AsArray());
        var other = host.Snapshot(); other["sessionKey"] = Guid.NewGuid().ToString("N"); other["revision"] = 100L; client.Merge(other);
        Assert.Equal(host.Key, client.SessionKey);
        var detached = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.Detached += (_, _) => detached.TrySetResult(true);
        await host.Notify(s => { s["worker"]!["state"] = "disconnected"; s["endedBy"] = "mcp"; s["endReason"] = "session-ended"; });
        await detached.Task.WaitAsync(TestDeadlines.Hang);
        Assert.Null(client.SessionKey); Assert.Equal("mcp", (string?)client.State!["endedBy"]);
        Assert.DoesNotContain(host.Actions, a => a == "create");
    }
    [Fact]
    public async Task Owned_session_uses_operator_transport_and_releases_only_its_owned_host()
    {
        await using var host = new McpOperatorFixture(); await using var client = host.Client();
        await client.CreateAsync("19");
        Assert.Equal(new[] { "create" }, host.Actions);
        Assert.Equal("full", host.Start!.ArgumentList[host.Start.ArgumentList.IndexOf("--profile") + 1]);
        Assert.Contains("--operator-owner", host.Start!.ArgumentList); Assert.Contains("operator", host.Start.ArgumentList);
        Assert.False(host.Start.UseShellExecute); Assert.True(host.Start.CreateNoWindow);
        await client.DetachAsync(); Assert.True(host.Owner!.Disposed); Assert.DoesNotContain(host.Calls, c => c.Name == "DisconnectPortal");
    }
    [Fact]
    public async Task Failed_create_releases_its_started_host()
    {
        await using var host = new McpOperatorFixture { HandshakeError = "CREATE_NOT_ALLOWED" }; await using var client = host.Client();
        await Assert.ThrowsAsync<IOException>(() => client.CreateAsync("19"));
        Assert.True(host.Owner!.Disposed); Assert.Null(client.SessionKey); Assert.Empty(host.Calls);
    }
    [Theory, InlineData(false), InlineData(true)]
    public async Task Owned_session_waits_for_graceful_exit_on_detach_and_dispose(bool dispose)
    {
        await using var host = new McpOperatorFixture();
        var owner = new McpOperatorFixture.FakeOwnedHost(host.Host.Pid) { AutoExit = false };
        await using var client = host.Client(owner); await client.CreateAsync("19");
        var closing = dispose ? client.DisposeAsync().AsTask() : client.DetachAsync();
        await owner.Waiting.Task.WaitAsync(TestDeadlines.Hang);
        Assert.Null(client.SessionKey); Assert.False(closing.IsCompleted);
        Assert.False(owner.Disposed); Assert.False(owner.Forced);
        owner.Exited.TrySetResult(true);
        await closing.WaitAsync(TestDeadlines.Hang);
        Assert.True(owner.Disposed); Assert.False(owner.Forced);
        Assert.DoesNotContain(host.Calls, call => call.Name == "DisconnectPortal");
    }
    [Fact]
    public async Task Owned_session_dispose_joins_a_pending_detach()
    {
        await using var host = new McpOperatorFixture();
        var owner = new McpOperatorFixture.FakeOwnedHost(host.Host.Pid) { AutoExit = false };
        await using var client = host.Client(owner); await client.CreateAsync("19");
        var detaching = client.DetachAsync();
        await owner.Waiting.Task.WaitAsync(TestDeadlines.Hang);
        var disposing = client.DisposeAsync().AsTask();
        await Task.Delay(50);
        Assert.False(disposing.IsCompleted); Assert.False(owner.Disposed); Assert.False(owner.Forced);
        owner.Exited.TrySetResult(true);
        await Task.WhenAll(detaching, disposing).WaitAsync(TestDeadlines.Hang);
        Assert.Equal(1, owner.WaitCalls); Assert.True(owner.Disposed); Assert.False(owner.Forced);
    }
    [Fact]
    public async Task Owned_session_forces_only_after_the_shutdown_timeout_and_traces_it()
    {
        await using var host = new McpOperatorFixture();
        var owner = new McpOperatorFixture.FakeOwnedHost(host.Host.Pid) { AutoExit = false };
        var timing = HostLifecycleTests.ShortTiming;
        await using var client = host.Client(owner, timing); await client.CreateAsync("19");
        using var trace = new OwnedHostTrace(); Trace.Listeners.Add(trace);
        try
        {
            var closing = client.DetachAsync();
            await owner.Waiting.Task.WaitAsync(TestDeadlines.Hang);
            await Task.Delay(TimeSpan.FromTicks(timing.Grace.Ticks * 101 / 200));
            Assert.False(owner.Forced); Assert.False(owner.Disposed); Assert.False(closing.IsCompleted);
            await closing.WaitAsync(TestDeadlines.Hang);
            Assert.True(owner.Forced); Assert.True(owner.Disposed);
            Assert.True(McpSessionClient.OwnedHostExitTimeout > TimeSpan.FromSeconds(10));
            // Keep the original 19.8 / 20 lower bound with the injected grace.
            Assert.True(owner.ForcedAfter >= TimeSpan.FromTicks(timing.Grace.Ticks * 99 / 100), owner.ForcedAfter.ToString());
            Assert.Contains(trace.Lines, line => line.Contains("Forced termination of owned operator host " + owner.Id));
        }
        finally { Trace.Listeners.Remove(trace); }
    }
    private sealed class OwnedHostTrace : TraceListener
    {
        internal readonly List<string> Lines = [];
        public override void Write(string? message) { lock (Lines) Lines.Add(message ?? ""); }
        public override void WriteLine(string? message) => Write(message);
    }
    [Theory, InlineData(true), InlineData(false)]
    public async Task Workbench_write_opens_the_normal_approval_card_and_requires_its_decision(bool approve)
    {
        await using var host = new McpOperatorFixture { HoldApproval = true }; var client = host.Client(); await Attach(client, host);
        var approvals = new ApprovalServiceStub(); MainWindow? window = null; MainViewModel? model = null;
        host.ApprovalRequested = row => wpf.Run(() => approvals.Receive(row));
        wpf.Run(() =>
        {
            model = new MainViewModel(new McpProjectClient(client), new FakeDialogService { Result = DialogResult.OK });
            window = new MainWindow(model, loadExistingConfiguration: false, approvals: approvals); WpfContext.ShowWindow(window);
            WpfContext.Complete(model.Engineering.LoadDevicesAsync("Line"));
            Assert.True(model.Engineering.Save.CanExecute(null));
            model.Engineering.Save.Execute(null);
        });
        await host.Pending.Task.WaitAsync(TestDeadlines.Hang);
        wpf.Run(() =>
        {
            WpfContext.Drain();
            Assert.True(model!.Engineering.Save.IsRunning);
            var row = Assert.Single(approvals.Requests); Assert.Equal("workbench", row.Actor); Assert.NotNull(row.OperatorCallId);
            Assert.Equal(ApprovalState.Pending, row.State);
            Assert.Equal(Visibility.Visible, ((FrameworkElement)window!.FindName("ApprovalsContent")).Visibility);
            window.Features.CollaborationPage.Decide(Assert.Single(window.Features.CollaborationPage.Requests), approve);
            host.Approval.SetResult(approve);
        });
        using var deadline = new CancellationTokenSource(TestDeadlines.Hang);
        while (wpf.Run(() => model!.Engineering.Save.IsRunning)) await Task.Delay(10, deadline.Token);
        wpf
            .Run(() => {
                Assert.Equal(approve ? 1 : 0, host.ExecutedWrites); Assert.Contains(approve ? "\"ok\": true" : "ACCESS_DENIED", model!.LastEnvelope); window!
                    .Close();
            });
    }
    [Fact]
    public async Task List_blocks_pages_and_keeps_consistency_and_number()
    {
        await using var host = new McpOperatorFixture { PageBlocks = true };
        await using var client = host.Client();
        await Attach(client, host);
        using var project = new McpProjectClient(client);
        var blocks = await project.ListBlocksAsync("devices/Station/PLC_1");
        Assert.Equal(new[] { "Main", "Folder/Second" }, blocks.Select(block => block.Path));
        Assert.All(blocks, block => { Assert.True(block.IsConsistent); Assert.Equal(1, block.Number); });
        Assert.Equal(2, host.Calls.Count);
        Assert.All(host.Calls, call => { Assert.Equal("ListPlcBlocks", call.Name); Assert.Equal(100, (int?)call.Arguments["limit"]); });
    }
    [Fact]
    public async Task Inspection_uses_MCP_facts_and_does_not_report_unknown_references_as_dead_code()
    {
        await using var host = new McpOperatorFixture(); await using var client = host.Client(); await Attach(client, host);
        using var project = new McpProjectClient(client);
        var report = await project.InspectAsync("devices/Station/PLC_1", null);
        Assert.Equal(1, report.BlocksScanned); Assert.DoesNotContain(report.Findings, f => f.RuleId == "DEAD-001");
        Assert.Equal(new[] { "ListPlcBlocks", "GetPlcBlockInfo" }, host.Calls.Select(c => c.Name));
    }
    [Fact]
    public async Task Cancel_ends_only_the_panels_pending_call()
    {
        await using var host = new McpOperatorFixture { HoldApproval = true }; await using var client = host.Client(); await Attach(client, host);
        using var project = new McpProjectClient(client);
        var call = project.SaveProjectAsync(); await host.Pending.Task.WaitAsync(TestDeadlines.Hang);
        client.CancelPending(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
        Assert.Equal(host.Key, client.SessionKey); Assert.Equal(0, host.ExecutedWrites);
        Assert.DoesNotContain(host.Calls, c => c.Name == "DisconnectPortal");
    }
    [Theory, InlineData(false), InlineData(true)]
    public async Task Atlas_and_ladder_export_over_MCP_then_render_at_the_host(bool single)
    {
        await using var host = new McpOperatorFixture(); await using var client = host.Client(); await Attach(client, host);
        using var project = new McpProjectClient(client);
        var service = new McpAtlasService(project);
        var result = await service.GenerateAsync(new(@"D:\fixture\Line.ap19", "devices/Station/PLC_1", ["Main"], single), new Progress<AtlasProgress>(), CancellationToken.None);
        Assert.Null(result.Error); Assert.True(File.Exists(result.HtmlPath));
        Assert.Equal(new[] { "ExportPlcBlock", "ExportPlcBlock", single ? "RenderPlcBlock" : "RenderPlcProgramAtlas" }, host.Calls.Select(c => c.Name));
    }
    [Theory, InlineData("Save"), InlineData("Open"), InlineData("Export"), InlineData("Import"), InlineData("Compile"), InlineData("Connect"), InlineData("Disconnect")]
    public async Task Candidate_policy_uses_the_advertised_schema_and_preserves_the_preview_hash(string action)
    {
        await using var host = new McpOperatorFixture { CandidatePolicies = true };
        // An import batch starts only on a bound project.
        if (action == "Import") host.BindProject();
        await using var client = host.Client(); await Attach(client, host);
        using var project = new McpProjectClient(client) { ProcessId = 123, ExpectedProjectFile = @"D:\fixture\Line.ap19" };
        switch (action)
        {
            case "Save": await project.SaveProjectAsync(); break;
            case "Open": await project.OpenProjectAsync(@"D:\fixture\Other.ap19"); break;
            case "Export":
                var result = await project.ExportBlocksAsync("devices/Station/PLC_1", ["Main"], host.Root, ExportFormat.SimaticMl);
                Assert.True(File.Exists(Assert.Single(result.Items).FilePath)); break;
            case "Import": await project.ImportBlocksAsync("devices/Station/PLC_1", [Path.Combine(host.Root, "Main.xml")], false); break;
            case "Compile": await project.CompileAsync("devices/Station/PLC_1"); break;
            case "Connect": await project.ConnectAsync(true); break;
            default: await project.DisconnectAsync(); break;
        }
        foreach (var calls in host.Calls.Where(c => c.Arguments["mode"] != null).GroupBy(c => c.Name))
        {
            Assert.Equal(new[] { "preview", "apply" }, calls.Select(c => (string)c.Arguments["mode"]!));
            Assert.All(calls, c => Assert.Null(c.Arguments["dryRun"]));
            Assert.Equal(new string('a', 64), (string?)calls.Last().Arguments["expectedPlanHash"]);
            Assert.True((bool?)calls.Last().Arguments["confirm"]);
        }
        Assert.Equal(action == "Connect" ? 2 : 1, host.ExecutedWrites);
        Assert.Contains(project.Receipts, receipt => receipt.Phase == "preview");
        Assert.Contains(project.Receipts, receipt => receipt.Phase == "apply");
    }
    [Fact]
    public async Task Source_export_uses_only_its_declared_arguments_and_waits_for_approval()
    {
        await using var host = new McpOperatorFixture { HoldApproval = true }; await using var client = host.Client(); await Attach(client, host);
        using var project = new McpProjectClient(client);
        var call = project.ExportBlocksAsync("devices/Station/PLC_1", ["Main"], host.Root, ExportFormat.Source);
        await host.Pending.Task.WaitAsync(TestDeadlines.Hang);
        Assert.False(call.IsCompleted); Assert.Equal(0, host.ExecutedWrites);
        Assert.Equal(new[] { true, false }, host.Calls.Select(c => (bool)c.Arguments["dryRun"]!));
        Assert.All(host.Calls, c => { Assert.Equal("GeneratePlcSourceFromBlocks", c.Name); Assert.Null(c.Arguments["confirm"]); Assert.Null(c.Arguments["expectedProjectFile"]); });
        host.Approval.SetResult(true); await call; Assert.Equal(1, host.ExecutedWrites);
    }
    private const string BoundFile = @"D:\fixture\Line.ap19";
    private static string[] ImportFiles(McpOperatorFixture host) => [Path.Combine(host.Root, "First.xml"), Path.Combine(host.Root, "Second.xml")];
    private static bool ImportPhase(string name, JsonObject arguments, bool apply) => name == "ImportPlcBlock" && (bool?)arguments["dryRun"] == !apply;
    private static JsonObject Binding(int process, string file) => new() { ["processId"] = process, ["projectFile"] = file, ["bindingEpoch"] = 2 };

    [Theory]
    [InlineData(@"D:\fixture\Other.ap19", 123)]
    [InlineData(BoundFile, 456)]
    public async Task Import_stops_when_another_client_rebinds_between_files(string file, int process)
    {
        // ImportStopsOnRebindBetweenFiles and ProcessChangeSameFileStopsBatch: the second file never reaches the new binding.
        await using var host = new McpOperatorFixture(); host.BindProject();
        await using var client = host.Client(); await Attach(client, host);
        using var project = new McpProjectClient(client);
        host.RebindAfter = ((name, arguments) => ImportPhase(name, arguments, apply: true), s => s["binding"] = Binding(process, file));
        var files = ImportFiles(host);
        var batch = await project.ImportAsync("devices/Station/PLC_1", files, overwrite: true); var result = batch.Result;
        Assert.Equal(new[] { true, false }, host.Calls.Select(c => (bool)c.Arguments["dryRun"]!));
        Assert.All(host.Calls, c =>
        {
            Assert.Equal(files[0], (string?)c.Arguments["importPath"]);
            Assert.Equal(BoundFile, (string?)c.Arguments["expectedProjectFile"]);
        });
        Assert.Equal(1, host.ExecutedWrites);
        // A file the batch never sent is not run, not failed.
        Assert.Equal((2, 1, 0, 1, 0), (result.Requested, result.Succeeded, result.Failed, batch.NotRun, batch.Unknown));
        Assert.Equal(new[] { ItemOutcome.Done, ItemOutcome.NotRun }, batch.Outcomes);
        Assert.True(result.Items[0].Succeeded);
        Assert.False(result.Items[1].Succeeded);
        Assert.Equal(files[1], result.Items[1].FilePath);
        Assert.Equal(Localization.Loc.Current.T("Project.BatchNotRun", Localization.Loc.Current["Project.BindingChanged"]), result.Items[1].Error);
    }

    [Fact]
    public async Task Rebind_after_the_preview_never_applies()
    {
        await using var host = new McpOperatorFixture(); host.BindProject();
        await using var client = host.Client(); await Attach(client, host);
        using var project = new McpProjectClient(client);
        host.RebindAfter = ((name, arguments) => ImportPhase(name, arguments, apply: false), s => s["binding"] = Binding(123, @"D:\fixture\Other.ap19"));
        var batch = await project.ImportAsync("devices/Station/PLC_1", ImportFiles(host), overwrite: true); var result = batch.Result;
        var preview = Assert.Single(host.Calls);
        Assert.Equal(true, (bool?)preview.Arguments["dryRun"]);
        Assert.Equal(BoundFile, (string?)preview.Arguments["expectedProjectFile"]);
        Assert.Equal(0, host.ExecutedWrites);
        Assert.Equal((2, 0, 0, 2, 0), (result.Requested, result.Succeeded, result.Failed, batch.NotRun, batch.Unknown));
        Assert.All(batch.Outcomes, outcome => Assert.Equal(ItemOutcome.NotRun, outcome));
        Assert.All(result.Items, item => Assert.Equal(
            Localization.Loc.Current.T("Project.BatchNotRun", Localization.Loc.Current["Project.BindingChanged"]), item.Error));
    }

    [Fact]
    public async Task Progress_and_revision_notices_do_not_stop_an_import()
    {
        await using var host = new McpOperatorFixture(); host.BindProject();
        await using var client = host.Client(); await Attach(client, host);
        using var project = new McpProjectClient(client);
        // The same session, process and file in another spelling, with a new revision, lane, worker state and recent calls.
        host.RebindAfter = ((name, arguments) => ImportPhase(name, arguments, apply: true), s =>
        {
            s["binding"]!["projectFile"] = @"d:\FIXTURE\.\line.AP19";
            s["lane"] = new JsonObject { ["tool"] = "ImportPlcBlock", ["actor"] = "workbench" };
            s["worker"]!["state"] = "busy";
            s["recentCalls"] = new JsonArray(new JsonObject { ["tool"] = "ImportPlcBlock", ["outcome"] = "succeeded" });
        });
        var files = ImportFiles(host);
        var batch = await project.ImportAsync("devices/Station/PLC_1", files, overwrite: true); var result = batch.Result;
        Assert.Equal((2, 2, 0, 0, 0), (result.Requested, result.Succeeded, result.Failed, batch.NotRun, batch.Unknown));
        Assert.Equal(2, host.ExecutedWrites);
        Assert.Equal(new[] { files[0], files[0], files[1], files[1] }, host.Calls.Select(c => (string?)c.Arguments["importPath"]));
        Assert.All(host.Calls, c => Assert.Equal(BoundFile, (string?)c.Arguments["expectedProjectFile"]));
    }

    [Fact]
    public async Task Import_with_a_steady_binding_keeps_its_order_flags_hashes_and_approvals()
    {
        await using var host = new McpOperatorFixture { HoldApproval = true }; host.BindProject();
        await using var client = host.Client(); await Attach(client, host);
        using var project = new McpProjectClient(client);
        int approvals = 0;
        host.ApprovalRequested = _ => Interlocked.Increment(ref approvals);
        var files = ImportFiles(host);
        var import = project.ImportAsync("devices/Station/PLC_1", files, overwrite: false);
        await host.Pending.Task.WaitAsync(TestDeadlines.Hang);
        Assert.False(import.IsCompleted); Assert.Equal(0, host.ExecutedWrites);
        host.Approval.SetResult(true);
        var batch = await import.WaitAsync(TestDeadlines.Hang); var result = batch.Result;
        Assert.Equal((2, 2, 0, 0, 0), (result.Requested, result.Succeeded, result.Failed, batch.NotRun, batch.Unknown));
        Assert.Equal(new[] { files[0], files[0], files[1], files[1] }, host.Calls.Select(c => (string?)c.Arguments["importPath"]));
        Assert.Equal(new[] { true, false, true, false }, host.Calls.Select(c => (bool)c.Arguments["dryRun"]!));
        Assert.Equal(new[] { false, true, false, true }, host.Calls.Select(c => (bool)c.Arguments["confirm"]!));
        Assert.Equal(new string?[] { null, new('a', 64), null, new('a', 64) }, host.Calls.Select(c => (string?)c.Arguments["expectedPlanHash"]));
        Assert.All(host.Calls, c => Assert.Equal(BoundFile, (string?)c.Arguments["expectedProjectFile"]));
        Assert.Equal(2, approvals); Assert.Equal(2, host.ExecutedWrites);
    }

    [Fact]
    public async Task Import_without_a_bound_project_does_not_start()
    {
        await using var host = new McpOperatorFixture(); await using var client = host.Client(); await Attach(client, host);
        using var project = new McpProjectClient(client) { ExpectedProjectFile = BoundFile };
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => project.ImportBlocksAsync("devices/Station/PLC_1", ImportFiles(host), true));
        Assert.Equal(Localization.Loc.Current["Project.BindingMissing"], error.Message);
        Assert.Empty(host.Calls); Assert.Equal(0, host.ExecutedWrites);
    }

    [Fact]
    public async Task Background_session_end_updates_the_window_and_clears_its_project()
    {
        await using var host = new McpOperatorFixture();
        await host.Notify(s => s["binding"] = new JsonObject { ["processId"] = 123, ["projectFile"] = @"D:\fixture\Line.ap19", ["bindingEpoch"] = 1 });
        var client = host.Client(); await Attach(client, host);
        MainWindow? window = null; MainViewModel? model = null;
        wpf.Run(() =>
        {
            model = new MainViewModel(new McpProjectClient(client), new FakeDialogService());
            window = new MainWindow(model, loadExistingConfiguration: false, approvals: new ApprovalServiceStub()); WpfContext.ShowWindow(window);
            WpfContext.Complete(model.Session.ApplySharedStateAsync(host.Snapshot()));
            WpfContext.Drain();
            Assert.Contains("fixture AI", model.Panel!.Participants); Assert.Contains("idle", model.Panel.Status);
            Assert.NotEmpty(model.Engineering.Blocks);
        });
        var detached = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.Detached += (_, _) => detached.TrySetResult(true);
        await host.Notify(s => { s["worker"]!["state"] = "disconnected"; s["endedBy"] = "mcp"; s["endReason"] = "session-ended"; });
        await detached.Task.WaitAsync(TestDeadlines.Hang);
        wpf.Run(() =>
        {
            WpfContext.Drain(); Assert.False(model!.Panel!.Attached); Assert.Contains("mcp", model.Panel.Ended);
            Assert.False(model.Session.IsConnected); Assert.Empty(model.Session.ProjectName); Assert.Empty(model.Engineering.Blocks);
            Assert.True(model.CanSelectRelease); window!.Close();
        });
    }
    private static async Task SetHostBinding(McpOperatorFixture host, McpSessionClient client, JsonObject? binding)
    {
        await host.Notify(s => s["binding"] = binding?.DeepClone());
        using var notice = new CancellationTokenSource(TestDeadlines.Hang);
        while ((client.State?["binding"]?["projectFile"] is null) != (binding is null)) await Task.Delay(10, notice.Token);
    }
    [Theory, InlineData("Save"), InlineData("Export"), InlineData("Import"), InlineData("Compile"), InlineData("Inspect"), InlineData("Connect"), InlineData("OpenProject")]
    public async Task Page_commands_use_the_shared_session_and_preserve_the_V4_result(string action)
    {
        await using var host = new McpOperatorFixture(); var client = host.Client(); await Attach(client, host);
        MainViewModel? model = null; TiaOpenness.Gui.Common.AsyncCommand? command = null;
        wpf.Run(() =>
        {
            model = new MainViewModel(new McpProjectClient(client), new FakeDialogService { Result = action == "Import" ? DialogResult.Yes : DialogResult.OK,
                Files = [Path.Combine(host.Root, "Main.xml")] });
            WpfContext.Complete(model.Session.ApplySharedStateAsync(new JsonObject { ["binding"] = new JsonObject { ["processId"] = 123,
                ["projectFile"] = @"D:\fixture\Line.ap19", ["bindingEpoch"] = 1 }, ["releaseKey"] = "19", ["worker"] = new JsonObject { ["state"] = "idle" } }));
            model.Engineering.OutputDirectory = host.Root; model.Engineering.SelectAll(true);
        });
        // An import batch starts only on a bound project: the host reports the binding the page already holds while it runs.
        if (action == "Import") await SetHostBinding(host, client, new JsonObject { ["processId"] = 123, ["projectFile"] = @"D:\fixture\Line.ap19",
            ["bindingEpoch"] = 1 });
        wpf.Run(() =>
        {
            command = action switch { "Connect" => model!.Session.Connect, "OpenProject" => model!.Session.OpenProject,
                "Save" => model!.Engineering.Save, "Export" => model!.Engineering.Export, "Import" => model!.Engineering.Import,
                "Compile" => model!.Engineering.Compile, _ => model!.Engineering.Inspect };
            Assert.True(command.CanExecute(null)); command.Execute(null);
        });
        using var deadline = new CancellationTokenSource(TestDeadlines.Hang);
        while (wpf.Run(() => command!.IsRunning)) await Task.Delay(10, deadline.Token);
        // The host binding leaves again, so version control sees the same unbound host as the other page commands.
        if (action == "Import") await SetHostBinding(host, client, null);
        // A shared-state notification can start the project load after the command itself has finished;
        // the shared activity stays busy (and VcRefresh disabled) until that load completes.
        while (wpf.Run(() => { WpfContext.Drain(); return model!.Busy; })) await Task.Delay(10, deadline.Token);
        wpf.Run(() =>
        {
            Assert.Contains("\"schemaVersion\": 4", model!.LastEnvelope);
            Assert.DoesNotContain("fixture refusal", model.LastEnvelope);
            bool bound = action is "Connect" or "OpenProject";
            Assert.Equal(bound, model.VersionControl.VcRefresh.CanExecute(null));
            // Attaching or opening binds the project, so its workspaces load at once; the status compare waits for the
            // version-control page. The other page commands never touch version control.
            Assert.Equal(bound, model.VersionControl.VcPush.CanExecute(null)); Assert.Equal(bound, model.VersionControl.VcPull.CanExecute(null));
            if (bound)
            {
                Assert.Contains(host.Calls, call => call.Name == "ListVersionControlWorkspaces");
                // The command's own load and the shared-state notice of the same binding read the workspaces once.
                Assert.Equal(1, host.Calls.Count(call => call.Name == "ListVersionControlWorkspaces"));
                Assert.DoesNotContain(host.Calls, call => call.Name == "GetVersionControlStatus");
            }
            else Assert.DoesNotContain(host.Calls, call => call.Name.Contains("VersionControl"));
            model.Dispose();
        });
    }
    [Fact]
    public async Task Real_window_page_commands_render_envelopes_and_attach_cached_binding()
    {
        await using var host = new McpOperatorFixture();
        await host.Notify(s => s["binding"] = new JsonObject { ["processId"] = 123, ["projectFile"] = @"D:\fixture\Line.ap19", ["bindingEpoch"] = 1 });
        var client = host.Client(); await Attach(client, host);
        MainWindow? window = null; MainViewModel? model = null;
        wpf.Run(() =>
        {
            model = new MainViewModel(new McpProjectClient(client), new FakeDialogService { Result = DialogResult.OK });
            window = new MainWindow(model, loadExistingConfiguration: false, approvals: new ApprovalServiceStub()); WpfContext.ShowWindow(window);
            WpfContext.Complete(model.Session.ApplySharedStateAsync(host.Snapshot()));
            Assert.True(model.Session.IsConnected); Assert.NotEmpty(model.Engineering.Blocks);
            model.Engineering.Save.Execute(null);
        });
        await host.Pending.Task.WaitAsync(TestDeadlines.Hang);
        using var deadline = new CancellationTokenSource(TestDeadlines.Hang);
        while (wpf.Run(() => model!.Engineering.Save.IsRunning)) await Task.Delay(10, deadline.Token);
        wpf.Run(() =>
        {
            WpfContext.Drain();
            Assert.Contains("schemaVersion", model!.LastEnvelope);
            Assert.Equal("SaveProject", model.SelectedReceipt!.Tool); Assert.Equal("apply", model.SelectedReceipt.Phase);
            Assert.IsType<ComboBox>(((TiaOpenness.Gui.Views.ProjectOperationsView)window!.FindName("OperationsContent")).FindName("SessionPicker"));
            window.Close();
        });
    }
}
