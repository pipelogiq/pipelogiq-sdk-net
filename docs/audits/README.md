# Historical audit records

The original audit and remediation reports are preserved in Russian. They describe dated snapshots, not unresolved defects in every later release. Use the English [0.5.0 migration guide](../hardening-migration.md), [labels/context guide](../keywords-and-context.md) and [verification instructions](../verification.md) for current behavior.

| Record | Language | What it establishes |
|---|---|---|
| [2026-09-16 baseline audit](2026-09-16-dotnet-sdk-audit.md) | Russian (RU) | Findings before remediation, with the reviewed source commits and the distinction between reproduced failures, source review and risks needing integration coverage. |
| [2026-09-16 remediation report](2026-09-16-remediation.md) | Russian (RU) | Corrections across API contracts, authentication, context patches, delivery/leases, approvals, agents, stores, packaging and server filters; documented remaining behavioral limits. |
| [2026-03-10 API endpoint design](../api-new-endpoints-spec.md) | Russian (RU) | Historical implementation draft for dynamic stage append and approval resume. It is not the current release's normative API specification. |

The remediation report records 230 tests in each of six runs (three Debug, three Release), with no failures or skips. That is 1,380 successful executions, not 1,380 distinct tests. Later historical Lab packages `0.5.0-lab.20260916.2` include Anthropic cache-cost accounting and subsequent server fixes; their six 256-test runs, SDK Lab scenarios and VesselOps results belong to those exact artifacts. Current stable-package evidence is linked from the [0.5.0 release notes](../releases/RELEASE_NOTES_v0.5.0.md).

The preserved contracts remain explicit: at-least-once delivery, cooperative cancellation, last-applied-result-wins for the same context key, soft per-run cost budgets and whole-session last-write-wins. Deterministic provider and approval tests do not validate live LLM/Telegram accounts or paid integrations. An archived passing report does not replace checks of the release commit you intend to publish.
