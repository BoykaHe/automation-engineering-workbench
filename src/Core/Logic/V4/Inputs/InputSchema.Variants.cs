using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using TiaMcp.Core.Protocol.V4;

namespace TiaMcp.Logic.V4.Inputs
{
    // Explains a failed choice between variants: the variant the caller meant, or the member that decides between them.
    // Undeclared member names stay private; only names and values of the schema are reported.
    public sealed partial class InputSchema
    {
        private const string AllowedForm = "one of the allowed values";
        private const string AllowedNameForm = "allowed member names";
        private const string MapValueForm = "map values of type ";
        private static readonly string[] Discriminators = { "op", "action", "kind", "type", "name" };
        private static readonly string[] Annotations = { "title", "description", "$comment", "default", "examples", "$defs", "$schema" };

        // Explaining a refusal may cost this many visited schema members; beyond it the container is named, without a reason.
        private const int MaximumReasonWork = 20000;
        [ThreadStatic] private static int reasonWork;

        private sealed class Variant
        {
            internal JsonElement Schema { get; }
            internal InputRejectionException Failure { get; }
            internal Dictionary<string, JsonElement> Declared { get; } = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            internal string[] Required { get; private set; } = System.Array.Empty<string>();
            internal bool Closed { get; private set; }
            internal Variant(JsonElement schema, InputRejectionException failure, JsonElement root)
            {
                Schema = schema.ValueKind == JsonValueKind.Object ? Resolve(schema, root) : schema;
                Failure = failure;
            }
            // Read only when a choice between several variants has to be explained.
            internal void Describe()
            {
                if (Schema.ValueKind != JsonValueKind.Object) return;
                if (Schema.TryGetProperty("properties", out var properties))
                    foreach (var property in properties.EnumerateObject()) Declared[property.Name] = property.Value;
                if (Schema.TryGetProperty("required", out var required)) Required = required.EnumerateArray().Select(r => r.GetString()!).ToArray();
                Closed = Schema.TryGetProperty("additionalProperties", out var additional) && additional.ValueKind == JsonValueKind.False;
            }
        }

        private static InputRejectionException? CheckVariants(JsonElement branches, bool exactlyOne, JsonElement value, JsonElement root,
            string pointer, bool disclose)
        {
            var failures = new List<Variant>();
            int matches = branches.EnumerateArray().Count(branch => Try(branch, value, root, pointer, disclose, failures));
            if (exactlyOne ? matches == 1 : matches > 0) return null;
            var failure = matches > 1 ? new InputRejectionException(diagnostic: Field(pointer) + ": the value matches more than one variant.")
                : failures.LastOrDefault(f => f.Failure.IsLimit)?.Failure ?? Explain(failures, value, root, pointer, disclose)
                    ?? new InputRejectionException();
            return failure.IsLimit ? failure : failure.At(pointer, null);
        }

        // Nested unions are flattened while every branch is still checked once, so deep recursive schemas keep their cost.
        private static bool Try(JsonElement branch, JsonElement value, JsonElement root, string pointer, bool disclose, List<Variant> failures)
        {
            while (Only(branch, "$ref")) branch = Definition(root, ReferenceName(branch.GetProperty("$ref")));
            foreach (string keyword in new[] { "anyOf", "oneOf" })
            {
                if (!Only(branch, keyword)) continue;
                int start = failures.Count;
                int matches = branch.GetProperty(keyword).EnumerateArray().Count(b => Try(b, value, root, pointer, disclose, failures));
                if (matches > 0) failures.RemoveRange(start, failures.Count - start);
                return keyword == "oneOf" ? matches == 1 : matches > 0;
            }
            try { Check(branch, value, root, pointer, disclose); return true; }
            catch (InputRejectionException rejection) { failures.Add(new Variant(branch, rejection, root)); return false; }
        }

        private static bool Only(JsonElement schema, string keyword) => schema.ValueKind == JsonValueKind.Object
            && schema.TryGetProperty(keyword, out _) && schema.EnumerateObject().All(p => p.Name == keyword || Annotations.Contains(p.Name));

        private static JsonElement Resolve(JsonElement schema, JsonElement root)
        {
            while (schema.ValueKind == JsonValueKind.Object && schema.TryGetProperty("$ref", out var reference))
                schema = Definition(root, ReferenceName(reference));
            return schema;
        }

