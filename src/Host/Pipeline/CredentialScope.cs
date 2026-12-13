using System;
using TiaMcp.Adapters.Contracts;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using ModelContextProtocol.Protocol;
using TiaMcp.Logic.V4;
using TiaMcp.Core.Protocol.Audit;
using TiaMcp.Core.Protocol.V4;
using TiaMcp.Core.Protocol;
using Matcher = TiaMcp.Shared.CallJournalPayload.CredentialMatcher;
using TiaMcp.Shared;
using TiaMcp.McpSdk;

namespace TiaMcp.ToolPipeline.ModelContextProtocol;

internal sealed class CredentialScope : IDisposable
{
    internal const string PreviewWarning = "Workbench credential not resolved in preview";
    private static readonly AsyncLocal<CredentialScope?> Current = new();
    private readonly CredentialScope? previous;
    private readonly ApprovalOutcome? approval;
    private Matcher? matcher;

    private CredentialScope(ApprovalOutcome? outcome)
    {
        previous = Current.Value;
        approval = outcome;
        Current.Value = this;
    }

    internal static CredentialScope? Enter(ApprovalOutcome? outcome)
        => outcome?.Credentials == null && Current.Value == null ? null : new(outcome);

    public void Dispose()
    {
        approval?.ClearCredentials();
        matcher?.ForgetPlaintext();
        matcher = null;
        Current.Value = previous;
    }

    // Only leaf dispatchers call this. Wrappers pass the reference form down to the approved leaf.
    internal static Error? Resolve(string tool, JsonElement input, bool preview,
        out Dictionary<string, string>? fields, out bool previewed)
    {
        fields = null;
        previewed = false;
        if (!CredentialParameters.AcceptsReferences(tool)) return null;
        bool readOnly = preview || McpServer.IsReadOnlyApprovalPreview || AuditInvocation.IsReadOnlyPreview;
        var refs = CredentialParameters.ReadReferences(tool, input, "", out var invalid, readOnly ? HostBehavior.ValidatePasswordAction : null);
        if (invalid != null) return new Error(ArgumentRefusal.Message(invalid), new InvalidArgumentDetails(invalid.ParamName!, []));
        if (refs.Length == 0) return null;
        previewed = readOnly;
        var scope = Current.Value;
        var grant = scope?.approval;
        var values = grant?.Credentials;
        if (!previewed)
        {
            if (grant is not { Disabled: false, Reason: null, Delegated: false } || grant.Request.Tool != tool || values == null
                || grant.Request.CredentialReferences is not { } names || values.Count != names.Length
                || names.Any(name => !values.ContainsKey(name) || !refs.Any(field => field.Name == name))
                || refs.Any(field => !names.Contains(field.Name, StringComparer.Ordinal)))
                return new Error("Enter every referenced credential in the Workbench approval card.", new ConfirmationRequiredDetails(null));
            string action = input.TryGetProperty("action", out var operation) && operation.ValueKind == JsonValueKind.String ? operation.GetString()! : "";
            foreach (var (pointer, name) in refs)
            {
                if (ValidValue(tool, action, pointer, values[name])) continue;
                grant.ClearCredentials();
                return McpServer.InvalidInput(pointer);
            }
            scope!.matcher = new Matcher(refs.Select(field => values[field.Name]));
#if TOOL_PIPELINE_HOST
            TiaMcp.FoundationHost.LateCalls.UseCredentialMatcher(scope.matcher);
#endif
        }
        fields = new(StringComparer.Ordinal);
        foreach (var (pointer, name) in refs)
            fields[pointer.Substring(1)] = previewed ? "" : values![name];
        if (!previewed) grant!.ClearCredentials();
        return null;
    }

    internal static Matcher? CurrentMatcher => Current.Value?.matcher;

