# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [0.5.1] - 2026-11-23

### Changed

- Add `PipelogiqRunnerOptions.MaxConcurrency` for bounded execution across all handler queues in AMQP and HTTP workers. The default is 4, matching Java; use 1 for sequential execution and ensure shared handler instances are safe for concurrent calls.
- Enable AMQP concurrent consumer dispatch with serialized individual acknowledgements and prefetch capped by the server and local limits. Allow HTTP pulls to continue while earlier jobs run, preserving bounded intake, leases and graceful drain.

### Fixed

- Cancel active HTTP deliveries when a fatal pull failure ends their session, preventing shutdown from waiting indefinitely on an uncooperative handler.

### Upgrade notes

The default worker concurrency is now 4. Use transient/scoped handler type registration or ensure shared instances and their dependencies support concurrent calls. Set `MaxConcurrency = 1` for sequential execution. AMQP still respects a lower positive server prefetch. Server `0.5.0` and its existing migrations remain the required baseline; no new server migration is introduced.

## [0.5.0] - 2026-09-18

### Changed

- Prepare all seven SDK packages as `0.5.0`, without a prerelease suffix, aligned with Pipelogiq server and Java SDK `0.5.0`.
- Validate release tags, NuGet package metadata, internal dependency versions and the exact seven-package set before publication.
- Add a protected manual NuGet Trusted Publishing workflow gated by full CI, exact-tag ancestry and verified artifact hashes; explicitly scope first publication to the six new SDK package IDs.
- Select the .NET 8 SDK with `global.json`, verify assembly versions in the packaged consumer, and maintain English public migration/context guides with an English index for preserved Russian audit records.
- Correct strict request contracts, per-client authentication and stable/safe schedule definitions.
- Replace preferred keyword terminology with labels; retain deprecated wire-compatible aliases.
- Apply context deltas/deletions, sensitive propagation, scoped handlers, input validation and safe logging.
- Harden HTTP/AMQP delivery, leases, confirmations, consumer recovery and bounded shutdown.
- Correct agent approvals, tool policy/references, critic/planning/budgets, stores and production-handler test harness.
- Correct Anthropic cache cost accounting: uncached `input_tokens` must not have cache-read tokens subtracted again.
- Build every example, update vulnerable telemetry dependencies, add repeated broker/store/server integration checks and packaged-consumer verification.

### Upgrade notes

Deploy the matching server and database changes first; rebuild consumers. See [behavior changes and limits](docs/hardening-migration.md) and [release notes](docs/releases/RELEASE_NOTES_v0.5.0.md). Historical SDK Lab reports for `0.5.0-lab.20260916.2` identify those packages and are not verification reports for `0.5.0`.

## [0.5.0-preview.1] - 2026-09-07

### Changed

- **The AI agent is its own package, `PipelogiqSDK.Agent`.** `PipelogiqSDK` is the
  AMQP worker runtime again and no longer carries the Anthropic, OpenAI and Telegram
  clients. `PipelogiqSDK.Redis`, `PipelogiqSDK.Postgres` and `PipelogiqSDK.Testing`
  reference the agent package. Namespaces are unchanged; add the package reference
  and nothing else moves.
- `PipelogiqApiClient` is registered through `IHttpClientFactory` with pooled,
  rotating connections; self-constructed clients share one pooled handler and carry a
  30-second default timeout (`PipelogiqRunnerOptions.ApiTimeout`).

### Removed

- `GetRabbitMqConnectionAsync` and the legacy `apikey` request header. The server
  hands the broker address to AMQP workers at bootstrap; nothing else needs it.

## [0.4.1-preview.1] - 2026-09-06

Schedules, and an HTTP transport that lets a worker run with no broker client on
its dependency graph.

### Added

