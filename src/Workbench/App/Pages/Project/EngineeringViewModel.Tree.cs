using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Data;
using TiaOpenness.Contracts.Models;
using TiaOpenness.Gui.Common;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Services;

namespace TiaOpenness.Gui.ViewModels;

public sealed partial class EngineeringViewModel
{
    private bool FilterBlock(object item)
    {
        if (BlockFilter.Length == 0) return true;
        return item is BlockRow row
               && (Matches(row.Path) || Matches(row.Name) || Matches(row.Subtitle) || Matches(SelectedDevice?.Name) || Matches(SelectedDevice?.DisplayName));
    }

    /// <summary>
    /// Rebuilds the tree from whatever the filter is showing, so a filtered tree contains the
    /// matching blocks and the folders that lead to them, and nothing else.
    /// </summary>
    private bool Matches(string? value) => value?.Contains(BlockFilter, StringComparison.OrdinalIgnoreCase) == true;

    private void FilterUnits()
    {
        if (_activeNode == null) return;
        bool all = BlockFilter.Length == 0 || Matches(_activeNode.Name) || Matches(_activeNode.Label);
        var visible = all ? _units : _units.Where(unit => Matches(unit.Name) || Matches(unit.NamespacePreset) || unit.Blocks.Any(Matches)).ToArray();
        _activeNode.ShowUnits(visible);
        if (visible.Count > 0) _activeNode.MatchesFilter = true;
    }

    private void RebuildTree()
    {
        BlockTree.Clear();
        foreach (var group in BlockNode.Build(BlocksView.Cast<BlockRow>()).SelectMany(node => node.ExplorerGroups())) BlockTree.Add(group);
        if (_activeNode != null)
        {
            _activeNode.HasSafetyBlocks = Blocks.Any(row => row.Language.StartsWith("F-", StringComparison.OrdinalIgnoreCase));
            _activeNode.ShowBlocks(BlockTree);
        }
        foreach (var device in ProjectDevices.SelectMany(node => node.DeviceNodes()))
            device.MatchesFilter = BlockFilter.Length == 0 || Matches(device.Name) || Matches(device.Label) || device.IsActive && BlockTree.Count > 0;
        FilterUnits();
        Raise(nameof(HasBlocks));
        Raise(nameof(EmptyBlockList));
    }

    private static IEnumerable<CompileMessage> Flatten(IEnumerable<CompileMessage> messages)
    {
        foreach (var message in messages)
        {
            yield return message;
            if (message.Children is null) continue;
            foreach (var child in Flatten(message.Children)) yield return child;
        }
    }
}
