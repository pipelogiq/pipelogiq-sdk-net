# PipelogiqSDK.Core (.NET Core Client and Contracts)

**Pipelogiq** coordinates multi-stage workflows, retries, leases, and schedules; **your .NET applications define contracts, submit pipelines, and run stage business logic.**

`PipelogiqSDK.Core` is the **transport-agnostic core** of the Pipelogiq .NET SDK. It contains stage handler interfaces (`IStageHandler`, `IStageContext`, `StageResult`), `PipelineBuilder`, `ScheduleBuilder`, and `PipelogiqApiClient` — with **no `RabbitMQ.Client` and no worker runtime**.

- Reference `PipelogiqSDK.Core` directly in web APIs or services that **create and inspect pipelines without running a worker**.
- To run a worker with **HTTP only** (no broker dependency), use [`PipelogiqSDK.Http`](https://www.nuget.org/packages/PipelogiqSDK.Http).
- To run a worker over **AMQP (RabbitMQ)**, use [`PipelogiqSDK`](https://www.nuget.org/packages/PipelogiqSDK).

## Install from NuGet

```bash
dotnet add package PipelogiqSDK.Core --version 0.5.1
```

## Prerequisites and compatibility

- **.NET 8** (`net8.0`) or later
- **Pipelogiq server:** documented minimum is `v0.5.0` with database migrations applied; tested combination is Community server [`v0.5.2`](https://github.com/pipelogiq/pipelogiq/releases/tag/v0.5.2) with SDK `0.5.1`
- External API URL (`PIPELOGIQ_API_URL`, default `http://localhost:8081`) and an application API key (`PIPELOGIQ_API_KEY`)

Start a local server with the [server Quick Start](https://github.com/pipelogiq/pipelogiq#quick-start) or review [compatibility](https://github.com/pipelogiq/pipelogiq-sdk-net/blob/main/docs/compatibility.md).

## Producer-only example (submit and inspect a pipeline)

```csharp
using PipelogiqSDK.Api;
using PipelogiqSDK.Builders;
using PipelogiqSDK.Configuration;

var options = new PipelogiqRunnerOptions
{
    ApiKey = Environment.GetEnvironmentVariable("PIPELOGIQ_API_KEY"),
    ApiUrl = Environment.GetEnvironmentVariable("PIPELOGIQ_API_URL") ?? "http://localhost:8081"
};

using var pipeline = PipelineBuilder.Create("order-pipeline", options)
    .WithIdempotencyKey("order-42")
    .AddLabel("source", "api")
    .WithAction("greet", "GreetStageHandler", new { Name = "world" });

var created = await pipeline.SendAsync();

using var client = new PipelogiqApiClient(options);
var current = await client.GetPipelineAsync(created.Id);
Console.WriteLine($"Pipeline {current.Id}: {current.Status}");
```

**Expected result:** `SendAsync()` returns a persisted pipeline ID and `GetPipelineAsync(...)` returns its current status (`NotStarted` until a worker registered for `GreetStageHandler` picks it up, then `Completed`).

## Documentation and examples

- [SDK repository & troubleshooting](https://github.com/pipelogiq/pipelogiq-sdk-net#readme)
- [HTTP worker example](https://github.com/pipelogiq/pipelogiq-sdk-net/tree/main/examples/HttpWorker) · [AMQP worker example](https://github.com/pipelogiq/pipelogiq-sdk-net/tree/main/examples/MinimalWorker)
- [Getting started guide](https://github.com/pipelogiq/pipelogiq-sdk-net/blob/main/docs/getting-started.md) · [Schedules](https://github.com/pipelogiq/pipelogiq-sdk-net/blob/main/docs/schedules.md)
- [0.5.1 release notes](https://github.com/pipelogiq/pipelogiq-sdk-net/blob/v0.5.1/docs/releases/RELEASE_NOTES_v0.5.1.md)

## License

This SDK package is licensed under the **MIT License** ([LICENSE](https://github.com/pipelogiq/pipelogiq-sdk-net/blob/main/LICENSE)). The self-hosted [Pipelogiq server](https://github.com/pipelogiq/pipelogiq) is separately licensed (Apache-2.0 Community core; see [LICENSE-PRO.md](https://github.com/pipelogiq/pipelogiq/blob/main/LICENSE-PRO.md) for commercial server terms).
