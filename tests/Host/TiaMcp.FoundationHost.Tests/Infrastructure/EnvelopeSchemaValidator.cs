using System.Globalization;
using System.Text;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using Xunit;
using TiaMcp.McpSdk;

internal static class EnvelopeSchemaValidator
{
    internal static void AssertReply(Tool tool, CallToolResult reply, string release)
    {
        Assert.True(tool.OutputSchema.HasValue, $"{release} {tool.Name} has no outputSchema.");
        var actual = JsonSerializer.SerializeToElement(reply.Structured());
        string? failure = Validate(tool.OutputSchema.Value, actual);
        Assert.True(failure == null, $"{release} {tool.Name}: {failure}");
    }

    internal static string? Validate(JsonElement schema, JsonElement value)
    {
        CheckSchema(schema);
        return CheckValue(schema, value, "$");
    }

    // Inspect even the unused branches, including schemas for absent optional properties.
    private static void CheckSchema(JsonElement schema)
    {
        if (schema.ValueKind is JsonValueKind.True or JsonValueKind.False) return;
        foreach (var keyword in schema.EnumerateObject())
            switch (keyword.Name)
            {
                case "properties":
                    foreach (var field in keyword.Value.EnumerateObject()) CheckSchema(field.Value);
                    break;
                case "oneOf": case "anyOf":
                    foreach (var branch in keyword.Value.EnumerateArray()) CheckSchema(branch);
                    break;
                case "additionalProperties" when keyword.Value.ValueKind is JsonValueKind.True or JsonValueKind.False or JsonValueKind.Object:
                case "propertyNames": case "items": case "not": case "if": case "then": case "else":
                    CheckSchema(keyword.Value);
                    break;
                case "description":
                case "format" when keyword.Value.GetString() == "date-time":
                case "type": case "required": case "const": case "enum": case "minLength": case "minimum":
                    break;
                default: throw new NotSupportedException($"Unsupported envelope schema keyword or format: {keyword}");
            }
    }

    private static string? CheckValue(JsonElement schema, JsonElement value, string path)
    {
        if (schema.ValueKind == JsonValueKind.True) return null;
        if (schema.ValueKind == JsonValueKind.False) return $"{path}: rejected by false schema";
        foreach (var rule in schema.EnumerateObject())
        {
            var expected = rule.Value;
            switch (rule.Name)
            {
                case "type" when !(expected.ValueKind == JsonValueKind.Array
                    ? expected.EnumerateArray().Any(t => HasType(value, t.GetString())) : HasType(value, expected.GetString())):
                case "const" when !JsonElement.DeepEquals(value, expected):
                case "enum" when !expected.EnumerateArray().Any(v => JsonElement.DeepEquals(v, value)):
                case "minLength" when value.ValueKind == JsonValueKind.String && value.GetString()!.EnumerateRunes().Count() < expected.GetInt32():
                case "minimum" when value.ValueKind == JsonValueKind.Number && value.GetDecimal() < expected.GetDecimal():
                case "format" when value.ValueKind == JsonValueKind.String && !IsTimestamp(value.GetString()!):
                case "not" when CheckValue(expected, value, path) == null:
                    return $"{path}: expected {rule.Name} {expected.GetRawText()}, got {value.GetRawText()}";
                case "if":
                    string branchName = CheckValue(expected, value, path) == null ? "then" : "else";
                    if (schema.TryGetProperty(branchName, out var branchSchema)
                        && CheckValue(branchSchema, value, path) is { } branchFailure) return branchFailure;
                    break;
                case "required" when value.ValueKind == JsonValueKind.Object:
                    foreach (var name in expected.EnumerateArray())
                        if (!value.TryGetProperty(name.GetString()!, out _)) return $"{path}/{name}: required property is missing";
                    break;
                case "properties" when value.ValueKind == JsonValueKind.Object:
                    foreach (var field in expected.EnumerateObject())
                        if (value.TryGetProperty(field.Name, out var child)
                            && CheckValue(field.Value, child, path + "/" + field.Name) is { } failure) return failure;
                    break;
                case "propertyNames" when value.ValueKind == JsonValueKind.Object:
                    foreach (var field in value.EnumerateObject())
                        if (CheckValue(expected, JsonSerializer.SerializeToElement(field.Name), path) is { } nameFailure) return nameFailure;
                    break;
                case "additionalProperties" when value.ValueKind == JsonValueKind.Object && expected.ValueKind != JsonValueKind.True:
                    bool hasProperties = schema.TryGetProperty("properties", out var properties);
                    foreach (var field in value.EnumerateObject())
                    {
                        if (hasProperties && properties.TryGetProperty(field.Name, out _)) continue;
                        string fieldPath = path + "/" + field.Name;
                        if (expected.ValueKind == JsonValueKind.False) return $"{fieldPath}: property is not allowed";
                        if (CheckValue(expected, field.Value, fieldPath) is { } extraFailure) return extraFailure;
                    }
                    break;
                case "items" when value.ValueKind == JsonValueKind.Array:
                    int index = 0;
                    foreach (var item in value.EnumerateArray())
                        if (CheckValue(expected, item, path + "/" + index++) is { } itemFailure) return itemFailure;
                    break;
                case "oneOf": case "anyOf":
                    var failures = expected.EnumerateArray().Select(branch => CheckValue(branch, value, path)).ToArray();
                    int matches = failures.Count(failure => failure == null);
                    if (matches == 0 || rule.Name == "oneOf" && matches != 1)
                        return $"{path}: {rule.Name} matched {matches} branches. {string.Join(" | ", failures.Distinct())}";
                    break;
            }
        }
        return null;
    }

