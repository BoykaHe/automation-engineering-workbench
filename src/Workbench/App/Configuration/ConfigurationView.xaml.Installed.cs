using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using TiaMcp.Versioning;
using TiaOpenness.Core.Environment;
using TiaOpenness.Gui.Localization;

namespace TiaOpenness.Gui.Configuration;

// The installed TIA release decides: what this page offers, and what it corrects that was saved for a release no longer on this computer.
public sealed partial class ConfigurationView
{
    // What the scan reads besides the installations: folders chosen by hand that still hold their release and the services saved for this
    // computer, the last one first.
    private sealed record SavedFacts(Dictionary<string, string> Folders, (string Release, ServerSettings Settings)[] Services);

    private Dictionary<string, string> foldersByHand = new(StringComparer.Ordinal);
    private SavedFacts savedFacts = new([], []);
    // What this computer has; in the remote mode every release can be selected all the same.
    private InstalledReleases here = InstalledReleases.Unknown;
    // The release stands in for this run only for one that was saved and is not installed now, for example on a drive that is absent.
    // Nothing is saved until the user selects a release.
    private bool standsIn, chosen;
    private readonly List<(string Key, string From, string To)> releaseChanges = [];
    private bool changingRelease;
    internal event EventHandler? InstalledChanged;

    private SavedFacts ReadSavedFacts(Dictionary<string, string> chosen)
    {
        var folders = chosen.Where(entry => InstalledReleases.Holds(entry.Value, entry.Key)).ToDictionary(entry => entry.Key, entry => entry.Value);
        var services = new List<(string Release, ServerSettings Settings, DateTime Time)>();
        string directory = serverStateDirectory ?? ConfigCore.StateDirectory;
        foreach (var release in loadExistingServer ? TiaVersionCatalog.Runnable : [])
        {
            string file = Path.Combine(directory, "http-v" + release.Key + ".json");
            try
            {
                if (!File.Exists(file) || ConfigCore.Json().Deserialize<ServerSettings>(File.ReadAllText(file)) is not { } settings
                    || settings.EffectiveReleaseKey != release.Key) continue;
                ConfigCore.EndpointPrefix(settings.Address, settings.Port);
                services.Add((release.Key, settings, File.GetLastWriteTimeUtc(file)));
                if (InstalledReleases.Holds(settings.TiaPath, release.Key)) folders.TryAdd(release.Key, settings.TiaPath!);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException
                or FormatException)
            { /* swallow(probe-optional): a damaged file is reported when its release is loaded */ }
        }
        return new(folders, services.OrderByDescending(entry => entry.Time).Select(entry => (entry.Release, entry.Settings)).ToArray());
    }

    private void UseSavedFacts(SavedFacts facts)
    {
        savedFacts = facts;
        // A folder chosen while the scan ran stays.
        foreach (var entry in facts.Folders) foldersByHand.TryAdd(entry.Key, entry.Value);
    }

    // The installation of a release: what the scan found, otherwise the folder chosen by hand.
    private KeyValuePair<string?, string> Detection(string key)
    {
        var found = releaseDetections![key];
        return found.Key == null && foldersByHand.TryGetValue(key, out string? folder) ? new(folder, Loc.Current["Config.TiaChosenSource"]) : found;
    }

    private void UpdateInstalled()
    {
        // Before a scan has ended nothing is known, so nothing is refused.
        here = releaseDetections == null && preview is not { InstallationScan: null } ? InstalledReleases.Unknown
            : new(TiaVersionCatalog.Runnable.Select(release => release.Key).Where(key => DetectedReleasePath(key) != null));
        // The service of the remote mode can run on another computer, whose installations are not known here.
        Model.Installed = Remote ? InstalledReleases.Unknown : here;
        Model.MarkMissing = here.Known || Remote && releaseDetections != null;
        InstalledChanged?.Invoke(this, EventArgs.Empty);
    }

    // The mode decides which releases can be selected; the typed address never does.
    private void FollowMode()
    {
        RefreshReleaseDetections();
        UpdateDetectionLabel();
        UseInstalledRelease();
    }

    /// <summary>
    /// On this computer a release that is not installed gives way to an installed one, and the page says so. Does nothing while the release
    /// is in use; that is made up for when it is free again.
    /// </summary>
    internal void UseInstalledRelease()
    {
        if (!Model.Installed.Known || closing || changingRelease || LocksRelease || CanUpdate?.Invoke() == false) return;
        string from = SelectedVersion, to = Model.Installed.Resolve(from);
        if (from != to)
        {
            var (address, port) = (Model.Address, Model.Port);
            StandIn(from, to, ReleaseReason.Missing);
            // AI clients know the address, not the release: it stays unless the installed release has a service of its own.
            if (!loadExistingServer || !File.Exists(StatePath)) { Model.Address = address; Model.Port = port; }
        }
        // Also when the Workbench starts nothing by itself, a start by hand must not replace the release of that setting.
        if (!chosen && App.Settings is { StartServiceWithWorkbench: true, StartServiceTarget: { IsLocal: true } target } && !here.CanSelect(target.Release))
            StandIn(target.Release, to, ReleaseReason.AutoStart);
    }

    private void StandIn(string from, string to, ReleaseReason reason)
    {
        standsIn |= reason == ReleaseReason.AutoStart || savedFacts.Services.Any(service => service.Release == from);
        if (SelectedVersion != to) ChangeRelease(to);
        NoteRelease(from, to, reason);
    }

