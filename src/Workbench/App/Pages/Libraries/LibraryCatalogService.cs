using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using TiaMcp.Core.Protocol.Locations;
using TiaMcp.Logic.Generation;

namespace TiaOpenness.Gui.Services;

/// <summary>Reads the component libraries of the standard package store in this process (ADR 0057); no session or TIA is needed.</summary>
internal sealed class LibraryCatalogService(Func<StandardPackageStore>? store = null) : ILibraryCatalog
{
    private static readonly string[] Sections = ["in", "out", "inOut", "static", "return"];
    private readonly Func<StandardPackageStore> _store = store ?? OpenStore;

    // The store of the hosts' StandardPackageStore.Create; the Workbench runs from another folder and finds the bundle its own way.
    private static StandardPackageStore OpenStore()
    {
        string bundle = BundleLayout.RequireWorkbenchRoot(AppContext.BaseDirectory);
        string data = DataLocations.Current.Root ?? throw new IOException("The bundle data directory is unavailable.");
        return new(BundleLayout.ResolvePath(bundle, "templates/standards"), Path.Combine(data, "standards"));
    }

    public LibraryInventory Read()
    {
        var data = _store().Libraries();
        var libraries = new List<ComponentLibrary>();
        var issues = new List<LibraryIssue>();
        foreach (var row in Objects(data["items"]))
        {
            // One package with unexpected content is an issue of its own; the others stay listed.
            try { libraries.Add(Library(row)); }
            catch (Exception error) when (error is not OutOfMemoryException) { issues.Add(new(row["path"]?.ToString() ?? "", error.Message)); }
        }
        issues.AddRange(Objects(data["invalid"]).Select(row => new LibraryIssue((string?)row["path"] ?? "", Messages(row["errors"]))));
        issues.AddRange(Objects(data["items"]).Where(row => Objects(row["issues"]).Any())
            .Select(row => new LibraryIssue((string?)row["path"] ?? "", Messages(row["issues"]))));
        return new(libraries, issues, data["stateError"] is JsonObject state
            ? new((string?)state["path"] ?? "", (string?)state["message"] ?? "", (bool?)data["stateDamaged"] == true) : null);
    }

    public LibraryMatches Search(string query)
    {
        var data = _store().Browse(query);
        return new(Objects(data["matches"]).Select(card => ((string?)card["package"] + "@" + (string?)card["version"], Text(card, "name"))).ToHashSet(),
            (bool?)data["truncated"] == true);
    }

    public LibraryBlockSource? ReadSource(ComponentLibrary library, string block, CancellationToken token)
        => _store().LibrarySource(library.Path, library.Id, library.Version, block, token);

    public void InstallDemo()
    {
        var packages = _store();
        var preview = packages.InstallDemoComponents(true, "");
        packages.InstallDemoComponents(false, (string)preview["planHash"]!);
    }

    public IReadOnlyList<LibraryPick> ReadPicks() => Picks(store => store.ReadPending());
    public IReadOnlyList<LibraryPick> AddPick(string reference) => Picks(store => store.AddPending(reference));
    public IReadOnlyList<LibraryPick> RemovePick(string reference) => Picks(store => store.RemovePending(reference));
    public IReadOnlyList<LibraryPick> ClearPicks() => Picks(store => store.ClearPending());

    private IReadOnlyList<LibraryPick> Picks(Func<StandardPackageStore, JsonObject> change)
    {
        var packages = _store();
        var list = change(packages);
        // The same reader the session state uses, with its size limit.
        var sent = Strings(StandardPackageStore.PendingForSession(packages.UserRoot)?["pending"]);
        return Objects(list["pending"]).Select(row => new LibraryPick(Text(row, "ref"), (bool?)row["available"] != true
            ? Text(row, "reason") switch { "block" => LibraryPickState.BlockMissing, "unreadable" => LibraryPickState.LibraryUnreadable,
                _ => LibraryPickState.LibraryOff }
            : sent.Contains(Text(row, "ref")) ? LibraryPickState.Sent : LibraryPickState.NotSent)).ToArray();
    }

    public void RepairSwitches() => _store().RepairLibraryState();

    private static ComponentLibrary Library(JsonObject row) => new(Text(row, "id"), Text(row, "version"), Languages(row["manifest"]?["title"]),
        (string?)row["manifest"]?["license"] ?? "", Text(row, "path"), (bool?)row["enabledForAi"] == true,
        Objects(row["cards"]).Select(Block).ToArray());

    private static LibraryBlock Block(JsonObject card)
    {
        var pins = new List<LibraryPin>();
        foreach (string section in Sections)
        {
            if (card["interface"]?[section] is JsonArray members)
                pins.AddRange(Objects(members).Select(pin => new LibraryPin(Text(pin, "name"), section, Text(pin, "type"), Languages(pin["comment"]))));
            else if (card["interface"]?[section] is JsonValue type) pins.Add(new("", section, type.ToString(), Languages(null)));
        }
        return new(Text(card, "ref"), Text(card, "name"), Text(card, "kind"), Text(card, "language"), Languages(card["title"]),
            Languages(card["description"]), pins, Strings(card["requires"]), Strings(card["unresolved"]), Contract(card["callContract"] as JsonObject),
            Strings(card["warnings"]).Count != 0);
    }

    private static LibraryCallContract Contract(JsonObject? contract) => contract == null ? LibraryCallContract.None
        : new((string?)contract["trigger"]?["pin"] ?? "", (string?)contract["trigger"]?["kind"] ?? "", Strings(contract["requiredObClasses"]),
            (contract["mutuallyExclusivePins"] as JsonArray ?? []).Select(Strings).ToArray(),
            (contract["recommendedDefaults"] as JsonObject ?? []).Select(pair => (pair.Key, pair.Value?.ToString() ?? "")).ToArray());

    private static string Text(JsonObject row, string field) => (string?)row[field] ?? "";
    private static IEnumerable<JsonObject> Objects(JsonNode? node) => (node as JsonArray ?? []).OfType<JsonObject>();
    private static IReadOnlyList<string> Strings(JsonNode? node) => (node as JsonArray ?? []).Select(item => item?.ToString() ?? "").ToArray();
    private static string Messages(JsonNode? errors) => string.Join(" ", Objects(errors).Select(error => Text(error, "message")).Distinct().Take(3));

    // A text is a plain string or one string per language tag; tags may differ only in case, then the first one counts.
    private static IReadOnlyDictionary<string, string> Languages(JsonNode? node) => node switch
    {
        JsonObject texts => texts.DistinctBy(text => text.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(text => text.Key, text => text.Value?.ToString() ?? "", StringComparer.OrdinalIgnoreCase),
        JsonValue text => new Dictionary<string, string> { [""] = text.ToString() },
        _ => new Dictionary<string, string>(),
    };
}
