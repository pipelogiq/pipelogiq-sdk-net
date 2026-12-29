# Schedules

A schedule is a **stored pipeline definition plus a trigger**. Each run with outcome `Created` produces an ordinary pipeline.

The scheduler on the server creates pipelines and nothing else — it never
executes a handler and never touches stage state. A scheduled run is
indistinguishable from one you create with `PipelineBuilder`, so your existing
handlers, retry policies, leases, and traces work unchanged.

The minimum server for SDK `0.5.1` is `v0.5.0` with migrations.

On server `v0.5.2` an automatic tick is recorded as `Skipped` with reason `NoWorker` if the application has no live worker. This check runs before overlap handling and considers application-level liveness. Verify that workers also register the required handlers.

## Registering a schedule

```csharp
await ScheduleBuilder
    .Create("dispatch-due-emails", options)
    .Cron("*/1 * * * *", timeZone: "Europe/Madrid")
    .WithAction<DispatchDueEmailsHandler>("dispatch", new { batchSize = 200 })
    .WithOverlapPolicy(OverlapPolicy.Skip)
    .Catchup(CatchupPolicy.None)
    .Jitter(TimeSpan.FromSeconds(15))
    .AddLabel("owner", "tiqet")
    .ApplyAsync(ct);
```

`ApplyAsync` is an **idempotent upsert** keyed on the name. Call it on every
startup or deploy: an unchanged definition neither bumps the stored version nor
moves the next run. A changed definition bumps the version and re-plans.

The name is the identity, scoped to your application and matched
case-insensitively.

## Triggers

```csharp
.Cron("0 3 * * *", timeZone: "Europe/Madrid")  // 5-field cron, @every/@hourly/@daily
.Every(TimeSpan.FromMinutes(5))                // minimum 10 seconds
.RunOnceAt(DateTimeOffset.UtcNow.AddHours(1))  // archives itself after firing
```

Six-field (seconds) cron expressions are not accepted. `Every` is measured in
wall-clock seconds and never consults the time zone.

## Policies

```csharp
.WithOverlapPolicy(OverlapPolicy.Skip)     // Skip | Queue | Replace | Allow
.Catchup(CatchupPolicy.None)               // None | One | All
.Catchup(CatchupPolicy.All, max: 24)
.Jitter(TimeSpan.FromSeconds(15))
```

**Overlap** controls automatic ticks while another run is unfinished. `Skip` records a skipped tick. `Replace` requests cancellation before creating a new run. `Allow` permits overlap. Server v0.5.2 accepts `Queue` but cannot guarantee cross-run ordering. It stores a numeric predecessor ID where the dispatcher matches stage names within a pipeline.

**Catch-up** selects missed ticks after an outage. `None` and `One` select the latest enumerated tick. `One` labels it `Catchup` when earlier ticks were skipped. `All` selects the most recent `max` ticks and processes them in time order. Enumeration stops at 1,000 ticks from the cursor. The scheduler replans from now after truncation.

**Jitter** shifts the stored next firing time and can change `ScheduledFor`. Use zero for predictable time boundaries.

## Placeholders

Three placeholders are substituted server side, at firing time, in stage inputs
and pipeline context values. Nothing else is templated.

```csharp
.WithAction<DispatchHandler>("dispatch", new
{
    window   = "{{scheduledFor}}",         // the planned tick, RFC3339 UTC
    runId    = "{{runId}}",                // the schedule run id
    previous = "{{previousPipelineId}}",   // empty on the first run
})
```

## Time zones and DST

Ticks are computed in the schedule's IANA zone and stored in UTC, so
"daily at 03:00 Europe/Madrid" stays at 03:00 local across a transition.

The two awkward local times behave the way cron conventionally does, and both are
worth knowing before you pick a time:

- **A local time inside the spring-forward gap is skipped that day.**
  `30 2 * * *` in `Europe/Madrid` does not run on 2026-03-29.
- **A local time inside the autumn-back repetition runs twice.** `30 2 * * *`
  runs at `00:30Z` and again at `01:30Z` on 2026-10-25.

Pick a local time outside 02:00–03:00, or use UTC, if neither is acceptable.

## Managing schedules

`PipelogiqApiClient` covers the rest of the surface:

```csharp
var client = new PipelogiqApiClient(options);

await client.PutScheduleAsync("dispatch-due-emails", request, ct);
var schedule = await client.GetScheduleAsync("dispatch-due-emails", ct);
var page     = await client.ListSchedulesAsync(ScheduleStatus.Active, ct: ct);
var runs     = await client.ListScheduleRunsAsync("dispatch-due-emails", ct: ct);

await client.PauseScheduleAsync("dispatch-due-emails", ct);
await client.ResumeScheduleAsync("dispatch-due-emails", ct);   // re-plans from now
await client.ArchiveScheduleAsync("dispatch-due-emails", ct);

var manual = await client.TriggerScheduleAsync(
    "dispatch-due-emails", new { batchSize = 1 }, ct);
```

Resuming re-plans from the current time, so a schedule paused for a week does not
wake up owing a week of ticks.

A manual trigger does not move the cursor, and overlap and catch-up policies do
not apply to it — it was explicitly asked for. The optional input replaces the
first stage's input.

## Reading the run history

Each `ScheduleRunResponse` carries `ScheduledFor`, `FiredAt`, `LagSeconds`,
`Trigger`, `Outcome`, `SkipReason`, `PipelineId`, `DefinitionVersion`, and
`Error`.

| `Outcome` | Meaning |
|---|---|
| `Created` | The tick produced a pipeline. `PipelineId` is set. |
| `Skipped` | Deliberately not run. `SkipReason` says why: `Overlap`, `Catchup`, `Paused` or `NoWorker`. |
| `Failed` | The pipeline could not be created. `Error` carries the cause; the schedule keeps ticking. |

## Limits

- Hundreds of schedules per application, not tens of thousands.
- Second-level precision is not a goal; `LagSeconds` tells you what you got.
- Minimum interval is 10 seconds.
- A schedule cannot depend on another schedule — compose that inside one
  pipeline definition instead.

The server-side reference, including the exact HTTP contract, is in the server
repository's `docs/schedules.md`.
