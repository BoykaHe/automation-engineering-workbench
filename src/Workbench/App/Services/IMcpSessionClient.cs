using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using TiaOpenness.Gui.Localization;

namespace TiaOpenness.Gui.Services;

public sealed record OperatorHost(int Pid, long StartTicks, string ReleaseKey, string PipeName, string RegistrationPath)
{
    public string? Transport { get; init; }
}
public sealed record OperatorSession(OperatorHost Host, string SessionKey, JsonObject State)
{
    public string ClientIdentity => SessionKey[..8] + " · " + TiaMcp.Versioning.TiaVersionCatalog.Get(Host.ReleaseKey).Label(Loc.Current.IsChinese)
        + " · " + ((string?)State["participants"]?["mcpClient"] ?? "MCP")
        + (Host.Transport is { Length: > 0 } transport ? " (" + transport + ")" : "");
    public string Summary => ClientIdentity + " " + Loc.Current["Session.Unverified"];
    public string WorkerState => ((string?)State["worker"]?["state"])?.ToUpperInvariant() ?? "—";
    public string ProjectAndParticipants => ((string?)State["binding"]?["projectFile"] is { Length: > 0 } file ? file : Loc.Current["ProcessPicker.NoProject"])
        + ((int?)State["participants"]?["workbench"] is int count ? " · " + Loc.Current.T("Overlay.Panels", count) : "");
    public string DisplayName => SessionKey[..8] + " · " + ((string?)State["participants"]?["mcpClient"] ?? "MCP") + " (unverified)";
}

internal sealed class SessionTransportLostEventArgs : EventArgs { }

public interface IMcpSessionClient : IAsyncDisposable
{
    public string? SessionKey { get; }
    public string? Transport => null;
    public JsonObject? State { get; }
    /// <summary>The session runs in a host this Workbench started for itself; false for an AI client's session the panel joined.</summary>
    public bool OwnsSession => false;
    public JsonObject? ToolSchema(string tool);
    public event EventHandler<JsonObject>? StateChanged;
    public event EventHandler? Detached;
    public Task<IReadOnlyList<OperatorSession>> DiscoverAsync(string releaseKey, CancellationToken token = default);
    public Task AttachAsync(OperatorSession session, CancellationToken token = default);
    public Task CreateAsync(string releaseKey, CancellationToken token = default);
    public Task DetachAsync();
    public void CancelPending();
    public Task<JsonObject> CallAsync(string tool, IReadOnlyDictionary<string, object?> arguments, CancellationToken token = default);
}
