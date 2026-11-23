# Pipelogiq .NET SDK 0.5.1

**Release preparation:** 2026-11-23

**Target framework:** `net8.0`

**Requires:** Pipelogiq server `v0.5.0` and its existing database migrations. No new server migration or Java SDK update is required by this patch.

All seven packages use version `0.5.1`: `PipelogiqSDK.Core`, `PipelogiqSDK`, `PipelogiqSDK.Http`, `PipelogiqSDK.Agent`, `PipelogiqSDK.Redis`, `PipelogiqSDK.Postgres`, and `PipelogiqSDK.Testing`.

## Installation

Use a NuGet feed containing the verified release packages:

```bash
dotnet add package PipelogiqSDK --version 0.5.1
# HTTP workers instead of AMQP:
dotnet add package PipelogiqSDK.Http --version 0.5.1
# Optional agent support:
dotnet add package PipelogiqSDK.Agent --version 0.5.1
```

## Changes

- Add `PipelogiqRunnerOptions.MaxConcurrency` to both AMQP and HTTP workers. The default is 4, matching the Java SDK. The limit is shared across all handler queues in one runner, so independent jobs for the same handler can execute concurrently without additional worker replicas.
- Enable concurrent AMQP delivery dispatch, serialize individual ACK/NACK operations, and cap consumer prefetch at the smaller of the local limit and a positive server prefetch. Omitted or non-positive prefetch uses the local limit.
- Allow HTTP queues to pull subsequent jobs while earlier deliveries execute. Empty queues do not reserve execution slots; each queue can hold at most one additional delivery while waiting for capacity.
- Preserve per-execution DI scopes, execution leases, result fencing, and bounded graceful drain. A fatal HTTP pull error cancels active deliveries before awaiting them.
- Add regressions for same-handler parallelism, a shared limit across queues, sequential mode, server prefetch, scope isolation, fatal pull failures, and graceful/cancelled concurrent shutdown.

## Upgrade

Update all referenced Pipelogiq packages to `0.5.1` and rebuild consumers. Existing server `0.5.0` deployments with their migrations retain the required wire contract.

Consumers upgrading from the public `0.4.0-preview.1` package must also follow the [0.5.0 hardening migration](../hardening-migration.md), including server deployment, the package split and API changes. The concurrency notes below describe the additional changes since the prepared `0.5.0` baseline.

**The default execution behavior changes:** several jobs for the same handler may now run simultaneously and finish out of delivery order. Prefer `RegisterHandler<MyHandler>("MyHandler")` with a transient or scoped registration. Explicitly registered instances and DI singletons remain shared; their dependencies must also support concurrent calls. For sequential execution, set `MaxConcurrency = 1` before starting the worker. This setting serializes all deliveries in that runner, not just each handler queue.

For four simultaneous AMQP jobs from one handler queue, server prefetch must be at least four. Pipeline dependencies remain server-controlled. The local limit does not coordinate different worker replicas or serialize application-owned state shared between independent pipelines.

Delivery remains at least once. Preserve application-owned idempotency for external side effects. Handlers should honor cancellation; abandoned user code that ignores cancellation can outlive its delivery, while its late result is suppressed.

## Verification and publication

Local verification on 2026-11-23 passed 245 tests in each of Debug and Release using disposable RabbitMQ, Redis and PostgreSQL services. Two full-server round-trip tests were explicitly skipped in each configuration because a Go API/scheduler was not started for this run. These skips are not server integration coverage.

Follow the [verification guide](../verification.md) and [release process](../../RELEASE.md). Release CI repeats unit, RabbitMQ, Redis and PostgreSQL tests in Debug and Release and verifies an independent consumer of all seven packages. Full server round-trip tests require their separate configured environment.

The tag workflow verifies and packages the release without publishing it. NuGet publication is a separate manual action through the protected `nuget` environment. These notes do not claim that packages have already been published or that external publishing permissions are configured.

A registry check on 2026-11-23 found `PipelogiqSDK` at `0.4.0-preview.1` and the other six package IDs absent. Their first publication requires the workflow's `bootstrap_new_package_ids` option and the corresponding NuGet owner permissions described in the release process. Version `0.5.1` was absent for all seven IDs.
