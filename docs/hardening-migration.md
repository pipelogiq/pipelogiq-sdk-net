# Migrating to .NET SDK 0.5.0

For the subsequent `0.5.1` worker concurrency update, also follow the [0.5.1 upgrade notes](releases/RELEASE_NOTES_v0.5.1.md#upgrade). The server and migration requirements below remain unchanged.

This migration describes the original coordinated `0.5.0` contract. For a new installation follow the [current getting started guide](getting-started.md). Deploy Pipelogiq server `0.5.0` and its database migrations to use the complete SDK contract. The [English audit summary](audits/README.md) links to the unchanged historical reports in Russian.

## Upgrade order

1. Apply the server's Liquibase migrations, including sensitive-context redaction history and removal of API keys/runtime traces from old schedule definitions.
2. Update the API and scheduler/result consumer.
3. Rebuild and update SDK consumers and workers. Do not replace individual DLLs in an already compiled consumer.

Upgrade the server first. An older server can ignore `isDeleted` and store `null` instead of deleting a context key. Ordinary non-deletion patches remain compatible with the previous upsert behavior, but the complete contract requires both sides.

## Application code

- Replace `AddKeyword` with `AddLabel`. The old method remains a deprecated alias; wire fields are unchanged. See [labels and context](keywords-and-context.md).
- Pass `PipelogiqRunnerOptions` explicitly to builders. Clients no longer share global authorization. The deprecated implicit builder fallback only accepts one unambiguous configuration; different applications must not share ambient credentials.
- Remove `LogBuilder.AddContextItem` and `AddSensitiveContextItem`. These previously discarded data; they now produce compile-time obsolete errors and throw `NotSupportedException`. Use labels to classify application logs.
- Register handlers before `StartAsync`. Type registration creates a DI scope for each execution. An explicitly supplied instance remains caller-owned and may serve concurrent executions; its thread safety and lifetime belong to the application.
- `PipelineLogger.Logs` returns a snapshot. Use logger methods instead of mutating the returned list. Existing binary consumers must be rebuilt.
- `AddItem` updates the working context; `AddSensitiveItem` marks a secret; `RemoveItem` or `Payload.Remove` removes a key. Explicit `IStageResult.ContextItems` are merged with the executor's patch. Do not depend on every result containing a full context snapshot.
- Invalid typed JSON input produces a terminal validation error without invoking the business handler. Nullable `Retryable` preserves the distinction between the legacy retry policy and an explicitly retryable or terminal result.

## Worker runtime

HTTP and AMQP use the same bootstrap options, execution metadata and handler scopes. Shutdown first stops intake, then gives running work `DrainGracePeriod` to finish. An expired deadline or lost lease suppresses a late result. Pass `context.GetCancellationToken()` to HTTP and database operations.

Cancellation is cooperative: the runtime cannot forcibly stop an arbitrary user task or undo an external operation. Handlers need their own idempotency. Delivery remains at least once.

AMQP republishes unfinished work to a compatible retry queue with publisher confirmation. If publication fails, it requeues the original message. A mandatory return is a failure even when the broker confirms publication. The worker recovers cancelled broker consumers and reports degraded readiness while required queues are unavailable.

HTTP 202 and RabbitMQ publisher confirms acknowledge that the result was queued. When consuming it, the server checks the execution ID, positive attempt and active stage status. A matching result can still apply after lease expiry if recovery, cancellation or a newer attempt has not changed the state. Once that state changes, the old result is ignored; producer timestamps do not decide freshness. A legacy result without a complete execution fence is rejected after lease expiry.

HTTP distinguishes permanent 400/403/404 responses, session loss and transient errors. Lease renewal continues during execution and result reporting, using the renewed deadline. Long polling adds the wait duration to `ApiTimeout`; set an externally supplied `HttpClient.Timeout` to `Timeout.InfiniteTimeSpan` if you do not want another timeout limit.

### Events, completion and approval

`EventBuilder` events and `PipelineBuilder.AsEvent` stages now use the same scheduler, execution leases, retries and fencing as actions. A mixed `WithAction → AsEvent → WithAction` chain respects order and dependencies. Previously, direct event publication bypassed execution metadata, and mixed event stages could remain `NotStarted`. After the server upgrade, those unfinished stages in active pipelines can execute; this changes the behavior of existing data.

Successful pipeline completion requires all stages to finish. Finishing the highest-ID stage no longer completes another running branch. Approval rejection also checks event-marked continuations, so marking a stage as an event cannot bypass safe completion rules.

When ordinary approval rejection leaves no runnable or running stages, the pipeline becomes `Failed`. Independent parallel branches may finish, and explicit `runNextIfFailed` continuations may proceed. This correction requires an updated API and scheduler/result consumer, without an additional database migration.

Approval and rejection were checked against migrated PostgreSQL. The ambiguous SQL-parameter type that caused a 500 response during approval resume was corrected. Updating only the NuGet packages does not apply these server fixes.

## Schedules

Definitions contain business configuration without API keys, per-run idempotency keys or runtime traces. Reapplying the same definition does not change its version because of a new trace. `SetApiKey` changes request authentication; stage-option overloads do not turn options into stage input.

Omitted overlap/catchup settings preserve existing dashboard settings. `OverlapPolicy.Allow` and a safe `ScheduleResponse.Definition` are available. Public definitions redact secrets: an unchanged GET→PUT preserves the original values, while ambiguous edits containing `[REDACTED]` are rejected. That marker is not a replacement secret. Execution obtains the original internal definition through a separate application-scoped store API.

## AI agents and stores

- Automatically identified POST/PUT/PATCH/DELETE tools are treated as mutating by policy. JSON reference templates are resolved after serialization.
- Critic feedback reaches the next planning prompt. The full proposed action list is reviewed and executed in its original order. `Critic.FailOpen` keeps its compatible default; set it to `false` if an unavailable or failed reviewer must block continuation.
- Telegram approval uses `/approve <pipelineId>:<stageId>` and `/reject <pipelineId>:<stageId> <reason>`. Rejection requires a reason. Validation checks pipeline membership, handler, status and saved chat/user IDs. The old stage-ID-only command is insufficient. Resolve historical pending approvals without identity binding through a trusted administrative process.
- Rejection skips remaining tool/confirmation stages in the plan, including dependent read-only calls, and lets the agent compose its response. The confirmation handler is not expected to execute again.
- Replace deprecated `MaxCostUsdPerSession` with `MaxCostUsdPerRun`. This is an estimated, soft budget for **one pipeline run**, including planning, critic and composition. A call can exceed the threshold; it is not a provider billing cap. A multi-message session history does not make it a global session budget.
- Redis connection-string registrations create DI-owned connections. The overload without a connection string uses the registered `IConnectionMultiplexer`; its registration determines lifetime, and an existing instance remains externally owned. Redis/PostgreSQL support namespace prefixes. In-memory stores return copies.
- TTL refreshes on save, not read. PostgreSQL `Load` excludes expired records; explicit `DeleteExpiredAsync` removes them physically. With a prefix it cleans that namespace; without a prefix it cleans all expired records. There is no background sweeper. Applications must still serialize concurrent read→modify→save operations on the same session: whole-session updates are last-write-wins, without compare-and-swap or a distributed lock.
- The test harness runs production handlers and the executor through serialization and patches, requires explicit approvals, and reports terminal, waiting and error outcomes accurately. HTTP/LLM fixtures remain deterministic fakes; they do not call paid services.

Anthropic `input_tokens` already excludes cache-read and cache-write tokens. Cost accounting therefore does not subtract cache-read tokens a second time. The regression and historical package verification are described in the [audit summary](audits/README.md).

Examples: [AI agent](ai-agent.md), [schedules](schedules.md). Repeatable checks: [verification](verification.md). The 2026-09-17 release verification (local path `../../pipelogiq-sdk-lab/docs/run-2026-09-17-0.5.0.md`) identifies the exact packages tested; older Lab/VesselOps reports concern their historical `0.5.0-lab.20260916.2` artifacts and must not be relabelled as new results.
