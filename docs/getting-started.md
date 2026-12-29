# Getting Started

This guide covers the minimal setup to run a Pipelogiq worker with the .NET SDK.

## Installation

All seven `0.5.1` packages are published on [NuGet.org](https://www.nuget.org/packages?q=PipelogiqSDK).

## Run a worker and submit a pipeline

Use a .NET 8 SDK and a running server. The documented minimum is server `v0.5.0` with migrations. The tested combination is Community `v0.5.2` and SDK `0.5.1`. The HTTP worker connects to the external API on port `8081` and needs no direct RabbitMQ connection.

For the checkout version, follow [examples/HttpWorker](../examples/HttpWorker/README.md). For a clean console project, run these commands in a new directory.

```bash
dotnet new console --framework net8.0 --name HelloWorker
cd HelloWorker
dotnet add package PipelogiqSDK.Http --version 0.5.1
dotnet add package Microsoft.Extensions.Hosting --version 8.0.1
```

Replace `Program.cs` with this worker. Hosting supplies the application lifetime and dependency injection. The handler name must match the name sent by the producer.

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
    ApiKey = Environment.GetEnvironmentVariable("PIPELOGIQ_API_KEY")
        ?? throw new InvalidOperationException("Set PIPELOGIQ_API_KEY"),
    ApiUrl = Environment.GetEnvironmentVariable("PIPELOGIQ_API_URL") ?? "http://localhost:8081",
    WorkerName = "hello-worker"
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
        context.AddItem("lastGreeting", $"Hello {input.Name}");
        return Task.FromResult<IStageResult>(StageResult.Success($"Hello {input.Name}"));
    }
}
```

Set `PIPELOGIQ_API_KEY` to a key from the same application in both terminals. Set `PIPELOGIQ_API_URL` in both if you use a remote server. In the first terminal run `dotnet run` and leave the worker running. In the second terminal submit the stage.

```bash
curl -fsS "${PIPELOGIQ_API_URL:-http://localhost:8081}/pipelines/idempotent" \
  -H "X-API-Key: ${PIPELOGIQ_API_KEY:?Set an application key}" \
  -H 'Content-Type: application/json' \
  -d '{"idempotencyKey":"hello-worker-1","name":"hello",
       "stages":[{"stageName":"greet","stageHandlerName":"GreetStageHandler",
                  "input":"{\"Name\":\"world\"}"}]}'
```

Open the returned pipeline in the dashboard. Expect `Completed`, a stage result of `Hello world` and a `lastGreeting` context item. A repeated submission with the same key and payload returns the existing pipeline. Use a fresh key for a new run.

For a producer in C#, reference `PipelogiqSDK.Core` and pass the same application settings to `PipelineBuilder.Create("hello", options).WithAction("greet", "GreetStageHandler", new { Name = "world" }).SendAsync()`. Await the returned task.

## Other installation options

- For AMQP, use `PipelogiqSDK` with `AddPipelogiq` and `PipelineRunner` as in [examples/MinimalWorker](../examples/MinimalWorker/README.md). The server's `make compose-latest-up` keeps RabbitMQ private. Attach the worker to the Docker network and set `PIPELOGIQ_API_URL=http://pipelogiq-app:8081`.
- For a local feed, run `dotnet pack PipelogiqSdk.sln -c Release -o ./artifacts/local-feed` in the SDK checkout and configure that directory as a package source. Keep a source for third-party dependencies too.

## Reporting structured errors

Use an error code so retry policies can distinguish rate limits, timeouts and upstream failures. This helper takes an HTTP client and request from your handler. Pass `context.GetCancellationToken()` to preserve cancellation when the stage stops. Use an idempotent request for any effect that can repeat.

```csharp
internal static class UpstreamCall
{
    public static async Task<IStageResult> SendAsync(
        HttpClient client, HttpRequestMessage request, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await client.SendAsync(request, cancellationToken);
            if ((int)response.StatusCode == 429)
                return StageResult.RateLimitExceeded("API rate limit exceeded");
            if (!response.IsSuccessStatusCode)
                return StageResult.UpstreamError($"Upstream returned {response.StatusCode}");

            return StageResult.Success("ok");
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return StageResult.Timeout("Request timed out");
        }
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

The rule fragment above filters retries by error code. A retry also requires remaining attempts and a retryable result. Use `StageResult.TerminalError` when automatic retry must stop. See the [server reliability contract](https://github.com/pipelogiq/pipelogiq/blob/main/docs/reliable-execution.md).
