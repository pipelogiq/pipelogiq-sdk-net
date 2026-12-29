# Pipelogiq .NET SDK

[![Release: v0.5.1](https://img.shields.io/badge/release-v0.5.1-blue)](https://github.com/pipelogiq/pipelogiq-sdk-net/blob/v0.5.1/docs/releases/RELEASE_NOTES_v0.5.1.md)
[![NuGet](https://img.shields.io/badge/NuGet-0.5.1-004880)](https://www.nuget.org/packages?q=PipelogiqSDK)
[![License: MIT](https://img.shields.io/badge/License-MIT-green.svg)](https://github.com/pipelogiq/pipelogiq-sdk-net/blob/main/LICENSE)

.NET 8 worker runtimes and workflow API client for [Pipelogiq](https://github.com/pipelogiq/pipelogiq). **Pipelogiq coordinates multi-stage workflows, persists state, and manages retries, leases, and schedules. Your .NET workers run the business logic.**

**First run:** [HTTP worker example (no broker client)](examples/HttpWorker/README.md) · [AMQP worker example](examples/MinimalWorker/README.md) · [Getting started guide](docs/getting-started.md) · [Interactive .NET guide](https://pipelogiq.com/docs-next/net/getting-started/)

## Prerequisites and compatible versions

- **.NET 8** (`net8.0`) or later
- **Pipelogiq server:** documented minimum is `v0.5.0` with database migrations applied (see [compatibility](docs/compatibility.md) and [migration instructions](docs/hardening-migration.md)); tested combination is Community server [`v0.5.2`](https://github.com/pipelogiq/pipelogiq/releases/tag/v0.5.2) with public NuGet `0.5.1` packages over HTTP and AMQP
- Running server external API (`PIPELOGIQ_API_URL`, default `http://localhost:8081`) and an **application API key** (`PIPELOGIQ_API_KEY`) — see the [server Quick Start](https://github.com/pipelogiq/pipelogiq#quick-start)

## Choose a package (`0.5.1` on NuGet)

All seven stable `0.5.1` packages are published on [NuGet.org](https://www.nuget.org/packages?q=PipelogiqSDK). Pick the transport that fits your service:

| Package | Role | Broker dependency | Maintained example |
|---|---|---|---|
| [`PipelogiqSDK.Http`](https://www.nuget.org/packages/PipelogiqSDK.Http) | **HTTP worker runtime** (`HttpPipelineRunner`) — fastest broker-free start | None | [`examples/HttpWorker`](examples/HttpWorker/README.md) |
| [`PipelogiqSDK`](https://www.nuget.org/packages/PipelogiqSDK) | **AMQP worker runtime** (`PipelineRunner`) | `RabbitMQ.Client` | [`examples/MinimalWorker`](examples/MinimalWorker/README.md) |
| [`PipelogiqSDK.Core`](https://www.nuget.org/packages/PipelogiqSDK.Core) | Contracts, builders, API client (producer-only, no worker runtime) | None | [`docs/getting-started.md`](docs/getting-started.md) |
| [`PipelogiqSDK.Agent`](https://www.nuget.org/packages/PipelogiqSDK.Agent) | Optional AI agent handlers, LLM planners, tools, Telegram | Via `PipelogiqSDK` | [`examples/SmartExpenseAgent`](examples/SmartExpenseAgent/README.md) |
| [`PipelogiqSDK.Redis`](https://www.nuget.org/packages/PipelogiqSDK.Redis) | Optional Redis agent session & memory stores | Via `PipelogiqSDK.Agent` | [`examples/ProductionWorker`](examples/ProductionWorker/Program.cs) |
| [`PipelogiqSDK.Postgres`](https://www.nuget.org/packages/PipelogiqSDK.Postgres) | Optional PostgreSQL agent session & memory stores | Via `PipelogiqSDK.Agent` | [`examples/ProductionWorker`](examples/ProductionWorker/Program.cs) |
| [`PipelogiqSDK.Testing`](https://www.nuget.org/packages/PipelogiqSDK.Testing) | Optional offline `AgentTestHarness` & `MockLlmPlanner` | Via `PipelogiqSDK.Agent` (offline) | [`docs/ai-agent.md`](docs/ai-agent.md) |

## Installation

For a **new empty `.NET 8` console project** (`dotnet new console`), install the SDK package from NuGet.org. When using the .NET generic host (`Host.CreateApplicationBuilder` / `Host.CreateDefaultBuilder`) as in the worker examples below, also install `Microsoft.Extensions.Hosting` (it is an application host package, not an SDK runtime dependency):

```bash
# HTTP worker (no RabbitMQ dependency — recommended first run from the host):
dotnet add package PipelogiqSDK.Http --version 0.5.1
dotnet add package Microsoft.Extensions.Hosting --version 8.0.1

# AMQP (RabbitMQ) worker (requires reachable RabbitMQ — see troubleshooting below):
dotnet add package PipelogiqSDK --version 0.5.1
dotnet add package Microsoft.Extensions.Hosting --version 8.0.1

# Producer-only (creates/inspects pipelines without hosting a worker or generic host):
dotnet add package PipelogiqSDK.Core --version 0.5.1
```

> Do not substitute legacy `0.4.0-preview.1` preview packages when targeting a `v0.5.x` server. Version `0.5.0` was source-only; `0.5.1` is the stable public NuGet release.

## Quickstart

### Fastest first run from a repository checkout (HTTP worker)

The pre-configured checkout project [`examples/HttpWorker`](examples/HttpWorker/README.md) already includes `Microsoft.Extensions.Hosting` and works directly from the host against `make compose-latest-up` on `:8081` with zero RabbitMQ setup:

```bash
export PIPELOGIQ_API_URL="http://localhost:8081"
export PIPELOGIQ_API_KEY="<your-application-api-key>"
dotnet run --project examples/HttpWorker
```

To build the same worker in a **new empty console project** instead of cloning this repo, install `PipelogiqSDK.Http` `0.5.1` and `Microsoft.Extensions.Hosting` `8.0.1` as shown in [Installation](#installation) and follow [`src/Pipelogiq.Sdk.Http/README.md`](src/Pipelogiq.Sdk.Http/README.md).

### AMQP worker (`PipelogiqSDK`)

Use [`examples/MinimalWorker`](examples/MinimalWorker/README.md) (checkout project, already references `Microsoft.Extensions.Hosting`) or a new console project with `PipelogiqSDK` `0.5.1` + `Microsoft.Extensions.Hosting` `8.0.1` when your worker can reach RabbitMQ directly (either on the private `pipelogiq` Docker network with `PIPELOGIQ_API_URL=http://pipelogiq-app:8081` for `make compose-latest-up`, or from the host against `make compose-up` with `PIPELOGIQ_RABBITMQ_URL=amqp://guest:guest@localhost:5672/`):

```csharp
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PipelogiqSDK.Abstractions;
using PipelogiqSDK.Api;
using PipelogiqSDK.Configuration;
using PipelogiqSDK.Runner;
using PipelogiqSDK.StageHelper;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddPipelogiq(new PipelogiqRunnerOptions
{
    ApiKey = Environment.GetEnvironmentVariable("PIPELOGIQ_API_KEY"),
    ApiUrl = Environment.GetEnvironmentVariable("PIPELOGIQ_API_URL") ?? "http://localhost:8081",
    WorkerName = "minimal-worker",
    MaxConcurrency = 4
});
builder.Services.AddTransient<HelloStageHandler>();

using var host = builder.Build();
var runner = host.Services.GetRequiredService<PipelineRunner>();
runner.RegisterHandler<HelloStageHandler>("HelloStageHandler");

await host.StartAsync();
var lifetime = host.Services.GetRequiredService<IHostApplicationLifetime>();
await runner.StartAsync(lifetime.ApplicationStopping);
await host.StopAsync();

internal sealed record HelloInput(string Name);

internal sealed class HelloStageHandler : IStageHandler<HelloInput>
{
    public Task<IStageResult> ExecuteAsync(HelloInput input, IStageContext? context = null)
    {
        context?.AddItem("lastGreeting", $"Hello {input.Name}");
        return Task.FromResult<IStageResult>(StageResult.Success($"Hello {input.Name}"));
    }
}
```

In a separate producer, submit input to the AMQP handler registered above. Use `GreetStageHandler` instead for the HTTP checkout example.

```csharp
using PipelogiqSDK.Builders;
using PipelogiqSDK.Configuration;

var options = new PipelogiqRunnerOptions
{
    ApiKey = Environment.GetEnvironmentVariable("PIPELOGIQ_API_KEY"),
    ApiUrl = Environment.GetEnvironmentVariable("PIPELOGIQ_API_URL") ?? "http://localhost:8081"
};

using var pipeline = PipelineBuilder.Create("sample-pipeline", options)
    .WithAction("hello", "HelloStageHandler", new { Name = "world" });
await pipeline.SendAsync();
```

### Recognize success

When a worker is running and you submit a matching stage:

1. The worker logs bootstrap success (`HTTP worker bootstrapped...` or `Worker bootstrap completed` + `StageNext subscriptions active: 1/1`).
2. `GET http://localhost:8081/pipelines/{id}` (or the dashboard at `http://localhost:3300`) shows pipeline status **`Completed`** and stage status **`Completed`** with the handler's output (for example `Hello world`).

### Troubleshooting

| Symptom | Check and fix |
|---|---|
| `401` / `403` on bootstrap or submit | Pass an **application API key** in `PIPELOGIQ_API_KEY` against external API port `:8081`, not dashboard credentials or `:3300`. |
| Restore fails looking for `0.5.0` on NuGet.org | `0.5.0` was source-only; reference **`0.5.1`** from NuGet.org for all `PipelogiqSDK*` packages. |
| Pipeline stays `NotStarted` or `Pending` | Confirm the worker is running against the same application and the registered handler name matches `stageHandlerName` exactly. |
| `error CS0103: The name 'Host' does not exist` in a new console project | Install `Microsoft.Extensions.Hosting` (`dotnet add package Microsoft.Extensions.Hosting --version 8.0.1`) — the SDK does not pull in the generic host automatically. |
| AMQP worker cannot resolve `pipelogiq-rabbitmq` from the host | The server's `make compose-latest-up` registry stack keeps RabbitMQ private on the `pipelogiq` Docker network. Use `PipelogiqSDK.Http` from the host, run the AMQP worker on the `pipelogiq` Docker network (`PIPELOGIQ_API_URL=http://pipelogiq-app:8081`), or use the local dev stack (`make compose-up`) with `PIPELOGIQ_RABBITMQ_URL=amqp://guest:guest@localhost:5672/`. |
| Stage fails on `/stages/{id}/lease/acquire` | Use a server at the documented minimum `v0.5.0` with migrations applied (tested with Community `v0.5.2`). |

## Worker concurrency

`PipelogiqRunnerOptions.MaxConcurrency` limits concurrent deliveries across all
handlers in a worker, for both AMQP and HTTP. The default is **4**, matching the
Java SDK. One process can execute several independent jobs with the same handler
name; additional replicas are not required for this. Set `MaxConcurrency = 1`
for sequential execution. Configure the option before starting the worker.

This changes the previous per-queue sequential behavior. Prefer type registration
(`RegisterHandler<MyHandler>("MyHandler")`) with a transient or scoped DI lifetime:
each execution gets its own scope. Registered instances and DI singletons are
shared and must support concurrent calls, including their dependencies. Jobs may
finish out of delivery order; pipeline dependencies are still controlled by the
server. Concurrency does not run the same leased execution multiple times.

AMQP enables concurrent consumer dispatch, serializes channel acknowledgements,
and caps each consumer's prefetch at the smaller of `MaxConcurrency` and a positive
server prefetch. For four simultaneous jobs from one handler queue, the server
prefetch must also be at least four. An absent/non-positive prefetch uses the local
limit. HTTP keeps one long poll per queue and dispatches jobs through the shared
limit; it can hold one additional delivery per queue while waiting for capacity.

Both transports stop intake before draining active deliveries for
`DrainGracePeriod`. Handlers should honor their cancellation token: a handler that
ignores timeout or cancellation can continue running after its delivery has ended,
although the SDK suppresses its late result. The limit bounds active deliveries,
not abandoned user code that ignores cancellation.

## Reliable workflows

For side-effecting workflows, use `WithIdempotencyKey(...)`, classified
`StageResult` failures, an error-code retry allowlist, and the status API.
The worker runtime adds execution leases and stale-result fencing for normal
non-event stages. These mechanisms do not make external operations exactly
once: handlers must retain their own stable external idempotency key and
reconcile an unknown outcome before another command.

See [`examples/InsuranceClaimWorkflow`](examples/InsuranceClaimWorkflow/README.md)
for an end-to-end claim and cancellation example that keeps business state in
the consumer database.

## HTTP workers

A worker that cannot take a broker dependency references `PipelogiqSDK.Http`
instead of `PipelogiqSDK`. Same handlers, same `RegisterHandler`, same
`StageResult` — only the transport differs, and `RabbitMQ.Client` is not on the
dependency graph.

```csharp
services.AddPipelogiqHttpWorker(new PipelogiqRunnerOptions { ApiKey = apiKey, ApiUrl = apiUrl });

var runner = host.Services.GetRequiredService<HttpPipelineRunner>();
runner.RegisterHandler("GreetStageHandler", typeof(GreetStageHandler));
await runner.StartAsync(cts.Token);
```

The runner pulls with a long poll, acquires and renews the stage lease, reports
the result, and acks only after it was accepted. The minimum server is
`v0.5.0` with migrations. See [`examples/HttpWorker`](examples/HttpWorker/README.md).

Prefer the AMQP runner when the dependency is acceptable: a pull is a poll.

## Schedules

Register a recurring, interval or one-shot trigger. Each created run produces an ordinary pipeline. Server `v0.5.2` skips automatic ticks with `NoWorker` if the application has no live worker.

```csharp
await ScheduleBuilder
    .Create("dispatch-due-emails", options)
    .Cron("*/1 * * * *", timeZone: "Europe/Madrid")
    .WithAction<DispatchDueEmailsHandler>("dispatch", new { batchSize = 200 })
    .WithOverlapPolicy(OverlapPolicy.Skip)
    .Catchup(CatchupPolicy.None)
    .Jitter(TimeSpan.FromSeconds(15))
    .AddLabel("owner", "tiqet")
    .ApplyAsync(ct);
```

`ApplyAsync` is an idempotent upsert, so calling it on every deploy is a no-op
when nothing changed. Requires server `v0.5.0` for this SDK release.
See `docs/schedules.md`.

## Tracing

The SDK is compatible with OpenTelemetry conventions and W3C trace context.
The SDK automatically captures `traceparent` / `tracestate` from `Activity.Current` when building pipelines/events and creates a consumer `Activity` around stage handler execution (when an `ActivityListener`/OpenTelemetry pipeline is configured).
Manual `traceparent` / `tracestate` values are still respected and not overwritten.
See `docs/tracing-opentelemetry.md` for examples.

## AI Agent

In a new console project using the generic host:

```bash
dotnet add package PipelogiqSDK.Agent --version 0.5.1
dotnet add package Microsoft.Extensions.Hosting --version 8.0.1
```

The `PipelogiqSDK.Agent` package includes optional AI agent handlers that can orchestrate tool calls as pipeline stages.
The built-in planner supports Anthropic, OpenAI, and Ollama, including step-level provider/model routing for `Plan`, `Think`, `Synthesize`, and `Critic`.
See `docs/ai-agent.md` for setup, routing, confirmation flow, and security notes.

## Compatibility

- Target framework: `net8.0`
- Current release: `0.5.1`, without a prerelease suffix. The [v0.x compatibility policy](docs/compatibility.md#breaking-change-policy-v0x) applies.

Details: [server and SDK compatibility](docs/compatibility.md).

## Documentation

- [Getting started](docs/getting-started.md)
- [0.5.1 release notes](docs/releases/RELEASE_NOTES_v0.5.1.md)
- [Schedules](docs/schedules.md)
- [HTTP worker example](examples/HttpWorker/README.md)
- [Tracing and OpenTelemetry](docs/tracing-opentelemetry.md)
- [Compatibility](docs/compatibility.md)
- [Labels and context](docs/keywords-and-context.md)
- [Historical audits: English summary and Russian originals](docs/audits/README.md)
- [Audit hardening migration](docs/hardening-migration.md)
- [Verification and integration tests](docs/verification.md)
- [AI agents](docs/ai-agent.md)
- [Retrieval-augmented generation](docs/rag.md)
- [Insurance claim workflow](examples/InsuranceClaimWorkflow/README.md)
- [All examples](examples/README.md)
- [Minimal worker](examples/MinimalWorker/README.md)
- [Worker and pipeline host](examples/WorkerAndPipelineHost/README.md)
- [Release preparation and protected NuGet publishing](RELEASE.md)

## Contributing

See `CONTRIBUTING.md` for build, test, branch naming, and pull request expectations.

## License

Licensed under the **MIT License** ([LICENSE](LICENSE)).

The self-hosted [Pipelogiq server](https://github.com/pipelogiq/pipelogiq) is distributed separately under the Apache-2.0 License for the Community core, with separate commercial terms in [`LICENSE-PRO.md`](https://github.com/pipelogiq/pipelogiq/blob/main/LICENSE-PRO.md). SDK licenses and server edition terms remain distinct.
