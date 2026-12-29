# PipelogiqSDK.Agent (.NET AI Agent Orchestration)

**Pipelogiq** coordinates multi-stage workflows, retries, approvals, and state; **your .NET workers run business and AI agent stage handlers.**

`PipelogiqSDK.Agent` adds optional AI agent orchestration on top of [`PipelogiqSDK`](https://www.nuget.org/packages/PipelogiqSDK): plan-and-execute and ReAct loops, Anthropic/OpenAI/Ollama planners, step-level provider/model routing, OpenAPI tool import, mutation confirmation gates, and a Telegram notification channel.

- For **multi-instance durable agent history and memory**, add [`PipelogiqSDK.Redis`](https://www.nuget.org/packages/PipelogiqSDK.Redis) or [`PipelogiqSDK.Postgres`](https://www.nuget.org/packages/PipelogiqSDK.Postgres).
- For **offline deterministic unit tests** with synthetic data and no live LLM or server, add [`PipelogiqSDK.Testing`](https://www.nuget.org/packages/PipelogiqSDK.Testing).
- Note: `PipelogiqSDK.Agent` depends on `PipelogiqSDK` (AMQP worker runtime), so RabbitMQ must be reachable from the worker (for example on the private `pipelogiq` Docker network with `make compose-latest-up`, or via local `make compose-up`).

## Install from NuGet (new .NET 8 console project)

In a new empty console project (`dotnet new console`), install `PipelogiqSDK.Agent` plus `Microsoft.Extensions.Hosting` for the generic host used in the example below (`Microsoft.Extensions.Hosting` is an application host dependency, not a runtime dependency of the SDK):

```bash
dotnet add package PipelogiqSDK.Agent --version 0.5.1
dotnet add package Microsoft.Extensions.Hosting --version 8.0.1
```

## Prerequisites and compatibility

- **.NET 8** (`net8.0`) or later
- **Pipelogiq server:** documented minimum is `v0.5.0` with database migrations applied; tested combination is Community server [`v0.5.2`](https://github.com/pipelogiq/pipelogiq/releases/tag/v0.5.2) with SDK `0.5.1`
- Reachable external API URL (`PIPELOGIQ_API_URL`), application API key (`PIPELOGIQ_API_KEY`), reachable RabbitMQ broker, and a local Ollama endpoint (or Anthropic/OpenAI credentials in environment variables)

## Minimal agent worker setup

Replace `Program.cs` in a new `.NET 8` console project with the code below (uses a local Ollama configuration by default so no cloud API key is embedded; for offline deterministic testing with synthetic data and mocked planners, use [`PipelogiqSDK.Testing`](https://www.nuget.org/packages/PipelogiqSDK.Testing)). Pre-configured checkout examples: [`examples/SmartExpenseAgent`](https://github.com/pipelogiq/pipelogiq-sdk-net/tree/main/examples/SmartExpenseAgent) and [`examples/ProductionWorker`](https://github.com/pipelogiq/pipelogiq-sdk-net/tree/main/examples/ProductionWorker).

```csharp
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PipelogiqSDK.Agent.Configuration;
using PipelogiqSDK.Agent.Extensions;
using PipelogiqSDK.Api;
using PipelogiqSDK.Configuration;
using PipelogiqSDK.Runner;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddPipelogiq(new PipelogiqRunnerOptions
{
    ApiKey = Environment.GetEnvironmentVariable("PIPELOGIQ_API_KEY"),
    ApiUrl = Environment.GetEnvironmentVariable("PIPELOGIQ_API_URL") ?? "http://localhost:8081",
    WorkerName = "agent-worker"
});

builder.Services.AddPipelogiqAgent(agent =>
{
    agent.LlmProvider = AgentLlmProvider.Ollama;
    agent.LlmApiBaseUrl = Environment.GetEnvironmentVariable("OLLAMA_URL") ?? "http://localhost:11434";
    agent.LlmModel = Environment.GetEnvironmentVariable("OLLAMA_MODEL") ?? "llama3.2";
    agent.UseReActMode = true;
    agent.RequireConfirmationForMutations = true;
});

using var host = builder.Build();
var runner = host.Services.GetRequiredService<PipelineRunner>();
runner.RegisterAgentHandlers();

await host.StartAsync();
var lifetime = host.Services.GetRequiredService<IHostApplicationLifetime>();
await runner.StartAsync(lifetime.ApplicationStopping);
await host.StopAsync();
```

**Expected result:** The worker builds cleanly, registers the six agent stage handlers (`AgentOrchestratorHandler`, `AgentThinkHandler`, `AgentToolHandler`, `AgentConfirmationHandler`, `AgentCriticHandler`, `AgentResponderHandler`), appends tool/confirmation stages dynamically per request, and stores the final response in pipeline context (`agent:finalResponse`). Press `Ctrl+C` to drain and stop gracefully.

## Documentation

- [AI Agent guide](https://github.com/pipelogiq/pipelogiq-sdk-net/blob/main/docs/ai-agent.md) · [RAG guide](https://github.com/pipelogiq/pipelogiq-sdk-net/blob/main/docs/rag.md)
- [SDK repository & troubleshooting](https://github.com/pipelogiq/pipelogiq-sdk-net#readme)
- [0.5.1 release notes](https://github.com/pipelogiq/pipelogiq-sdk-net/blob/v0.5.1/docs/releases/RELEASE_NOTES_v0.5.1.md)

## License

This SDK package is licensed under the **MIT License** ([LICENSE](https://github.com/pipelogiq/pipelogiq-sdk-net/blob/main/LICENSE)). The self-hosted [Pipelogiq server](https://github.com/pipelogiq/pipelogiq) is separately licensed (Apache-2.0 Community core; see [LICENSE-PRO.md](https://github.com/pipelogiq/pipelogiq/blob/main/LICENSE-PRO.md) for commercial server terms).
