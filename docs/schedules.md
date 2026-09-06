# Schedules

A schedule is a **stored pipeline definition plus a trigger**. Every firing
creates an ordinary pipeline.

The scheduler on the server creates pipelines and nothing else — it never
executes a handler and never touches stage state. A scheduled run is
indistinguishable from one you create with `PipelineBuilder`, so your existing
handlers, retry policies, leases, and traces work unchanged.

Requires Pipelogiq server `v0.5.0-preview.1` or later.

## Registering a schedule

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
.WithOverlapPolicy(OverlapPolicy.Skip)     // Skip | Queue | Replace
.Catchup(CatchupPolicy.None)               // None | One | All
.Catchup(CatchupPolicy.All, max: 24)
.Jitter(TimeSpan.FromSeconds(15))
```

**Overlap** decides what a tick does while a previous run is still unfinished.
`Skip` records the tick and creates nothing. `Replace` cancels the in-flight
pipeline first. `Queue` creates the pipeline with its first stage depending on
the in-flight one — note that the dependency is on that *pipeline*, not on the
schedule, so several queued runs wait for the same one and then start together
rather than forming a chain. Use `Skip` if you need strict serialisation.

**Catch-up** decides what happens to ticks missed while the scheduler was down.
Missed ticks are always recorded in the run history, never silently dropped.

**Jitter** adds a random offset to the next firing, which spreads schedules that
share an expression. Cron schedules snap back onto the expression afterwards, so
jitter never accumulates into drift.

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
| `Skipped` | Deliberately not run. `SkipReason` says why: `Overlap`, `Catchup`, or `Paused`. |
| `Failed` | The pipeline could not be created. `Error` carries the cause; the schedule keeps ticking. |

## Limits

- Hundreds of schedules per application, not tens of thousands.
- Second-level precision is not a goal; `LagSeconds` tells you what you got.
- Minimum interval is 10 seconds.
- A schedule cannot depend on another schedule — compose that inside one
  pipeline definition instead.

The server-side reference, including the exact HTTP contract, is in the server
repository's `docs/schedules.md`.
