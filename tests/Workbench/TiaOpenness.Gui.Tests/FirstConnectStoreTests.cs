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
        store.RecordWrite(profile, change);
        var result = store.Evaluate(profile, null, [Snapshot("a", "claude-code", Now)], [], Now);
        Assert.Equal(FirstConnectStatus.Confirmed, result.Stages[0].Status);
        Assert.Equal(FirstConnectStatus.Confirmed, result.Stages[3].Status);
        Assert.Equal(FirstConnectNextStep.RunReadOnlyQuery, result.NextStep);

        var record = new FirstConnectStore(StorePath).Load()[profile.Id];
        Assert.Equal((profile.Path, change.WrittenSha256), (record.ConfigPath, record.WrittenSha256));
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
        store.RecordWrite(profile, change);
        File.AppendAllText(profile.Path, " ");
        var changed = store.Evaluate(profile, null, [], [], Now).Stages[0];
        Assert.Equal((FirstConnectStatus.Failed, FirstConnectNextStep.RewriteConfig), (changed.Status, changed.NextStep));

        File.WriteAllBytes(profile.Path, File.ReadAllBytes(profile.Path)[..^1]);
        change.Undo();
        store.RecordWrite(profile, change);
        Assert.Null(store.Load()[profile.Id].WrittenSha256);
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
        store.RecordWrite(profile, change);
        string directory = Path.GetDirectoryName(StorePath)!;
        Assert.Equal([StorePath], Directory.GetFiles(directory));
        byte[] before = File.ReadAllBytes(StorePath);

        // Another reader that denies writers and deletion: the replace fails and the file keeps its bytes, with no temporary left behind.
        using (new FileStream(StorePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.ThrowsAny<IOException>(() => store.Evaluate(profile, null, [], [], Now));
        Assert.Equal(before, File.ReadAllBytes(StorePath));
        Assert.Equal([StorePath], Directory.GetFiles(directory));

        store.Evaluate(profile, null, [], [], Now);
        Assert.NotNull(store.Load()[profile.Id].Result);
        Assert.Equal([StorePath], Directory.GetFiles(directory));
    });

    private (ClientProfile Profile, ClientConfigurationChange Change) Applied()
    {
        Put("manifest/package-manifest.json", "{}");
        foreach (var release in TiaVersionCatalog.Runnable)
            Put("runtime/v" + release.Key + "/" + BundleLayout.GetProduct(release.Key).Executable, "fixture");
        Put("TIA V21/" + TiaVersionCatalog.Get("21").ApiAssembly, "fixture");
        var profile = new ClientProfile("claude-code", "Claude Code", Path.Combine(scratch, "claude.json"), "");
        var change = ClientProfiles.PrepareSave(profile, false, null!, 0, ConfigCore.Engine(scratch, "21", scratch), "21", Path.Combine(scratch, "TIA V21"));
        change.Apply(true);
        return (profile, change);
    }

    // The participants HostSession.Snapshot publishes for an AI session that has read tools/list.
    private static JsonObject Snapshot(string mcpSessionId, string client, DateTimeOffset listed) => new() {
        ["sessionKey"] = Guid.NewGuid().ToString("N"), ["releaseKey"] = "21", ["owner"] = "mcp", ["endedBy"] = null, ["endReason"] = null,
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
