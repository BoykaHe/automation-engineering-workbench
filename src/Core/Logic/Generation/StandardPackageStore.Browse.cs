using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace TiaMcp.Logic.Generation
{
    // Workbench reads: unlike Search, disabled component libraries are included and each card says whether the AI sees it.
    public sealed partial class StandardPackageStore
    {
        private const int MaximumBrowseMatches = 200;

        // Runs between the package walk and the second state read of List, Browse and LibraryCards.
        internal Action? BetweenLibraryReads { get; set; }

        /// <summary>All interface cards of one installed component library, enabled for the AI or not.</summary>
        public JsonObject LibraryCards(string id, string version)
        {
            var before = ReadLibraryState();
            var package = Find(id, version).Package;
            if (!IsComponentLibrary(package)) throw new ArgumentException("Only component libraries have interface cards.", nameof(id));
            BetweenLibraryReads?.Invoke();
            var state = AroundWalk(before, ReadLibraryState());
            var index = LibraryInterfaceIndexer.Index(package);
            var result = Summary(package);
            result["enabledForAi"] = state.Enabled(LibraryKey(package));
            result["cards"] = new JsonArray(index.Cards.Select(c => (JsonNode)c.Json.DeepClone()).ToArray());
            result["issues"] = IndexErrors(index.Errors);
            if (state.Error != null) result["stateError"] = state.Error;
            return result;
        }

        /// <summary>
        /// Searches the cards of installed component libraries with the fields and ranking of Search; an empty query lists every card.
        /// Each match carries enabledForAi.
        /// </summary>
        public JsonObject Browse(string query, bool includeDisabled = true)
        {
            string text = (query ?? "").Trim();
            if (text.Length > 200) throw new ArgumentException("query must contain at most 200 characters.", nameof(query));
            var terms = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var before = ReadLibraryState();
            var entries = Inventory().Where(e => IsComponentLibrary(e.Package)).ToArray();
            BetweenLibraryReads?.Invoke();
            var state = AroundWalk(before, ReadLibraryState());
            var issues = new JsonArray();
            var ranked = new List<(int Rank, LibraryCard Card, bool Enabled)>();
            foreach (var entry in entries)
            {
                bool enabled = state.Enabled(LibraryKey(entry.Package));
                if (!enabled && !includeDisabled) continue;
                var index = LibraryInterfaceIndexer.Index(entry.Package);
                if (index.Errors.Count != 0)
                {
                    issues.Add(new JsonObject { ["package"] = entry.Package.Manifest.Id, ["version"] = entry.Package.Manifest.Version,
                        ["enabledForAi"] = enabled, ["errors"] = IndexErrors(index.Errors) });
                    continue;
                }
                foreach (var card in index.Cards)
                {
                    var fields = SearchFields(card);
                    if (!terms.All(term => fields.Any(field => field.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0))) continue;
                    int rank = card.Name.Equals(text, StringComparison.OrdinalIgnoreCase) ? 0
                        : terms.All(term => card.Name.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0) ? 1 : 2;
                    ranked.Add((rank, card, enabled));
                }
            }
            var ordered = ranked.OrderBy(r => r.Rank).ThenBy(r => r.Card.PackageId, StringComparer.Ordinal).ThenBy(r => r.Card.Name, StringComparer.Ordinal)
                .ThenByDescending(r => r.Card.Version, SemVerComparer).ToArray();
            var matches = new JsonArray();
            foreach (var match in ordered.Take(MaximumBrowseMatches))
            {
                var card = match.Card.Json.DeepClone().AsObject();
                card["enabledForAi"] = match.Enabled;
                matches.Add(card);
            }
            var result = new JsonObject { ["query"] = text, ["matches"] = matches, ["total"] = ordered.Length,
                ["truncated"] = ordered.Length > MaximumBrowseMatches, ["issues"] = issues };
            if (state.Error != null) result["stateError"] = state.Error;
            return result;
        }
    }
}
