using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace TiaMcp.Adapters.Contracts;

// Pure decisions for device creation (decided 2026-10-19 for CreateDevice, CreateHardwareDevice, CreateHardwareCatalogDevice,
// CreateGsdDevice and the BuildProjectScaffold addDevice step): create only the requested type identifier, version and name with
// one CreateWithItem call. No firmware-version stepping, no alternative type from a list and no renaming retries. A refusal is
// typed (AdapterPreconditionException) and lists the hardware-catalog candidates so the caller can choose again. The native
// adapter supplies the observed catalog rows and device inventories; nothing here touches a Siemens object.
public static class DeviceCreationRules
{
    public const int CandidateListLimit = 12;
    public const string NoCatalogRow = "No catalog row matches the selection. Run SearchHardwareCatalog and copy the article number and version "
        + "from the same row, preserving spaces.";

    // Issue #30: one spelling statement for an article number, shared by PlugDeviceItem (HardwareModules.cs) and device creation.
    // The tool descriptions (ModulesTools.cs, HardwareDevicesTools.cs, ToolMetadata.Parameters.cs) repeat it as literal text.
    public const string OrderNumberExactSpelling = "the exact catalog article number, with its spaces (e.g. '6ES7 221-3BD30-0XB0'), "
        + "or a full TypeIdentifier";
    public const string OrderNumberSpelling = OrderNumberExactSpelling + "; a number that differs only in spaces or in catalog "
        + "wildcard positions is answered with the matching TypeIdentifiers";

    // Issue #30: catalog article numbers carry lower-case 'x' for positions the catalog leaves open (PM240-2
    // '6SL3210-1PE21-1ULx'); such a position accepts any letter or digit of the requested number. Upper-case 'X' is a literal
    // ('6ES7 221-3BD30-0XB0'). Spaces are ignored on both sides; every other position, '-' included, must agree ignoring case.
    public static bool ArticleNumberMatches(string catalogArticle, string requested)
    {
        string catalog = (catalogArticle ?? "").Replace(" ", "");
        string wanted = (requested ?? "").Replace(" ", "");
        if (catalog.Length == 0 || catalog.Length != wanted.Length) return false;
        for (int i = 0; i < catalog.Length; i++)
        {
            if (char.ToUpperInvariant(catalog[i]) == char.ToUpperInvariant(wanted[i])) continue;
            if (catalog[i] == 'x' && char.IsLetterOrDigit(wanted[i])) continue;
            return false;
        }
        return true;
    }

    // The candidates are only listed in a refusal (the first CandidateListLimit, then "; ..."); the caller passes one back as the
    // exact TypeIdentifier (no guessed type).
    public static List<string> WildcardCandidates(IEnumerable<(string? Article, string? TypeIdentifier)> rows, string requested)
        => rows.Where(row => !string.IsNullOrWhiteSpace(row.TypeIdentifier) && ArticleNumberMatches(row.Article ?? "", requested))
            .Select(row => row.TypeIdentifier!).Distinct(StringComparer.Ordinal).OrderBy(type => type, StringComparer.Ordinal).ToList();

