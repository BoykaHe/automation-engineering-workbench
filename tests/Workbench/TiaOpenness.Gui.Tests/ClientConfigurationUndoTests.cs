using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using TiaMcp.Core.Protocol.Locations;
using TiaMcp.Versioning;
using TiaOpenness.Gui.Configuration;
using TiaOpenness.Gui.Localization;
using Xunit;

namespace TiaOpenness.Gui.Tests;

// WIZ-1: a client configuration write can be undone only while the file still holds exactly the bytes the Workbench wrote.
[Collection(WpfCollection.Name)]
public sealed class ClientConfigurationUndoTests(WpfContext wpf) : IDisposable
{
    private readonly string scratch = Path.Combine(Path.GetTempPath(), "client undo 中文 " + Guid.NewGuid().ToString("N"));

    [Fact]
    public void Undo_restores_the_exact_backup_after_an_unchanged_write() => wpf.Run(() =>
    {
        var (profile, engine) = Client("claude.json");
        File.WriteAllText(profile.Path, "{ \"theme\": \"keep\", \"mcpServers\": { \"other\": { \"command\": \"keep.exe\" } } }\r\n", new UTF8Encoding(true));
        byte[] before = File.ReadAllBytes(profile.Path);
        var change = ClientProfiles.PrepareSave(profile, false, null!, 0, engine, "21", Tia());
        Assert.False(change.CreatesFile); Assert.Null(change.WrittenSha256);
        change.Apply(true);
        Assert.Equal(Hex(File.ReadAllBytes(profile.Path)), change.WrittenSha256);
        Assert.NotEqual(before, File.ReadAllBytes(profile.Path));
        change.Undo();
        Assert.Equal(before, File.ReadAllBytes(profile.Path));
        Assert.Equal(before, File.ReadAllBytes(change.BackupPath!));
        Assert.Null(change.WrittenSha256);
        Assert.Throws<InvalidOperationException>(change.Undo);
        Assert.Equal(before, File.ReadAllBytes(profile.Path));
    });

    [Fact]
    public void Undo_restores_the_original_bytes_even_when_the_backup_file_was_removed() => wpf.Run(() =>
    {
        var (profile, engine) = Client("claude.json");
        const string original = "{\"mcpServers\":{\"other\":{\"command\":\"keep.exe\"}}}";
        File.WriteAllText(profile.Path, original);
        var change = ClientProfiles.PrepareSave(profile, false, null!, 0, engine, "21", Tia());
        change.Apply(true);
        File.Delete(change.BackupPath!);
        change.Undo();
        Assert.Equal(original, File.ReadAllText(profile.Path));
    });