- **Schedules.** `ScheduleBuilder` registers a recurring, interval, or one-shot
  trigger; every firing creates an ordinary pipeline that existing handlers serve
  unchanged. It reuses `PipelineBuilder` for the definition, so a definition that
  works as a pipeline works as a schedule.
  - `Cron(expression, timeZone)`, `Every(TimeSpan)` (minimum 10 seconds), and
    `RunOnceAt(DateTimeOffset)`.
  - `WithOverlapPolicy`, `Catchup`, and `Jitter`. Invalid values are rejected in
    the builder rather than at the server.
  - `ApplyAsync` is an idempotent upsert keyed on the name: calling it on every
    deploy is a no-op when nothing changed.
  - Keywords and context items land on the stored definition, which is what each
    firing creates.
  - `PipelogiqApiClient` gains `PutScheduleAsync`, `GetScheduleAsync`,
    `ListSchedulesAsync`, `ListScheduleRunsAsync`, `PauseScheduleAsync`,
    `ResumeScheduleAsync`, `ArchiveScheduleAsync`, and `TriggerScheduleAsync`.
  - Requires Pipelogiq server `v0.5.0-preview.1` or later.
- **HTTP worker transport.** `PipelogiqSDK.Http` provides `HttpPipelineRunner`,
  which pulls jobs, holds and renews a lease, reports the result, and acks — over
  HTTP only. Same `RegisterHandler` surface, same handlers, same `StageExecutor`
  as the AMQP runner; only the transport differs.
  - `PipelogiqApiClient` gains `PullJobAsync`, `AckJobAsync`, and
    `PostStageResultAsync`.
  - Example at `examples/HttpWorker`.
  - Requires Pipelogiq server `v0.4.1-preview.1` or later.
- **`AddPipelogiqCore`** registers the options, the API client, and the stage
  executor with no worker runtime, for a service that creates pipelines but does
  not run one.

### Changed

- **The SDK ships as three packages.** `PipelogiqSDK.Core` holds the contracts,
  builders, API client, and stage execution with no transport dependency;
  `PipelogiqSDK` adds the AMQP runtime; `PipelogiqSDK.Http` adds the HTTP one.

  `PipelogiqSDK` depends on `PipelogiqSDK.Core`, so **an existing consumer changes
  nothing**: keep the same package reference, keep calling `AddPipelogiq`, and
  every type stays in the namespace it was in. The public API is unchanged.

  Types did move assembly, which is binary-breaking even though it is
  source-compatible: rebuild rather than dropping a new `PipelogiqSDK.dll` next to
  an old compiled consumer.

### Added

- **Schedules.** `ScheduleBuilder` registers a recurring, interval, or one-shot
  trigger; every firing creates an ordinary pipeline that existing handlers serve
  unchanged. It reuses `PipelineBuilder` for the definition, so a definition that
  works as a pipeline works as a schedule.
  - `Cron(expression, timeZone)`, `Every(TimeSpan)` (minimum 10 seconds), and
    `RunOnceAt(DateTimeOffset)`.
  - `WithOverlapPolicy`, `Catchup`, and `Jitter`. Invalid values are rejected in
    the builder rather than at the server.
  - `ApplyAsync` is an idempotent upsert keyed on the name: calling it on every
    deploy is a no-op when nothing changed.
  - Keywords and context items land on the stored definition, which is what each
    firing creates.
- **`PipelogiqApiClient` schedule methods**: `PutScheduleAsync`,
  `GetScheduleAsync`, `ListSchedulesAsync`, `ListScheduleRunsAsync`,
  `PauseScheduleAsync`, `ResumeScheduleAsync`, `ArchiveScheduleAsync`, and
  `TriggerScheduleAsync`.
- **Schedule contracts** mirroring the server: `ScheduleUpsertRequest`,
  `ScheduleResponse`, `ScheduleRunResponse`, `ScheduleHealth`, the list
  responses, and the `ScheduleKind`, `OverlapPolicy`, `CatchupPolicy`, and
  `ScheduleStatus` enums.
- `docs/schedules.md`, including the DST behaviour worth knowing before choosing
  a local time.

Requires Pipelogiq server `v0.5.0-preview.1` or later.

## [0.4.0-preview.1] - 2026-09-04

