using System.Reflection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TiaMcp.Logic.Documentation;
using TiaMcp.ToolPipeline.ModelContextProtocol;

namespace TiaMcp.FoundationHost;

// SearchOfflineHelp on every release: the installation folder comes from TiaInstallRoot without the Openness PublicAPI check.
internal sealed class OfflineHelpTool : McpServerTool
{
    private readonly McpServerTool inner;
    private readonly OfflineHelpTools target;
    internal OfflineHelpTool(string name, string release, Func<string?>? installRoot = null, Func<string>? uiCulture = null,
        OfflineDocumentationLimits? limits = null)
    {
        target = new OfflineHelpTools(release, installRoot ?? (() => TiaInstallRoot.Find(release).Path), uiCulture, limits);
        var method = typeof(OfflineHelpTools).GetMethods().Single(m => m.GetCustomAttribute<McpServerToolAttribute>()?.Name == name);
        inner = DeclaredToolMetadata.Create(name, method, _ => target, out _, release);
    }
    internal static IEnumerable<McpServerTool> Create(string release)
    {
        yield return new OfflineHelpTool("SearchOfflineHelp", release);
    }
    public override Tool ProtocolTool => inner.ProtocolTool;
    public override IReadOnlyList<object> Metadata => inner.Metadata;
    // The declared tool method has no CancellationToken parameter; the request's token reaches the search through the target.
    public override async ValueTask<CallToolResult> InvokeAsync(RequestContext<CallToolRequestParams> request,
        CancellationToken cancellationToken = default)
    {
        target.Cancellation.Value = cancellationToken;
        return await inner.InvokeAsync(request, cancellationToken).ConfigureAwait(false);
    }
}
