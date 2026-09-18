# AI Agent

The SDK includes an optional AI agent layer built on top of Pipelogiq stages.
It uses regular stage handlers (`AgentOrchestratorHandler`, `AgentToolHandler`, `AgentConfirmationHandler`, `AgentThinkHandler`, `AgentCriticHandler`, `AgentResponderHandler`) and can run in:

- plan-and-execute mode
- ReAct mode (reason + act loop)

Built-in providers for the default planner are:

- `Anthropic` Messages API
- `OpenAI` Chat Completions API
- `Ollama` local chat API

## Setup

Register Pipelogiq first, then agent services and handlers:

```csharp
using PipelogiqSDK.Agent.Extensions;
using PipelogiqSDK.Agent.Models;

services.AddPipelogiq(options);

var agentBuilder = services.AddPipelogiqAgent(agent =>
{
    agent.LlmProvider = AgentLlmProvider.Anthropic;
    agent.LlmApiKey = Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY");
    agent.LlmModel = "claude-opus-4-6";
    agent.RequireConfirmationForMutations = true;
    agent.UseReActMode = true;
});

agentBuilder
    .AddTargetApi(new AgentTargetApiDefinition
    {
        Name = "orders-api",
        BaseUrl = "https://api.example.com",
        Authentication = new AgentAuthHeaderDefinition
        {
            HeaderName = "Authorization",
            Scheme = "Bearer",
            ValueTemplate = "{{context:userAccessToken}}"
        },
        HeaderTemplates = new Dictionary<string, string>
        {
            ["X-Tenant-Id"] = "{{context:tenantId}}"
        }
    })
    .AddTool(new AgentToolDefinition
    {
        Name = "getOrder",
        Description = "Gets order by id",
        HttpMethod = "GET",
        TargetApiName = "orders-api",
        UrlTemplate = "/api/orders/{id}"
    });
```

Register built-in agent handlers in the runner:

```csharp
runner.RegisterAgentHandlers();
```

## OpenAI Setup

Use OpenAI as the primary built-in provider when you want the full agent loop to run on Chat Completions:

```csharp
services.AddPipelogiqAgent(agent =>
{
    agent.LlmProvider = AgentLlmProvider.OpenAI;
    agent.LlmApiKey = Environment.GetEnvironmentVariable("OPENAI_API_KEY");
    agent.LlmModel = "gpt-4.1-mini";
    agent.UseReActMode = true;
    agent.RequireConfirmationForMutations = true;
});
```

The built-in OpenAI path currently:

- uses `POST /v1/chat/completions`
- supports tool calling
- supports image attachments
- does not yet support document attachments in the built-in planner

## Telegram Channel

The SDK also exposes a public Telegram integration that polls bot updates, starts AI agent pipelines, and sends final responses back to the same chat:

```csharp
using PipelogiqSDK.Agent.Configuration;
using PipelogiqSDK.Agent.Extensions;

services.AddPipelogiqAgent(agent =>
{
    agent.LlmProvider = AgentLlmProvider.Anthropic;
    agent.LlmApiKey = Environment.GetEnvironmentVariable("PIPELOGIQ_AGENT_LLM_API_KEY")
                     ?? Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY");
    agent.UseReActMode = true;
    agent.RequireConfirmationForMutations = true;
});

services.AddTelegramAgentChannel(new TelegramAgentChannelOptions
{
    TelegramBotToken = Environment.GetEnvironmentVariable("PIPELOGIQ_TELEGRAM_BOT_TOKEN")!,
});
```

`AddTelegramAgentChannel(...)` configures only the Telegram transport. Call `runner.RegisterAgentHandlers()` when the worker should execute AI agent stages.

Approval messages contain `/approve <pipelineId>:<stageId>` and `/reject <pipelineId>:<stageId> <reason>`. The adapter reads the application-scoped pipeline and checks that the requested stage is a waiting `AgentConfirmationHandler`, that `agent:replyTarget` and `telegramChatId` match the current chat, and that `telegramUserId` matches the immutable Telegram sender ID. A different user in the same group cannot approve it. Missing, redacted, duplicate, or mismatched bindings are rejected. Legacy bare stage IDs are no longer accepted; older pipelines without the sender binding must be recreated or resumed through a separately authorized application flow. Telegram conversation sessions are scoped to the chat, so group conversation history is shared within that chat.

