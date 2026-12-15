using System;
using TiaOpenness.Gui.ViewModels;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using TiaMcp.Versioning;
using TiaOpenness.Gui.Controls;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Views;

namespace TiaOpenness.Gui.Configuration
{
    public sealed partial class ConfigurationView
    {
        private static readonly JsonSerializerOptions PreviewFormat = new() { WriteIndented = true };
        internal Action<string> CopyClientText { get; set; } = Clipboard.SetText;
        private bool clientSelectionChanged;

        private List<ClientProfile> UndetectedClients() =>
            preview == null ? ClientProfiles.Catalogue() : preview.Clients.Select(card => card.UndetectedCopy()).ToList();

        private void InitializeClients()
        {
            // Existing configuration consumers resolve these names on the shared configuration surface.
            // Register the controls themselves so selection, UI Automation and localization all use the same instances.
            foreach (var control in new FrameworkElement[] { Clients.ClientChoices, Clients.ClientSelection, Clients.SaveClient,
                Clients.ClientPane, Clients.ClientActionsBand, Clients.WriteTargets, Clients.RelayNote })
                RegisterName(control.Name, control);

            var choices = Clients.ClientChoices;
            var cards = preview is { InstallationScan: null } ? preview.Clients : UndetectedClients();
            var group = new System.Windows.Data.PropertyGroupDescription(nameof(ClientProfile.Detected));
            group.GroupNames.Add(true);
            group.GroupNames.Add(false);
            choices.ItemsSource = cards;
            choices.Items.GroupDescriptions.Add(group);
            choices.Items.IsLiveGrouping = true;
            choices.SelectedItem = cards.FirstOrDefault(profile => profile.Detected) ?? cards.FirstOrDefault();
            if (preview is { InstallationScan: null }) LogClientDetection(cards);

            Clients.PreviewTarget.SelectionChanged += (_, _) => UpdateJsonPreview();

            choices.SelectionChanged += (_, _) => { clientSelectionChanged = true; UpdateInstructions(); };
            choices.PreviewMouseLeftButtonDown += OnClientPreviewMouse;
            choices.PreviewKeyDown += OnClientPreviewKey;
            choices.AddHandler(ToggleButton.CheckedEvent, new RoutedEventHandler(OnClientSwitch));
            choices.AddHandler(ToggleButton.UncheckedEvent, new RoutedEventHandler(OnClientSwitch));
            foreach (var guidance in new[] { Clients.ClientSelection, Clients.DetectedCount })
            {
                guidance.KeyDown += OnClientGuidanceKey;
                guidance.MouseLeftButtonUp += (_, _) => ShowClientGuidance();
            }
            Clients.SelectDetected.Click += (_, _) => Guard(SelectDetectedClients);
            Clients.ClearClients.Click += (_, _) => choices.UnselectAll();
            Run(Clients.SaveClient, Model.WriteClients);
            Run(Clients.CopyJson, Model.CopyClientJson);
        }

        private void ApplyClientDetection(List<ClientProfile> scanned)
        {
            var choices = Clients.ClientChoices;
            var cards = (List<ClientProfile>)choices.ItemsSource;
            var byId = scanned.ToDictionary(card => card.Id);
            bool selectDetected = !clientSelectionChanged;
            foreach (var card in cards) card.CopyDetectionFrom(byId[card.Id]);
            choices.Items.Refresh();
            if (selectDetected && cards.FirstOrDefault(card => card.Detected) is { } first) choices.SelectedItem = first;
            UpdateInstructions();
            LogClientDetection(cards);
        }

        private void LogClientDetection(List<ClientProfile> cards)
        {
            Append(Loc.Current.T("Config.ClientDetection",
                string.Join(Loc.Current["Config.ClientListSeparator"], cards.Select(profile => profile.DisplayName + (profile.Detected ? " ✓" : " –")))));
        }

        private void UpdateSelectDetectedButton()
        {
            Clients.SelectDetected.IsEnabled = scanCancellation == null && Clients.ClientChoices.Items.Cast<ClientProfile>().Any(card => card.Detected);
        }

