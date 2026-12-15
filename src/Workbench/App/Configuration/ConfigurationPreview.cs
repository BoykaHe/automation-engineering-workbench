using System;
using System.Collections.Generic;

namespace TiaOpenness.Gui.Configuration;

// Explicit view-only input for the offline render harness; production never supplies it.
internal sealed record ConfigurationPreview(
    string ReleaseKey, string InstallPath, string Address, bool Local, bool Running,
    bool Detected, string Secret, string Log, InstallationScan? InstallationScan = null);

internal sealed record InstallationScan(Func<string, KeyValuePair<string?, string>> DetectRelease);
