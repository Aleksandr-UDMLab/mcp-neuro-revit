# Model inspection contract

`inspect_element`, `query_elements`, `model_snapshot`, `model_diff`, and `get_loaded_addins` are native read-only Revit API tools. They do not use `send_code_to_revit`, do not open transactions, and do not write snapshot data to disk. They do not depend on `set_read_only` because their implementation has no write path.

All five tools are live calls and require an explicit positive `processId` for one concrete Revit process. The server routes only to that PID through `CallReadOnlyAsync` and does not change the sticky process, default routing, or document pin. When the channel reports `ok:true`, the server also fails closed unless `result.processId` equals the requested PID. The payload remains inside the existing channel envelope in `result`.

## Shared scope filters

`query_elements` and `model_snapshot` accept the same filters.

| Argument | Contract |
| --- | --- |
| `category` | A `BuiltInCategory` name such as `OST_Walls`, the shorter form `Walls`, a category display name, or a numeric category id. |
| `className` | Exact simple or full .NET class name without case sensitivity, such as `Wall` or `Autodesk.Revit.DB.Wall`. |
| `name` | Case-insensitive substring of the element name. |
| `level` | Exact level name or numeric level id. |
| `typeName` | Exact type name or family name. |
| `typeId` | Numeric type id. When present it takes priority over `typeName`. |
| `view` | View name or numeric view id. The query is limited to that view. |
| `selection` | `true` limits the scope to the current selection. A snapshot fixes the selected members into its scope. |
| `includeTypes` | `false` returns only instances. `true` returns instances and `ElementType` rows together. |

Ordering is stable by numeric `id` ascending and then `uniqueId`. `total` in `query_elements` is counted after all filters and before `offset` and `limit`.

## inspect_element

Arguments are `processId`, `elementId`, `parameterLimit`, `parameterOffset`, `includeTypeParameters`, and `timeoutSeconds`. `elementId` is a string containing a positive numeric Revit id. Declaring it as a string avoids loss of large ids. `parameterLimit` is 1–500 with default 200, `parameterOffset` defaults to 0, and `includeTypeParameters` defaults to true.

`result` contains these principal fields.

- `processId`, `document`, and `readOnly` true. The document object carries `title`, `path`, and `hash`.
- `element` carries `id`, `uniqueId`, `className`, `name`, `category`, `familyName`, `level`, `type`, `boundingBox` in millimeters or null, and `relationships`.
- `relationships` contains at most 200 rows with `kind`, `id`, `uniqueId`, `name`, `className`, and `category`. Recognized best-effort kinds are `type`, `host`, `superComponent`, `subComponent`, `family`, `level`, `ownerView`, `group`, and `assembly`.
- `instanceParameters` and `typeParameters` are independent rows shaped as `total`, `offset`, `limit`, `truncated`, and `items`. The same offset and limit are applied to both pages.

A parameter row has this shape.

```json
{
  "name": "Comments",
  "scope": "instance",
  "id": "1010",
  "builtInParameter": "ALL_MODEL_INSTANCE_COMMENTS",
  "guid": null,
  "storageType": "String",
  "dataType": "Text",
  "unit": null,
  "isReadOnly": false,
  "hasValue": true,
  "rawValue": "text",
  "formattedValue": "text"
}
```

`rawValue` is typed. Integer and Double become numbers, String becomes a string, ElementId becomes a string containing the numeric id, and None or a missing value becomes null. Double values use Revit internal units. `formattedValue` is the user-facing Revit representation. `dataType` and `unit` are best-effort fields from the Revit API version in use and can be null, especially in Revit 2020–2021 builds.

## query_elements

Arguments are `processId`, the shared filters, `limit`, `offset`, and `timeoutSeconds`. `limit` is 1–500 with default 100.

`result` contains `processId`, `document`, the filter echo, `total`, `returned`, `offset`, `limit`, `truncated`, `order` with value `numericId.asc,uniqueId.asc`, `elements`, and `readOnly` true.

Element rows are compact and contain `id`, `uniqueId`, `name`, `className`, `category`, `familyName`, `level`, nullable `levelId`, and `type`. Parameters are deliberately omitted. Call `inspect_element` for selected ids when parameters are needed.

## model_snapshot

Arguments are `processId`, the shared filters, `maxElements`, and `timeoutSeconds`. `maxElements` is 1–5000 with default 2000.

Snapshots live only in the memory of the Revit process. The TTL is 20 minutes. The add-in keeps at most 6 snapshots and at most 15000 elements across all snapshots, evicting older entries when necessary. Up to 80 instance parameters and up to 80 type parameters per element enter the fingerprint in stable order. Detailed values are limited to 20000 rows per snapshot. For text values longer than 512 characters, change detection uses the SHA-256 of the full value. Returned raw and formatted text values are capped at 160 characters, and `parameterChanges.before/after` contain `rawTruncated` and `formattedTruncated` flags.