        private void SelectDetectedClients()
        {
            if (scanCancellation != null) return;
            var choices = Clients.ClientChoices;
            var detected = choices.Items.Cast<ClientProfile>().Where(profile => profile.Detected).ToList();
            foreach (var profile in detected)
                if (!choices.SelectedItems.Contains(profile) && !PreviewClientSelection(profile)) return;
            // Apply the batch only after all new targets have been reviewed.
            foreach (var profile in choices.Items.Cast<ClientProfile>())
                if (!profile.Detected) choices.SelectedItems.Remove(profile);
            foreach (var profile in detected)
                if (!choices.SelectedItems.Contains(profile)) choices.SelectedItems.Add(profile);
        }

        private string PreviewFormatName => (Clients.PreviewTarget.SelectedItem as ClientProfile)?.Format ?? "";

        private void UpdateJsonPreview()
        {
            Clients.CopyJson.IsEnabled = false;
            if (Clients.PreviewTarget.SelectedItem is not ClientProfile target)
            {
                ShowPlainPreview(Loc.Current["Config.SelectClientsFirst"]);
                return;
            }
            try
            {
                int port = Remote ? int.Parse(PortText, CultureInfo.InvariantCulture) : 0;
                var engine = ConfigCore.Engine(root, SelectedVersion);
                string name = ClientProfiles.ServerName(target, Remote);
                string address = AddressText, path = TiaPathText;
                if (target.Client == "codex")
                    ShowPlainPreview(ClientProfiles.MergeToml("", name, Remote, address, port, engine, SelectedVersion, path));
                else
                {
                    var entry = ClientProfiles.Entry(target, Remote, address, port, engine, SelectedVersion, path);
                    var servers = new Dictionary<string, object> { [name] = entry };
                    var document = new Dictionary<string, object> { [ClientProfiles.RootKey(target)] = servers };
                    CallDetailDrawer.SetJsonPreview(Clients.JsonText, JsonSerializer.Serialize(document, PreviewFormat));
                }
                Clients.CopyJson.IsEnabled = true;
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException or FormatException or OverflowException)
            {
                ShowPlainPreview(ex is FormatException or OverflowException ? Loc.Current["Config.InvalidEndpoint"] : ex.Message);
            }
        }

        private void ShowPlainPreview(string text)
        {
            Clients.JsonText.ClearValue(CallDetailDrawer.JsonPreviewProperty);
            Clients.JsonText.Text = text;
        }

