using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using TiaOpenness.Contracts.Models;
using TiaOpenness.Gui.Common;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Services;

namespace TiaOpenness.Gui.ViewModels;

/// <summary>A component library was published from the Project page; the Libraries page refreshes on it.</summary>
public sealed class ComponentLibraryChangedEventArgs(string packageId, string version) : EventArgs
{
    public string PackageId { get; } = packageId;
    public string Version { get; } = version;
}

public sealed partial class EngineeringViewModel
{
    private AsyncCommand? _saveToLibrary;

    /// <summary>"存入外挂库": stage the FB/FC with its closure, preview and review the package, publish with the plan hash.</summary>
    public AsyncCommand SaveToLibrary
    {
        get
        {
            if (_saveToLibrary != null) return _saveToLibrary;
            _saveToLibrary = new AsyncCommand(SaveToLibraryAsync, () => !_activity.Busy && SaveToLibraryBlocker == null);
            // Selection, focus and device changes decide availability; busy changes reach the command through OnActivityChanged.
            PropertyChanged += OnLibraryInputChanged;
            return _saveToLibrary;
        }
    }

    public event EventHandler<ComponentLibraryChangedEventArgs>? ComponentLibraryChanged;

    /// <summary>Parent of the staging directories; null uses the reports folder of the data root.</summary>
    internal string? LibraryStagingRoot { get; set; }

    /// <summary>The ticked blocks, or the focused block when nothing is ticked.</summary>
    internal IReadOnlyList<BlockRow> LibrarySelection
    {
        get
        {
            var ticked = Blocks.Where(row => row.Selected).ToArray();
            return ticked.Length != 0 ? ticked : FocusedBlock is { } focused ? [focused] : [];
        }
    }

    // Why the command is unavailable, in the current language; null when it can run.
    private string? SaveToLibraryBlocker
    {
        get
        {
            if (_client is not McpProjectClient { CanSaveToLibrary: true }) return Loc.Current["Project.LibraryNeedsSession"];
            if (SelectedDevice?.Category != "Plc") return Loc.Current["Project.LibraryNeedsPlc"];
            var other = LibrarySelection.Where(row => row.Info.Kind is not (BlockKind.FB or BlockKind.FC)).ToArray();
            if (LibrarySelection.Count != 0 && other.Length == 0) return null;
            // Ticked rows the block filter hides still count, as for Export; name them so the operator can find them.
            var hidden = other.Where(row => row.Selected && !FilterBlock(row)).Select(row => row.Name).ToArray();
            return hidden.Length != 0 ? Loc.Current.T("Project.LibraryHiddenSelection", string.Join(", ", hidden))
                : Loc.Current["Project.LibraryNeedsFbFc"];
        }
    }

    /// <summary>The tooltip: what the command does, or why it is unavailable (NAV-05).</summary>
    public string SaveToLibraryHint => SaveToLibraryBlocker ?? Loc.Current["Project.SaveToLibraryHelp"];

    private void OnLibraryInputChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(FocusedBlock) or nameof(SelectionSummary) or nameof(SelectedDevice) or nameof(HasBlocks)
            or nameof(BlockFilter))) return;
        Raise(nameof(SaveToLibraryHint));
        _saveToLibrary?.RaiseCanExecuteChanged();
    }

    internal static string DefaultLibraryPackageId(string block)
    {
        string id = Regex.Replace(block, "[^A-Za-z0-9_.-]", "_").ToLowerInvariant();
        return "components." + (id.Length == 0 || !char.IsAsciiLetterOrDigit(id[0]) ? "x" + id : id);
    }

    private async Task SaveToLibraryAsync() => await _activity.Guarded("Project.SavingToLibrary", async () =>
    {
        if (SaveToLibraryBlocker is { } blocker) throw new InvalidOperationException(blocker);
        var host = (McpProjectClient)_client;
        var device = SelectedDevice!;
        var selection = LibrarySelection.ToArray();
        string staging = Path.Combine(LibraryStagingRoot ?? TiaMcp.Core.Protocol.Locations.DataLocations.Current.ReportsDirectory,
            "library-extract-" + Guid.NewGuid().ToString("N"));
        string exports = Path.Combine(staging, "exports");
        bool keep = true;
        try
        {
            var closure = await host.ExportLibraryClosureAsync(device.Id ?? "", selection.Select(row => row.Path).ToArray(), exports,
                name => Blocks.FirstOrDefault(row => string.Equals(row.Name, name, StringComparison.OrdinalIgnoreCase))?.Path, CancellationToken.None);
            if (closure.Missing.Count != 0)
                throw new InvalidOperationException(Loc.Current.T("Project.LibraryClosureMissing", closure.Rounds, string.Join(", ", closure.Missing)));
            var names = selection.Select(row => row.Name).ToArray();
            if (_dialogs.AskLibraryIdentity(new(DefaultLibraryPackageId(names[0]), "1.0.0")) is not { } identity)
            {
                keep = false;
                _activity.SetStatus("Project.LibraryCancelled", ToastKind.Info);
                return;
            }
            var review = await host.PreviewLibraryAsync(exports, names, identity.PackageId.Trim(), identity.Version.Trim());
            if (!_dialogs.ReviewLibrarySave(review))
            {
                keep = false;
                _activity.SetStatus("Project.LibraryCancelled", ToastKind.Info);
                return;
            }
            await host.PublishLibraryAsync(exports, names, review);
            keep = false;
            _activity.SetStatus("Project.LibrarySaved", ToastKind.Success, review.PackageId, review.Version);
            _activity.AppendStatus();
            NotifyLibraryChanged(new(review.PackageId, review.Version));
        }
        catch when (keep)
        {
            // The staged exports stay for diagnosis; the refusal itself reaches the status verbatim through Guarded.
            if (Directory.Exists(staging)) _activity.AppendLocalized("Project.LibraryStagingKept", staging);
            throw;
        }
        finally
        {
            if (!keep) DeleteStaging(staging);
        }
    });

    // The package is published once the host has applied it; a failing subscriber is logged and cannot turn that into an error.
    private void NotifyLibraryChanged(ComponentLibraryChangedEventArgs change)
    {
        foreach (var subscriber in ComponentLibraryChanged?.GetInvocationList().Cast<EventHandler<ComponentLibraryChangedEventArgs>>() ?? [])
        {
            try { subscriber(this, change); }
            catch (Exception error)
            {
                _activity.AppendLocalized("Project.LibraryNotifyFailed", error.Message);
                System.Diagnostics.Trace.TraceWarning("A ComponentLibraryChanged subscriber failed: {0}", error);
            }
        }
    }

    private void DeleteStaging(string staging)
    {
        try { if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _activity.AppendLocalized("Project.LibraryStagingKept", staging);
            System.Diagnostics.Trace.TraceWarning("Cannot delete the library staging directory {0}: {1}", staging, error.Message);
        }
    }
}
