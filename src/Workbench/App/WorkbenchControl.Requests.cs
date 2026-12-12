using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using TiaOpenness.Gui.ControlChannel;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Services;
using TiaOpenness.Gui.ViewModels;
using TiaMcp.Core.Protocol.Locations;
using TiaMcp.Core.Protocol;

namespace TiaOpenness.Gui;

public partial class MainWindow
{
    internal WorkbenchControlResponse ApplyControl(WorkbenchControlRequest request)
    {
        if (_controlClosing) return ControlResponse.Refuse(request, "workbench-closing");
        if (request.Operation is WorkbenchControlOperation.ReadState or WorkbenchControlOperation.ReadSelection)
            return ControlResponse.Done(request, ControlSurface.Snapshot.Read(request.Arguments));
        if (ControlBlocker() is { } blocker) return ControlResponse.Refuse(request, blocker.Condition);
        _applyingControl = true;
        try { return ApplyControlChange(request); }
        finally { _applyingControl = false; }
    }

    private WorkbenchControlResponse ApplyControlChange(WorkbenchControlRequest request)
    {
        bool prefillChanged = false;
        WorkbenchControlResponse response;
        switch (request.Arguments)
        {
            case WorkbenchDisplayPageArguments page:
                if (!Enum.IsDefined(page.Page))
                    return ControlResponse.Refuse(request, "workbench-operation", WorkbenchControlError.InvalidArgument);
                if (page.Page == WorkbenchPage.VersionControl && !_model.VersionControlPageVisible)
                    return ControlResponse.Refuse(request, "vci-api-unavailable", WorkbenchControlError.UnsupportedCapability);
                if (page.Page is WorkbenchPage.Blocks or WorkbenchPage.VersionControl && !HasProject)
                    return MissingWorkbenchProject(request);
                var previous = ControlPage;
                Navigate(ShellPage(page.Page));
                response = ControlResponse.Done(request, new() { Page = page.Page, PreviousPage = previous });
                break;
            case WorkbenchDisplayBlockArguments block:
                response = LocateControlBlock(request, block.SoftwarePath, block.BlockPath);
                break;
            case WorkbenchDisplayLadderArguments ladder:
                if (ladder.RenderRequestId != null && ladder.Artifact == null)
                    return ControlResponse.Refuse(request, "render-artifact-missing", WorkbenchControlError.NotFound, "render-artifact");
                response = LocateControlBlock(request, ladder.SoftwarePath, ladder.BlockPath);
                if (response.Data != null)
                {
                    response.Data.Opened = ladder.Artifact != null;
                    response.Data.NextStep = ladder.Artifact == null ? "user-click-view-ladder" : null;
                }
                break;
            case WorkbenchDisplayAtlasArguments atlas:
                if (ControlProjectRefusal(request) is { } refusal) return refusal;
                if (atlas.RenderRequestId != null && atlas.Artifact == null)
                    return ControlResponse.Refuse(request, "render-artifact-missing", WorkbenchControlError.NotFound, "render-artifact");
                Navigate("Blocks");
                response = ControlResponse.Done(request, new() { Page = WorkbenchPage.Blocks,
                    Opened = atlas.Artifact != null, NextStep = atlas.Artifact == null ? "user-click-generate-atlas" : null });
                break;
            case WorkbenchDisplayCallArguments call:
                if (Approvals.Requests.Any(row => row.Id == call.RequestId && row.State == ApprovalState.Pending)
                    || Features.Journal.Calls.Any(row => row.RequestId == call.RequestId && row.Result == CallResult.Pending))
                    return ControlResponse.Refuse(request, "approval-pending");
                var matches = Features.Journal.Calls.Where(row => row.RequestId == call.RequestId).ToArray();
                if (matches.Length != 1) return ControlResponse.Refuse(request, "call-not-found",
                    matches.Length == 0 ? WorkbenchControlError.NotFound : WorkbenchControlError.TargetAmbiguous, "call");
                // Clear presentation filters, then open only the ordinary detail drawer.
                Features.CollaborationPage.ClearCallFilters(); Features.CollaborationPage.ReleaseOnly = false; Features.CollaborationPage.Search = "";
                if (!Features.CollaborationPage.FollowLatest) Features.CollaborationPage.ToggleFollow();
                Navigate("Calls");
                var target = Features.CollaborationPage.Calls.First(row => row.Record.JournalKey == matches[0].JournalKey);
                CallsContent.LocateControlCall(target);
                Features.CollaborationPage.OpenCall(target);
                // Navigate closes this exact modal on the next successful control navigation.
                // A drawer opened later by the operator has a different focus scope.
                _controlCallDrawer = _drawerFocus;
                response = ControlResponse.Done(request, new() { Page = WorkbenchPage.Calls, RequestId = call.RequestId,
                    Tool = matches[0].Tool, Result = matches[0].Result.ToString().ToLowerInvariant() });
                break;
            case WorkbenchPrefillArguments prefill:
                prefillChanged = prefill.Mode == WorkbenchPrefillMode.Set || _prefills.Contains(prefill.Form);
                response = ApplyControlPrefill(request, prefill);
                break;
            default: return ControlResponse.Refuse(request, "workbench-operation", WorkbenchControlError.InvalidArgument);
        }
        if (response.Status == WorkbenchControlStatus.Done)
        {
            CloseSessionPopover(false);
            ControlGuard.UiChanged();
            var age = new ControlActivityAge(ControlNow, ControlNow());
            if (prefillChanged) UpdateControlPrefill();
            var activity = LocalizedText.Key("Control.Activity", ControlTool(request.Operation), request.Origin.ClientName, age);
            // The paired form keeps its Escape and action shortcut while the activity is visible.
            ShowToast(new ToastNotice("ai-activity", ToastKind.Info, activity, default, null, "")
                { MayDisplaceSticky = true, KeepNewestSource = prefillChanged ? "ai-prefill" : null });
            if (DrawerOverlay.Visibility != Visibility.Visible && !OperationsContent.OptionsOpen) CurrentPageTitle.Focus();
            ControlSurface.Publish(CaptureControlSnapshot());
        }
        return response;
    }
    private WorkbenchControlResponse MissingWorkbenchProject(WorkbenchControlRequest request)
    {
        string? expected = request.Origin.BoundProjectFile;
        if (string.IsNullOrEmpty(expected)) return ControlResponse.Refuse(request, "workbench-no-project");
        var response = ControlResponse.Refuse(request, "workbench-project-not-selected", WorkbenchControlError.PreconditionFailed, "project");
        response.Refusal!.Expected = expected;
        response.Refusal.SelectedSessionKey = _model.Panel?.SessionKey;
        return response;
    }
    private WorkbenchControlResponse? ControlProjectRefusal(WorkbenchControlRequest request)
    {
        string? expected = request.Origin.BoundProjectFile;
        if (!HasProject) return MissingWorkbenchProject(request);
        try
        {
            if (expected != null && Path.IsPathFullyQualified(expected) && _controlProjectPath != null
                && string.Equals(Path.GetFullPath(expected), Path.GetFullPath(_controlProjectPath), StringComparison.OrdinalIgnoreCase)) return null;
        }
        catch (ArgumentException) /* swallow(ui): malformed cached project paths produce the identity refusal below */ { }
        var response = ControlResponse.Refuse(request, "workbench-project-mismatch", WorkbenchControlError.IdentityMismatch, "project");
        response.Refusal!.Expected = expected; response.Refusal.Actual = _controlProjectPath;
        return response;
    }
    private WorkbenchControlResponse? ResolveControlBlocks(WorkbenchControlRequest request, string software, string[] paths, out BlockRow[] rows)
    {
        rows = [];
        if (ControlProjectRefusal(request) is { } refusal) return refusal;
        var devices = _model.Engineering.Devices.Where(device => device.Id == software || device.Name == software || device.DisplayName == software).ToArray();
        if (devices.Length != 1) return ControlResponse.Refuse(request, "software-not-found",
            devices.Length == 0 ? WorkbenchControlError.NotFound : WorkbenchControlError.TargetAmbiguous, "software",
            devices.Select(device => device.Id).OfType<string>().Distinct().Take(16).ToArray());
        if (devices[0] != _model.Engineering.SelectedDevice || _model.Engineering.LoadedDeviceId != devices[0].Id)
            return ControlResponse.Refuse(request, "workbench-tree-not-loaded");
        var found = new List<BlockRow>();
        var byPath = _model.Engineering.Blocks.ToLookup(row => row.Path, StringComparer.Ordinal);
        foreach (string path in paths)
        {
            var matches = byPath[path].ToArray();
            if (matches.Length != 1) return ControlResponse.Refuse(request, "block-not-found",
                matches.Length == 0 ? WorkbenchControlError.NotFound : WorkbenchControlError.TargetAmbiguous, "block",
                matches.Select(row => row.Path).Distinct().Take(16).ToArray());
            found.Add(matches[0]);
        }
        rows = found.ToArray(); return null;
    }
    private WorkbenchControlResponse LocateControlBlock(WorkbenchControlRequest request, string software, string path)
    {
        if (ResolveControlBlocks(request, software, [path], out var rows) is { } refusal) return refusal;
        Navigate("Blocks");
        _model.Engineering.BlockFilter = "";
        BlocksContent.LocateControlBlock(rows[0]);
        return ControlResponse.Done(request, new() { Page = WorkbenchPage.Blocks, Device = ControlDevice,
            Block = ControlBlock(rows[0]), Focused = true });
    }
    private WorkbenchControlResponse ApplyControlPrefill(WorkbenchControlRequest request, WorkbenchPrefillArguments arguments)
    {
        if (!_prefills.CanChange(arguments.Form, request.Origin)) return ControlResponse.Refuse(request, "prefill-pending");
        if (arguments.Form is not (WorkbenchPrefillForm.InspectionRules or WorkbenchPrefillForm.ConnectProject) && !HasProject)
            return MissingWorkbenchProject(request);
        if (PrefillRegistry.Targets.Single(target => target.Form == arguments.Form).Executes == "mcp" && !_model.HasMcpPanel)
            return ControlResponse.Refuse(request, "shared-mcp-session-required");
        if (!PrefillRegistry.Valid(arguments)) return ControlResponse.Refuse(request, "prefill-field-invalid", WorkbenchControlError.InvalidArgument,
            PrefillRegistry.Targets.Single(target => target.Form == arguments.Form).Fields[0]);
        var engineering = _model.Engineering;
        BlockRow[] selection = [];
        if (arguments.Mode == WorkbenchPrefillMode.Set && arguments.Fields is WorkbenchBlockSelectionFields fields
            && ResolveControlBlocks(request, fields.SoftwarePath ?? "", fields.BlockPaths ?? [], out selection) is { } selectionRefusal)
            return selectionRefusal;
        if (arguments.Mode == WorkbenchPrefillMode.Clear)
        {
            if (_prefillRestore.Remove(arguments.Form, out var restore)) restore();
        }
        else
        {
            if (!_prefillRestore.ContainsKey(arguments.Form))
            {
                string filter = engineering.BlockFilter, pattern = engineering.NamePattern;
                string projectPath = _model.Session.ProjectPath, output = engineering.OutputDirectory, imports = engineering.ImportPathsText;
                bool source = engineering.SourceFormat, overwrite = engineering.ImportOverwrite;
                _prefillRestore[arguments.Form] = arguments.Form switch
                {
                    WorkbenchPrefillForm.InspectionRules => () => engineering.NamePattern = pattern,
                    WorkbenchPrefillForm.BlockFilter => () => engineering.BlockFilter = filter,
                    WorkbenchPrefillForm.ConnectProject => () => _model.Session.ProjectPath = projectPath,
                    WorkbenchPrefillForm.ExportBlocks => () => { engineering.OutputDirectory = output; engineering.SourceFormat = source; },
                    WorkbenchPrefillForm.ImportBlocks => () => { engineering.ImportPathsText = imports; engineering.ImportOverwrite = overwrite; },
                    _ => CaptureControlSelection(),
                };
            }
            switch (arguments.Fields)
            {
                case WorkbenchInspectionRulesFields rules: engineering.NamePattern = rules.NamePattern ?? ""; break;
                case WorkbenchBlockFilterFields filter: engineering.BlockFilter = filter.Filter ?? ""; break;
                case WorkbenchConnectProjectFields connect: _model.Session.ProjectPath = connect.ProjectPath ?? ""; break;
                case WorkbenchExportBlocksFields export:
                    engineering.OutputDirectory = export.OutputDirectory ?? ""; engineering.SourceFormat = export.Format == "Source"; break;
                case WorkbenchImportBlocksFields import:
                    engineering.ImportPathsText = string.Join(Environment.NewLine, import.Paths ?? []); engineering.ImportOverwrite = import.Overwrite == true;
                    break;
                case WorkbenchBlockSelectionFields:
                    var selected = selection.ToHashSet();
                    foreach (var row in engineering.Blocks) row.Selected = selected.Contains(row);
                    break;
            }
        }
        _prefills.Set(arguments, request.Origin);
        Navigate(arguments.Form is WorkbenchPrefillForm.InspectionRules or WorkbenchPrefillForm.ConnectProject
            or WorkbenchPrefillForm.ExportBlocks or WorkbenchPrefillForm.ImportBlocks ? "Engineering" : "Blocks");
        if (arguments.Mode == WorkbenchPrefillMode.Set)
        {
            if (arguments.Form == WorkbenchPrefillForm.InspectionRules) OperationsContent.ShowControlInspectionRules();
            if (arguments.Form == WorkbenchPrefillForm.ConnectProject) OperationsContent.ShowProjectOptions();
            if (arguments.Form is WorkbenchPrefillForm.ExportBlocks or WorkbenchPrefillForm.ImportBlocks) OperationsContent.ShowTransferOptions();
            _controlOpenedOptions = OperationsContent.OptionsOpen;
        }
        return ControlResponse.Done(request, new() { Form = arguments.Form, Page = ControlPage,
            Applied = arguments.Mode == WorkbenchPrefillMode.Clear ? [] : PrefillRegistry.Targets.Single(target => target.Form == arguments.Form).Fields,
            AwaitingConfirmation = arguments.Mode == WorkbenchPrefillMode.Set });
    }
}
