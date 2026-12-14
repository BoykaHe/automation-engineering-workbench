namespace TiaMcp.Shared
{
    internal static class SessionBehavior
    {
        internal const string PortalRequired = "No TIA Portal is connected. Call ConnectPortal with an explicitly selected processId first.";
        // ISSUE-29: Openness has no project-close event. The worker detects a project closed in the TIA UI on the first failing project
        // call and refuses with this condition; the host then releases the binding.
        internal const string ProjectClosedCondition = "project-closed";
        internal const string ProjectClosed =
            "The bound project was closed in TIA Portal. Bind or open a project again (AttachOpenProject or OpenProject) to continue.";
        internal const string ProjectClosedDuringWrite = "The bound project was closed in TIA Portal during this write; whether TIA kept any part "
            + "of it is unknown. Reopen the project and inspect the target.";
        // The process lease refusals are authored admission text: the host passes them through to the caller.
        internal const string LeaseReserved =
            "TIA instance is already reserved by another MCP host, or its lease is inaccessible. End the holder's connection in its Workbench or MCP client, " +
                "then call ConnectPortal again. No attachment attempted.";
        internal static string LeaseReservedBy(int hostPid, string release)
            => "TIA instance is reserved by MCP host PID " + hostPid.ToString(System.Globalization.CultureInfo.InvariantCulture)
                + ", release " + release
                    + ". End the holder's connection in that host's Workbench or MCP client, then call ConnectPortal again. No attachment attempted.";
        internal static bool IsLeaseReserved(string message)
            => message == LeaseReserved || System.Text.RegularExpressions.Regex.IsMatch(message,
                @"\ATIA instance is reserved by MCP host PID [1-9][0-9]*, release ("
                + string.Join("|", System.Array.ConvertAll(TiaMcp.Adapters.Contracts.ReleaseRange.All, System.Text.RegularExpressions.Regex.Escape))
                + @")\. "
                + @"End the holder's connection in that host's Workbench or MCP client, then call ConnectPortal again\. No attachment attempted\.\z");
    }
}
