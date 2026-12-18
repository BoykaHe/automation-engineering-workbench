using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace TiaMcp.Logic.Generation
{
    /// <summary>
    /// Compares one module with the hardwareMatch rules of library cards. A match is the recommendation of the library author, not a
    /// statement of compatibility. Prefixes are compared literally: spaces and case are ignored, nothing is a wildcard.
    /// </summary>
    internal static class LibraryHardwareMatch
    {
        internal const string OrderNumber = "orderNumberPrefix", GsdTypeIdentifier = "gsdTypeIdentifierPrefix", Telegram = "telegramNumber",
            Firmware = "firmware";
        private const string OrderNumberKind = "OrderNumber:", GsdKind = "GSD:";

        internal sealed class Module
        {
            internal readonly string OrderNumber, Gsd;
            internal readonly int Telegram;
            private readonly bool typed;

            internal Module(string? orderNumber, string? typeIdentifier, int telegramNumber = 0)
            {
                string identifier = Normalize(typeIdentifier);
                typed = identifier.Length != 0;
                Gsd = identifier.StartsWith(GsdKind, StringComparison.Ordinal) ? identifier : "";
                OrderNumber = Bare(Normalize(orderNumber));
                // An empty order number of a catalog module is still named by its type identifier, with the firmware after it.
                string named = identifier.StartsWith(OrderNumberKind.ToUpperInvariant(), StringComparison.Ordinal) ? Bare(identifier) : "";
                if (OrderNumber.Length == 0 || named.StartsWith(OrderNumber + "/", StringComparison.Ordinal)) OrderNumber = named;
                Telegram = telegramNumber;
            }

            internal bool Empty => OrderNumber.Length == 0 && !typed && Telegram == 0;
            internal bool KnownType => typed;
        }

        internal sealed class Result
        {
            internal LibraryCard Card = null!;
            internal JsonObject Rule = null!;
            internal List<string> Matched = new List<string>(), NotChecked = new List<string>();
            internal string? TelegramTypeReference;

            internal JsonObject Json()
            {
                var json = new JsonObject { ["rule"] = Rule.DeepClone(), ["matched"] = Names(Matched), ["notChecked"] = Names(NotChecked) };
                if (TelegramTypeReference != null) json["telegramTypeRef"] = TelegramTypeReference;
                return json;
            }

            private static JsonArray Names(IEnumerable<string> names) => new JsonArray(names.Select(n => (JsonNode)JsonValue.Create(n)!).ToArray());
        }

        internal static bool HasRules(IEnumerable<LibraryCard> cards) => cards.Any(c => c.Json["hardwareMatch"] is JsonArray);

        /// <summary>The best rule of every matching card: most conditions first, then package and name.</summary>
        internal static Result[] Find(IReadOnlyList<LibraryCard> cards, Module module)
        {
            if (module.Empty) return Array.Empty<Result>();
            var results = new List<Result>();
            foreach (var card in cards)
            {
                if (card.Json["hardwareMatch"] is not JsonArray rules) continue;
                var best = rules.OfType<JsonObject>().Select(rule => Compare(card, rule, module)).OfType<Result>()
                    .OrderByDescending(r => r.Matched.Count).ThenBy(r => r.NotChecked.Count).FirstOrDefault();
                if (best == null) continue;
                if ((string?)best.Rule["telegramType"] is { } telegramType)
                    best.TelegramTypeReference = cards.FirstOrDefault(c => c.PackageId == card.PackageId && c.Version == card.Version
                        && c.TypeId == telegramType)?.Reference;
                results.Add(best);
            }
            return results.OrderByDescending(r => r.Matched.Count).ThenBy(r => r.Card.PackageId, StringComparer.Ordinal)
                .ThenBy(r => r.Card.Name, StringComparer.Ordinal).ThenByDescending(r => r.Card.Version, StandardPackageStore.SemVerComparer).ToArray();
        }

        private static Result? Compare(LibraryCard card, JsonObject rule, Module module)
        {
            var result = new Result { Card = card, Rule = rule };
            bool possible = Condition(OrderNumber, (string?)rule[OrderNumber], module.OrderNumber, module.KnownType, OrderNumberMatches)
                && Condition(GsdTypeIdentifier, (string?)rule[GsdTypeIdentifier], module.Gsd, module.KnownType,
                    (prefix, value) => value.StartsWith(Normalize(prefix), StringComparison.Ordinal));
            if (possible && (int?)rule[Telegram] is { } telegram)
                if (module.Telegram == 0) result.NotChecked.Add(Telegram);
                else if (module.Telegram == telegram) result.Matched.Add(Telegram);
                else possible = false;
            return possible && result.Matched.Count != 0 ? result : null;

            // A value the caller could have seen but that is of the other kind is a difference; a value nobody supplied is not checked.
            bool Condition(string name, string? prefix, string value, bool known, Func<string, string, bool> matches)
            {
                if (prefix == null) return true;
                if (value.Length == 0)
                {
                    if (known) return false;
                    result.NotChecked.Add(name);
                    return true;
                }
                // The prefix names a firmware after the slash and only the order number was given.
                int slash = name == OrderNumber ? prefix.IndexOf('/') : -1;
                bool open = slash >= 0 && value.IndexOf('/') < 0;
                if (open ? Bare(Normalize(prefix.Substring(0, slash))) != value : !matches(prefix, value)) return false;
                result.Matched.Add(name);
                if (open) result.NotChecked.Add(Firmware);
                return true;
            }
        }

        private static bool OrderNumberMatches(string prefix, string value)
        {
            string wanted = Bare(Normalize(prefix));
            // The part after the slash is the firmware version.
            return (wanted.IndexOf('/') >= 0 ? value : value.Split('/')[0]).StartsWith(wanted, StringComparison.Ordinal);
        }

        private static string Normalize(string? text) => new string((text ?? "").Where(c => !char.IsWhiteSpace(c)).ToArray()).ToUpperInvariant();

        private static string Bare(string normalized) => normalized.StartsWith(OrderNumberKind.ToUpperInvariant(), StringComparison.Ordinal)
            ? normalized.Substring(OrderNumberKind.Length) : normalized;

        internal static bool Usable(string prefix) => Bare(Normalize(prefix)).Length != 0;
    }
}
