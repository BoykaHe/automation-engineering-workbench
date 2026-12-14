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
    private async Task ExportAsync() => await _activity.Guarded("Status.Exporting", async () =>
    {
        var selected = Blocks.Where(b => b.Selected).Select(b => b.Path).ToList();
        var format = SourceFormat ? ExportFormat.Source : ExportFormat.SimaticMl;

        var result = StripVolatile && CanStripVolatile && _client is McpProjectClient host
            ? await host.ExportAsync(SelectedDevice!.Id ?? "", selected, OutputDirectory, format, System.Threading.CancellationToken.None, stripVolatile: true)
            : await _client.ExportBlocksAsync(SelectedDevice!.Id ?? "", selected, OutputDirectory, format);

        foreach (var item in result.Items.Where(i => !i.Succeeded))
        {
            _activity.AppendLocalized("Log.Failed", item.BlockPath, item.Error);
        }

        if (result.Failed > 0)
        {
            _activity.SetStatus("Status.ExportedFailed", ToastKind.Error,
                result.Succeeded, result.Requested, result.OutputDirectory, result.Failed);
        }
        else
        {
            _activity.SetStatus("Status.Exported", ToastKind.Success, result.Succeeded, result.Requested, result.OutputDirectory);
        }

        _activity.AppendStatus();
    });

    private async Task ImportAsync() => await _activity.Guarded("Status.Importing", async () =>
    {
        var files = string.IsNullOrWhiteSpace(ImportPathsText)
            ? _dialogs.OpenFiles(Loc.Current["Dialog.Import.Title"], Loc.Current["Dialog.Import.Filter"], multiselect: true)
            : ImportPathsText.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        if (files is null) return;

        var overwrite = !string.IsNullOrWhiteSpace(ImportPathsText) ? (ImportOverwrite ? DialogResult.Yes : DialogResult.No) : _dialogs.ShowMessage(
            Loc.Current["Dialog.Import.Text"], Loc.Current["Dialog.Import.Caption"],
            DialogButtons.YesNoCancel, DialogIcon.Question, new(ConfirmationAction.ImportBlocks));
        if (overwrite == DialogResult.Cancel) return;

        if (VerifyImport)
        {
            if (!CanVerifyImport || overwrite != DialogResult.Yes || FocusedBlock is not { } block || _client is not McpProjectClient host
                || files.Length != 1 || !string.Equals(System.IO.Path.GetExtension(files[0]), ".xml", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(Loc.Current["Project.ImportOneXml"]);
            var device = SelectedDevice!;
            var folder = _dialogs.OpenFolder(Loc.Current["Project.ImportEvidence"]);
            if (folder == null) return;
            bool approved = await host.ImportVerifiedAsync(device.Id ?? "", block.Path, files[0], folder,
                detail => FocusedBlock == block && SelectedDevice == device
                && _dialogs.ShowMessage(detail, Loc.Current["Project.VerifyImport"], DialogButtons.OKCancel, DialogIcon.Warning) == DialogResult.OK);
            if (approved)
            {
                _activity.SetStatus("Status.Imported", ToastKind.Success, 1, 1);
                _activity.AppendStatus(); await RefreshBlocksAsync();
            }
            return;
        }

        var batch = _client is McpProjectClient mcp ? await mcp.ImportAsync(SelectedDevice!.Id ?? "", files, overwrite == DialogResult.Yes)
            : ImportBatch.From(await _client.ImportBlocksAsync(SelectedDevice!.Id ?? "", files, overwrite == DialogResult.Yes));
        var result = batch.Result;

        // An unknown result is neither a failure nor a success, and a file the batch never sent is not a failure either.
        for (int i = 0; i < result.Items.Count; i++)
        {
            var item = result.Items[i];
            if (batch.Outcomes[i] == ItemOutcome.Unknown) _activity.AppendLocalized("Log.Unknown", item.FilePath, item.Error);
            else if (batch.Outcomes[i] == ItemOutcome.NotRun) _activity.AppendLocalized("Log.NotRun", item.FilePath, item.Error);
            else if (batch.Outcomes[i] == ItemOutcome.Failed) _activity.AppendLocalized("Log.Failed", item.FilePath, item.Error);
        }

        if (batch.Unknown > 0)
            _activity.SetStatus("Status.ImportedUnknown", result.Failed > 0 ? ToastKind.Error : ToastKind.Warning, result.Succeeded, result.Requested,
                batch.Unknown);
        else
            _activity.SetStatus("Status.Imported", result.Succeeded < result.Requested ? ToastKind.Error : ToastKind.Success, result.Succeeded,
                result.Requested);
        _activity.AppendStatus();
        await RefreshBlocksAsync();
    });

    private async Task CompileAsync() => await _activity.Guarded("Status.Compiling", async () =>
    {
        var result = await _client.CompileAsync(SelectedDevice!.Id ?? "");
        PresentCompileResult(result);
        await RefreshBlocksAsync();
    });

    private void PresentCompileResult(CompileResult result)
    {
        LastCompile = result;

        foreach (var message in Flatten(result.Messages).Where(m => m.Severity != CompileSeverity.Information))
        {
            _activity
                .AppendDiagnostic(message.Target ?? "", message.Description ?? "", message.Severity == CompileSeverity.Error ? WorkbenchActivity.Severity.Error
                    : WorkbenchActivity.Severity.Warning);
        }

        _activity.SetStatus("Status.CompileResult", result.ErrorCount > 0 || result.State == "Error" ? ToastKind.Error
            : result.WarningCount > 0 || result.State == "Warning" ? ToastKind.Warning : ToastKind.Success,
            result.State, result.ErrorCount, result.WarningCount,
            result.Duration.TotalSeconds.ToString("F1", CultureInfo.CurrentCulture));

        _activity.AppendStatus();
    }

    private async Task InspectAsync() => await _activity.Guarded("Status.Inspecting", async () =>
    {
        var report = await _client.InspectAsync(SelectedDevice!.Id ?? "",
            string.IsNullOrWhiteSpace(NamePattern) ? null : NamePattern);
        _activity.AppendLocalized("Log.InspectionHeader", report.DeviceId);
        foreach (var group in report.Findings.GroupBy(f => f.RuleId).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            _activity.AppendRule(group.Key ?? "", group.Count());
            foreach (var finding in group) _activity.Append($"    [{finding.Severity}] {finding.Target}: {finding.Message}");
        }

        var severity = report.Findings.Any(f => f.Severity == Contracts.Models.CheckStatus.Fail) ? ToastKind.Error
            : report.Findings.Any(f => f.Severity == Contracts.Models.CheckStatus.Warn) ? ToastKind.Warning : ToastKind.Success;
        _activity.SetStatus("Status.InspectResult", severity, report.Findings.Count, report.BlocksScanned);
        _activity.AppendStatus();
    });

    private async Task SaveAsync() => await _activity.Guarded("Status.SavingProject", async () =>
    {
        if (_dialogs.ShowMessage(
                Loc.Current["Dialog.Save.Text"], Loc.Current["Dialog.Save.Caption"],
                DialogButtons.OKCancel, DialogIcon.Warning, new(ConfirmationAction.SaveProject)) != DialogResult.OK)
        {
            return;
        }

        await _client.SaveProjectAsync();
        _activity.SetStatus("Status.ProjectSaved", ToastKind.Success);
        _activity.AppendStatus();
    });
}
