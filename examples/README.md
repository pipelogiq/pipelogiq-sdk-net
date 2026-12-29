# Examples

All examples target `net8.0`. Documented minimum server is Pipelogiq `v0.5.0` with migrations; tested combination is Community server `v0.5.2` with SDK `0.5.1` unless noted as offline.

| Example | Packages | What it demonstrates |
|---|---|---|
| [`HttpWorker`](HttpWorker/README.md) | `PipelogiqSDK.Http` | **Recommended first run (HTTP-only):** broker-free `HttpPipelineRunner` with one `GreetStageHandler` and no `RabbitMQ.Client` dependency |
| [`MinimalWorker`](MinimalWorker/README.md) | `PipelogiqSDK` | **Recommended first run (AMQP):** minimal `PipelineRunner` with one `HelloStageHandler` |
| [`InsuranceClaimWorkflow`](InsuranceClaimWorkflow/README.md) | `PipelogiqSDK` | End-to-end idempotent claim submission, `OutcomeUnknown` reconciliation, classified retries, and cancellation |
| [`SmartExpenseAgent`](SmartExpenseAgent/README.md) | `PipelogiqSDK.Agent` | AI agent pipeline with tool calls and confirmation flow |
| [`ProductionWorker`](ProductionWorker/Program.cs) | `PipelogiqSDK`, `.Redis`, `.Postgres` | Multi-instance agent worker with Redis/PostgreSQL stores, OpenTelemetry metrics, tool policy, and Telegram |
| [`WorkerAndPipelineHost`](WorkerAndPipelineHost/README.md) | `PipelogiqSDK`, `.Agent` | Combined worker mode, optional Telegram AI channel, and pipeline submission mode |
