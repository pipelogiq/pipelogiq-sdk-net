# PipelogiqSDK.Http (.NET HTTP Worker Runtime)

**Pipelogiq** coordinates multi-stage workflows, retries, leases, and schedules; **your .NET workers run the business logic.**

`PipelogiqSDK.Http` provides the **HTTP-only worker runtime** (`HttpPipelineRunner`) on top of [`PipelogiqSDK.Core`](https://www.nuget.org/packages/PipelogiqSDK.Core). It long-polls jobs, acquires/renews execution leases, and reports results over HTTP with **no `RabbitMQ.Client` on your dependency graph**.

- Use `PipelogiqSDK.Http` when you want the fastest broker-free host setup (works directly against `:8081` with the server's `make compose-latest-up` stack) or cannot open direct RabbitMQ connections.
- Prefer direct RabbitMQ consumption? Use [`PipelogiqSDK`](https://www.nuget.org/packages/PipelogiqSDK) (`PipelineRunner`) with the exact same `IStageHandler` implementations.
- Only submitting pipelines without running a worker? Use [`PipelogiqSDK.Core`](https://www.nuget.org/packages/PipelogiqSDK.Core).

## Install from NuGet (new .NET 8 console project)

In a new empty console project (`dotnet new console`), install `PipelogiqSDK.Http` plus `Microsoft.Extensions.Hosting` for the generic host used in the example below (`Microsoft.Extensions.Hosting` is an application host dependency, not a runtime dependency of the SDK):

```bash
dotnet add package PipelogiqSDK.Http --version 0.5.1
dotnet add package Microsoft.Extensions.Hosting --version 8.0.1
```

## Prerequisites and compatibility

- **.NET 8** (`net8.0`) or later
- **Pipelogiq server:** documented minimum is `v0.5.0` with database migrations applied; tested combination is Community server [`v0.5.2`](https://github.com/pipelogiq/pipelogiq/releases/tag/v0.5.2) with SDK `0.5.1` over HTTP and AMQP
- External API URL (`PIPELOGIQ_API_URL`, default `http://localhost:8081`) and an application API key (`PIPELOGIQ_API_KEY`)

Start a local server with the [server Quick Start](https://github.com/pipelogiq/pipelogiq#quick-start) or review [compatibility](https://github.com/pipelogiq/pipelogiq-sdk-net/blob/main/docs/compatibility.md).

## Minimal HTTP worker example

Replace `Program.cs` in a new `.NET 8` console project with the code below (or run the pre-configured checkout project [`examples/HttpWorker`](https://github.com/pipelogiq/pipelogiq-sdk-net/tree/main/examples/HttpWorker), which already includes the hosting package reference):

```csharp
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PipelogiqSDK.Abstractions;
using PipelogiqSDK.Configuration;
using PipelogiqSDK.Http.Api;
using PipelogiqSDK.Http.Runner;
using PipelogiqSDK.StageHelper;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddPipelogiqHttpWorker(new PipelogiqRunnerOptions
{
    ApiKey = Environment.GetEnvironmentVariable("PIPELOGIQ_API_KEY"),
    ApiUrl = Environment.GetEnvironmentVariable("PIPELOGIQ_API_URL") ?? "http://localhost:8081",
    WorkerName = "http-worker",
    MaxConcurrency = 4
});
builder.Services.AddTransient<GreetStageHandler>();

using var host = builder.Build();
var runner = host.Services.GetRequiredService<HttpPipelineRunner>();
runner.RegisterHandler<GreetStageHandler>("GreetStageHandler");

await host.StartAsync();
var lifetime = host.Services.GetRequiredService<IHostApplicationLifetime>();
await runner.StartAsync(lifetime.ApplicationStopping);
await host.StopAsync();

internal sealed record GreetInput(string Name);

internal sealed class GreetStageHandler : IStageHandler<GreetInput>
{
    public Task<IStageResult> ExecuteAsync(GreetInput input, IStageContext? context = null)
    {
        context?.AddItem("lastGreeting", $"Hello {input.Name}");
        return Task.FromResult<IStageResult>(StageResult.Success($"Hello {input.Name}"));
    }
}
```

**Expected result:** The worker bootstraps over HTTP (`POST /workers/bootstrap`), polls `GreetStageHandler`, acquires a lease, reports the result, and completes the pipeline with `Status = Completed` and output `Hello <Name>` visible in the dashboard (`http://localhost:3300`) and external API (`GET /pipelines/{id}`). Press `Ctrl+C` to drain and stop gracefully.

## Documentation and troubleshooting

- [HTTP worker runnable example](https://github.com/pipelogiq/pipelogiq-sdk-net/tree/main/examples/HttpWorker) · [Interactive .NET guide](https://pipelogiq.com/docs-next/net/getting-started/)
- [SDK repository & troubleshooting](https://github.com/pipelogiq/pipelogiq-sdk-net#readme)
- [HTTP worker protocol](https://github.com/pipelogiq/pipelogiq/blob/main/docs/http-workers.md)
- [0.5.1 release notes](https://github.com/pipelogiq/pipelogiq-sdk-net/blob/v0.5.1/docs/releases/RELEASE_NOTES_v0.5.1.md)

## License

This SDK package is licensed under the **MIT License** ([LICENSE](https://github.com/pipelogiq/pipelogiq-sdk-net/blob/main/LICENSE)). The self-hosted [Pipelogiq server](https://github.com/pipelogiq/pipelogiq) is separately licensed (Apache-2.0 Community core; see [LICENSE-PRO.md](https://github.com/pipelogiq/pipelogiq/blob/main/LICENSE-PRO.md) for commercial server terms).