### Added

- Opt-in application-scoped idempotent pipeline creation and lookup by key.
- SDK pipeline status and cancellation clients, including attempts, last error
  code, failure disposition, timestamps, and terminal flags.
- Explicit retryable and terminal stage results with standard transient and
  business-terminal error codes.
- Error-code retry allowlists, fixed/linear/exponential backoff, delay caps,
  jitter, and sensitive context markers.
- Stable handler execution metadata, cooperative cancellation, execution
  leases, renewal, publisher confirms, and stale-result fencing support.
- Reference insurance claim/cancellation workflow with unknown-outcome status
  reconciliation.

### Compatibility

- Existing `PipelineBuilder.Create`, `WithAction`, `StageOptions`,
  `IStageHandler`, `IStageContext`, `StageResult.Success/Error`, and legacy
  `SendAsync` behavior remain available.
- Critical workflows require Pipelogiq server `v0.3.2-preview.7` before
  upgrading workers/consumers to this SDK target.

### Security

- TLS certificate validation is enabled by default. The explicit
  `AllowInsecureServerCertificate` development override defaults to `false`.
- Runner logs no longer include raw stage input/result payloads, and sensitive
  context metadata survives handler round trips.

### Changed

- Package version is now sourced solely from `Directory.Build.props`; the per-project
  `<Version>` elements were removed so the four packages can no longer drift apart.
- `PipelogiqSDK` carries a package description, tags, and project URL on NuGet.

### Fixed

- `PackageLicenseExpression` is `MIT`, matching `LICENSE`, `NOTICE` and the README.
  Published packages were previously stamped `Apache-2.0`.
- Tracing tests now encode and decode pipeline context values the way the builder and
  stage executor do on the wire, instead of comparing raw JSON against parsed values.

### Removed

- Unused `Hashids.net` dependency, which every consumer was forced to resolve.
- Internal implementation prompt from the published documentation set.

### Infrastructure

- Added GitHub Actions CI: restore, build, test and pack on every push and pull request.
  The repository previously had no automated verification of any kind.

### Fixed (Agent)

- `AgentResponderHandler` now honours the terminal-failure flag the think handler sets on
  a tool loop or an exceeded budget. The user still receives the prepared apology, but the
  stage reports a classified terminal result instead of success, so retry policies stop
  repeating a run that cannot succeed.
- Reconciled the Agent test suite with the contracts the handlers actually implement:
  tool validation failures are recorded as tool errors rather than thrown, an approved
  mutation hands over to the responder instead of looping back into reasoning, a consumed
  approval is emptied in place because pipeline context is append-only, and the Anthropic
  prompt-safety assertions accept both the plain and cache-wrapped system prompt shapes.
  The whole suite passes: 87 of 87.

## [0.3.2-preview.5] - 2026-04-20

### Added

- Built-in `OpenAI` planner and critic requests now send a stable `prompt_cache_key`, improving prompt-caching reuse across repeated agent calls on supported models.

### Changed

- OpenAI usage accounting now captures `usage.prompt_tokens_details.cached_tokens` and applies discounted cached-input pricing when estimating stage and session cost.
- OpenAI-backed document parsing requests now include the same cache routing hint and surface cached-token telemetry in parser-side AI usage accounting.
- Release metadata, README status badges, and package version references now point to `0.3.2-preview.5`.

### Upgrade Notes

- Use `PipelogiqSDK` package version `0.3.2-preview.5` for this branch state.

## [0.3.2-preview.4] - 2026-04-19

### Fixed

- Built-in LLM HTTP clients now use `AgentOptions.LlmRequestTimeout` and default to 5 minutes instead of the .NET `HttpClient` default of 100 seconds, preventing long-running `agent:think` and critic calls from being cut off prematurely.

### Changed

- Release metadata, README status badges, and package version references now point to `0.3.2-preview.4`.

### Upgrade Notes

- Use `PipelogiqSDK` package version `0.3.2-preview.4` for this branch state.

