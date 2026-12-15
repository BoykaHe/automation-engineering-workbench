using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using TiaMcp.Core.Protocol;

namespace TiaOpenness.Gui;

/// <summary>A view the shell can show; several views can share one rail page.</summary>
internal sealed record WorkbenchViewInfo(string Id, bool AvailableOffline = false);

/// <summary>
/// One top-level page (ui.md NAV-01): its rail button, Ctrl shortcut, breadcrumb title and the views it lights.
/// The XAML rail button and KeyBinding stay in <c>MainWindow.xaml</c>; tests hold them equal to this row.
/// </summary>
internal sealed record WorkbenchPageInfo(string Id, int RailOrder, string RailName, Key Shortcut, string TitleKey,
    IReadOnlyList<WorkbenchViewInfo> Views, IReadOnlyList<string> Aliases)
{
    /// <summary>The text of <c>AutomationProperties.AcceleratorKey</c>, for example <c>Ctrl+1</c> or <c>Ctrl+,</c>.</summary>
    public string AcceleratorKey => "Ctrl+" + Shortcut switch
    {
        >= Key.D0 and <= Key.D9 => ((int)(Shortcut - Key.D0)).ToString(System.Globalization.CultureInfo.InvariantCulture),
        Key.OemComma => ",",
        _ => Shortcut.ToString(),
    };
}

/// <summary>
/// The workbench page catalogue: the seven top-level pages and Settings, in rail order. Settings is the fixed bottom entry outside
/// the NAV-01 count; Libraries has no control-pipe page (ADR 0057, ADR 0061).
/// </summary>
internal static class WorkbenchPages
{
    internal const string Agent = "Agent";

    /// <summary>Rail order. Ids are the shell's navigation strings and must stay byte-identical.</summary>
    public static IReadOnlyList<WorkbenchPageInfo> All { get; } =
    [
        new("Engineering", 1, "RailEngineering", Key.D1, "Shell.Engineering",
            [new("Engineering"), new("VersionControl")], ["Blocks"]),
        new(Agent, 2, "RailAgent", Key.D2, "Shell.Approvals", [new("Approvals"), new("Calls", AvailableOffline: true)], []),
        new("Mcp", 3, "RailMcp", Key.D3, "Desktop.Configuration", [new("Mcp")], []),
        new("Environment", 4, "RailEnvironment", Key.D4, "Shell.Environment", [new("Environment", AvailableOffline: true)], []),
        new("Audit", 5, "RailAudit", Key.D5, "Shell.Audit", [new("Audit", AvailableOffline: true)], []),
        new("Log", 6, "RailLog", Key.D6, "Shell.Logs", [new("Log", AvailableOffline: true)], []),
        new("Libraries", 7, "RailLibraries", Key.D7, "Shell.Libraries", [new("Libraries", AvailableOffline: true)], []),
        new("Settings", 8, "SettingsButton", Key.OemComma, "Shell.Settings", [new("Settings")], []),
    ];

    // The control pipe's closed WorkbenchPage enum (wire format) against shell ids. Blocks is the protocol alias of Engineering.
    private static readonly (WorkbenchPage Protocol, string Id)[] ProtocolIds =
    [
        (WorkbenchPage.Overview, "Engineering"), (WorkbenchPage.Blocks, "Blocks"), (WorkbenchPage.VersionControl, "VersionControl"),
        (WorkbenchPage.Calls, "Calls"), (WorkbenchPage.Audit, "Audit"), (WorkbenchPage.Environment, "Environment"),
        (WorkbenchPage.Log, "Log"),
    ];

    /// <summary>The page whose rail button lights for a view id, or <c>null</c> for an unknown id.</summary>
    public static WorkbenchPageInfo? ForView(string view) => All.FirstOrDefault(page => page.Views.Any(item => item.Id == view));

    public static WorkbenchViewInfo? View(string view) => All.SelectMany(page => page.Views).FirstOrDefault(item => item.Id == view);

    /// <summary>Resolves an alias such as <c>Blocks</c> to its page's first view; other ids are returned unchanged.</summary>
    public static string ResolveAlias(string id) => All.FirstOrDefault(page => page.Aliases.Contains(id))?.Views[0].Id ?? id;

    /// <summary>Catalogue id → control pipe page; <c>null</c> when the view has no protocol page.</summary>
    public static WorkbenchPage? ToProtocol(string id)
    {
        foreach (var (protocol, mapped) in ProtocolIds)
            if (mapped == id) return protocol;
        return null;
    }

    /// <summary>Control pipe page → catalogue id (a view or an alias).</summary>
    public static string FromProtocol(WorkbenchPage page)
    {
        foreach (var (protocol, id) in ProtocolIds)
            if (protocol == page) return id;
        throw new ArgumentOutOfRangeException(nameof(page), page, "The workbench page has no catalogue entry.");
    }
}
