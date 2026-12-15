using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using TiaMcp.Core.Protocol.Locations;

namespace TiaOpenness.Gui.Configuration
{
    // The steps of the setup guide on the Environment page. A role shows only its own steps; the names are stored in setup-wizard.json.
    public enum SetupWizardStep { Path = 1, Release, Framework, Membership, TiaUser, AllowList, Deployment, Finish, Endpoint, Service, Connect }

    // What this computer does: it runs TIA Portal and the AI client, it is the virtual machine that runs TIA Portal, it is the host
    // whose AI client uses that virtual machine, or it has no TIA Portal and shows the sample project.
    public enum SetupWizardRole { None, SameComputer, VirtualMachine, Host, Sample }

    // OneClick: the one-button setup was on screen instead of the steps. Files of 4.6.0 and 4.6.1 do not say.
    // Waiting: a click on the one-button setup that waits for the next sign-in.
    public sealed record SetupWizardState(SetupWizardRole Role, SetupWizardStep Step, bool Dismissed, bool AwaitingLogon, bool OneClick = false,
        OneClickWait? Waiting = null);

    // What the user agreed to with the click: who, for which answer, release and address, the changes the page had listed, and until when.
    // Changes is compared with the list of the new sign-in, so the setup never does more than was shown.
    public sealed record OneClickWait(string User, SetupWizardRole Role, string Release, string Address, string Port, string Changes, DateTimeOffset Until,
        string Computer = "");

    // The setup guide's place in data\config\setup-wizard.json under the data root: the computer's role,
    // the current step, whether the user put the guide away and whether the group step waits for a new Windows logon.
    // A missing file means the guide never ran (first launch). A local status file, never part of the audit chain; a damaged
    // file reads as a first launch and a failed save keeps the previous file.
    public sealed class SetupWizardStore
    {
        private const int FormatVersion = 2;
        private SetupWizardState? memory;
        // Null keeps the state in memory only (a window that does not load saved configuration).
        public string? FilePath { get; }

        public SetupWizardStore(string? filePath) { FilePath = filePath; }
        public static SetupWizardStore Default() => new(Path.Combine(DataLocations.Current.ConfigDirectory, "setup-wizard.json"));

        // The steps of a role, in order. Without a role only the question is shown.
        public static IReadOnlyList<SetupWizardStep> StepsOf(SetupWizardRole role) => role switch
        {
            SetupWizardRole.SameComputer => [SetupWizardStep.Path, SetupWizardStep.Release, SetupWizardStep.Framework, SetupWizardStep.Membership,
                SetupWizardStep.TiaUser, SetupWizardStep.AllowList, SetupWizardStep.Service, SetupWizardStep.Connect],
            SetupWizardRole.VirtualMachine => [SetupWizardStep.Path, SetupWizardStep.Release, SetupWizardStep.Framework, SetupWizardStep.Membership,
                SetupWizardStep.TiaUser, SetupWizardStep.AllowList, SetupWizardStep.Deployment, SetupWizardStep.Finish],
            SetupWizardRole.Host => [SetupWizardStep.Path, SetupWizardStep.Endpoint, SetupWizardStep.Connect],
            _ => [SetupWizardStep.Path],
        };

        public SetupWizardState? Load()
        {
            if (FilePath == null) return memory;
            try
            {
                if (!File.Exists(FilePath)) return null;
                if (JsonNode.Parse(File.ReadAllText(FilePath)) is not JsonObject root) return null;
                bool dismissed = (bool?)root["dismissed"] == true;
                // Format 1 did not ask what this computer is: ask again, and keep only whether the guide was put away.
                if ((int?)root["version"] == 1) return new SetupWizardState(SetupWizardRole.None, SetupWizardStep.Path, dismissed, false);
                if ((int?)root["version"] != FormatVersion) return null;
                string? name = (string?)root["step"];
                if (!Enum.TryParse<SetupWizardRole>((string?)root["role"], out var role) || !Enum.IsDefined(role)) role = SetupWizardRole.None;
                // Steps of the guide that wrote client configurations. It continues at the step that now comes first in their place.
                if (name is "Client" or "FirstConnection")
                    name = (role == SetupWizardRole.Host ? SetupWizardStep.Endpoint : SetupWizardStep.Service).ToString();
                if (!Enum.TryParse<SetupWizardStep>(name, out var step) || !StepsOf(role).Contains(step))
                    return new SetupWizardState(SetupWizardRole.None, SetupWizardStep.Path, dismissed, false);
                return new SetupWizardState(role, step, dismissed, (bool?)root["awaitingLogon"] == true,
                    (bool?)root["oneClick"] == true, Waiting(root["waiting"] as JsonObject, role));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException
                or FormatException)
            {
                /* swallow(probe-optional): the guide's state is advisory; a damaged file starts the guide again and is replaced on save */
                return null;
            }
        }

        private static OneClickWait? Waiting(JsonObject? mark, SetupWizardRole role)
        {
            string Text(string name) => (string?)mark?[name] ?? "";
            return mark != null && DateTimeOffset.TryParse(Text("until"), System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.RoundtripKind, out var until)
                ? new(Text("user"), role, Text("release"), Text("address"), Text("port"), Text("changes"), until,
                    Text("computer")) : null;
        }

        // False when the file could not be written.
        public bool Save(SetupWizardState state)
        {
            memory = state;
            if (FilePath == null) return true;
            var root = new JsonObject {
                ["version"] = FormatVersion, ["role"] = state.Role.ToString(), ["step"] = state.Step.ToString(), ["dismissed"] = state.Dismissed,
                ["awaitingLogon"] = state.AwaitingLogon, ["oneClick"] = state.OneClick };
            if (state.Waiting is { } waiting) root["waiting"] = new JsonObject {
                ["user"] = waiting.User, ["release"] = waiting.Release, ["address"] = waiting.Address, ["port"] = waiting.Port,
                ["changes"] = waiting.Changes, ["until"] = waiting.Until.ToString("O"), ["computer"] = waiting.Computer };
            try
            {
                ConfigCore.AtomicBytes(FilePath, ConfigCore.TextBytes(root.ToJsonString(new JsonSerializerOptions { WriteIndented = true })), null);
                return true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                /* swallow(probe-optional): the previous file stays whole; the guide keeps its place in memory for this session */
                Trace.TraceWarning("Setup guide state was not saved to " + FilePath + ": " + error.Message);
                return false;
            }
        }

        // A setup made before the guide existed: a saved service or connection of the Workbench. AI client files are not read.
        public static bool HasExistingSetup(string configDirectory)
        {
            try
            {
                return File.Exists(Path.Combine(configDirectory, "client.json"))
                    || Directory.Exists(configDirectory) && Directory.EnumerateFiles(configDirectory, "http-v*.json").Any();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                /* swallow(probe-optional): an unreadable folder only decides whether the first-launch notice appears */
                return false;
            }
        }
    }
}
