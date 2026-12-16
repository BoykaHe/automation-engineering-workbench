using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using TiaMcp.Logic.V4.Construction;
using TiaMcp.Logic.V4.Domain;
using TiaMcp.Logic.V4.Hmi;
using TiaMcp.Core.Protocol.V4;

namespace TiaMcp.Logic.V4.Inputs
{
    // SDK-independent access to the very same contracts used by typed callers.
    // Tool-specific policies (allowed attributes/actions, release and target) remain
    // in the owning tool; this boundary checks the input type before invocation.
    internal sealed class TypedToolInput
    {
        internal JsonElement Schema { get; }
        private readonly Func<JsonElement, string, Error?> validate;
        private TypedToolInput(JsonElement schema, Func<JsonElement, string, Error?> validate)
        { Schema = schema; this.validate = validate; }
        internal Error? Validate(JsonElement value, string parameter) => validate(value, parameter);

        private static TypedToolInput From<T>(InputContract<T> contract) => new TypedToolInput(contract.Schema,
            (value, parameter) => contract.Read(value, parameter).Error);
        private static TypedToolInput Domain<T>() => From(DomainValidation.Contract<T>());
        private static TypedToolInput Hmi<T>() where T : HmiObject => From(HmiInputs.Contract<T>());
        private static TypedToolInput Construction<T>() where T : ConstructionNode
        {
            var contract = new ConstructionInput<T>();
            return new TypedToolInput(contract.Schema, (value, parameter) => contract.Read(value, parameter).Error);
        }
        private static TypedToolInput Generic(string method, Type type) => (TypedToolInput)typeof(TypedToolInput)
            .GetMethod(method, BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(type).Invoke(null, null)!;

        // A contract depends only on its CLR type, so each type is built once per process and shared read-only (ARCH-5C).
        private static readonly ProcessCache<Type, TypedToolInput?> Contracts = new ProcessCache<Type, TypedToolInput?>(Build);
        internal static TypedToolInput? For(Type type) => Contracts.Get(Nullable.GetUnderlyingType(type) ?? type);

        private static TypedToolInput? Build(Type type)
        {
            type = Nullable.GetUnderlyingType(type) ?? type;
            var input = BuildContract(type);
            return input == null || !FieldTexts.TryGetValue(type, out var texts) ? input
                : new TypedToolInput(Described(input.Schema, texts), input.validate);
        }

        // Short texts for fields whose name does not say enough. They are added to the published schema only; validation keeps
        // the plain one. A field that several variants share is described in the first of them, so the tool list stays small.
        private static JsonElement Described(JsonElement schema, IReadOnlyDictionary<string, string> texts)
        {
            var open = texts.ToDictionary(text => text.Key, text => text.Value, StringComparer.Ordinal);
            void Visit(JsonNode? node)
            {
                if (node is JsonArray items) foreach (var item in items) Visit(item);
                if (node is not JsonObject value) return;
                if (value["properties"] is JsonObject fields)
                    foreach (var field in fields)
                        if (field.Value is JsonObject shape && open.TryGetValue(field.Key, out var text))
                        {
                            shape["description"] = text;
                            open.Remove(field.Key);
                        }
                foreach (var child in value) Visit(child.Value);
            }
            var root = JsonNode.Parse(schema.GetRawText());
            Visit(root);
            return JsonSerializer.SerializeToElement(root);
        }

        private static readonly IReadOnlyDictionary<Type, IReadOnlyDictionary<string, string>> FieldTexts =
            new Dictionary<Type, IReadOnlyDictionary<string, string>>
        {
            [typeof(PropertyStep[])] = new Dictionary<string, string>
            {
                ["property"] = "Public property to follow, e.g. Screens.",
                ["name"] = "Exact member of that collection.",
                ["key"] = "Member property that name matches; default Name.",
            },
            [typeof(MotionTarget)] = new Dictionary<string, string>
            {
                ["devicePath"] = "Station path from GetProjectTree.",
                ["itemPath"] = "Device-item names from the station down to the module.",
                ["secondItemPath"] = "Second device item in the same station.",
                ["connectOption"] = "Default or AllowAllModules.",
                ["channelIndex"] = "Measuring input: channel index on the device item.",
                ["channelType"] = "Analog, Digital or Technology.",
                ["channelIoType"] = "Input, Output or Complex.",
                ["channelNumber"] = "Channel number from ListDeviceItemChannels.",
                ["dbMemberPath"] = "Data block member that holds the telegram.",
                ["plcTagPath"] = "PLC tag as 'Group/Table/Tag'.",
                ["address"] = "Bit address.",
                ["inputBitAddress"] = "Bit address of the input telegram.",
                ["outputBitAddress"] = "Bit address of the output telegram.",
            },
            [typeof(NetworkPlan)] = new Dictionary<string, string>
            {
                ["anchorDeviceItemPath"] = "Device item whose PROFINET node creates or finds the subnet, from GetProjectTree.",
                ["deviceItemPath"] = "Device item to attach, from GetProjectTree.",
                ["interfaceIndex"] = "0-based position among its Ethernet nodes.",
                ["subnetType"] = "IndustrialEthernet, PROFINET or PN/IE.",
                ["ip"] = "IPv4 address for the node.",
                ["cpuPath"] = "CPU device-item path from GetProjectTree.",
                ["exactAttributes"] = "CPU attribute names read from the device, with their new values.",
            },
            [typeof(BlockEdit[])] = new Dictionary<string, string>
            {
                ["networkIndex"] = "0-based network.",
                ["section"] = "Interface section, e.g. Static; None for a data type.",
                ["memberPath"] = "Member path with slashes, e.g. Motor/Speed.",
                ["culture"] = "Language tag, e.g. zh-CN.",
                ["expectedValue"] = "Current value; the change is refused when it differs.",
                ["value"] = "New value.",
            },
            [typeof(PlcArtifactSpec)] = new Dictionary<string, string>
            {
                ["members"] = "udt: members of the data type.",
                ["datatype"] = "TIA data type, e.g. Bool.",
                ["startValue"] = "Start value as TIA writes it.",
                ["tableName"] = "tagtable: name of the tag table.",
                ["logicalAddress"] = "Absolute address, e.g. %I0.0.",
                ["dbName"] = "globaldb: name of the data block.",
                ["staticMembers"] = "Members of the data block.",
                ["blockName"] = "fc and fb: name of the block.",
                ["structuredText"] = "Body as ordered operations.",
                ["literalValue"] = "Literal to assign, instead of source.",
                ["target"] = "Variable that is assigned.",
            },
        };

        private static TypedToolInput? BuildContract(Type type)
        {
            if (type == typeof(Testing.PlcTestCaseDocument)) return From(new InputContract<Testing.PlcTestCaseDocument>(
                Testing.PlcTestCaseDocument.Schema, new InputBudget()));
            if (DomainSchemas.Has(type)) return Generic(nameof(Domain), type);
            if (typeof(ConstructionNode).IsAssignableFrom(type)) return Generic(nameof(Construction), type);
            if (typeof(HmiObject).IsAssignableFrom(type)) return Generic(nameof(Hmi), type);
            if (type == typeof(PropertyStep[])) return From(new InputContract<PropertyStep[]>(InputSchema.Array(
                new InputSchema(V4Json
                        .ParseInput("{\"type\":\"object\",\"additionalProperties\":false,\"required\":[\"property\"],\"properties\":{\"property\":{\"type\":\"string\",\"minLength\":1},\"name\":{\"type\":\"string\",\"minLength\":1},\"key\":{\"type\":\"string\",\"enum\":[\"Name\",\"PropertyName\"]},\"index\":{\"type\":\"integer\",\"minimum\":0,\"maximum\":2147483647}},\"not\":{\"required\":[\"name\",\"index\"]}}")),
                    maximum: 24), new InputBudget(32768)));
            if (type == typeof(ParameterRef[])) return From(NumberListValidator.ParameterReferences());
            if (type == typeof(Scalar)) return From(new InputContract<Scalar>(InputSchema.Scalar(), new InputBudget()));
            if (type == typeof(CompositeAttributeMap)) return From(CompositeAttributeMapValidator.Generic());
            // Shape only (closed {name, value} rows, Scalar values, unique names); the tool applies its
            // dryRun/confirmWrite and target value policy through WriteValueValidator.Create.
            if (type == typeof(WriteValue[])) return From(WriteValueValidator.Runtime());
            if (type == typeof(ToolArguments)) return From(new InputContract<ToolArguments>(
                InputSchema.Map(new InputSchema(V4Json.ParseInput("{}"))), new InputBudget()));
            if (type == typeof(NativeValue)) return From(new InputContract<NativeValue>(NativeSchema(), new InputBudget()));
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(AttributeMap<>))
                return Generic(nameof(Map), type.GetGenericArguments()[0]);
            if (type.IsArray && For(type.GetElementType()!) is TypedToolInput element)
                return Generic(nameof(Array), type.GetElementType()!);
            return null;
        }

