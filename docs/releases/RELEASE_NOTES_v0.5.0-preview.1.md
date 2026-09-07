# Pipelogiq .NET SDK 0.5.0-preview.1

**Released:** 2026-09-07
**Requires:** Pipelogiq server `v0.6.0-preview.1`
**Packages:** `PipelogiqSDK`, `PipelogiqSDK.Agent`, `PipelogiqSDK.Http`, `PipelogiqSDK.Core`, `PipelogiqSDK.Redis`, `PipelogiqSDK.Postgres`, `PipelogiqSDK.Testing`

```bash
dotnet add package PipelogiqSDK --version 0.5.0-preview.1
```

This release makes the packages honest about their dependencies and modernises
the HTTP client.

## Changed

### The AI agent is its own package

`PipelogiqSDK` was carrying 9,300 lines of AI-agent framework — planners for
Anthropic, OpenAI and Ollama, an OpenAPI tool loader, a Telegram channel — so
every worker dragged those clients into its dependency graph. The agent is now
**`PipelogiqSDK.Agent`**.

- `PipelogiqSDK` is the AMQP worker runtime again.
- `PipelogiqSDK.Agent` depends on `PipelogiqSDK`; `PipelogiqSDK.Redis`,
  `PipelogiqSDK.Postgres` and `PipelogiqSDK.Testing` depend on the agent package.
- **Namespaces and types are unchanged.** A consumer of the agent adds the
  package reference and recompiles; nothing in the code moves.

```bash
dotnet add package PipelogiqSDK.Agent --version 0.5.0-preview.1
```

### The HTTP client is factory-managed and pooled

`BaseApiClient` created an `HttpClient` with its own handler per instance and
never disposed it — the classic socket-exhaustion and stale-DNS pattern in
long-lived hosts.

- `AddPipelogiqCore` registers `PipelogiqApiClient` through `IHttpClientFactory`
  with a two-minute pooled connection lifetime.
- Self-constructed clients share one process-wide pooled handler and carry a
  30-second default timeout (`PipelogiqRunnerOptions.ApiTimeout`).

## Removed

- `GetRabbitMqConnectionAsync` — the server no longer exposes the endpoint; AMQP
  workers get the broker address at bootstrap.
- The legacy `apikey` request header. Only `X-API-Key` is sent.

## Upgrading

1. **Upgrade the server to `v0.6.0-preview.1` first.**
2. If you use the AI agent, add `PipelogiqSDK.Agent`:
   ```bash
   dotnet add package PipelogiqSDK.Agent --version 0.5.0-preview.1
   ```
   No source changes — the namespaces are the same.
3. A worker that only runs stage handlers needs no change beyond the version bump.

## Known limitations

The SDK does not make external side effects exactly-once. A handler must keep a
stable external idempotency key and reconcile an unknown outcome before issuing
another command.
