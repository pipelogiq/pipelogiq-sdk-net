# PipelogiqSDK.Testing (Deterministic Agent Testing)

**Pipelogiq** coordinates multi-stage workflows, retries, and approvals; **your .NET workers run business and AI agent stage handlers.**

`PipelogiqSDK.Testing` provides `AgentTestHarness`, `AgentTestScenario`, and `MockLlmPlanner` for unit-testing [`PipelogiqSDK.Agent`](https://www.nuget.org/packages/PipelogiqSDK.Agent) workflows through real production agent handlers — **with no LLM provider account and no running Pipelogiq server required**.

- Looking for the HTTP or AMQP worker runtime? Use [`PipelogiqSDK.Http`](https://www.nuget.org/packages/PipelogiqSDK.Http) or [`PipelogiqSDK`](https://www.nuget.org/packages/PipelogiqSDK).

## Install from NuGet

Add to your **test project**:

```bash
dotnet add package PipelogiqSDK.Testing --version 0.5.1
```

## Prerequisites and compatibility

- **.NET 8** (`net8.0`) or later
- Runs **offline** — no Pipelogiq server, broker, or paid LLM credentials needed
- Pairs with `PipelogiqSDK.Agent` `0.5.1`

## Offline deterministic test example

```csharp
using PipelogiqSDK.Abstractions;
using PipelogiqSDK.Agent.Models;
using PipelogiqSDK.Agent.Services;
using PipelogiqSDK.Testing;

var tool = new AgentToolDefinition
{
    Name = "checkStatus",
    Description = "Check service health",
    HttpMethod = "GET"
};

var result = await AgentTestHarness.Create(o =>
    {
        o.UseReActMode = true;
        o.RequireConfirmationForMutations = false;
    })
    .WithNativeTool(tool, new StatusTool())
    .WithScenario(s => s
        .ThenCallTool("checkStatus")
        .ThenFinishWith("Service is healthy."))
    .RunAsync("Check status");

// Assert: result.IsSuccess == true and result.FinalResponse == "Service is healthy."

internal sealed class StatusTool : IAgentToolHandler
{
    public Task<AgentToolOutput> ExecuteAsync(
        IReadOnlyDictionary<string, object?> parameters,
        IStageContext? context,
        CancellationToken ct = default)
        => Task.FromResult(AgentToolOutput.Success("{\"status\":\"ok\"}"));
}
```

**Expected result:** `result.IsSuccess` is `true`, `result.FinalResponse` equals `"Service is healthy."`, and all scripted tool calls execute through the real agent handlers without external network calls.

## Documentation

- [AI Agent testing documentation](https://github.com/pipelogiq/pipelogiq-sdk-net/blob/main/docs/ai-agent.md)
- [Verification and integration tests](https://github.com/pipelogiq/pipelogiq-sdk-net/blob/main/docs/verification.md)
- [SDK repository](https://github.com/pipelogiq/pipelogiq-sdk-net#readme)

## License

This SDK package is licensed under the **MIT License** ([LICENSE](https://github.com/pipelogiq/pipelogiq-sdk-net/blob/main/LICENSE)). The self-hosted [Pipelogiq server](https://github.com/pipelogiq/pipelogiq) is separately licensed (Apache-2.0 Community core; see [LICENSE-PRO.md](https://github.com/pipelogiq/pipelogiq/blob/main/LICENSE-PRO.md) for commercial server terms).
