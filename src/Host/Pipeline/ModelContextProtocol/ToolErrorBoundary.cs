using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace TiaMcp.McpSdk
{
    // ADR 0058, decision 3 of 2026-12-12: exceptions thrown by tools keep the MCP C# SDK 0.3.0-preview.4 wire.
    // The current SDK turns every exception except McpProtocolException into an isError result at its tools/call dispatch, and its
    // McpServerTool.Create tools no longer catch at all. 0.3 did the opposite for each kind:
    //   * McpServerTool subclasses and the tools/call handler: every exception was a JSON-RPC error; a coded McpException kept
    //     its code and message, an uncoded one was -32603 with its message, any other exception -32603 "An error occurred.".
    //     CallToolFilter restores that at the SDK boundary for every server the host builds.
    //   * McpServerTool.Create tools (DeclaredToolMetadata): the tool itself caught every exception and returned an isError
    //     text result, so wrappers above it saw a result, not an exception. Declared restores that around the created tool.
    // A cancelled call still propagates its OperationCanceledException, as in 0.3.
    internal static class ToolErrorBoundary
    {
        private const string UnexpectedMessage = "An error occurred.";

        // The JSON-RPC error code 0.3 attached to an McpException: its code when coded, InternalError when not.
        internal static McpErrorCode? LegacyErrorCode(this Exception error) => error switch
        {
            McpProtocolException coded => coded.ErrorCode,
            McpException => McpErrorCode.InternalError,
            _ => null,
        };

        // V4 evidence names the exception type. 0.3 coded exceptions were McpException; their McpProtocolException
        // replacements keep that name on the wire.
        internal static string LegacyTypeName(this Exception error) => error is McpProtocolException ? nameof(McpException) : error.GetType().Name;

        internal static McpRequestHandler<CallToolRequestParams, CallToolResult> CallToolFilter(
            McpRequestHandler<CallToolRequestParams, CallToolResult> next) => async (request, cancellationToken) =>
        {
            try
            {
                return await next(request, cancellationToken).ConfigureAwait(false);
            }
            catch (McpProtocolException) { throw; }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (McpException error) { throw new McpProtocolException(error.Message, error, McpErrorCode.InternalError); }
            catch (Exception error) { throw new McpProtocolException(UnexpectedMessage, error, McpErrorCode.InternalError); }
        };

        internal static McpServerOptions WithToolErrors(this McpServerOptions options)
        {
            options.Filters.Request.CallToolFilters.Add(CallToolFilter);
            return options;
        }

        internal static IMcpServerBuilder WithToolErrors(this IMcpServerBuilder builder)
            => builder.WithRequestFilters(filters => filters.AddCallToolFilter(CallToolFilter));

        internal static McpServerTool Declared(McpServerTool created) => new DeclaredTool(created);

        private sealed class DeclaredTool(McpServerTool inner) : McpServerTool
        {
            public override Tool ProtocolTool => inner.ProtocolTool;
            public override IReadOnlyList<object> Metadata => inner.Metadata;
            public override async ValueTask<CallToolResult> InvokeAsync(RequestContext<CallToolRequestParams> request,
                CancellationToken cancellationToken = default)
            {
                try
                {
                    return await inner.InvokeAsync(request, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    string name = request.Params?.Name ?? "";
                    return new CallToolResult
                    {
                        IsError = true,
                        Content = [new TextContentBlock
                        {
                            Text = error is McpException
                                ? $"An error occurred invoking '{name}': {error.Message}"
                                : $"An error occurred invoking '{name}'.",
                        }],
                    };
                }
            }
        }
    }
}
