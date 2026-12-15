using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using TiaMcp.Core.Protocol.Locations;
using TiaMcp.Core.Security;
using TiaMcp.Versioning;
using TiaOpenness.Core;
using TiaOpenness.Gui.Configuration;
using Xunit;

namespace TiaOpenness.Gui.Tests;

// WIZ-2: first-connect evidence lives in data\config\first-connect.json, is written atomically and reads a damaged file as empty.
[Collection(WpfCollection.Name)]
public sealed class FirstConnectStoreTests(WpfContext wpf) : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 9, 0, 0, TimeSpan.Zero);
    private readonly string scratch = Path.Combine(Path.GetTempPath(), "first connect 中文 " + Guid.NewGuid().ToString("N"));
    private string StorePath => Path.Combine(scratch, "data", "config", "first-connect.json");

    [Fact]
    public void The_store_lives_in_the_data_root_config_directory()
        => Assert.Equal(Path.Combine(DataLocations.Current.ConfigDirectory, "first-connect.json"), new FirstConnectStore().FilePath);

    [Fact]
    public void Written_hash_and_result_round_trip_through_a_new_store() => wpf.Run(() =>
    {
        var (profile, change) = Applied();
        var store = new FirstConnectStore(StorePath);
        store.RecordWrite(profile, change, Now);
        var result = store.Evaluate(profile, null, [Snapshot("a", "claude-code", Now)], [], Now);
        Assert.Equal(FirstConnectStatus.Confirmed, result.Stages[0].Status);
        Assert.Equal(FirstConnectStatus.Confirmed, result.Stages[3].Status);
        Assert.Equal(FirstConnectNextStep.RunReadOnlyQuery, result.NextStep);

        var record = new FirstConnectStore(StorePath).Load()[FirstConnectStore.Key(profile)];
        Assert.Equal((profile.Path, change.WrittenSha256, (DateTimeOffset?)Now), (record.ConfigPath, record.WrittenSha256, record.WrittenUtc));
        var read = record.Result!;
        Assert.Equal((result.ClientId, result.AttributionVerified, result.EvaluatedUtc, result.NextStep),
            (read.ClientId, read.AttributionVerified, read.EvaluatedUtc, read.NextStep));
        Assert.Equal(result.Stages.Select(s => (s.Stage, s.Status, s.Evidence, s.NextStep)),
            read.Stages.Select(s => (s.Stage, s.Status, s.Evidence, s.NextStep)));
        Assert.Equal("1", JsonNode.Parse(File.ReadAllText(StorePath))!["version"]!.ToJsonString());
    });

    [Fact]
    public void A_config_file_changed_after_the_write_fails_stage_one_and_undo_clears_the_hash() => wpf.Run(() =>
    {
        var (profile, change) = Applied();
        var store = new FirstConnectStore(StorePath);
        store.RecordWrite(profile, change, Now);
        File.AppendAllText(profile.Path, " ");
        var changed = store.Evaluate(profile, null, [], [], Now).Stages[0];
        Assert.Equal((FirstConnectStatus.Failed, FirstConnectNextStep.RewriteConfig), (changed.Status, changed.NextStep));

        File.WriteAllBytes(profile.Path, File.ReadAllBytes(profile.Path)[..^1]);
        change.Undo();
        store.RecordWrite(profile, change, Now);
        Assert.Null(store.Load()[FirstConnectStore.Key(profile)].WrittenSha256);
        var undone = store.Evaluate(profile, null, [], [], Now).Stages[0];
        Assert.Equal((FirstConnectStatus.Unconfirmed, FirstConnectNextStep.WriteConfig), (undone.Status, undone.NextStep));
    });

    [Theory]
    [InlineData("not json")]
    [InlineData("{\"version\":1,\"clients\":{\"claude-code\":{\"writtenSha256\":\"ab\",\"result\":{\"stages\":[]}}}}")]
    [InlineData("{\"version\":1,\"clients\":{\"claude-code\":{\"writtenSha256\":\"ab\",\"result\":{\"stages\":[{\"stage\":\"Nope\"}]}}}}")]
    [InlineData("{\"version\":2,\"clients\":{\"claude-code\":{\"writtenSha256\":\"ab\"}}}")]
    [InlineData("{\"version\":1,\"clients\":{\"claude-code\":\"ab\"}}")]
    [InlineData("{\"version\":1,\"clients\":{\"claude-code\":{\"writtenSha256\":\"ab\"")]
    public void A_damaged_file_reads_as_empty_and_the_next_save_replaces_it(string text) => wpf.Run(() =>
    {
        Directory.CreateDirectory(Path.GetDirectoryName(StorePath)!);
        File.WriteAllText(StorePath, text);
        var store = new FirstConnectStore(StorePath);
        Assert.Empty(store.Load());
        var (profile, _) = Applied();
        store.Evaluate(profile, null, [], [], Now);
        var record = Assert.Single(store.Load()).Value;
        Assert.Null(record.WrittenSha256);
        Assert.NotNull(record.Result);
    });

    [Fact]
    public void A_save_replaces_the_file_whole_or_not_at_all() => wpf.Run(() =>
    {
        var (profile, change) = Applied();
        var store = new FirstConnectStore(StorePath);
        store.RecordWrite(profile, change, Now);
        string directory = Path.GetDirectoryName(StorePath)!;
        Assert.Equal([StorePath], Directory.GetFiles(directory));
        byte[] before = File.ReadAllBytes(StorePath);

        // Another reader that denies writers and deletion: the replace fails, the file keeps its bytes with no temporary left behind,
        // and neither Evaluate nor RecordWrite throws, because the client configuration is already written.
        using (new FileStream(StorePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.Equal(FirstConnectStatus.Confirmed, store.Evaluate(profile, null, [], [], Now).Stages[0].Status);
            store.RecordWrite(profile, change, Now);
        }
        Assert.Equal(before, File.ReadAllBytes(StorePath));
        Assert.Equal([StorePath], Directory.GetFiles(directory));

        store.Evaluate(profile, null, [], [], Now);
        Assert.NotNull(store.Load()[FirstConnectStore.Key(profile)].Result);
        Assert.Equal([StorePath], Directory.GetFiles(directory));
    });

    [Fact]
    public void An_unreadable_config_file_leaves_stage_one_unconfirmed_with_the_reason() => wpf.Run(() =>
    {
        var (profile, change) = Applied();
        var store = new FirstConnectStore(StorePath);
        store.RecordWrite(profile, change, Now);
        FirstConnectStageResult stage;
        using (new FileStream(profile.Path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            stage = store.Evaluate(profile, null, [], [], Now).Stages[0];
        Assert.Equal(FirstConnectStatus.Unconfirmed, stage.Status);
        Assert.StartsWith("The configuration file could not be read: ", stage.Evidence);
        Assert.Equal(FirstConnectStatus.Confirmed, store.Evaluate(profile, null, [], [], Now).Stages[0].Status);
    });

    // DeepSeek, GLM and Grok write the same OpenCode file: one record and one result, so a write through one card never reads as
    // "changed after write" on the others.
    [Fact]
    public void Brand_cards_over_one_client_and_file_share_one_result() => wpf.Run(() =>
    {
        var (deepseek, first) = Applied("deepseek", "opencode.json", "opencode");
        var zhipu = new ClientProfile("zhipu", "GLM", deepseek.Path, "", "opencode");
        var grok = new ClientProfile("grok", "Grok", deepseek.Path, "", "opencode");
        Assert.Equal(FirstConnectStore.Key(deepseek), FirstConnectStore.Key(zhipu));
        var store = new FirstConnectStore(StorePath);
        store.RecordWrite(deepseek, first, Now);
        Assert.Equal(FirstConnectStatus.Confirmed, store.Evaluate(zhipu, null, [], [], Now).Stages[0].Status);

        // A later write through another card replaces the file; every card sees that write, not a change after the first one.
        var second = ClientProfiles.PrepareSave(grok, true, "127.0.0.1", 8050, ConfigCore.Engine(scratch, "21", scratch), "21", "");
        second.Apply(true);
        store.RecordWrite(grok, second, Now);
        foreach (var card in new[] { deepseek, zhipu, grok })
            Assert.Equal(FirstConnectStatus.Confirmed, store.Evaluate(card, null, [Snapshot("a", "opencode", Now)], [], Now).Stages[0].Status);
        Assert.Single(store.Load());
        Assert.NotEqual(FirstConnectStore.Key(deepseek), FirstConnectStore.Key(Applied().Profile));
    });

    // Real clientInfo names each match only their own card's client; unknown or neighbouring names match none.
    [Fact]
    public void Every_known_client_name_matches_only_its_own_profile() => wpf.Run(() =>
    {
        var known = new (string Name, string? Client)[]
        {
            ("claude-code", "claude-code"), ("codex-mcp-client", "codex"), ("gemini-cli-mcp-client", "gemini"), ("opencode", "opencode"),
            ("cursor-vscode", "cursor"), ("Visual Studio Code", "vscode"), ("Visual Studio Code - Insiders", "vscode"),
            ("claude-ai", null), ("vscode", null), ("claude", null), ("mcp-inspector", null), ("wire-golden", null),
        };
        var clients = ClientProfiles.Catalogue().Select(p => p.Client).Distinct().ToArray();
        foreach (var (name, client) in known)
        {
            var matches = clients.Where(c => FirstConnectEvaluator.NameMatches(ClientProfiles.ClientInfoNames(c), name)).ToArray();
            Assert.True(client == null ? matches.Length == 0 : matches.SequenceEqual([client]), name + " matched " + string.Join(", ", matches));
        }
    });

    // Stage 5 uses the tool's ToolTaxonomy category: a successful export or compile is no read-only query; a READ tool is.
    [Theory]
    [InlineData("GetPlcBlockInfo", FirstConnectStatus.Confirmed)]
    [InlineData("ExportPlcBlocks", FirstConnectStatus.Unconfirmed)]
    [InlineData("CompilePlcSoftware", FirstConnectStatus.Unconfirmed)]
    [InlineData("GetSessionState", FirstConnectStatus.Unconfirmed)]
    public void Read_stage_counts_only_tools_in_the_read_category(string tool, FirstConnectStatus expected) => wpf.Run(() =>
    {
        var (profile, change) = Applied();
        var store = new FirstConnectStore(StorePath);
        store.RecordWrite(profile, change, Now);
        string journal = Path.Combine(scratch, "diagnostics");
        Directory.CreateDirectory(journal);
        File.WriteAllLines(Path.Combine(journal, "calls-first-connect.jsonl"), [System.Text.Json.JsonSerializer.Serialize(new
        {
            callProjection = 1, phase = "AFTER", id = "call-1", requestId = "request-1", tool, mcpProcessId = 1, host = "foundation",
            releaseKey = "21", utc = Now.ToString("O"), startedUtc = Now.ToString("O"), ok = true, isWrite = false, outcome = "succeeded",
            execution = "read-only", completeness = "complete", arguments = "{}", result = "{}", actor = "mcp", mcpSession = ActorScope.SessionHash("a")
        })]);
        using var reader = new CallJournalReader(journal, false);
        Assert.Single(reader.Calls);
        var stage = store.Evaluate(profile, null, [Snapshot("a", "claude-code", Now)], reader.Calls, Now).Stages[4];
        Assert.Equal(expected, stage.Status);
    });

    private (ClientProfile Profile, ClientConfigurationChange Change) Applied(string id = "claude-code", string file = "claude.json", string? client = null)
    {
        Put("manifest/package-manifest.json", "{}");
        foreach (var release in TiaVersionCatalog.Runnable)
            Put("runtime/v" + release.Key + "/" + BundleLayout.GetProduct(release.Key).Executable, "fixture");
        Put("TIA V21/" + TiaVersionCatalog.Get("21").ApiAssembly, "fixture");
        var profile = new ClientProfile(id, id, Path.Combine(scratch, file), "", client);
        var change = ClientProfiles.PrepareSave(profile, false, null!, 0, ConfigCore.Engine(scratch, "21", scratch), "21", Path.Combine(scratch, "TIA V21"));
        change.Apply(true);
        return (profile, change);
    }

    // The participants HostSession.Snapshot publishes for an AI session that has read tools/list.
    private static JsonObject Snapshot(string mcpSessionId, string client, DateTimeOffset listed) => new() {
        ["sessionKey"] = Guid.NewGuid().ToString("N"), ["releaseKey"] = "21", ["createdUtc"] = listed.AddMinutes(-1).ToString("O"),
        ["owner"] = "mcp", ["endedBy"] = null, ["endReason"] = null,
        ["participants"] = new JsonObject { ["mcpClient"] = client, ["mcpClientVerified"] = false, ["workbench"] = 0,
            ["mcpSessionHash"] = ActorScope.SessionHash(mcpSessionId), ["toolsListedUtc"] = listed.ToString("O") },
        ["worker"] = new JsonObject { ["pid"] = null, ["generation"] = 1, ["state"] = "idle" } };

    private void Put(string relative, string content)
    {
        string path = Path.Combine(scratch, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    public void Dispose()
    {
        if (Directory.Exists(scratch)) Directory.Delete(scratch, true);
    }
}
