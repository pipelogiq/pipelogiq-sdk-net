# Compatibility

## Target framework

- SDK target framework: `net8.0`

## Breaking change policy (v0.x)

This SDK is currently in preview (`0.x`).

- Minor versions may include breaking API or behavior changes.
- Patch versions are intended for backwards-compatible fixes.
- Breaking changes are documented in `CHANGELOG.md`.

If you need strict stability, pin an exact package version.

## Packages

From `0.4.1-preview.1` the SDK ships as three packages so an HTTP-only consumer
never has a broker client on its dependency graph.

| Package | What it is | Transport dependency |
|---|---|---|
| `PipelogiqSDK.Core` | Contracts, builders, the API client, stage execution | none |
| `PipelogiqSDK` | The AMQP worker runtime, `PipelineRunner` | `RabbitMQ.Client` |
| `PipelogiqSDK.Http` | The HTTP worker runtime, `HttpPipelineRunner` | none |

`PipelogiqSDK` depends on `PipelogiqSDK.Core`, so **an existing consumer changes
nothing**: keep referencing `PipelogiqSDK`, keep calling `AddPipelogiq`, and every
type stays in the namespace it was in. The public API is unchanged.

Types did move assembly, which is a binary-breaking change even though it is
source-compatible. Rebuild rather than dropping a new `PipelogiqSDK.dll` next to
an old compiled consumer.

Reference `PipelogiqSDK.Core` on its own when you create pipelines but do not run
a worker — a web service that starts workflows, for example. Reference
`PipelogiqSDK.Http` for a worker that cannot take a broker dependency; see
`examples/HttpWorker`.

`AddPipelogiq` (AMQP) and `AddPipelogiqHttpWorker` (HTTP) both build on
`AddPipelogiqCore`, which registers the options, the API client and the stage
executor with no runtime at all.

## Supported Pipelogiq server versions

`0.4.1-preview.1` pairs with Pipelogiq server `v0.5.0-preview.1`.

`0.4.0-preview.1` pairs with Pipelogiq server `v0.4.0-preview.1`.

Install the server before the SDK: the reliability routes below do not exist on
`v0.3.2-preview.6`, and a worker that calls them against an older server fails on the
first lease acquisition.

Baseline routes, available since `v0.3.x`:

- `POST /pipelines`
- `POST /logs`
- `POST /workers/bootstrap`
- `POST /workers/heartbeat`
- `POST /workers/events`
- `POST /workers/shutdown`
- `POST /pipelines/{pipelineId}/stages` (dynamic stage append; used by AI agent orchestration)
- `POST /stages/{stageId}/resume` (approval resume; used by confirmation stages)

Reliability routes, required from `v0.4.0-preview.1`:

- `POST /pipelines/idempotent` (`PostIdempotentPipelineAsync`)
- `POST /pipelines/by-idempotency-key` (`GetPipelineByIdempotencyKeyAsync`)
- `POST /pipelines/{pipelineId}/cancel` (`CancelPipelineAsync`)
- `POST /stages/{stageId}/lease/acquire` (`AcquireStageLeaseAsync`)
- `POST /stages/{stageId}/lease/renew` (`RenewStageLeaseAsync`)

HTTP transport routes, required from `v0.4.1-preview.1` of the server, used by
`PipelogiqSDK.Http` and by `PullJobAsync` / `AckJobAsync` / `PostStageResultAsync`:

- `POST /jobs/pull` with `waitSeconds` (long poll)
- `POST /jobs/ack`
- `POST /stages/{stageId}/result`

`POST /jobs/pull` exists on older servers but ignores `waitSeconds` and does not
check that the queue belongs to your application. `POST /stages/{stageId}/result`
does not exist before `v0.4.1-preview.1`, so `HttpPipelineRunner` cannot report a
result against an older server.

Schedule routes, required from `v0.5.0-preview.1` of the server, used by
`ScheduleBuilder` and the `*ScheduleAsync` client methods:

- `PUT /schedules/{name}`, `GET /schedules`, `GET /schedules/{name}`
- `GET /schedules/{name}/runs`
- `POST /schedules/{name}/pause`, `/resume`, `/trigger`, `/archive`

An older SDK keeps working against the newer server, but its stages do not participate in
lease acquisition or result fencing and cannot opt into idempotent creation, error-code
retry filtering or sensitive context.

Because both platform and SDK are in active preview, validate SDK upgrades against your server environment before production rollout.
