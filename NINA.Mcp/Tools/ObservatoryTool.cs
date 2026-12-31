// SPDX-License-Identifier: MPL-2.0

using NINA.Mcp.Jobs;
using NINA.Mcp.Logs;
using NINA.Mcp.Observatory;
using System.Globalization;
using System.Text.Json.Nodes;

namespace NINA.Mcp.Tools;

/// <summary>How a tool behaves while the advanced sequence is running.</summary>
internal enum SequenceGuard {

    /// <summary>Always allowed (queries, emergency stops, harmless file writes).</summary>
    None,

    /// <summary>Refused unless the caller passes <c>force: true</c>; the schema gets a <c>force</c> property.</summary>
    Forceable,

    /// <summary>Always refused (operations that would edit or replace the running sequence itself).</summary>
    Strict
}

/// <summary>What a tool runs as a background job.</summary>
/// <param name="Kind">Short job kind ("slew", "capture", ...).</param>
/// <param name="Description">Human readable description shown in job listings.</param>
/// <param name="Resource">The resource the job claims atomically (null: none).</param>
internal sealed record JobRequest(string Kind, string Description, string? Resource) {

    /// <summary>
    /// Further resources that must not be held by a running job when this one starts (checked atomically with the claim).
    /// Used where one operation physically depends on several devices, e.g. no focuser move during an exposure.
    /// </summary>
    public IReadOnlyList<string> RequiresIdle { get; init; } = [];
}

/// <summary>
/// Base class of every catalog tool: declares arguments once (<see cref="DefineArguments"/>), validates every call
/// against them, applies the sequence-running safety guard (<see cref="Guard"/>, with <c>force</c>), and runs long
/// operations as jobs with the shared <c>wait_seconds</c> handling and payload shape.
/// </summary>
internal abstract class ObservatoryTool : McpTool {

    public const string ForceArgument = "force";

    /// <summary>Says that the user agreed to this call; see <see cref="ConfirmationRules"/>.</summary>
    public const string ConfirmArgument = "confirm";

    public const string PlanArgument = "plan";

    public const string WaitArgument = "wait_seconds";

    private readonly Lazy<ToolSchema> schema;
    private readonly Lazy<JsonObject> inputSchema;
    private readonly Lazy<JsonObject> outputSchema;

    protected ObservatoryTool(IPinsObservatory observatory) {
        Observatory = observatory;
        schema = new Lazy<ToolSchema>(BuildSchema);
        inputSchema = new Lazy<JsonObject>(() => schema.Value.ToJson());
        outputSchema = new Lazy<JsonObject>(() => OutputShape.ToSchema(Output));
    }

    public sealed override JsonObject InputSchema => inputSchema.Value;

    public sealed override JsonObject OutputSchema => outputSchema.Value;

    /// <summary>The <see cref="OutputShape"/> of the result.</summary>
    protected virtual string Output => StartsJob ? OutputShape.Job : OutputShape.Operation;

    /// <summary>The declared arguments, including the automatically added <c>wait_seconds</c> and <c>force</c>.</summary>
    public ToolSchema Schema => schema.Value;

    /// <summary>Default: read-only tools are never guarded, all others need <c>force</c> while the sequence runs.</summary>
    public virtual SequenceGuard Guard => Annotations.ReadOnly ? SequenceGuard.None : SequenceGuard.Forceable;

    /// <summary>True for tools that run a background job; adds the <c>wait_seconds</c> argument.</summary>
    protected virtual bool StartsJob => false;

    /// <summary>
    /// True for tools whose confirmation is about the loaded sequence: a yes only counts for the sequence as it was when the
    /// user was asked. Adds the <c>plan</c> argument, for clients that ask the user themselves.
    /// </summary>
    protected virtual bool ConfirmsPlan => false;

    protected virtual double DefaultWaitSeconds => JobPayload.DefaultStartWaitSeconds;

    protected IPinsObservatory Observatory { get; }

