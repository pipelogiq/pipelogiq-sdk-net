# Pipelogiq .NET SDK

![Status: Preview v0.5.0-preview.1](https://img.shields.io/badge/status-Preview%20v0.5.0--preview.1-orange)

Pipelogiq .NET SDK provides the .NET worker runtime and API client helpers for Pipelogiq pipelines.
This release targets **v0.5.0-preview.1** and pairs with Pipelogiq server `v0.6.0-preview.1`.
APIs may change while the SDK is still stabilizing.

## Installation

Packages are published on NuGet.org.

```bash
dotnet add package PipelogiqSDK --prerelease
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
            WorkerName = "minimal-worker"
        });

        services.AddTransient<HelloStageHandler>();
    })
    .Build();

var runner = host.Services.GetRequiredService<PipelineRunner>();
var helloStageHandler = host.Services.GetRequiredService<HelloStageHandler>();

runner.RegisterHandler("HelloStageHandler", helloStageHandler);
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
`v0.4.1-preview.1` or later. See [`examples/HttpWorker`](examples/HttpWorker/README.md).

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
    .AddKeyword("owner", "tiqet")
    .ApplyAsync(ct);
```

`ApplyAsync` is an idempotent upsert, so calling it on every deploy is a no-op
when nothing changed. Requires server `v0.5.0-preview.1` or later.
See `docs/schedules.md`.

## Tracing

The SDK is compatible with OpenTelemetry conventions and W3C trace context.
The SDK automatically captures `traceparent` / `tracestate` from `Activity.Current` when building pipelines/events and creates a consumer `Activity` around stage handler execution (when an `ActivityListener`/OpenTelemetry pipeline is configured).
Manual `traceparent` / `tracestate` values are still respected and not overwritten.
See `docs/tracing-opentelemetry.md` for examples.

## AI Agent (Preview)

```bash
dotnet add package PipelogiqSDK.Agent --prerelease
```

The `PipelogiqSDK.Agent` package includes optional AI agent handlers that can orchestrate tool calls as pipeline stages.
The built-in planner supports Anthropic, OpenAI, and Ollama, including step-level provider/model routing for `Plan`, `Think`, `Synthesize`, and `Critic`.
See `docs/ai-agent.md` for setup, routing, confirmation flow, and security notes.

## Compatibility

- Target framework: `net8.0`
- Current maturity level: `v0.x preview` (breaking changes are possible)

Details: `docs/compatibility.md`

## Documentation

- `docs/getting-started.md`
- `docs/schedules.md`
- `examples/HttpWorker/README.md`
- `docs/tracing-opentelemetry.md`
- `docs/compatibility.md`
- `docs/ai-agent.md`
- `docs/rag.md`
- `examples/InsuranceClaimWorkflow/README.md`
- `examples/README.md`
- `examples/MinimalWorker/README.md`
- `examples/WorkerAndPipelineHost/README.md`

## Contributing

See `CONTRIBUTING.md` for build, test, branch naming, and pull request expectations.

## License

Licensed under the MIT License. See `LICENSE`.