        private static InputRejectionException? Explain(List<Variant> failures, JsonElement value, JsonElement root, string pointer, bool disclose)
        {
            var variants = failures.Where(f => Admits(f.Schema, value)).ToList();
            if (variants.Count > 1 && value.ValueKind == JsonValueKind.Object
                && Explained(variants) && Discriminate(ref variants, value, root, pointer, disclose) is { } choice) return choice;
            if (variants.Count == 1) return variants[0].Failure;
            return variants.Count == 0 || value.ValueKind != JsonValueKind.Object || reasonWork > MaximumReasonWork
                ? null : Closest(variants, value, root, pointer, disclose);
        }

        private static bool Explained(List<Variant> variants)
        {
            if (reasonWork > MaximumReasonWork) return false;
            foreach (var variant in variants)
            {
                variant.Describe();
                reasonWork += 1 + variant.Declared.Count;
            }
            return reasonWork <= MaximumReasonWork;
        }

        // Keeps the variants whose fixed members (op, action, kind) fit, or reports the fixed member no variant accepts.
        private static InputRejectionException? Discriminate(ref List<Variant> variants, JsonElement value, JsonElement root,
            string pointer, bool disclose)
        {
            bool Fixed(Variant variant, string name) => variant.Declared.TryGetValue(name, out var member) && Constants(member, root).Length > 0;
            int Rank(string name) => System.Array.IndexOf(Discriminators, name) is int rank && rank < 0 ? Discriminators.Length : rank;
            foreach (string name in variants.SelectMany(v => v.Declared.Keys).Distinct(StringComparer.Ordinal).OrderBy(Rank).ToArray())
            {
                var choosing = variants.Where(v => Fixed(v, name)).ToList();
                if (choosing.Count == 0) continue;
                string place = disclose ? pointer + "/" + InvalidArgumentDetails.Segment(name) : pointer;
                var constants = choosing.SelectMany(v => Constants(v.Declared[name], root)).ToArray();
                if (value.TryGetProperty(name, out var given))
                {
                    // A variant can also describe its member by a rule (any other message); the rule then decides, not the list.
                    var ruled = variants.Where(v => !Fixed(v, name) && v.Declared.ContainsKey(name)).ToList();
                    bool scalar = given.ValueKind != JsonValueKind.Object && given.ValueKind != JsonValueKind.Array;
                    var meant = variants.Where(v => Fixed(v, name) ? Constants(v.Declared[name], root).Any(c => Equal(c, given))
                        : v.Declared.TryGetValue(name, out var rule) ? !scalar || Matches(rule, given, root) : !v.Closed).ToList();
                    if (meant.Count == 0 && ruled.Count > 0) meant = ruled;
                    if (meant.Count == 0) return Choice(place, constants, missing: false);
                    variants = meant;
                }
                else if (choosing.Count == variants.Count && variants.All(v => v.Required.Contains(name, StringComparer.Ordinal))
                    && constants.Select(c => c.GetRawText()).Distinct(StringComparer.Ordinal).Count() > 1)
                    return Choice(place, constants, missing: true);
                if (variants.Count == 1) return null;
            }
            return null;
        }

        private static InputRejectionException? Closest(List<Variant> variants, JsonElement value, JsonElement root,
            string pointer, bool disclose)
        {
            var supplied = value.EnumerateObject().Select(p => p.Name).Distinct(StringComparer.Ordinal).ToArray();
            if ((reasonWork += supplied.Length * variants.Count) > MaximumReasonWork) return null;
            int Extra(Variant v) => v.Closed ? supplied.Count(name => !v.Declared.ContainsKey(name)) : 0;
            string[] Missing(Variant v) => v.Required.Where(name => !supplied.Contains(name, StringComparer.Ordinal)).ToArray();
            var best = variants.GroupBy(v => (Extra(v), Missing(v).Length)).OrderBy(g => g.Key).First().ToArray();
            if (best.Length == 1) return best[0].Failure;
            if (best.All(v => v.Closed) && supplied.Any(name => best.All(v => !v.Declared.ContainsKey(name))))
                return Undeclared(pointer, best.SelectMany(v => v.Declared.Keys));
            if (best.All(v => Extra(v) > 0))
                return Alternatives(pointer, supplied.Where(name => best.Any(v => !v.Declared.ContainsKey(name))), "only one of these members is allowed");
            string? always = Missing(best[0]).FirstOrDefault(name => best.All(v => Missing(v).Contains(name, StringComparer.Ordinal)));
            if (always != null && disclose)
            {
                string place = pointer + "/" + InvalidArgumentDetails.Segment(always);
                return new InputRejectionException(diagnostic: place + ": a required member is missing.")
                    .At(place, best[0].Declared.TryGetValue(always, out var member) && Constants(member, root).Length == 0 ? ExpectedForm(member, root)
                            : AllowedForm);
            }
            if (always == null && best.All(v => Missing(v).Length > 0))
                return Alternatives(pointer, best.SelectMany(Missing), "one of these members is required");
            return best.Select(v => v.Failure.Pointer).Distinct(StringComparer.Ordinal).Count() == 1 ? best[0].Failure : null;
        }

