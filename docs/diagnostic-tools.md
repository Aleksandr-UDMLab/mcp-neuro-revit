<!-- [ai-assisted] -->
# Diagnostic tools

The diagnostic tools are read-only server-side probes for one concrete Revit process. They do not use the Revit API, do not require a working add-in channel, do not press buttons, and do not change the default process or document pin.

Every live tool requires an explicit positive `processId`. The PID must belong to a live process named `Revit`; otherwise the tool fails closed. There is no fallback to the only running process, a process of the same year, or a remembered default.

## `get_blocking_dialogs`

Win32 enumeration of visible top-level windows in the exact process. It returns grouped duplicate candidates with these fields.

- hexadecimal and numeric window handles;
- limited title and window class;
- up to 8 readable button labels;
- owner handles and evidence used by the classifier;
- `likely` or `possible` confidence.

`likely` means strong evidence such as a standard dialog frame or an owned window while the main Revit window is disabled. `possible` is only a candidate: some modeless WPF or owner-drawn windows cannot be proven modal through Win32. Revit main windows are excluded, and duplicate windows with the same title/class/buttons are folded into one logical item.

The probe uses timeout-bound `WM_GETTEXT` reads, so a busy Revit UI thread cannot block the MCP server indefinitely. Windowless WPF controls may leave `buttons` empty; that is a visibility limitation, not proof that no dialog exists.

## `get_revit_health`

Returns one snapshot for the exact PID with these fields.

- process identity, executable year, start time, uptime, responding state;
- short CPU estimate, total CPU time, working set, private memory, thread count;
- main window handle/title when available;
- endpoint-file state (`registered`, `absent`, `malformed`, `pidMismatch`) plus whether its write time fits this process startup, without exposing the channel token;
- blocking-dialog candidates;
- selected journal metadata, age, freshness, and binding confidence;
- `reasons`, `recommendations`, `notes`, and explicit limitations.

A registered endpoint file is only a registration record. It is not treated as proof that TCP, the add-in, the Revit API, or the document is ready. `status` is therefore a diagnostic summary, not permission to mutate.

- `exited` — the process exited during the short probe;
- `blocked` — a likely blocking dialog exists (the process-wide responding flag may still be true while the dialog pumps messages);
- `busy-or-unresponsive` — UI is not responding without a proven dialog;
- `degraded` — process exists, but channel/year/journal evidence is incomplete;
- `running` — no immediate process-level blocker was observed.

Even after `running`, use `inspect_revit_context` before model mutations.

## `get_journal_errors`

Reads diagnostic lines from the real Revit journal, never from a user-supplied arbitrary path. The search is constrained to `%LocalAppData%\Autodesk\Revit\...\Journals` for the requested year and to main files named `journal.NNNN.txt`.

Required identity checks.

1. `processId` must be a live Revit process.
2. `revitYear` must be 2020–2027.
3. The year is proven from the executable path; if that is unavailable, a matching endpoint file for the same PID is fallback evidence only when its write time belongs to the same process startup window. A proven mismatch or doubtful endpoint file fails closed and no journal is read.

Journal selection first looks for an explicit PID in the small journal prefix. If Revit does not write one, file creation time is compared with the process start time. The result carries `binding.confidence` with these values.

- `high` — explicit PID matched;
- `medium` — close creation-time match without competing evidence;
- `low` — weak or doubtful inference;
- `none` — no selection.

Parallel Revit sessions of the same year are checked. If another process start fits the same journal, or the file is closer to another PID, `binding.ambiguous` is true and warnings explain the doubt. Do not apply such lines to another session.

The content output is limited to the tail (`tailBytes`, clamped to 16 KiB–1 MiB, default 256 KiB). Line content is not retained outside that tail. To report real journal line numbers, the implementation streams the preceding bytes once and counts newline bytes without storing their content; `lineNumbersExact` reports whether that count completed. UTF-8 and Windows-1251 are supported. A partial first line is discarded, so returned line numbers refer to complete physical lines in the original file.

Without `filter`, the default selection includes errors, warnings, dialog openings, and dialog results. The classifier understands both English and Russian diagnostic markers. This affects only journal interpretation and does not change the Revit interface language. With `filter`, any tail line containing that case-insensitive substring can match, while the classifier still labels it. At most `maxMatches` (1–50) of the newest matches are returned in chronological order; `totalMatches` and `truncatedMatches` show what was omitted.

Classification is conservative for noisy Revit lines. A `DBG_WARN` entry containing `fails` remains `warning` and is not promoted to `error`. `Family Dialog Bar : WM_WINDOWPOSCHANGING` and `DBG_INFO` messages about a dialog resource are not classified as dialogs, although an explicit `filter` can still return them as `match`.

Entry categories.

- `error` — error, exception, failure, crash, or fatal evidence;
- `warning` — warning evidence;
- `dialog` — evidence that a dialog existed or was shown;
- `dialogResult` — a button/result/close consequence of a dialog;
- `match` — matched only the explicit filter.

A dialog result is not treated as an error merely because it is a result. Boolean `isDialog` and `isDialogResult` preserve the distinction when a line also contains error vocabulary.

Returned lines are truncated and pass through conservative secret redaction for passwords, tokens, API keys, authorization/cookie/session values, bearer values, and URL credentials. Redaction is best-effort; journals must still be treated as potentially sensitive.

## Internal window-probe contract

`src/Neuro.RevitMcp.Server/RevitWindowProbe.cs` owns two probe shapes.

```csharp
internal static string[] RevitWindowProbe.BlockingDialogs(int processId)
```

`BlockingDialogs` returns compact machine-readable descriptions only for confident `likely` dialogs of exactly that PID; `possible` candidates are omitted. An empty result means no confident dialog was found, not that no window exists. The richer internal `InspectBlockingDialogs` shape preserves likely and possible candidates for diagnostics. Callers must reuse these probes rather than duplicate Win32 enumeration.

## Boundaries

- Hidden or already closed dialogs cannot be enumerated.
- Win32 cannot prove application-modal behavior for every owner-drawn/WPF window.
- Empty button text can mean windowless rendering or a busy UI thread.
- Journal timestamps are evidence, not identity proof, unless an explicit PID is present.
- CPU is a short instantaneous estimate, not a historical performance profile.
- These tools diagnose; they do not close dialogs, kill processes, mutate models, or validate the active document.
