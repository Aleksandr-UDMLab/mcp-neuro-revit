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

- Drive a plugin WPF window: find a control, click, type, and read its state.
- Take a screenshot of a plugin window, a control, or the Revit window.
- Start with Revit. No command inside Revit has to be switched on.
- Work with several open Revit processes at once, including two copies of the same year.
- Read the active view, the selection, warnings, and element data.
- Write parameters, create sheets, delete elements, and run C# in the open document.

Parameter and sheet edits stay in a dry run until `dryRun` is false.
`launch_revit` starts Revit in Viewer mode.
View export through the Revit API is unavailable in Viewer mode.
A screenshot of the window still works.

Tool names and arguments are in the [reference](docs/reference.md).

## Connect

Windows x64 and Revit 2020–2027.
The .NET SDK is not required.

1. Close Revit.
2. Download [Neuro.RevitMcp-win-x64.zip](https://github.com/Aleksandr-UDMLab/mcp-neuro-revit/releases/latest/download/Neuro.RevitMcp-win-x64.zip).
3. Expand the zip and open the `Neuro.RevitMcp` folder.
4. Install the add-in and register the server in Cursor:

```powershell
powershell -ExecutionPolicy Bypass -File .\install.ps1 -RegisterCursor
```

The script copies the add-in into each installed Revit and adds `neuro-revit` to Cursor.

5. Start Revit and allow the unsigned add-in.
6. Restart Cursor.
7. `get_bridge_info` returns the add-in version and the Revit year when the channel is open.

## License

The code is under the [Apache License 2.0](LICENSE).
[NOTICE](NOTICE) names Aleksandr Kazantsev as the author and UDM-Lab as the co-author.
A copy or a derivative work keeps that notice.