Create and send an AI agent pipeline:

```csharp
var pipeline = AgentPipelineBuilderExtensions.CreateAiAgent(
    message: "Show order 42 status",
    replyTo: new AgentReplyTarget
    {
        Channel = "signalr",
        Address = "connection-123"
    },
    sessionId: "session-123",
    options: options);

pipeline
    .AddContextItem("tenantId", tenantId)
    .AddSensitiveContextItem("userAccessToken", currentUserAccessToken);

await pipeline.SendAsync();
```

`replyTo` is the explicit outbound route used for final responses and confirmations. For Telegram, the built-in transport sets this automatically. For API-driven flows, register your own `IAgentNotificationChannel` and pass a matching `replyTo`.

`CreateAiAgent(...)` returns a regular `PipelineBuilder`, so `AddContextItem(...)` values become available in the stage context payload and can be injected into outbound headers with templates such as `{{context:tenantId}}` and `{{context:userAccessToken}}`.

## Local Ollama

For local testing with Ollama and `gemma3`:

```csharp
services.AddPipelogiqAgent(agent =>
{
    agent.LlmProvider = AgentLlmProvider.Ollama;
    agent.LlmModel = "gemma3";
    agent.LlmApiBaseUrl = "http://localhost:11434";
    agent.UseReActMode = true;
    agent.RequireConfirmationForMutations = true;
});
```

No `LlmApiKey` is required for a default local Ollama instance.

## Step Routing

Use `AgentLlmStepRouter` when different logical steps should run on different providers or models:

```csharp
services.AddPipelogiqAgent(agent =>
{
    agent.LlmProvider = AgentLlmProvider.Anthropic;
    agent.LlmApiKey = Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY");
    agent.LlmModel = "claude-sonnet-4-6";

    agent.StepRouter = new AgentLlmStepRouter
    {
        Plan = new AgentLlmStepRoute
        {
            Provider = AgentLlmProvider.OpenAI,
            Model = "gpt-4.1-mini"
        },
        Synthesize = new AgentLlmStepRoute
        {
            Provider = AgentLlmProvider.OpenAI,
            Model = "gpt-4.1-mini"
        },
        Critic = new AgentLlmStepRoute
        {
            Provider = AgentLlmProvider.OpenAI,
            Model = "gpt-4.1"
        }
    };

    agent.Providers = new AgentProviderCatalog
    {
        OpenAI = new AgentProviderConnection
        {
            ApiKey = Environment.GetEnvironmentVariable("OPENAI_API_KEY"),
            ApiBaseUrl = "https://api.openai.com"
        }
    };
});
```

This keeps provider secrets worker-owned. Per-run overrides can change provider/model selection via `AgentRunOverrides.StepRouter`, but should not carry API keys.

## Native Tools

Register a C# method as a tool instead of an HTTP call using `AddNativeTool`. The LLM sees the same JSON Schema description; only the execution is local code.

### Untyped handler

Implement `IAgentToolHandler` directly when you need access to raw parameters:

```csharp
public class CalculateDiscountHandler : IAgentToolHandler
{
    public Task<AgentToolOutput> ExecuteAsync(
        IReadOnlyDictionary<string, object?> parameters,
        IStageContext? context = null,
        CancellationToken ct = default)
    {
        var price   = Convert.ToDecimal(parameters["price"]);
        var percent = Convert.ToDecimal(parameters["percent"]);
        var amount  = Math.Round(price * percent / 100, 2);
        return Task.FromResult(AgentToolOutput.Success(amount.ToString("F2")));
    }
}
```

### Typed handler (recommended)

Extend `AgentToolHandlerBase<TInput>` and let the SDK deserialize parameters into your model:

```csharp
public record DiscountInput(decimal Price, decimal Percent);

public class CalculateDiscountHandler : AgentToolHandlerBase<DiscountInput>
{
    protected override Task<AgentToolOutput> ExecuteAsync(
        DiscountInput input,
        IStageContext? context = null,
        CancellationToken ct = default)
    {
        var amount = Math.Round(input.Price * input.Percent / 100, 2);
        return Task.FromResult(AgentToolOutput.Success(amount.ToString("F2")));
    }
}
```

