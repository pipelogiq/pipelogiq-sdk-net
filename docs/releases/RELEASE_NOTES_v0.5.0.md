# Pipelogiq .NET SDK 0.5.0

**Release preparation:** 2026-09-18

**Target framework:** `net8.0`

**Requires:** Pipelogiq server `v0.5.0` and its database migrations.

All seven packages use version `0.5.0`, without a prerelease suffix: `PipelogiqSDK.Core`, `PipelogiqSDK`, `PipelogiqSDK.Http`, `PipelogiqSDK.Agent`, `PipelogiqSDK.Redis`, `PipelogiqSDK.Postgres`, and `PipelogiqSDK.Testing`.

## Installation

Use a NuGet feed containing the release packages:

```bash
dotnet add package PipelogiqSDK --version 0.5.0
dotnet add package PipelogiqSDK.Agent --version 0.5.0
```

Reference `PipelogiqSDK.Http` for the HTTP worker or `PipelogiqSDK.Core` for pipeline creation without a worker. The agent package is optional. Local package installation does not require publication to NuGet.org.

## Changes

- Per-client authentication, strict request contracts and schedule definitions that exclude credentials and execution-specific tracing.
- Preferred label terminology with deprecated keyword aliases retained for wire compatibility.
- Context patches and deletions, sensitive value propagation, per-execution handler scopes and terminal validation failures.
- HTTP and AMQP execution leases, result acknowledgement, retry publication, consumer recovery and bounded shutdown improvements.
- Agent approval, tool policy, reference resolution, critic feedback, budget, store ownership and test harness corrections.
- Correct Anthropic cache accounting without subtracting cached tokens from already uncached input tokens.
- Repeated integration checks for broker, stores and server, plus independent consumers of locally packed packages.
- Release tag and package guards check all seven package versions, internal dependencies, symbols and release notes before publishing. Local packaging is the default; publishing requires an explicit opt-in and a clean matching tag.
- Protected manual NuGet Trusted Publishing runs complete CI for the tagged commit, verifies artifact hashes before publication and requires explicit bootstrap permission for the six new package IDs. External GitHub/NuGet owner configuration is described in [release steps](../../RELEASE.md).
- A stable .NET 8 SDK selection and packaged-consumer assembly version checks keep the source and artifacts aligned. Current migration and labels/context guides are English; historical Russian audits are preserved behind an [English summary](../audits/README.md).

## Upgrade

Apply the matching server migrations and update the API and scheduler/result consumer before upgrading SDK consumers. Rebuild consumers after updating packages. Follow the [migration guide](../hardening-migration.md) for changed APIs and behavior, including deprecated log context methods, handler registration, context patches and Telegram approvals.

Delivery remains at least once and cancellation remains cooperative. External operations need application-owned idempotency and outcome reconciliation.

## Verification

The packages prepared on 2026-09-17 as `0.5.0` passed 256 tests in each of six runs (three Debug and three Release, zero skips), ten SDK Lab scenarios, and fifteen VesselOps business pipelines. VesselOps Core tests and API/worker Docker builds also passed; installed SDK DLLs were checked against the package hashes. See the joint 0.5.0 verification report (local path `../../../pipelogiq-sdk-lab/docs/run-2026-09-17-0.5.0.md`) and package manifest (local path `../../artifacts/packages/0.5.0/manifest.json`).

The [verification guide](../verification.md) describes repeatable source and package checks. Historical reports for `0.5.0-lab.20260916.2` refer to those exact artifacts. Release metadata and package verification were refreshed on 2026-09-18. No external package publication was performed during this release preparation.
