# Compatibility

SDK `0.5.1` adds bounded worker concurrency on top of the `0.5.0` hardening baseline. The minimum server is `0.5.0` with its migrations; no additional server migration is introduced. Review the [0.5.1 concurrency upgrade notes](releases/RELEASE_NOTES_v0.5.1.md#upgrade) before updating workers. See [migration](hardening-migration.md). Historical version pairs below describe earlier baselines.

## Target framework

- SDK target framework: `net8.0`

## Breaking change policy (v0.x)

`0.5.1` is a release without a prerelease suffix. The SDK remains on the `0.x` version line; that version number alone does not make a package a preview.

- Minor versions may include breaking API or behavior changes.
- Patch versions are intended for backwards-compatible fixes.
- Breaking changes are documented in `CHANGELOG.md`.

Pin an exact package version and review the documented migration when upgrading.

## Packages

All seven SDK packages use version `0.5.1`. The core and HTTP worker packages keep a broker client off the dependency graph of a consumer that references only those packages.

| Package | What it is | Transport dependency |
|---|---|---|
| `PipelogiqSDK.Core` | Contracts, builders, the API client, stage execution | none |
| `PipelogiqSDK` | The AMQP worker runtime, `PipelineRunner` | `RabbitMQ.Client` |
| `PipelogiqSDK.Http` | The HTTP worker runtime, `HttpPipelineRunner` | none |
| `PipelogiqSDK.Agent` | AI agent handlers, planners, tools and channels | AMQP runtime through `PipelogiqSDK` |
| `PipelogiqSDK.Redis` | Redis agent session and memory stores | Agent package |
| `PipelogiqSDK.Postgres` | PostgreSQL agent session and memory stores | Agent package |
| `PipelogiqSDK.Testing` | Agent test harness and fixtures | Agent package |

`PipelogiqSDK` depends on `PipelogiqSDK.Core`. Existing AMQP consumers keep referencing `PipelogiqSDK` and calling `AddPipelogiq`; agent consumers also reference `PipelogiqSDK.Agent`. The `0.5.0` behavior and API changes are listed in the [migration guide](hardening-migration.md).

The earlier package split moved types between assemblies. Rebuild consumers rather than dropping a new `PipelogiqSDK.dll` next to an old compiled consumer.

Reference `PipelogiqSDK.Core` on its own when you create pipelines but do not run
a worker — a web service that starts workflows, for example. Reference
`PipelogiqSDK.Http` for a worker that cannot take a broker dependency; see
`examples/HttpWorker`.

`AddPipelogiq` (AMQP) and `AddPipelogiqHttpWorker` (HTTP) both build on
`AddPipelogiqCore`, which registers the options, the API client and the stage
executor with no runtime at all.

## Supported Pipelogiq server versions

Documented minimum server is Pipelogiq `v0.5.0` with its database migrations applied, as described in the [migration guide](hardening-migration.md). Tested combination is Community server `v0.5.2` with public NuGet.org `0.5.1` packages over HTTP and AMQP (server patches `v0.5.1` and `v0.5.2` document no external API or schema changes from `v0.5.0`). All seven `0.5.1` packages are published on [NuGet.org](https://www.nuget.org/packages?q=PipelogiqSDK); `0.5.0` was not published to NuGet.org. The .NET patch version does not require matching Java SDK or server patch versions.

The earlier SDK `0.5.0-preview.1` development work referenced an unpublished
server draft named `0.6.0-preview.1`. That draft was consolidated into server
`v0.5.0`; it is not a separately available or supported server release. Use SDK `0.5.1` with the tested server `v0.5.2` and its migrations.

`0.4.0-preview.1` pairs with Pipelogiq server `v0.4.0-preview.1`.

Install the server before the SDK: the reliability routes below do not exist on
`v0.3.2-preview.6`, and a worker that calls them against an older server fails on the
first lease acquisition.

Baseline routes, available since `v0.3.x`:

- `POST /pipelines` (legacy creation with `apiKey` in the body)
- `GET /pipelines/{pipelineId}` (application key in the header)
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

Schedule routes, required from `v0.5.0` of the server, used by
`ScheduleBuilder` and the `*ScheduleAsync` client methods:

- `PUT /schedules/{name}`, `GET /schedules`, `GET /schedules/{name}`
- `GET /schedules/{name}/runs`
- `POST /schedules/{name}/pause`, `/resume`, `/trigger`, `/archive`

An older SDK keeps working against the newer server, but its stages do not participate in
lease acquisition or result fencing and cannot opt into idempotent creation, error-code
retry filtering or sensitive context.

Validate SDK upgrades against the matching server build and migrations before production rollout. Dated release notes describe the versions tested for each historical release.
