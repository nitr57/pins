// SPDX-License-Identifier: MPL-2.0

using NINA.Mcp.Jobs;
using NINA.Mcp.Observatory;
using NINA.Mcp.Tools;
using NINA.Mcp.Tools.Catalog;
using System.Text.Json.Nodes;

namespace NINA.Mcp.Resources;

/// <summary>The resources of pins: what get_status and get_sequence show in short, here with every detail.</summary>
internal static class PinsResources {

    public const string StatusUri = "pins://status";

    public const string SequenceUri = "pins://sequence";

    /// <summary>Deep enough for any real sequence, and an end for a broken one.</summary>
    private const int SequenceDepth = 20;

    public static McpResource Status(IPinsObservatory observatory, IJobManager jobs) {
        return new McpResource(
            StatusUri,
            "status",
            "Observatory status",
            "Every device slot with all its readings, the state of the sequence and the running jobs.",
            () => ToJson(GetStatusTool.Payload(observatory.GetStatus(), jobs, only: null, brief: false)));
    }

    public static McpResource Sequence(IPinsObservatory observatory) {
        return new McpResource(
            SequenceUri,
            "sequence",
            "Advanced sequence",
            "The sequence loaded in the advanced sequencer as a tree, at full depth, with status and details of every item.",
            () => {
                var snapshot = observatory.GetSequence(SequenceDepth);

                return ToJson(new {
                    snapshot.Initialized,
                    snapshot.Running,
                    snapshot.Name,
                    nodes = snapshot.Nodes.Select(GetSequenceTool.Shorten).ToList()
                });
            });
    }

    private static JsonObject ToJson(object payload) {
        return ToolCallResult.Json(payload).Structured!;
    }
}
