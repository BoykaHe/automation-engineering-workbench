using System;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using TiaOpenness.Gui.Common;
using TiaOpenness.Gui.Controls;
using TiaOpenness.Gui.Services;
using TiaOpenness.Gui.Services.Stubs;
using TiaOpenness.Gui.ViewModels;
using Xunit;

namespace TiaOpenness.Gui.Tests;

/// <summary>Rows of rebuilt lists under a screen reader, which makes WPF keep an automation peer for each row (WPF-PEER-1).</summary>
[Collection(WpfCollection.Name)]
public sealed class ListRowTests(WpfContext wpf)
{
    /// <summary>Counts the hash lookups of its row and runs an action at each.</summary>
    private sealed class Probe
    {
        internal Action? Lookup;
        public override bool Equals(object? other) => other is Probe;
        public override int GetHashCode() { Lookup?.Invoke(); return 1; }
    }

    private sealed record ProbeRow(Probe Probe) : ListRow;

    private static AutomationPeer[] Peers(ListBox list) =>
        UIElementAutomationPeer.CreatePeerForElement(list).GetChildren()?.OfType<ListBoxItemAutomationPeer>().ToArray() ?? [];

    // Not inlined, so that nothing but WPF refers to the rows afterwards.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ShowRowsWithPeers(ListBox list)
    {
        list.ItemsSource = new[] { new ProbeRow(new()) };
        WpfContext.Settle(list);
        Assert.Single(Peers(list));
        list.SelectedIndex = 0;
        list.SelectedIndex = -1;
    }

    [Fact]
    public void A_replaced_row_that_is_collected_during_any_lookup_does_not_stop_the_selection() => wpf.Run(() =>
    {
        // With rows equal by content, WPF finds the peer of the replaced row and fails between two lookups: KeyNotFoundException.
        for (int at = 1; at <= 16; at++)
        {
            var list = new ListBox();
            var window = new Window { Content = list, Width = 300, Height = 200 };
            WpfContext.ShowWindow(window);
            try
            {
                ShowRowsWithPeers(list);
                int lookups = 0, collectAt = at;
                var probe = new Probe();
                list.ItemsSource = new[] { new ProbeRow(probe) };
                WpfContext.Settle(list);
                probe.Lookup = () =>
                {
                    if (++lookups != collectAt) return;
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                };
                list.SelectedIndex = 0;
                WpfContext.Settle(list);
                probe.Lookup = null;
                Assert.True(lookups > 0);
                Assert.True(((ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0)).IsSelected);
            }
            finally { window.Close(); }
        }
    });

    [Fact]
    public void Rows_with_the_same_content_are_different_rows()
    {
        var check = new EnvironmentCheck("port", CheckStatus.Pass, default, default, default, default);
        var entry = new AuditEvent(1, DateTimeOffset.UnixEpoch, AuditEventType.End, "SaveProject", "succeeded", "abc");
        var unit = new SoftwareUnitInfo("Unit", "", ["Main"]);
        Func<ListRow>[] rows =
        [
            () => new EnvironmentRow(check), () => new AuditRow(entry, false), () => new ResultPresentation.LogRow("20:45:00", "Saved"),
            () => new McpProjectClient.Receipt("SaveProject", "result", "{}"), () => new BlockMemberRow("Input", "Start", "Bool", ""),
            () => new GenerationDifferenceRow("text", []), () => new GenerationStepRow("1", "plc", "Main", "ImportPlcBlock"),
            () => unit.Children.Single(),
        ];
        foreach (var row in rows)
        {
            var one = row();
            Assert.Equal(one, one);
            Assert.NotEqual(one, row());
            Assert.Equal(one.ToString(), row().ToString());
        }
    }

    [Fact]
    public void Repeated_checks_bring_new_rows_and_keep_the_selected_check_selected_in_its_list() => wpf.Run(() =>
    {
        var environment = new FeaturePageFixtures.Environment();
        var window = new MainWindow(FakeProjectClient.Model(new FakeDialogService()), false);
        try
        {
            window.ConfigureFeaturePages(new FeaturePageFixtures.Journal(), new FeaturePageFixtures.Audit(), environment);
            window.Navigate("Environment");
            WpfContext.ShowWindow(window);
            var page = window.Features.CheckPage;
            var view = window.EnvironmentContent;
            foreach (var (id, list) in new (string, ListBox)[] { ("port", view.PassedList), ("firewall", view.CheckList) })
            {
                page.SelectedEnvironment = page.EnvironmentRows.Single(row => row.Check.Id == id);
                for (int round = 0; round < 2; round++)
                {
                    WpfContext.Settle(window);
                    Assert.Equal(list.Items.Count, Peers(list).Length);
                    Assert.Same(page.SelectedEnvironment, list.SelectedItem);
                    Assert.Equal(id, page.SelectedEnvironment!.Check.Id);
                    Assert.True(((ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(list.SelectedItem)).IsSelected);
                    var before = list.Items.Cast<EnvironmentRow>().ToArray();
                    environment.Replace(environment.Groups.ToArray());
                    WpfContext.Settle(window);
                    Assert.Equal(before.Select(row => row.Check), list.Items.Cast<EnvironmentRow>().Select(row => row.Check));
                    Assert.Empty(before.Intersect(list.Items.Cast<EnvironmentRow>()));
                }
            }
        }
        finally { window.Close(); }
    });
}
