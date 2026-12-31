// SPDX-License-Identifier: MPL-2.0

using System.Text.Json.Nodes;

namespace NINA.Mcp.Tools;

/// <summary>
/// The <c>outputSchema</c> of a tool, written as a compact shape: <c>{ count: integer, images: [{ id: integer }], data: any }</c>
/// with the types string, number, integer, boolean, object (free members) and any.
/// </summary>
/// <remarks>
/// Every member may be missing, because nulls are left out, so the schema requires none. Clients check structured content
/// against it also when a call fails: every schema therefore allows <c>error</c>.
/// </remarks>
public static class OutputShape {

    /// <summary>What <see cref="JobPayload"/> returns.</summary>
    public const string Job =
        "{ job: " + JobBody + ", next: string, stopErrors: [string] }";

    public const string JobBody =
        "{ id: string, kind: string, description: string, resource: string, state: string, cancelRequested: boolean, "
        + "startedAt: string, finishedAt: string, "
        + "outcome: { success: boolean, message: string, code: string, action: string, data: any } }";

    /// <summary>What a tool without further data returns.</summary>
    public const string Operation = "{ success: boolean, message: string }";

    private const string Error = "{ code: string, reason: string, action: string }";

    public static JsonObject ToSchema(string shape) {
        var position = 0;
        var schema = Read(shape, ref position);

        Skip(shape, ref position);

        if (position != shape.Length || schema["properties"] is not JsonObject members) {
            throw new FormatException($"Not an object shape: {shape}");
        }

        members["error"] = ToNode(Error);

        return schema;
    }

    private static JsonObject ToNode(string shape) {
        var position = 0;

        return Read(shape, ref position);
    }

    private static JsonObject Read(string shape, ref int position) {
        Skip(shape, ref position);

        if (Take(shape, ref position, '[')) {
            var items = Read(shape, ref position);

            Expect(shape, ref position, ']');

            return new JsonObject {
                ["type"] = "array",
                ["items"] = items
            };
        }

        if (Take(shape, ref position, '{')) {
            var members = new JsonObject();

            do {
                var name = ReadWord(shape, ref position);

                Expect(shape, ref position, ':');
                members[name] = Read(shape, ref position);
            } while (Take(shape, ref position, ','));

            Expect(shape, ref position, '}');

            return new JsonObject {
                ["type"] = "object",
                ["properties"] = members
            };
        }

        var type = ReadWord(shape, ref position);

        return type switch {
            "any" => [],
            "string" or "number" or "integer" or "boolean" or "object" => new JsonObject { ["type"] = type },
            _ => throw new FormatException($"Unknown type '{type}' in {shape}")
        };
    }

    private static string ReadWord(string shape, ref int position) {
        Skip(shape, ref position);

        var start = position;

        while (position < shape.Length && char.IsLetterOrDigit(shape[position])) {
            position++;
        }

        return position > start ? shape[start..position] : throw new FormatException($"Name or type expected at {start} in {shape}");
    }

    private static bool Take(string shape, ref int position, char character) {
        Skip(shape, ref position);

        if (position >= shape.Length || shape[position] != character) {
            return false;
        }

        position++;

        return true;
    }

    private static void Expect(string shape, ref int position, char character) {
        if (!Take(shape, ref position, character)) {
            throw new FormatException($"'{character}' expected at {position} in {shape}");
        }
    }

    private static void Skip(string shape, ref int position) {
        while (position < shape.Length && char.IsWhiteSpace(shape[position])) {
            position++;
        }
    }
}