    // Filters of the read-only search behind the wildcard candidates, built as the native SearchHardwareCatalog builds them for the
    // space-free article number: the whole number, then its tokens of three or more characters. Used on a refusal path only.
    public static IReadOnlyList<string> WildcardSearchFilters(string requested)
    {
        var raw = (requested ?? string.Empty).Replace(" ", "").Trim();
        var tokens = raw.Split(new[] { ' ', '\t', ',', ';', '/', '\\', '-', '_' }, StringSplitOptions.RemoveEmptyEntries);
        return new[] { raw }.Concat(tokens.Where(token => token.Length >= 3)).Where(filter => filter.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    // Refusal sentence for the wildcard candidates of a device creation; empty when there are none. The sentence names no parameter,
    // so the compatibility aliases (CreateDevice, CreateHardwareCatalogDevice) forward it unchanged.
    public static string WildcardCandidateText(IReadOnlyList<string> candidates)
        => candidates == null || candidates.Count == 0 ? ""
            : " Catalog entries whose article number matches (catalog 'x' = any letter or digit): " + List(candidates)
                + "; pass one of these TypeIdentifiers with version empty.";

    public static string AmbiguousCatalogRows(string identifierParameter, string? versionParameter)
        => "Several catalog rows match the selection. Choose the desired variant in SearchHardwareCatalog and pass the exact typeIdentifier "
            + "from that same row in " + identifierParameter + (versionParameter == null ? "." : " with an empty " + versionParameter + ".");

    // Worker catalog replies are arrays. The count on a returned row describes the full deduplicated search.
    public sealed class GsdMatch : HardwareGsdCandidate
    {
        public int TotalMatches { get; set; }
    }

    public static List<GsdMatch> GsdPage(List<GsdMatch> matches, string keyword, int limit)
    {
        var page = matches.OrderByDescending(c => string.Equals(c.TypeIdentifier, keyword, StringComparison.Ordinal))
            .ThenByDescending(c => c.Score ?? 0).ThenBy(c => c.Source).ThenBy(c => c.Description).Take(limit).ToList();
        foreach (var match in page) match.TotalMatches = matches.Count;
        return page;
    }

    public static void RequireUnifiedPanelVersion(string identifier, string version, int portalMajor)
        => RequireUnifiedPanelVersion(identifier, version, portalMajor, reportTypeIdentifier: false);

    public static void RequireUnifiedPanelVersion(string identifier, string version, int portalMajor, bool reportTypeIdentifier,
        string? portalVersion = null)
    {
        var text = (identifier ?? "") + "/" + (version ?? "");
        if (text.Replace(" ", "").IndexOf("6AV2128-", StringComparison.OrdinalIgnoreCase) < 0) return;
        // Only the catalog's version token is safe to include in the refusal. The identifier can carry unrelated suffixes.
        var match = Regex.Match(text, @"/(V?(\d+)\.\d+)(?:\.\d+){0,2}", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        if (!match.Success) return;
        if (int.TryParse(match.Groups[2].Value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture,
            out var selectedMajor) && selectedMajor == portalMajor) return;
        // V21 and V21.1 share major 21; the exact catalog version of a V21.1 panel is not confirmed on a real machine.
        portalVersion ??= portalMajor.ToString(System.Globalization.CultureInfo.InvariantCulture);
        string panelVersion = portalMajor + (portalVersion.IndexOf('.') < 0 ? ".0.0.0" : ".x");
        if (reportTypeIdentifier)
            throw new AdapterPreconditionException("WinCC Unified panel version " + match.Groups[1].Value + " does not match TIA Portal V" + portalVersion
                + ": on the real machine a Unified Comfort panel created with a /20.0.0.0 identifier made TIA Portal V21 exit (NonRecoverable). Use the " +
                    "catalog entry ending in /"
                    + panelVersion + " (SearchHardwareCatalog); no create attempted.", "typeIdentifier");
        throw new AdapterPreconditionException("The selected Unified panel version " + match.Value.Substring(1) + " does not match this TIA Portal release. "
            + "Select version " + panelVersion + " in " + (portalMajor >= 18 ? "SearchHardwareCatalog." : "the installed hardware catalog."),
            isArgument: false);
    }

    public static bool IsFullTypeIdentifier(string value)
    {
        var text = (value ?? string.Empty).Trim();
        return text.StartsWith("OrderNumber:", StringComparison.Ordinal) || text.StartsWith("GSD:", StringComparison.Ordinal);
    }

    // OrderNumber:<article>[/<version>] from the caller's article number and version, without rewriting either. TIA documents that
    // the firmware version may be omitted only for a module with no or a single installed version, so an empty version is passed on.
    public static string RequestedTypeIdentifier(string orderNumber, string version, string orderParameter, string versionParameter)
    {
        var order = (orderNumber ?? string.Empty).Trim();
        var requestedVersion = (version ?? string.Empty).Trim();
        if (order.Length == 0)
            throw new AdapterPreconditionException(orderParameter + " is required: " + OrderNumberSpelling + ". No family default device is created.",
                    orderParameter);
        if (IsFullTypeIdentifier(order))
        {
            if (requestedVersion.Length != 0)
                throw new AdapterPreconditionException("A full TypeIdentifier already contains its version; pass " + versionParameter + " empty.",
                        versionParameter);
            return order;
        }
        return requestedVersion.Length == 0 ? "OrderNumber:" + order : "OrderNumber:" + order + "/" + requestedVersion;
    }

    // BuildProjectScaffold spec check for one device: null when the spec names exactly one type, otherwise the refusal text.
    public static string? SpecProblem(string mlfb, string version, string mlfbKey, string versionKey)
    {
        if (string.IsNullOrWhiteSpace(mlfb))
            return mlfbKey + " is required: the exact article number with " + versionKey
                + ", or the full TypeIdentifier from SearchHardwareCatalog. No family default device is created.";
        return IsFullTypeIdentifier(mlfb) && !string.IsNullOrWhiteSpace(version)
            ? "A full TypeIdentifier in " + mlfbKey + " already contains its version; leave " + versionKey + " empty." : null;
    }

    // Keyword tools create only when keyword equals one ranked candidate's TypeIdentifier (ordinal). Otherwise the ranked
    // identifiers are returned in a typed refusal; no candidate is tried.
    public static string ExactCandidate(IEnumerable<string?> rankedTypeIdentifiers, string keyword, string source, string note = "")
        => ExactCandidate(rankedTypeIdentifiers, keyword, source, note, CandidateListLimit, null);

    public static string ExactCandidate(IEnumerable<string?> rankedTypeIdentifiers, string keyword, string source, string note,
        int candidateLimit, int? totalMatches)
    {
        var requested = (keyword ?? string.Empty).Trim();
        var rows = (rankedTypeIdentifiers ?? Enumerable.Empty<string?>()).ToList();
        var identifiers = rows.Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id!).Distinct(StringComparer.Ordinal).ToList();
        var matches = identifiers.Where(id => string.Equals(id, requested, StringComparison.Ordinal)).ToList();
        if (matches.Count == 1) return matches[0];
        if (totalMatches > rows.Count) source += $" (truncated=true, total={totalMatches}, returned={rows.Count})";
        throw new AdapterPreconditionException(
            "Creation needs keyword to be one exact TypeIdentifier; '" + requested + "' is not. No device was created and no candidate was tried. "
            + (identifiers.Count == 0 ? "The " + source + " search found no candidate with a TypeIdentifier."
                : "Ranked " + source + " candidates: " + List(identifiers, candidateLimit) + ". Pass one of them as keyword.") + note,
            "keyword", false);
    }

    // Catalog filter for a type identifier: the article number part between "OrderNumber:" and "/".
    public static string CatalogFilter(string typeIdentifier)
    {
        var text = (typeIdentifier ?? string.Empty).Trim();
        if (text.StartsWith("OrderNumber:", StringComparison.Ordinal)) text = text.Substring("OrderNumber:".Length);
        int slash = text.IndexOf('/');
        return (slash >= 0 ? text.Substring(0, slash) : text).Trim();
    }

    public static string? GsdDapId(string? identifier)
    {
        if (identifier == null || !identifier.StartsWith("GSD:", StringComparison.OrdinalIgnoreCase)) return null;
        var parts = identifier.Split('/');
        return parts.Length == 3 && parts[0].Length > 4 && string.Equals(parts[1], "DAP", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(parts[2]) ? parts[2] : null;
    }

    public static string? StationName(string typeIdentifier, string itemName)
        => typeIdentifier.StartsWith("OrderNumber:", StringComparison.Ordinal)
            && IsClassicPanel(CatalogFilter(typeIdentifier)) ? null : itemName;

    private static bool IsClassicPanel(string article)
    {
        string compact = article.Replace(" ", "");
        return compact.StartsWith("6AV2123-", StringComparison.OrdinalIgnoreCase)
            || compact.StartsWith("6AV2124-", StringComparison.OrdinalIgnoreCase)
            || compact.StartsWith("6AV2125-", StringComparison.OrdinalIgnoreCase)
            || compact.StartsWith("6AV65", StringComparison.OrdinalIgnoreCase)
            || compact.StartsWith("6AV664", StringComparison.OrdinalIgnoreCase);
    }

    public static string CandidateText(string filter, IEnumerable<string?> catalogTypeIdentifiers)
    {
        var rows = (catalogTypeIdentifiers ?? Enumerable.Empty<string?>()).Where(id => !string.IsNullOrWhiteSpace(id)).Select(id => id!)
            .Distinct(StringComparer.Ordinal).ToList();
        if (rows.Count == 0) return " The hardware catalog has no entry for '" + filter + "'; search it with SearchHardwareCatalog.";
        return " Hardware-catalog candidates for '" + filter + "': " + List(rows) + ". Choose one exact TypeIdentifier and call again.";
    }

    // TIA refused CreateWithItem: the exact catalog rows for the filter, then (issue #30) the wildcard matches among the rows of the
    // space-free article number search that the exact rows did not already name. wildcardRows null = the catalog was not searchable.
    public static string CatalogRefusalCandidates(string filter, IReadOnlyList<string?> exactTypeIdentifiers,
        IEnumerable<(string? Article, string? TypeIdentifier)>? wildcardRows)
    {
        var exact = exactTypeIdentifiers ?? Array.Empty<string?>();
        var wildcard = wildcardRows == null ? new List<string>()
            : WildcardCandidates(wildcardRows, filter).Where(candidate => !exact.Contains(candidate)).ToList();
        return CandidateText(filter, exact) + WildcardCandidateText(wildcard);
    }

    public static string NoCatalogText(string typeIdentifier)
        =>
            " This release has no HardwareCatalog API (V18+), so no candidates are listed; read the exact TypeIdentifier in TIA (Options > Settings > " +
            "Hardware configuration > Display of the type identifier) for '"
            + typeIdentifier + "'.";

    // A TIA refusal is typed only when the device inventory read back unchanged; otherwise the outcome stays unknown.
    // The native call ran, so the marks report a failed operation that created nothing, not a refusal before the operation.
    public static AdapterPreconditionException TiaRefusal(string typeIdentifier, string deviceName, string reason, string candidates, string parameter,
            Exception cause)
    {
        var refusal = new AdapterPreconditionException("TIA refused CreateWithItem('" + typeIdentifier + "', '" + deviceName + "'): "
            + NativeFailureText.WithoutAccounts(reason)
            + " No device was created (device inventory unchanged); no other type, version or name was tried."
            + " This inventory cannot detect changes to attributes or configuration within existing devices."
            + OpennessRefusals.LicenceHint(cause, reason) + candidates,
            reason.IndexOf("name could not be set at device", StringComparison.OrdinalIgnoreCase) >= 0
            && reason.IndexOf("read-only attribute", StringComparison.OrdinalIgnoreCase) >= 0 ? "deviceName" : parameter, false, cause);
        refusal.Data["foundationKnownNoMutation"] = true;
        refusal.Data["phase"] = "create";
        refusal.Data["verifiedAbsent"] = true;
        return refusal;
    }

    public static bool SameInventory<T>(IReadOnlyCollection<T> before, IReadOnlyCollection<T> after)
        => before.Count == after.Count && before.All(after.Contains);

    public static void RequireFreeName(IEnumerable<string> occupiedNames, string deviceName)
    {
        if (string.IsNullOrWhiteSpace(deviceName))
            throw new AdapterPreconditionException("deviceName is required; it names the device and its head item.", "deviceName");
        if (occupiedNames.Any(name => string.Equals(name, deviceName, StringComparison.OrdinalIgnoreCase)))
            throw new AdapterPreconditionException("A device or device head item named '" + deviceName
                    + "' already exists (root, grouped or ungrouped devices); no create attempted. Choose a new deviceName.", "deviceName", false);
    }

    private static string List(IReadOnlyList<string> identifiers, int limit = CandidateListLimit)
        => string.Join("; ", identifiers.Take(limit)) + (identifiers.Count > limit ? "; ..." : "");
}
