# Startup status tools

`get_startup_status` and `wait_until_ready` observe one concrete Revit process. Both require an explicit positive `processId` and never fall back to another PID. The calls use the read-only `get_bridge_info` and `get_current_view_info` channel commands. They do not change the sticky process, document pin, or read-only mode, and they do not press buttons.

## get_startup_status

The only argument is the mandatory `processId` of the target Revit process.

The response contains `ready`, `state`, `reason`, the `process`, `channel`, `document`, and `ready` stages, year evidence, expected and actual `processId`, `runtimeYear`, `buildYear`, `processPath`, `documentPath`, verification time, blocking dialogs, and a bounded startup journal.

When Revit was started through `launch_revit`, the server keeps a bounded thread-safe tracker keyed by PID plus process start time. It stores the year, expected full model path, whether no model was requested, first confirmation times for stages, events, recognized startup dialogs, and automatic clicks that were sent. A PID reused by the operating system does not inherit an old tracker. A start-time mismatch produces fail-closed `error` evidence rather than another process's `ready` state.

A `click` entry means only that `BM_CLICK` was sent to a button. It is not proof that the dialog closed or that the underlying choice was accepted.

## wait_until_ready

Arguments are the mandatory `processId` and optional `timeoutSeconds` in the range 1–900 with a default of 120. A normal MCP `CancellationToken` cancels the wait.

`wait.outcome` can be `ready`, `timeout`, `blocked`, `cancelled`, `processExited`, `mismatch`, or `error`. For `timeout` or `blocked`, the last understood reason is returned. Examples include a missing endpoint, a channel answer not confirmed by the requested PID, an open blocking dialog, a document that is not open yet, a path mismatch, unproven year evidence, or a process that has exited.

Readiness is fail-closed. The endpoint file alone is insufficient. For a launch with `modelPath`, readiness needs a live process, exactly one endpoint, a successful answer stamped with the requested PID, consistent `runtimeYear` and `buildYear`, and agreement between the active document's full path and the expected path. An empty or non-qualified path cannot produce `ready`.

A launch without `modelPath` is treated separately. A document is not required, so the absence of an active project does not by itself block readiness. Because `runtimeYear` is available only through an active document, this special case additionally compares the year evidence of the Revit executable with the bridge build year.

An already open PID without a launch tracker can also be checked. Since no expectations are stored, readiness is reported only when the active document itself proves the PID, consistent years, and a full path. When there is no project, the state remains `unknown` rather than a false `ready`.

Polling is sparse, with backoff up to 10 seconds, and each channel read-only command is limited to 5 seconds. While the UI thread is unresponsive or `RevitWindowProbe` sees a blocking dialog, new `ExternalEvent` commands are not sent. If a probe does not answer within its bounded wait, an additional 35 second pause is inserted before the next command so stale external events do not accumulate.

## startupTimeoutSeconds

`launch_revit` and `finish_revit_startup` accept optional `startupTimeoutSeconds` in the range 1–900 with a default of 120. `finish_revit_startup` can also select by `revitYear` or `processId`; pass `processId` when the target must be guaranteed. The timeout bounds the background startup-dialog closer during a slow load.

The automatic-click allowlist is narrow and does not cover arbitrary dialogs. It handles recognized add-in trust prompts and the ignore-and-continue button in a recognized unresolved-links dialog. It also handles the Viewer warning; for `launch_revit` this case applies only when Viewer mode is saved. The unresolved-links path has been validated in Revit 2022 and 2024. The license window is never closed automatically.
