# Getting Started

This guide covers the minimal setup to run a Pipelogiq worker with the .NET SDK.

## Installation

All seven `0.5.1` packages are published on [NuGet.org](https://www.nuget.org/packages?q=PipelogiqSDK).

For a **new empty `.NET 8` console project** (`dotnet new console`) using the generic host (`Host.CreateApplicationBuilder` / `Host.CreateDefaultBuilder`), install both the SDK package and `Microsoft.Extensions.Hosting` (an application host dependency, not pulled in by the SDK):

```bash
# HTTP worker (no RabbitMQ client dependency — recommended first run from the host):
dotnet add package PipelogiqSDK.Http --version 0.5.1
dotnet add package Microsoft.Extensions.Hosting --version 8.0.1

# AMQP (RabbitMQ) worker (requires reachable RabbitMQ — see note below):
dotnet add package PipelogiqSDK --version 0.5.1
dotnet add package Microsoft.Extensions.Hosting --version 8.0.1
```

If you are running the pre-configured checkout projects (`examples/HttpWorker` or `examples/MinimalWorker`) inside a clone of this repository, those `.csproj` files already include `Microsoft.Extensions.Hosting`.

> **Server compatibility:** documented minimum is Pipelogiq server `v0.5.0` with migrations; tested combination is Community server `v0.5.2` with SDK `0.5.1`. Note that the server's pre-built `make compose-latest-up` registry stack keeps RabbitMQ private on the `pipelogiq` Docker network — host workers should start with `PipelogiqSDK.Http`, or run AMQP workers attached to the `pipelogiq` network (`PIPELOGIQ_API_URL=http://pipelogiq-app:8081`).

For an offline or custom feed, pack the solution with `dotnet pack PipelogiqSdk.sln -c Release` and point `NuGet.Config` to that local directory.

## Basic pipeline example

```csharp
using PipelogiqSDK.Builders;
using PipelogiqSDK.Configuration;

var options = new PipelogiqRunnerOptions
{
    ApiKey = Environment.GetEnvironmentVariable("PIPELOGIQ_API_KEY"),
    ApiUrl = Environment.GetEnvironmentVariable("PIPELOGIQ_API_URL") ?? "http://localhost:8081"
};

await PipelineBuilder.Create("sample-pipeline", options)
    .WithAction("hello", "HelloStageHandler", new { Name = "world" })
    .WithAction("receipt", "ReceiptHandler")
    .SendAsync();
```

`WithAction(...)` accepts an optional `input` argument. Omit it for handlers that do not require input payloads (`IStageHandler`).

## Register a stage handler

```csharp
using PipelogiqSDK.Abstractions;
using PipelogiqSDK.StageHelper;

public sealed record HelloInput(string Name);

public sealed class HelloStageHandler : IStageHandler<HelloInput>
{
    public Task<IStageResult> ExecuteAsync(HelloInput input, IStageContext? context = null)
    {
        context.AddItem("lastGreeting", $"Hello {input.Name}");
        return Task.FromResult<IStageResult>(StageResult.Success($"Hello {input.Name}"));
    }
}
```

## Run worker

Requires `Microsoft.Extensions.Hosting` (`8.0.1`) in a new console project (already referenced in `examples/MinimalWorker`). For a broker-free HTTP worker from the host against `make compose-latest-up`, use `PipelogiqSDK.Http` (`AddPipelogiqHttpWorker` + `HttpPipelineRunner`) as in `examples/HttpWorker`:

```csharp
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PipelogiqSDK.Api;
using PipelogiqSDK.Configuration;
using PipelogiqSDK.Runner;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddPipelogiq(new PipelogiqRunnerOptions
{
    ApiKey = Environment.GetEnvironmentVariable("PIPELOGIQ_API_KEY"),
    ApiUrl = Environment.GetEnvironmentVariable("PIPELOGIQ_API_URL") ?? "http://localhost:8081",
    WorkerName = "minimal-worker"
});
builder.Services.AddTransient<HelloStageHandler>();

using var host = builder.Build();
var runner = host.Services.GetRequiredService<PipelineRunner>();
runner.RegisterHandler<HelloStageHandler>("HelloStageHandler");

await host.StartAsync();
var lifetime = host.Services.GetRequiredService<IHostApplicationLifetime>();
await runner.StartAsync(lifetime.ApplicationStopping);
await host.StopAsync();
```

A pre-configured runnable version of this AMQP setup is available in `examples/MinimalWorker` (and the HTTP equivalent in `examples/HttpWorker`).

## Reporting structured errors

When a stage fails, return a result with an `ErrorCode` so that server-side retry policies can decide whether to retry based on the specific failure kind:

```csharp
public Task<IStageResult> ExecuteAsync(MyInput input, IStageContext? context = null)
{
    try
    {
        var response = await _httpClient.PostAsync(...);

        if ((int)response.StatusCode == 429)
            return Task.FromResult<IStageResult>(
                StageResult.RateLimitExceeded("API rate limit exceeded"));

        if (!response.IsSuccessStatusCode)
            return Task.FromResult<IStageResult>(
                StageResult.UpstreamError($"Upstream returned {response.StatusCode}"));

        return Task.FromResult<IStageResult>(StageResult.Success("ok"));
    }
    catch (TaskCanceledException)
    {
        return Task.FromResult<IStageResult>(StageResult.Timeout("Request timed out"));
    }
}
```

Built-in factory helpers and their error codes:

| Helper | `ErrorCode` |
|--------|-------------|
| `StageResult.RateLimitExceeded(msg)` | `RATE_LIMIT_EXCEEDED` |
| `StageResult.Timeout(msg)` | `TIMEOUT` |
| `StageResult.UpstreamError(msg)` | `UPSTREAM_ERROR` |
| `StageResult.Error(msg, code)` | any string you define |

On the server side, configure a retry policy with `retryOn.errorCodes` to target specific codes:

```json
{
  "type": "retry",
  "rule": {
    "maxAttempts": 5,
    "backoff": "exponential",
    "baseDelayMs": 1000,
    "maxDelayMs": 60000,
    "jitter": true,
    "retryOn": {
      "errorCodes": ["RATE_LIMIT_EXCEEDED", "TIMEOUT"]
    }
  }
}
```

Stages that fail with an error code not in the list (e.g. a validation error) are marked `Failed` immediately without retrying.