## [0.3.2-preview.3] - 2026-04-19

### Fixed

- OpenAI native tool-call parsing no longer throws when the model emits duplicate argument keys such as repeated `confidenceScore`; the built-in parser now keeps the last value instead of failing the whole `agent:think` step.

### Changed

- Release metadata, README status badges, and package version references now point to `0.3.2-preview.3`.

### Upgrade Notes

- Use `PipelogiqSDK` package version `0.3.2-preview.3` for this branch state.

## [0.3.2-preview.2] - 2026-04-19

### Fixed

- Built-in `OpenAI` planner requests now omit `temperature`, avoiding `400 unsupported_value` failures on models that only accept the provider default temperature.
- Built-in `OpenAI` critic requests now follow the same compatibility rule, so planner and critic transports behave consistently across newer chat-completions models.

### Changed

- `AgentThinkHandler` and `AgentOrchestratorHandler` now classify invalid LLM client requests (`400` / `422`) as terminal `LLM_INVALID_REQUEST` stage failures instead of letting them fall into generic retry paths.

### Upgrade Notes

- Use `PipelogiqSDK` package version `0.3.2-preview.2` for this branch state.

## [0.3.2-preview.1] - 2026-04-19

### Added

- Built-in agent planner support for `OpenAI` as a primary provider via Chat Completions, alongside existing Anthropic and Ollama transports.
- New `AgentLlmStepRouter`, `AgentLlmStepRoute`, and provider-catalog configuration so `Plan`, `Think`, `Synthesize`, and `Critic` steps can each target different providers and models without placing secrets in per-run overrides.

### Changed

- `AgentRunOverrides` now supports non-secret per-run step routing overrides through `StepRouter`, while worker-owned provider credentials remain in `AgentOptions.Providers`.
- Worker and agent documentation now includes OpenAI primary-provider examples and mixed-provider step-routing guidance.

### Upgrade Notes

- Use `PipelogiqSDK` package version `0.3.2-preview.1` for this branch state.

## [0.3.1-preview.4] - 2026-04-18

### Added

- Agent stage outputs and accumulated context usage now expose richer LLM accounting metadata, including per-call token totals, cache read/write counters, provider/model identity, and estimated USD cost for pipeline inspection surfaces.

### Changed

- Terminal agent loop-protection paths now finish as failed stage results instead of green `Completed` outcomes, so pipelines that end in unrecoverable tool loops are visible as failures in downstream dashboards and status syncs.
- Tool-loop detection now short-circuits on clearly non-recoverable tool failures such as missing required parameters or input deserialization errors, reducing wasted LLM retries and cost.
- Release metadata, README badges, and package version references now point to `0.3.1-preview.4`.

### Upgrade Notes

- Use `PipelogiqSDK` package version `0.3.1-preview.4` for this branch state.

## [0.3.1-preview.3] - 2026-04-18

### Changed

- Release metadata, README status badges, and package version references now point to `0.3.1-preview.3`, the next available prerelease after `0.3.1-preview.2` was already published to NuGet.

### Upgrade Notes

- Use `PipelogiqSDK` package version `0.3.1-preview.3` for this branch state.

## [0.3.1-preview.2] - 2026-04-18

### Added

- `PipelineRunner` now calls `GET /pipelines/{pipelineId}` when needed to verify current stage state before processing redelivered work, allowing retry deduplication without re-running already terminal stages.

### Changed

- RabbitMQ transport now enables automatic connection and topology recovery, with a short recovery interval and heartbeat defaults suitable for long-running workers.
- Built-in agent think/critic handlers now skip duplicate retry executions when later `agent:*` follow-up stages already exist in the same pipeline.

### Fixed

- Redelivered StageNext messages no longer re-execute stages that are already `Completed`, `Failed`, or `Skipped`.
- Retry loops around appended agent stages are now much less likely to create duplicate follow-up work after broker reconnects or orphan recovery.

## [0.3.1-preview.1] - 2026-04-18

### Added

