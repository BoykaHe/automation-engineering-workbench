using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using TiaMcp.Logic.V4;

namespace TiaMcp.Logic.ModelContextProtocol
{
    /// <summary>
    /// The description a tool shows in tools/list. Every client pays for that text on every turn, so side notes and
    /// verification remarks are left out of it. GetToolUsage(toolName) and FindTools return the complete description, which holds each of them.
    /// Write the complete text at the tool and name the sentence here to keep it out of the list. Never name a sentence that says a call
    /// writes, deletes, goes online, needs approval or cannot be undone: the list must keep it.
    /// </summary>
    public static class ToolListText
    {
        // Labels of an implementation stage. The layer, domain and operation tags stay.
        private static readonly Regex StageLabels = new Regex(
            @"\[(?:(?:PLC foundation|offline candidate); native unverified|[a-z0-9-]+-(?:v\d+|candidate)"
            + @"|[a-z0-9-]+-v\d+; (?:ordinary PLC manual closed|manual reconciliation pending)"
            + @"|passive host candidate; upstream response incompatible|read-only Foundation readiness|external-source-plan-only)\] ?",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);

        // Exact wording, longest first where one entry contains another.
        internal static readonly IReadOnlyList<string> Notes = new[]
        {
            // Verification state
            BehaviorCapabilities.CurrentDisclosure,
            "V14 SP1–V21 official API-backed method source; native acceptance NOT RUN.",
            "V15.1–21 official API-backed method source; native acceptance NOT RUN.",
            "; V18 native acceptance NOT RUN",
            "; native acceptance NOT RUN",
            "Native acceptance NOT RUN.",
            "Syntax/content validity and native acceptance NOT RUN.",
            "Windows SDK/native unverified.",
            "Native unverified.",
            "; real-machine verification open",
            "Windows typed rebuild/real-machine verification open.",
            "Exact SDK/real-machine verification open.",
            "SDK/real-machine verification open.",
            "Target-installed Siemens XSD and TIA import validation have NOT RUN.",
            "Runtime XSD validation and native TIA import have NOT RUN.",
            ", with native CPU/firmware acceptance NOT RUN",
            "Native export branches retain behaviorPolicy=current.",
            "PID identity remains unverified.",

            // Shared by many tools
            " (Sample targets require binding; GetToolUsage explains this release's parameters and results.)",
            "Root behavior is unchanged when absent.",
            "Optional unitName selects an exact standard software unit on V16–V21; group paths are relative to its root.",
            "Exports use ExportOptions.None: TIA writes only modified and non-default values plus what a later import needs.",
            "Explicit swImportOptions and culture importOptions default empty and appear in preview; unsupported combinations return "
                + "UNSUPPORTED_CAPABILITY.",
            "data.evidence.targetState[].fingerprintStatus: "
                + "available|unsupported-release|unavailable|unavailable-inconsistent|not-applicable|not-read-blocked (dates and blockedReason). Backup "
                + "blockers: recoveryWarning/recoverySkipped.",
            "Existing Foundation budgets and output-release limits apply.",
            "; no lower-version compatibility or PLC program correctness is claimed",
            "; the supplied PublicAPI XSD covers interface fragments, not the whole document or CPU/type semantics",
            "Returns declarations in V4 data.items; malformed worker results are errors.",
            "Structural checks cover the entire registered catalog; registeredTools contains one bounded page. Retrieve the full roster using "
                + "offset/limit and meta.paging.nextOffset.",
            "GetSessionState lists unsettled request IDs.",
            "Returns a V4 envelope; inspect outcome, execution and completeness.",

            // Project and session
            "Recovery retains its path, holding TIA PID and process start time. Close on another TIA refuses and keeps the record. On the same holding "
                + "process, require IsPrimary=false; an absent exact path clears the record with data.secondaryProjectGone=true, including previews, and "
                + "Executed=false. A confirmed exited or replaced holder clears the record.",
            "The path, holder PID and start time survive worker recovery. A confirmed exited or replaced holder clears the record without starting TIA.",
            "An idle responsive worker can detach after an unknown outcome. An idle faulted worker can be stopped after its call has ended.",
            "Idle disconnect never starts a worker.",
            "A stopped lease holder leaves a record of unfinished calls for the next explicit connection.",
            "Separate OS start UTC is observation-only and may be unknown; no attach, launch or stable identity guarantee.",
            "Source steps use their own preview, compare approved deciding fields, inventories and witness constraints, fill only expectedPlanHash, "
                + "then use existing admission/precheck/hash checks/audit/worker lane and verify effects.",
            "Only expectedPlanHash is filled later from each tool's own matched preview. External sources use the root; generated blocks move to "
                + "declared groups.",
            "Unprovable readback conflicts; unavailable phases are skipped.",
            "Repository templates/standards is read-only; user packages live under bundle data/standards.",
            "The first call builds a local index within a time budget; indexComplete=false with helpIndex.retryable=true means call again for the "
                + "rest; retryable=false means a limit or the cache stops the index: the indexed part is searchable, and no hit does not mean the help is "
                + "not installed.",
            "Installed API/SDK, permission and native readiness remain not-probed. Native flags and automation-context options are unsupported.",

            // Blocks, types and tag tables
            "Files are tagTables-<hash>.xml; each objectPath maps to its file.",
            "Re-import each file with ImportPlcTagTable (folderPath = parent of objectPath), optionally through ApplyToolBatch, or use "
                + "ImportPlcProgramFromDirectory with the intended tagFolderPath.",
            "Preview=true and compileAfter=false defaults differ from upstream.",
            "V15.1+ uses GenerateBlockOption.None and reads native returned objects; V14 SP1 returns void natively. Its generatedObjects lists "
                + "observed additions and observedChanges also includes updates to existing objects.",
            "V14 SP1 network schemas are unsuffixed and reported as skipped; its Interface/v2 is supported. Uses exact namespace schema versions; "
                + "refuses DTDs and resolves schema includes only from the bounded supplied directory.",
            "Siemens schemas are not redistributed.",
            "State=Online means the PC is communicating with the physical CPU. State=Incompatible means online but firmware/config mismatch — download "
                + "required. State=NotReachable means network or IP configuration issue.",
            "The TIA Portal public API does not expose CPU operating mode — check the CPU front panel LEDs or HMI for RUN/STOP status.",

            // Offline builders
            "Only a PLC tag or a global DB member wired directly to a pin is used; parameters are not traced through blocks.",
            "Steps come only from the cards.",
            ": V20 withdraws this V21-format composer until an import of its output on V20 is verified",
            "Not safe for concurrently hostile filesystem mutation.",

            // Hardware and HMI
            "With hardware rules in an enabled component library, libraryMatches names the blocks their author recommends for a module.",
            "Any exact OrderNumber catalog row is admitted, including ET 200SP CPUs, other PLCs and HMI panels; family is a descriptive label only. No "
                + "approximate/default/family fallback, insertion probing or retries.",
            "Native Find has no server-side limit/cancellation. No insertion, compatibility probe, catalog repair or launch.",
            "Handles last 24 hours in this V4 session.",
        };