    [Fact]
    public void Undo_of_a_created_file_does_not_delete_it_while_another_writer_holds_it() => wpf.Run(() =>
    {
        var (profile, engine) = Client("created.json");
        var change = ClientProfiles.PrepareSave(profile, false, null!, 0, engine, "21", Tia());
        change.Apply(true);
        byte[] written = File.ReadAllBytes(profile.Path);
        using (new FileStream(profile.Path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
            Assert.Equal(Loc.Current.T("Config.UndoDeleteFailed", profile.Path), Assert.Throws<IOException>(change.Undo).Message);
        Assert.Equal(written, File.ReadAllBytes(profile.Path));
        change.Undo();
        Assert.False(File.Exists(profile.Path));
    });

    [Fact]
    public void Undo_is_refused_after_a_manual_edit_and_the_backup_is_kept() => wpf.Run(() =>
    {
        var (profile, engine) = Client("claude.json");
        const string original = "{\"mcpServers\":{\"other\":{\"command\":\"keep.exe\"}}}";
        File.WriteAllText(profile.Path, original);
        var change = ClientProfiles.PrepareSave(profile, false, null!, 0, engine, "21", Tia());
        change.Apply(true);
        string written = change.WrittenSha256!;
        File.AppendAllText(profile.Path, " ");
        var refused = Assert.Throws<IOException>(change.Undo);
        Assert.Equal(Loc.Current.T("Config.UndoChangedSince", profile.Path), refused.Message);
        Assert.EndsWith(" ", File.ReadAllText(profile.Path));
        Assert.Equal(original, File.ReadAllText(change.BackupPath!));
        Assert.Equal(written, change.WrittenSha256);
        File.Delete(profile.Path);
        Assert.Throws<IOException>(change.Undo);
        Assert.False(File.Exists(profile.Path));
        Assert.Equal(original, File.ReadAllText(change.BackupPath!));
    });

    [Fact]
    public void Undo_deletes_a_created_file_only_while_it_is_unchanged() => wpf.Run(() =>
    {
        var (profile, engine) = Client("created.json");
        var change = ClientProfiles.PrepareSave(profile, false, null!, 0, engine, "21", Tia());
        Assert.True(change.CreatesFile);
        change.Apply(true);
        Assert.Null(change.BackupPath);
        Assert.Equal(Hex(File.ReadAllBytes(profile.Path)), change.WrittenSha256);
        change.Undo();
        Assert.False(File.Exists(profile.Path));

        var edited = ClientProfiles.PrepareSave(profile, false, null!, 0, engine, "21", Tia());
        edited.Apply(true);
        File.WriteAllText(profile.Path, "{\"mcpServers\":{}}");
        Assert.Throws<IOException>(edited.Undo);
        Assert.Equal("{\"mcpServers\":{}}", File.ReadAllText(profile.Path));
        Assert.Empty(Directory.GetFiles(scratch, "created.json.bak_*"));
    });

    [Fact]
    public void Shared_writer_writes_each_file_once_names_every_brand_and_returns_undoable_changes() => wpf.Run(() =>
    {
        var (first, engine) = Client("opencode.json");
        var brand = new ClientProfile("claude-code", "Brand B", first.Path, "");
        var other = new ClientProfile("claude-code", "Other", Path.Combine(scratch, "other.json"), "");
        File.WriteAllText(other.Path, "{\"mcpServers\":{}}");
        byte[] otherBefore = File.ReadAllBytes(other.Path);
        var writer = ClientConfigurationWriter.Prepare([first, brand, other], false, "", 0, scratch, "21", Tia());
        Assert.Equal(new[] { "Claude Code / Brand B", "Other" }, writer.Targets.Select(t => t.Names));
        Assert.Contains(first.Path, writer.FilesPreview);
        Assert.Contains(Loc.Current.T("Pages.ClientBackupPreview", other.Path), writer.FilesPreview);
        Assert.Equal("", writer.MigrationPreview);
        var log = new List<string>();
        var result = writer.Apply(log.Add);
        Assert.Equal(2, result.Saved); Assert.Empty(result.Errors);
        Assert.Equal(writer.Targets.Select(t => t.Change), result.Applied);
        Assert.Equal(Loc.Current.T("Config.ClientSaved", "Claude Code / Brand B", first.Path), log[0]);
        Assert.Contains(log, line => line.StartsWith(Loc.Current.T("Config.ClientBackupSaved", ""), StringComparison.Ordinal));
        Assert.Equal(Loc.Current.T("Config.RestartClients", "tia-portal"), log[^1]);
        foreach (var change in result.Applied) change.Undo();
        Assert.False(File.Exists(first.Path));
        Assert.Equal(otherBefore, File.ReadAllBytes(other.Path));
        Assert.Throws<InvalidOperationException>(() =>
            ClientConfigurationWriter.Prepare([], false, "", 0, scratch, "21", Tia()));
    });

    private (ClientProfile Profile, string Engine) Client(string file)
    {
        Put("manifest/package-manifest.json", "{}");
        foreach (var release in TiaVersionCatalog.Runnable)
            Put("runtime/v" + release.Key + "/" + BundleLayout.GetProduct(release.Key).Executable, "fixture");
        return (new ClientProfile("claude-code", "Claude Code", Path.Combine(scratch, file), ""), ConfigCore.Engine(scratch, "21", scratch));
    }

    // A TIA Portal root that holds the V21 Openness API assembly, as ConfigCore.ValidateTia requires.
    private string Tia()
    {
        string tia = Path.Combine(scratch, "TIA V21");
        Put("TIA V21/" + TiaVersionCatalog.Get("21").ApiAssembly, "fixture");
        return tia;
    }

    private void Put(string relative, string content)
    {
        string path = Path.Combine(scratch, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private static string Hex(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    public void Dispose()
    {
        if (Directory.Exists(scratch)) Directory.Delete(scratch, true);
    }
}
