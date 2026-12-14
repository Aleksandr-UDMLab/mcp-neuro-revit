<!-- [ai-assisted] -->
# Test scenarios

`run_test_scenario` runs a reproducible smoke test of a Revit plugin in one explicitly selected Revit process. It is intended for checks that can be repeated after a plugin build: open or inspect a window, click a small number of controls, then verify UI state and model statistics.

The tool is registered from `TestScenarioTools` in the MCP server assembly.

## Target and fail-closed rule

These arguments are mandatory.

| Argument | Contract |
| --- | --- |
| `processId` | Positive process id of the exact Revit instance. There is no fallback to another process. |
| `expectedYear` | Expected Revit year, 2020–2027. |
| `expectedDocumentPath` | Expected full local or UNC path of the open `.rvt` document. |
| `steps` | Non-empty array of named typed steps. |

The process is fixed for the whole scenario. Before the first step and again before every following step (therefore before every UI batch) the server calls the existing `inspect_revit_context` and revalidates PID, Revit year, and document path. Execution continues only for `status=match`. A final context check is also made. `mismatch` or `unknown` stops the scenario and can never be reported as success.

Read-only calls use `CallReadOnlyAsync` and do not change the sticky/default process or the document pin. Scenario `ui_batch` uses the isolated gateway call with `updateRoutingState=false`, so even an opted-in mutating UI batch does not change sticky PID or document pin. Validation runs for the entire plan before the first live call.

## Step kinds

Only these `kind` values are allowed. Unknown kinds, misplaced fields, nested tools, arbitrary code, shell commands, file operations, screenshots, direct model mutations, Revit closing, and read-only changes are rejected.

### `context`

Revalidates the target context. Optional fields compare the active view.

```json
{
  "name": "correct document and view",
  "kind": "context",
  "viewName": "Level 1",
  "viewType": "FloorPlan",
  "viewScale": 100
}
```

### `uiAssert`

Finds a control with `ui_find` and checks its state. `selector` needs at least one of `automationId`, `name`, `controlType`; `windowTitle` narrows the search to a window. `timeoutMilliseconds` is 0–10000, default 1000.

```json
{
  "name": "run button is available",
  "kind": "uiAssert",
  "timeoutMilliseconds": 3000,
  "selector": {
    "windowTitle": "My Plugin",
    "automationId": "RunButton"
  },
  "expect": {
    "controlTypeEquals": "Button",
    "isEnabled": true,
    "textContains": "Run"
  }
}
```

All set fields of `expect` must match. Text comparisons ignore case. Visible text is `value` when a ValuePattern exists, otherwise `name`. Available assertions are `exists`, `textEquals`, `textContains`, `valueEquals`, `valueContains`, `nameEquals`, `nameContains`, `controlTypeEquals`, `toggleState`, `expandCollapseState`, `isEnabled`, `isOffscreen`, `isSelected`.

For a positive assertion the server polls until the deadline. A temporary state mismatch is not an immediate failure, but the expected state must occur before `timeoutMilliseconds` expires. `exists:false` is stricter. The control must remain absent for the whole waiting interval, and any observed appearance fails the step. It cannot be combined with state assertions. Control values are not copied into the report; only their presence/length is reported, so secrets typed into fields are not echoed. Polling is sampled, so a transient appearance fully inside the interval between two probes cannot be detected.

### `uiActions`

Runs one package through the existing `ui_batch` implementation. This is an explicit UI action and requires `"allowUiActions": true`.

Without that opt-in every `uiActions` step is rejected before execution, even if its substeps are read-only. `stopOnError` is always true. A batch is useful for modal windows because related actions stay in one package.

Allowed actions are `find`, `state`, `click`, `toggle`, `select`, `setValue`, `scroll`, `bringIntoView`, `wait`, `delay`, plus the existing aliases normalized by `ui_batch`. `screenshot` is forbidden because it writes a file. `click`, `toggle`, `select`, and `setValue` remain subject to the add-in read-only protection. When read-only mode is enabled, the add-in rejects them and the scenario fails instead of bypassing the protection.

```json
{
  "name": "run the plugin command",
  "kind": "uiActions",
  "actions": [
    { "action": "wait", "windowTitle": "My Plugin", "automationId": "RunButton", "timeoutMilliseconds": 3000, "storeAs": "run" },
    { "action": "click", "handle": "@run" },
    { "action": "wait", "windowTitle": "My Plugin", "automationId": "StatusText", "timeoutMilliseconds": 5000 }
  ]
}
```

