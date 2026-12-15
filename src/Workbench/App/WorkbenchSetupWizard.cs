using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using TiaOpenness.Gui.Configuration;
using TiaOpenness.Gui.Controls;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.ViewModels;

namespace TiaOpenness.Gui;

public partial class MainWindow
{
    private bool _wizardFirstLaunch;
    // Set before the feature pages are configured again to use another file (tests).
    internal SetupWizardStore? WizardStore { get; set; }

    // The setup wizard (WIZ-3) keeps its place in the data root. A window that does not load saved configuration keeps it in memory.
    private void ConfigureSetupWizard(SetupWizardViewModel wizard)
    {
        wizard.Shell = new SetupWizardShell(this);
        wizard.Store = WizardStore ??= _loadExistingConfiguration ? SetupWizardStore.Default() : new SetupWizardStore(null);
        _wizardFirstLaunch = wizard.Load();
    }

    // Tests answer the confirmation here; the product shows the dialog.
    internal Func<string, string, bool>? ConfirmSetup { get; set; }
    internal string WizardConfigDirectory { get; set; } = TiaMcp.Core.Protocol.Locations.DataLocations.Current.ConfigDirectory;

    // First launch only: one sticky notice that opens the wizard. Saving the state marks the first launch as seen.
    internal void ShowSetupWizardNotice()
    {
        // After the sign-out the setup asked for, its page reads the checks again and goes on.
        if (Features.CheckPage.Wizard.OneClick.Waiting != null) Navigate("Environment");
        if (!_wizardFirstLaunch) return;
        _wizardFirstLaunch = false;
        bool configured = SetupWizardStore.HasExistingSetup(WizardConfigDirectory);
        // A setup made before the guide existed keeps working: put the guide away without a notice. When the state cannot be stored,
        // the notice would come back on every start, so it is not shown either.
        if (!Features.CheckPage.Wizard.MarkSeen(putAway: configured) || configured) return;
        ShowToast(ToastKind.Info, LocalizedText.Key("Env.WizardNotice"), "setup-wizard", OpenSetupWizard,
            LocalizedText.Key("Env.WizardTitle"), sticky: true, actionLabel: LocalizedText.Key("Env.WizardOpen"));
    }

    // Settings › About and updates, and the first-launch notice.
    internal void OpenSetupWizard()
    {
        if (SettingsOpen) CloseSettings();
        NavigateGuarded("Environment");
        Features.CheckPage.Wizard.Reopen();
    }

    private sealed class SetupWizardShell(MainWindow window) : ISetupWizardShell
    {
        public bool Confirm(string message, string title) => window.ConfirmSetup?.Invoke(message, title) ??
            WorkbenchMessageBox.Show(window, message, title, MessageBoxButton.OKCancel, MessageBoxImage.Warning) == MessageBoxResult.OK;

        public async Task OpenSampleAsync()
        {
            await window._model.OpenSampleAsync();
            if (window._model.SampleMode) window.Navigate("Engineering");
        }

        public void Navigate(string page)
        {
            if (page == "Mcp") window.ShowConfiguration(); else window.NavigateGuarded(page);
        }

        public bool SampleMode => window._model.SampleMode;

        public Task<FirstAttachResult> AttachProcessAsync() => window._model.Panel is { } panel
            ? window._model.Session.AttachFirstAsync(panel) : Task.FromResult(new FirstAttachResult(FirstAttachOutcome.NoSession));

        // Only in the Workbench's own session: a TIA Portal bound in an AI client's shared session belongs to that client.
        public bool HoldsTia => window._model.Session.IsConnected && window._model.Panel?.OwnsSession == true;

        public bool SessionJoined => window._model.Panel?.Attached == true;

        public void DetachSession() { if (window._model.Panel is { } panel && panel.Detach.CanExecute(null)) panel.Detach.Execute(null); }

        public Task DisconnectTiaAsync() => window._model.Session.DisconnectFromGuideAsync();

        public Task<GuidedSetupResult> ProbeServiceAsync() => Page().ProbeOwnService();

        public Task<GuidedSetupResult> RunRemoteSetupAsync(string address, string port) => Page().RunGuidedRemoteSetup(address, port);

        public Task<GuidedSetupResult> ProbeRemoteAsync(string address, string port) => Page().ProbeRemoteEndpoint(address, port);

        public string ServiceEndpoint => window.Configuration?.RunningPrefix() is { } prefix ? prefix + "mcp" : "";

        public (string Address, string Port)? SavedService => window.Configuration?.SavedService();

        public (string Address, string Port) SavedEndpoint => window.Configuration?.Model is { IsRemote: true } model
            ? (model.Address.Trim(), model.Port.Trim()) : ("", "");

        public Task<GuidedSetupResult> StartLocalServiceAsync(string port) => Page().RunGuidedLocalStart(port);

        // The choice for this release and port; another one is not what the guide asks about.
        public bool AutoStarts(string release, int port) => App.Settings.StartServiceWithWorkbench
            && App.Settings.StartServiceTarget == new Settings.ServiceStartTarget(release, ConfigCore.LoopbackAddress, port);

        public void SetAutoStart(bool start, int port) => Page().SetAutoStart(start, port);

        public bool ApprovalEnabled => window.Approvals.Enabled;

        public ServiceConnectionsViewModel? Connections => window.Configuration?.Model.Connections;

        public Task RefreshConnectionsAsync() => window.Configuration?.RefreshConnectionsAsync(shownElsewhere: true) ?? Task.CompletedTask;

        public IReadOnlyList<AdapterAddress> Addresses() => (window.Configuration?.ReadAddresses ?? AdapterAddress.Scan)().ToArray();

        public void SelectRelease(string key) => window._model.SelectedReleaseKey = key;

        public bool ShowTiaWindow() => Services.TiaPortalWindow.BringToFront(window._model.Session.GuideProcessId);

        public Task<NetworkPermission> ReadNetworkPermissionAsync(string address, string port) => Page().ReadNetworkPermission(address, port);

        public void OpenConnectionGuide() => Page().Model.OpenConnectionGuide.Execute(null);

        public void Copy(string text) => window.Features.CheckPage.CopyText(text);

        private ConfigurationView Page()
        {
            window.EnsureConfiguration();
            return window.Configuration ?? throw new InvalidOperationException(Loc.Current["Session.OfflineDemo"]);
        }
    }
}