- `IStageResult.AppendedStages` and matching transport DTO support so handlers can return follow-up stages directly in their stage result payload.

### Changed

- Built-in agent handlers now schedule follow-up stages through `stage_result` messages instead of calling the append-stages REST API.
- `PipelineRunner` now publishes appended stages together with the stage result payload, preserving stage input as normalized JSON/text for downstream persistence.

### Fixed

- Agent confirmation and rejection flows can now resolve `agent:responder` through the stage-name-to-id map emitted with appended stages, keeping plan-and-execute flows resumable after the transport refactor.

## [0.3.0-preview.9] - 2026-04-18

### Fixed

- **JsonElement serialization in BaseApiClient** — `PostAsync`/`PutAsync` now use `SdkJsonSerializer` with custom Newtonsoft converters for `System.Text.Json.JsonElement` and `JsonDocument`. Previously, `JsonConvert.SerializeObject` serialized `JsonElement` structs as POCOs (`{ "ValueKind": 3 }`) instead of their actual JSON values, causing all agent tool calls via `AppendAgentStagesAsync` to fail with type mismatch errors (e.g. "parameter 'projectId' must be a string")

## [0.3.0-preview.6] - 2026-04-17

### Added

- **Second-model critic** — new `AgentCriticHandler` stage that reviews the think handler's proposed action with a separate LLM before execution. Supports three modes: `CriticOnFinal` (review only the terminal Done decision), `CriticOnMutating` (review mutating tool calls and Done), and `CriticOnEveryStep` (review every think decision). Configurable per-pipeline via `AgentRunOverrides`
- **OpenAI and Claude critic implementations** — `OpenAiCritic` and `ClaudeCritic` build structured review prompts with domain-specific rubrics and parse approve/reject verdicts with confidence scores and concerns
- **Critic resolver** — `AgentCriticResolver` selects the appropriate critic implementation based on `AgentLlmProvider` (OpenAI, Anthropic, or custom)
- **Per-pipeline critic overrides** — `AgentRunOverrides` allows configuring critic mode, provider, model, API key, rubric, and rejection cap without changing global `AgentOptions`
- **Critic rejection loop** — rejected proposals append structured feedback to conversation history and loop back to think, up to `MaxRejectionsPerStep` (default: 2) rejections per decision
- **Graceful worker shutdown** — `PipelineRunner` now cancels RabbitMQ consumers on SIGTERM without closing channels, then drains in-flight jobs with a configurable `DrainGracePeriod` (default: 30s) before disposing messaging resources
- **Drain-safe publish tokens** — critical publish operations (`SetStatusToRunning`, result publishing) now use independent `CancellationTokenSource` with 10s timeout instead of the parent `stoppingToken`, ensuring in-flight handlers can complete their work after shutdown signal

### Changed

- **Shutdown flow refactored** — shutdown is now phased: (1) cancel consumers to stop new message delivery, (2) drain in-flight jobs, (3) dispose channels. The `Draining` state is set in the outer `finally` block after the main loop exits

### Fixed

- **Unicode escapes in pipeline context** — `PayloadConverter` and `PipelineMessageSerializer` now use `JavaScriptEncoder.UnsafeRelaxedJsonEscaping` instead of the default encoder. Context values containing non-ASCII characters (Cyrillic, CJK, etc.) and nested JSON strings are now stored as readable UTF-8 text instead of `\uXXXX` escape sequences

## [0.3.0-preview.3] - 2026-04-12

### Added

- Worker diagnostic events now capture bootstrap failures, queue mismatches, session rejection, heartbeat failures, invalid stage payloads, and stage-processing failures with structured details.
- Dashboard worker activity now renders detailed event payloads so startup and degraded-state problems are visible without digging through server logs.

### Changed

- Worker state transitions now emit richer status updates that preserve `statusReason`, `lastError`, broker connectivity, and queue-lag context across the SDK and API boundary.
- Worker registry now shows status reason and last error inline, making degraded workers explain themselves directly in the UI.

## [0.3.0-preview.2] - 2026-04-12