`storeAs` names may contain only letters, digits, `_`, `-`; `@name` references must point backwards inside the same package. `useLastHandle` is allowed only after a preceding handle-returning action. A `wait` or `find` that returns `found:false` is a scenario failure even though the underlying `ui_batch` reports the lookup row itself as completed. Such `found:false` is evaluated only after the batch returns and does not itself stop later independent actions inside that batch; use dependent `@handle` references when a later action must not run after a failed lookup. Use `uiAssert` for positive state verification after a batch.

A batch is not an atomic transaction and is not isolated from the live desktop. Earlier UI actions are not rolled back when a later action fails, and the user, Revit, or the plugin may change windows or the document while the batch is running. The server verifies the fixed process and expected document before the batch and again afterwards, but it cannot freeze Revit during the batch; concurrent changes are a failure/diagnostic condition, not a rollback boundary.

### `elementCount`

Reads elements with the existing read-only `ai_element_filter` and compares the returned count. `category` is a `BuiltInCategory` name such as `OST_Walls`; `maxElements` is 1–500, default 100.

```json
{
  "name": "walls were created",
  "kind": "elementCount",
  "category": "OST_Walls",
  "maxElements": 100,
  "count": { "operator": "greaterOrEqual", "value": 2 }
}
```

This count is capped by `maxElements`. If the cap is reached, exact and upper-bound comparisons are treated as unproven and fail closed. Use `categoryCount` for exact category statistics.

### `categoryCount`

Reads exact category counts with `analyze_model_statistics`.

```json
{
  "name": "exactly four walls",
  "kind": "categoryCount",
  "category": "OST_Walls",
  "count": { "operator": "equals", "value": 4 }
}
```

Numeric operators are `equals`, `notEquals`, `greaterThan`, `greaterOrEqual`, `lessThan`, `lessOrEqual`, `between`. `between` uses inclusive `value` and `secondValue`. `equals` accepts optional `tolerance`.

## Limits and stopping rules

- at most 50 scenario steps;
- at most 20 UI actions in one `uiActions` step and 100 in the whole scenario;
- `maxDurationSeconds` is 5–600, default 120;
- UI `wait` is limited to 10 seconds and `delay` to 5 seconds;
- the sum of declared wait/delay maxima must fit into the total budget;
- a failed step stops the scenario immediately; there are no retries and later steps are not marked as passed;
- the structured report is capped at about 32 KB, details are truncated first;
- control values and `setValue` input are not copied into step reports.

## Result contract

The top-level result contains these fields.

| Field | Meaning |
| --- | --- |
| `ok` / `status` | `ok=true` and `status=pass` only when every step passed and the final context check is `match`. `invalid` means the plan was rejected before any live call. |
| `executedSteps`, `passedSteps`, `failedSteps` | Counts of actually executed step reports. |
| `steps` | Ordered structured rows with `index`, `name`, `kind`, `status` (`pass`/`fail`), `durationMs`, `diagnostic`, and compact `details`. |
| `durationMs`, `budgetSeconds` | Actual duration and configured budget. |
| `contextChecks` | Number of `inspect_revit_context` checks performed. |
| `initialContext`, `finalContext` | Compact context summaries. |
| `stoppedOnFirstFailure` | True when execution stopped after a failure. |

## Complete example

```json
{
  "processId": 12345,
  "expectedYear": 2024,
  "expectedDocumentPath": "C:\\Models\\PluginSmoke.rvt",
  "scenarioName": "plugin smoke",
  "allowUiActions": true,
  "maxDurationSeconds": 120,
  "steps": [
    {
      "name": "correct document and view",
      "kind": "context",
      "viewType": "FloorPlan"
    },
    {
      "name": "start the plugin",
      "kind": "uiActions",
      "actions": [
        { "action": "wait", "windowTitle": "My Plugin", "automationId": "RunButton", "timeoutMilliseconds": 3000, "storeAs": "run" },
        { "action": "click", "handle": "@run" }
      ]
    },
    {
      "name": "status is successful",
      "kind": "uiAssert",
      "selector": { "windowTitle": "My Plugin", "automationId": "StatusText" },
      "expect": { "textContains": "Done" },
      "timeoutMilliseconds": 5000
    },
    {
      "name": "walls appeared",
      "kind": "categoryCount",
      "category": "OST_Walls",
      "count": { "operator": "greaterOrEqual", "value": 2 }
    }
  ]
}
```
