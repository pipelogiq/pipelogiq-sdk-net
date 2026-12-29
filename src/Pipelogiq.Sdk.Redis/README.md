# PipelogiqSDK.Redis (Redis Agent Stores)

**Pipelogiq** coordinates multi-stage workflows, retries, and approvals; **your .NET workers run business and AI agent stage handlers.**

`PipelogiqSDK.Redis` provides Redis-backed implementations of `IAgentSessionStore` and `IAgentMemoryStore` (`RedisAgentSessionStore` and `RedisAgentMemoryStore`) for [`PipelogiqSDK.Agent`](https://www.nuget.org/packages/PipelogiqSDK.Agent), enabling shared agent conversation history and memory across worker replicas.

- Looking for PostgreSQL-backed agent stores instead? Use [`PipelogiqSDK.Postgres`](https://www.nuget.org/packages/PipelogiqSDK.Postgres).
- Looking for the HTTP or AMQP workflow worker without AI agents? Use [`PipelogiqSDK.Http`](https://www.nuget.org/packages/PipelogiqSDK.Http) or [`PipelogiqSDK`](https://www.nuget.org/packages/PipelogiqSDK).

## Install from NuGet

```bash
dotnet add package PipelogiqSDK.Redis --version 0.5.1
```

## Prerequisites and compatibility

- **.NET 8** (`net8.0`) or later
- **Redis** reachable via a StackExchange.Redis connection string
- Pairs with `PipelogiqSDK.Agent` `0.5.1`; documented minimum server is `v0.5.0` with migrations, tested with Community server `v0.5.2` (key format also interoperates with Java `pipelogiq-sdk-redis`)

## Usage example

Maintained runnable example: [`examples/ProductionWorker`](https://github.com/pipelogiq/pipelogiq-sdk-net/tree/main/examples/ProductionWorker).

```csharp
using PipelogiqSDK.Agent.Extensions;
using PipelogiqSDK.Redis;

var agentBuilder = services.AddPipelogiqAgent(agent =>
{
    // Configure provider, model, and tools
});

agentBuilder.UseRedisStores(
    services,
    connectionString: Environment.GetEnvironmentVariable("REDIS_CONNECTION") ?? "localhost:6379",
    sessionTtl: TimeSpan.FromHours(2),
    keyPrefix: "orders-agent");
```

**Expected result:** Agent sessions save under `<keyPrefix>:session:<sessionId>` with TTL refresh on write, and memory entries store and recall under `<keyPrefix>:memory:<sessionId>` across multiple worker instances.

## Documentation

- [AI Agent stores documentation](https://github.com/pipelogiq/pipelogiq-sdk-net/blob/main/docs/ai-agent.md)
- [ProductionWorker example](https://github.com/pipelogiq/pipelogiq-sdk-net/tree/main/examples/ProductionWorker)
- [SDK repository & compatibility](https://github.com/pipelogiq/pipelogiq-sdk-net#readme)

## License

This SDK package is licensed under the **MIT License** ([LICENSE](https://github.com/pipelogiq/pipelogiq-sdk-net/blob/main/LICENSE)). The self-hosted [Pipelogiq server](https://github.com/pipelogiq/pipelogiq) is separately licensed (Apache-2.0 Community core; see [LICENSE-PRO.md](https://github.com/pipelogiq/pipelogiq/blob/main/LICENSE-PRO.md) for commercial server terms).