### Added

- Detailed stage lifecycle logging, including execution start/finish records, input/output previews, and richer agent-stage diagnostics for think, tool, confirmation, orchestrator, and responder handlers.

### Changed

- Agent terminal flows now append `agent:responder` idempotently and mark responder stages with `RunNextIfFailed`, keeping the conversation recoverable after terminal tool-loop and budget conditions.

### Fixed

- ReAct-style agent pipelines no longer create duplicate responder stages in loop-protection paths.
- Responder follow-up stages now execute correctly after upstream failed agent stages when the runtime honors `run_next_if_failed`.

## [0.3.0-preview.1] - 2026-04-07

### Added

- Smart Expense Agent example with Telegram integration and Groq Whisper voice transcription, configured via environment variables.
- `PipelogiqSDK.Testing` helpers for agent unit tests, including `AgentTestHarness` and `MockLlmPlanner`.
- Structured stage error codes, retry-aware `StageResult` helpers, Anthropic prompt caching, model routing, token budget tracking, and long-term memory support for agent workflows.

### Fixed

- Worker connection and queue provisioning resilience improvements for retry-first startup and heartbeat reporting.

### Added

- **`ErrorCode` on stage results** — `IStageResult` and `StageResultDto` now expose an optional `ErrorCode` property. Report a structured error code alongside the failure message so that server-side retry policies can decide whether to retry based on the specific failure kind.
- **`StageResult` factory helpers for common error codes**:
  - `StageResult.RateLimitExceeded(message)` — sets `ErrorCode = "RATE_LIMIT_EXCEEDED"`
  - `StageResult.Timeout(message)` — sets `ErrorCode = "TIMEOUT"`
  - `StageResult.UpstreamError(message)` — sets `ErrorCode = "UPSTREAM_ERROR"`
  - `StageResult.Error(message, errorCode)` — general overload; `errorCode` is optional and defaults to `null` (preserves existing behaviour)

- **Anthropic prompt caching** — `AgentTokenBudget.EnablePromptCaching` (default `true`) wraps the system prompt and tool list in `cache_control: ephemeral` blocks and sends `anthropic-beta: prompt-caching-2024-07-31`. Cached tokens cost ~10% of normal input tokens and cut multi-step agent costs significantly.

- **Model routing** — new `AgentModelRouter` class with `PlanModel`, `ThinkModel`, and `SynthesizeModel` properties. Set cheaper models for planning/synthesis steps while keeping a full-power model for think steps:
  ```csharp
  agent.ModelRouter = new AgentModelRouter
  {
      PlanModel       = "claude-haiku-4-5-20251001",
      ThinkModel      = "claude-opus-4-6",
      SynthesizeModel = "claude-haiku-4-5-20251001",
  };
  ```

- **Token budget and cost tracking** — `AgentTokenBudget` adds per-session limits (`MaxInputTokensPerSession`, `MaxCostUsdPerSession`). The `AgentThinkHandler` accumulates token usage in pipeline context after every LLM call (keys: `agent:session:inputTokens`, `agent:session:outputTokens`, `agent:session:cacheReadTokens`, `agent:session:cacheCreationTokens`, `agent:session:estimatedCostUsd`). When a limit is exceeded the agent appends the responder immediately and returns `ErrorCode = "BUDGET_EXCEEDED"` so retry policies can treat it as a terminal error.

- **LLM token usage on responses** — `AgentThinkDecision.TokenUsage` and `AgentPlan.TokenUsage` now carry an `AgentLlmUsage` object (`InputTokens`, `OutputTokens`, `CacheCreationTokens`, `CacheReadTokens`, `EstimatedCostUsd`) populated from the Anthropic `usage` field.

- **Long-term memory** — new `IAgentMemoryStore` interface with `RecallAsync`, `StoreAsync`, and `ClearSessionAsync`. The default `InMemoryAgentMemoryStore` is registered automatically; swap in your own implementation (PostgreSQL, Redis, etc.) for persistent cross-session memory. `AgentThinkHandler` recalls relevant memories before each think step and injects them into the system prompt.

