# PipelogiqSDK.Postgres (PostgreSQL Agent Stores)

**Pipelogiq** coordinates multi-stage workflows, retries, and approvals; **your .NET workers run business and AI agent stage handlers.**

`PipelogiqSDK.Postgres` provides durable PostgreSQL implementations of `IAgentSessionStore` and `IAgentMemoryStore` (`PostgresAgentSessionStore` and `PostgresAgentMemoryStore`) for [`PipelogiqSDK.Agent`](https://www.nuget.org/packages/PipelogiqSDK.Agent), enabling shared agent conversation history and memory across worker replicas and restarts.

- Looking for Redis-backed agent stores instead? Use [`PipelogiqSDK.Redis`](https://www.nuget.org/packages/PipelogiqSDK.Redis).
- Looking for the HTTP or AMQP workflow worker without AI agents? Use [`PipelogiqSDK.Http`](https://www.nuget.org/packages/PipelogiqSDK.Http) or [`PipelogiqSDK`](https://www.nuget.org/packages/PipelogiqSDK).

## Install from NuGet

```bash
dotnet add package PipelogiqSDK.Postgres --version 0.5.1
```

## Prerequisites and compatibility

- **.NET 8** (`net8.0`) or later
- **PostgreSQL** reachable via an Npgsql connection string
- Pairs with `PipelogiqSDK.Agent` `0.5.1`; documented minimum server is `v0.5.0` with migrations, tested with Community server `v0.5.2` (storage schema also interoperates with Java `pipelogiq-sdk-postgres`)

## Usage example

Maintained runnable example: [`examples/ProductionWorker`](https://github.com/pipelogiq/pipelogiq-sdk-net/tree/main/examples/ProductionWorker).

```csharp
using PipelogiqSDK.Agent.Extensions;
using PipelogiqSDK.Postgres;

var agentBuilder = services.AddPipelogiqAgent(agent =>
{
    // Configure provider, model, and tools
});

agentBuilder.UsePostgresStores(
    services,
    connectionString: Environment.GetEnvironmentVariable("POSTGRES_CONNECTION")!,
    sessionTtl: TimeSpan.FromHours(2),
    keyPrefix: "orders-agent");
```

Or initialize the schema explicitly at startup:

```csharp
var sessions = new PostgresAgentSessionStore(connectionString, TimeSpan.FromHours(2), keyPrefix: "orders-agent");
var memory = new PostgresAgentMemoryStore(connectionString, keyPrefix: "orders-agent");
await sessions.EnsureSchemaAsync();
await memory.EnsureSchemaAsync();
```

**Expected result:** `EnsureSchemaAsync()` creates the store tables idempotently, and subsequent `SaveAsync`/`LoadAsync` and `StoreAsync`/`RecallAsync` calls persist conversation turns and memory entries in PostgreSQL across worker restarts.

## Documentation

- [AI Agent stores documentation](https://github.com/pipelogiq/pipelogiq-sdk-net/blob/main/docs/ai-agent.md)
- [ProductionWorker example](https://github.com/pipelogiq/pipelogiq-sdk-net/tree/main/examples/ProductionWorker)
- [SDK repository & compatibility](https://github.com/pipelogiq/pipelogiq-sdk-net#readme)

## License

This SDK package is licensed under the **MIT License** ([LICENSE](https://github.com/pipelogiq/pipelogiq-sdk-net/blob/main/LICENSE)). The self-hosted [Pipelogiq server](https://github.com/pipelogiq/pipelogiq) is separately licensed (Apache-2.0 Community core; see [LICENSE-PRO.md](https://github.com/pipelogiq/pipelogiq/blob/main/LICENSE-PRO.md) for commercial server terms).
