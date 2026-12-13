using TiaMcp.Core.Protocol.Locations;
using Xunit;

// The collection serializes approval writes within a test host. Parallel shards need distinct directories as well.
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ApprovalSettingsCollection : ICollectionFixture<ApprovalDataDirectory>
{
    public const string Name = "approval-settings";
}

public sealed class ApprovalDataDirectory : IDisposable
{
    private static readonly DirectoryInfo Folder = System.IO.Directory.CreateTempSubdirectory($"tp-{Environment.ProcessId}-");
    internal string Directory => Folder.FullName;

    // The scaffold class fixture and the non-parallel approval collection can run in either order.
    public ApprovalDataDirectory() => Folder.Create();
    public void Dispose() => Folder.Delete(recursive: true);

    // Enter on the actual test flow so a cached process location cannot redirect reads or writes to another profile.
    internal sealed class Scope : IDisposable
    {
        private readonly DataLocations? previous = DataLocations.OverrideForTests.Value;
        internal Scope() => DataLocations.OverrideForTests.Value =
            DataLocations.Resolve(AppContext.BaseDirectory, Folder.FullName, Folder.FullName, Folder.FullName);
        public void Dispose() => DataLocations.OverrideForTests.Value = previous;
    }
}
