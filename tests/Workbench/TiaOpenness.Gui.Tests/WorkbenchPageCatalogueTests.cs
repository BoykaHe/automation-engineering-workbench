using System;
using System.Linq;
using System.Windows.Input;
using System.Xml.Linq;
using TiaMcp.Core.Protocol;
using Xunit;

namespace TiaOpenness.Gui.Tests;

/// <summary>The typed page catalogue against the rail and shortcuts in MainWindow.xaml and the control pipe's page enum.</summary>
public sealed class WorkbenchPageCatalogueTests
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static XElement MainWindowMarkup()
        => XElement.Parse(SourceScan.Markup.Single(file => file.Name.EndsWith(".MainWindow.xaml", StringComparison.Ordinal)).Text);

    private static string? Attr(XElement element, XName name) => (string?)element.Attribute(name);

    private static bool IsNavigate(XElement element)
        => Attr(element, "Command") == "{x:Static ux:WorkbenchCommands.Navigate}";

    [Fact]
    public void Catalogue_holds_at_most_eight_flat_pages_in_rail_order()
    {
        var pages = WorkbenchPages.All;
        // ui.md NAV-01: top-level pages are flat and at most eight; Settings is the fixed bottom entry outside the count (ADR 0057, ADR 0061).
        Assert.InRange(pages.Count(page => page.Id != "Settings"), 1, 8);
        Assert.Equal("Settings", pages[^1].Id);
        Assert.Equal(Key.OemComma, pages[^1].Shortcut);
        Assert.Equal(Enumerable.Range(1, pages.Count), pages.Select(page => page.RailOrder));
        Assert.Equal(pages.Count, pages.Select(page => page.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(pages.Count, pages.Select(page => page.RailName).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(pages.Count, pages.Select(page => page.Shortcut).Distinct().Count());
        var views = pages.SelectMany(page => page.Views.Select(view => view.Id)).Concat(pages.SelectMany(page => page.Aliases)).ToArray();
        Assert.Equal(views.Length, views.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(["Engineering", "Agent", "Mcp", "Environment", "Audit", "Log", "Libraries", "Settings"],
            pages.Select(page => page.Id));
    }

    [Fact]
    public void Every_catalogue_page_has_exactly_one_rail_button_with_its_accelerator()
    {
        var pages = WorkbenchPages.All;
        var rail = MainWindowMarkup().Descendants().Where(element => element.Name.LocalName == "RadioButton"
            && Attr(element, "GroupName") == "Pages").ToArray();
        Assert.Equal(pages.Count, rail.Length);
        foreach (var page in pages)
        {
            var button = Assert.Single(rail, element => Attr(element, Xaml + "Name") == page.RailName);
            Assert.Equal(page.Id, Attr(button, "Tag"));
            Assert.Equal(page.Id, Attr(button, "CommandParameter"));
            Assert.True(IsNavigate(button), page.RailName + " does not navigate.");
            Assert.Equal(page.AcceleratorKey, Attr(button, "AutomationProperties.AcceleratorKey"));
            Assert.Equal(page.RailOrder.ToString(System.Globalization.CultureInfo.InvariantCulture),
                Attr(button, "AutomationProperties.PositionInSet"));
            Assert.Equal(pages.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
                Attr(button, "AutomationProperties.SizeOfSet"));
        }
    }

    [Fact]
    public void Every_catalogue_page_has_exactly_one_key_binding_equal_to_its_shortcut()
    {
        var pages = WorkbenchPages.All;
        var bindings = MainWindowMarkup().Descendants().Where(element => element.Name.LocalName == "KeyBinding" && IsNavigate(element)).ToArray();
        Assert.Equal(pages.Count, bindings.Length);
        foreach (var page in pages)
        {
            var binding = Assert.Single(bindings, element => Attr(element, "CommandParameter") == page.Id);
            Assert.Equal(page.Shortcut.ToString(), Attr(binding, "Key"));
            Assert.Equal("Control", Attr(binding, "Modifiers"));
        }
        Assert.Equal("Ctrl+1", WorkbenchPages.All[0].AcceleratorKey);
        // ADR 0061: without the AI clients page the pages after MCP moved up by one.
        Assert.Equal(["Ctrl+4", "Ctrl+5", "Ctrl+6", "Ctrl+7"], new[] { "Environment", "Audit", "Log", "Libraries" }
            .Select(id => WorkbenchPages.All.Single(page => page.Id == id).AcceleratorKey));
        Assert.Equal("Ctrl+,", WorkbenchPages.All.Single(page => page.Id == "Settings").AcceleratorKey);
    }

    [Fact]
    public void Modals_suppress_every_catalogue_shortcut_and_the_same_keys_as_before()
    {
        foreach (var page in WorkbenchPages.All) Assert.True(MainWindow.SuppressedInModal(page.Shortcut), page.Id);
        Key[] expected = [Key.O, Key.S, Key.B, Key.K, Key.OemComma, Key.D1, Key.D2, Key.D3, Key.D4, Key.D5, Key.D6, Key.D7];
        var suppressed = Enum.GetValues<Key>().Where(MainWindow.SuppressedInModal).Distinct().ToArray();
        Assert.Equal(expected.Order(), suppressed.Order());
    }

    [Fact]
    public void Views_light_the_same_rail_button_as_before_the_catalogue()
    {
        Assert.Equal("RailEngineering", WorkbenchPages.ForView("VersionControl")!.RailName);
        Assert.Equal("RailAgent", WorkbenchPages.ForView("Calls")!.RailName);
        Assert.Equal("RailAgent", WorkbenchPages.ForView("Approvals")!.RailName);
        Assert.Equal("SettingsButton", WorkbenchPages.ForView("Settings")!.RailName);
        foreach (var view in new[] { "Engineering", "Mcp", "Environment", "Audit", "Log", "Libraries" })
            Assert.Equal("Rail" + view, WorkbenchPages.ForView(view)!.RailName);
        var all = WorkbenchPages.All.SelectMany(page => page.Views).Select(view => view.Id).ToArray();
        Assert.Equal(10, all.Length);
        Assert.Null(WorkbenchPages.ForView("Agent"));
        Assert.Null(WorkbenchPages.ForView("Blocks"));
        Assert.Null(WorkbenchPages.ForView("Unknown"));
    }

    [Fact]
    public void Protocol_mapping_is_total_and_round_trips_for_every_workbench_page()
    {
        foreach (var protocol in Enum.GetValues<WorkbenchPage>())
        {
            string id = WorkbenchPages.FromProtocol(protocol);
            Assert.NotNull(WorkbenchPages.View(WorkbenchPages.ResolveAlias(id)));
            Assert.Equal(protocol, WorkbenchPages.ToProtocol(id));
        }
        // Wire names stay as before the catalogue: Overview is the shell's Engineering page, the rest keep their enum names.
        Assert.Equal("Engineering", WorkbenchPages.FromProtocol(WorkbenchPage.Overview));
        foreach (var protocol in Enum.GetValues<WorkbenchPage>().Where(page => page != WorkbenchPage.Overview))
            Assert.Equal(protocol.ToString(), WorkbenchPages.FromProtocol(protocol));
        Assert.Null(WorkbenchPages.ToProtocol("Mcp"));
        Assert.Null(WorkbenchPages.ToProtocol("Approvals"));
        Assert.Null(WorkbenchPages.ToProtocol("Libraries"));
        Assert.DoesNotContain("Libraries", Enum.GetNames<WorkbenchPage>());
        Assert.Equal("Engineering", WorkbenchPages.ResolveAlias("Blocks"));
        Assert.Throws<ArgumentOutOfRangeException>(() => WorkbenchPages.FromProtocol((WorkbenchPage)99));
    }

    [Fact]
    public void Offline_demo_views_and_titles_match_the_shell()
    {
        string[] offline = ["Calls", "Environment", "Audit", "Log", "Libraries"];
        var views = WorkbenchPages.All.SelectMany(page => page.Views).ToArray();
        Assert.Equal(offline.Order(StringComparer.Ordinal),
            views.Where(view => view.AvailableOffline).Select(view => view.Id).Order(StringComparer.Ordinal));
        foreach (var (view, title) in new[] { ("Engineering", "Shell.Engineering"), ("VersionControl", "Shell.Engineering"),
            ("Approvals", "Shell.Approvals"), ("Calls", "Shell.Approvals"), ("Mcp", "Desktop.Configuration"),
            ("Environment", "Shell.Environment"), ("Audit", "Shell.Audit"), ("Log", "Shell.Logs"), ("Libraries", "Shell.Libraries") })
            Assert.Equal(title, WorkbenchPages.ForView(view)!.TitleKey);
        foreach (var page in WorkbenchPages.All)
            Assert.Contains(Localization.Strings.Catalogue, entry => entry.Key == page.TitleKey);
    }
}
