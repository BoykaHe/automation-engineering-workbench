using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using TiaMcp.Versioning;
using TiaMcp.Core.Protocol.Locations;
using Xunit;
using TiaOpenness.Gui.Configuration;

namespace TiaOpenness.Gui.Tests;

[Collection(WpfCollection.Name)]
public sealed class StudioBundleLayoutTests(WpfContext wpf) : IDisposable
{
    [Theory]
    [InlineData("14sp1")][InlineData("15.1")][InlineData("16")][InlineData("17")]
    [InlineData("18")][InlineData("19")][InlineData("20")][InlineData("21")]
    public void Packaged_update_lookup_anchors_on_host_and_rejects_worker_directory(string release)
    {
        Bundle();
        string host = Directory.CreateDirectory(At(scratch, "runtime/v" + release)).FullName;
        string worker = Directory.CreateDirectory(At(scratch, "runtime/v" + release + "/worker")).FullName;
        Assert.Equal(scratch, BundleLayout.FindInstallRoot(host, scratch));
        Assert.Null(BundleLayout.FindInstallRoot(worker, scratch));
        Assert.Equal(At(scratch, "runtime/tools/TiaMcp.Updater.exe"), BundleLayout.RequirePath(BundleLayout.FindInstallRoot(host, scratch), "runtime/tools/TiaMcp.Updater.exe"));
    }

    [Fact]
    public void Marketplace_copy_and_installed_bundle_have_separate_default_approval_scopes()
    {
        Bundle();
        string cache = At(scratch, "cache/marketplace/plugin/3.3.0");
        Put(cache, "manifest/package-manifest.json", "{}");
        string host = Directory.CreateDirectory(At(cache, "runtime/v19")).FullName;
        string gui = Directory.CreateDirectory(At(scratch, "runtime/studio")).FullName;
        var cached = DataLocations.Resolve(host, null, At(scratch, "local"), At(scratch, "temp"));
        var installed = DataLocations.Resolve(gui, null, At(scratch, "local"), At(scratch, "temp"));
        Assert.NotEqual(Path.Combine(cached.ConfigDirectory, "approval.settings"), Path.Combine(installed.ConfigDirectory, "approval.settings"));
        Assert.Equal(At(cache, "data"), cached.Root); Assert.Equal(At(scratch, "data"), installed.Root);
    }

    private readonly string scratch = Path.Combine(Path.GetTempPath(), "studio gui 中文 " + Guid.NewGuid().ToString("N"));
    private static string At(string root, string relative) => Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
    private static void Put(string root, string relative, string content = "fixture")
    {
        string path = At(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }
    private void Bundle()
    {
        Put(scratch, "manifest/package-manifest.json", "{}");
        Put(scratch, "manifest/delivery.json", "{\"release\":\"4.0.0\",\"package\":\"fixture.zip\"}");
        Put(scratch, "runtime/tools/TiaMcp.Updater.exe");
        Put(scratch, "runtime/tools/TiaMcp.Updater.exe.config");
        foreach (var release in TiaVersionCatalog.Runnable)
            Put(scratch, "runtime/v" + release.Key + "/" + BundleLayout.GetProduct(release.Key).Executable);
    }

    [Theory]
    [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)]
    [InlineData(4)] [InlineData(5)] [InlineData(6)] [InlineData(7)]
    public void Gui_root_resolution_uses_only_the_selected_inputs(int inputs)
    {
        string anchor = At(scratch, "anchor"), cli = At(scratch, "CLI 中文"), environment = At(scratch, "environment");
        Directory.CreateDirectory(anchor);
        if ((inputs & 1) != 0) Put(anchor, "manifest/package-manifest.json");
        if ((inputs & 2) != 0) Put(environment, "manifest/package-manifest.json");
        if ((inputs & 4) != 0) Put(cli, "manifest/package-manifest.json");
        string? expected = (inputs & 4) != 0 ? cli : (inputs & 2) != 0 ? environment : (inputs & 1) != 0 ? anchor : null;
        Assert.Equal(expected, BundleLayout.ResolveWorkbenchRoot(anchor, (inputs & 4) != 0 ? cli : null!, (inputs & 2) != 0 ? environment : null!));
        Assert.Throws<BundleResourceUnavailableException>(() => BundleLayout.ResolveWorkbenchRoot(anchor, At(scratch, "bad"), environment));
        Assert.Throws<BundleResourceUnavailableException>(() => BundleLayout.ResolveWorkbenchRoot(anchor, null!, At(scratch, "bad")));
    }

