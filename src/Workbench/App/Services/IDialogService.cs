using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using TiaOpenness.Contracts.Models;

namespace TiaOpenness.Gui.Services;

public enum DialogButtons { OKCancel, YesNoCancel }
public enum DialogIcon { Question, Warning }
public enum DialogResult { OK, Yes, No, Cancel, Detach }
public enum ConfirmationAction { SaveProject, EndSharedSession, OverwriteProject, ImportBlocks }
public sealed record ConfirmationLabels(ConfirmationAction Action)
{
    public bool Detach => Action == ConfirmationAction.EndSharedSession;
}

/// <summary>The workbench's confirmation and file/folder choices, independent of WPF dialogs.</summary>
public interface IDialogService
{
    public int? PickPortalProcess(IReadOnlyList<PortalProcessInfo> processes);
    public int? PickPortalProcess(IReadOnlyList<PortalProcessInfo> processes, Func<CancellationToken, Task<IReadOnlyList<PortalProcessInfo>>> rescan)
        => PickPortalProcess(processes);
    public DialogResult ShowMessage(string text, string caption, DialogButtons buttons, DialogIcon icon);
    public DialogResult ShowMessage(string text, string caption, DialogButtons buttons, DialogIcon icon, ConfirmationLabels labels)
        => ShowMessage(text, caption, buttons, icon);
    public string[]? OpenFiles(string title, string filter, bool multiselect = false);
    public string? OpenFolder(string title);
    /// <summary>"存入外挂库": the package id and version before the preview; null cancels.</summary>
    public LibraryIdentity? AskLibraryIdentity(LibraryIdentity proposal) => null;
    /// <summary>"存入外挂库": the package preview before publishing; false cancels.</summary>
    public bool ReviewLibrarySave(LibrarySaveReview review) => false;
    /// <summary>"对比": the choice of the two blocks and the result; returns when the dialog closes.</summary>
    public void ShowLibraryCompare(ViewModels.LibraryCompareViewModel model) { }
}
