using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using TiaMcp.Versioning;
using TiaOpenness.Core.Environment;
using TiaOpenness.Gui.Localization;
using TiaMcp.Core.Protocol.Locations;

namespace TiaOpenness.Gui.ViewModels;

public sealed partial class CheckViewModel
{
    public string LastEnvironmentCheck => Environment.LastChecked is { } when
        ? Loc.Current.T("Env.LastChecked", when.ToLocalTime().ToString("T", CultureInfo.GetCultureInfo(Loc.Current.IsChinese ? "zh-CN" : "en-US")))
        : Loc.Current["Env.NoCompletedCheck"];

    public IReadOnlyList<KeyValuePair<string, string>> EnvironmentSnapshot
    {
        get
        {
            var release = TiaVersionCatalog.Get(Host.Release);
            var redactor = new DiagnosticRedactor();
            string Result(string id) => EnvironmentRows.FirstOrDefault(row => row.Check.Id == id) is { } row
                // The note about the setup above belongs to the list beside it, not to the snapshot or its copy.
                ? row.InHand ? row.Check.Result.Resolve() : row.Result : Loc.Current["Env.Unchecked"];
            KeyValuePair<string, string> Row(string label, string value) => new(label, redactor.Redact(value).Text);
            return [
                Row(Loc.Current["Env.System"], RuntimeInformation.OSDescription),
                Row(Loc.Current["Env.Membership"], Result("membership")),
                Row(Loc.Current["Env.BundledRuntime"], Result("runtime")),
                Row(Loc.Current["Config.ReleaseTitle"], release.Label(Loc.Current.IsChinese) + " · " + release.OwnerApartment),
                Row(Loc.Current["Env.DataDirectory"], DataLocations.Current.WorkbenchDataDirectory),
            ];
        }
    }

    internal FeedbackViewModel CreateFeedback() => new(this);

    public void CopyEnvironmentSummary()
    {
        var lines = new[] { EnvironmentSummary, LastEnvironmentCheck }
            .Concat(EnvironmentSnapshot.Select(row => row.Key + " · " + row.Value)).ToList();
        foreach (var row in EnvironmentRows)
        {
            lines.Add(row.Name + " · " + (row.InHand ? row.Check.Result.Resolve() : row.Result));
            if (!row.Passed && row.Check.Evidence.Length > 0)
                lines.AddRange(row.Check.Evidence.ReplaceLineEndings("\n").Split('\n').Select(line => "  " + line));
        }
        Copy(new DiagnosticRedactor().Redact(string.Join("\n", lines)).Text);
    }
}
