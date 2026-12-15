using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using TiaMcp.Logic.ModelContextProtocol;
using TiaOpenness.Contracts.Models;
using TiaOpenness.Gui.Localization;

namespace TiaOpenness.Gui.Services;

public sealed record SampleTraceTarget(string Symbol);

/// <summary>
/// The shipped read-only sample project: devices, blocks and derived tags from its manifest, block logic from its SimaticML
/// exports through the same renderers the host uses. It has no session, transport or TIA Portal; every write, attach,
/// compile, download, export and import is refused.
/// </summary>
public sealed class SampleProjectClient : IProjectClient
{
    private readonly JsonObject _manifest;
    private readonly DeviceInfo _device;
    private readonly IReadOnlyDictionary<string, (BlockInfo Info, string File)> _blocks;

    public SampleProjectClient(string manifestPath)
    {
        Directory = Path.GetDirectoryName(Path.GetFullPath(manifestPath))!;
        _manifest = JsonNode.Parse(File.ReadAllText(manifestPath))!.AsObject();
        ProjectName = (string)_manifest["name"]!;
        var device = _manifest["device"]!;
        _device = new DeviceInfo { Id = (string)device["id"]!, Name = (string)device["name"]!, DisplayName = (string)device["name"]!,
            Category = (string)device["category"]! };
        _blocks = _manifest["blocks"]!.AsArray().Select(row => row!.AsObject()).ToDictionary(row => (string)row["name"]!, row => (new BlockInfo
        {
            Name = (string)row["name"]!, Path = (string)row["name"]!, Kind = Kind((string)row["type"]!), Number = (int?)row["number"],
            ProgrammingLanguage = (string?)row["language"], IsConsistent = true
        }, Path.Combine(Directory, ((string)row["file"]!).Replace('/', Path.DirectorySeparatorChar))), StringComparer.Ordinal);
        TraceTargets = _manifest["traceTargets"]!.AsArray().Select(row => new SampleTraceTarget((string)row!["symbol"]!)).ToArray();
    }

    /// <summary>The sample shipped with this installation, or null when the package has none.</summary>
    public static SampleProjectClient? FromBundle(string baseDirectory)
        => TiaMcp.Core.Protocol.Locations.BundleLayout.FindResourceForWorkbench(
            TiaMcp.Core.Protocol.Locations.BundleResource.SampleProject, baseDirectory) is { } manifest ? new SampleProjectClient(manifest) : null;

    public string Directory { get; }
    public string BlocksDirectory => Path.Combine(Directory, "blocks");
    public string ProjectName { get; }
    public IReadOnlyList<SampleTraceTarget> TraceTargets { get; }

    public SignalTraceResult Trace(string symbol) => SignalTrace.Writers(BlocksDirectory, symbol);

    private static BlockKind Kind(string type) => type switch
    {
        "SW.Blocks.OB" => BlockKind.OB,
        "SW.Blocks.FB" => BlockKind.FB,
        "SW.Blocks.FC" => BlockKind.FC,
        "SW.Blocks.GlobalDB" => BlockKind.DB,
        "SW.Blocks.InstanceDB" => BlockKind.InstanceDB,
        "SW.Types.PlcStruct" => BlockKind.UDT,
        _ => BlockKind.Unknown,
    };

    private static InvalidOperationException ReadOnly() => new(Loc.Current["Sample.ReadOnly"]);

    public bool IsRunning => false;
    public bool IsDemo => false;
    public event EventHandler<ProjectLogEventArgs>? Log { add { } remove { } }
    public event EventHandler<ProgressEventArgs>? Progress { add { } remove { } }
    public event EventHandler? Exited { add { } remove { } }

    public void AttachSession(bool demo, string opennessVersion) => throw ReadOnly();
    public Task<SessionState> ConnectAsync(bool withUserInterface, int? processId = null) => throw ReadOnly();
    public Task<SessionState> DisconnectAsync() => throw ReadOnly();
    public Task<ProjectInfo> OpenProjectAsync(string path) => throw ReadOnly();
    public Task SaveProjectAsync() => throw ReadOnly();
    public Task<ExportResult> ExportBlocksAsync(string deviceId, IEnumerable<string> blocks, string outputDirectory, ExportFormat format)
        => throw ReadOnly();
    public Task<ExportResult> ImportBlocksAsync(string deviceId, IEnumerable<string> files, bool overwrite) => throw ReadOnly();
    public Task<CompileResult> CompileAsync(string deviceId) => throw ReadOnly();
    public Task<InspectionReport> InspectAsync(string deviceId, string? blockNamePattern) => throw ReadOnly();

    public Task<List<DeviceInfo>> ListDevicesAsync() => Task.FromResult(new List<DeviceInfo> { _device });

    public Task<List<BlockInfo>> ListBlocksAsync(string deviceId)
        => Task.FromResult(deviceId == _device.Id ? _blocks.Values.Select(block => block.Info).ToList() : []);

    public Task<List<TagInfo>> ListPlcTagsAsync(string plc, string table, bool includeUnits, CancellationToken token = default)
    {
        var tags = _manifest["tags"]!;
        string source = (string)tags["source"]!;
        return Task.FromResult(tags["names"]!.AsArray().Select(name => new TagInfo { Name = (string)name!, Comment = source }).ToList());
    }

    private string Export(string blockPath) => _blocks.TryGetValue(blockPath, out var block) ? File.ReadAllText(block.File)
        : throw new ArgumentException("The sample has no block " + blockPath + ".", nameof(blockPath));

    public Task<IReadOnlyList<BlockMember>> ReadInterfaceAsync(string plc, string block, CancellationToken token = default)
    {
        var sections = TiaMcp.Adapters.Contracts.SafeXml.ParseDocument(Export(block)).Descendants()
            .Where(node => node.Name.LocalName == "Section");
        static string Comment(XElement member) => member.Elements().FirstOrDefault(e => e.Name.LocalName == "Comment")?.Elements()
            .Select(text => text.Value).FirstOrDefault() ?? "";
        IReadOnlyList<BlockMember> members = sections.SelectMany(section => section.Elements().Where(e => e.Name.LocalName == "Member")
            .Select(member => new BlockMember((string)section.Attribute("Name")!, (string)member.Attribute("Name")!,
                (string?)member.Attribute("Datatype") ?? "", Comment(member)))).ToArray();
        return Task.FromResult(members);
    }

    public async Task<string> DescribeBlockLogicAsync(string softwarePath, string blockPath, CancellationToken token = default)
        => (await ReadBlockLogicAsync(softwarePath, blockPath, token)).Readable;

    /// <summary>The host's DescribePlcBlockLogic pair: the readable listing and, for LAD and FBD, the parked network source.</summary>
    public Task<ProjectBlockLogic> ReadBlockLogicAsync(string softwarePath, string blockPath, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        string xml = Export(blockPath);
        string? language = _blocks[blockPath].Info.ProgrammingLanguage;
        return Task.FromResult(new ProjectBlockLogic(LadTextRenderer.Render(xml),
            language is "LAD" or "FBD" or "F_LAD" or "F_FBD" ? PlcProgramRenderer.NetworkSource(xml) : null));
    }

    public void Dispose() { }
}
