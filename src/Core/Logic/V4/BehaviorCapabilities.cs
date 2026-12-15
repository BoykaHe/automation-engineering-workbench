using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Resources;
using System.Text.Json.Nodes;
using System.Text.Json;
using System.Text.RegularExpressions;
using TiaMcp.Core.Protocol.V4;

namespace TiaMcp.Logic.V4
{
    public static class BehaviorCapabilities
    {
        private static readonly Lazy<JsonObject> Catalog = new Lazy<JsonObject>(() =>
        {
            var resource = new ResourceManager("TiaMcp.Logic.ModelContextProtocol.ToolProfiles", typeof(BehaviorCapabilities).Assembly);
            return JsonNode.Parse(resource.GetString("Catalog", CultureInfo.InvariantCulture)!)!.AsObject();
        });

        // The same sentence ends most tool descriptions, so tool search leaves it out of the matched text.
        public const string VerificationNote =
            "real-machine verification status: see behaviorCapabilities; this does not change Workbench write approval.";
        public const string CurrentDisclosure = "Native behaviorPolicy=current; " + VerificationNote;

        public static string Describe(string release, string entry, string? description)
        {
            var text = TiaMcp.Logic.ToolUsageCatalog.ReleaseDescription(description ?? "", release);
            if (EntryPolicy(typeof(BehaviorCapabilities).Assembly, release, entry, BehaviorPolicy.NotApplicable) != BehaviorPolicy.Current) return text;
            text = AuthoredDisclosure.Replace(text, "");
            text = TrailingNote.Replace(text, ".");
            return text.TrimEnd() + " " + CurrentDisclosure;
        }