        private static InputRejectionException Choice(string pointer, JsonElement[] constants, bool missing)
        {
            var allowed = constants.Where(c => c.ValueKind == JsonValueKind.String).Select(c => c.GetString()!).Distinct(StringComparer.Ordinal).ToArray();
            string expected = allowed.Length > 0 ? AllowedForm
                : string.Join(" or ", constants.Select(c => c.GetRawText()).Distinct(StringComparer.Ordinal));
            return new InputRejectionException(allowed, diagnostic: Field(pointer)
                + (missing ? ": a required member is missing." : ": the value is not one of the allowed values.")).At(pointer, expected);
        }

        private static InputRejectionException Alternatives(string pointer, IEnumerable<string> members, string rule)
        {
            var names = members.Distinct(StringComparer.Ordinal).ToArray();
            return new InputRejectionException(names, diagnostic: Field(pointer) + ": " + rule + ": " + string.Join(", ", names) + ".")
                .At(pointer, InputGuard.DeclaredMember);
        }

        // The undeclared name itself is caller data (it can be a misplaced secret) and is never repeated.
        private static InputRejectionException Undeclared(string pointer, IEnumerable<string> declared) =>
            new InputRejectionException(declared.Distinct(StringComparer.Ordinal).ToArray(),
                diagnostic: Field(pointer) + ": a member is not declared; see the allowed names.").At(pointer, InputGuard.DeclaredMember);

        private static void CheckName(JsonElement keys, string name, JsonElement root, string pointer)
        {
            try { Check(keys, V4Json.Deserialize<JsonElement>(V4Json.Serialize(name)), root, pointer, disclose: false); }
            catch (InputRejectionException rejection) when (!rejection.IsLimit)
            {
                throw new InputRejectionException(Choices(keys, root), diagnostic: Field(pointer) + ": a member name is not allowed.")
                    .At(pointer, Choices(keys, root).Length > 0 ? AllowedForm : AllowedNameForm);
            }
        }

        private static void CheckExcluded(JsonElement excluded, JsonElement value, JsonElement root, string pointer)
        {
            if (!Matches(excluded, value, root)) return;
            if (Only(excluded, "required") && excluded.GetProperty("required").GetArrayLength() > 1)
                throw Alternatives(pointer, excluded.GetProperty("required").EnumerateArray().Select(r => r.GetString()!),
                    "only one of these members is allowed");
            throw new InputRejectionException();
        }

        private static void CheckConditional(JsonElement schema, JsonElement condition, JsonElement value, JsonElement root,
            string pointer, bool disclose)
        {
            bool matched = Matches(condition, value, root);
            if (!schema.TryGetProperty(matched ? "then" : "else", out var consequent)) return;
            try { Check(consequent, value, root, pointer, disclose); }
            catch (InputRejectionException rejection) when (!matched && !rejection.IsLimit
                && condition.TryGetProperty("properties", out var tested) && tested.EnumerateObject().Count() == 1)
            {
                // "else" sees only the remaining kinds; a wrong kind must also list the ones this condition admits.
                var test = tested.EnumerateObject().First();
                if (rejection.HasAllowed && rejection.IsInvalidAt(pointer + "/" + InvalidArgumentDetails.Segment(test.Name)))
                    rejection.WithAllowed(Choices(test.Value, root));
                throw;
            }
        }