### Registration

```csharp
agentBuilder.AddNativeTool(
    new AgentToolDefinition
    {
        Name        = "calculateDiscount",
        Description = "Calculates the discount amount given the price and the discount percentage",
        Params = new()
        {
            ["price"]   = new AgentToolParam { Type = "number", Description = "Item price",       Required = true },
            ["percent"] = new AgentToolParam { Type = "number", Description = "Discount percent", Required = true },
        }
    },
    new CalculateDiscountHandler());
```

Native tools:
- Have full access to `IStageContext` — read/write shared pipeline state and context items
- Can use injected services (pass them through the handler constructor)
- Return `AgentToolOutput.Success(outputString)` or `AgentToolOutput.Failure(errorMessage)`
- Are dispatched before HTTP tools — if a native handler is registered for a tool name, the HTTP fallback is never called

## Multiple APIs And Personalized Headers

- Register each external API once via `AddTargetApi(...)`.
- Point each tool to the correct API with `TargetApiName`.
- Use `AgentAuthHeaderDefinition` when the auth token must be sent in a custom header or without the `Bearer` scheme.
- Use `HeaderTemplates` for tenant/user-specific headers that come from pipeline `ContextItems`.

Legacy `agent.TargetApiBaseUrl`, `agent.TargetApiBearerToken`, and `agent.TargetApiHeaders` still work as a fallback for single-API setups, but named target APIs are the preferred model for new integrations.

## Confirmation Flow

When `RequireConfirmationForMutations=true`:

- mutating operations require explicit user approval
- `AgentConfirmationHandler` pauses the pipeline with `IsWaitingForApproval=true`
- resume via `ResumeStageApprovalAsync(stageId, approved, rejectionReason)`

In ReAct mode, mutating calls are guarded at runtime and cannot bypass confirmation policy. An approved batch schedules every approved mutation in the proposed order, then responds. It does not ask the model to recreate the approved list. Worker delivery can repeat, so side-effecting tools still need idempotency. Plan-and-execute mode preserves the complete plan order, including write → read dependencies, and inserts confirmations before each contiguous group of mutations.

The server completes or skips the confirmation stage when resuming; it does not rerun `AgentConfirmationHandler`. Rejection skips the agent's pending mutations and resumes the following think/responder stage with the rejection reason. This requires the corresponding server hardening update; an older server can leave rejection on a failed confirmation stage. Generic, non-agent approval stages retain their existing failure semantics.

Approval is not authorization to access every tool. `IAgentToolPolicy` runs immediately before each native or HTTP invocation, after references are resolved and parameters normalized. `IsMutating` uses the same effective classification as confirmation: explicit `IsMutating` when set, otherwise the HTTP method. Denied, invalid, or failed tool calls become failed tool results in conversation history so the planner can recover; the containing tool stage intentionally succeeds. Lifecycle tool events include that failure and mutation classification.

## Critic review

The optional critic reviews ReAct decisions. Configure worker-owned provider credentials, rubric, and failure policy:

```csharp
agent.Critic = new AgentCriticOptions
{
    Mode = AgentCriticMode.CriticOnMutating,
    Provider = AgentLlmProvider.OpenAI,
    ApiKey = Environment.GetEnvironmentVariable("OPENAI_API_KEY"),
    MaxRejectionsPerStep = 3,
    FailOpen = false
};
```

With human confirmation enabled, critic review happens first and receives the complete mutation proposal. Rejected feedback is included in the next think request for Anthropic, OpenAI, and Ollama planners. Explicit counter resets prevent an earlier rejection from leaking into later proposals after persistence.

`FailOpen=true` is the compatibility default: unavailable/malformed critic responses or exhaustion of the rejection allowance release the proposal. Set `FailOpen=false` to stop with `CRITIC_UNAVAILABLE` or `CRITIC_REJECTED` and deliver a terminal response. Rate limiting remains retryable in both modes. A critic is advisory model review, not an authorization control; tool policy and human approval remain separate checks. Plan-and-execute mode does not insert critic stages.

## Tool Parameters

If a tool defines rich `Params` (`AgentToolParam`), `AgentToolHandler` validates and coerces input values before making HTTP requests:

