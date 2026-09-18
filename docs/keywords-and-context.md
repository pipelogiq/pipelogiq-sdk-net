# Labels and context

The preferred metadata API is **Label**: `AddLabel(key, value)`, `LabelDto`, and the `Labels` property. `AddKeyword` remains a deprecated compatibility alias. The reviewed SDK did not have a `WithKeyword` method.

Labels and context serve different purposes:

| | Labels | Context |
|---|---|---|
| Purpose | Classify a pipeline run or application log | Execution data shared between stages |
| Value | String | JSON value encoded as a string |
| Builder API | `AddLabel` | `AddContextItem`, `AddSensitiveContextItem` |
| Handler access | Not passed as a separate handler field | `context.Payload` and `TryGetValue<T>` |
| Stage-result updates | Not supported | Changed values form a patch; deletions use `IsDeleted` |
| Policy tags | Match label **values** | Arbitrary context keys do not become tags |
| Dashboard search | Values, with a separate exact key/value filter | Keys and non-sensitive values |
| Secrets | Not supported | `IsSensitive` enables redaction |
| `LogBuilder` | Supported | Unsupported; the former silent no-op now fails explicitly |

```csharp
using var pipeline = PipelineBuilder.Create("import-invoice", options)
    .AddLabel("workflow", "invoice-import")
    .AddLabel("channel", "telegram")
    .AddContextItem("invoiceId", "inv-42")
    .AddSensitiveContextItem("accessToken", token)
    .WithAction("import", "ImportInvoiceHandler", new { invoiceId = "inv-42" });

var created = await pipeline.SendAsync(cancellationToken);
```

The handler needs `invoiceId`. The `invoice-import` and `telegram` labels select categories of runs for policies or the dashboard. Moving `telegram` into context alone would stop an existing `tags.include = ["telegram"]` policy from matching. Classification therefore remains separate; the clearer label terminology replaces keyword in the recommended API.

Do not duplicate every context item as a label. Order IDs, documents, API responses and intermediate results usually belong in context. Labels suit a small set of stable classification values. They are not an authorization boundary: pipeline creators choose their values. Never put secrets in labels.

## Compatibility and search

`AddKeyword` and `AddLabel` write to the same collection. JSON still uses `pipelineKeywords` and `keywords`; `Labels` does not create a second serialized field. This preserves server contracts, policies, existing data and idempotency hashes. Removing the old wire fields would require a separately versioned migration.

The policy engine matches values: `("workflow", "invoice-import")` and `("type", "invoice-import")` are equivalent for tags. All `tags.include` values must match; any matching `tags.exclude` value excludes the run. Comparisons are case-insensitive.

The internal dashboard API distinguishes:

- `keywords`: the legacy key filter, retained for compatibility;
- `tags`: label-value filters;
- `labels`: objects such as `{ "key": "priority", "value": "critical" }`, matched as exact case-insensitive key/value pairs;
- `contextFilters`: objects such as `{ "key": "customerId", "value": "42" }`, using an exact key and a literal case-insensitive value substring. `%` and `_` are not wildcards. Multiple filters are combined with AND.

These filters run **before counting and pagination**. Sensitive context values are excluded from search. `environment` and `owner` handle both SDK JSON strings and older plain strings. Policy environment matching also decodes `"prod"` correctly.

The SDK does not add a separate external search API; the filters above belong to the internal dashboard API. Neither category is inherently faster: both labels and context have server-side indexes.

## Context during execution

```csharp
context.AddItem("invoiceStatus", "validated");
context.AddSensitiveItem("accessToken", refreshedToken);
context.RemoveItem("temporaryValue");
return StageResult.Success("invoice validated");
```

The executor compares the initial and final context, including nested values, and sends changed keys. An unchanged older snapshot no longer overwrites another stage's changes. Removed keys become tombstones. Concurrent writes to the **same** key remain last-applied-result-wins; this is not a transactional dictionary with compare-and-swap.

The sensitive flag survives replacement. The server retains a redaction history so previous stage inputs, outputs and logs remain masked after the key is deleted. Workers do not receive that history, and it is deleted with the pipeline. Redaction does not encrypt database contents or replace a secret store. Do not copy secrets into new non-sensitive keys.

Tombstones and redaction history require Pipelogiq server `0.5.0` and its migrations. Follow the [migration guide](hardening-migration.md) for upgrade order and behavior changes.
