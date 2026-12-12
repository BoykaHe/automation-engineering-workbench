namespace TiaOpenness.Gui.ViewModels;

/// <summary>Which of the main views the window is showing.</summary>
public enum MainView
{
    Blocks,
    VersionControl,
    Log,
    /// <summary>A page outside the project views, such as Audit or Approvals.</summary>
    Other,
}

