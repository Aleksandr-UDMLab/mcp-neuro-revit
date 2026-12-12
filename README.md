# Neuro Revit MCP

Neuro Revit MCP is a Model Context Protocol server for developing Revit plugins.
It drives WPF windows of plugins inside Autodesk Revit and takes screenshots from Revit.
The same server reads the open model and applies model changes for Revit 2020–2027.

```mermaid
flowchart LR
  client["MCP client"]
  server["Server"]
  addin["Revit add-in"]
  revit["Revit"]
  client -->|stdio| server
  server -->|127.0.0.1| addin
  addin -->|Revit API| revit
```

## What it can do

- Drive a plugin WPF window inside the Revit process: find a control, click, type, toggle, and wait until it appears.
- Scout a window in one call with `ui_map` — a flat compact list of interactive controls instead of a huge tree.
- Run a whole UI scenario in one call with `ui_batch`: find, click, toggle, select, type, and wait as named steps.
- Run atomic model mutations with `batch_execute`: one undo step on success, full rollback on error.
- Export sheets and views to PDF and DWG (`export_pdf`, `export_dwg`, `batch_export_sheets`).
- Survive timeouts safely: a timed-out call returns an operation id, and `get_operation_status` reconciles the final result instead of blind retries.
- Stay in the right document: mutating commands pin to the document of the first write and reject writes after an unexpected document switch.
- Refuse impostors: every Revit instance requires its per-instance channel token.
- Take a pixel screenshot of that window, one control, or the Revit window. The screenshot still works while Revit runs in Viewer mode.
- Launch Revit in the mode saved at installation and close the add-in trust prompt.
- Open the channel when Revit starts. No ribbon command has to be switched on.
- Attach to several running Revit processes at once, including two copies of the same year.
- Read the model. Parameter and sheet edits stay in a dry run until `dryRun` is false. `set_read_only` blocks writes and interface actions that change a control.

Tool names and arguments are in the [reference](docs/reference.md).

## Connect

Windows x64 and Revit 2020–2027.
The .NET SDK is not required.

1. Close Revit.
2. Download [Neuro.RevitMcp-win-x64.zip](https://github.com/Aleksandr-UDMLab/mcp-neuro-revit/releases/latest/download/Neuro.RevitMcp-win-x64.zip).
3. Expand the zip and open the `Neuro.RevitMcp` folder.
4. Install the add-in and register the server in your MCP host:

```powershell
powershell -ExecutionPolicy Bypass -File .\install.ps1 -RegisterAll
```

The script copies the add-in into each installed Revit and registers `neuro-revit` in the hosts you choose:
`-RegisterCursor` for Cursor (`~\.cursor\mcp.json`), `-RegisterDevin` for Devin (`%AppData%\devin\mcp_config.json`), `-RegisterCodex` for Codex (`~\.codex\config.toml`), `-RegisterAll` for all three.
Registration merges into the existing config: other MCP servers stay untouched.
In a console it asks once: full Revit or Viewer. The answer is saved.
Pass `-LaunchMode Full` or `-LaunchMode Viewer` to set that answer without a prompt.
`set_revit_launch_mode` changes the saved mode later.

5. Start Revit and allow the unsigned add-in.
6. Restart the MCP host you registered.
7. `get_bridge_info` returns the add-in version and the Revit year when the channel is open.

## License

The code is under the [Apache License 2.0](LICENSE).
[NOTICE](NOTICE) names Aleksandr Kazantsev as the author and UDM-Lab as the co-author.
A copy or a derivative work keeps that notice.
