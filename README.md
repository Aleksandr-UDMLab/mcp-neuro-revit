# Neuro Revit MCP

Neuro Revit MCP is an MCP for Revit.
The repository contains a Model Context Protocol server and an Autodesk Revit add-in for Revit 2020 through 2027.
An MCP client on Windows starts the server over standard input and output.
The server forwards each tool call to the add-in on `127.0.0.1`.
The add-in reads the open model, operates the Revit interface, and applies changes inside the Revit process.

```mermaid
flowchart LR
  client["MCP client"]
  server["Neuro.RevitMcp.Server"]
  addin["Revit add-in"]
  revit["Autodesk Revit"]
  client -->|stdio| server
  server -->|"TCP 127.0.0.1"| addin
  addin -->|"Revit API"| revit
```

## Call path

The add-in opens a loopback port when Revit starts and writes the port to an instance file.
The server reads that file, selects one Revit process, and sends one JSON line per call.
Model tools run on the Revit API thread through an external event.
Interface tools run in the add-in process and stay outside the Revit API context.

```mermaid
sequenceDiagram
  participant Client as MCP client
  participant Server as Server
  participant Addin as Add-in
  participant Revit as Revit
  Client->>Server: tool call
  Server->>Addin: JSON request
  Addin->>Revit: external event
  Revit-->>Addin: API result
  Addin-->>Server: JSON response
  Server-->>Client: tool result
```

## Requirements

A release install requires Windows x64 and Autodesk Revit 2020 through 2027.
A build from source requires the .NET SDK declared in `global.json`.
The pin is SDK 10.0.100, with roll-forward to a later major version.
An MCP client launches the server on standard input and output.

## Install

The latest release attaches `Neuro.RevitMcp-win-x64.zip`.
The archive contains `server`, `Addins\<year>` for Revit 2020 through 2027, and `install.ps1`.
The release install does not require the .NET SDK.