        private static TypedToolInput Map<T>() => From(new InputContract<AttributeMap<T>>(CollectionSchema(typeof(T), false), new InputBudget()));
        private static TypedToolInput Array<T>() => From(new InputContract<T[]>(CollectionSchema(typeof(T), true), new InputBudget()));
        private static InputSchema CollectionSchema(Type type, bool array)
        {
            var value = JsonNode.Parse(ValueSchema(type).Json.GetRawText())!.AsObject();
            var definitions = value["$defs"]?.DeepClone();
            value.Remove("$defs");
            var schema = new JsonObject { ["type"] = array ? "array" : "object", [array ? "items" : "additionalProperties"] = value };
            if (definitions != null) schema["$defs"] = definitions;
            return new InputSchema(JsonSerializer.SerializeToElement(schema));
        }
        private static InputSchema ValueSchema(Type type)
        {
            if (For(type) is TypedToolInput input) return new InputSchema(input.Schema);
            if (type == typeof(string)) return InputSchema.String();
            if (type == typeof(bool)) return InputSchema.Boolean();
            if (type == typeof(int)) return InputSchema.Integer();
            throw new ArgumentException("No typed input contract for " + type.FullName);
        }
        private static InputSchema NativeSchema() => new InputSchema(V4Json.ParseInput(
            "{\"$ref\":\"#/$defs/value\",\"$defs\":{\"value\":{\"anyOf\":[{\"type\":[\"null\",\"boolean\",\"number\",\"string\"]},{\"type\":\"array\",\"items\":{\"$ref\":\"#/$defs/value\"}},{\"type\":\"object\",\"additionalProperties\":{\"$ref\":\"#/$defs/value\"}}]}}}"));
    }
}