        private static void CheckMember(JsonElement member, JsonElement value, JsonElement root, string pointer, bool disclose)
        {
            if (member.ValueKind == JsonValueKind.False)
                throw new InputRejectionException(diagnostic: Field(pointer) + ": the member is not allowed here.").At(pointer, "no such member");
            Check(member, value, root, pointer, disclose);
        }

        // The keys of a map are caller data: the map is named, and the form is the one its values need.
        private static void CheckMapValue(JsonElement values, JsonElement value, JsonElement root, string pointer, bool disclose)
        {
            try { Check(values, value, root, pointer, disclose: false); }
            catch (InputRejectionException rejection) when (disclose && !rejection.IsLimit && !rejection.HasReason && values.ValueKind == JsonValueKind.Object)
            {
                throw new InputRejectionException().At(pointer, ExpectedForm(values, root) is string form ? MapValueForm + form : null);
            }
        }

        private static string Field(string pointer) => pointer.Length == 0 ? "The value" : pointer;

        private static JsonElement[] Constants(JsonElement schema, JsonElement root)
        {
            schema = Resolve(schema, root);
            return schema.ValueKind != JsonValueKind.Object ? System.Array.Empty<JsonElement>()
                : schema.TryGetProperty("const", out var constant) ? new[] { constant }
                : schema.TryGetProperty("enum", out var allowed) ? allowed.EnumerateArray().ToArray() : System.Array.Empty<JsonElement>();
        }
        private static string[] Choices(JsonElement schema, JsonElement root) =>
            Constants(schema, root).Where(c => c.ValueKind == JsonValueKind.String).Select(c => c.GetString()!).ToArray();

        private static bool Admits(JsonElement schema, JsonElement value) => schema.ValueKind == JsonValueKind.Object
            && (!schema.TryGetProperty("type", out var type) || (type.ValueKind == JsonValueKind.Array
                ? type.EnumerateArray().Any(t => IsType(value, t.GetString()!)) : IsType(value, type.GetString()!)));

        // A form written by this boundary cannot repeat a caller's name, even when that name is one of its words.
        private static bool Echoes(string? expected, string name) => expected != null
            && expected != InputGuard.DeclaredParameter && expected != InputGuard.DeclaredMember && expected != AllowedForm
            && expected != AllowedNameForm && expected != "no such member" && !expected.StartsWith(MapValueForm, StringComparison.Ordinal)
            && !Regex.IsMatch(expected, "^at least [0-9]+ (item|member|character)s?$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1))
            && expected.IndexOf(name, StringComparison.Ordinal) >= 0;

        // Branches often declare a member alike (every ladder output nests outputs): equal declarations are followed once, so a
        // level cannot multiply the next one. When the work is used up the first declaration of each schema has to do.
        private static List<JsonElement> Members(IEnumerable<JsonElement> schemas, string keyword, string? name, JsonElement root, ref int work)
        {
            var found = new List<JsonElement>();
            var known = new HashSet<string>(StringComparer.Ordinal);
            var references = new HashSet<string>(StringComparer.Ordinal);
            var pending = new Stack<JsonElement>(schemas.Reverse());
            void Add(JsonElement declared) { if (known.Add(declared.GetRawText())) found.Add(declared); }
            while (pending.Count > 0)
            {
                var schema = pending.Pop();
                if (schema.ValueKind != JsonValueKind.Object) continue;
                if (++work > MaximumReasonWork)
                {
                    if (found.Count == 0 && Member(schema, keyword, name, root, out var first)) found.Add(first);
                    break;
                }
                if (schema.TryGetProperty(keyword, out var declared))
                {
                    if (name == null) Add(declared);
                    else if (declared.TryGetProperty(name, out var member)) Add(member);
                }
                var next = new List<JsonElement>();
                if (schema.TryGetProperty("$ref", out var reference) && references.Add(reference.GetString()!))
                    next.Add(Definition(root, ReferenceName(reference)));
                foreach (string combination in new[] { "allOf", "anyOf", "oneOf" })
                    if (schema.TryGetProperty(combination, out var branches)) next.AddRange(branches.EnumerateArray());
                foreach (string conditional in new[] { "if", "then", "else" })
                    if (schema.TryGetProperty(conditional, out var branch)) next.Add(branch);
                for (int index = next.Count - 1; index >= 0; index--) pending.Push(next[index]);
            }
            return found;
        }
    }
}
