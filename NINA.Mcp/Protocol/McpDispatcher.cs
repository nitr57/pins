// SPDX-License-Identifier: MPL-2.0

using Microsoft.Extensions.Logging;
using NINA.Mcp.Jobs;
using NINA.Mcp.Logs;
using NINA.Mcp.Observatory;
using NINA.Mcp.Prompts;
using NINA.Mcp.Resources;
using NINA.Mcp.Tools;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NINA.Mcp.Protocol;

/// <summary>Result of dispatching one JSON-RPC message.</summary>
/// <param name="Response">The response to send, or null for notifications and client responses.</param>
/// <param name="InitializedProtocolVersion">Set when the message was a successful <c>initialize</c> request.</param>
/// <param name="CanElicit">With <c>initialize</c>: the client can show the user a form (elicitation).</param>
public sealed record McpDispatchResult(JsonObject? Response, string? InitializedProtocolVersion = null, bool CanElicit = false) {

    public static McpDispatchResult None { get; } = new(Response: null);
}

/// <summary>
/// Transport independent MCP server: validates JSON-RPC 2.0 messages and handles the lifecycle (<c>initialize</c>,
/// notifications, <c>ping</c>), the tools, resources and prompts. Stateless; sessions, and with them
/// <c>notifications/cancelled</c>, are the transport's business.
/// </summary>
public sealed class McpDispatcher {

    public const string ServerName = "pins";

    public const string ServerTitle = "PI 'N' Stars";

    // Each for full access and for read-only mode: the rights can change while the server runs.
    private readonly IReadOnlyList<McpTool> tools;
    private readonly IReadOnlyList<McpTool> readOnlyTools;
    private readonly Dictionary<string, McpTool> toolsByName;
    private readonly McpServerInstructions instructions;
    private readonly McpServerOptions options;
    private readonly IMcpAccess access;
    private readonly ToolContext toolContext;
    private readonly IReadOnlyList<McpResource> resources;
    private readonly IReadOnlyList<McpPrompt> prompts;
    private readonly ILogger<McpDispatcher> logger;

    public McpDispatcher(
        IEnumerable<McpTool> tools,
        McpServerInstructions instructions,
        McpServerOptions options,
        ToolContext toolContext,
        ILogger<McpDispatcher> logger,
        IEnumerable<McpResource>? resources = null,
        IEnumerable<McpPrompt>? prompts = null,
        IMcpAccess? access = null) {
        this.instructions = instructions;
        this.options = options;
        this.toolContext = toolContext;
        this.resources = resources?.ToList() ?? [];
        this.prompts = prompts?.ToList() ?? [];
        this.access = access ?? new FixedMcpAccess(options);
        this.logger = logger;

        this.tools = tools.ToList();
        readOnlyTools = this.tools.Where(tool => tool.AllowedInReadOnlyMode).ToList();
        toolsByName = new Dictionary<string, McpTool>(StringComparer.Ordinal);

        foreach (var tool in this.tools) {
            if (!toolsByName.TryAdd(tool.Name, tool)) {
                throw new InvalidOperationException($"Duplicate MCP tool name '{tool.Name}'.");
            }
        }
    }

    /// <summary>The tools clients can see and call (read-only mode applied).</summary>
    public IReadOnlyList<McpTool> VisibleTools => access.Current.ReadOnly ? readOnlyTools : tools;

    private IEnumerable<McpPrompt> VisiblePrompts {
        get {
            var readOnly = access.Current.ReadOnly;

            return prompts.Where(prompt => !(readOnly && prompt.ControlsHardware));
        }
    }

    /// <summary>
    /// Handles one message of a POST body (a single message or one element of a batch).
    /// </summary>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled (request aborted).</exception>
    public Task<McpDispatchResult> DispatchAsync(JsonElement message, CancellationToken cancellationToken) {
        return DispatchAsync(message, McpClientLink.None, cancellationToken);
    }

