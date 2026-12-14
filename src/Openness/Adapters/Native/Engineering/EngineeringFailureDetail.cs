using System;
using System.Collections.Generic;
using System.Linq;
using Siemens.Engineering;
using TiaMcp.Adapters.Contracts;

namespace TiaMcp.Adapters.Native.Engineering;

// TIA can keep its reason in MessageData and DetailMessageData rather than in the outer exception message.
internal static class EngineeringFailureDetail
{
    internal static (string? Text, string? DetailText) Message(EngineeringException error)
    {
        var data = error.MessageData;
        return (data.Text, data.DetailText);
    }

    internal static (string? Text, string? DetailText)[] Details(EngineeringException error)
        => error.DetailMessageData.Select(detail => ((string?)detail.Text, (string?)detail.DetailText)).ToArray();

    internal static string Compose(string? text, string? detailText, IEnumerable<(string? Text, string? DetailText)> details)
        => NativeFailureText.Compose(text, detailText, details.SelectMany(detail => new[] { detail.Text, detail.DetailText }));

    // Redacted, without local paths and bounded to 4096 bytes. Other exceptions keep their bounded message.
    internal static string Diagnostic(Exception error)
    {
        if (error is not EngineeringException engineering) return NativeFailureText.BoundedDiagnostic(error);
        string composed;
        try { composed = NativeFailureText.Compose(null, null, Parts(engineering)); }
        catch (Exception) /* swallow(probe-optional): unreadable message data keeps the outer native message. */
        { return NativeFailureText.BoundedDiagnostic(error); }
        return Bounded(composed, error);
    }

    // The SDK's (string, Exception) constructor copies the inner text into the outer DetailMessageData. Start from the
    // outermost EngineeringException of the chain and append the base exception's text when it adds something.
    internal static string ChainDiagnostic(Exception error)
    {
        var cause = error.GetBaseException();
        EngineeringException? outer = null;
        for (var current = error; current != null && outer == null; current = current.InnerException) outer = current as EngineeringException;
        if (outer == null || ReferenceEquals(outer, cause)) return Diagnostic(cause);
        string composed;
        try
        {
            composed = NativeFailureText.Compose(null, null,
                Parts(outer).Concat(cause is EngineeringException inner ? Parts(inner) : new[] { cause.Message }));
        }
        catch (Exception) /* swallow(probe-optional): unreadable message data keeps the base native message. */
        { return Diagnostic(cause); }
        return Bounded(composed, cause);
    }

    private static IEnumerable<string?> Parts(EngineeringException error)
    {
        var (text, detailText) = Message(error);
        return new[] { string.IsNullOrWhiteSpace(text) ? error.Message : text, detailText }
            .Concat(Details(error).SelectMany(detail => new[] { detail.Text, detail.DetailText })).ToArray();
    }

    private static string Bounded(string composed, Exception fallback) => composed.Length == 0 ? NativeFailureText.BoundedDiagnostic(fallback)
        : NativeFailureText.BoundedLines(new[] { composed }, NativeFailureText.WithoutLocalPaths)[0];
}
