using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using TiaMcp.Core.Protocol.V4;
using TiaMcp.Logic.V4.Construction;
using TiaMcp.Logic.V4.Domain;
using TiaMcp.Logic.V4.Inputs;
using Xunit;

namespace TiaMcp.Offline.Tests
{
    // Issue 32: a refused nested value names the field that is wrong, never only the container with the form it already has.
    public sealed class InputErrorReasonTests
    {
        private static JsonElement Json(string json) => JsonSerializer.Deserialize<JsonElement>(json);
        private static (Error Error, InvalidArgumentDetails Details) Refused(Error? error)
        {
            Assert.NotNull(error);
            Assert.DoesNotContain("secret-member", V4Json.Serialize(error), StringComparison.Ordinal);
            return (error!, Assert.IsType<InvalidArgumentDetails>(error!.Details));
        }
        private static (Error Error, InvalidArgumentDetails Details) Typed(Type type, string json, string parameter = "value") =>
            Refused(TypedToolInput.For(type)!.Validate(Json(json), parameter));
        private static (Error Error, InvalidArgumentDetails Details) Built<T>(string json) where T : ConstructionSpec =>
            Refused(new ConstructionInput<T>(ConstructionProfile.Foundation).Read(json, "spec").Error);

        private const string Interface = "\"blockName\":\"B\",\"blockNumber\":1,\"inputs\":[],\"outputs\":[]";
        private static string Block(string operations, string extra = "") =>
            "{" + Interface + extra + ",\"structuredText\":{\"operations\":" + operations + "}}";

        [Theory, InlineData(true), InlineData(false)]
        public void Builders_name_the_empty_operations_the_unknown_member_and_the_wrong_op(bool fb)
        {
            (Error Error, InvalidArgumentDetails Details) Read(string json) => fb ? Built<FbBlockSpec>(json) : Built<FcBlockSpec>(json);
            var empty = Read(Block("[]"));
            Assert.Equal("/spec/structuredText/operations", empty.Details.Parameter);
            Assert.Equal("at least 1 item", empty.Details.Expected);
            Assert.Contains("At least 1 item is required", empty.Error.Message);

            var extra = Read(Block("[{\"op\":\"newline\"}]", ",\"secret-member\":\"x\""));
            Assert.Equal("/spec", extra.Details.Parameter);
            Assert.Equal("declared member name", extra.Details.Expected);
            Assert.Contains("titleZhCn", extra.Details.AllowedValues);
            Assert.Equal(fb, extra.Details.AllowedValues.Contains("statics"));
            Assert.Contains("a member is not declared", extra.Error.Message);

            var op = Read(Block("[{\"op\":\"asign\",\"target\":\"#Ready\",\"literalValue\":\"TRUE\"}]"));
            Assert.Equal("/spec/structuredText/operations/0/op", op.Details.Parameter);
            Assert.Equal("one of the allowed values", op.Details.Expected);
            Assert.Equal(new[] { "assign", "if", "elsif", "else", "endif", "symbol", "global", "local", "literal", "token", "blank", "newline", "line" },
                op.Details.AllowedValues);
        }

        [Fact]
        public void Global_db_names_the_empty_member_list_and_the_unknown_member()
        {
            var empty = Built<GlobalDbSpec>("""{"dbName":"D","dbNumber":10,"staticMembers":[]}""");
            Assert.Equal(("/spec/staticMembers", "at least 1 item"), (empty.Details.Parameter, empty.Details.Expected));
            var extra = Built<GlobalDbSpec>("""{"dbName":"D","dbNumber":10,"staticMembers":[{"name":"x","datatype":"Bool"}],"members":[]}""");
            Assert.Equal(("/spec", "declared member name"), (extra.Details.Parameter, extra.Details.Expected));
            Assert.Contains("staticMembers", extra.Details.AllowedValues);
            Assert.DoesNotContain("members", extra.Details.AllowedValues);
            Assert.Equal("/spec/tags", Built<PlcTagTableSpec>("""{"tableName":"T","tags":[]}""").Details.Parameter);
        }

