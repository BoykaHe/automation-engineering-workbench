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

    // First launch only: one sticky notice that opens the wizard. Saving the state marks the first launch as seen.
    internal void ShowSetupWizardNotice()
    {
        if (!_wizardFirstLaunch) return;
        _wizardFirstLaunch = false;
        Features.CheckPage.Wizard.MarkSeen();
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
        public bool Confirm(string message, string title) =>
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

        public async Task AttachProcessAsync()
        {
            window.Navigate("Engineering");
            await window._model.Session.ChooseProcessAsync(attach: true, showEmpty: true);
        }

        public async Task<string?> RunRemoteSetupAsync(string address) => await Page().RunGuidedRemoteSetup(address);

        public string RemoteEndpoint => window.Configuration?.ServiceEndpoint ?? "";

        public IReadOnlyList<ClientProfile> ClientCards =>
            window.Configuration?.Clients.ClientChoices.ItemsSource as IReadOnlyList<ClientProfile> ?? ClientProfiles.Catalogue();

        public ClientConfigurationWriter? WriteClients(IReadOnlyList<ClientProfile> profiles, bool remote) => Page().WriteClients(profiles, remote);

        public void UndoClients(ClientConfigurationWriter writer) => Page().UndoClients(writer);

        public IReadOnlyList<AdapterAddress> Addresses() => (window.Configuration?.ReadAddresses ?? AdapterAddress.Scan)().ToArray();

        public void Copy(string text) => window.Features.CheckPage.CopyText(text);

        private ConfigurationView Page()
        {
            window.EnsureConfiguration();
            return window.Configuration ?? throw new InvalidOperationException(Loc.Current["Session.OfflineDemo"]);
        }
    }
}
