# Pipelogiq .NET SDK

![Release: v0.5.1](https://img.shields.io/badge/release-v0.5.1-blue)

Pipelogiq .NET SDK provides the .NET worker runtime and API client helpers for Pipelogiq pipelines.
This release targets **v0.5.1** and requires Pipelogiq server `v0.5.0` with its database migrations. See [compatibility](docs/compatibility.md) and [migration instructions](docs/hardening-migration.md).

## Installation

Install the release from a NuGet feed containing the `0.5.1` packages. A local feed supports the same installation without publishing to NuGet.org.

```bash
dotnet add package PipelogiqSDK --version 0.5.1
```

## Quickstart

```csharp
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PipelogiqSDK.Abstractions;
using PipelogiqSDK.Api;
using PipelogiqSDK.Configuration;
using PipelogiqSDK.Runner;
using PipelogiqSDK.StageHelper;

var host = Host.CreateDefaultBuilder(args)
    .ConfigureServices(services =>
    {
        services.AddPipelogiq(new PipelogiqRunnerOptions
        {
            ApiKey = Environment.GetEnvironmentVariable("PIPELOGIQ_API_KEY"),
            ApiUrl = Environment.GetEnvironmentVariable("PIPELOGIQ_API_URL") ?? "http://localhost:8081",
            WorkerName = "minimal-worker",
            MaxConcurrency = 4
        });

        services.AddTransient<HelloStageHandler>();
    })
    .Build();

var runner = host.Services.GetRequiredService<PipelineRunner>();
runner.RegisterHandler<HelloStageHandler>("HelloStageHandler");
await runner.StartAsync(CancellationToken.None);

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

For handlers without input (`IStageHandler`), `PipelineBuilder.WithAction(...)` can be called without an input payload:

```csharp
var options = new PipelogiqRunnerOptions
{
    ApiKey = Environment.GetEnvironmentVariable("PIPELOGIQ_API_KEY"),
    ApiUrl = Environment.GetEnvironmentVariable("PIPELOGIQ_API_URL") ?? "http://localhost:8081"
};

await PipelineBuilder.Create("sample-pipeline", options)
    .WithAction("receipt", "ReceiptHandler")
    .SendAsync();
```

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
the result, and acks only after it was accepted. Requires server
`v0.5.0` for this SDK release. See [`examples/HttpWorker`](examples/HttpWorker/README.md).

Prefer the AMQP runner when the dependency is acceptable: a pull is a poll.

## Schedules

Register a recurring, interval, or one-shot trigger; every firing creates an
ordinary pipeline that your existing handlers serve unchanged.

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

```bash
dotnet add package PipelogiqSDK.Agent --version 0.5.1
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

Licensed under the MIT License. See `LICENSE`.