        // Every authored spelling gives way to the one appended sentence; a clause that says more than the policy keeps its words.
        private static readonly Regex AuthoredDisclosure = new Regex(
            @" *(?:(?:Native behaviorPolicy(?:=| remains )current|Current native policy|(?:Native|PLC path) policy remains current); +|(?<=[.\])] *))"
            + Regex.Escape(VerificationNote), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex TrailingNote = new Regex("; +" + Regex.Escape(VerificationNote),
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        // Discovery and envelope disclosure consume the same ledger-derived resource as selection.
        // Built once per release; every caller receives its own copy to attach to a response.
        public static JsonArray Table(Assembly product, string release) => (JsonArray)Tables.Get(release).DeepClone();

        private static readonly ProcessCache<string, JsonArray> Tables =
            new ProcessCache<string, JsonArray>(release => BuildTable(typeof(BehaviorCapabilities).Assembly, release), StringComparer.Ordinal);

        private static JsonArray BuildTable(Assembly product, string release)
        {
            return new JsonArray(Catalog.Value["behaviorPolicies"]!.AsArray().OfType<JsonObject>()
                .Where(r => (string?)r["releaseKey"] == release).Select(r =>
                {
                    string family = (string)r["family"]!;
                    return (JsonNode)new JsonObject { ["family"] = family,
                        ["state"] = Select(product, release, family) == BehaviorPolicy.SafeV4 ? "safe-v4" : "current",
                        ["l5"] = r["l5"]!.DeepClone(),
                        ["entries"] = new JsonArray(Catalog.Value["behaviorEntries"]!.AsArray().OfType<JsonObject>()
                            .Where(e => (string?)e["releaseKey"] == release && (string?)e["family"] == family)
                            .Select(e => (string)e["entry"]!).Distinct(StringComparer.Ordinal).OrderBy(e => e, StringComparer.Ordinal)
                            .Select(e => (JsonNode)JsonValue.Create(e)!).ToArray()) };
                }).ToArray());
        }

        public static Envelope Disclose(Envelope envelope, bool currentTarget = false)
        {
            var meta = Disclose(envelope.Meta, currentTarget);
            return ReferenceEquals(meta, envelope.Meta) ? envelope : new Envelope(4, envelope.Ok, envelope.Data, envelope.Error, meta);
        }

        private static Meta Disclose(Meta meta, bool currentTarget)
        {
            if (meta.ReleaseKey == null) return meta;
            // SafeV4 results already declare their policy. Shared admission/failure paths
            // still need disclosure even when they reject before reaching a tool body.
            var policy = currentTarget && meta.BehaviorPolicy != BehaviorPolicy.SafeV4 ? BehaviorPolicy.Current
                : EntryPolicy(typeof(BehaviorCapabilities).Assembly, meta.ReleaseKey, meta.Tool, meta.BehaviorPolicy);
            var existing = meta.Warnings.Where(w => w.Code == WarningCode.UnverifiedBehavior).ToArray();
            var warnings = meta.Warnings.Where(w => w.Code != WarningCode.UnverifiedBehavior).ToList();
            if (policy == BehaviorPolicy.Current)
            {
                var messages = existing.Select(w => w.Message).Where(message => message != CurrentDisclosure).Distinct(StringComparer.Ordinal).ToArray();
                var warning = existing.Length == 1 ? existing[0] : new Warning(WarningCode.UnverifiedBehavior,
                    messages.Length == 0 ? CurrentDisclosure : string.Join(" ", messages),
                    existing.SelectMany(w => w.Details).GroupBy(pair => pair.Key, StringComparer.Ordinal)
                        .ToDictionary(group => group.Key, group => group.First().Value, StringComparer.Ordinal));
                int index = meta.Warnings.TakeWhile(w => w.Code != WarningCode.UnverifiedBehavior).Count();
                warnings.Insert(Math.Min(index, warnings.Count), warning);
            }
            if (policy == meta.BehaviorPolicy && warnings.SequenceEqual(meta.Warnings)) return meta;
            return new Meta(meta.Timestamp, meta.ReleaseKey, meta.Tool, meta.RequestId, meta.Outcome, meta.Execution, policy, meta.Completeness, meta.Paging,
                    warnings, meta.ElapsedMs, meta.ApprovalWaitMs, meta.WorkerElapsedMs, meta.Stages);
        }

        // The ledger is an embedded resource, so a policy depends only on its key; repeat lookups reuse the first answer (ARCH-5C).
        private static readonly ProcessCache<(string Release, string Family), BehaviorPolicy> ReleasedPolicies =
            new ProcessCache<(string Release, string Family), BehaviorPolicy>(key => ReadReleased(key.Release, key.Family));
        private static readonly ProcessCache<(string Release, string Entry), (bool Found, string? Family)> EntryFamilies =
            new ProcessCache<(string Release, string Entry), (bool Found, string? Family)>(key => EntryFamily(key.Release, key.Entry));
        // Only (release, entry) pairs the ledger lists are cached, so caller-supplied names cannot grow the cache;
        // any other name has no ledger row and returns the caller's fallback directly, as before.
        private static readonly Lazy<HashSet<(string? Release, string? Entry)>> LedgerEntries = new Lazy<HashSet<(string? Release, string? Entry)>>(() =>
            new HashSet<(string? Release, string? Entry)>(Catalog.Value["behaviorEntries"]!.AsArray().OfType<JsonObject>()
                .Select(r => ((string?)r["releaseKey"], (string?)r["entry"]))));

        internal static int CachedEntryFamilies => EntryFamilies.Count;
        internal static bool IsLedgerEntry(string release, string entry) => LedgerEntries.Value.Contains((release, entry));

        private static (bool Found, string? Family) EntryFamily(string release, string entry) => Entry(release, entry) is { } record
            ? (true, (string?)record["family"]) : (false, null);

        public static BehaviorPolicy Released(string release, string family) => ReleasedPolicies.Get((release, family));

        private static BehaviorPolicy ReadReleased(string release, string family)
        {
            var record = Catalog.Value["behaviorPolicies"]!.AsArray().Single(r => (string?)r!["releaseKey"] == release && (string?)r["family"] == family)!;
            return (string?)record["state"] == "safe-v4" ? BehaviorPolicy.SafeV4 : BehaviorPolicy.Current;
        }

        private static JsonObject? Entry(string release, string entry) => Catalog.Value["behaviorEntries"]!.AsArray()
            .OfType<JsonObject>().Where(r => (string?)r["releaseKey"] == release && (string?)r["entry"] == entry)
            .OrderBy(r => (string?)r["family"] == "P6-FALLBACK" ? 1 : 0)
            .FirstOrDefault(r => Select(typeof(BehaviorCapabilities).Assembly, release, (string)r["family"]!) == BehaviorPolicy.SafeV4)
            ?? Catalog.Value["behaviorEntries"]!.AsArray().OfType<JsonObject>()
                .FirstOrDefault(r => (string?)r["releaseKey"] == release && (string?)r["entry"] == entry);

        public static BehaviorPolicy EntryPolicy(Assembly product, string release, string entry, BehaviorPolicy fallback)
        {
            if (!IsLedgerEntry(release, entry)) return fallback;
            var (found, family) = EntryFamilies.Get((release, entry));
            return !found ? fallback : Select(product, release, family!);
        }

        public static BehaviorPolicy Select(Assembly product, string release, string family) => Released(release, family);
    }
}
