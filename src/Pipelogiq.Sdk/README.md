# PipelogiqSDK (.NET AMQP Worker Runtime)

**Pipelogiq** is a self-hosted workflow execution control plane: it coordinates multi-stage workflows, persists state, manages retries, leases, and schedules, and shows every run in a dashboard. **Your .NET workers run the business logic.**

`PipelogiqSDK` provides the **AMQP (RabbitMQ) worker runtime** (`PipelineRunner`) on top of [`PipelogiqSDK.Core`](https://www.nuget.org/packages/PipelogiqSDK.Core). It adds `RabbitMQ.Client` to your dependency graph.

- Need a worker with **no broker dependency** (recommended first run from the host against `make compose-latest-up`)? Use [`PipelogiqSDK.Http`](https://www.nuget.org/packages/PipelogiqSDK.Http) instead (`HttpPipelineRunner`, identical `IStageHandler` contracts).
- Only submitting pipelines without running a worker? Use [`PipelogiqSDK.Core`](https://www.nuget.org/packages/PipelogiqSDK.Core).

## Install from NuGet (new .NET 8 console project)

In a new empty console project (`dotnet new console`), install `PipelogiqSDK` plus `Microsoft.Extensions.Hosting` for the generic host used in the example below (`Microsoft.Extensions.Hosting` is an application host dependency, not a runtime dependency of the SDK):

```bash
dotnet add package PipelogiqSDK --version 0.5.1
dotnet add package Microsoft.Extensions.Hosting --version 8.0.1
```

## Prerequisites and compatibility

- **.NET 8** (`net8.0`) or later
- **Pipelogiq server:** documented minimum is `v0.5.0` with database migrations applied; tested combination is Community server [`v0.5.2`](https://github.com/pipelogiq/pipelogiq/releases/tag/v0.5.2) with SDK `0.5.1` over HTTP and AMQP
- Reachable external API URL (`PIPELOGIQ_API_URL`, default `http://localhost:8081`), an application API key (`PIPELOGIQ_API_KEY`), and a reachable RabbitMQ broker returned by `/workers/bootstrap` (or overridden via `PIPELOGIQ_RABBITMQ_URL`)
- **Docker Compose note:** the server's pre-built registry stack (`make compose-latest-up`) keeps RabbitMQ private on the `pipelogiq` Docker network. Run AMQP workers on that Docker network (`PIPELOGIQ_API_URL=http://pipelogiq-app:8081`), use the local source-build dev stack (`make compose-up`) with `PIPELOGIQ_RABBITMQ_URL=amqp://guest:guest@localhost:5672/`, or use `PipelogiqSDK.Http` from the host.

Start a local server with the [server Quick Start](https://github.com/pipelogiq/pipelogiq#quick-start) or review the [compatibility matrix](https://github.com/pipelogiq/pipelogiq-sdk-net/blob/main/docs/compatibility.md).

## Minimal AMQP worker example

Replace `Program.cs` in a new `.NET 8` console project with the code below (or run the pre-configured checkout project [`examples/MinimalWorker`](https://github.com/pipelogiq/pipelogiq-sdk-net/tree/main/examples/MinimalWorker), which already includes the hosting package reference):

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

**Expected result:** The worker bootstraps against `/workers/bootstrap`, subscribes to its RabbitMQ stage queue, executes submitted `HelloStageHandler` stages, and transitions the pipeline to `Completed` with output `Hello <Name>` visible in the dashboard (`http://localhost:3300`) and external API (`GET /pipelines/{id}`). Press `Ctrl+C` to drain and stop gracefully.

## Documentation and troubleshooting

- [SDK repository & troubleshooting](https://github.com/pipelogiq/pipelogiq-sdk-net#readme)
- [Getting started guide](https://github.com/pipelogiq/pipelogiq-sdk-net/blob/main/docs/getting-started.md) · [Interactive .NET guide](https://pipelogiq.com/docs-next/net/getting-started/)
- [0.5.1 release notes](https://github.com/pipelogiq/pipelogiq-sdk-net/blob/v0.5.1/docs/releases/RELEASE_NOTES_v0.5.1.md) · [Compatibility](https://github.com/pipelogiq/pipelogiq-sdk-net/blob/main/docs/compatibility.md)
- [All .NET examples](https://github.com/pipelogiq/pipelogiq-sdk-net/tree/main/examples)

## License

This SDK package is licensed under the **MIT License** ([LICENSE](https://github.com/pipelogiq/pipelogiq-sdk-net/blob/main/LICENSE)). The self-hosted [Pipelogiq server](https://github.com/pipelogiq/pipelogiq) is separately licensed (Apache-2.0 Community core; see [LICENSE-PRO.md](https://github.com/pipelogiq/pipelogiq/blob/main/LICENSE-PRO.md) for commercial server terms).
