using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using TiaMcp.Core.Protocol.V4;
using TiaMcp.Logic.V4.Construction;
using TiaMcp.Logic.V4.Inputs;
using TiaMcp.Tests.Shared;
using Xunit;
using Xunit.Abstractions;

namespace TiaMcp.Offline.Tests
{
    // Finding the reason of a refusal must stay cheap for deep and for wide inputs: the caller chooses both.
    public sealed class InputErrorCostTests
    {
        private const int Levels = 20;
        private const int BoundMilliseconds = 100;
        private readonly ITestOutputHelper output;
        public InputErrorCostTests(ITestOutputHelper output) { this.output = output; }

        private static (double Milliseconds, Error? Error) Measure(InputSchema schema, JsonElement arguments)
        {
            Error? error = null;
            double best = double.MaxValue;
            for (int run = 0; run < 5; run++)
            {
                var watch = Stopwatch.StartNew();
                error = schema.Validate(arguments, "arguments");
                if (error != null) error = schema.Restrict(error, arguments);
                best = Math.Min(best, watch.Elapsed.TotalMilliseconds);
                if (best < BoundMilliseconds / 4) break;
            }
            return (best, error);
        }

        private static InputSchema LadderTool()
        {
            var typed = JsonNode.Parse(new ConstructionInput<LadFcBlockSpec>(ConstructionProfile.Foundation).Schema.GetRawText())!.AsObject();
            var definitions = typed["$defs"]!.DeepClone();
            typed.Remove("$defs");
            return new InputSchema(JsonSerializer.SerializeToElement(new JsonObject { ["type"] = "object", ["additionalProperties"] = false,
                ["properties"] = new JsonObject { ["ladFcBlock"] = typed }, ["$defs"] = definitions }));
        }

        private static JsonElement Ladder(int levels, Func<int, JsonObject> outer, JsonArray inner)
        {
            for (int level = levels; level > 0; level--)
            {
                var parent = outer(level);
                parent[(string)parent["kind"]! == "timer" ? "q" : "then"] = inner;
                inner = new JsonArray(parent);
            }
            return JsonSerializer.SerializeToElement(new JsonObject { ["ladFcBlock"] = new JsonObject { ["blockName"] = "B", ["blockNumber"] = 1,
                ["networks"] = new JsonArray(new JsonObject { ["rung"] = new JsonObject { ["series"] = new JsonArray(), ["outputs"] = inner } }) } });
        }
        private static JsonObject Coil(string kind) => new JsonObject { ["kind"] = kind, ["operand"] = new JsonObject { ["global"] = new JsonArray("A") } };
        private static JsonObject Move() => new JsonObject { ["kind"] = "move", ["in"] = new JsonObject { ["global"] = new JsonArray("A") },
            ["out"] = new JsonArray(new JsonObject { ["global"] = new JsonArray("B") }) };
        private static JsonObject Timer() => new JsonObject { ["kind"] = "timer", ["type"] = "TON",
            ["instance"] = new JsonObject { ["global"] = new JsonArray("T") }, ["pt"] = new JsonObject { ["typed"] = "T#1s" } };

        [Fact]
        public void Deep_ladder_outputs_keep_the_reason_and_the_cost()
        {
            var tool = LadderTool();
            var (time, error) = Measure(tool, Ladder(Levels, level => level % 2 == 0 ? Timer() : Move(), new JsonArray(Coil("coill"))));
            var details = Assert.IsType<InvalidArgumentDetails>(error!.Details);
            Assert.EndsWith("/0/kind", details.Parameter);
            Assert.Equal(new[] { "call", "coil", "counter", "move", "reset", "set", "timer" }, details.AllowedValues.OrderBy(v => v, StringComparer.Ordinal));
            output.WriteLine($"deep {time:F1} ms");
            Assert.True(time < BoundMilliseconds, $"{Levels} levels took {time:F0} ms.");
        }

        [Fact]
        public void Wide_ladder_outputs_keep_the_cost()
        {
            var wide = new JsonArray(Enumerable.Range(0, 8).Select(_ => (JsonNode)Coil("coill")).ToArray());
            var (time, error) = Measure(LadderTool(), Ladder(Levels, _ => Move(), wide));
            Assert.Equal(8, Assert.IsType<InvalidArgumentDetails>(error!.Details).Parameters.Count);
            output.WriteLine($"wide {time:F1} ms");
            Assert.True(time < BoundMilliseconds, $"The wide input took {time:F0} ms.");

            var typed = new ConstructionInput<FbBlockSpec>(ConstructionProfile.Foundation);
            var rows = new JsonArray(Enumerable.Range(0, 1000).Select(_ => (JsonNode)new JsonObject { ["op"] = "asign" }).ToArray());
            var block = JsonSerializer.SerializeToElement(new JsonObject { ["blockName"] = "B", ["blockNumber"] = 1,
                ["structuredText"] = new JsonObject { ["operations"] = rows } });
            var rowSchema = new InputSchema(typed.Schema);
            foreach (var row in rows) row!["op"] = "newline";
            var accepted = JsonSerializer.SerializeToElement(new JsonObject { ["blockName"] = "B", ["blockNumber"] = 1,
                ["structuredText"] = new JsonObject { ["operations"] = rows.DeepClone() } });
            var (allowed, none) = Measure(rowSchema, accepted);
            Assert.Null(none);
            (time, error) = Measure(rowSchema, block);
            output.WriteLine($"1000 rows refused {time:F1} ms, accepted {allowed:F1} ms");
            // Every row tries every operation, accepted or not; explaining 1000 refusals must not dominate that.
            Assert.True(time < 5 * allowed + BoundMilliseconds, $"1000 refused rows took {time:F0} ms, accepted rows {allowed:F0} ms.");
            Assert.Equal("/structuredText/operations/0/op", Assert.IsType<InvalidArgumentDetails>(error!.Details).Parameter);
        }

