using Newtonsoft.Json;

using PipelogiqSDK.Contracts;

namespace PipelogiqSDK.Api;

internal static class PipelineRequestMapper
{
    internal static PipelineCreateRequest ToCreateRequest(PipelineDto pipeline, bool includeApiKey)
    {
        ArgumentNullException.ThrowIfNull(pipeline);
        return new PipelineCreateRequest
        {
            ApiKey = includeApiKey ? pipeline.ApiKey : null,
            Name = pipeline.Name,
            IdempotencyKey = pipeline.IdempotencyKey,
            Stages = pipeline.Stages?.Select(ToStageCreateRequest).ToList(),
            PipelineKeywords = pipeline.PipelineKeywords,
            PipelineContextItems = pipeline.PipelineContextItems,
        };
    }

    internal static ScheduleDefinition ToScheduleDefinition(PipelineDto pipeline)
    {
        ArgumentNullException.ThrowIfNull(pipeline);
        return new ScheduleDefinition
        {
            Name = pipeline.Name,
            Stages = pipeline.Stages?.Select(ToStageCreateRequest).ToList(),
            PipelineKeywords = pipeline.PipelineKeywords,
            PipelineContextItems = BusinessContext(pipeline.PipelineContextItems),
        };
    }

    internal static ScheduleDefinition SanitizeScheduleDefinition(ScheduleDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        // Project onto the exact type even when a caller supplied PipelineCreateRequest as a subtype.
        return new ScheduleDefinition
        {
            Name = definition.Name,
            Stages = definition.Stages,
            PipelineKeywords = definition.PipelineKeywords,
            PipelineContextItems = BusinessContext(definition.PipelineContextItems),
        };
    }

    private static List<ContextItem>? BusinessContext(List<ContextItem>? context)
        => context?.Where(item => !string.Equals(item.Key, "traceparent", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(item.Key, "tracestate", StringComparison.OrdinalIgnoreCase)).ToList();

    private static StageCreateRequest ToStageCreateRequest(StageInfo stage) => new()
    {
        StageName = stage.StageName,
        StageHandlerName = stage.StageHandlerName,
        Input = SerializeInput(stage.Input),
        Options = stage.Options,
        IsEvent = stage.IsEvent,
    };

    internal static string? SerializeInput(object? input) => input switch
    {
        null => null,
        string text => text,
        System.Text.Json.JsonElement element when element.ValueKind == System.Text.Json.JsonValueKind.String => element.GetString(),
        _ => SdkJsonSerializer.Serialize(input),
    };

    internal static StageResultDto NormalizeResult(StageResultDto result)
    {
        // Copy every additive result field (including context patches) without changing caller-owned state.
        var copy = JsonConvert.DeserializeObject<StageResultDto>(SdkJsonSerializer.Serialize(result))!;
        copy.AppendedStages = result.AppendedStages?.Select(stage => new StageInfo
        {
            StageId = stage.StageId,
            PipelineId = stage.PipelineId,
            StageName = stage.StageName,
            StageHandlerName = stage.StageHandlerName,
            Input = SerializeInput(stage.Input),
            Options = stage.Options,
            IsEvent = stage.IsEvent,
        }).ToList();
        return copy;
    }
}