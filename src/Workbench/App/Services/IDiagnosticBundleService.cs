using System.Collections.Generic;
using System.ComponentModel;
using TiaOpenness.Gui.Common;
using TiaOpenness.Gui.Localization;

namespace TiaOpenness.Gui.Services.Stubs;

public interface IDiagnosticBundleService : INotifyPropertyChanged
{
    public DiagnosticProgress Progress { get; }
    /// <summary>Checks in <paramref name="notNeeded"/> stay out of report.html, as on the Check page; checks.json keeps every check.</summary>
    public string Export(IReadOnlyCollection<string>? notNeeded = null);
    public LocalizedText OpenFolder();
}
