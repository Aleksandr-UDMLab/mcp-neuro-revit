![Neuro Revit MCP — local Revit automation for add-in developers](docs/assets/neuro-hero.svg)

# Neuro Revit MCP

Neuro Revit MCP is a Windows companion for Revit add-in developers. It pairs a local Model Context Protocol server with a Revit add-in so an MCP client can inspect models, exercise WPF plugin windows, capture visual evidence, and run bounded validation in Revit 2020–2027.

[Download Windows x64](https://github.com/Aleksandr-UDMLab/mcp-neuro-revit/releases/latest/download/Neuro.RevitMcp-win-x64.zip) · [SHA-256](https://github.com/Aleksandr-UDMLab/mcp-neuro-revit/releases/latest/download/Neuro.RevitMcp-win-x64.zip.sha256) · [Quick start](#quick-start) · [46-tool guide](docs/reference.md) · [v1.4.2 release notes](docs/releases/v1.4.2.md)

The current package contains server 1.4.2 and add-in 1.4.1. The server exposes 46 tools and communicates with Revit through a token-checked loopback channel.

## Quick start

### Install the package

You need Windows x64 and an installed Revit 2020–2027. The packaged server is self-contained, so the .NET SDK is not required.

1. Close Revit.
2. Download [Neuro.RevitMcp-win-x64.zip](https://github.com/Aleksandr-UDMLab/mcp-neuro-revit/releases/latest/download/Neuro.RevitMcp-win-x64.zip) · [SHA-256](https://github.com/Aleksandr-UDMLab/mcp-neuro-revit/releases/latest/download/Neuro.RevitMcp-win-x64.zip.sha256).
3. Before expanding or installing, compare the archive hash from the download directory.

```powershell
Get-FileHash .\Neuro.RevitMcp-win-x64.zip -Algorithm SHA256
```

4. Expand the archive and open the `Neuro.RevitMcp` folder.
5. Run the installer.

```powershell
powershell -ExecutionPolicy Bypass -File .\install.ps1 -LaunchMode Full
```

Use `-LaunchMode Viewer` when Revit should start in Viewer mode. The choice is saved in `%LocalAppData%\Neuro\RevitMcp\launch.json` and can be changed later with `set_revit_launch_mode`. The launcher starts Revit with `/language RUS`, so instances opened through `launch_revit` use the Russian interface.

The installer copies the add-in for every detected Revit year unless `-Years` narrows the list. Without a registration flag it only writes its reusable MCP entry fragment to `%LocalAppData%\Neuro\RevitMcp\mcp.json`.

### Register an MCP host

Host registration is opt-in. The `-RegisterCursor`, `-RegisterDevin`, `-RegisterCodex`, and `-RegisterAll` flags can be included in the initial install command when the installer should update host configuration.

Back up existing host configuration before using registration flags.

```powershell
powershell -ExecutionPolicy Bypass -File .\install.ps1 -RegisterAll -LaunchMode Full
```

JSON registration preserves unrelated top-level settings, other entries under `mcpServers`, and other fields in an existing `neuro-revit` entry while updating that entry's command. Malformed JSON is refused without overwriting the file. Codex registration edits its TOML server section in place. If the install path contains an apostrophe, configure the Codex TOML entry manually instead of using `-RegisterCodex` or `-RegisterAll`. The exact file locations and merge rules are in the [installer reference](docs/reference.md#installer-behavior).

After installation, start Revit and allow the unsigned add-in only if you trust the package and its source. Loading any Revit add-in gives it significant access inside Revit. Restart the MCP host so it starts the newly installed server. The add-in opens its loopback channel during Revit startup, and no ribbon command is required.

### First read-only prompt

Start with a narrow request that keeps the agent away from writes and UI actions.

> Open `C:\Models\Example.rvt` in Revit 2024, wait until that exact process is ready, verify the runtime year and full document path, then inspect the model without editing it. Use `query_elements` for a small page of walls and `inspect_element` for one selected element. Do not use `send_code_to_revit`, mutating batch tools, or UI actions.

### Concrete read-only sequence

When `C:\Models\Example.rvt` exists and Revit 2024 is installed, the underlying tool sequence looks like this. The process id `48212` only shows the required argument shape. Replace it with the actual `processId` returned by `launch_revit`.

Call `launch_revit`.

```json
{
  "year": 2024,
  "modelPath": "C:\\Models\\Example.rvt"
}
```

Wait for the returned process with `wait_until_ready`.

```json
{
  "processId": 48212,
  "timeoutSeconds": 120
}
```

Verify the process, runtime year, and exact document path with `inspect_revit_context`.

```json
{
  "processId": 48212,
  "expectedYear": 2024,
  "expectedDocumentPath": "C:\\Models\\Example.rvt"
}
```

Continue only when the context status is `match`. Then inspect a bounded page of walls with `query_elements`.

```json
{
  "processId": 48212,
  "category": "OST_Walls",
  "limit": 10
}
```

For one element returned by that query, pass its id as a string to `inspect_element`.

```json
{
  "processId": 48212,
  "elementId": "<id returned by query_elements>",
  "parameterLimit": 50
}
```

No output is assumed here. The agent should use the actual returned process id and element ids. This sequence uses native read-only inspection tools and does not use `send_code_to_revit`.

## Capabilities map

| Area | Use it for | Details |
| --- | --- | --- |
| Process, channel, and context | Launch or select Revit, prove PID, year, and document path, control lifecycle and read-only mode | [Reference](docs/reference.md#process-channel-and-context) |
| Startup readiness | Follow startup stages and wait without guessing from process existence | [Startup tools](docs/startup-tools.md) |
| Process and journal diagnostics | Inspect blocking-dialog candidates, process health, and bounded journal evidence | [Diagnostic tools](docs/diagnostic-tools.md) |
| Read-only model inspection | Query elements, read parameters, compare snapshots, and inventory loaded add-ins | [Model inspection](docs/model-inspection.md) |
| Model operations and export | Validate or perform bounded writes, reconcile timed-out work, and export views or sheets | [Reference](docs/reference.md#model-operations-and-export) |
| UI automation | Map WPF controls, perform explicit UI steps, and capture screenshots | [Reference](docs/reference.md#ui-automation) |
| Plugin test scenarios | Repeat small validated smoke tests in one confirmed Revit process | [Test scenarios](docs/test-scenarios.md) |

The exact names and contracts of all 46 tools are indexed in the [reference](docs/reference.md).

## Architecture

![Neuro Revit MCP architecture and workflow](docs/assets/neuro-workflow.svg)

The MCP host starts the server over stdio. The server launches or selects a Revit process and communicates with the add-in over loopback using the per-instance channel token. Startup probes, diagnostics, read-only inspection, model operations, UI automation, and test scenarios are separate tool families with different risk boundaries.

## Safety and risk boundaries

- Live diagnostic, startup, inspection, and scenario tools require an explicit positive `processId` and fail closed instead of falling back to another Revit process.
- The add-in listens only on `127.0.0.1`, and every request carries the random per-instance channel token.
- `batch_set_parameters` and `batch_create_sheets` default to `dryRun` true. A second call with `dryRun` false is required before either one writes.
- `batch_execute` groups supported model mutations into one undo step and rolls the group back after a failure when `continueOnError` is false.
- `send_code_to_revit` executes C# inside Revit. It can inspect or change the model and is rejected while read-only mode is enabled. Prefer the native inspection tools for read-only work.
- UI clicks, toggles, selection, and value changes are real actions in the live desktop. They are not transactional, and read-only mode rejects state-changing UI actions.
- A timed-out call returns an operation id. Reconcile it with `get_operation_status` before retrying a mutation.
- Mutating commands pin to the document of the first write. Use `reset_document_pin` only after an intentional document switch.
- `close_revit` closes without saving by default. `kill_revit` discards all unsaved work and is only a last resort.
- Revit Viewer cannot export project data through the Revit API. Pixel screenshots still work there.

## Build from source

The source build uses the .NET SDK pinned in `global.json`, year-specific `Release.R20` through `Release.R27` configurations, and the packaging script in `install`. Build, test, packaging, deployment, and installed-file details are maintained in the [reference](docs/reference.md#build-and-package).

## License and credits

The code is under the [Apache License 2.0](LICENSE). [NOTICE](NOTICE) names Aleksandr Kazantsev as the author and UDM-Lab as the co-author, and that notice must remain with copies and derivative works.