- required parameter checks
- strict unknown-parameter rejection
- type coercion (`integer`, `number`, `boolean`, `array`, `object`, `string`)
- optional format checks (`date`, `date-time`, `time`, `uuid`, `email`, `url`)

`{{ref:resultKey.path}}` works after stage JSON serialization, including references inside nested arrays and objects. Missing references fail that tool call before its policy or implementation runs. References denote a complete value; they are not interpolation templates inside arbitrary parameter strings.

### OpenAPI import

`OpenApiToolLoader.LoadAsync(...)` accepts JSON OpenAPI 3.x and Swagger 2.x documents. It imports inherited path parameters, operation overrides, Swagger primitive parameters and object body schemas, nested object/array fields, local references, and `allOf` required fields. Path/query/body parameters must have distinct names across locations because tools expose a flat parameter map.

This is a supported subset, not a complete OpenAPI validator: YAML, external/cyclic reference aliases, union schemas, and primitive/array/non-JSON request bodies need explicit custom tools. Header/cookie parameters and advanced schema constraints are not automatically enforced. Security schemes are not credential provisioning; configure target API authentication explicitly. PostgreSQL memory keyword scoring below is unrelated to pipeline classification labels.

## Handling Rate Limits and Cost

LLM APIs enforce request-per-minute and token-per-minute quotas. Rather than building retry logic inside each handler, report the failure with a structured `ErrorCode` and let the platform retry automatically with exponential backoff.

```csharp
// In any agent handler that calls an LLM API directly
catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.TooManyRequests)
{
    return StageResult.RateLimitExceeded($"Rate limit hit: {ex.Message}");
}
catch (TaskCanceledException)
{
    return StageResult.Timeout("LLM call timed out");
}
```

Then create a retry policy in the dashboard (or via API) targeting the handler:

```json
{
  "name": "llm-rate-limit-retry",
  "type": "retry",
  "targeting": {
    "handlers": ["AgentThinkHandler", "AgentToolHandler"]
  },
  "rule": {
    "maxAttempts": 6,
    "backoff": "exponential",
    "baseDelayMs": 2000,
    "maxDelayMs": 120000,
    "jitter": true,
    "retryOn": {
      "errorCodes": ["RATE_LIMIT_EXCEEDED", "TIMEOUT"]
    }
  }
}
```

This configuration retries up to 6 times with delays of ~2 s, ~4 s, ~8 s, ~16 s, ~32 s, capped at 120 s, with ±10% jitter. Stages that fail for other reasons are governed by their own effective retry policy. A caller cancellation should propagate; do not catch it and report a retryable timeout. Built-in think retries on HTTP 429 retain the current attachments and do not consume a successful reasoning step. Attachment transport depends on the selected provider.

## Model Routing

`AgentModelRouter` remains a convenient model-only shortcut when all steps stay on the same provider:

Use `AgentModelRouter` to send different LLM operations to different models — cheaper models for planning and synthesis, full-power model for reasoning:

```csharp
services.AddPipelogiqAgent(agent =>
{
    agent.LlmProvider = AgentLlmProvider.Anthropic;
    agent.LlmApiKey = Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY");
    agent.LlmModel = "claude-opus-4-6";           // default for think steps
    agent.UseReActMode = true;

    agent.ModelRouter = new AgentModelRouter
    {
        PlanModel     = "claude-haiku-4-5-20251001", // cheap fast planning
        ThinkModel    = "claude-opus-4-6",            // full reasoning power
        SynthesizeModel = "claude-haiku-4-5-20251001" // cheap summarisation
    };
});
```

Any unset property falls back to `agent.LlmModel`.

## Prompt Caching and Token Budget

Enable Anthropic prompt caching to reduce costs on repeated calls (same system prompt + tools):

```csharp
services.AddPipelogiqAgent(agent =>
{
    agent.LlmProvider = AgentLlmProvider.Anthropic;
    agent.LlmApiKey = Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY");

    agent.TokenBudget = new AgentTokenBudget
    {
        EnablePromptCaching     = true,    // default: true; adds cache_control breakpoints
        MaxInputTokensPerRun     = 200_000, // check reported input usage before the next call
        MaxCostUsdPerRun         = 0.50m,   // soft estimated cost limit for this pipeline run
    };
});
```