        // Deterministic search: for every served schema follow each member chain that can repeat, with every fixed kind of that place.
        [Fact]
        public void No_served_schema_has_an_expensive_refusal()
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            int inputs = 0;
            var slow = new List<string>();
            double worst = 0;
            foreach (string path in Directory
                    .GetFiles(Path.Combine(TestPaths.RepositoryRoot(AppContext.BaseDirectory), "manifest/contracts/v4/baseline"), "*.json"))
                foreach (var tool in JsonNode.Parse(File.ReadAllText(path))!["tools"]!.AsArray())
                {
                    string text = tool!["inputSchema"]!.ToJsonString();
                    if (!seen.Add(text)) continue;
                    var schema = new InputSchema(JsonSerializer.Deserialize<JsonElement>(text));
                    foreach (var input in Candidates(schema.Json))
                    {
                        inputs++;
                        var (time, _) = Measure(schema, input);
                        worst = Math.Max(worst, time);
                        if (time >= BoundMilliseconds) slow.Add($"{Path.GetFileName(path)} {tool["name"]}: {time:F0} ms");
                    }
                }
            output.WriteLine($"{seen.Count} schemas, {inputs} inputs, worst {worst:F1} ms");
            Assert.True(inputs > 5000, "The search found too few inputs: " + inputs);
            Assert.Empty(slow);
        }

        private static IEnumerable<JsonElement> Candidates(JsonElement root)
        {
            JsonElement Definition(string reference) => root.GetProperty("$defs").GetProperty(reference.Substring("#/$defs/".Length));
            // All members declared for a place, whichever variant declares them, with the fixed texts each may have.
            void Collect(JsonElement schema, Dictionary<string, JsonElement> members, Dictionary<string, HashSet<string>> texts, List<JsonElement> items,
                HashSet<string> visited)
            {
                if (schema.ValueKind != JsonValueKind.Object) return;
                if (schema.TryGetProperty("$ref", out var reference) && visited.Add(reference.GetString()!))
                    Collect(Definition(reference.GetString()!), members, texts, items, visited);
                if (schema.TryGetProperty("items", out var item)) items.Add(item);
                if (schema.TryGetProperty("properties", out var properties))
                    foreach (var property in properties.EnumerateObject())
                    {
                        if (property.Value.ValueKind != JsonValueKind.Object) continue;
                        if (!members.TryGetValue(property.Name, out var known) || known.GetRawText().Length < property.Value.GetRawText().Length)
                            members[property.Name] = property.Value;
                        var fixedTexts = property.Value.TryGetProperty("enum", out var many) ? many.EnumerateArray().ToArray()
                            : property.Value.TryGetProperty("const", out var one) ? new[] { one } : Array.Empty<JsonElement>();
                        foreach (var value in fixedTexts.Where(v => v.ValueKind == JsonValueKind.String))
                        {
                            if (!texts.TryGetValue(property.Name, out var set)) texts[property.Name] = set = new HashSet<string>(StringComparer.Ordinal);
                            set.Add(value.GetString()!);
                        }
                    }
                foreach (string keyword in new[] { "anyOf", "oneOf", "allOf" })
                    if (schema.TryGetProperty(keyword, out var branches))
                        foreach (var branch in branches.EnumerateArray()) Collect(branch, members, texts, items, visited);
                foreach (string keyword in new[] { "then", "else" })
                    if (schema.TryGetProperty(keyword, out var branch)) Collect(branch, members, texts, items, visited);
            }
            JsonNode? Build(JsonElement schema, int level, int choice, int kind)
            {
                var members = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
                var texts = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
                var items = new List<JsonElement>();
                Collect(schema, members, texts, items, new HashSet<string>(StringComparer.Ordinal));
                if (level > 2 * Levels) return new JsonObject { ["undeclared"] = 1 };
                if (members.Count > 0)
                {
                    var result = new JsonObject();
                    foreach (string name in new[] { "kind", "type", "action", "op" })
                        if (texts.TryGetValue(name, out var values)) result[name] = values.ElementAt(kind % values.Count);
                    var nested = members.Where(m => !result.ContainsKey(m.Key)
                        && (m.Value.TryGetProperty("$ref", out _) || m.Value.TryGetProperty("items", out _) || m.Value.TryGetProperty("properties", out _)
                            || m.Value.TryGetProperty("anyOf", out _) || m.Value.TryGetProperty("oneOf", out _))).ToArray();
                    if (nested.Length > 0)
                    {
                        var next = nested[choice % nested.Length];
                        result[next.Key] = Build(next.Value, level + 1, choice, kind);
                    }
                    else result["undeclared"] = 1;
                    return result;
                }
                return items.Count > 0 ? new JsonArray(Build(items[choice % items.Count], level + 1, choice, kind)) : new JsonObject { ["undeclared"] = 1 };
            }
            for (int choice = 0; choice < 6; choice++)
                for (int kind = 0; kind < 4; kind++)
                {
                    var input = Build(root, 0, choice, kind)!.AsObject();
                    input["undeclared"] = 1;
                    yield return JsonSerializer.SerializeToElement(input, new JsonSerializerOptions { MaxDepth = 256 });
                }
        }
    }
}
