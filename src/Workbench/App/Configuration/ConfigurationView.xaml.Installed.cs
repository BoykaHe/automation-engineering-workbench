using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using System.Windows;
using TiaMcp.Versioning;
using TiaOpenness.Core.Environment;
using TiaOpenness.Gui.Localization;

namespace TiaOpenness.Gui.Configuration;

// The installed TIA release decides: what this page offers, and what it corrects that was saved for a release no longer on this computer.
public sealed partial class ConfigurationView
{
    // What the scan reads besides the installations: folders chosen by hand that still hold their release, the services saved for this
    // computer and its own addresses.
    private sealed record SavedFacts(Dictionary<string, string> Folders, (string Release, ServerSettings Settings)[] Services, IPAddress[] Addresses);

    private Dictionary<string, string> foldersByHand = new(StringComparer.Ordinal);
    private SavedFacts? savedFacts;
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
        return new(folders, services.OrderByDescending(entry => entry.Time).Select(entry => (entry.Release, entry.Settings)).ToArray(),
            OwnAddresses());
    }

    private IPAddress[] OwnAddresses()
    {
        try { return ReadAddresses().Select(adapter => adapter.Address).ToArray(); }
        catch (System.Net.NetworkInformation.NetworkInformationException)
        { /* swallow(env-probe): without the adapters a network address counts as another computer's and is not corrected */ return []; }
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
        Model.Installed = releaseDetections == null && preview is not { InstallationScan: null } ? InstalledReleases.Unknown
            : new(TiaVersionCatalog.Runnable.Select(release => release.Key).Where(key => DetectedReleasePath(key) != null));
        InstalledChanged?.Invoke(this, EventArgs.Empty);
    }

    // TIA Portal and its service run on the computer of this address, so the installations of this one say nothing about it.
    private bool AddressOfAnotherComputer => Remote && AddressText.Length > 0 && !(IPAddress.TryParse(AddressText, out var ip)
        && (IPAddress.IsLoopback(ip) || savedFacts?.Addresses.Contains(ip) == true));

    /// <summary>
    /// Replaces a selection, a saved service and a start with the Workbench that belong to a release missing on this computer, and says so.
    /// Does nothing while the release is in use; that is made up for when it is free again.
    /// </summary>
    internal void UseInstalledRelease()
    {
        if (!Model.Installed.Known || closing || changingRelease || LocksRelease || CanUpdate?.Invoke() == false) return;
        if (App.Settings is { StartServiceWithWorkbench: true, StartServiceTarget: { IsLocal: true } target } && !Model.Installed.CanSelect(target.Release))
        {
            string installed = Model.Installed.Resolve(target.Release);
            SaveAutoStart(target with { Release = installed });
            NoteRelease(target.Release, installed);
        }
        if (AddressOfAnotherComputer) return;
        string from = SelectedVersion, to = Model.Installed.Resolve(from);
        if (from != to)
        {
            var (address, port) = (Model.Address, Model.Port);
            ChangeRelease(to);
            // AI clients know the address, not the release: it stays unless the installed release has a service of its own.
            if (!loadExistingServer || !File.Exists(StatePath)) { Model.Address = address; Model.Port = port; }
            NoteRelease(from, to);
        }
        TakeOverSavedService();
    }

    // Once: the installed release continues the service last saved for a release that is gone, on the same address and port.
    private void TakeOverSavedService()
    {
        if (!loadExistingServer || savedFacts?.Services.FirstOrDefault() is not { Release: { } gone } saved || Model.Installed.CanSelect(gone)
            || File.Exists(StatePath) || DetectedReleasePath(SelectedVersion) is not { } install) return;
        // Something else was entered meanwhile.
        bool untouched = Model is { Address: "", Port: "8765" };
        bool same = AddressText == saved.Settings.Address && PortText == saved.Settings.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (!untouched && !same) return;
        if (!ConfigCore.IsLoopback(saved.Settings.Address) && !savedFacts.Addresses.Contains(IPAddress.Parse(saved.Settings.Address))) return;
        ApplyEndpoint(saved.Settings);
        Guard(() => SaveServiceSettings(new ServerSettings { Version = TiaVersionCatalog.Get(SelectedVersion).MajorVersion, ReleaseKey = SelectedVersion,
            Address = saved.Settings.Address, Port = saved.Settings.Port, TiaPath = install }));
        NoteRelease(gone, SelectedVersion);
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
        if (from != held && Model.ReleaseEnabled)
        {
            ChangeRelease(held);
            Model.TiaPath = path;
            NoteRelease(from, held, fromFolder: true);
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
        UseTypedFolder();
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

    private void NoteRelease(string from, string to, bool fromFolder = false)
    {
        string key = fromFolder ? "Config.ReleaseFromFolder" : Model.Installed.Single ? "Config.ReleaseCorrectedSingle" : "Config.ReleaseCorrected";
        if (releaseChanges.Contains((key, from, to))) return;
        releaseChanges.Add((key, from, to));
        Append(ReleaseChange((key, from, to)));
        UpdateReleaseNote();
    }

    private static string ReleaseChange((string Key, string From, string To) change)
        => Loc.Current.T(change.Key, ReleaseName(change.From), ReleaseName(change.To));

    // Stays until the user selects a release.
    private void UpdateReleaseNote() => Model.ReleaseNote = string.Join("\n", releaseChanges.Select(ReleaseChange));
}
