# Neuro Revit MCP

Neuro Revit MCP is a Model Context Protocol server and an add-in for Autodesk Revit 2020–2027.
An MCP client on Windows reads the open model, drives the Revit interface, and changes the model through a local add-in.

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

- Read the active view, the selection, warnings, and element data.
- Write parameters, create sheets, delete elements, and run C# in the open document.
- Click, read, and screenshot the Revit interface.
- Start Revit, and choose one copy when several are open.

Parameter and sheet edits stay in a dry run until `dryRun` is false.
`launch_revit` starts Revit in Viewer mode.
View export through the Revit API is unavailable in Viewer mode.
A screenshot of the window still works.

Tool names and arguments are in the [reference](docs/reference.md).

## Connect

Close Revit.
The machine needs Windows x64 and an installed Revit.
The .NET SDK is not required.

```powershell
$dest = Join-Path $env:TEMP 'Neuro.RevitMcp-install'
New-Item -ItemType Directory -Force -Path $dest | Out-Null
Invoke-WebRequest -Uri 'https://github.com/Aleksandr-UDMLab/mcp-neuro-revit/releases/latest/download/Neuro.RevitMcp-win-x64.zip' -OutFile (Join-Path $dest 'Neuro.RevitMcp-win-x64.zip')
Expand-Archive -Force -Path (Join-Path $dest 'Neuro.RevitMcp-win-x64.zip') -DestinationPath $dest
Set-Location (Join-Path $dest 'Neuro.RevitMcp')
powershell -ExecutionPolicy Bypass -File .\install.ps1 -RegisterCursor
```

The script installs the add-in for each Revit found under `C:\Program Files\Autodesk` and registers `neuro-revit` in Cursor.
Start Revit, allow the unsigned add-in, and restart the MCP client.
`get_bridge_info` returns the add-in version and the Revit year when the channel is open.

## License

The code is under the [Apache License 2.0](LICENSE).
[NOTICE](NOTICE) names Aleksandr Kazantsev as the author and UDM-Lab as the co-author.
A copy or a derivative work keeps that notice.