        private void OnClientGuidanceKey(object sender, KeyEventArgs e)
        {
            if (e.Key is not (Key.Enter or Key.Space)) return;
            ShowClientGuidance();
            e.Handled = true;
        }
        private void ShowClientGuidance() => Notify(ToastKind.Info, LocalizedText.Literal(clientInstructions), "client-guidance");
        internal bool PreviewClientSelection(ClientProfile profile)
        {
            if (ConfirmClientSelection != null) return ConfirmClientSelection(profile);
            string message = Loc.Current["Pages.ClientWritePreview"] + "\n\n" + profile.DisplayName + "\n" + profile.Path
                + "\n" + Loc.Current.T("Pages.ClientBackupPreview", profile.Path)
                + "\n\n" + Loc.Current["Config.Transport"] + ": " + (Remote ? "HTTP" : "stdio")
                + "\n" + EnteredEndpoint + "\n" + Loc.Current["Calls.SecretPlaceholder"];
            return WorkbenchMessageBox
                .Show(Window, message, Loc.Current["Pages.ClientEnable"], MessageBoxButton.OKCancel, MessageBoxImage.Information) == MessageBoxResult.OK;
        }
        internal bool SetClientSelected(ClientProfile profile, bool selected)
        {
            if (Clients.ClientChoices.SelectedItems.Contains(profile) == selected) return true;
            if (selected && !PreviewClientSelection(profile)) return false;
            if (selected) Clients.ClientChoices.SelectedItems.Add(profile); else Clients.ClientChoices.SelectedItems.Remove(profile);
            return true;
        }
        private void OnClientSwitch(object sender, RoutedEventArgs e)
        {
            if (updatingClientSwitch || e.OriginalSource is not ToggleButton toggle
                || toggle.DataContext is not ClientProfile profile) return;
            // Selection bindings also raise Checked while the collection is still updating.
            if (ItemsControl.ContainerFromElement(Clients.ClientChoices, toggle) is ListBoxItem item
                && toggle.IsChecked == item.IsSelected) return;
            updatingClientSwitch = true;
            try
            {
                SetClientSelected(profile, toggle.IsChecked == true);
                toggle.GetBindingExpression(ToggleButton.IsCheckedProperty)?.UpdateTarget();
            }
            finally { updatingClientSwitch = false; }
        }
        private void OnClientPreviewMouse(object sender, MouseButtonEventArgs e)
        {
            var source = e.OriginalSource as DependencyObject;
            if (ItemsControl.ContainerFromElement(Clients.ClientChoices, source) is not ListBoxItem item) return;
            item.Focus();
            // The tile handles a normal button release. Clicks in the gutter must not select an item without its review.
            while (source != null && source != item)
            {
                if (source is ToggleButton) return;
                source = source is Visual ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source);
            }
            e.Handled = true;
        }
        private void OnClientPreviewKey(object sender, KeyEventArgs e)
        {
            if (e.Key is not (Key.Space or Key.Enter)) return;
            var item = ItemsControl.ContainerFromElement(Clients.ClientChoices, Keyboard.FocusedElement as DependencyObject) as ListBoxItem;
            if (item?.DataContext is not ClientProfile profile) return;
            SetClientSelected(profile, !item.IsSelected);
            e.Handled = true;
        }
        private void UpdateLink()
        {
            bool remote = Remote;
            var selected = Clients.ClientChoices.SelectedItems.Cast<ClientProfile>().ToList();
            LinkClient.Text = selected.Count == 0 ? Loc.Current["Config.NoSelection"] : Loc.Current.T("Config.Selected", selected.Count);
            LinkClient.ToolTip = string.Join(Loc.Current["Config.ListSeparator"], selected.Select(x => x.DisplayName));
            LinkServer.Text = Loc.Current.T("Common.McpPortal", TiaVersionCatalog.Get(SelectedVersion).DisplayName);
            bool running = DisplayRunning;
            string address = AddressText;
            string? serving = RunningPrefix();
            bool http = serving != null || address.Length > 0;
            EndpointScheme.Text = http ? "http://" : "";
            EndpointAddress.Text = serving != null ? new Uri(serving).Authority : http ? EndpointHost(address) + ":" + PortText : ServiceEndpoint;
            EndpointPath.Text = http ? "/mcp" : "";
            LinkState.Text = Loc.Current[running ? "Config.Running" : "Config.Idle"];
            ServiceStateChip.Tag = running ? FeatureTone.Success : FeatureTone.Muted;
            SyncAutoStart(); UpdateLastTest();
            StartServer.Visibility = running ? Visibility.Collapsed : Visibility.Visible;
            StopServer.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
            var release = TiaVersionCatalog.Get(SelectedVersion);
            TransportStatus.Text = running ? Loc.Current.T("Config.HttpRunning", serving != null ? new Uri(serving).Port : listeningPort) : Loc
                .Current["Config.HttpStopped"];
            TransportStatus.ToolTip = LinkState.Text;
            string statusBrush = remote && !running ? "Primer.textFaint" : "Primer.ok";
            Clients.TargetDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, statusBrush);
            Clients.TargetEndpoint.Text = remote ? EnteredEndpoint : "STDIO · TIA " + release.DisplayName;
            CopyEndpoint.IsEnabled = serving != null || http && System.Net.IPAddress.TryParse(address, out var ip)
                && ip.ToString().Equals(address, StringComparison.OrdinalIgnoreCase)
                && int.TryParse(PortText, out int port) && port is > 0 and <= 65535;
            UpdateJsonPreview();
            if (ServiceStateChanged != null) ServiceStateChanged(this, EventArgs.Empty);
        }
        private void UpdateInstructions()
        {
            var selected = Clients.ClientChoices.SelectedItems.Cast<ClientProfile>().ToList();
            int detected = Clients.ClientChoices.Items.Cast<ClientProfile>().Count(profile => profile.Detected);
            Clients.DetectedCount.Text = Loc.Current.T("Config.DetectedCount", detected);
            Clients.DetectedDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, detected > 0 ? "Primer.ok" : "Primer.textFaint");
            Clients.ClientSelection.Text = Loc.Current.T("Mcp.ClientCounts", selected.Count, detected);
            Clients.SaveClient.IsEnabled = Clients.ClearClients.IsEnabled = selected.Count > 0;
            Clients.SaveClient.Tag = selected.Count == 0 ? Loc.Current["Config.SelectForWrite"] : Loc.Current.T("Config.WriteCount", selected.Count);
            Clients.SelectDetected.Content = Loc.Current.T("Config.SelectDetected", detected);
            UpdateSelectDetectedButton();
            var previewPath = (Clients.PreviewTarget.SelectedItem as ClientProfile)?.Path;
            var files = selected.DistinctBy(profile => profile.Path, StringComparer.OrdinalIgnoreCase).ToList();
            Clients.PreviewTarget.ItemsSource = files;
            Clients.PreviewTarget.SelectedItem = files.FirstOrDefault(profile => StringComparer.OrdinalIgnoreCase.Equals(profile.Path, previewPath))
                ?? files.FirstOrDefault();
            Clients.WriteTargets.Text = selected.Count == 0 ? Loc.Current["Config.EmptySelection"] : Loc.Current.T("Config.TargetFileCount", files.Count);
            Clients.WriteTargets.ToolTip = Loc.Current["Mcp.WillWrite"] + "\n" + string.Join("\n", selected.Select(x => x.DisplayName + " → " + x.Path));
            clientInstructions = selected.Count == 0 ? Loc.Current["Config.ChooseClients"] :
                string
                    .Join("\n", selected
                        .Select(x => Loc.Current
                            .T(x.Detected ? "Config.ClientInstructionsDetected" : "Config.ClientInstructionsNotDetected", x.Name, x.Hint, x.Evidence)));
            Clients.ClientSelection.ToolTip = clientInstructions;
            UpdateLink();
        }
        // 宿主机上没有服务端配置，用上次填写的连接信息补齐同一组字段。
        private void LoadClient()
        {
            string path = Path.Combine(ConfigCore.StateDirectory, "client.json");
            if (!File.Exists(path)) return;
            var settings = ConfigCore.Json().Deserialize<ServerSettings>(File.ReadAllText(path)) ?? new ServerSettings();
            ConfigCore.EndpointPrefix(settings.Address, settings.Port);
            ApplyEndpoint(settings);
        }
        // Save endpoint settings on the client machine even when the service is installed on a different machine.
        private void OnSaveBoth()
        {
            ReadEndpoint(out int port, bind: true);
            string ip = AddressText;
            ConfigCore
                .AtomicJson(Path.Combine(ConfigCore.StateDirectory, "client.json"), new ServerSettings {
                    Address = ip, Port = port });
            Append(Loc.Current["Config.ClientConnectionSaved"]);
            try { ConfigCore.AtomicJson(StatePath, Settings()); Append(Loc.Current["Config.ServerSaved"]); }
            catch (Exception ex)
            {
                var text = LocalizedText.Key("Config.ClientOnlySaved", ex.GetBaseException().Message);
                Append(text.Resolve()); Notify(ToastKind.Error, text); return;
            }
            SetStatus("Config.Saved");
        }

        private void SaveClients(bool remote) => WriteClients(Clients.ClientChoices.SelectedItems.Cast<ClientProfile>().ToList(), remote);

        // The Clients page and the setup wizard write through here: the same confirmation, backups and first-connect record.
        // Returns the applied writer for Undo, or null when the user cancelled the confirmation.
        internal ClientConfigurationWriter? WriteClients(IReadOnlyList<ClientProfile> selected, bool remote)
        {
            string ip = ""; int port = 0;
            if (remote && selected.Count > 0) { ip = AddressText; ReadEndpoint(out port, bind: true); }
            return WriteClients(selected, remote, ip, port);
        }

        // With the address the guide tested, whatever this page's own fields hold now.
        internal ClientConfigurationWriter? WriteClients(IReadOnlyList<ClientProfile> selected, bool remote, string ip, int port)
        {
            if (selected.Count == 0) throw new InvalidOperationException(Loc.Current["Config.SelectClientsFirst"]);
            if (remote) ConfigCore.Prefix(ip, port);
            var writer = ClientConfigurationWriter.Prepare(selected, remote, ip, port, root, SelectedVersion, TiaPathText);
            if (!(ConfirmClientWrite ?? ShowClientWriteConfirmation)(writer)) return null;
            ClientConfigurationWriter.Result result;
            try { result = writer.Apply(Append); }
            finally { writer.Record(FirstConnect, DateTimeOffset.UtcNow); }
            if (result.Errors.Count > 0)
                Report(new InvalidOperationException(Loc.Current.T("Config.SomeClientsNotSaved", string.Join("\n", result.Errors))));
            else SetStatus("Config.ClientsConfigured", result.Saved);
            return writer;
        }

        // Puts back the files of a write made through WriteClients and records the undone evidence.
        internal void UndoClients(ClientConfigurationWriter writer)
        {
            var errors = writer.Undo();
            writer.Record(FirstConnect, DateTimeOffset.UtcNow);
            if (errors.Count > 0) throw new InvalidOperationException(string.Join("\n", errors));
            SetStatus("Config.ClientsUndone");
        }

        internal FirstConnectStore FirstConnect { get; set; } = new();
        internal Func<ClientConfigurationWriter, bool>? ConfirmClientWrite { get; set; }

        private bool ShowClientWriteConfirmation(ClientConfigurationWriter writer)
        {
            var dialog = new ClientsWriteConfirmation(writer.Selected.Count,
                string.Join(Loc.Current["Config.ListSeparator"], writer.Selected.Select(x => x.DisplayName)), writer.FilesPreview, writer.MigrationPreview,
                writer.Remote);
            if (Window.IsVisible) dialog.Owner = Window;
            WorkbenchMessageBox.ShowModal(dialog);
            return dialog.DialogResult == true;
        }

        internal void RepairRemoteClients()
        {
            Guard(() => {
                Model.IsRemote = true;
                if (AddressText.Length == 0)
                    throw new InvalidOperationException(Loc.Current["Config.RelayNeedsConnection"]);
                var choices = Clients.ClientChoices;
                choices.SelectedItems.Clear();
                string endpoint = ReadEndpoint(out _) + "mcp";
                foreach (ClientProfile profile in choices.Items)
                    if (ClientProfiles.HasRemoteEntry(profile, endpoint)) choices.SelectedItems.Add(profile);
                WorkbenchCommands.Navigate.Execute("Clients", this);
                SaveClients(true);
            });
        }
        private async Task OnTestClient()
        {
            if (busy) return;
            try
            {
                string ip = AddressText; ReadEndpoint(out int port);
                SetBusy(true); SetStatus("Config.Testing");
                string metrics = "";
                string result;
                try { result = await Task.Run(() => ConfigCore.TestRemote(ip, port, value => metrics = value)); }
                finally { ProbeMetrics.Text = metrics; }
                lastTestResult = result; lastTestFailed = false; UpdateLastTest();
                Append(result);
                Notify(ToastKind.Success, LocalizedText.Literal(Loc.Current["Config.ConnectionOk"] + " · " + result));
            }
            catch (Exception ex) { lastTestResult = null; lastTestFailed = true; UpdateLastTest(); Report(ex); }
            finally { SetBusy(false); }
        }
    }
}
