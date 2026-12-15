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
    public async Task LoadDevicesAsync(string projectName)
    {
        var sameProject = Client.TrackProject();
        var devices = await Client.ListDevicesAsync();
        sameProject();
        EmptyDeviceList = devices.Count == 0;
        Devices.Clear();
        foreach (var device in devices) Devices.Add(device);

        DeviceTree.Clear();
        foreach (var node in DeviceNode.Build(devices, projectName)) DeviceTree.Add(node);
        Raise(nameof(ProjectDevices));

        _activity.AppendLocalized("Log.DeviceCount", devices.Count);

        // Pick a device and load its blocks as one awaited step. Letting the property setter
        // start that load meant a fire-and-forget task racing the rest of this method, and on a
        // real project - where reading blocks takes seconds - it looked like nothing had loaded
        // until Reload was pressed.
        _suppressDeviceLoad = true;
        try
        {
            SelectedDevice = Devices.FirstOrDefault(d => d.Category == "Plc") ?? Devices.FirstOrDefault();
        }
        finally
        {
            _suppressDeviceLoad = false;
        }

        if (SelectedDevice is not null) await RefreshBlocksAsync();
    }

    private Task RefreshBlocksAsync()
    {
        _loadDeviceWhenIdle = false;
        return _blockLoad = ReadBlocksAsync();
    }

    private async Task ReadBlocksAsync()
    {
        if (SelectedDevice is null) return;

        var device = SelectedDevice;
        var deviceId = device.Id ?? "";
        var sameProject = Client.TrackProject();
        if (SelectedDevice.Category == "Hmi")
        {
            int generation = ++_readGeneration;
            Document = ProjectDocument.Hmi;
            await _activity.Guarded("Project.HmiScreens", async () =>
            {
                var screens = await Client.ListScreensAsync(deviceId);
                if (generation != _readGeneration) return;
                sameProject();
                Screens = screens ?? []; HmiScreens = screens?.Count; Raise(nameof(Screens)); Raise(nameof(HmiScreens));
                var counts = await Client.HmiCountsAsync(device);
                if (generation != _readGeneration) return;
                sameProject();
                (HmiTags, HmiAlarms) = counts; Raise(nameof(HmiTags)); Raise(nameof(HmiAlarms));
            });
            return;
        }
        int request = ++_readGeneration;
        LoadedDeviceId = null;
        await _activity.Guarded("Status.ReadingBlocks", async () =>
        {
            var blocks = await Client.ListBlocksAsync(deviceId);
            if (request != _readGeneration) return;
            sameProject();
            string? focusedPath = FocusedBlock?.Path;
            foreach (var row in Blocks) row.PropertyChanged -= OnRowChanged;
            Blocks.Clear();
            foreach (var block in blocks)
            {
                var row = new BlockRow(block);
                row.PropertyChanged += OnRowChanged;
                Blocks.Add(row);
            }
            FocusedBlock = focusedPath == null ? null : Blocks.FirstOrDefault(row => row.Path == focusedPath);
            LoadedDeviceId = deviceId;
            RebuildTree();
            _activity.SetStatus("Status.BlocksIn", kind: null, blocks.Count, deviceId);
            var units = await Client.ListUnitsAsync(deviceId);
            if (request != _readGeneration) return;
            sameProject();
            _units = units; FilterUnits();
        }, deviceId);
    }
}