        // Long explanations of a limit the caller must know: the list says it in one sentence.
        internal static readonly IReadOnlyList<(string Full, string Listed)> Shortened = new[]
        {
            ("WinCC Unified: HmiSoftware is not compilable on its own, so the owning device is compiled (same as the TIA UI does) and hardware "
                + "diagnostics may appear alongside screen ones. Classic (Comfort/KTP): the HMI software itself is compiled.",
                "WinCC Unified: the whole owning device is compiled, including its hardware. Classic: only the HMI software."),
            ("An idle responsive attachment is detached and its process lease released before reset.",
                "Detaches the attached TIA Portal first."),
            ("The inventory hash and apply cover the entire selection.",
                "The hash and apply cover the whole selection, not only this page."),
            ("Plain ASCII is written without a BOM for ImportPlcExternalSource then GenerateBlocksFromExternalSource. Other text uses UTF-8 with BOM "
                + "to avoid Chinese mojibake; the tool importers refuse it. Import it manually in TIA: project tree → 'External source files' → 'Add new "
                + "external file', then right-click the source → 'Generate blocks from source'. This is also the fallback when XML block import rejects "
                + "another release's SimaticML tokens.",
                "The import tools accept only plain ASCII: text with other characters, such as Chinese comments, must be imported by hand in TIA Portal."),
            ("Freshness is checked before approval and the first write; approved runs have 4-hour/10000-step caps. Optional phases must include "
                + "dependencies.",
                "An approved run stops after 4 hours or 10000 steps."),
            ("Session memory keeps the latest 16 ordinary completions. For results over 16 MiB, data summarizes the original tool, outcome and error "
                + "code. Evicted ordinary results return NOT_FOUND. A separate history keeps 16 detached or unsettled completions, including unknown "
                + "outcomes. After eviction, only unread writes and unread unsettled IDs retain a summary until read. Inner unknown write IDs resolve to "
                + "their retained batch result.",
                "Only the latest 16 ordinary results are kept; older ones return NOT_FOUND."),
            ("Running calls, approval waits, Workbench sessions and worker-started portals stay protected.",
                "takeOver never takes running calls, approval waits, Workbench sessions or worker-started portals."),
            ("Known instruction names and the MC_ prefix are reserved; no block resolution.",
                "Instruction names and the MC_ prefix are reserved as block names."),
            ("Optional unitName or includeUnits covers standard software units V16–V21. Paths identify the unit; safety units and special ownership "
                + "are excluded.",
                "Safety units are excluded."),
        };

        public static string Listed(string? description)
        {
            string text = StageLabels.Replace(description ?? "", "");
            foreach (var (full, listed) in Shortened) text = text.Replace(full, listed);
            foreach (string note in Notes)
                for (int at = text.IndexOf(note, StringComparison.Ordinal); at >= 0; at = text.IndexOf(note, at, StringComparison.Ordinal))
                {
                    // Take one neighbouring space along. Spaces inside examples stay as written.
                    bool before = at > 0 && text[at - 1] == ' ' && note[0] != ' ';
                    bool after = !before && at == 0 && note.Length < text.Length && text[note.Length] == ' ';
                    text = text.Remove(before ? --at : at, note.Length + (before || after ? 1 : 0));
                }
            return text.Trim();
        }
    }
}
