# Reference

[`RevitTools.cs`](../src/Neuro.RevitMcp.Server/RevitTools.cs) declares the arguments of each tool.

## Session

| Tool | Behavior |
| --- | --- |
| `list_revit_instances` | Lists Revit processes that have an open channel. |
| `launch_revit` | Starts Revit 2020–2027 in the saved mode and can open a model file. |
| `get_revit_launch_mode` | Returns the saved launch mode. |
| `set_revit_launch_mode` | Saves full Revit or Viewer for later launches. |
| `finish_revit_startup` | Closes the add-in trust prompt and the Viewer warning on a running Revit. |
| `set_read_only` | Enables or disables writes for the selected Revit process. |
| `get_bridge_info` | Returns the add-in version, the Revit year, Viewer mode, and the channel capabilities. |

## Model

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
`send_code_to_revit` receives `document`, `uiApplication`, and `uiDocument`.
The method body returns a value.
The add-in opens no transaction around that code.
Element coordinates in tool results are millimeters.
The add-in opens its channel in `OnStartup`.
A separate command inside Revit is not required.
A call names `revitYear` or `processId` when more than one Revit process has an open channel.
Two copies of the same year stay distinct by process id.
`launch_revit` accepts `forceNewInstance` when that year is already running.
`launch_revit` uses the mode in `%LocalAppData%\Neuro\RevitMcp\launch.json`.
Installation asks for that mode once.
`set_revit_launch_mode` replaces the saved mode.
`viewer` true in that file starts Viewer mode.
A license window is left for the person.

`set_read_only` with `enabled` true rejects model writes and interface actions that change a control.
Reads, screenshots, and scrolling remain available.
A batch tool with `dryRun` true still returns the check result.

## Interface

These tools drive WPF windows in the Revit process, including a plugin window, and capture screenshots from Revit.

| Tool | Behavior |
| --- | --- |
| `ui_list_windows` | Lists top-level windows of the Revit process. |
| `ui_get_tree` | Returns the UI Automation tree of one window. Deep trees are large; prefer `ui_map`. |
| `ui_map` | Flat compact map of interactive controls of a window or subtree: handle, automationId, state. Paginate with `maxItems`/`skip`, filter with `controlTypes`. Primary reconnaissance tool. |
| `ui_get_state` | Returns the state of one control. |
| `ui_find` | Finds a control by automation id, name, or control type. |
| `ui_wait_for` | Repeats the find until the control appears or the timeout ends. |
| `ui_batch` | Runs a list of UI steps in one call: find, click, toggle, select, setvalue, state, wait, delay, scroll, bringintoview, screenshot. Steps reference earlier results with `storeAs` and `handle:"@name"`. Stops on the first error unless `stopOnError` false. |
| `ui_click` | Invokes a control; falls back to SelectionItem for radio buttons and list items, then to Toggle, then to the mouse. |
| `ui_toggle` | Toggles a check box or a radio button. |
| `ui_select` | Selects an item in a list or a combo box. |
| `ui_set_value` | Sets a text value on a control. |
| `ui_scroll` | Scrolls a control. |
| `ui_bring_into_view` | Moves a control into the visible area. |
| `ui_screenshot` | Writes a PNG of a control, the Revit window, the screen, or a rectangle. |

Reads (`ui_find`, `ui_map`, `ui_get_tree`, `ui_get_state`, `ui_list_windows`, `ui_screenshot`) run on the Revit UI thread. Mutating actions and `ui_batch` run on a dedicated UI automation thread: `InvokePattern` called from the Revit UI thread deadlocks, because UI Automation marshals the invoke back onto the same thread. An invoke returns after the control finishes processing, so a slow click (ribbon tab, plugin window open) is normal work, not a hang.


## Build

```powershell
dotnet build Neuro.RevitMcp.slnx -c Release
dotnet test Neuro.RevitMcp.slnx -c Release
```

`Release` builds the add-in for Revit 2024.
`Release.R20` through `Release.R27` build the matching year.
A source build copies the add-in into `%AppData%\Autodesk\Revit\Addins\<year>`.
The .NET SDK pin is in `global.json`.

## Server process

The MCP host starts one server process per session and keeps it alive.
The server watches its own files on disk (the exe is only an apphost stub that
never changes between builds, so the real trigger is Neuro.RevitMcp.Server.dll):
when a deploy replaces them, the process finishes the command in flight
and exits within about 30 seconds.
The host starts a fresh process from the new file on the next call,
so an update needs no manual restart.
Servers of v1.2.0 and older do not watch themselves: end them once or restart the host.

## Files on the machine

| Path | Contents |
| --- | --- |
| `%LocalAppData%\Neuro\RevitMcp\launch.json` | Saved launch mode. `viewer` true starts Viewer. |
| `%LocalAppData%\Neuro\RevitMcp\server` | Installed MCP server. |
| `%LocalAppData%\Neuro\RevitMcp\instances` | One JSON file per live Revit process: process id, year, and port. |
| `%LocalAppData%\Neuro\RevitMcp\logs\addin.log` | Add-in log. |
| `%TEMP%\NeuroRevitMcp\screenshots` | PNG output when a screenshot tool receives an empty file path. |
