# Reference

![Diagram showing how the MCP client connects through stdio to the Neuro server, then through 127.0.0.1 to the Revit add-in, and finally through the Revit API to Revit.](assets/neuro-workflow.svg)

Neuro Revit MCP 1.4.2 exposes exactly 46 MCP tools. The names below follow the `McpServerTool` registrations in [RevitTools.cs](../src/Neuro.RevitMcp.Server/RevitTools.cs), [StartupTools.cs](../src/Neuro.RevitMcp.Server/StartupTools.cs), [DiagnosticsTools.cs](../src/Neuro.RevitMcp.Server/DiagnosticsTools.cs), [ModelInspectionTools.cs](../src/Neuro.RevitMcp.Server/ModelInspectionTools.cs), and [TestScenarioTools.cs](../src/Neuro.RevitMcp.Server/TestScenarioTools.cs). Eleven of them were new in 1.4.0.

Version 1.4.1 is a maintenance release: descriptions of all 46 tools and their parameters are in English, while real Russian button labels and local responses are preserved; model snapshots and diffs use stable level ids; journal classification recognizes English and Russian markers without changing the Revit language; and JSON registration preserves existing host configuration more safely.

Version 1.4.2 is a server-only maintenance release compatible with the unchanged 1.4.1 add-in. It refines journal classification so `DBG_WARN` entries containing `fails` remain warnings, while `Family Dialog Bar : WM_WINDOWPOSCHANGING` and `DBG_INFO` dialog-resource noise is not treated as dialog evidence.

## Complete tool index

