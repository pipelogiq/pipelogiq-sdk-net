using System.Diagnostics;
using System.Text.Json;

using Microsoft.Extensions.DependencyInjection;

using PipelogiqSDK.Abstractions;
using PipelogiqSDK.Contracts;
using PipelogiqSDK.StageHelper;

namespace PipelogiqSDK.Execution;

/// <summary>
/// Executes stage handlers and manages trace/context propagation.
/// </summary>
/// <param name="serviceProvider">Service provider for handler resolution.</param>
public class StageExecutor(IServiceProvider serviceProvider)
{
    private const string TraceparentKey = "traceparent";
    private const string TracestateKey = "tracestate";
    private const string StageActivityName = "pipelogiq.stage.execute";
    private static readonly ActivitySource StageActivitySource = new("PipelogiqSDK");

    // Cache compiled invoke delegates keyed by handler input type.
    // Avoids repeated MakeGenericType + GetMethod + Invoke on every stage execution.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, Func<object, object?, IStageContext, Task<IStageResult>>>
        InvokeCache = new();

    /// <summary>
    /// Executes a stage handler and returns stage result.
    /// </summary>
    /// <param name="data">Stage execution data.</param>
    /// <returns>Stage execution result.</returns>
    public async Task<IStageResult> ExecuteStageHandlerAsync(StageExecutionData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.HandlerInstance is not null)
            return await ExecuteAsync(data, data.HandlerInstance);
        if (data.HandlerType is null)
            throw new InvalidOperationException("Stage handler is not provided.");
        await using var scope = serviceProvider.CreateAsyncScope();
        return await ExecuteAsync(data, scope.ServiceProvider.GetRequiredService(data.HandlerType));
    }

    private static async Task<IStageResult> ExecuteAsync(StageExecutionData data, object handler)
    {
        data.CancellationToken.ThrowIfCancellationRequested();
        var stageContext = BuildStageContext(data);
        var initial = PayloadConverter.Snapshot(stageContext.Payload, data.ContextItems);
        var previousActivity = Activity.Current;
        Activity? activity = null;

        try
        {
            activity = StartStageActivity(handler, data, stageContext);
            WriteTraceContextToPayload(stageContext, activity);

            var result = await InvokeHandlerAsync(handler, data, stageContext);
            data.CancellationToken.ThrowIfCancellationRequested();
            activity?.SetStatus(result.IsSuccess ? ActivityStatusCode.Ok : ActivityStatusCode.Error);
            activity?.SetTag("pipelogiq.stage.success", result.IsSuccess);
            if (!result.IsSuccess) activity?.SetTag("pipelogiq.error.code", result.ErrorCode);
            WriteTraceContextToPayload(stageContext, activity);

            result.ContextItems = PayloadConverter.CreatePatch(initial, stageContext, result.ContextItems);
            if (stageContext.Logger is not null)
            {
                // Log entries returned by the handler and context logging share one collector.
                var collected = stageContext.Logger.Logs;
                if (result.Logs is not null)
                    stageContext.Logger.AddRange(result.Logs.Where(entry => !collected.Contains(entry)));
                result.Logs = stageContext.Logger.Logs;
            }
            return result;
        }
        catch (Exception ex)
        {
            if (activity != null)
            {
                // Exception messages may contain upstream payloads, credentials,
                // or business data. Keep telemetry diagnostic but content-free.
                activity.SetStatus(ActivityStatusCode.Error, ex.GetType().Name);
                activity.SetTag("pipelogiq.error.type", ex.GetType().FullName ?? ex.GetType().Name);
            }

            WriteTraceContextToPayload(stageContext, activity);
            throw;
        }
        finally
        {
            activity?.Dispose();
            Activity.Current = previousActivity;
        }
    }

    private static StageContext BuildStageContext(StageExecutionData data)
    {
        var payload = PayloadConverter.FromContextItems(data.ContextItems ?? new List<ContextItem>());

        return new StageContext
        {
            PipelineId = data.PipelineId,
            StageId = data.StageId,
            Payload = payload,
            CreatedTime = DateTime.UtcNow,
            ExecutionId = data.ExecutionId,
            Attempt = data.Attempt,
            IdempotencyKey = data.IdempotencyKey,
            TimeoutSeconds = data.TimeoutSeconds,
            CancellationToken = data.CancellationToken,
            Traceparent = data.Traceparent,
            Tracestate = data.Tracestate,
            TraceId = data.TraceId,
            SpanId = data.SpanId,
            Logger = data.Logger,
        };
    }

    private static Activity StartStageActivity(object handler, StageExecutionData data, StageContext stageContext)
    {
        var traceparent = stageContext.Traceparent ?? stageContext.TryGetValue<string>(TraceparentKey);
        var tracestate = stageContext.Tracestate ?? stageContext.TryGetValue<string>(TracestateKey);

        Activity activity;
        if (!string.IsNullOrWhiteSpace(traceparent) &&
            ActivityContext.TryParse(traceparent, tracestate, out var parentContext))
        {
            activity = StartStageActivityWithParent(parentContext, tracestate);
        }
        else
        {
            activity = StartRootStageActivity();
        }

        activity.SetTag("pipelogiq.stage.id", data.StageId);
        activity.SetTag("pipelogiq.pipeline.id", data.PipelineId);
        activity.SetTag("pipelogiq.handler.type", handler.GetType().FullName ?? handler.GetType().Name);

        if (data.InputType != null)
            activity.SetTag("pipelogiq.handler.input_type", data.InputType.FullName ?? data.InputType.Name);

        return activity;
    }

    private static Activity StartStageActivityWithParent(ActivityContext parentContext, string? tracestate)
    {
        var activity = StageActivitySource.StartActivity(StageActivityName, ActivityKind.Consumer, parentContext);
        if (activity != null)
            return activity;

        var fallbackActivity = new Activity(StageActivityName);
        fallbackActivity.SetIdFormat(ActivityIdFormat.W3C);
        fallbackActivity.SetParentId(parentContext.TraceId, parentContext.SpanId, parentContext.TraceFlags);

        if (!string.IsNullOrWhiteSpace(parentContext.TraceState))
            fallbackActivity.TraceStateString = parentContext.TraceState;
        else if (!string.IsNullOrWhiteSpace(tracestate))
            fallbackActivity.TraceStateString = tracestate;

        fallbackActivity.Start();
        return fallbackActivity;
    }

    private static Activity StartRootStageActivity()
    {
        var previousCurrent = Activity.Current;
        Activity.Current = null;

        try
        {
            var activity = StageActivitySource.StartActivity(StageActivityName, ActivityKind.Consumer);
            if (activity != null)
                return activity;

            var fallbackActivity = new Activity(StageActivityName);
            fallbackActivity.SetIdFormat(ActivityIdFormat.W3C);
            fallbackActivity.Start();
            return fallbackActivity;
        }
        finally
        {
            if (Activity.Current == null)
                Activity.Current = previousCurrent;
        }
    }

    private static void WriteTraceContextToPayload(StageContext stageContext, Activity? activity)
    {
        if (activity == null || string.IsNullOrWhiteSpace(activity.Id))
            return;

        stageContext.Payload ??= new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        stageContext.Payload[TraceparentKey] = activity.Id!;
        stageContext.Traceparent = activity.Id;
        stageContext.TraceId = activity.TraceId.ToHexString();
        stageContext.SpanId = activity.SpanId.ToHexString();

        if (!string.IsNullOrWhiteSpace(activity.TraceStateString))
        {
            stageContext.Payload[TracestateKey] = activity.TraceStateString!;
            stageContext.Tracestate = activity.TraceStateString;
        }
    }

    private static async Task<IStageResult> InvokeHandlerAsync(object handler, StageExecutionData data, StageContext stageContext)
    {
        var genericInterface = handler
            .GetType()
            .GetInterfaces()
            .FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IStageHandler<>));

        if (genericInterface != null)
        {
            var inputType = data.InputType ?? genericInterface.GenericTypeArguments.FirstOrDefault();
            object? input;
            try
            {
                input = PrepareInput(data.JsonInput, inputType);
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException or ArgumentException)
            {
                return StageResult.ValidationError("Stage input is missing or does not match the handler input type.");
            }
            return await InvokeGenericHandlerAsync(handler, inputType!, input, stageContext);
        }

        if (handler is IStageHandler nonGenericHandler)
            return await nonGenericHandler.ExecuteAsync(stageContext);

        throw new InvalidOperationException(
            $"Handler '{handler.GetType().FullName}' must implement {nameof(IStageHandler)} or {nameof(IStageHandler<object>)}.");
    }

    private static object? PrepareInput(string? serializedInput, Type? inputType)
    {
        if (inputType == null || string.IsNullOrWhiteSpace(serializedInput))
            throw new JsonException("Typed handlers require input.");

        return PayloadConverter.DeserializeJson(serializedInput, inputType)
            ?? throw new JsonException("Typed handlers require non-null input.");
    }

    private static Task<IStageResult> InvokeGenericHandlerAsync(
        object handler,
        Type inputType,
        object? input,
        IStageContext stageContext)
    {
        var invoker = InvokeCache.GetOrAdd(inputType, BuildInvoker);
        return invoker(handler, input, stageContext);
    }

    /// <summary>
    /// Builds a strongly-typed delegate that calls IStageHandler&lt;TInput&gt;.ExecuteAsync
    /// without reflection on the hot path. Compiled once per input type and cached.
    /// </summary>
    private static Func<object, object?, IStageContext, Task<IStageResult>> BuildInvoker(Type inputType)
    {
        var handlerInterface = typeof(IStageHandler<>).MakeGenericType(inputType);
        var executeMethod = handlerInterface.GetMethod(nameof(IStageHandler<object>.ExecuteAsync))
            ?? throw new InvalidOperationException($"IStageHandler<{inputType.Name}>.ExecuteAsync not found.");

        // Use expression trees to build a compiled delegate that avoids per-call reflection
        var handlerParam = System.Linq.Expressions.Expression.Parameter(typeof(object), "handler");
        var inputParam = System.Linq.Expressions.Expression.Parameter(typeof(object), "input");
        var contextParam = System.Linq.Expressions.Expression.Parameter(typeof(IStageContext), "context");

        var castHandler = System.Linq.Expressions.Expression.Convert(handlerParam, handlerInterface);
        var castInput = System.Linq.Expressions.Expression.Convert(inputParam, inputType);
        var call = System.Linq.Expressions.Expression.Call(castHandler, executeMethod, castInput, contextParam);

        return System.Linq.Expressions.Expression.Lambda<Func<object, object?, IStageContext, Task<IStageResult>>>(
            call, handlerParam, inputParam, contextParam).Compile();
    }
}