        [Theory]
        [InlineData("""{"op":"assign","target":"#A"}""", "", "one of these members is required: source, literalValue")]
        [InlineData("""{"op":"assign","target":"#A","source":"#B","literalValue":"1"}""", "", "only one of these members is allowed: source, literalValue")]
        [InlineData("""{"op":"assign","source":"#B"}""", "/target", "a required member is missing")]
        [InlineData("""{"target":"#A","literalValue":"1"}""", "/op", "a required member is missing")]
        [InlineData("""{"op":"token","text":""}""", "/text", "must not be blank")]
        [InlineData("""{"op":"token","text":"x","secret-member":1}""", "", "a member is not declared")]
        [InlineData("""{"op":"line","items":[{"sym":"#A"},{"secret-member":"x"}]}""", "/items/1", "a member is not declared")]
        [InlineData("""{"op":"line","items":[{}]}""", "/items/0", "one of these members is required: sym, token, lit, raw")]
        [InlineData("""{"op":"line","items":[]}""", "/items", "At least 1 item is required")]
        [InlineData("""{"op":"assign","target":"#A..B","literalValue":"1"}""", "/target", "Invalid symbol path")]
        [InlineData("""{"op":"blank","count":0}""", "/count", "1..4096")]
        public void The_variant_is_chosen_by_op_and_its_own_error_is_reported(string operation, string field, string reason)
        {
            var refusal = Built<FbBlockSpec>(Block("[{\"op\":\"newline\"}," + operation + "]"));
            Assert.Equal("/spec/structuredText/operations/1" + field, refusal.Details.Parameter);
            Assert.Contains(reason, refusal.Error.Message);
        }

        [Fact]
        public void Conditional_ladder_kinds_list_every_allowed_kind()
        {
            string Rung(string series, string outputs) => "{\"blockName\":\"B\",\"blockNumber\":1,\"networks\":[{\"rung\":{\"series\":["
                + series + "],\"outputs\":[" + outputs + "]}}]}";
            var output = Built<LadFcBlockSpec>(Rung("", "{\"kind\":\"coill\",\"operand\":{\"global\":[\"A\"]}}"));
            Assert.Equal("/spec/networks/0/rung/outputs/0/kind", output.Details.Parameter);
            Assert.Equal(new[] { "call", "coil", "counter", "move", "reset", "set", "timer" },
                output.Details.AllowedValues.OrderBy(v => v, StringComparer.Ordinal));
            var condition = Built<LadFcBlockSpec>(Rung(
                "{\"kind\":\"open\",\"operand\":{\"global\":[\"A\"]}}", "{\"kind\":\"coil\",\"operand\":{\"global\":[\"A\"]}}"));
            Assert.Equal("/spec/networks/0/rung/series/0/kind", condition.Details.Parameter);
            Assert.Equal(new[] { "compare", "falling", "nc", "no", "or", "rising" },
                condition.Details.AllowedValues.OrderBy(v => v, StringComparer.Ordinal));
        }

        [Fact]
        public void Hardware_hmi_and_edit_variants_name_the_nested_field()
        {
            var plan = Typed(typeof(NetworkPlan), """{"operations":[{"type":"attachSubnett"}]}""");
            Assert.Equal("/value/operations/0/type", plan.Details.Parameter);
            Assert.NotEmpty(plan.Details.AllowedValues);

            var edit = Typed(typeof(BlockEdit[]), """[{"action":"setStartValue"}]""");
            Assert.Equal("/value/0/action", edit.Details.Parameter);
            Assert.Contains("setMemberStartValue", edit.Details.AllowedValues);
            var partial = Typed(typeof(BlockEdit[]), """[{"action":"setMemberStartValue","section":"Static","expectedValue":"1","value":"2"}]""");
            Assert.Equal("/value/0/memberPath", partial.Details.Parameter);

            var screen = Typed(typeof(TiaMcp.Logic.V4.Hmi.UnifiedScreenSpec), """{"items":[{"type":"Lamp","name":"A"}]}""");
            Assert.Equal("/value/items/0/type", screen.Details.Parameter);
            Assert.Contains("Text", screen.Details.AllowedValues);
            var button = Typed(typeof(TiaMcp.Logic.V4.Hmi.ClassicScreenSpec), """{"items":[{"type":"Text","name":"A","secret-member":1}]}""");
            Assert.Equal("/value/items/0", button.Details.Parameter);
            Assert.Contains("left", button.Details.AllowedValues);
        }