    private static bool ValidValue(string tool, string action, string pointer, string value)
    {
        if (value is not { Length: >= 1 and <= 1024 }) return false;
        try
        {
            if (tool == "ManageDeviceUsers" && action is "create" or "setPassword")
                TiaMcp.Logic.Siemens.HardwareNetworkLogic.RequirePassword(value, "password");
            else if (tool == "ManagePlcSafety")
                SafetyPolicy.ValidatePassword(action, value);
            else if (tool == "ManagePlcBlockProtection" && action is "protect" or "unprotect")
                TiaMcp.Logic.Siemens.PlcBlockServicesLogic.RequireProtectionPassword(value);
            HostBehavior.ValidatePasswordAction(tool, action, pointer.Substring(1), value);
            return true;
        }
        catch (ArgumentException) /* swallow(privacy): expose only the referenced parameter, never the typed credential. */
        { return false; }
    }

    internal static CallToolResult Finish(CallToolResult result, bool previewed = false, IEnumerable<string>? previewFields = null)
    {
        var body = previewed ? result.Structured() : null;
        if (body?["meta"]?["warnings"] is JsonArray warnings)
        {
            // A valid reference was dispatched as an empty string. Preserve failures on all other inputs.
            var error = body["error"];
            bool unresolved = previewFields != null && (string?)error?["code"] == "INVALID_ARGUMENT"
                && CredentialParameters.OnlyReferencedFields(error["details"], previewFields.Select(key => "/" + key));
            bool warned = warnings.Any(item => (string?)item?["message"] == PreviewWarning);
            if (warned && !unresolved) return Scrub(result, CurrentMatcher);
            if (unresolved)
                body["error"] = JsonNode.Parse(V4Json.Serialize(new Error("The Workbench credential is resolved at dispatch.",
                    new PreconditionFailedDetails("workbench-credential-required", null, (string?)error!["details"]?["parameter"]))));
            if (!warned)
                warnings.Add(new JsonObject { ["code"] = "NATIVE_WARNING", ["message"] = PreviewWarning, ["details"] = new JsonObject() });
            result.SetStructured(body);
            var blocks = result.Content.ToArray();
            if (blocks.FirstOrDefault() is TextContentBlock first)
            {
                blocks[0] = new TextContentBlock { Text = body.ToJsonString(), Meta = first.Meta, Annotations = first.Annotations };
                result.Content = blocks;
            }
            else if (!warned) result.Content = [.. blocks, new TextContentBlock { Text = PreviewWarning }];
        }
        return Scrub(result, Current.Value?.matcher);
    }

    internal static CallToolResult Scrub(CallToolResult result, Matcher? matcher)
    {
        if (matcher == null) return result;
        return new CallToolResult
        {
            IsError = result.IsError, StructuredContent = StructuredContentBoundary.ToElement(matcher.Scrub(result.Structured())),
            Meta = matcher.Scrub(result.Meta)?.AsObject(),
            Content = result.Content.Select(block => ScrubBlock(block, matcher)).ToArray()
        };
    }

    private static ContentBlock ScrubBlock(ContentBlock block, Matcher matcher)
    {
        if (block is TextContentBlock text) return new TextContentBlock { Text = matcher.ScrubBlock(text.Text),
            Meta = matcher.Scrub(text.Meta)?.AsObject(), Annotations = text.Annotations };
        if (block is not EmbeddedResourceBlock) return block;
        var options = global::ModelContextProtocol.McpJsonUtilities.DefaultOptions;
        var node = JsonSerializer.SerializeToNode(block, options)!.AsObject();
        if (node["resource"] is JsonObject resource && (string?)resource["blob"] is string blob)
        {
            resource.Remove("blob");
            var safe = matcher.Scrub(node)!;
            byte[] bytes = Convert.FromBase64String(blob);
            bool ContainsEcho(Encoding encoding, int offset = 0)
            {
                string decoded = encoding.GetString(bytes, offset, bytes.Length - offset);
                return matcher.ScrubBlock(decoded) != decoded;
            }
            bool echo = matcher.Scrub(blob) != blob || ContainsEcho(Encoding.UTF8)
                || bytes.Length >= 8 && (ContainsEcho(Encoding.Unicode) || ContainsEcho(Encoding.BigEndianUnicode)
                    || ContainsEcho(Encoding.Unicode, 1) || ContainsEcho(Encoding.BigEndianUnicode, 1));
            safe["resource"]!["blob"] = echo ? "" : blob;
            return safe.Deserialize<ContentBlock>(options)!;
        }
        return matcher.Scrub(node)!.Deserialize<ContentBlock>(options)!;
    }
}
