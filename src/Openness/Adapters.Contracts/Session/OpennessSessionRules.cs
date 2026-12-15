using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace TiaMcp.Adapters.Contracts
{
    // Explicit precondition codes for documented Openness refusals (API audit 2026-10-19, F4/F2).
    // Each code is used only on the releases whose SDK has the exception type; the adapter maps the type, these rules word it.
    public static class OpennessRefusals
    {
        public const string AccessDenied = "openness-access-denied";          // EngineeringSecurityException, all eight
        public const string MissingProducts = "missing-products";             // MissingProductsException, V18-V21
        public const string LicenseNotFound = "license-not-found";            // LicenseNotFoundException, V17-V21
        public const string MultiuserRefused = "multiuser-refused";           // Multiuser.MultiuserException, V17-V21
        public const string UmacCredentialsRequired = "umac-credentials-required";
        public const string ProjectVersionRequired = "project-version-required"; // EngineeringProjectVersionException, V21.1
        public const string ProjectNotVisible = "project-not-visible";       // process names a project, the composition is empty

        public const string FirewallGuidance = "Allow this application in the TIA Portal Openness access dialog (Yes, or Yes to all), "
            + "or have an administrator add the worker executable to HKLM\\SOFTWARE\\Siemens\\Automation\\Openness\\AllowList "
            + "(the Workbench environment check 'Openness AllowList' shows the expected entries); the Windows user must also be a member of 'Siemens TIA " +
                "Openness'.";

        private static readonly Regex LicenceWords = new Regex(@"licen[csz]|lizenz|许可", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
            TimeSpan.FromSeconds(1));

        // For a refused device or module. Only TIA's own exception type or text names a licence as the reason (V21.1, 2026-12-15:
        // a missing licence refused every CPU and HMI panel while the interface modules of the same project were created).
        public static string LicenceHint(Exception? cause, string reason)
        {
            for (var current = cause; current != null; current = current.InnerException)
                if (current.GetType().Name == "LicenseNotFoundException" || LicenceWords.IsMatch(current.Message)) return LicenceNamed;
            return LicenceWords.IsMatch(reason) ? LicenceNamed
                : " A missing licence is one possible cause when TIA refuses a device or module: check TIA Portal for a licence message.";
        }

        private const string LicenceNamed = " TIA names a licence: install or activate it in the Automation License Manager, then call again.";

        public static string Message(string code, string operation, bool credentialsGiven, string? nativeMessage)
        {
            string text;
            switch (code)
            {
                case AccessDenied:
                    text = operation == "open" || operation == "retrieve"
                        ? (credentialsGiven
                            ? "TIA Portal refused access to the protected project with the given UMAC credentials (EngineeringSecurityException). Check " +
                                "umacUserName, umacPassword and umacUserType (Project or Global). "
                            : "TIA Portal refused access (EngineeringSecurityException). If the project is protected by UMAC user management, pass " +
                                "umacUserName and umacPassword (and umacUserType Project or Global); the password is converted to SecureString and never " +
                                "logged or echoed. ")
                            + "Otherwise the Openness firewall denied this application: " + FirewallGuidance
                        : "TIA Portal Openness denied access to this application (EngineeringSecurityException). " + FirewallGuidance;
                    break;
                case MissingProducts:
                    text =
                        "TIA Portal lacks a mandatory product, optional product or support package that this project needs (MissingProductsException). " +
                        "Install the products the project lists in TIA Portal, then retry.";
                    break;
                case LicenseNotFound:
                    text =
                        "TIA Portal found no licence for this operation (LicenseNotFoundException). Install or activate the licence it names (Automation " +
                        "License Manager), then retry.";
                    break;
                case MultiuserRefused:
                    text =
                        "The multiuser server refused the request (MultiuserException). Check the server alias, the server project, its locks and the local " +
                        "session, then retry.";
                    break;
                case UmacCredentialsRequired:
                    text =
                        "The project is protected by UMAC user management and TIA Portal asked for credentials. Pass umacUserName and umacPassword " +
                        "(umacUserType Project or Global); the password is converted to SecureString and never logged or echoed.";
                    break;
                case ProjectVersionRequired:
                    text =
                        "TIA Portal would have to save this project or library as a new version, and this server never upgrades it (" +
                        "EngineeringProjectVersionException). To keep the original version, work with the TIA Portal release that wrote it. To upgrade, " +
                        "save it as the new version in TIA Portal yourself; the older release cannot open it afterwards.";
                    break;
                case ProjectNotVisible:
                    text =
                        "The selected TIA Portal process reports this project path, but its Projects composition is empty. TIA Portal hides a project from " +
                        "Openness when products the project needs are missing; check the products installed in TIA Portal.";
                    break;
                default: throw new ArgumentException("Unknown Openness refusal code: " + code, nameof(code));
            }
            string suffix = code == ProjectNotVisible ? ""
                : code == ProjectVersionRequired ? " Nothing was saved; unsaved changes stay open and this session stays usable."
                : operation == "retrieve"
                    ? " TIA Portal reported the refusal: no project was opened and this session stays usable; the new destination directory may hold files " +
                    "written before the refusal."
                : " TIA Portal reported the refusal, so nothing was changed and this session stays usable.";
            return text + suffix + (string.IsNullOrWhiteSpace(nativeMessage) ? "" : " TIA: " + Bound(nativeMessage!));
        }

        private static string Bound(string text)
        {
            string flat = string.Join(" ", text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()));
            return flat.Length <= 600 ? flat : flat.Substring(0, 600) + " ...";
        }

        public static AdapterPreconditionException Exception(string code, string operation, bool credentialsGiven, Exception native)
            => new AdapterPreconditionException(Message(code, operation, credentialsGiven, native.Message), code, native);
    }

    // TiaPortal.Confirmation / Notification / Disposed handling (F17). The download-prompt rule applies: a confirmation that
    // no approved plan answers is refused and recorded. Cancel keeps the most state; No can discard (for example "save first?").
    public static class PortalDialogPolicy
    {
        public static readonly string[] RefusalOrder = { "Cancel", "Abort", "No", "NoToAll" };
        public const int Capacity = 32;

        public static string? RefusingChoice(IEnumerable<string> offered)
        {
            var set = new HashSet<string>(offered, StringComparer.Ordinal);
            return RefusalOrder.FirstOrDefault(set.Contains);
        }

        public static string? Answer(IEnumerable<string> offered)
        {
            var choices = offered.ToArray();
            return RefusingChoice(choices) ?? (choices.Length == 1 && choices[0] == "Ok" ? "Ok" : null);
        }

        public const int MaximumReportBytes = 2048;
        private const int MinimumCaptionCharacters = 64, MinimumRuleCharacters = 64, MinimumTextCharacters = 1;
        private const int MinimumDetailCharacters = 0, MinimumMetadataCharacters = 0;
        public static string Report(Dictionary<string, object?> record)
        {
            ReportField Field(string name, int minimum) => new ReportField(record.TryGetValue(name, out var value) ? value as string : null, minimum);
            var kind = Field("event", MinimumMetadataCharacters);
            var utc = Field("utc", MinimumMetadataCharacters);
            var caption = Field("caption", MinimumCaptionCharacters);
            var text = Field("text", MinimumTextCharacters);
            var detail = Field("detailText", MinimumDetailCharacters);
            var answer = Field("answer", MinimumMetadataCharacters);
            var rule = Field("rule", MinimumRuleCharacters);
            var choices = new List<ReportField>();
            string Line() => "TIA_MCP_DIALOG {\"event\":" + kind.Json + ",\"utc\":" + utc.Json + ",\"caption\":" + caption.Json
                + ",\"text\":" + text.Json + ",\"detailText\":" + detail.Json + ",\"choices\":[" + string.Join(",", choices.Select(c => c.Json))
                + "],\"answer\":" + answer.Json + ",\"rule\":" + rule.Json + "}";

            // Every escaped field is ASCII, so the rendered minimums and punctuation have an exact wire cost.
            int remaining = MaximumReportBytes - Line().Length;
            if (record.TryGetValue("choices", out var offered) && offered is string[] names)
                foreach (var name in names)
                {
                    var choice = new ReportField(name, MinimumMetadataCharacters);
                    int cost = choice.Json.Length + (choices.Count == 0 ? 0 : 1);
                    if (cost > remaining) break;
                    choices.Add(choice);
                    remaining -= cost;
                }
            // Spend the unreserved bytes in priority order. Detail loses bytes first, followed by text.
            foreach (var field in new[] { kind, utc, answer }.Concat(choices).Concat(new[] { caption, rule, text, detail }))
                field.Expand(ref remaining);
            return Line();
        }

        private sealed class ReportField
        {
            private readonly string value;
            internal string Json { get; private set; }
            internal ReportField(string? value, int minimum)
            {
                this.value = value ?? "";
                Json = Quote(minimum, MaximumReportBytes);
            }
            internal void Expand(ref int remaining)
            {
                if (remaining == 0) return;
                int budget = Json.Length + remaining;
                Json = Quote(int.MaxValue, budget);
                remaining = budget - Json.Length;
            }
            private string Quote(int characters, int bytes)
            {
                var output = new StringBuilder("\"");
                for (int i = 0; i < value.Length && characters-- > 0; i++)
                {
                    char c = value[i];
                    bool pair = char.IsSurrogatePair(value, i);
                    int cost = pair ? 12 : c < ' ' || c > '~' ? 6 : c == '"' || c == '\\' ? 2 : 1;
                    if (output.Length + cost + 1 > bytes) break;
                    if (cost >= 6)
                    {
                        output.Append("\\u").Append(((int)c).ToString("x4"));
                        if (pair) output.Append("\\u").Append(((int)value[++i]).ToString("x4"));
                    }
                    else
                    {
                        if (cost == 2) output.Append('\\');
                        output.Append(c);
                    }
                }
                return output.Append('"').ToString();
            }
        }

        public static void Record(List<Dictionary<string, object?>> records, Dictionary<string, object?> record)
        {
            lock (records)
            {
                records.Add(record);
                if (records.Count > Capacity) records.RemoveRange(0, records.Count - Capacity);
            }
        }

        public static Dictionary<string, object?>[] Snapshot(List<Dictionary<string, object?>> records)
        { lock (records) return records.Select(r => new Dictionary<string, object?>(r)).ToArray(); }
    }
}
