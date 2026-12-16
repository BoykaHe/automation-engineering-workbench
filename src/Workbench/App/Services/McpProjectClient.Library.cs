using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace TiaOpenness.Gui.Services;

/// <summary>The package identity the operator confirms before the preview.</summary>
public sealed record LibraryIdentity(string PackageId, string Version);

/// <summary>A file of the package preview: its package path and SHA-256.</summary>
public sealed record LibrarySource(string Path, string Sha256);

/// <summary>An interface card of the package preview with one line per pin.</summary>
public sealed record LibraryCardPreview(string Name, string Kind, IReadOnlyList<string> Pins);

/// <summary>What the operator reviews before a component library is published.</summary>
public sealed record LibrarySaveReview(string PackageId, string Version, string TargetPath, string PlanHash, IReadOnlyList<string> Blocks,
    IReadOnlyList<LibrarySource> Sources, IReadOnlyList<LibraryCardPreview> Cards, IReadOnlyList<string> Warnings,
    IReadOnlyList<string> IndexErrors, IReadOnlyList<string> EmptyCards)
{
    internal static LibrarySaveReview From(JsonObject preview, string packageId, string version)
    {
        static string[] Strings(JsonNode? node) => (node as JsonArray ?? []).Select(n => n?.ToString() ?? "").ToArray();
        var cards = (preview["cards"] as JsonArray ?? []).OfType<JsonObject>().Select(card =>
        {
            var pins = new List<string>();
            foreach (var section in card["interface"] as JsonObject ?? [])
            {
                if (section.Value is JsonArray members)
                    pins.AddRange(members.OfType<JsonObject>().Select(pin => section.Key + " " + (string?)pin["name"] + " : " + (string?)pin["type"]));
                else if (section.Value is JsonValue value) pins.Add(section.Key + " : " + value);
            }
            return new LibraryCardPreview((string?)card["name"] ?? "", (string?)card["kind"] ?? "", pins);
        }).ToArray();
        var sources = (preview["sources"] as JsonArray ?? []).OfType<JsonObject>()
            .Select(file => new LibrarySource((string?)file["path"] ?? (string?)file["source"] ?? "", (string?)file["sha256"] ?? "")).ToArray();
        var indexErrors = (preview["indexErrors"] as JsonArray ?? []).OfType<JsonObject>()
            .Select(error => ((string?)error["path"] is { Length: > 0 } path ? path + ": " : "") + (string?)error["message"]).ToArray();
        return new((string?)preview["id"] ?? packageId, (string?)preview["version"] ?? version, (string?)preview["targetPath"] ?? "",
            (string?)preview["planHash"] ?? throw new InvalidDataException("The preview did not return the required plan hash."),
            Strings(preview["blocks"]), sources, cards, Strings(preview["warnings"]), indexErrors, Strings(preview["emptyCards"]));
    }
}

/// <summary>The staging directory after the closure loop and what stayed missing.</summary>
internal sealed record LibraryClosure(int Rounds, int Members, IReadOnlyList<string> Missing);

public sealed partial class McpProjectClient
{
    internal const int LibraryClosureRounds = 6;
    internal const int LibraryClosureMembers = 64;

    /// <summary>"存入外挂库" needs block and type export, the component library extractor and the PLC type inventory in the session.</summary>
    internal bool CanSaveToLibrary => Session.SessionKey != null && Session.ToolSchema("ExportPlcBlock") != null
        && Session.ToolSchema("ExportPlcType") != null && Session.ToolSchema("ExtractComponentLibrary") != null
        && Session.ToolSchema("ListPlcTypes") != null;

    /// <summary>The Libraries page switches a library through the package tool of the operator session.</summary>
    internal bool CanSwitchLibrary => Session.SessionKey != null && Session.ToolSchema("ManageStandardPackage") != null;

    /// <summary>Previews and applies the AI switch of one component library; approval and audit are the host's, as for any write.</summary>
    internal async Task SwitchLibraryAsync(string packageId, string version, bool enable)
    {
        var applied = await Write("ManageStandardPackage", new() { ["action"] = enable ? "enable" : "disable", ["packageId"] = packageId,
            ["version"] = version });
        if ((bool?)applied["executed"] != true || (bool?)applied["enabledForAi"] != enable)
        {
            var unconfirmed = new InvalidDataException(Localization.Loc.Current["Libraries.SwitchNotApplied"]);
            unconfirmed.Data[ApplyDispatched] = true;
            throw unconfirmed;
        }
    }