    // After the first scan: without a service of its own, the installed release continues on the address and port of the one that is gone.
    private bool tookOver;
    private void TakeOverSavedService()
    {
        if (tookOver) return;
        tookOver = true;
        if (savedFacts.Services.FirstOrDefault() is not { Release: { } gone } saved || here.CanSelect(gone) || !here.CanSelect(SelectedVersion)
            || File.Exists(StatePath) || Model is not { Address: "", Port: "8765" }) return;
        ApplyEndpoint(saved.Settings);
        StandIn(gone, SelectedVersion, ReleaseReason.Missing);
    }

    // The service runs here, so its release has to be installed here. Refused before anything is written.
    private void RequireInstalled()
    {
        if (!here.CanSelect(SelectedVersion)) throw new ReleaseNotInstalledException(Loc.Current.T("Config.StartNotInstalled", ReleaseName(SelectedVersion),
            string.Join(Loc.Current["Config.ListSeparator"], InstalledHere.Select(release => release.Label(Loc.Current.IsChinese)))));
    }
    private TiaVersionDescriptor[] InstalledHere => here.Known ? TiaVersionCatalog.Runnable.Where(release => here.CanSelect(release.Key)).ToArray() : [];
    private sealed class ReleaseNotInstalledException(string message) : InvalidOperationException(message);

    private void OnInstalledChoice(object sender, RoutedEventArgs e)
    {
        Model.ReleaseKey = ((TiaVersionDescriptor)((FrameworkElement)sender).DataContext).Key;
        ShowServiceProblem(LocalizedText.Empty);
        StartServer.Focus();
    }

    // The user clicked a release, also one that was selected already, or chose its folder: from now on the release is the user's and is saved with its service.
    private void ChooseRelease()
    {
        standsIn = false;
        // Before the scan nothing was offered yet, so the release the page opens with is no choice.
        chosen = releaseDetections != null;
        releaseChanges.Clear();
        UpdateReleaseNote();
    }

    /// <summary>
    /// The way out when the scan misses an installation: the folder the user chose makes the release it holds available and selects it.
    /// </summary>
    internal async Task UseFolder(string folder)
    {
        // The folder of the programs lies in the installation folder.
        folder = Path.TrimEndingDirectorySeparator(folder.Trim());
        if (Path.GetFileName(folder).Equals("Bin", StringComparison.OrdinalIgnoreCase)) folder = Path.GetDirectoryName(folder) ?? folder;
        Model.TiaPath = folder;
        string path = TiaPathText;
        string? held = await Task.Run(() => InstalledReleases.HeldBy(path));
        if (held == null || closing || TiaPathText != path) return;
        foldersByHand[held] = path;
        RefreshReleaseDetections();
        string from = SelectedVersion;
        if (Model.ReleaseEnabled) ChooseRelease();
        if (from != held && Model.ReleaseEnabled)
        {
            ChangeRelease(held);
            Model.TiaPath = path;
            NoteRelease(from, held, ReleaseReason.Folder);
        }
        UpdateReleaseSelection();
        if (held == SelectedVersion) Model.EditingInstall = false;
    }

    // Leaving the field after typing is the same as choosing the folder in the dialog. Its two buttons belong to the field.
    private void OnTiaPathLeft(object sender, System.Windows.Input.KeyboardFocusChangedEventArgs e)
    {
        if (e.NewFocus != BrowseTia && e.NewFocus != DetectTia) UseTypedFolder();
    }

    private void OnTiaPathKey(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Enter) return;
        e.Handled = true;
        _ = UseTypedFolderAndReturn();
    }

    // The field closes after a valid folder, which would drop the keyboard focus somewhere on the page.
    private async Task UseTypedFolderAndReturn()
    {
        await UseFolder(TiaPathText);
        if (!Model.EditingInstall && !closing) ChangeInstall.Focus();
    }

    private void UseTypedFolder()
    {
        string path = TiaPathText;
        if (path.Length > 0 && path != DetectedReleasePath(SelectedVersion)) _ = UseFolder(path);
    }

    private void ChangeRelease(string key)
    {
        changingRelease = true;
        try { Model.SetRelease(key); }
        finally { changingRelease = false; }
    }

    private enum ReleaseReason { Missing, Folder, AutoStart }
    private void NoteRelease(string from, string to, ReleaseReason reason = ReleaseReason.Missing)
    {
        string key = reason switch
        {
            ReleaseReason.Folder => "Config.ReleaseFromFolder",
            ReleaseReason.AutoStart => "Config.AutoStartInstead",
            _ => Model.Installed.Single ? "Config.ReleaseCorrectedSingle" : "Config.ReleaseCorrected",
        };
        if (releaseChanges.Contains((key, from, to))) return;
        releaseChanges.Add((key, from, to));
        Append(ReleaseChange((key, from, to)));
        UpdateReleaseNote();
    }

    private static string ReleaseChange((string Key, string From, string To) change)
        => Loc.Current.T(change.Key, ReleaseName(change.From), ReleaseName(change.To));

    // Stays until the user selects a release.
    private void UpdateReleaseNote() => Model.ReleaseNote = string.Join("\n", releaseChanges.Select(ReleaseChange)
        .Concat(standsIn ? [Loc.Current.T("Config.ReleaseThisRun", ReleaseName(SelectedVersion))] : []));
}