When `EnablePromptCaching` is true, the SDK:
- Sends `anthropic-beta: prompt-caching-2024-07-31` on every Anthropic call
- Wraps the system prompt in a `cache_control: ephemeral` block
- Adds `cache_control` to the last tool in the tools list

Caching support and prices depend on the provider/model. Budgets are **soft per-pipeline-run limits**, checked before plan, think, critic, and synthesis calls. Usage is reported after a call, so one call can exceed a limit. Unreported usage and unknown model pricing cannot form a hard billing cap. The input-token limit uses provider-reported `InputTokens`; cache-read/write counters are retained separately. `MaxInputTokensPerSession` and `MaxCostUsdPerSession` are obsolete aliases for these same per-run limits, not cumulative session accounting. Loading a session conversation from a store does not load a shared budget ledger.

Existing context key names remain wire-compatible even though their scope is the current run:

| Context key | Description |
|-------------|-------------|
| `agent:session:inputTokens` | Reported input tokens used this pipeline run |
| `agent:session:outputTokens` | Total output tokens generated |
| `agent:session:cacheReadTokens` | Tokens served from cache |
| `agent:session:cacheCreationTokens` | Tokens written to cache |
| `agent:session:llmCallCount` | Total number of LLM API calls made |
| `agent:session:estimatedCostUsd` | Running cost estimate in USD |
| `agent:session:usageSummary` | Structured JSON summary with per-model breakdown and total estimated cost |

## Long-Term Memory

Register an `IAgentMemoryStore` to retain facts across pipeline runs with the same session ID:

```csharp
// Default: in-memory store (single process, non-persistent)
// No extra registration needed — InMemoryAgentMemoryStore is registered automatically.

// For persistent memory, replace the default:
services.AddSingleton<IAgentMemoryStore, MyPostgresAgentMemoryStore>();
```

The `AgentThinkHandler` automatically calls `RecallAsync` before each think step and injects relevant memories into the system prompt. Store new memories from your own handlers:

```csharp
public class AfterOrderHandler(IAgentMemoryStore memory) : IStageHandler
{
    public async Task<IStageResult> ExecuteAsync(IStageContext? context = null)
    {
        var sessionId = context.TryGetValue<string>("agent:sessionId") ?? string.Empty;
        await memory.StoreAsync(new AgentMemoryEntry
        {
            SessionId = sessionId,
            Category  = "preference",
            Content   = "User prefers metric units.",
        });
        return StageResult.Success("memory stored");
    }
}
```

## Progress Notifications

The `AgentThinkHandler` emits `"progress"` notifications before each think step and before each tool call. These flow through the same `IAgentNotificationRouter` used for final responses.

For Telegram, progress messages appear instantly in the chat as the agent works. For your own channel, receive them in your `IAgentNotificationChannel` implementation (filter on `notification.Type == "progress"`).

## Security Notes

- Tool outputs are treated as untrusted data before sending them back to the LLM.
- Prefer narrow tool scopes and explicit parameter schemas.
- Keep mutation confirmation enabled for production workflows that change state.

## Response Delivery

Responses and confirmations are routed through `IAgentNotificationRouter`, which resolves the destination from:

- explicit `replyTo`
- legacy route prefixes in `sessionId` such as `tg:123456`
- a single legacy `IAgentNotifier`, if you still register one

The final response is always stored in stage context under `agent:finalResponse`, including when delivery succeeds. If delivery fails, the stored response remains available as a fallback and the responder stage succeeds unless the run already has a terminal failure.
If a confirmation request cannot be delivered, the stage now fails fast and stores the pending notification under `agent:pendingNotification` instead of waiting silently forever.


## Session and memory stores

The default in-memory stores are process-local. They copy values on save/load/recall so callers cannot mutate stored objects accidentally. Session history uses whole-history replacement with last-write-wins semantics; Redis/Postgres share that behavior. Coordinate concurrent runs for the same session externally if lost updates are unacceptable. The stores provide no distributed lock, compare-and-swap version, encryption, or built-in end-user authorization.

Redis registration from a connection string creates a lazy, DI-owned multiplexer for that specific configuration and disposes it with the service provider. It does not silently reuse an unrelated application's `IConnectionMultiplexer`. To reuse a registered multiplexer explicitly, call the overload without a connection string; that registration controls connection ownership.