        [Theory]
        [InlineData("""{"message":"ReadTag","params":{}}""", "/value/params/tags", "array of strings")]
        [InlineData("""{"message":"BrowseTags","params":{},"x":1}""", "/value", "declared member name")]
        [InlineData("""{"message":"ReadTag","params":{"tags":[1]}}""", "/value/params/tags/0", "string")]
        [InlineData("""{"message":"Other","params":{},"x":1}""", "/value", "declared member name")]
        [InlineData("""{"message":"","params":{}}""", "/value/message", "string")]
        [InlineData("""{"params":{}}""", "/value/message", null)]
        public void Open_pipe_messages_choose_their_variant(string json, string pointer, string? expected)
        {
            var refusal = Typed(typeof(OpenPipeRequest), json);
            Assert.Equal(pointer, refusal.Details.Parameter);
            if (expected != null) Assert.Equal(expected, refusal.Details.Expected);
        }

        [Fact]
        public void Maps_and_row_rules_never_ask_for_the_object_they_have()
        {
            (Error Error, InvalidArgumentDetails Details) Item(string fields) =>
                Typed(typeof(TiaMcp.Logic.V4.Hmi.UnifiedScreenSpec), "{\"items\":[{\"type\":\"Text\",\"name\":\"A\"," + fields + "}]}");
            foreach (string field in new[] { "font", "padding" })
            {
                var value = Item("\"" + field + "\":{\"secret-member\":{}}");
                Assert.Equal("/value/items/0/" + field, value.Details.Parameter);
                Assert.StartsWith("map values of type ", value.Details.Expected);
                var name = Item("\"" + field + "\":{\" \":1}");
                Assert.Equal(("/value/items/0/" + field, "allowed member names"), (name.Details.Parameter, name.Details.Expected));
                var layout = Typed(typeof(TiaMcp.Logic.V4.Hmi.UnifiedLayoutSpec),
                    "{\"items\":[{\"type\":\"Rectangle\",\"name\":\"A\",\"" + field + "\":{}}]}");
                Assert.Equal(("/value/items/0/" + field, "no such member"), (layout.Details.Parameter, layout.Details.Expected));
            }
            var row = Typed(typeof(TemplateRow[]), """[{"fileName":"a.xml","values":{}},{"fileName":"secret-member.txt","values":{}}]""");
            Assert.Equal(("/value/1/fileName", "file name ending in .xml"), (row.Details.Parameter, row.Details.Expected));
        }

        [Fact]
        public void Rules_over_the_whole_list_name_the_row()
        {
            var duplicate = Typed(typeof(Artifact[]), """[{"id":"a"},{"id":"A"}]""");
            Assert.Equal(("/value/1/id", "unique id"), (duplicate.Details.Parameter, duplicate.Details.Expected));
            var missing = Typed(typeof(Artifact[]), """[{"id":"a","dependencies":["secret-member"]}]""");
            Assert.Equal("/value/0/dependencies", missing.Details.Parameter);
        }

