using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using TiaOpenness.Core;
using TiaOpenness.Core.Environment;
using TiaOpenness.Gui.Configuration;
using TiaOpenness.Gui.Localization;
using TiaOpenness.Gui.Services;

namespace TiaOpenness.Gui.ViewModels;

// The first-connection step: the five stages of every client the Workbench configured on this computer.
public sealed partial class SetupWizardViewModel
{
    // A poll reads a bounded part of each journal file; this many reach the end of far larger files than the host keeps.
    private const int JournalPolls = 64;
    private IReadOnlyList<SetupWizardClientRow> _clientRows = [];
    private IReadOnlyList<(string Client, FirstConnectResult Result)> _evaluated = [];
    private bool _refreshAgain, _disposed, _evidenceRead;
    private volatile bool _journalIncomplete;
    private CallJournalReader? _reader;

    internal Func<IReadOnlyList<JsonObject>> Sessions { get; set; } = () =>
        new HostLifecycleService(TiaMcp.Core.Protocol.Locations.DataLocations.Current.WorkbenchDataDirectory, MainViewModel.AppVersion).SessionSnapshots();
    /// <summary>The journal directory; null is the installed one.</summary>
    internal string? JournalDirectory { get; set; }
    /// <summary>The client cards whose records are evaluated.</summary>
    internal Func<IReadOnlyList<ClientProfile>> Cards { get; set; } = ClientProfiles.Catalogue;

    public bool IsFirstConnection => _step == SetupWizardStep.FirstConnection;
    /// <summary>The view refreshes the evidence on a timer while this is true.</summary>
    internal bool EvidenceVisible => Active && IsFirstConnection;
    public IReadOnlyList<SetupWizardClientRow> ClientRows => _clientRows;
    public string Prompt => Loc.Current["Env.WizardPrompt"];
    public bool HostEvidence => IsFirstConnection && _role == SetupWizardRole.Host;
    public bool JournalIncomplete => IsFirstConnection && _journalIncomplete;

    /// <summary>Completes when the running evaluation and any refresh requested meanwhile are done.</summary>
    internal Task FirstConnectionRefresh { get; private set; } = Task.CompletedTask;
    internal int EvidenceReads { get; private set; }

    /// <summary>Evaluates the stages off the UI thread; does nothing while the step is not on screen.</summary>
    internal void RefreshFirstConnection()
    {
        if (!EvidenceVisible || _disposed) return;
        if (!FirstConnectionRefresh.IsCompleted) { _refreshAgain = true; return; }
        FirstConnectionRefresh = EvaluateClients();
    }

