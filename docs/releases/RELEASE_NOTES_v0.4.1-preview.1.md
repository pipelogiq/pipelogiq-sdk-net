# PipelogiqSDK 0.4.1-preview.1

**Released:** 2026-09-06
**Pairs with:** Pipelogiq server `v0.5.0-preview.1`
**Packages:** `PipelogiqSDK.Core`, `PipelogiqSDK`, `PipelogiqSDK.Http`, `PipelogiqSDK.Redis`, `PipelogiqSDK.Postgres`, `PipelogiqSDK.Testing`

Two additions: **schedules**, and an **HTTP transport** that lets a worker run
with no broker client on its dependency graph.

**An existing consumer changes nothing.** Keep referencing `PipelogiqSDK`, keep
calling `AddPipelogiq`, keep your handlers. Every type stays in the namespace it
was in and the public API is unchanged.

---

## Schedules

```csharp
await ScheduleBuilder
    .Create("dispatch-due-emails", options)
    .Cron("*/1 * * * *", timeZone: "Europe/Madrid")
    .WithAction<DispatchDueEmailsHandler>("dispatch", new { batchSize = 200 })
    .WithOverlapPolicy(OverlapPolicy.Skip)
    .Catchup(CatchupPolicy.None)
    .Jitter(TimeSpan.FromSeconds(15))
    .AddKeyword("owner", "tiqet")
    .ApplyAsync(ct);
```

A schedule is a stored pipeline definition plus a trigger; every firing creates
an ordinary pipeline your existing handlers serve unchanged.

- `Cron`, `Every` (minimum 10 s), and `RunOnceAt`.
- `WithOverlapPolicy` (`Skip`, `Queue`, `Replace`) and `Catchup` (`None`, `One`,
  `All` with a budget).
- **`ApplyAsync` is an idempotent upsert.** Call it on every startup: an
  unchanged definition neither bumps the stored version nor moves the next run.
- Invalid values are rejected in the builder, not at the server — an interval
  below the 10-second floor, negative jitter, a non-positive catch-up budget, a
  build with no trigger.
- `PipelogiqApiClient` gains the eight `*ScheduleAsync` methods.

The DST behaviour is worth knowing before picking a local time: a time inside
the spring-forward gap is skipped that day, and one inside the autumn-back
repetition runs twice. See `docs/schedules.md`.

Requires server `v0.5.0-preview.1`.

## HTTP workers

```csharp
services.AddPipelogiqHttpWorker(new PipelogiqRunnerOptions { ApiKey = apiKey, ApiUrl = apiUrl });

var runner = host.Services.GetRequiredService<HttpPipelineRunner>();
runner.RegisterHandler("GreetStageHandler", typeof(GreetStageHandler));
await runner.StartAsync(cts.Token);
```

`HttpPipelineRunner` pulls jobs with a long poll, acquires and renews the stage
lease, reports the result, and acks **only after** the result was accepted. Same
`RegisterHandler` surface, same handlers, same `StageExecutor` as the AMQP
runner — only the transport differs, so a handler moves between them unchanged.

Failures are classified for you: a timeout becomes `TIMEOUT`, a transport failure
`TRANSPORT_UNAVAILABLE`, both retryable. If the lease is lost mid-execution the
handler is cancelled and **no result is reported**, because the server has moved
on and would fence it anyway.

`PipelogiqApiClient` also gains `PullJobAsync`, `AckJobAsync`, and
`PostStageResultAsync` for a hand-rolled loop.

Requires server `v0.4.1-preview.1`. Example at `examples/HttpWorker`.

Prefer the AMQP runner when the dependency is acceptable: a pull is a poll. This
worker sees a job within a few hundred milliseconds; an AMQP consumer is pushed
it immediately.

---

## Package split

| Package | What it is | Transport dependency |
|---|---|---|
| `PipelogiqSDK.Core` | Contracts, builders, API client, stage execution | none |
| `PipelogiqSDK` | AMQP worker runtime, `PipelineRunner` | `RabbitMQ.Client` |
| `PipelogiqSDK.Http` | HTTP worker runtime, `HttpPipelineRunner` | none |

`PipelogiqSDK` depends on `PipelogiqSDK.Core`, which is what keeps existing
consumers unaffected.

Reference `PipelogiqSDK.Core` alone when you create pipelines but run no worker —
a web service that starts workflows. `AddPipelogiqCore` registers the options,
API client, and stage executor with no runtime at all.

### The one thing to know

Types moved assembly. That is **source-compatible but binary-breaking**: rebuild
your project rather than dropping a new `PipelogiqSDK.dll` next to an old
compiled consumer.

---

## Upgrading

```bash
dotnet add package PipelogiqSDK --version 0.4.1-preview.1
```

Nothing else changes. To drop the broker dependency from a worker, swap the
package reference and three lines:

| Before | After |
|---|---|
| `PipelogiqSDK` | `PipelogiqSDK.Http` |
| `AddPipelogiq(...)` | `AddPipelogiqHttpWorker(...)` |
| `PipelineRunner` | `HttpPipelineRunner` |

Check `docs/compatibility.md` for which server version each route needs.

---

## Known limitations

- **A schedule is not a workflow engine.** Hundreds per application, not tens of
  thousands; second-level precision is not a goal; a schedule cannot depend on
  another schedule.
- **`Queue` overlap waits for the pipeline, not the schedule.** Several queued
  runs wait for the same in-flight pipeline and then start together rather than
  forming a chain. Use `Skip` for strict serialisation.
- **The HTTP runner polls.** That is inherent to the transport, not a defect.
