using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PipelogiqSDK.Abstractions;
using PipelogiqSDK.Configuration;
using PipelogiqSDK.Http.Api;
using PipelogiqSDK.Http.Runner;
using PipelogiqSDK.StageHelper;

// A worker that speaks only HTTP. Note what is NOT here: no broker connection
// string, no RabbitMQ.Client, nothing to open a port to. The only thing this
// process needs to reach is the external API on :8081.
//
// The handler below is an ordinary IStageHandler — the same type the AMQP runner
// executes. Only the transport differs.

var apiKey = Environment.GetEnvironmentVariable("PIPELOGIQ_API_KEY");
if (string.IsNullOrWhiteSpace(apiKey))
    throw new InvalidOperationException("Set PIPELOGIQ_API_KEY before running this example.");

var apiUrl = Environment.GetEnvironmentVariable("PIPELOGIQ_API_URL") ?? "http://localhost:8081";

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, eventArgs) =>
{
    // Stop cooperatively: the runner gives any job it has not finished back to
    // the queue rather than dropping it.
    eventArgs.Cancel = true;
    cts.Cancel();
};

var host = Host.CreateDefaultBuilder(args)
    .ConfigureServices(services =>
    {
        services.AddPipelogiqHttpWorker(new PipelogiqRunnerOptions
        {
            ApiKey = apiKey,
            ApiUrl = apiUrl,
            WorkerName = "http-worker-example"
        });

        services.AddTransient<GreetStageHandler>();
    })
    .Build();

var runner = host.Services.GetRequiredService<HttpPipelineRunner>();

// The same RegisterHandler surface as the AMQP runner. The type overload lets
// the runner resolve a fresh handler per stage from the DI container, which is
// what a handler with scoped dependencies needs.
runner.RegisterHandler("GreetStageHandler", typeof(GreetStageHandler));

Console.WriteLine($"HTTP worker polling {apiUrl}. Press Ctrl+C to stop.");
await runner.StartAsync(cts.Token);

internal sealed record GreetInput(string Name);

internal sealed class GreetStageHandler : IStageHandler<GreetInput>
{
    public Task<IStageResult> ExecuteAsync(GreetInput input, IStageContext? context = null)
    {
        // Pass context.GetCancellationToken() into any real HTTP or database call:
        // cancellation is cooperative, and the runner cancels this token when the
        // stage times out or its lease is lost.
        context.AddItem("lastGreeting", $"Hello {input.Name}");
        return Task.FromResult<IStageResult>(StageResult.Success($"Hello {input.Name}"));
    }
}