- **Native tool handlers** — register C# code as an agent tool via `AddNativeTool(definition, handler)`. Implement `IAgentToolHandler` for raw parameter access or extend `AgentToolHandlerBase<TInput>` for typed deserialization (mirrors the `IStageHandler` / `IStageHandler<TInput>` pattern). Native handlers receive `IStageContext` and can read/write pipeline state. The `AgentToolHandler` stage handler dispatches to the native handler automatically when one is registered for the tool name, skipping the HTTP call.

- **Streaming progress notifications** — `AgentThinkHandler` now emits `"progress"` type `AgentNotification`s via `IAgentNotificationRouter` before each think step ("Thinking… (step N)") and before each tool call ("Calling tool: X…"). No configuration required; notifications flow through the same channel as final responses.

### Fixed

- Worker no longer stops on startup in `QueueProvisioningMode.AssertOnly` when required RabbitMQ queues are not created yet; it now enters retry loop and reconnects once queues appear.
- Worker runtime now keeps running after connection/configuration failures and retries reconnection every 10 seconds instead of stopping.
- Worker now reports `ready` when RabbitMQ connection is up even if only part of StageNext queues are subscribed, and heartbeat metadata now includes active/total/missing StageNext queue counts.

## [0.1.0] preview - 2026-02-21

### Added

- Initial public preview of Pipelogiq .NET SDK.
- Basic runner and stage execution support.
- OpenTelemetry-compatible tracing guidance.
- Logging integration.

> This is an early preview release. APIs may change.

[Unreleased]: https://github.com/pipelogiq/pipelogiq-sdk-net/compare/v0.5.0...HEAD
[0.5.0]: docs/releases/RELEASE_NOTES_v0.5.0.md
[0.4.0-preview.1]: https://github.com/pipelogiq/pipelogiq-sdk-net/releases/tag/v0.4.0-preview.1
[0.3.2-preview.5]: https://github.com/pipelogiq/pipelogiq-sdk-net/releases/tag/v0.3.2-preview.5
[0.3.2-preview.4]: https://github.com/pipelogiq/pipelogiq-sdk-net/compare/v0.3.2-preview.3...v0.3.2-preview.4
[0.3.2-preview.3]: https://github.com/pipelogiq/pipelogiq-sdk-net/releases/tag/v0.3.2-preview.3
[0.3.2-preview.2]: https://github.com/pipelogiq/pipelogiq-sdk-net/releases/tag/v0.3.2-preview.2
[0.3.2-preview.1]: https://github.com/pipelogiq/pipelogiq-sdk-net/releases/tag/v0.3.2-preview.1
[0.3.1-preview.4]: https://github.com/pipelogiq/pipelogiq-sdk-net/releases/tag/v0.3.1-preview.4
[0.3.1-preview.3]: https://github.com/pipelogiq/pipelogiq-sdk-net/releases/tag/v0.3.1-preview.3
[0.3.1-preview.2]: https://github.com/pipelogiq/pipelogiq-sdk-net/releases/tag/v0.3.1-preview.2
[0.3.1-preview.1]: https://github.com/pipelogiq/pipelogiq-sdk-net/releases/tag/v0.3.1-preview.1
[0.3.0-preview.6]: https://github.com/pipelogiq/pipelogiq-sdk-net/releases/tag/v0.3.0-preview.6
[0.3.0-preview.3]: https://github.com/pipelogiq/pipelogiq-sdk-net/releases/tag/v0.3.0-preview.3
[0.3.0-preview.2]: https://github.com/pipelogiq/pipelogiq-sdk-net/releases/tag/v0.3.0-preview.2
[0.3.0-preview.1]: https://github.com/pipelogiq/pipelogiq-sdk-net/releases/tag/v0.3.0-preview.1
[0.1.0]: https://github.com/pipelogiq/pipelogiq-sdk-net/releases/tag/v0.1.0