| Group | Exact tool names | Detailed guide |
| --- | --- | --- |
| Process, channel, and context — 11 | `list_revit_instances`<br>`launch_revit`<br>`get_revit_launch_mode`<br>`set_revit_launch_mode`<br>`finish_revit_startup`<br>`close_revit`<br>`kill_revit`<br>`set_read_only`<br>`get_bridge_info`<br>`inspect_revit_context`<br>`get_current_view_info` | [Process and context](#process-channel-and-context) |
| Startup readiness — 2 | `get_startup_status`<br>`wait_until_ready` | [Startup tools](startup-tools.md) |
| Process and journal diagnostics — 3 | `get_blocking_dialogs`<br>`get_revit_health`<br>`get_journal_errors` | [Diagnostic tools](diagnostic-tools.md) |
| Read-only model inspection — 5 | `inspect_element`<br>`query_elements`<br>`model_snapshot`<br>`model_diff`<br>`get_loaded_addins` | [Model inspection](model-inspection.md) |
| Model operations and export — 10 | `batch_set_parameters`<br>`batch_create_sheets`<br>`send_code_to_revit`<br>`batch_execute`<br>`get_operation_status`<br>`reset_document_pin`<br>`export_view_image`<br>`export_pdf`<br>`export_dwg`<br>`batch_export_sheets` | [Model operations](#model-operations-and-export) |
| UI automation — 14 | `ui_list_windows`<br>`ui_get_tree`<br>`ui_map`<br>`ui_get_state`<br>`ui_find`<br>`ui_wait_for`<br>`ui_batch`<br>`ui_click`<br>`ui_toggle`<br>`ui_select`<br>`ui_set_value`<br>`ui_scroll`<br>`ui_bring_into_view`<br>`ui_screenshot` | [UI automation](#ui-automation) |
| Plugin test scenarios — 1 | `run_test_scenario` | [Test scenarios](test-scenarios.md) |

## Process, channel, and context

| Tool | Behavior |
| --- | --- |
| `list_revit_instances` | Lists running Revit processes that have a live endpoint file. The response includes year, process id, port, and whether the process is the current default. |
| `launch_revit` | Starts Revit 2020–2027 in the saved Full or Viewer mode, optionally opens `modelPath`, and returns the new process id. `forceNewInstance` permits another copy of the same year. |
| `get_revit_launch_mode` | Returns the saved launch mode. |
| `set_revit_launch_mode` | Changes the mode used by later `launch_revit` calls without restarting an open Revit. |
| `finish_revit_startup` | Runs the restricted startup-dialog closer against an already running Revit. Pass `processId` when the target must be guaranteed. |
| `close_revit` | Sends a normal close to the selected Revit. `saveChanges` defaults to false, so the save prompt is answered without saving. |
| `kill_revit` | Forces the selected Revit process to exit without saving. Use only when the channel is dead or normal closing cannot proceed. |
| `set_read_only` | Enables or disables write protection in the selected process. Deletes, code execution, non-dry-run model writes, and state-changing UI actions are rejected while enabled. |
| `get_bridge_info` | Returns add-in version, compile-time Revit year, process id, Viewer state, and channel capabilities. |
| `inspect_revit_context` | Performs the fail-closed PID, runtime year, and full document path check described in [Context preflight](#context-preflight). |
| `get_current_view_info` | Returns active view name, type, scale, document title, document path, compile-time year, runtime year when available, and process id. |

`launch_revit` currently starts Revit with `/language RUS`, so the user interface of a launched instance is Russian regardless of the usual Revit language shortcut. This is material for manual use and for recognizing startup dialogs.

When several Revit processes are open, pass `processId`. `revitYear` is only a weaker discriminator because two copies of the same year can run side by side. After a successful ordinary channel call the server remembers that process as the sticky default. Read-only inspection, diagnostics, startup probes, and scenario-internal calls avoid changing that routing state.

A call launched without a model does not require a document for readiness. A call against an already open untracked process stays conservative when there is no active project or no full document path.

## Context preflight

`inspect_revit_context` requires all three identity inputs.

```json
{
  "processId": 12345,
  "expectedYear": 2024,
  "expectedDocumentPath": "C:\\Models\\Example.rvt"
}
```

`status` is `match` only when all of these checks pass.

- Exactly one live endpoint belongs to the requested process id.
- Both read commands answer from that same process id.
- `runtimeYear` from the running Revit agrees with `expectedYear`.
- The runtime year agrees with the add-in build year.
- The active document's full `PathName` agrees with `expectedDocumentPath` after path normalization.

The implementation uses only `get_bridge_info` and `get_current_view_info`. It does not change the sticky process, document pin, or read-only mode. Missing or non-qualified `PathName`, missing `runtimeYear` in an older add-in, contradictory year evidence, or an unproven process returns `unknown`. Proven disagreement returns `mismatch`. A document title or file name alone is never accepted as proof.

## Startup dialogs and readiness

`launch_revit` and `finish_revit_startup` accept `startupTimeoutSeconds` in the range 1–900 with a default of 120. `finish_revit_startup` can select a process by `processId` or `revitYear`; pass `processId` when the target must be guaranteed. The closer is limited to recognized add-in trust prompts, the Viewer warning, and the ignore-and-continue button in a recognized unresolved-links dialog. It does not close arbitrary dialogs. The unresolved-links path has been validated in Revit 2022 and 2024. During `launch_revit` the Viewer warning is closed only when Viewer mode is selected. A trust prompt is normally accepted through an explicit Always Load label, with a positional fallback in a trust-like dialog that names a DLL. License windows are left to the user.

A recorded `click` means only that `BM_CLICK` was sent. It does not prove that the dialog closed or that the underlying choice was accepted. Use the dialog events in `get_startup_status`, the journal evidence from `get_journal_errors`, and the final result of `wait_until_ready` to evaluate the outcome. The detailed readiness contract is in [startup-tools.md](startup-tools.md).

## Read-only model inspection

The five inspection tools are native read-only Revit API calls. They do not use `send_code_to_revit`, do not open transactions, do not write snapshot data to disk, and do not depend on the write-protection switch because they contain no write path. Every one requires an explicit positive `processId`, routes only to that process, and verifies that a successful answer is stamped with the requested PID.

- `inspect_element` returns a detailed element card with relationships and paginated instance and type parameters.
- `query_elements` returns compact paginated element rows with stable ordering and filter echo.
- `model_snapshot` stores a bounded in-memory fingerprint of a filtered scope for twenty minutes.
- `model_diff` compares two compatible snapshots or a snapshot with the current state of the same scope.
- `get_loaded_addins` reports loaded application descriptors, matched assemblies, Revit API assemblies, confidence, and visibility boundaries.

The full argument and result contract is in [model-inspection.md](model-inspection.md).

## Process and journal diagnostics

`get_blocking_dialogs`, `get_revit_health`, and `get_journal_errors` are server-side read-only probes. They do not use the Revit API, do not require a working add-in channel, do not press buttons, and do not change routing state. Every live probe requires an explicit positive PID belonging to a live process named `Revit`.

`get_revit_health` is a process-level summary rather than permission to mutate. Even a `running` status must still be followed by `inspect_revit_context` before model writes or UI actions. Journal reading is constrained to the real Revit journal directory for the proven year and includes confidence information for PID binding. The exact evidence model and limitations are in [diagnostic-tools.md](diagnostic-tools.md).

## Model operations and export

| Tool | Behavior |
| --- | --- |
| `batch_set_parameters` | Validates or writes parameter values from `updates` or CSV. `dryRun` defaults to true. A batch is limited to 1000 rows. |
| `batch_create_sheets` | Validates or creates sheets from `sheets` or CSV. `dryRun` defaults to true. A batch is limited to 500 rows. |
| `send_code_to_revit` | Runs a C# method body with `document`, `uiApplication`, and `uiDocument` in scope. The method must return a value. The add-in does not open a transaction around this code. |
| `batch_execute` | Runs up to 20 model mutation subcommands in one `TransactionGroup`. Success is assimilated into one undo step. Failure with `continueOnError` false rolls the whole group back. |
| `get_operation_status` | Returns `running`, the preserved completion response, or `unknown` for an operation id from a timeout receipt. |
| `reset_document_pin` | Releases the document binding for one process or for all processes after an intentional document switch. |
| `export_view_image` | Exports the active or selected view, sheet, or schedule to PNG through the Revit API. Viewer mode rejects this export. |
| `export_pdf` | Exports views or sheets to PDF on Revit 2022 and newer. `combine` can produce one PDF. |
| `export_dwg` | Exports views or sheets to DWG with one file per view. |
| `batch_export_sheets` | Exports all sheets or a selected sheet id list in one call. `format` is `pdf` by default and can be `dwg`. |

The supported mutation subcommands inside `batch_execute` are `batch_set_parameters`, `batch_create_sheets`, `delete_element`, and `send_code_to_revit`. Nested `batch_execute` and `ui_*` subcommands are rejected. The current implementation does not enforce a positive allowlist for every other non-UI channel command, so the four-command list is the supported contract rather than a complete description of dispatcher behavior.

`send_code_to_revit` is powerful but coarse. Write protection rejects the whole tool while read-only mode is enabled, even when a particular piece of code only reads. Prefer the native inspection tools for read-only work.

Views with `CanBePrinted` false fail export. Filter view templates and legends out of id lists before calling PDF or DWG export. PDF export is unavailable before Revit 2022. Large exports should use a larger explicit `timeoutSeconds` where the schema offers it.

## UI automation

These tools drive WPF windows inside the Revit process, including plugin windows, and capture pixels from the screen or Revit windows.

| Tool | Behavior |
| --- | --- |
| `ui_list_windows` | Lists top-level windows of the selected Revit process with handles, titles, control types, and bounds. |
| `ui_get_tree` | Returns a bounded UI Automation tree. Trees can be very large, so this is a fallback rather than the normal reconnaissance tool. |
| `ui_map` | Returns a flat compact map of interactive controls with pagination and control-type filtering. This is the primary reconnaissance tool. |
| `ui_get_state` | Returns state, value, toggle, selection, and scroll information for one control handle. |
| `ui_find` | Finds one control by automation id, name, control type, and optional window title. |
| `ui_wait_for` | Polls for a control on the Revit UI thread, so a long wait can occupy that thread. The maximum wait is 30 seconds. |
| `ui_batch` | Runs ordered UI steps in one call. Supported actions are find, state, click, toggle, select, setValue, scroll, bringIntoView, wait, delay, and screenshot. |
| `ui_click` | Invokes a control, with selection, toggle, and coordinate fallbacks. Write protection rejects it. |
| `ui_toggle` | Toggles a check box or radio button. Write protection rejects it. |
| `ui_select` | Selects an item in a list or combo box. Write protection rejects it. |
| `ui_set_value` | Sets a value through ValuePattern. Write protection rejects it. |
| `ui_scroll` | Scrolls a control through ScrollPattern. |
| `ui_bring_into_view` | Moves a control into the visible area when the control supports it. |
| `ui_screenshot` | Writes a PNG of a control, a window, the main Revit window, the whole screen, or a screen rectangle. It also works in Viewer mode. |

Handles are snapshot references and should be used immediately. `ui_batch` can store a handle with `storeAs` and reference it later in the same batch as `handle:"@name"`. `useLastHandle` refers to the previous successful handle-returning step. Read actions run on the Revit UI thread. `ui_click`, `ui_toggle`, `ui_select`, `ui_set_value`, `ui_scroll`, `ui_bring_into_view`, and `ui_batch` run on a dedicated UI automation thread because invoking a control from the Revit UI thread can deadlock.

`ui_batch` is sequential, not transactional. A later failure does not roll back earlier clicks or value changes. `stopOnError` defaults to true.

## Plugin test scenarios

`run_test_scenario` executes a validated allowlist of context, UI assertion, UI action, element count, and category count steps in one explicitly confirmed process. `processId`, `expectedYear`, `expectedDocumentPath`, and non-empty `steps` are mandatory. UI action packages also require `allowUiActions` true.

The runner revalidates context through `inspect_revit_context`, rejects mismatched or unknown context, validates the entire plan before the first live call, stops on the first failed step, and never treats an unproven context as success. Details and a complete JSON example are in [test-scenarios.md](test-scenarios.md).

## Reliability and security boundaries

Several long-running tools expose `timeoutSeconds` in their schema. The server clamps the budget to 1–900 seconds and otherwise uses 180 seconds. When the wait expires the server returns `timedOut` true with an `operationId`. The operation may still be running inside Revit. Never repeat a mutation blind after such a receipt. Call `get_operation_status` with that id first. The add-in keeps the last 200 operation records in memory and answers status requests without waiting for a busy UI-thread queue.

Mutating model commands pin to the document of the first successful write. If the user switches the active document, later writes are rejected rather than landing in the wrong model. `reset_document_pin` is the explicit way to bind the next write to the newly active document.

Every Revit instance writes a random channel token into its instance file. The server reads that token and sends it with every loopback request. Requests without the matching token are rejected. Server 1.4.2 is compatible with the unchanged 1.4.1 add-in; otherwise pair server and add-in versions from the same deployment. Older servers before token support cannot drive a token-checking add-in.

Element coordinates and bounding boxes returned by the add-in are millimeters. Parameter values can be either raw Revit internal units or formatted user-facing values depending on the field.

## Commands that are not separate MCP tools

The add-in still contains internal channel handlers named `get_selected_elements`, `get_current_view_elements`, `ai_element_filter`, `analyze_model_statistics`, `query_stored_data`, `get_model_warnings`, and `delete_element`. They are not registered as separate MCP tools in the 1.4.2 server and therefore are not part of the 46-tool index.

Two of these handlers are used internally by `run_test_scenario`. `ai_element_filter` backs capped `elementCount` checks and `analyze_model_statistics` backs exact `categoryCount` checks. `delete_element` is supported as a mutation subcommand inside `batch_execute`. Do not document or invoke any of these internal names as direct MCP tools unless the server later registers them explicitly.

## Build and package

```powershell
dotnet build src\Neuro.RevitMcp.Server\Neuro.RevitMcp.Server.csproj -c Release
dotnet build src\Neuro.RevitMcp.Addin\Neuro.RevitMcp.Addin.csproj -c Release.R24 -p:DeployAddin=false
dotnet test tests\Neuro.RevitMcp.Tests\Neuro.RevitMcp.Tests.csproj -c Release
```

Year-specific add-in configurations are `Release.R20` through `Release.R27`. The add-in project enables deployment by default, so a normal development build can copy the add-in into `%AppData%\Autodesk\Revit\Addins\<year>` through the Revit SDK build integration. The release packaging script explicitly disables that deploy step while building the redistributable payloads.

The canonical package command is

```powershell
powershell -ExecutionPolicy Bypass -File .\install\package.ps1
```

It builds every year-specific add-in configuration, publishes the self-contained Windows server, removes PDB files from the staged output, copies license files and `install.ps1`, and writes `dist\Neuro.RevitMcp-win-x64.zip`. `-SkipBuild` only reuses existing build output and does not make missing output valid.

The SDK pin is in `global.json`. The server targets .NET 8 and is published self-contained for Windows x64. The packaged installer does not require the user to install the .NET SDK.

## Installer behavior

`install.ps1` expects `server` and `Addins` folders next to itself in the expanded archive. It refuses to install into the standard add-in root while Revit is running. Without `-Years`, it selects installed Revit versions 2020–2027 for which the archive contains matching payloads.

The script copies the server to `%LocalAppData%\Neuro\RevitMcp\server` by default and writes a reusable fragment at `%LocalAppData%\Neuro\RevitMcp\mcp.json`. Registration flags merge the `neuro-revit` entry into these host files.

| Flag | Default host file |
| --- | --- |
| `-RegisterCursor` | `%USERPROFILE%\.cursor\mcp.json` |
| `-RegisterDevin` | `%APPDATA%\devin\mcp_config.json` |
| `-RegisterCodex` | `%USERPROFILE%\.codex\config.toml` |
| `-RegisterAll` | All three files above |

JSON registration preserves unrelated top-level settings, other entries under `mcpServers`, and other fields in an existing `neuro-revit` entry while updating that entry's command. If a JSON host file cannot be parsed, registration is refused and the existing file is not overwritten. Back up host configuration files before using registration flags. Codex registration edits the server section in place and otherwise preserves the TOML lines. The former duplicate trailing TOML section without `command` is no longer emitted; other TOML settings are unchanged.

## Server process

The MCP host starts one server process per session and keeps it alive over stdio. Replacing files does not update a running process. Current server versions watch the deployed server assembly and exit after replacement is detected; the host starts a fresh process from the new files on the next call. Servers older than v1.2.0 do not watch themselves and need a manual restart of the server or host.

## Files on the machine

| Path | Contents |
| --- | --- |
| `%LocalAppData%\Neuro\RevitMcp\launch.json` | Saved launch mode. `viewer` true starts Viewer mode. |
| `%LocalAppData%\Neuro\RevitMcp\server` | Installed MCP server files. |
| `%LocalAppData%\Neuro\RevitMcp\mcp.json` | Reusable host registration fragment written by the installer. |
| `%LocalAppData%\Neuro\RevitMcp\instances` | One JSON file per live Revit process with process id, year, port, and channel token. |
| `%LocalAppData%\Neuro\RevitMcp\logs\addin.log` | Add-in log. |
| `%TEMP%\NeuroRevitMcp\screenshots` | Default PNG output when a screenshot path is empty. |

Instance files contain the channel token and should be treated as sensitive local configuration. Model snapshots remain in memory inside the Revit process and are not written to this folder.