    /// <summary>As above, for a request during which the server can send something to the client.</summary>
    public async Task<McpDispatchResult> DispatchAsync(
        JsonElement message,
        McpClientLink link,
        CancellationToken cancellationToken) {
        if (message.ValueKind != JsonValueKind.Object) {
            return Error(null, JsonRpcErrorCodes.InvalidRequest, "A JSON-RPC message must be an object.");
        }

        var hasId = message.TryGetProperty("id", out var idElement);
        var idIsValid = hasId && idElement.ValueKind is JsonValueKind.String or JsonValueKind.Number;
        var id = idIsValid ? JsonRpc.CopyId(idElement) : null;

        if (!message.TryGetProperty("jsonrpc", out var version)
            || version.ValueKind != JsonValueKind.String
            || version.GetString() != JsonRpc.Version) {
            return Error(id, JsonRpcErrorCodes.InvalidRequest, "The 'jsonrpc' member must be \"2.0\".");
        }

        if (!message.TryGetProperty("method", out var methodElement)) {
            if (hasId && (message.TryGetProperty("result", out _) || message.TryGetProperty("error", out _))) {
                // A response to a server request; the transport has already passed on those it waits for.
                return McpDispatchResult.None;
            }

            return Error(id, JsonRpcErrorCodes.InvalidRequest, "The message has no 'method'.");
        }

        if (methodElement.ValueKind != JsonValueKind.String) {
            return Error(id, JsonRpcErrorCodes.InvalidRequest, "The 'method' member must be a string.");
        }

        if (hasId && !idIsValid) {
            return Error(null, JsonRpcErrorCodes.InvalidRequest, "The 'id' member must be a string or a number.");
        }

        var method = methodElement.GetString()!;

        if (!hasId) {
            // Notifications (notifications/initialized, ...) need no action here and get no answer.
            return McpDispatchResult.None;
        }

        message.TryGetProperty("params", out var parameters);

        try {
            switch (method) {
                case "initialize":
                    return Initialize(id, parameters);

                case "ping":
                    return new McpDispatchResult(JsonRpc.Result(id, new JsonObject()));

                case "tools/list":
                    return new McpDispatchResult(JsonRpc.Result(id, ListTools()));

                case "tools/call":
                    var callResult = await CallToolAsync(parameters, link, cancellationToken).ConfigureAwait(false);

                    return new McpDispatchResult(JsonRpc.Result(id, callResult));

                case "resources/list":
                    return new McpDispatchResult(JsonRpc.Result(id, ListResources()));

                case "resources/templates/list":
                    return new McpDispatchResult(JsonRpc.Result(id, new JsonObject { ["resourceTemplates"] = new JsonArray() }));

                case "resources/read":
                    return new McpDispatchResult(JsonRpc.Result(id, ReadResource(parameters)));

                case "prompts/list":
                    return new McpDispatchResult(JsonRpc.Result(id, ListPrompts()));

                case "prompts/get":
                    return new McpDispatchResult(JsonRpc.Result(id, GetPrompt(parameters)));

                default:
                    return Error(id, JsonRpcErrorCodes.MethodNotFound, $"Method '{method}' is not supported.");
            }
        } catch (JsonRpcException ex) {
            return Error(id, ex.Code, ex.Message);
        } catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            throw;
        } catch (Exception ex) {
            logger.LogError(ex, "MCP method {Method} failed", method);

            // Details (driver messages, paths) go to the log only: this response also reaches unauthenticated clients.
            return Error(id, JsonRpcErrorCodes.InternalError, "Internal error; the pins log has details.");
        }
    }

    private McpDispatchResult Initialize(JsonNode? id, JsonElement parameters) {
        string? requested = null;

        if (parameters.ValueKind != JsonValueKind.Undefined) {
            if (parameters.ValueKind != JsonValueKind.Object) {
                throw new JsonRpcException(JsonRpcErrorCodes.InvalidParams, "The initialize params must be an object.");
            }

            if (parameters.TryGetProperty("protocolVersion", out var versionElement)
                && versionElement.ValueKind == JsonValueKind.String) {
                requested = versionElement.GetString();
            }
        }

        var negotiated = McpProtocolVersions.Negotiate(requested);

        var result = new JsonObject {
            ["protocolVersion"] = negotiated,
            ["capabilities"] = new JsonObject {
                ["tools"] = new JsonObject {
                    ["listChanged"] = false
                },
                ["resources"] = new JsonObject {
                    ["subscribe"] = false,
                    ["listChanged"] = false
                },
                ["prompts"] = new JsonObject {
                    ["listChanged"] = false
                }
            },
            ["serverInfo"] = new JsonObject {
                ["name"] = ServerName,
                ["title"] = ServerTitle,
                ["version"] = options.ServerVersion
            }
        };

        var guide = instructions.For(access.Current.ReadOnly);

        if (!string.IsNullOrWhiteSpace(guide)) {
            result["instructions"] = guide;
        }

        return new McpDispatchResult(JsonRpc.Result(id, result), negotiated, CanElicit(negotiated, parameters));
    }

    /// <summary>Elicitation exists since 2025-06-18; since 2025-11-25 a client may offer only the URL kind.</summary>
    private static bool CanElicit(string protocolVersion, JsonElement parameters) {
        return protocolVersion != McpProtocolVersions.Oldest
            && parameters.ValueKind == JsonValueKind.Object
            && parameters.TryGetProperty("capabilities", out var capabilities)
            && capabilities.ValueKind == JsonValueKind.Object
            && capabilities.TryGetProperty("elicitation", out var elicitation)
            && elicitation.ValueKind == JsonValueKind.Object
            && (elicitation.TryGetProperty("form", out _) || !elicitation.EnumerateObject().Any());
    }

    private JsonObject ListTools() {
        var items = new JsonArray();

        foreach (var tool in VisibleTools) {
            items.Add(DescribeTool(tool));
        }

        return new JsonObject {
            ["tools"] = items
        };
    }

    /// <summary>The <c>tools/list</c> entry of a tool.</summary>
    internal static JsonObject DescribeTool(McpTool tool) {
        var annotations = tool.Annotations;

        var description = new JsonObject {
            ["name"] = tool.Name,
            ["title"] = tool.Title,
            ["description"] = tool.Description,
            ["inputSchema"] = tool.InputSchema.DeepClone(),
            ["annotations"] = new JsonObject {
                ["title"] = tool.Title,
                ["readOnlyHint"] = annotations.ReadOnly,
                ["destructiveHint"] = annotations.Destructive,
                ["idempotentHint"] = annotations.Idempotent,
                ["openWorldHint"] = false
            }
        };

        if (tool.OutputSchema is { } output) {
            description["outputSchema"] = output.DeepClone();
        }

        return description;
    }

    private async Task<JsonObject> CallToolAsync(
        JsonElement parameters,
        McpClientLink link,
        CancellationToken cancellationToken) {
        if (parameters.ValueKind != JsonValueKind.Object) {
            throw new JsonRpcException(JsonRpcErrorCodes.InvalidParams, "The tools/call params must be an object.");
        }

        if (!parameters.TryGetProperty("name", out var nameElement) || nameElement.ValueKind != JsonValueKind.String) {
            throw new JsonRpcException(JsonRpcErrorCodes.InvalidParams, "The tools/call params need a string 'name'.");
        }

        var name = nameElement.GetString()!;

        var rights = access.Current;
        var readOnly = rights.ReadOnly;

        if (!toolsByName.TryGetValue(name, out var tool) || (readOnly && !tool.AllowedInReadOnlyMode)) {
            var reason = readOnly ? " (or it is not available in read-only mode)" : string.Empty;

            throw new JsonRpcException(JsonRpcErrorCodes.InvalidParams, $"Unknown tool '{name}'{reason}.");
        }

        JsonElement? arguments = null;

        if (parameters.TryGetProperty("arguments", out var argumentsElement)
            && argumentsElement.ValueKind != JsonValueKind.Null) {
            if (argumentsElement.ValueKind != JsonValueKind.Object) {
                throw new JsonRpcException(JsonRpcErrorCodes.InvalidParams, "The tools/call 'arguments' must be an object.");
            }

            // Cloned: the request's JsonDocument is disposed after the response, but a tool may hand its arguments to a job.
            arguments = argumentsElement.Clone();
        }

        using var progress = link.Notify is { } notify && ProgressToken(parameters) is { } token
            ? new ProgressReporter(token, tool.Title, options.ProgressInterval, notify)
            : null;

        var context = link.AskUser is null && progress is null
            ? toolContext
            : new ToolContext(toolContext.Jobs, toolContext.Options) {
                AskUser = link.AskUser is { } askUser ? AskUnderSameRights(askUser, rights) : null,
                ReportActivity = progress is null ? null : progress.SetActivity
            };

        var result = await InvokeToolAsync(tool, arguments, context, cancellationToken).ConfigureAwait(false);

        return SerializeResult(result);
    }

    /// <summary>The user may take minutes. A yes only counts while clients still have the rights the call came in with.</summary>
    private Func<string, CancellationToken, Task<UserAnswer>> AskUnderSameRights(
        Func<string, CancellationToken, Task<UserAnswer>> askUser,
        McpAccess rights) {
        return async (question, cancellationToken) => {
            var answer = await askUser(question, cancellationToken).ConfigureAwait(false);

            return answer == UserAnswer.Accepted && !ReferenceEquals(access.Current, rights) ? UserAnswer.Revoked : answer;
        };
    }

    private static JsonElement? ProgressToken(JsonElement parameters) {
        return parameters.TryGetProperty("_meta", out var meta)
            && meta.ValueKind == JsonValueKind.Object
            && meta.TryGetProperty("progressToken", out var token)
            && token.ValueKind is JsonValueKind.String or JsonValueKind.Number
                ? token.Clone()
                : null;
    }

    private JsonObject ListResources() {
        var items = new JsonArray();

        foreach (var resource in resources) {
            items.Add(new JsonObject {
                ["uri"] = resource.Uri,
                ["name"] = resource.Name,
                ["title"] = resource.Title,
                ["description"] = resource.Description,
                ["mimeType"] = McpResource.MimeType
            });
        }

        return new JsonObject {
            ["resources"] = items
        };
    }

    private JsonObject ReadResource(JsonElement parameters) {
        var uri = RequiredString(parameters, "resources/read", "uri");

        var resource = resources.FirstOrDefault(candidate => string.Equals(candidate.Uri, uri, StringComparison.OrdinalIgnoreCase))
            ?? throw new JsonRpcException(JsonRpcErrorCodes.ResourceNotFound, $"Unknown resource '{LogText.Compact(uri)}'.");

        return new JsonObject {
            ["contents"] = new JsonArray {
                new JsonObject {
                    ["uri"] = resource.Uri,
                    ["mimeType"] = McpResource.MimeType,
                    ["text"] = resource.Read().ToJsonString(McpJson.Options)
                }
            }
        };
    }

    private JsonObject ListPrompts() {
        var items = new JsonArray();

        foreach (var prompt in VisiblePrompts) {
            var arguments = new JsonArray();

            foreach (var argument in prompt.Arguments) {
                arguments.Add(new JsonObject {
                    ["name"] = argument.Name,
                    ["description"] = argument.Description,
                    ["required"] = false
                });
            }

            items.Add(new JsonObject {
                ["name"] = prompt.Name,
                ["title"] = prompt.Title,
                ["description"] = prompt.Description,
                ["arguments"] = arguments
            });
        }

        return new JsonObject {
            ["prompts"] = items
        };
    }

    private JsonObject GetPrompt(JsonElement parameters) {
        var name = RequiredString(parameters, "prompts/get", "name");

        var prompt = VisiblePrompts.FirstOrDefault(candidate => candidate.Name == name)
            ?? throw new JsonRpcException(JsonRpcErrorCodes.InvalidParams, $"Unknown prompt '{LogText.Compact(name)}'.");

        return new JsonObject {
            ["description"] = prompt.Description,
            ["messages"] = new JsonArray {
                new JsonObject {
                    ["role"] = "user",
                    ["content"] = new JsonObject {
                        ["type"] = "text",
                        ["text"] = prompt.Build(PromptArguments(prompt, parameters))
                    }
                }
            }
        };
    }

    private static Dictionary<string, string> PromptArguments(McpPrompt prompt, JsonElement parameters) {
        var arguments = new Dictionary<string, string>(StringComparer.Ordinal);

        if (!parameters.TryGetProperty("arguments", out var given) || given.ValueKind == JsonValueKind.Null) {
            return arguments;
        }

        if (given.ValueKind != JsonValueKind.Object) {
            throw new JsonRpcException(JsonRpcErrorCodes.InvalidParams, "The prompts/get 'arguments' must be an object.");
        }

        foreach (var argument in given.EnumerateObject()) {
            if (prompt.Arguments.All(declared => declared.Name != argument.Name) || argument.Value.ValueKind != JsonValueKind.String) {
                throw new JsonRpcException(
                    JsonRpcErrorCodes.InvalidParams,
                    $"Argument '{LogText.Compact(argument.Name)}' is unknown or not a string.");
            }

            var value = LogText.Compact(argument.Value.GetString()!);

            if (!string.IsNullOrWhiteSpace(value)) {
                arguments[argument.Name] = value.Trim();
            }
        }

        return arguments;
    }

    private static string RequiredString(JsonElement parameters, string method, string name) {
        return parameters.ValueKind == JsonValueKind.Object
            && parameters.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.String
                ? value.GetString()!
                : throw new JsonRpcException(JsonRpcErrorCodes.InvalidParams, $"The {method} params need a string '{name}'.");
    }

    /// <summary>
    /// Calls the tool. A tool that is not read-only logs its call and its answer at Information (jobs log their own start
    /// and end), so the pins log tells what an AI client did; queries are not logged, since clients poll them.
    /// </summary>
    private async Task<ToolCallResult> InvokeToolAsync(McpTool tool, JsonElement? arguments, ToolContext context, CancellationToken cancellationToken) {
        bool logged = !tool.Annotations.ReadOnly;

        if (logged) {
            logger.LogInformation("MCP tool {Tool} called: {Arguments}", tool.Name, LogText.Arguments(arguments));
        }

        ToolCallResult result;

        try {
            result = await InvokeToolCoreAsync(tool, arguments, context, cancellationToken).ConfigureAwait(false);
        } catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested && logged) {
            logger.LogInformation("MCP tool {Tool}: the client aborted the request", tool.Name);
            throw;
        }

        if (logged) {
            logger.LogInformation(
                "MCP tool {Tool} answered {Outcome}: {Text}",
                tool.Name,
                result.IsError ? "error" : "ok",
                LogText.Compact(result.Text));
        }

        return result;
    }

    private async Task<ToolCallResult> InvokeToolCoreAsync(McpTool tool, JsonElement? arguments, ToolContext context, CancellationToken cancellationToken) {
        try {
            var result = await tool.InvokeAsync(new ToolArguments(arguments), context, cancellationToken).ConfigureAwait(false);

            return result ?? ToolCallResult.Error($"Internal error in {tool.Name}: the tool returned no result.", ErrorCode.Internal);
        } catch (ToolArgumentException ex) {
            return ToolCallResult.Error(ex.Message, ErrorCode.InvalidArgument);
        } catch (JobConflictException ex) {
            return ToolCallResult.Error(ex.Message, ex.Code);
        } catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            throw;
        } catch (Exception ex) {
            logger.LogError(ex, "MCP tool {Tool} failed", tool.Name);

            return ToolCallResult.Error($"Internal error in {tool.Name}: {ex.Message}", ErrorCode.Internal);
        }
    }

    /// <summary>The MCP <c>CallToolResult</c> object of a tool result.</summary>
    internal static JsonObject SerializeResult(ToolCallResult result) {
        var serialized = new JsonObject {
            ["content"] = new JsonArray {
                new JsonObject {
                    ["type"] = "text",
                    ["text"] = result.Text
                }
            }
        };

        if (result.Image is { } image) {
            serialized["content"]!.AsArray().Add(new JsonObject {
                ["type"] = "image",
                ["data"] = Convert.ToBase64String(image.Data),
                ["mimeType"] = image.MimeType
            });
        }

        if (result.Structured is not null) {
            serialized["structuredContent"] = result.Structured.DeepClone();
        }

        serialized["isError"] = result.IsError;

        return serialized;
    }

    /// <summary>Tells the client every few seconds that a call still runs, so that it neither gives up nor looks frozen.</summary>
    private sealed class ProgressReporter : IDisposable {

        private readonly JsonElement token;
        private readonly Action<JsonObject> notify;
        private readonly Stopwatch elapsed = Stopwatch.StartNew();
        private readonly TimeSpan interval;
        private readonly Timer timer;
        private readonly object gate = new();

        private string activity;
        private bool ended;

        public ProgressReporter(JsonElement token, string activity, TimeSpan interval, Action<JsonObject> notify) {
            this.token = token;
            this.activity = activity;
            this.notify = notify;
            this.interval = interval;

            // Set again after each report: on a busy box the calls of a periodic timer pile up and report the same time twice.
            timer = new Timer(_ => Report(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            timer.Change(interval, Timeout.InfiniteTimeSpan);
        }

        public void SetActivity(string text) {
            activity = text;
        }

        /// <summary>Nothing is reported after this, as the protocol asks for once a request is answered.</summary>
        public void Dispose() {
            lock (gate) {
                ended = true;
                timer.Dispose();
            }
        }

        private void Report() {
            lock (gate) {
                if (ended) {
                    return;
                }

                notify(new JsonObject {
                    ["jsonrpc"] = JsonRpc.Version,
                    ["method"] = "notifications/progress",
                    ["params"] = new JsonObject {
                        ["progressToken"] = JsonValue.Create(token),
                        ["progress"] = Math.Round(elapsed.Elapsed.TotalSeconds, 3),
                        ["message"] = activity
                    }
                });

                timer.Change(interval, Timeout.InfiniteTimeSpan);
            }
        }
    }

    private static McpDispatchResult Error(JsonNode? id, int code, string message) {
        return new McpDispatchResult(JsonRpc.Error(id, code, message));
    }
}