        [Fact]
        public void Object_and_array_parameters_have_no_text_placeholder()
        {
            foreach (string parameter in new[] { "BuildPlcFbBlock.fbBlock", "BuildPlcFcBlock.fcBlock", "BuildPlcGlobalDb.globalDb" })
            {
                var name = parameter.Split('.');
                var example = Json(TiaMcp.Logic.ModelContextProtocol.ToolMetadata.Parameter(name[0], name[1])!.ExampleJson);
                Assert.Null(name[1] switch
                {
                    "fbBlock" => new ConstructionInput<FbBlockSpec>(ConstructionProfile.Foundation).Read(example, "spec").Error,
                    "fcBlock" => new ConstructionInput<FcBlockSpec>(ConstructionProfile.Foundation).Read(example, "spec").Error,
                    _ => new ConstructionInput<GlobalDbSpec>(ConstructionProfile.Foundation).Read(example, "spec").Error
                });
            }
        }

        [Fact]
        public void Exclusive_members_are_named()
        {
            var step = Typed(typeof(PropertyStep[]), """[{"property":"Screens","name":"A","index":1}]""");
            Assert.Equal("/value/0", step.Details.Parameter);
            Assert.Contains("only one of these members is allowed: name, index", step.Error.Message);
            Assert.Equal(new[] { "name", "index" }, step.Details.AllowedValues);
        }

        [Fact]
        public void Batch_rows_report_the_nested_argument_of_the_named_tool()
        {
            ToolTarget Target(string name, string field) => new ToolTarget(name, InputSchema.Object(new Dictionary<string, InputSchema> {
                [field] = InputSchema.Array(InputSchema.String(), 1) }, new[] { field }), new InputBudget(), read: true);
            var contract = ToolCallValidator.Create(ToolCallMode.ReadBatch, new[] { Target("First", "a"), Target("Second", "b") });
            var refusal = Refused(contract.Read("""[{"name":"Second","arguments":{"b":[]}}]""", "operations").Error);
            Assert.Equal("/operations/0/arguments/b", refusal.Details.Parameter);
            Assert.Contains("at least 1 item is required", refusal.Error.Message);
            refusal = Refused(contract.Read("""[{"name":"Third","arguments":{}}]""", "operations").Error);
            Assert.Equal("/operations/0/name", refusal.Details.Parameter);
            Assert.Equal(new[] { "First", "Second" }, refusal.Details.AllowedValues);
        }

        [Theory]
        [InlineData("title")]
        [InlineData("member")]
        [InlineData("item")]
        public void The_tool_boundary_keeps_the_reason_and_hides_the_undeclared_name(string unknown)
        {
            var value = new ConstructionInput<FbBlockSpec>(ConstructionProfile.Foundation);
            var tool = InputSchema.Object(new Dictionary<string, InputSchema> { ["fbBlock"] = new InputSchema(value.Schema) }, new[] { "fbBlock" });
            Error Restricted(string block)
            {
                var arguments = Json("{\"fbBlock\":" + block + "}");
                return tool.Restrict(tool.Validate(arguments, "arguments") ?? value.Read(arguments.GetProperty("fbBlock"), "fbBlock").Error!, arguments);
            }
            var extra = Refused(Restricted(Block("[{\"op\":\"newline\"}]", ",\"" + unknown + "\":1")));
            Assert.Equal(("/fbBlock", "declared member name"), (extra.Details.Parameter, extra.Details.Expected));
            Assert.Contains("statics", extra.Details.AllowedValues);
            Assert.Contains("/fbBlock: a member is not declared", extra.Error.Message);
            var op = Refused(Restricted(Block("[{\"op\":\"asign\",\"" + unknown + "\":1}]")));
            Assert.Equal("/fbBlock/structuredText/operations/0/op", op.Details.Parameter);
            Assert.Equal(13, op.Details.AllowedValues.Count);
            var empty = Refused(Restricted(Block("[]")));
            Assert.Equal(("/fbBlock/structuredText/operations", "at least 1 item"), (empty.Details.Parameter, empty.Details.Expected));
        }
    }
}
