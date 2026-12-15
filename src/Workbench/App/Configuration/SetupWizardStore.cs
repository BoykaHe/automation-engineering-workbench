using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using TiaMcp.Core.Protocol.Locations;

namespace TiaOpenness.Gui.Configuration
{
    // The nine steps of the setup wizard on the Environment page, in order. The names are stored in setup-wizard.json.
    public enum SetupWizardStep { Path = 1, Release, Framework, Membership, TiaUser, AllowList, Deployment, Client, FirstConnection }

    public sealed record SetupWizardState(SetupWizardStep Step, bool Dismissed, bool AwaitingLogon, bool VirtualMachine);

    // The setup wizard's place in data\config\setup-wizard.json under the data root, next to first-connect.json: the current step,
    // whether the user put the wizard away, whether the group step waits for a new Windows logon, and the deployment choice.
    // A missing file means the wizard never ran (first launch). A local status file, never part of the audit chain; a damaged
    // file reads as a first launch and a failed save keeps the previous file.
    public sealed class SetupWizardStore
    {
        private const int FormatVersion = 1;
        private SetupWizardState? memory;
        // Null keeps the state in memory only (a window that does not load saved configuration).
        public string? FilePath { get; }

        public SetupWizardStore(string? filePath) { FilePath = filePath; }
        public static SetupWizardStore Default() => new(Path.Combine(DataLocations.Current.ConfigDirectory, "setup-wizard.json"));

        public SetupWizardState? Load()
        {
            if (FilePath == null) return memory;
            try
            {
                if (!File.Exists(FilePath)) return null;
                if (JsonNode.Parse(File.ReadAllText(FilePath)) is not JsonObject root || (int?)root["version"] != FormatVersion) return null;
                if (!Enum.TryParse<SetupWizardStep>((string?)root["step"], out var step) || !Enum.IsDefined(step)) return null;
                return new SetupWizardState(step, (bool?)root["dismissed"] == true, (bool?)root["awaitingLogon"] == true,
                    (string?)root["deployment"] == "vm");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException
                or FormatException)
            {
                /* swallow(probe-optional): the wizard state is advisory; a damaged file starts the wizard again and is replaced on save */
                return null;
            }
        }

        public void Save(SetupWizardState state)
        {
            if (FilePath == null) { memory = state; return; }
            var root = new JsonObject {
                ["version"] = FormatVersion, ["step"] = state.Step.ToString(), ["dismissed"] = state.Dismissed,
                ["awaitingLogon"] = state.AwaitingLogon, ["deployment"] = state.VirtualMachine ? "vm" : "local" };
            try { ConfigCore.AtomicBytes(FilePath, ConfigCore.TextBytes(root.ToJsonString(new JsonSerializerOptions { WriteIndented = true })), null); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                /* swallow(probe-optional): the previous file stays whole; the wizard keeps its place in memory for this session */
                Trace.TraceWarning("Setup wizard state was not saved to " + FilePath + ": " + error.Message);
            }
        }
    }
}
