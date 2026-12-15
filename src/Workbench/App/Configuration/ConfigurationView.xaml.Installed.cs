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
        Model.Installed = elsewhere || releaseDetections == null && preview is not { InstallationScan: null } ? InstalledReleases.Unknown
            : new(TiaVersionCatalog.Runnable.Select(release => release.Key).Where(key => DetectedReleasePath(key) != null));
        InstalledChanged?.Invoke(this, EventArgs.Empty);
    }

    // TIA Portal and its service run on the computer of this address, so neither the installations nor the approval setting of this one say
    // anything about it. A service that runs here is this computer's whatever is typed, and nothing is claimed before the scan has read the
    // own addresses.
    private bool AddressOfAnotherComputer => Remote && RunningPrefix() == null && savedFacts != null && IPAddress.TryParse(AddressText, out var ip)
        && !IPAddress.IsLoopback(ip) && !savedFacts.Addresses.Contains(ip);

    // With the address of another computer every release can be chosen; back on this one, its installations decide again.
    private bool elsewhere, loadingRelease;

    // Another release brings its own saved service, except for a service on another computer: its address is the user's and stays.
    private void LoadRelease()
    {
        var (address, port) = (Model.Address, Model.Port);
        bool keep = elsewhere;
        loadingRelease = true;
        try
        {
            Guard(() => LoadServer(loadExistingServer, keepMode: true));
            if (keep) { Model.Address = address; Model.Port = port; }
        }
        finally { loadingRelease = false; }
        FollowAddress();
    }

    private void FollowAddress()
    {
        if (loadingRelease) return;
        if (elsewhere != AddressOfAnotherComputer)
        {
            elsewhere = !elsewhere;
            RefreshReleaseDetections();
            UpdateReleaseSelection();
            InstallDetails.Visibility = elsewhere ? Visibility.Collapsed : Visibility.Visible;
        }
        UseInstalledRelease();
    }

    /// <summary>
    /// Replaces a selection and a saved service that belong to a release missing on this computer, for this run, and says so. Nothing is
    /// saved: the installation can be on a drive that is only absent now. Does nothing while the release is in use; that is made up for
    /// when it is free again.
    /// </summary>
    internal void UseInstalledRelease()
    {
        if (!Model.Installed.Known || closing || changingRelease || LocksRelease || CanUpdate?.Invoke() == false) return;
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

    // The installed release continues on the address and port last saved for a release that is gone, until the user saves a service of its own.
    private void TakeOverSavedService()
    {
        if (!loadExistingServer || savedFacts?.Services.FirstOrDefault() is not { Release: { } gone } saved || Model.Installed.CanSelect(gone)
            || File.Exists(StatePath)) return;
        // Something else was entered meanwhile.
        if (Model is not { Address: "", Port: "8765" }) { if (Serves(saved.Settings)) NoteTakenOver(gone); return; }
        if (!ConfigCore.IsLoopback(saved.Settings.Address) && !savedFacts.Addresses.Contains(IPAddress.Parse(saved.Settings.Address))) return;
        changingRelease = true;
        try { ApplyEndpoint(saved.Settings); }
        finally { changingRelease = false; }
        NoteTakenOver(gone);
    }
    // Said once; a release the user selects afterwards is no correction.
    private bool tookOver;
    private void NoteTakenOver(string gone)
    {
        if (!tookOver) NoteRelease(gone, SelectedVersion);
        tookOver = true;
    }
    private bool Serves(ServerSettings settings) => AddressText == settings.Address
        && PortText == settings.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);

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
    private void UpdateReleaseNote() => Model.ReleaseNote = string.Join("\n", releaseChanges.Select(ReleaseChange));
}
