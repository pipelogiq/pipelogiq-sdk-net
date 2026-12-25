# MinimalWorker Example

A minimal runnable worker that registers one stage handler and starts `PipelineRunner`.

## Run

`MinimalWorker` uses the AMQP (`RabbitMQ.Client`) runtime, so RabbitMQ must be reachable from the worker process.

- Against the server's pre-built registry Compose stack (`make compose-latest-up`), RabbitMQ stays private on the `pipelogiq` Docker network — either run this worker container attached to `--network pipelogiq` with `PIPELOGIQ_API_URL=http://pipelogiq-app:8081`, or use [`examples/HttpWorker`](../HttpWorker/README.md) from the host on `:8081`.
- Against the server's local source-build stack (`make compose-up`, which publishes RabbitMQ on `localhost:5672`), set `PIPELOGIQ_RABBITMQ_URL="amqp://guest:guest@localhost:5672/"` (or `WORKER_RABBITMQ_URL` on the server):

```bash
export PIPELOGIQ_API_KEY="<your-api-key>"
export PIPELOGIQ_API_URL="http://localhost:8081"
export PIPELOGIQ_RABBITMQ_URL="amqp://guest:guest@localhost:5672/" # local host dev stack only

dotnet run --project examples/MinimalWorker/Pipelogiq.Sdk.Examples.MinimalWorker.csproj
```

Stop with `Ctrl+C`.

## What it shows

- SDK registration via `AddPipelogiq`
- Stage handler registration via `RegisterHandler`
- Minimal `IStageHandler<TInput>` implementation
- Returning `StageResult.Success(...)`
