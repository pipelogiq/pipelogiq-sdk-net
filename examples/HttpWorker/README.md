# HTTP worker

A worker that speaks only HTTP to the Pipelogiq external API. It never opens a
broker connection, and `RabbitMQ.Client` is not on its dependency graph.

Use it when a process cannot take a broker dependency — a policy rule, a
constrained runtime, a network boundary that only allows outbound HTTPS.

## What is different from `MinimalWorker`

Only three lines:

| `MinimalWorker` (AMQP) | This example (HTTP) |
|---|---|
| references `PipelogiqSDK` | references `PipelogiqSDK.Http` |
| `services.AddPipelogiq(...)` | `services.AddPipelogiqHttpWorker(...)` |
| `PipelineRunner` | `HttpPipelineRunner` |

The handler, `RegisterHandler`, `StageResult`, `IStageContext`, retries, leases,
timeouts, and trace propagation are identical. A handler moves between the two
runners unchanged.

Both runners support `PipelogiqRunnerOptions.MaxConcurrency` (default: 4), shared
across all handler queues. Several jobs for the same handler can run in one worker
process. Use type registration with transient/scoped handlers for an independent
DI scope per execution, or make shared instances safe for concurrent calls. Set
the limit to 1 when sequential execution is required. See [worker concurrency](../../README.md#worker-concurrency).

## Running it

Start the stack in the server repository, then:

```bash
export PIPELOGIQ_API_KEY="<your-application-api-key>"
export PIPELOGIQ_API_URL=http://localhost:8081
dotnet run --project examples/HttpWorker
```

Leave the worker running. In a second terminal, set both variables for the same application and create a pipeline for the handler.

```bash
curl -sS -X POST "$PIPELOGIQ_API_URL/pipelines/idempotent" \
  -H "X-API-Key: $PIPELOGIQ_API_KEY" -H 'Content-Type: application/json' \
  -d '{"idempotencyKey":"http-worker-demo-1","name":"http-worker-demo",
       "stages":[{"stageName":"greet","stageHandlerName":"GreetStageHandler",
                  "input":"{\"Name\":\"world\"}"}]}'
```

Open the returned pipeline ID in the dashboard. The completed stage returns `Hello world` and sets `lastGreeting`. To run it again, change the idempotency key.

## What the runner does for you

Per job, in this order — the protocol in the server repository's
`docs/http-workers.md`:

1. **Pull** with a 20-second long poll, so an idle worker is not hot-polling.
2. **Acquire the lease.** It never executes on the strength of a delivery alone:
   a redelivery, a recovered stage, and a second worker all produce the same
   stage id, and the lease decides who runs it. `acquired:false` means ack and
   move on, not an error.
3. **Renew** at half the remaining lease while the handler runs. If renewal is
   refused, the handler's cancellation token is cancelled and **no result is
   reported** — the server has moved on and would fence it anyway.
4. **Report the result**, retrying a transient failure until the lease expires.
   Retrying is safe: the consumer fences duplicates.
5. **Ack** — and only then. Acking earlier would drop the job while its result
   was still unqueued.

Failures are classified for you: a timeout becomes `TIMEOUT`, a transport
failure becomes `TRANSPORT_UNAVAILABLE`, both retryable. An unhandled exception
becomes a terminal `UNHANDLED_EXCEPTION` whose message is deliberately generic,
because exception text can carry payloads or credentials.

## Trade-off

HTTP workers pull jobs over the external API. AMQP workers receive deliveries directly from RabbitMQ and need network access to the broker. Latency depends on the workload and deployment.