    private static bool IsTimestamp(string text) => DateTimeOffset.TryParseExact(text,
        new[] { "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz" },
        CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out _);

    private static bool HasType(JsonElement value, string? type) => type switch
    {
        "object" => value.ValueKind == JsonValueKind.Object,
        "null" => value.ValueKind == JsonValueKind.Null,
        "array" => value.ValueKind == JsonValueKind.Array,
        "string" => value.ValueKind == JsonValueKind.String,
        "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
        "integer" => value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out decimal number) && decimal.IsInteger(number),
        _ => throw new NotSupportedException($"Unsupported envelope schema type: {type}")
    };
}

public sealed class EnvelopeSchemaValidatorTests
{
    [Theory]
    [InlineData("""{"oneOf":[{"type":"integer"},{"minimum":0}]}""", "1", false)]
    [InlineData("""{"anyOf":[{"const":4},{"type":["null","string"]}]}""", "null", true)]
    [InlineData("""{"not":{"enum":["known"]}}""", "\"known\"", false)]
    [InlineData("""{"items":{"type":"integer","minimum":0}}""", "[1,-1]", false)]
    [InlineData("""{"required":["x"],"properties":{"x":{"type":["null","object"]}}}""", "{}", false)]
    [InlineData("""{"propertyNames":{"enum":["write"]}}""", """{"write":false}""", true)]
    [InlineData("""{"propertyNames":{"enum":["write"]}}""", """{"write":"done","extra":"write"}""", false)]
    [InlineData("""{"propertyNames":false}""", """["write"]""", true)]
    [InlineData("""{"properties":{"x":{"minLength":2}}}""", """{"x":"😀"}""", false)]
    [InlineData("""{"format":"date-time"}""", "\"2026-11-27T09:08:07.1234567Z\"", true)]
    [InlineData("""{"format":"date-time"}""", "\"11/27/2026 9:08 AM\"", false)]
    [InlineData("""{"description":"Nonempty text","type":"string","minLength":1}""", "\"\"", false)]
    [InlineData("""{"if":{"type":"string"},"then":{"minLength":2},"else":{"minimum":0}}""", "\"ab\"", true)]
    [InlineData("""{"if":{"type":"string"},"then":{"minLength":2},"else":{"minimum":0}}""", "\"a\"", false)]
    [InlineData("""{"else":{"minimum":0},"then":{"minLength":2},"if":{"type":"string"}}""", "-1", false)]
    [InlineData("""{"if":{"type":"string"},"then":false}""", "3", true)]
    [InlineData("""{"if":true,"else":false}""", "3", true)]
    [InlineData("""{"then":false,"else":false}""", "3", true)]
    [InlineData("""{"if":false,"else":false}""", "3", false)]
    public void Validates_envelope_keywords(string schema, string value, bool valid)
    {
        using var definition = JsonDocument.Parse(schema);
        using var reply = JsonDocument.Parse(value);
        Assert.Equal(valid, EnvelopeSchemaValidator.Validate(definition.RootElement, reply.RootElement) == null);
    }

    [Theory]
    [InlineData("""{"properties":{"write":{}},"additionalProperties":false}""", """{"write":"done","extra":1}""", "$/extra: property is not allowed")]
    [InlineData("""{"additionalProperties":false,"properties":{"write":{}}}""", """{"write":"done"}""", null)]
    [InlineData("""{"properties":{"write":{}},"additionalProperties":{"type":"integer"}}""", """{"write":"done","extra":1}""", null)]
    [InlineData("""{"additionalProperties":{"type":"integer"}}""", """{"x":1,"y":true}""", """$/y: expected type "integer", got true""")]
    [InlineData("""{"additionalProperties":true}""", """{"extra":{"nested":1}}""", null)]
    public void Validates_additional_properties(string schema, string value, string? expectedFailure)
    {
        using var definition = JsonDocument.Parse(schema);
        using var reply = JsonDocument.Parse(value);
        Assert.Equal(expectedFailure, EnvelopeSchemaValidator.Validate(definition.RootElement, reply.RootElement));
    }

    [Fact]
    public void Unsupported_keywords_fail_even_in_unvisited_branches()
    {
        using var schema = JsonDocument.Parse("""{"properties":{"absent":{"pattern":"."}}}""");
        Assert.Throws<NotSupportedException>(() => EnvelopeSchemaValidator.Validate(schema.RootElement, JsonSerializer.SerializeToElement(new { })));
    }

    [Theory]
    [InlineData("""{"if":false,"then":{"pattern":"."}}""")]
    [InlineData("""{"if":true,"else":{"pattern":"."}}""")]
    public void Unsupported_keywords_fail_in_unselected_conditional_branches(string definition)
    {
        using var schema = JsonDocument.Parse(definition);
        Assert.Throws<NotSupportedException>(() => EnvelopeSchemaValidator.Validate(schema.RootElement, JsonSerializer.SerializeToElement(1)));
    }
}
