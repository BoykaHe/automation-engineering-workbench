using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Adapters.Native.Hmi;
#if OPENNESS_VCI_MODERN
using Siemens.Engineering;
#endif

namespace TiaMcp.Adapters.Native.Vci;

// One native export can affect both the mapping and workspace files before it throws.
internal sealed class VciExportAttempts
{
    internal int Issued { get; private set; }
    internal int ExportsIssued { get; private set; }
    internal int Unconfirmed { get; private set; }
    internal bool MappingProbeFailed { get; private set; }
    internal int MappedAfterFailure { get; private set; }
    internal int FilesWritten { get; private set; }
    private readonly HmiArray writtenAfterFailure = new();
    private int writtenFailureCount;
    private void RecordFailureFile(FileInfo file, string state)
    {
        if (++writtenFailureCount <= 40)
            writtenAfterFailure.Add(new HmiObject { ["fileName"] = file.Name, ["mappingState"] = state });
    }

#if OPENNESS_VCI_INITIAL
    private readonly List<string> disconnectedFileReasons = new();

    internal string RecordDisconnectedFile(string fileName, string difference)
    {
        var remedy = "Target file already exists: " + fileName
            + ". After an overwriting import, the old file belongs to the disconnected mapping of the same object. "
            + "Compare the file, back it up and remove it from the workspace, then connect again." + difference;
        if (disconnectedFileReasons.Count < 40) disconnectedFileReasons.Add(remedy);
        return remedy;
    }
#endif

    internal void AddFileEvidence(IDictionary<string, object?> meta)
    {
#if OPENNESS_VCI_INITIAL
        if (disconnectedFileReasons.Count > 0)
            meta["disconnectedFileReason"] = string.Join(" ", NativeFailureText.BoundedLines(disconnectedFileReasons, NativeFailureText.WithoutLocalPaths));
#endif
#if OPENNESS_VCI_MODERN
        if (formatEvidence.Count > 0)
        {
            meta["formatEvidence"] = formatEvidence;
            meta["formatEvidenceTruncated"] = formatEvidenceTruncated;
            if (formatEvidenceTruncated) meta["dataComplete"] = false;
        }
#endif
        if (FilesWritten > 0) meta["filesWritten"] = FilesWritten;
        if (writtenFailureCount > 0)
        {
            meta["writtenFilesAfterFailure"] = writtenAfterFailure;
            meta["writtenFilesAfterFailureTotal"] = writtenFailureCount;
        }
    }
    internal int UnsupportedContainers { get; private set; }
    internal int QueryRefusals { get; private set; }
    internal string? NativeMessage { get; private set; }

    internal void QueryRefused(Exception error)
    {
        QueryRefusals++;
        NativeMessage ??= Diagnostic(error);
    }

#if OPENNESS_VCI_MODERN
    private readonly HmiArray formatEvidence = new();
    private bool formatEvidenceTruncated;

    internal HmiObject? BeginFormat(int node, string kind)
    {
        if (formatEvidence.Count >= 64) { formatEvidenceTruncated = true; return null; }
        var row = new HmiObject {
            ["node"] = node, ["kind"] = kind, ["query"] = "not-queried", ["outcome"] = "failed", ["item"] = 0
        };
        formatEvidence.Add(row);
        return row;
    }

    // SDK exception constructors can flatten an inner error into message details, losing the cause's type.
    private static bool HasDetails(Exception error)
    {
        if (error is not EngineeringException sdk) return false;
        try { return sdk.DetailMessageData?.Count != 0 || !string.IsNullOrEmpty(sdk.MessageData.DetailText); }
        catch (Exception) /* swallow(probe-optional): unreadable details cannot prove a clean refusal. */
        { return true; }
    }

    private static string RefusalKind(Exception error) => error switch
    {
        EngineeringUserAbortException or OperationCanceledException => "aborted",
        EngineeringSecurityException or UnauthorizedAccessException or System.Security.SecurityException => "access-denied",
        _ when error.GetType() == typeof(EngineeringNotSupportedException) =>
            error.InnerException == null && !HasDetails(error) ? "not-supported" : "refused",
        _ when error.GetType() == typeof(EngineeringTargetInvocationException) => "target-invocation",
        _ when HmiReadPolicy.ConnectionUnavailable(error) => "disconnected",
        _ => "refused"
    };
#endif

