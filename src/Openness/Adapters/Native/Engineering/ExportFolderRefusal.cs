using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TiaMcp.Adapters.Contracts;
using TiaMcp.Core.Protocol.Locations;

namespace TiaMcp.Adapters
{
    // TIA Portal names a missing write access only in localized text, so after a failed export the rights of the folder decide.
    internal static class ExportFolderRefusal
    {
        /// <summary>The refusal when TIA Portal has no write access to the caller's folder and the export left no file there, otherwise null.</summary>
        internal static AdapterPreconditionException? For(string output, Exception error)
        {
            // A PLC without text lists has nothing to export, whatever the folder.
            if (error is AdapterPreconditionException || HmiReadPolicy.ConnectionUnavailable(error)
                || error.GetBaseException().GetType().Name == "TextListNotFoundException") return null;
            return !File.Exists(output) && Path.GetDirectoryName(output) is string directory
                && DataLocations.Current.FolderTiaCannotWrite(directory) is string folder
                ? AdapterPreconditionException.ExportFolderNotWritable(folder) : null;
        }

        /// <summary>As <see cref="For"/>, after removing this call's staging folder. A staging folder that holds a file keeps the failure.</summary>
        internal static AdapterPreconditionException? ForStaged(string output, DirectoryInfo stage, Exception error)
        {
            if (For(output, error) is not { } refusal) return null;
            try
            {
                stage.Refresh();
                if (stage.Exists)
                {
                    if (stage.EnumerateFiles("*", SearchOption.AllDirectories).Any()) return null;
                    stage.Delete(true);
                }
                return refusal;
            }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) /* swallow(cleanup): a staging folder that stays is reported with the failure */
            { return null; }
        }

        /// <summary>The service itself cannot create a folder below one without write access; that is the same refusal.</summary>
        internal static void CreateDirectory(string directory) =>
            Run(Path.Combine(directory, "export"), () => Directory.CreateDirectory(directory));

        /// <summary>An export of SIMATIC SD documents into an existing folder that holds no file of this name.</summary>
        internal static T RunDocuments<T>(DirectoryInfo directory, string name, Func<T> export)
        {
            try { return export(); }
            catch (Exception error)
            {
                if (For(Path.Combine(directory.FullName, name + ".s7dcl"), error) is { } refusal && directory.GetFiles(name + ".*").Length == 0) throw refusal;
                throw;
            }
        }

        internal static T Run<T>(string output, Func<T> export)
        {
            try { return export(); }
            catch (Exception error)
            {
                if (For(output, error) is { } refusal) throw refusal;
                throw;
            }
        }

        // The fields of a documented refusal (HostBehavior.DocumentedRefusal).
        internal static void Record(AdapterPreconditionException refusal, IDictionary<string, object?> evidence)
        {
            evidence["status"] = "PreconditionFailed";
            evidence["precondition"] = refusal.Condition;
            evidence["refusal"] = refusal.Message;
            evidence["mayHaveChanged"] = false;
            evidence["mayHaveWrittenFiles"] = false;
        }

        internal static void ThrowRecorded(IDictionary<string, object?> evidence)
        {
            if (evidence.TryGetValue("precondition", out var condition) && Equals(condition, AdapterPreconditionException.FolderNotWritableCondition))
                throw AdapterPreconditionException.Failed((string)evidence["refusal"]!, AdapterPreconditionException.FolderNotWritableCondition, null);
        }
    }
}