Close every running Revit.
Download the archive from the [latest release](https://github.com/Aleksandr-UDMLab/mcp-neuro-revit/releases/latest) and expand it.
Run `install.ps1` from the expanded `Neuro.RevitMcp` folder.

```powershell
$dest = Join-Path $env:TEMP 'Neuro.RevitMcp-install'
New-Item -ItemType Directory -Force -Path $dest | Out-Null
$zip = Join-Path $dest 'Neuro.RevitMcp-win-x64.zip'
Invoke-WebRequest -Uri 'https://github.com/Aleksandr-UDMLab/mcp-neuro-revit/releases/latest/download/Neuro.RevitMcp-win-x64.zip' -OutFile $zip
Expand-Archive -Force -Path $zip -DestinationPath $dest
Set-Location (Join-Path $dest 'Neuro.RevitMcp')
powershell -ExecutionPolicy Bypass -File .\install.ps1 -RegisterCursor
```

The same commands are the procedure an automated agent runs.
`install.ps1` copies `Addins\<year>` into `%AppData%\Autodesk\Revit\Addins\<year>` for each year that has both a payload and `C:\Program Files\Autodesk\Revit <year>\Revit.exe`.
`-Years 2024` installs that year from the archive and skips the Revit.exe check.
The script copies `server` to `%LocalAppData%\Neuro\RevitMcp\server`.
The script writes the server command to `%LocalAppData%\Neuro\RevitMcp\mcp.json`.
`-RegisterCursor` adds the `neuro-revit` entry to `%USERPROFILE%\.cursor\mcp.json` and keeps every other server entry in that file.
The server command is `%LocalAppData%\Neuro\RevitMcp\server\Neuro.RevitMcp.Server.exe`.

```json
{
  "mcpServers": {
    "neuro-revit": {
      "command": "C:\\Users\\Example\\AppData\\Local\\Neuro\\RevitMcp\\server\\Neuro.RevitMcp.Server.exe"
    }
  }
}
```

Start Revit.
The add-in has no ribbon button.
Revit shows a security prompt the first time it loads this unsigned add-in.
Confirm the load.
Restart the MCP client after `mcp.json` changes.
`get_bridge_info` returns the add-in version and the Revit year when the channel is open.

## Repository

| Path | Role |
| --- | --- |
| `src/Neuro.RevitMcp.Server` | Model Context Protocol server. |
| `src/Neuro.RevitMcp.Addin` | Revit add-in. One build configuration per Revit year. |
| `src/Neuro.RevitMcp.Wire` | Shared message types for the server and the add-in. |
| `tests/Neuro.RevitMcp.Tests` | Tests for the shared library. |
| `install/install.ps1` | Installs a release archive and can register the Cursor MCP entry. |

`Neuro.RevitMcp.slnx` maps `Debug` and `Release` to Revit 2024.
`Debug.R20` through `Debug.R27`, and `Release.R20` through `Release.R27`, build the matching Revit year.
The server and the shared library build as `Debug` or `Release` for every Revit year.

## Build

```powershell
dotnet build Neuro.RevitMcp.slnx -c Release
dotnet build Neuro.RevitMcp.slnx -c Release.R25
dotnet test Neuro.RevitMcp.slnx -c Release
```

`Release` builds the add-in for Revit 2024.
`Release.R25` builds the add-in for Revit 2025.
The test project runs under `Debug` and `Release`.

`DeployAddin` is enabled.
A source build copies the add-in into `%AppData%\Autodesk\Revit\Addins\<year>`.

## Tools

[`RevitTools.cs`](src/Neuro.RevitMcp.Server/RevitTools.cs) declares the arguments of each tool.

### Session

| Tool | Behavior |
| --- | --- |
| `list_revit_instances` | Lists Revit processes that have an open channel. |
| `launch_revit` | Starts Revit 2020–2027 with `/viewer` and `/language RUS`, and can open a model file. |
| `finish_revit_startup` | Closes the add-in trust prompt and the Viewer warning on a Revit process that is already running. |
| `set_read_only` | Enables or disables writes for the selected Revit process. |
| `get_bridge_info` | Returns the add-in version, the Revit year, Viewer mode, and the channel capabilities. |

### Model

| Tool | Behavior |
| --- | --- |
| `get_current_view_info` | Returns the active view. |
| `get_selected_elements` | Returns the current selection. |
| `get_current_view_elements` | Returns elements on the active view. |
| `ai_element_filter` | Filters elements by category and an optional bounding box. |
| `analyze_model_statistics` | Returns category counts and levels. |
| `query_stored_data` | Returns extensible storage for the document or one element. |
| `get_model_warnings` | Returns warnings stored on the active document. |
| `export_view_image` | Exports a view, a sheet, or a schedule to PNG through the Revit API. |
| `batch_set_parameters` | Checks or writes parameter values from a row list or CSV. |
| `batch_create_sheets` | Checks or creates sheets from a row list or CSV. |
| `delete_element` | Deletes elements by id in one Revit transaction. |
| `send_code_to_revit` | Runs a C# method body in the open document. |

`batch_set_parameters` and `batch_create_sheets` default to `dryRun` true.
A dry run checks the rows and leaves the model unchanged.
`export_view_image` returns an error while Revit runs in Viewer mode.
`ui_screenshot` captures the pixels on screen in that same session.
`send_code_to_revit` receives `document`, `uiApplication`, and `uiDocument`, and the method body returns a value.
The add-in opens no transaction around that code.

### Interface

| Tool | Behavior |
| --- | --- |
| `ui_list_windows` | Lists top-level windows of the Revit process. |
| `ui_get_tree` | Returns the UI Automation tree of one window. |
| `ui_get_state` | Returns the state of one control. |
| `ui_find` | Finds a control by automation id, name, or control type. |
| `ui_wait_for` | Repeats the find until the control appears or the timeout ends. |
| `ui_click` | Invokes a control. |
| `ui_toggle` | Toggles a check box or a radio button. |
| `ui_select` | Selects an item in a list or a combo box. |
| `ui_set_value` | Sets a text value on a control. |
| `ui_scroll` | Scrolls a control. |
| `ui_bring_into_view` | Moves a control into the visible area. |
| `ui_screenshot` | Writes a PNG of a control, the Revit window, the screen, or a rectangle. |

## Sessions

A tool call names `revitYear` or `processId` when more than one Revit process has an open channel.
`list_revit_instances` returns both values.
Element coordinates in tool results are millimeters.

## Read-only mode

`set_read_only` with `enabled` true rejects model writes and interface actions that change a control.
Reads, screenshots, and scrolling remain available.
A batch tool with `dryRun` true still returns the check result.

## Local files

| Path | Contents |
| --- | --- |
| `%LocalAppData%\Neuro\RevitMcp\instances` | One JSON file per live Revit process: process id, year, and port. |
| `%LocalAppData%\Neuro\RevitMcp\logs\addin.log` | Add-in log. |
| `%TEMP%\NeuroRevitMcp\screenshots` | PNG output when a screenshot tool receives an empty file path. |

## License

The code is under the [Apache License 2.0](LICENSE).
[NOTICE](NOTICE) names Aleksandr Kazantsev as the author and UDM-Lab as the co-author.
A copy or a derivative work keeps that notice with the attribution text.
