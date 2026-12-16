using System;

namespace TiaMcp.Adapters.Contracts
{
    // Thrown only by validation that finishes before the first native mutation, or (with a Condition) for a documented
    // Openness refusal such as EngineeringSecurityException that leaves the session unchanged (API audit 2026-10-19, F4).
    // Hosts use this type to distinguish a safe rejection from an uncertain call.
    public sealed class AdapterPreconditionException : InvalidOperationException
    {
        public bool IsArgument { get; }
        public string? ParamName { get; private set; }
        // Explicit precondition code (for example openness-access-denied) reported as PRECONDITION_FAILED details.condition.
        public string? Condition { get; private set; }

        public static AdapterPreconditionException OutputParentMissing(string parameter)
            => new AdapterPreconditionException("Output parent must already exist.", parameter, false) { Condition = "output-parent-missing" };

        public const string FolderNotWritableCondition = "tia-folder-not-writable";
        public static AdapterPreconditionException FolderNotWritable(string folder)
            => Failed("TIA Portal has no write access to the folder " + folder + ", so it could not write the export. Nothing in the project changed. "
                + "Move the product folder to a place where you can write without administrator rights (not Program Files), or set "
                + "TIA_MCP_DATA_DIRECTORY to such a folder. Then start the Workbench and the service again.", FolderNotWritableCondition, null);

        // The caller chose the folder of the export, so another folder is the fix.
        public static AdapterPreconditionException ExportFolderNotWritable(string folder)
            => Failed("TIA Portal has no write access to the folder " + folder + ", so it could not write the export. Nothing in the project changed. "
                + "Choose a folder where you can write without administrator rights, and call again.", FolderNotWritableCondition, null);

        public static AdapterPreconditionException NotFound(string message, string? parameter = null)
            => new AdapterPreconditionException(message, parameter, false) { Condition = "not-found" };

        public static AdapterPreconditionException Failed(string message, string condition, string? parameter)
            => new AdapterPreconditionException(message, condition: condition, innerException: null) { ParamName = parameter };

        // A selection can involve multiple public fields. Keep the worker's field list out of the user-facing message.
        public static AdapterPreconditionException InvalidArguments(string message, string parameters)
            => new AdapterPreconditionException(message) { ParamName = parameters };

        public AdapterPreconditionException(string message, string? parameter = null, bool isArgument = true, Exception? innerException = null)
            : base(new ArgumentException(message, parameter).Message, innerException)
        {
            // Preserve the existing runtime-specific message, including its optional parameter suffix.
            ParamName = parameter;
            IsArgument = isArgument;
        }

        public AdapterPreconditionException(string message, string condition, Exception? innerException)
            : this(message, null, false, innerException) { Condition = condition; }
    }
}