`result` is intentionally metadata-only and has `snapshotDataReturned:false`. It contains `snapshotId`, document identity, scope echo, scope hash, `elementCount`, `maxElements`, `aggregateFingerprint`, `createdAtUtc`, `expiresAtUtc`, memory limits, and `readOnly` true. The full snapshot is not sent to the LLM.

If the scope contains more than `maxElements`, the call fails and no partial snapshot is stored. This prevents a later diff from inventing removals that are only artifacts of a truncated baseline.

## model_diff

Arguments are `processId`, mandatory `baseSnapshotId`, optional `compareSnapshotId`, `maxChanges`, and `timeoutSeconds`. `maxChanges` is 1–1000 with default 200.

- Without `compareSnapshotId`, the baseline is compared with the current state of the scope. The current state is not saved as a new snapshot. Apart from the frozen selection case below, the scope is dynamic: its filters are evaluated against current elements, so membership can change.
- With `compareSnapshotId`, two existing snapshots are compared.
- Both snapshots must belong to the same live document session and must have the same canonical filter. For live compare with `selection:true`, the comparison is frozen to the UniqueIds actually captured in the baseline. The original filters are not evaluated again for those frozen elements; in particular, a changed element name or assigned level does not remove the element from the comparison.
- A missing or expired snapshot, a different document, a different filter, or growth of the current scope beyond the original limit is an explicit error rather than a partial diff.

Elements are matched by `uniqueId`. `added` and `removed` contain compact rows. `modified` is detected through the SHA-256 fingerprint of name, class, category, type identity, type name, stable `levelId`, and captured instance/type parameters. A modified row contains `changedFields`; a level assignment change is reported with before/after `levelId` values, and either side can be null when no level is associated. A row also contains up to 50 `parameterChanges` when value details fit in the bounded memory budget. `parameterDetailAvailable:false` means the change is proven by fingerprint, but values were not retained.

`result` includes `addedTotal`, `removedTotal`, `modifiedTotal`, `maxChangesPerKind`, `addedReturned`, `removedReturned`, `modifiedReturned`, `truncated`, and bounded `added`, `removed`, and `modified` arrays. `levelId` identity is independent of the level display name: renaming a level is not by itself an element move, while changing the element's assigned level is detected. Level filters still only select the snapshot or diff scope and remain part of the canonical filter compatibility check.

## get_loaded_addins

Arguments are `processId`, `filter`, `limit`, `offset`, and `timeoutSeconds`. `limit` is 1–500 with default 200.

`result` additionally contains `loadedApplicationsCount`, the number of records returned by the Revit API before assembly-scan fallback. Rows in `result.addins[]` contain `name`, `className`, `assemblyName`, `path`, `assemblyVersion`, `identifier`, nested `identifiers`, `loadedInCurrentDomain`, `confidence`, `source`, and `isMcp`.

The `source` field has these meanings.

- `revitLoadedApplications` is a descriptor reported by the Revit API.
- `loadedAssemblyScan` is an assembly actually loaded from an `Autodesk/Revit/Addins` directory. It can be a dependency rather than an entry point.
- `loadedAssemblyFallback` is the guaranteed MCP self-record used when the Revit descriptor cannot be matched.

`result.revitApiAssemblies[]` lists actually loaded `RevitAPI*` assemblies with `assemblyName`, `assemblyVersion`, `path`, and `fullName`.

`confidenceBoundaries` explains the visibility limits. Revit reports registered application add-ins through `LoadedApplications`. Command-only add-ins without an already loaded assembly can be invisible. `loadedInCurrentDomain:false` only means the assembly could not be matched in the current domain or context. It is not proof of unloading. `assemblyVersion` belongs to the loaded assembly, while the file on disk may have been replaced after loading.

## Practical sequences

1. Element card workflow. Call `query_elements` with the confirmed `processId` and a narrowing filter, choose an `id`, then call `inspect_element`. When `truncated` is true, read following parameter pages by increasing `parameterOffset` with the same `parameterLimit`.
2. Change-relative workflow. Call `model_snapshot`, let the user or plugin work, then call `model_diff` with only `baseSnapshotId`. The compare side is reported as `current`.
3. Two-point workflow. Capture snapshot A, make changes, capture snapshot B with the same `processId` and filter, then compare A with B through `compareSnapshotId`. A different document, filter, or frozen selection must produce an error.
4. Plugin diagnostics. Call `get_loaded_addins`, optionally with `filter` set to a plugin or assembly name. Neuro Revit MCP should be marked `isMcp:true`, and the actual Revit API assemblies are in `revitApiAssemblies`.

Limit, TTL, document mismatch, and scope mismatch errors are part of the contract. Create a fresh snapshot or narrow the scope rather than treating partial data as a diff.