    [Theory]
    [InlineData("release")] [InlineData("debug")]
    public void Gui_engine_selection_uses_exact_product_and_layout_without_fallback(string configuration)
    {
        Bundle();
        string gui = At(scratch, "artifacts/bin/TiaOpenness.Gui/" + configuration);
        Directory.CreateDirectory(gui);
        foreach (var release in TiaVersionCatalog.Runnable)
        {
            string installed = At(scratch, "runtime/v" + release.Key + "/" + BundleLayout.GetProduct(release.Key).Executable);
            Assert.Equal(installed, ConfigCore.Engine(scratch, release.Key, scratch));
            string source = At(scratch, "artifacts/bin/TiaMcp.FoundationHost/" + configuration + "/" + BundleLayout.GetProduct(release.Key).Executable);
            Assert.Throws<FileNotFoundException>(() => ConfigCore.Engine(scratch, release.Key, gui));
            Put(scratch, Path.GetRelativePath(scratch, source));
            Assert.Equal(source, ConfigCore.Engine(scratch, release.Key, gui));
            File.Delete(installed);
            var missing = Assert.Throws<FileNotFoundException>(() => ConfigCore.Engine(scratch, release.Key, scratch));
            Assert.Equal(installed, missing.FileName);
            File.Delete(source);
        }
        Assert.Throws<BundleResourceUnavailableException>(() => ConfigCore.Engine(At(scratch, "bad"), "21", gui));
        Assert.Throws<ArgumentException>(() => ConfigCore.Engine("relative", "21", gui));
    }

    [Theory]
    [InlineData("file")] [InlineData("directory")] [InlineData("source-archive")] [InlineData("eng-source-archive")] [InlineData("ancestor-worktree")]
    public void Update_launch_refuses_worktrees_and_source_checkouts_at_the_boundary(string kind)
    {
        Bundle();
        if (kind == "file") Put(scratch, ".git", "gitdir: elsewhere");
        if (kind == "directory") Directory.CreateDirectory(At(scratch, ".git"));
        if (kind == "source-archive")
        {
            Put(scratch, "CLAUDE.md"); Put(scratch, "Version.props"); Directory.CreateDirectory(At(scratch, "src"));
        }
        // After 6A-3 the version source lives in eng/msbuild; a source archive needs no root Version.props.
        if (kind == "eng-source-archive") Put(scratch, "eng/msbuild/Version.props");
        string root = scratch;
        if (kind == "ancestor-worktree")
        {
            Put(scratch, ".git", "gitdir: elsewhere");
            root = At(scratch, "staging");
            Put(root, "manifest/package-manifest.json");
        }
        Assert.True(UpdateCheck.IsSourceRepository(root));
        Assert.Throws<InvalidOperationException>(() => UpdateCheck.Launch(root, 123));
    }

    [Fact]
    public void Update_resources_stay_under_selected_root_and_read_only_install_is_readable()
    {
        Bundle();
        File.SetAttributes(At(scratch, "manifest/package-manifest.json"), FileAttributes.ReadOnly);
        Assert.Equal("4.0.0", UpdateCheck.Installed(scratch));
        Assert.Equal("fixture.zip", UpdateCheck.InstalledPackage(scratch));
        Assert.Equal(At(scratch, "runtime/tools/TiaMcp.Updater.exe"), UpdateCheck.UpdaterPath(scratch));
        Assert.False(UpdateCheck.IsSourceRepository(scratch));
        Assert.True(UpdateCheck.Launch(scratch, 123).UseShellExecute);
        string nested = At(scratch, "staging");
        Put(nested, "manifest/package-manifest.json");
        Assert.Throws<BundleResourceUnavailableException>(() => UpdateCheck.Installed(nested));
        Assert.Throws<BundleResourceUnavailableException>(() => UpdateCheck.UpdaterPath(nested));
        Assert.Throws<BundleResourceUnavailableException>(() => UpdateCheck.Installed(At(scratch, "absent")));
    }

    public void Dispose()
    {
        if (!Directory.Exists(scratch)) return;
        foreach (string path in Directory.GetFiles(scratch, "*", SearchOption.AllDirectories)) File.SetAttributes(path, FileAttributes.Normal);
        Directory.Delete(scratch, true);
    }
}
