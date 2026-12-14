using System;
using System.IO;
using TiaMcp.Core.Protocol.Locations;
using TiaMcp.Core.Security;
using TiaMcp.Logic.Generation;
using TiaMcp.Logic.V4;
using Xunit;

namespace TiaMcp.Generation.Tests;

public sealed class PathContainmentTests
{
    [Theory]
    [InlineData("", false, false)]
    [InlineData("", true, true)]
    [InlineData("/", false, true)]
    [InlineData("/file.xml", false, true)]
    [InlineData("-old/file.xml", true, false)]
    [InlineData("/nested/../../root-old/file.xml", false, false)]
    [InlineData("/nested/../file.xml", false, true)]
    public void Normalized_paths_match_the_original_directory_boundary(string suffix, bool allowRoot, bool expected)
    {
        string root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "root"));
        string target = Path.GetFullPath(root + suffix.Replace('/', Path.DirectorySeparatorChar));
        foreach (var comparison in new[] { StringComparison.Ordinal, StringComparison.OrdinalIgnoreCase })
        {
            bool original = allowRoot && target.Equals(root, comparison) || target.StartsWith(root + Path.DirectorySeparatorChar, comparison);
            Assert.Equal(expected, original);
            Assert.Equal(original, PathContainment.IsWithin(target, root, allowRoot, comparison));
            Assert.Equal(target.StartsWith(root + Path.DirectorySeparatorChar, comparison),
                PathContainment.IsWithin(target, root + Path.DirectorySeparatorChar, allowRoot: false, comparison));
        }
    }

    [Fact]
    public void Case_volume_and_network_boundaries_are_lexical()
    {
        string PathText(string value) => value.Replace('/', Path.DirectorySeparatorChar);
        string root = PathText("C:/Root");
        string nested = PathText("C:/root/file.xml");
        Assert.True(PathContainment.IsWithin(nested, root, allowRoot: false, StringComparison.OrdinalIgnoreCase));
        Assert.False(PathContainment.IsWithin(nested, root, allowRoot: false, StringComparison.Ordinal));
        Assert.False(PathContainment.IsWithin(nested, PathText("D:/root"), allowRoot: true, StringComparison.OrdinalIgnoreCase));
        Assert.True(PathContainment.IsWithin(nested, PathText("C:/"), allowRoot: false, StringComparison.Ordinal));
        string share = PathText("//server/share");
        Assert.True(PathContainment.IsWithin(PathText("//server/share/dir/file.xml"), share, allowRoot: false, StringComparison.Ordinal));
        Assert.False(PathContainment.IsWithin(PathText("//server/share-old/file.xml"), share, allowRoot: true, StringComparison.Ordinal));

        string volume = Path.GetPathRoot(Path.GetFullPath(Path.GetTempPath()))!;
        string child = Path.GetFullPath(Path.Combine(volume, "..", "folder"));
        Assert.True(PathContainment.IsWithin(volume, volume, allowRoot: false, StringComparison.Ordinal));
        Assert.True(PathContainment.IsWithin(child, volume, allowRoot: false, StringComparison.Ordinal));
        if (OperatingSystem.IsWindows())
        {
            string uncRoot = Path.GetFullPath(@"\\localhost\share\folder");
            string inside = Path.GetFullPath(@"\\localhost\share\folder\sub\..\file.xml");
            string outside = Path.GetFullPath(@"\\localhost\share\folder\..\folder-old\file.xml");
            Assert.True(PathContainment.IsWithin(inside, uncRoot, allowRoot: false, StringComparison.OrdinalIgnoreCase));
            Assert.False(PathContainment.IsWithin(outside, uncRoot, allowRoot: true, StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public void Output_root_accepts_existing_root_and_missing_children_but_requires_the_root_itself()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            string missing = Path.Combine(root.FullName, "missing", "child");
            foreach (string directory in new[] { root.FullName, root.FullName + Path.DirectorySeparatorChar })
            {
                Assert.True(CallerInputFiles.IsInsideOutputRoot(root.FullName, directory));
                Assert.True(CallerInputFiles.IsInsideOutputRoot(missing, directory, StringComparison.Ordinal, out bool linked));
                Assert.False(linked);
                Assert.False(CallerInputFiles.IsInsideOutputRoot(directory + "\0", directory, StringComparison.Ordinal, out linked));
                Assert.False(linked);
                Assert.False(CallerInputFiles.IsInsideOutputRoot(Path.Combine(directory, "..", root.Name + "-other"), directory));
            }
            Assert.False(CallerInputFiles.IsInsideOutputRoot(missing, missing));
            Assert.False(CallerInputFiles.IsInsideOutputRoot(@"\\localhost\share\file", @"\\localhost\share"));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void Package_and_bundle_roots_keep_their_distinct_equality_and_failure_rules()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            string folder = root.CreateSubdirectory("store").FullName;
            string sibling = root.CreateSubdirectory("store-other").FullName;
            foreach (string directory in new[] { folder, folder + Path.DirectorySeparatorChar })
            {
                Assert.Throws<ArgumentException>(() => new StandardPackageStore(directory, folder));
                Assert.Throws<ArgumentException>(() => new StandardPackageStore(directory, Path.Combine(folder, "sub")));
                Assert.Equal(sibling, new StandardPackageStore(directory, sibling).UserRoot);
                Assert.Throws<ArgumentException>(() => BundleLayout.RequirePath(directory, "../store-other", directory: true));
                Assert.Throws<BundleResourceUnavailableException>(() => BundleLayout.RequirePath(directory, "missing"));
                File.WriteAllText(Path.Combine(folder, "resource.xml"), "<Document/>");
                Assert.Equal(Path.Combine(folder, "resource.xml"), BundleLayout.RequirePath(directory, "resource.xml"));
            }
        }
        finally { root.Delete(true); }
    }
}
