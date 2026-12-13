using System;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;

namespace TiaMcp.McpSdk
{
    // The current MCP C# SDK (ADR 0058) carries CallToolResult.StructuredContent as JsonElement?; the product builds, reads and edits it as JsonNode.
    // This is the only conversion between the two (ADR 0058 section 10). Structured() returns a detached copy: a caller that
    // edits it writes the edited node back with SetStructured. Both directions keep member order and the literal number text,
    // and the SDK re-escapes strings when it writes the element, so the wire bytes are those of the JsonNode.
    // The Workbench client and the net48 harness compile this file as a link; every other project reaches it through
    // TiaMcp.ToolPipeline.
    internal static class StructuredContentBoundary
    {
        internal static JsonNode? Structured(this CallToolResult result) => ToNode(result.StructuredContent);

        internal static void SetStructured(this CallToolResult result, JsonNode? content) => result.StructuredContent = ToElement(content);

        internal static void EditStructured(this CallToolResult result, Action<JsonNode> edit)
        {
            var content = result.Structured() ?? throw new InvalidOperationException("The result has no structured content.");
            edit(content);
            result.SetStructured(content);
        }

        internal static JsonElement? ToElement(JsonNode? content) => content == null ? null : JsonSerializer.SerializeToElement(content);

        internal static JsonNode? ToNode(JsonElement? content) => content is { ValueKind: not JsonValueKind.Undefined } element
            ? JsonNode.Parse(element.GetRawText())
            : null;
    }
}