    private async Task EvaluateClients()
    {
        do
        {
            _refreshAgain = false;
            EvidenceReads++;
            bool host = _role == SetupWizardRole.Host;
            // The "port" check describes this computer's own HTTP service, not the one in the virtual machine.
            var port = host ? null : Finding("port");
            IReadOnlyList<(string, FirstConnectResult)>? evaluated = null;
            try { evaluated = await Task.Run(() => Evaluate(port, host)); }
            catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException)
            { _results[SetupWizardStep.FirstConnection] = error.Message; }
            if (_disposed) return;
            // The role can change while the files are read.
            if (evaluated != null && host == (_role == SetupWizardRole.Host)) { _evaluated = evaluated; _evidenceRead = true; }
            RefreshAll();
        }
        while (_refreshAgain && EvidenceVisible);
    }

    private IReadOnlyList<(string Client, FirstConnectResult Result)> Evaluate(EnvironmentFinding? port, bool host)
    {
        var records = FirstConnect.Load();
        var cards = Cards().Where(card => records.TryGetValue(FirstConnectStore.Key(card), out var record) && record.WrittenSha256 != null)
            .GroupBy(FirstConnectStore.Key, StringComparer.OrdinalIgnoreCase).ToArray();
        if (cards.Length == 0) return [];
        // With TIA Portal in a virtual machine the sessions and the call journal are there; this computer has no evidence of them.
        var sessions = host ? [] : Sessions();
        var calls = host ? [] : ReadCalls();
        var evaluated = cards.Select(group => (Client: string.Join(" / ", group.Select(card => card.DisplayName)),
            Result: FirstConnect.Evaluate(group.First(), port, sessions, calls, Now()))).ToArray();
        // Calls the reader did not reach or no longer holds cannot be told from calls that never happened.
        _journalIncomplete = !host && (_reader?.Behind == true || calls.Count >= CallJournalReader.MaximumCalls)
            && evaluated.Any(row => row.Result.Stages[4].Status == FirstConnectStatus.Unconfirmed);
        return evaluated;
    }

    // One reader for the whole run: each poll continues where the last one stopped, so a refresh reads only new lines.
    private IReadOnlyList<JournalCall> ReadCalls()
    {
        _reader ??= new CallJournalReader(JournalDirectory, live: false, initialRead: false);
        int polls = 0;
        do _reader.PollChangedFiles(); while (_reader.Behind && ++polls < JournalPolls);
        return _reader.Calls;
    }

    internal void Dispose() { _disposed = true; _reader?.Dispose(); }

    private SetupWizardClientRow ClientRow(string client, FirstConnectResult result)
    {
        bool host = _role == SetupWizardRole.Host, stale = result.Stages.Any(stage => stage.BeforeWrite);
        var stages = result.Stages.Select(stage => host && stage.Stage != FirstConnectStage.ConfigWritten ? HostCell(stage.Stage) : Cell(stage)).ToArray();
        string next = result.Stages[0].Status != FirstConnectStatus.Confirmed ? NextStepText(result.NextStep)
            : host ? Loc.Current["Env.WizardNextHost"] : NextStepText(stale ? FirstConnectNextStep.RestartClient : result.NextStep);
        return new(client, stages, next, !result.AttributionVerified
            && result.Stages.Any(s => s.Stage >= FirstConnectStage.SessionEstablished && s.Status == FirstConnectStatus.Confirmed));
    }

    // On the host only the probe of the previous step says anything about the service; the later stages stay unconfirmed here.
    private SetupWizardStageCell HostCell(FirstConnectStage stage) => stage == FirstConnectStage.ServiceReachable && _probe is { } probe
        ? new(StageName(stage), Loc.Current[probe.Ready ? "Env.WizardConfirmed" : "Env.WizardFailed"],
            probe.Ready ? FeatureTone.Success : FeatureTone.Warning, probe.Message)
        : new(StageName(stage), Loc.Current["Env.WizardUnconfirmed"], FeatureTone.Unchecked,
            Loc.Current[stage == FirstConnectStage.ServiceReachable ? "Env.WizardEndpointPending" : "Env.WizardEvidenceInVm"]);

    private static SetupWizardStageCell Cell(FirstConnectStageResult stage) => stage.BeforeWrite
        ? new(StageName(stage.Stage), Loc.Current["Env.WizardBeforeWrite"], FeatureTone.Warning, stage.Evidence)
        : new(StageName(stage.Stage), Loc.Current[stage.Status switch
        {
            FirstConnectStatus.Confirmed => "Env.WizardConfirmed",
            FirstConnectStatus.Failed => "Env.WizardFailed",
            _ => "Env.WizardUnconfirmed",
        }], stage.Status switch
        {
            FirstConnectStatus.Confirmed => FeatureTone.Success, FirstConnectStatus.Failed => FeatureTone.Warning, _ => FeatureTone.Unchecked,
        }, stage.Evidence);

    private static string StageName(FirstConnectStage stage) => Loc.Current[stage switch
    {
        FirstConnectStage.ConfigWritten => "Env.WizardStageConfig",
        FirstConnectStage.ServiceReachable => "Env.WizardStageService",
        FirstConnectStage.SessionEstablished => "Env.WizardStageSession",
        FirstConnectStage.ToolsListed => "Env.WizardStageTools",
        _ => "Env.WizardStageRead",
    }];

    // The FirstConnectNextStep names are the stable keys (WIZ-2); each maps to one string key named here.
    internal static string NextStepText(FirstConnectNextStep step) => step == FirstConnectNextStep.None ? "" : Loc.Current[step switch
    {
        FirstConnectNextStep.WriteConfig => "Env.WizardNextWriteConfig",
        FirstConnectNextStep.RewriteConfig => "Env.WizardNextRewriteConfig",
        FirstConnectNextStep.FreePort => "Env.WizardNextFreePort",
        FirstConnectNextStep.RestartClient => "Env.WizardNextRestartClient",
        FirstConnectNextStep.ReconnectClient => "Env.WizardNextReconnectClient",
        FirstConnectNextStep.ListTools => "Env.WizardNextListTools",
        FirstConnectNextStep.RunReadOnlyQuery => "Env.WizardNextRunReadOnlyQuery",
        _ => "Env.WizardNextCheckFailedRead",
    }];
}
