// SPDX-License-Identifier: MPL-2.0

using NUnit.Framework;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NINA.Mcp.Test.Fakes;

/// <summary>Checks a tool's result against its <c>outputSchema</c>, and that the schema names every member of it.</summary>
internal static class ToolsOutputCheck {

    public static void Verify(string tool, JsonObject? schema, JsonObject? result) {
        Assert.That(schema, Is.Not.Null, $"{tool} has no outputSchema");
        Assert.That(result, Is.Not.Null, $"{tool} returned no structured content");
        Verify(schema!, result!, tool);
    }

    private static void Verify(JsonObject schema, JsonNode value, string path) {
        if (schema["type"] is not { } type) {
            return;
        }

        var kind = value.GetValueKind();

        var fits = type.GetValue<string>() switch {
            "string" => kind == JsonValueKind.String,
            "boolean" => kind is JsonValueKind.True or JsonValueKind.False,
            "number" => kind == JsonValueKind.Number,
            "integer" => kind == JsonValueKind.Number && value.ToJsonString().All(character => char.IsDigit(character) || character == '-'),
            "array" => kind == JsonValueKind.Array,
            _ => kind == JsonValueKind.Object
        };

        Assert.That(fits, Is.True, $"{path} should be {type}, is {value.ToJsonString()}");

        if (value is JsonArray items && schema["items"] is JsonObject itemSchema) {
            foreach (var item in items) {
                Verify(itemSchema, item!, path + "[]");
            }
        }

        if (value is JsonObject members && schema["properties"] is JsonObject properties) {
            foreach (var (name, member) in members) {
                Assert.That(properties.ContainsKey(name), Is.True, $"{path}.{name} is not in the outputSchema");
                Verify(properties[name]!.AsObject(), member!, $"{path}.{name}");
            }
        }
    }
}