    public sealed override async Task<ToolCallResult> InvokeAsync(
        ToolArguments arguments,
        ToolContext context,
        CancellationToken cancellationToken) {
        Schema.Validate(arguments);
        var stopCount = Observatory.GetSequenceStopCount();
        var refusal = CheckSequenceGuard(arguments);

        if (refusal is not null) {
            return refusal;
        }

        context = context.AtRequest(stopCount, PlanToConfirm(arguments));

        refusal = await CheckConfirmationAsync(arguments, context, cancellationToken).ConfigureAwait(false);

        if (refusal is not null) {
            return refusal;
        }

        return await ExecuteAsync(arguments, context, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Declares the tool's own arguments. <c>wait_seconds</c> and <c>force</c> are added by the base class.</summary>
    protected abstract void DefineArguments(ToolSchema arguments);

    /// <summary>Runs the tool. Arguments are already validated against the schema and the guard has passed.</summary>
    protected abstract Task<ToolCallResult> ExecuteAsync(ToolArguments arguments, ToolContext context, CancellationToken cancellationToken);

    /// <summary>
    /// Starts <paramref name="work"/> as a job and waits up to <c>wait_seconds</c> for it. Returns the shared job payload.
    /// </summary>
    /// <exception cref="JobConflictException">The resource (or one of <see cref="JobRequest.RequiresIdle"/>) is busy.</exception>
    protected async Task<ToolCallResult> RunJobAsync(
        ToolArguments arguments,
        ToolContext context,
        JobRequest request,
        Func<CancellationToken, Task<JobOutcome>> work,
        CancellationToken cancellationToken) {
        var wait = JobPayload.ReadWait(arguments, DefaultWaitSeconds);

        context.ReportActivity?.Invoke(request.Description);

        var job = await context.Jobs.StartAndWaitAsync(
            request.Kind,
            request.Description,
            request.Resource,
            work,
            wait,
            cancellationToken,
            request.RequiresIdle).ConfigureAwait(false);

        return JobPayload.Result(job);
    }

    /// <summary>Success with <c>{ success: true, message, ... }</c>, or an error result with the message.</summary>
    protected static ToolCallResult FromOperation(OperationResult result) {
        if (!result.Success) {
            return ToolCallResult.Error(result.Message, result.Code);
        }

        return ToolCallResult.Json(new {
            success = true,
            message = result.Message
        });
    }

    /// <summary>Running jobs that hold one of <paramref name="resources"/> (case-insensitive).</summary>
    protected static IReadOnlyList<JobInfo> RunningJobsHolding(IJobManager jobs, IReadOnlyCollection<string> resources) {
        return jobs.List()
            .Where(job => job.State == JobState.Running
                && job.Resource is not null
                && resources.Contains(job.Resource, StringComparer.OrdinalIgnoreCase))
            .ToList();
    }

    private ToolCallResult? CheckSequenceGuard(ToolArguments arguments) {
        if (Guard == SequenceGuard.None) {
            return null;
        }

        if (Guard == SequenceGuard.Forceable && arguments.GetBool(ForceArgument) == true) {
            return null;
        }

        if (!Observatory.GetStatus().SequenceRunning) {
            return null;
        }

        if (Guard == SequenceGuard.Strict) {
            return ToolCallResult.Error(
                $"Refused: {Name} is not possible while the advanced sequence is running. "
                + "Stop the sequence first with stop_sequence (or stop_all in an emergency), then retry.",
                ErrorCode.SequenceRunning);
        }

        return ToolCallResult.Error(
            $"Refused: the advanced sequence is running and {Name} could interfere with it. "
            + "Check get_status / get_sequence, stop the sequence with stop_sequence, or retry with force: true only if the user "
            + "explicitly wants this while the sequence runs.",
            ErrorCode.SequenceRunning);
    }

    /// <summary>
    /// After the sequence guard, so that the user is not asked about a call that is refused anyway. Force does not replace
    /// it. A client that can show questions asks the user itself; any other call is refused once.
    /// </summary>
    private async Task<ToolCallResult?> CheckConfirmationAsync(ToolArguments arguments, ToolContext context, CancellationToken cancellationToken) {
        var question = ConfirmationRules.Question(Name, arguments);

        if (question is null) {
            return null;
        }

        if (arguments.GetBool(ConfirmArgument) == true) {
            return CheckPlanNamed(context) ?? CheckPlanUnchanged(context);
        }

        var repeat = context.ConfirmedPlan is null
            ? "the same call with confirm: true."
            : $"the same call with confirm: true and plan: \"{context.ConfirmedPlan}\".";

        if (context.AskUser is null) {
            return ToolCallResult.Error(
                $"Not done yet, the user has to agree first: {question} Ask the user, and only after a yes repeat {repeat}",
                ErrorCode.ConfirmationRequired);
        }

        var details = LogText.Arguments(arguments.ToElement());

        return await context.AskUser($"{question} ({Name} {details})", cancellationToken).ConfigureAwait(false) switch {
            // The answer may have taken minutes, in which a sequence may have started or somebody stopped everything.
            UserAnswer.Accepted => CheckStoppedSince(context) ?? CheckSequenceGuard(arguments) ?? CheckPlanUnchanged(context),
            UserAnswer.Declined => ToolCallResult.Error($"Not done: the user declined {Name}. Do not repeat it unless the user asks for it.", ErrorCode.Declined),
            UserAnswer.Revoked => ToolCallResult.Error(
                $"Not done: what MCP clients may do was changed in the settings while the user was asked about {Name}, so the answer "
                + "no longer counts.",
                ErrorCode.Cancelled),
            _ => ToolCallResult.Error(
                $"Not done: the user did not answer the question \"{question}\" Ask in the conversation, and only after a yes repeat {repeat}",
                ErrorCode.ConfirmationRequired)
        };
    }

    /// <summary>A yes to a question from before a stop is no yes to moving things again after it.</summary>
    private ToolCallResult? CheckStoppedSince(ToolContext context) {
        if (Observatory.GetSequenceStopCount() == context.StopCountAtRequest) {
            return null;
        }

        return ToolCallResult.Error(
            $"Not done: a stop was requested while the user was asked about {Name}, so the answer no longer counts.",
            ErrorCode.Cancelled);
    }

    // With confirm: true the plan the client names, if any; otherwise the one the user is about to be asked about.
    private string? PlanToConfirm(ToolArguments arguments) {
        if (!ConfirmsPlan) {
            return null;
        }

        return arguments.GetBool(ConfirmArgument) == true ? arguments.GetString(PlanArgument) : Observatory.GetSequenceRevision();
    }

    /// <summary>
    /// A yes without the plan it was given for could be one to another sequence. Before the sequencer is ready there is no plan,
    /// and the call itself says so.
    /// </summary>
    private ToolCallResult? CheckPlanNamed(ToolContext context) {
        if (!ConfirmsPlan || context.ConfirmedPlan is not null || Observatory.GetSequenceRevision() is null) {
            return null;
        }

        return ToolCallResult.Error(
            $"Not done: confirm needs the plan id of the sequence the user agreed to. Call {Name} without confirm first: the refusal "
            + "names the question and the plan id. Ask the user, then repeat the call with confirm: true and that plan.",
            ErrorCode.ConfirmationRequired);
    }

    /// <summary>A yes to one sequence is no yes to another, or to the same one after an edit.</summary>
    private ToolCallResult? CheckPlanUnchanged(ToolContext context) {
        if (context.ConfirmedPlan is null || Observatory.GetSequenceRevision() == context.ConfirmedPlan) {
            return null;
        }

        return ToolCallResult.Error(
            $"Not done: the sequence changed since the user was asked about {Name}, so the answer no longer counts. Show the user the "
            + $"sequence as it is now (get_sequence) and call {Name} again without confirm.",
            ErrorCode.ConfirmationRequired);
    }

    private ToolSchema BuildSchema() {
        var built = new ToolSchema();

        DefineArguments(built);

        if (StartsJob) {
            var description = string.Create(
                CultureInfo.InvariantCulture,
                $"Seconds to wait for the operation to finish before returning (0-{JobPayload.MaxWaitSeconds:0}, default {DefaultWaitSeconds:0}). ");

            built.WaitSeconds(
                DefaultWaitSeconds,
                description
                + "If it is still running, the result holds the job id: poll get_job. The operation continues in the background either way.");
        }

        if (Guard == SequenceGuard.Forceable) {
            built.Boolean(
                ForceArgument,
                "Run even though the advanced sequence is running. Only set this when the user explicitly asked for it; "
                + "without it the call is refused while a sequence runs.",
                defaultValue: false);
        }

        if (ConfirmationRules.Applies(Name)) {
            built.Boolean(
                ConfirmArgument,
                "Set to true only when the user agreed to exactly this action. Without it the call is refused and names the "
                + "question to ask.",
                defaultValue: false);
        }

        if (ConfirmsPlan) {
            built.String(
                PlanArgument,
                "Required with confirm: the plan id from the refusal that named the question. The call is refused if the sequence "
                + "changed since.",
                maxLength: 64);
        }

        return built;
    }
}