    /// <summary>
    /// Exports the selected blocks into the staging directory, then repeats the read-only candidate report of ExtractComponentLibrary and
    /// exports each missing closure member (blocks through <paramref name="blockPath"/>, PLC data types through ListPlcTypes and
    /// ExportPlcType) until nothing is missing, a round exports nothing new or a limit is reached. Every step runs against the first
    /// project binding the closure sees; a change of session, TIA process or project stops the closure with an error.
    /// </summary>
    internal async Task<LibraryClosure> ExportLibraryClosureAsync(string plc, IReadOnlyList<string> blockPaths, string exports,
        Func<string, string?> blockPath, CancellationToken token)
    {
        if (blockPaths.Count > LibraryClosureMembers)
            throw new InvalidOperationException(Localization.Loc.Current.T("Project.LibraryTooMany", LibraryClosureMembers));
        var pin = CurrentBinding();
        Directory.CreateDirectory(exports);
        int members = 0;
        foreach (string path in blockPaths)
        {
            token.ThrowIfCancellationRequested();
            pin = Pin(pin);
            await ExportBlockXmlAsync(plc, path, exports, null, stripVolatile: true, preservePath: true, pin);
            members++;
        }
        var attempted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int round = 1; ; round++)
        {
            token.ThrowIfCancellationRequested();
            var report = await Read("ExtractComponentLibrary", new() { ["sourceDirectory"] = exports, ["blockNames"] = Array.Empty<string>() },
                CancellationToken.None);
            var missing = (report["candidates"] as JsonArray ?? []).OfType<JsonObject>()
                .SelectMany(candidate => (candidate["missing"] as JsonArray ?? []).OfType<JsonObject>())
                .Select(item => (Name: (string?)item["name"] ?? "", Kind: (string?)item["kind"] ?? ""))
                .Where(item => item.Name.Length != 0).DistinctBy(item => item.Name, StringComparer.OrdinalIgnoreCase).ToArray();
            if (missing.Length == 0 || round == LibraryClosureRounds)
                return Closure(round, missing.Select(item => item.Name).ToArray());
            bool progress = false;
            foreach (var item in missing)
            {
                if (members >= LibraryClosureMembers) return Closure(round, missing.Select(m => m.Name).ToArray());
                // A member that one export did not resolve stays missing; exporting it again cannot help, and the host never overwrites.
                // PLC names are unique ignoring case across blocks and types, so the name alone identifies the member whatever kind
                // a later round reports.
                if (!attempted.Add(item.Name)) continue;
                token.ThrowIfCancellationRequested();
                pin = Pin(pin);
                // The extractor also reports a quoted FB data type (a multi-instance without a call) as a "type": a name that is no PLC
                // data type is looked up among the blocks.
                if (item.Kind == "type" && await FindPlcTypeAsync(plc, item.Name) is { } typePath)
                    await ExportTypeXmlAsync(plc, typePath, exports, pin);
                else if (blockPath(item.Name) is { } path)
                    await ExportBlockXmlAsync(plc, path, exports, null, stripVolatile: true, preservePath: true, pin);
                else continue;
                members++;
                progress = true;
            }
            if (!progress) return Closure(round, missing.Select(item => item.Name).ToArray());
        }

        // The staged exports are handed on only while the binding the closure started with still holds.
        LibraryClosure Closure(int round, string[] missing)
        {
            Pin(pin);
            return new(round, members, missing);
        }
    }

    private async Task<string?> FindPlcTypeAsync(string plc, string name)
    {
        var arguments = new Dictionary<string, object?> { ["softwarePath"] = plc };
        if (Supports("ListPlcTypes", "regexName")) arguments["regexName"] = "^" + Regex.Escape(name) + "$";
        var data = await Read("ListPlcTypes", arguments, CancellationToken.None);
        var match = (data["items"] as JsonArray ?? []).Select(Decode).OfType<JsonObject>()
            .FirstOrDefault(item => string.Equals((string?)item["name"], name, StringComparison.OrdinalIgnoreCase));
        return match == null ? null : (string?)match["path"] is { Length: > 0 } path ? path : Escape((string?)match["name"] ?? name);
    }

    private async Task<string> ExportTypeXmlAsync(string plc, string typePath, string directory, BindingPin? pin)
    {
        var arguments = new Dictionary<string, object?> { ["softwarePath"] = plc, ["typePath"] = typePath, ["exportPath"] = directory,
            ["preservePath"] = true };
        if (Supports("ExportPlcType", "stripVolatile")) arguments["stripVolatile"] = true;
        PrepareExportGroups(directory, typePath);
        var data = await WriteStep("ExportPlcType", arguments, pin);
        return (string?)data["outputFile"] ?? (string?)data["filePath"] ?? "";
    }

    private static Dictionary<string, object?> ExtractArguments(string exports, IReadOnlyList<string> names, string packageId, string version,
        bool dryRun) => new() { ["sourceDirectory"] = exports, ["blockNames"] = names.ToArray(), ["packageId"] = packageId, ["version"] = version,
            ["dryRun"] = dryRun };

    /// <summary>Previews the component library of the staged exports; a refusal throws with the host's message.</summary>
    internal async Task<LibrarySaveReview> PreviewLibraryAsync(string exports, IReadOnlyList<string> names, string packageId, string version)
        => LibrarySaveReview.From(await Read("ExtractComponentLibrary", ExtractArguments(exports, names, packageId, version, true),
            CancellationToken.None), packageId, version);

    /// <summary>Publishes the reviewed preview; the host's approval applies as for any write.</summary>
    internal async Task PublishLibraryAsync(string exports, IReadOnlyList<string> names, LibrarySaveReview review)
    {
        var arguments = ExtractArguments(exports, names, review.PackageId, review.Version, false);
        arguments["expectedPlanHash"] = review.PlanHash;
        var applied = await Read("ExtractComponentLibrary", arguments, CancellationToken.None);
        if ((bool?)applied["executed"] != true) throw new InvalidDataException(Localization.Loc.Current["Project.LibraryNotPublished"]);
    }
}