    // No direct format on a container still permits a walk of its children. A null result stops this branch.
    internal IList<string>? ReadFormats(Func<IEnumerable<string>?> read, bool descendable, bool ungroupedDevice, Action<Exception> onRefusal,
        HmiObject? evidence = null, Action<Exception>? onUnsupported = null)
    {
        IEnumerable<string>? available = null;
        try
        {
            available = read();
#if OPENNESS_VCI_MODERN
            if (available == null) throw new InvalidOperationException("The VCI format query returned no result.");
#endif
            IList<string>? formats = available?.ToList();
            if (evidence != null) evidence["query"] = formats == null ? "refused" : formats.Count == 0 ? "empty" : "supported";
            return formats ?? Array.Empty<string>();
        }
        catch (Exception error)
        {
            bool walkChildren = descendable && !ungroupedDevice;
#if OPENNESS_VCI_MODERN
            // Only an explicit, direct refusal permits descent. This decision also applies past the evidence limit.
            var kind = RefusalKind(error);
            if (available != null && kind == "not-supported") kind = "refused";
            walkChildren &= kind == "not-supported";
            if (walkChildren && onUnsupported != null) onRefusal = onUnsupported;
            if (evidence != null)
            {
                evidence["query"] = kind;
                evidence["outcome"] = walkChildren ? "unsupported" : "failed";
                if (error.InnerException != null) evidence["cause"] = RefusalKind(error.InnerException);
                else if (HasDetails(error)) evidence["cause"] = "unclassified-detail";
            }
#endif
            if (walkChildren) UnsupportedContainers++;
            else QueryRefused(error);
            onRefusal(error);
            return walkChildren ? Array.Empty<string>() : null;
        }
    }

    internal bool ExportFileFirst(FileInfo file, Action seed, Action connect, Func<bool> freshMapping, Action<string> report,
        Func<bool>? matchesExisting = null)
    {
        bool issuedSeed = false;
        try
        {
            if (VciExportPolicy.TargetExists(file))
            {
                if (matchesExisting?.Invoke() != true) throw new IOException(VciExportPolicy.ExistingFile(file.Name));
            }
            else
            {
                issuedSeed = true;
                Issued++;
                ExportsIssued++;
                seed();
                FilesWritten++;
            }
        }
        catch (Exception error)
        {
            if (!NativeRefusalProbe.AllowsRefusalProof(error))
            {
                if (issuedSeed) Unconfirmed++;
                MappingProbeFailed = true;
            }
            NativeMessage = NativeFailureText.BoundedDiagnostic(error);
            report("FAILED: " + NativeMessage);
            if (issuedSeed && File.Exists(file.FullName))
            {
                FilesWritten++;
                report("file present after refused export: " + file.Name);
                RecordFailureFile(file, "absent");
            }
            report("no mapping created");
            return false;
        }
        string mappingState = "unknown";
        bool Lookup()
        {
            bool present = freshMapping();
            mappingState = present ? "present" : "absent";
            return present;
        }
        bool mapped = Export(connect, Lookup, report,
            () => VciSyncTarget.ConnectSnapshot(file.DirectoryName!, Path.GetFileNameWithoutExtension(file.Name)),
            stopOnUncertainWrite: true, reusingExistingFile: !issuedSeed);
        if (!mapped)
        {
            if (issuedSeed) RecordFailureFile(file, mappingState);
            if (mappingState == "absent") report("mapping absent after failed export");
            if (issuedSeed) report("file written: " + file.Name);
        }
        return mapped;
    }

    internal bool ExportToWorkspace(string root, string stem, Action write, Func<bool> freshMapping, Action<string> report,
        Func<IDisposable?>? checkTarget = null)
        => Export(write, freshMapping, report, () => VciSyncTarget.ConnectSnapshot(root, stem), checkTarget: checkTarget);

    internal bool Export(Action write, Func<bool> freshMapping, Action<string> report,
        Func<(string Name, long Length, DateTime Modified)[]?>? snapshot = null, bool stopOnUncertainWrite = false,
        Func<IDisposable?>? checkTarget = null, bool reusingExistingFile = false)
    {
        var before = snapshot?.Invoke();
        IDisposable? lease;
        try { lease = checkTarget?.Invoke(); }
        catch (Exception error)
        {
            NativeMessage = NativeFailureText.BoundedDiagnostic(error);
            report("FAILED: " + NativeMessage);
            MappingProbeFailed = !NativeRefusalProbe.AllowsRefusalProof(error);
            return false;
        }
        using var heldTarget = lease;
        Issued++;
        if (!reusingExistingFile && lease == null) ExportsIssued++;
        Unconfirmed++;
        try { write(); }
        catch (Exception error)
        {
            NativeMessage = Diagnostic(error);
            report("FAILED: " + NativeMessage);
            if (stopOnUncertainWrite && !NativeRefusalProbe.AllowsRefusalProof(error))
            {
                MappingProbeFailed = true;
                return false;
            }
            bool mapped;
            try { mapped = freshMapping(); }
            catch (Exception probeError)
            {
                MappingProbeFailed = true;
                report("mapping lookup failed after export: " + Diagnostic(probeError));
                return false;
            }
            if (mapped)
            {
                MappedAfterFailure++; Unconfirmed--;
                report("mapping present after failed export; inspect workspace files");
            }
            else if (before != null && snapshot!() is { } after && before.SequenceEqual(after)) Unconfirmed--;
            return false;
        }
        Unconfirmed--;
        return true;
    }

    internal static string Diagnostic(Exception error) => NativeFailureText.BoundedDiagnostic(error.GetBaseException());
}