```csharp
// Package: PipelogiqSDK.Redis
agentBuilder.UseRedisStores(services, redisConnectionString,
    sessionTtl: TimeSpan.FromHours(2),
    memoryEntryTtl: TimeSpan.FromDays(7),
    keyPrefix: "my-app:tenant-a");

// Alternatively, package: PipelogiqSDK.Postgres
agentBuilder.UsePostgresStores(services, postgresConnectionString,
    sessionTtl: TimeSpan.FromHours(2), keyPrefix: "my-app:tenant-a");
// At startup: call EnsureSchemaAsync on both concrete Postgres store instances.
```

Use the same namespace on every worker serving an application/tenant. Redis defaults to legacy `pipelogiq:session:{sessionId}` and `pipelogiq:memory:{sessionId}` keys; Postgres defaults to unprefixed identifiers in `pipelogiq_sessions` and `pipelogiq_memory`. Opting into a prefix selects a new namespace; it does not migrate existing data. Namespace selection must be made by the application, not trusted from arbitrary tool input.

Session TTL starts at the last save; loading does not refresh it. Redis session keys expire automatically. Redis memory TTL applies to the entire session list and refreshes when an entry is appended, so it is not an independent TTL per memory entry. PostgreSQL excludes expired sessions when loading but retains their rows until `PostgresAgentSessionStore.DeleteExpiredAsync()` runs. A prefixed instance cleans only its namespace; an unprefixed instance cleans all expired rows in the shared table. PostgreSQL memory has no automatic TTL.

All built-in memory stores use keyword matching, not embeddings. Redis/in-memory score the complete session list; Postgres scores the newest `maxEntries * 10` candidates. Reads/recall do not paginate an unbounded history. Redis list appends permit repeated IDs; PostgreSQL ignores duplicate IDs within the configured namespace. Cancellation stops awaiting Redis work, but cannot retract a command already sent to Redis. These limits matter for durable multi-instance designs.

## Lifecycle observers

Register `IAgentLifecycleObserver` to collect tool results, completed responses, approval requests, and reached budget limits. Approval events occur after successful notification delivery; budget events occur once per run when a configured limit is reached. Delivery/stage retries can repeat observer callbacks, so persistent consumers should be idempotent. Observer failures do not change the execution decision. `SessionId` identifies the conversation while costs/counters describe the current pipeline run.

## In-process agent tests

Install `PipelogiqSDK.Testing`. The harness executes the actual orchestrator, think, critic, tool, confirmation, responder, and `StageExecutor`; inputs, context patches, and appended stages cross JSON boundaries.

```csharp
var harness = AgentTestHarness.Create(agent =>
{
    agent.RequireConfirmationForMutations = true;
})
.WithNativeTool(writeDefinition, fakeWriteHandler)
.WithScenario(s => s.ThenCallTool("writeRecord").WithSynthesizedResponse("Saved."));

var paused = await harness.RunAsync("Save the record");
Assert.True(paused.IsWaitingForApproval);
Assert.Empty(paused.ToolCallsExecuted);

var completed = await harness.WithApprovalDecision(true).RunAsync("Save the record");
Assert.True(completed.IsSuccess);
Assert.Equal(new[] { "writeRecord" }, completed.ToolCallsExecuted);
```

Each `RunAsync` starts a new pipeline and gets a fresh scenario/approval script; it does not resume the prior result. Session-store state can persist across runs. Without an explicit approval decision the harness pauses. `IsSuccess` requires a completed responder and no failed stage; tool domain errors may still be recovered by the planner. `StageResults`, `ErrorCode`, and `ContextSnapshot` expose the observed outcome. `WithCritic`, `WithToolPolicy`, `WithNotificationRouter`, and `WithPlanner` allow failure fixtures. HTTP tools are disabled unless replaced with native fixtures; no real LLM or Telegram clients are created.

The fake scheduler is sequential. It does not test the real server, worker transports, retry delays, duplicate deliveries, concurrency, or database durability. Use the repository's integration suites for those boundaries. Real store tests run only when `PIPELOGIQ_TEST_REDIS` and `PIPELOGIQ_TEST_POSTGRES` point to isolated test services; missing services are reported as skipped tests.
