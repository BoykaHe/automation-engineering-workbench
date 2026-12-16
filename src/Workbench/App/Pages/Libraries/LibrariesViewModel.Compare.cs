using System;
using System.Threading.Tasks;
using TiaOpenness.Gui.Common;
using TiaOpenness.Gui.Services;

namespace TiaOpenness.Gui.ViewModels;

/// <summary>The two entries of the comparison: a library block on this page, the open block on the Project page.</summary>
public sealed partial class LibrariesViewModel
{
    /// <summary>Opens the comparison for the selected library block.</summary>
    public AsyncCommand CompareBlock { get; private set; } = null!;
    /// <summary>Opens the comparison from the Project page, with the library block of the same name if there is one.</summary>
    public AsyncCommand CompareFromProject { get; private set; } = null!;

    private void InitializeCompare(IDialogService? dialogs, Func<ProjectCompareBlock?>? projectBlock)
    {
        CompareBlock = new(() => Open(_selectedBlock?.Block.Reference ?? ""), () => dialogs != null && _selectedBlock?.Kind is "FB" or "FC");
        CompareFromProject = new(() => Open(projectBlock?.Invoke()?.Name ?? ""), () => dialogs != null);

        Task Open(string wanted)
        {
            dialogs!.ShowLibraryCompare(new(_catalog, _host, dialogs, projectBlock?.Invoke(), wanted));
            return Task.CompletedTask;
        }
    }
}
