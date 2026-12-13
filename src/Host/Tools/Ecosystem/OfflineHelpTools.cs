using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Logic.Documentation;
using TiaMcp.Core.Protocol.V4;

namespace TiaMcp.ToolPipeline.ModelContextProtocol
{
    // Offline search over the installed TIA Portal help (<install>\Help\<culture>\*.zip) and the user's <data>/manuals. The install
    // root is found without the Openness option; the index is built on demand within its per-call budget. Read-only; no TIA calls.
    [McpServerToolType]
    internal sealed class OfflineHelpTools
    {
        private readonly string release;
        private readonly Func<string?> installRoot;
        private readonly Func<string> uiCulture;

        internal OfflineHelpTools(string release, Func<string?> installRoot, Func<string>? uiCulture = null)
        {
            this.release = release;
            this.installRoot = installRoot;
            this.uiCulture = uiCulture ?? (() => CultureInfo.CurrentUICulture.Name);
        }

        [McpServerTool(Name = "SearchOfflineHelp"),
                Description("[L1][Guide][READ] Search the locally installed TIA Portal help and the user's text manuals in data/manuals " +
                "(.md/.txt) by instruction, parameter, status code (16#80C4) or Chinese words. Returns ranked hits with title, chapter path " +
                "and a short excerpt. The first call builds a local index within a time budget; indexComplete=false means call again for " +
                "the rest. No TIA help: source=tiaHelp is RESOURCE_UNAVAILABLE, all returns manuals only. Offline; no Openness calls.")]
        public CallToolResult SearchOfflineHelp(
            [Description("Words to find, 1-256 characters: instruction or parameter names, status codes, or Chinese terms.")] string query,
            [Description("all searches TIA help and manuals; tiaHelp or manuals searches one.")] string source = "all",
            [Description("Help culture such as en-US or zh-CN; empty uses the UI culture if installed (zh-CN for Chinese queries), else en-US.")]
            string culture = "",
            [Description("Maximum hits, 1-50.")] int limit = 10)
        {
            JsonObject? data = null; Error? error = null;
            var outcome = Outcome.Succeeded; var execution = Execution.ReadOnly; var completeness = Completeness.Complete;
            var warnings = new List<Warning>();
            var cancellation = Cancellation.Value;
            try
            {
                // Arguments first, without touching the disk; then the install root, the data directory and the search.
                OfflineDocumentation.Validate(query, source, culture, limit);
            }
            catch (ArgumentException ex)
            {
                return Reply(null, new Error(ArgumentRefusal.Message(ex), new InvalidArgumentDetails(ex.ParamName ?? "", Array.Empty<string>())),
                    Outcome.RejectedBeforeOperation, Execution.NotStarted, Completeness.None, warnings);
            }
            string? root = source is "all" or "tiaHelp" ? installRoot() : null;
            OfflineDocumentation documentation;
            try { documentation = OfflineDocumentation.ForCurrentData(root, release); }
            catch (Exception ex) when (ex is ArgumentException || ex is IOException)
            {
                return Reply(null, DataDirectoryUnavailable(ex), Outcome.RejectedBeforeOperation, Execution.NotStarted, Completeness.None,
                    warnings);
            }
            try
            {
                var result = documentation.Search(query, source, Culture(culture, query, root), limit, cancellation);
                data = result.ToJson();
                if (result.Help is { HelpAvailable: false } help && source == "tiaHelp")
                {
                    error = new Error("TIA Portal help is not available: " + help.Reason + ".", new ResourceUnavailableDetails("tia-help"));
                    outcome = Outcome.ReadFailed; completeness = Completeness.None;
                }
                else if (result.Help is { HelpAvailable: true, IndexComplete: false })
                {
                    completeness = Completeness.Partial;
                    warnings.Add(new Warning(WarningCode.IncompleteData,
                        "The TIA help index is not complete yet; call again to search the remaining help files.",
                        new Dictionary<string, JsonElement>()));
                }
            }
            catch (OperationCanceledException ex) when (ex.CancellationToken == cancellation && cancellation.IsCancellationRequested)
            {
                // Represented by the stable V4 code without exception text; the help zips indexed so far are kept.
                data = null;
                error = new Error("The help search was cancelled; help files indexed so far are kept.", new CancelledDetails("offline-help"));
                outcome = Outcome.ReadFailed; completeness = Completeness.None;
            }
            catch (ArgumentException ex)
            {
                // The arguments were checked above; a remaining refusal comes from a path under the data directory.
                data = null; error = DataDirectoryUnavailable(ex);
                outcome = Outcome.ReadFailed; completeness = Completeness.None;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                data = new JsonObject { ["diagnostic"] = ex.Message };
                error = new Error("The local help or manuals could not be read.", new IoFailedDetails("offline-help", null));
                outcome = Outcome.ReadFailed; completeness = Completeness.None;
            }
            return Reply(data, error, outcome, execution, completeness, warnings);
        }

        // Set by the Foundation wrapper from the request's CancellationToken for the duration of one call.
        internal AsyncLocal<CancellationToken> Cancellation { get; } = new AsyncLocal<CancellationToken>();

        // The bundle data directory is missing or refused (UNC, network drive, link): it holds the help index and data/manuals.
        private static Error DataDirectoryUnavailable(Exception ex)
            => new Error("The data directory cannot hold the help index or manuals: " + ArgumentRefusal.Message(ex),
                new ResourceUnavailableDetails("data-directory"));

        private CallToolResult Reply(JsonObject? data, Error? error, Outcome outcome, Execution execution, Completeness completeness,
            List<Warning> warnings)
        {
            var envelope = Envelope.Create(data, error, new Meta(DateTimeOffset.UtcNow, release, "SearchOfflineHelp",
                Meta.Correlate(TiaMcp.Core.Protocol.Audit.AuditInvocation.CurrentRequestId), outcome, execution, BehaviorPolicy.NotApplicable,
                completeness, null, warnings));
            var reply = McpResult.From(envelope);
            return new CallToolResult { IsError = reply.IsError, StructuredContent = reply.StructuredContent,
                Content = new[] { new TextContentBlock { Text = reply.Content[0].Text } } };
        }

        // Explicit culture wins; otherwise zh-CN for a CJK query when installed, then the UI culture or its language, then en-US.
        private string Culture(string requested, string query, string? root)
        {
            if (requested.Length != 0) return requested;
            IReadOnlyList<string> installed = Array.Empty<string>();
            if (root != null)
            {
                try { installed = OfflineHelpIndex.InstalledCultures(root); }
                catch (Exception ex) when (ex is ArgumentException || ex is IOException || ex is UnauthorizedAccessException)
                {
                    /* swallow(env-probe): the search itself reports an unreadable or refused help location as helpReason. */
                }
            }
            return Resolve(query, installed, uiCulture());
        }

        internal static string Resolve(string query, IReadOnlyList<string> installed, string ui)
        {
            if (installed.Contains("zh-CN") && query.Any(c => c >= '\u3400' && c <= '\u9FFF' || c >= '\uF900' && c <= '\uFAFF')) return "zh-CN";
            if (installed.Contains(ui)) return ui;
            string language = ui.Split('-')[0];
            return installed.FirstOrDefault(c => language.Length != 0 && c.StartsWith(language + "-", StringComparison.Ordinal)) ?? "en-US";
        }
    }
}
