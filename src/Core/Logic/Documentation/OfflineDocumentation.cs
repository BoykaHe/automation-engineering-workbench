using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using TiaMcp.Core.Protocol.Locations;

namespace TiaMcp.Logic.Documentation
{
    public sealed class DocumentationSearchResult
    {
        public string Query { get; internal set; } = string.Empty;
        public string Source { get; internal set; } = string.Empty;
        public string Culture { get; internal set; } = string.Empty;
        // Null when the TIA help was not searched (source=manuals).
        public OfflineHelpBuildResult? Help { get; internal set; }
        public bool ManualsSearched { get; internal set; }
        public bool ManualsAvailable { get; internal set; }
        public List<DocumentationHit> Hits { get; } = new List<DocumentationHit>();
        public List<string> Warnings { get; } = new List<string>();

        public JsonObject ToJson()
        {
            var json = new JsonObject { ["query"] = Query, ["source"] = Source, ["culture"] = Culture };
            var notRun = new JsonArray();
            if (Help == null) notRun.Add("tiaHelp");
            else
            {
                json["helpAvailable"] = Help.HelpAvailable;
                if (!Help.HelpAvailable) json["helpReason"] = Help.Reason;
                if (Help.HelpAvailable) json["indexComplete"] = Help.IndexComplete;
                var index = new JsonObject {
                    ["zipsTotal"] = Help.ZipsTotal, ["zipsIndexed"] = Help.ZipsIndexed, ["zipsRead"] = Help.ZipsRead, ["pages"] = Help.Pages,
                    ["pagesLimit"] = Help.PagesLimit, ["indexBytes"] = Help.IndexBytes, ["indexBytesLimit"] = Help.IndexBytesLimit };
                if (Help.HelpAvailable && !Help.IndexComplete)
                {
                    index["reason"] = Help.IncompleteReason;
                    index["retryable"] = HelpIndexReason.Retryable(Help.IncompleteReason);
                }
                json["helpIndex"] = index;
            }
            if (ManualsSearched) json["manualsAvailable"] = ManualsAvailable;
            else notRun.Add("manuals");
            json["hits"] = new JsonArray(Hits.Select(h => (JsonNode)h.ToJson()).ToArray());
            if (notRun.Count != 0) json["notRun"] = notRun;
            if (Warnings.Count != 0) json["warnings"] = new JsonArray(Warnings.Select(w => (JsonNode)w!).ToArray());
            return json;
        }
    }

    // One search over the installed TIA help (OfflineHelpIndex) and <dataRoot>/manuals (ManualIndex), ranked together.
    // The caller supplies the install root (found without Openness) and the release; the index is built on demand within its budget.
    public sealed class OfflineDocumentation
    {
        public const int MaximumLimit = 50;
        public const int MaximumQueryLength = 256;
        private readonly string? installRoot;
        private readonly OfflineDocumentationLimits limits;

        public string ReleaseKey { get; }
        public string DataRoot { get; }
        public ManualIndex Manuals { get; }

        public OfflineDocumentation(string? installRoot, string releaseKey, string dataRoot, OfflineDocumentationLimits? limits = null)
        {
            this.installRoot = installRoot;
            this.limits = limits ?? new OfflineDocumentationLimits();
            ReleaseKey = TiaMcp.Versioning.TiaVersionCatalog.Get(releaseKey).Key;
            DataRoot = LocalPathGuard.RequireLocal(dataRoot, nameof(dataRoot));
            Manuals = new ManualIndex(Path.Combine(DataRoot, "manuals"), this.limits);
        }

        // The bundle data root (DataLocations.Current.Root), as used by the standard package store; the index size comes from the environment.
        public static OfflineDocumentation ForCurrentData(string? installRoot, string releaseKey, OfflineDocumentationLimits? limits = null)
            =>
                new OfflineDocumentation(installRoot, releaseKey, DataLocations.Current.Root
                    ?? throw new IOException("The bundle data directory is unavailable."), limits ?? OfflineDocumentationLimits.FromEnvironment());

        public OfflineHelpIndex Help(string culture) => new OfflineHelpIndex(installRoot, ReleaseKey, culture, DataRoot, limits);

        // Checks the search arguments without touching the disk. An empty culture is allowed here: the caller resolves it before Search.
        public static void Validate(string query, string source, string culture, int limit) => Terms(query, source, culture, limit);

        private static List<string> Terms(string query, string source, string culture, int limit)
        {
            if (string.IsNullOrWhiteSpace(query) || query.Length > MaximumQueryLength)
                throw new ArgumentException("Query must be 1-" + MaximumQueryLength + " characters.", nameof(query));
            if (source is not ("all" or "tiaHelp" or "manuals")) throw new ArgumentException("Use source all, tiaHelp or manuals.", nameof(source));
            if (culture == null || culture.Length != 0 && !OfflineHelpIndex.CulturePattern.IsMatch(culture))
                throw new ArgumentException("Use a culture such as en-US or zh-CN.", nameof(culture));
            if (limit < 1 || limit > MaximumLimit) throw new ArgumentException("Use a limit from 1 to " + MaximumLimit + ".", nameof(limit));
            var terms = HelpTokenizer.Distinct(query);
            if (terms.Count == 0) throw new ArgumentException("Query has no searchable words.", nameof(query));
            return terms;
        }

        // source: all | tiaHelp | manuals. A cancelled call stops between help zips, index segments or before the manuals.
        public DocumentationSearchResult Search(string query, string source = "all", string culture = "en-US", int limit = 10,
            CancellationToken cancellation = default)
        {
            var terms = Terms(query, source, culture, limit);
            var result = new DocumentationSearchResult { Query = query, Source = source, Culture = culture };
            var hits = new List<DocumentationHit>();
            if (source != "manuals")
            {
                if (limits.ConfigurationWarning != null) result.Warnings.Add(limits.ConfigurationWarning);
                var help = Help(culture);
                result.Help = help.Build(cancellation);
                hits.AddRange(help.Search(terms, limit, limits.MaximumExcerptCharacters, result.Help, cancellation));
                result.Warnings.AddRange(result.Help.Warnings);
            }
            if (source != "tiaHelp")
            {
                cancellation.ThrowIfCancellationRequested();
                result.ManualsSearched = true;
                var pages = Manuals.Load(result.Warnings);
                result.ManualsAvailable = pages.Count != 0;
                hits.AddRange(DocumentationRanking.Rank(pages, terms, limits.MaximumExcerptCharacters));
            }
            result.Hits.AddRange(DocumentationRanking.Order(hits).Take(limit));
            return result;
        }
    }
}
