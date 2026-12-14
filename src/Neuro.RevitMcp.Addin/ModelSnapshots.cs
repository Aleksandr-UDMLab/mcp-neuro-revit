// [ai-assisted]
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Neuro.RevitMcp.Wire;

namespace Neuro.RevitMcp
{
    /// <summary>
    /// Ограниченные in-memory снимки области модели и их сравнение без записи на диск.
    /// </summary>
    internal static class ModelSnapshots
    {
        private const int TtlSeconds = 20 * 60;
        private const int MaxSnapshots = 6;
        private const int MaxTotalEntries = 15000;
        private const int HardMaxElements = 5000;
        private const int MaxFingerprintParametersPerScope = 80;
        private const int MaxDetailRowsPerSnapshot = 20000;
        private const int MaxTextLength = 160;
        private const int MaxDiffRows = 1000;
        private const int MaxParameterChangesPerElement = 50;
        private static readonly object Sync = new object();
        private static readonly Dictionary<string, Snapshot> Snapshots = new Dictionary<string, Snapshot>(StringComparer.Ordinal);

        public static JsonValue Capture(UIApplication application, JsonValue arguments)
        {
            var document = ModelInspectionCore.RequireUiDocument(application).Document;
            var scope = ModelInspectionCore.ReadScope(arguments);
            var maxElements = Clamp(arguments.GetInt32("maxElements") ?? 2000, 1, HardMaxElements);
            var elements = CollectElements(application, document, scope, false, maxElements + 1);
            if (elements.Count > maxElements)
            {
                throw new InvalidOperationException(
                    "Снимок отклонён: область превышает лимит " + maxElements.ToString(CultureInfo.InvariantCulture) +
                    " элементов. Сузьте фильтр или поднимите maxElements до " + HardMaxElements + "; diff не считается по неполному снимку.");
            }

            if (!string.IsNullOrEmpty(scope.ResolvedViewId))
            {
                scope.View = scope.ResolvedViewId;
            }

            if (scope.Selection)
            {
                scope.SelectionUniqueIds = FrozenSelection.CaptureUniqueIds(elements.Select(element => element.UniqueId));
            }

            var entries = CaptureEntries(document, elements);
            var snapshot = new Snapshot
            {
                Id = Guid.NewGuid().ToString("N"),
                CreatedUtc = DateTime.UtcNow,
                ExpiresUtc = DateTime.UtcNow.AddSeconds(TtlSeconds),
                ProcessId = System.Diagnostics.Process.GetCurrentProcess().Id,
                DocumentKey = ModelInspectionCore.DocumentKey(document),
                DocumentTitle = document.Title ?? string.Empty,
                DocumentPath = document.PathName ?? string.Empty,
                DocumentHash = document.GetHashCode(),
                Scope = scope,
                ScopeKey = scope.Key(),
                Entries = entries,
                MaxElements = maxElements,
                AggregateFingerprint = AggregateFingerprint(entries)
            };
            Store(snapshot);
            return SnapshotMetadata(snapshot);
        }

        public static JsonValue Diff(UIApplication application, JsonValue arguments)
        {
            var document = ModelInspectionCore.RequireUiDocument(application).Document;
            var baseId = ModelInspectionCore.Clean(arguments.GetString("baseSnapshotId") ?? arguments.GetString("snapshotId"));
            if (baseId is null)
            {
                throw new InvalidOperationException("baseSnapshotId обязателен.");
            }

            var baseline = Get(baseId);
            if (baseline is null)
            {
                throw new InvalidOperationException("Snapshot '" + baseId + "' не найден или истёк TTL. Ложный diff по отсутствующему снимку не возвращается.");
            }

            if (!string.Equals(baseline.DocumentKey, ModelInspectionCore.DocumentKey(document), StringComparison.Ordinal))
            {
                throw new InvalidOperationException("Активный документ не совпадает с сессией документа снимка. Diff отклонён fail-closed.");
            }

            var compareId = ModelInspectionCore.Clean(arguments.GetString("compareSnapshotId"));
            Dictionary<string, SnapshotEntry> compareEntries;
            string compareLabel;
            DateTime compareCreatedUtc;
            if (compareId is null)
            {
                var elements = CollectElements(application, document, baseline.Scope, true, baseline.MaxElements + 1);
                if (elements.Count > baseline.MaxElements)
                {
                    throw new InvalidOperationException(
                        "Diff отклонён: текущая область превышает лимит исходного снимка " + baseline.MaxElements.ToString(CultureInfo.InvariantCulture) +
                        " элементов. Неполная выборка не используется, чтобы не создать ложные удаления.");
                }

                compareEntries = CaptureEntries(document, elements);
                compareLabel = "current";
                compareCreatedUtc = DateTime.UtcNow;
            }
            else
            {
                var compare = Get(compareId);
                if (compare is null)
                {
                    throw new InvalidOperationException("Snapshot '" + compareId + "' не найден или истёк TTL.");
                }

                if (!string.Equals(compare.DocumentKey, baseline.DocumentKey, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException("Снимки относятся к разным сессиям документа. Diff отклонён.");
                }

                if (!string.Equals(compare.ScopeKey, baseline.ScopeKey, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException("Снимки сняты с разными фильтрами области. Diff отклонён fail-closed.");
                }

                compareEntries = compare.Entries;
                compareLabel = compare.Id;
                compareCreatedUtc = compare.CreatedUtc;
            }

            var maxChanges = Clamp(arguments.GetInt32("maxChanges") ?? 200, 1, MaxDiffRows);
            var body = BuildDiff(baseline, compareEntries, compareLabel, compareCreatedUtc, maxChanges);
            body.Set("processId", JsonValue.FromNumber(System.Diagnostics.Process.GetCurrentProcess().Id));
            body.Set("document", ModelInspectionCore.DocumentIdentity(document));
            body.Set("readOnly", JsonValue.FromBoolean(true));
            return body;
        }

        private static List<Element> CollectElements(UIApplication application, Document document, ModelScope scope, bool fixedSelection, int maximumToCollect)
        {
            List<Element> rows;
            if (scope.Selection && fixedSelection)
            {
                rows = ModelInspectionCore.ElementsByUniqueIds(document, scope.SelectionUniqueIds);
                return rows;
            }

            return ModelInspectionCore.CollectMatching(application, document, scope, maximumToCollect);
        }

        private static Dictionary<string, SnapshotEntry> CaptureEntries(Document document, List<Element> elements)
        {
            var entries = new Dictionary<string, SnapshotEntry>(StringComparer.Ordinal);
            var detailRows = 0;
            foreach (var element in elements)
            {
                var uniqueId = element.UniqueId;
                if (string.IsNullOrEmpty(uniqueId))
                {
                    continue;
                }

                var type = ModelInspectionCore.SafeType(document, element) ?? (element is ElementType ? element : null);
                var parameters = CaptureParameters(element, type);
                var level = ModelInspectionCore.LevelJson(document, element);
                var levelIdText = CaptureLevelId(element);
                var entry = new SnapshotEntry
                {
                    Id = ModelInspectionCore.NumberText(element.Id),
                    UniqueId = uniqueId,
                    Name = ModelInspectionCore.Truncate(element.Name, MaxTextLength) ?? string.Empty,
                    ClassName = element.GetType().Name,
                    Category = element.Category is null ? string.Empty : ElementIds.BuiltInName(element.Category),
                    TypeId = type is null ? string.Empty : ModelInspectionCore.NumberText(type.Id),
                    TypeName = ModelInspectionCore.Truncate(type?.Name, MaxTextLength) ?? string.Empty,
                    Level = ModelInspectionCore.Truncate(level?.GetString("name"), MaxTextLength) ?? string.Empty,
                    LevelId = levelIdText,
                    Fingerprint = EntryFingerprint(element, type, parameters, levelIdText),
                    Parameters = new Dictionary<string, CapturedParameter>(StringComparer.Ordinal),
                    ParameterKeys = new HashSet<string>(parameters.Select(parameter => parameter.Key), StringComparer.Ordinal)
                };
                foreach (var parameter in parameters)
                {
                    if (detailRows >= MaxDetailRowsPerSnapshot)
                    {
                        break;
                    }

                    entry.Parameters[parameter.Key] = parameter;
                    detailRows++;
                }

                entries[uniqueId] = entry;
            }

            return entries;
        }

        private static string? CaptureLevelId(Element element)
        {
            var levelId = ModelInspectionCore.SafeLevelId(element);
            var numericId = levelId is null ? (long?)null : ElementIds.ToNumber(levelId);
            return LevelDiff.NormalizeNumericId(numericId);
        }

        private static List<CapturedParameter> CaptureParameters(Element element, Element? type)
        {
            var rows = new List<CapturedParameter>();
            if (element is ElementType)
            {
                AddParameters(rows, element, "type");
            }
            else
            {
                AddParameters(rows, element, "instance");
                if (type is not null && type.Id != element.Id)
                {
                    AddParameters(rows, type, "type");
                }
            }

            return rows
                .GroupBy(row => row.Scope)
                .SelectMany(group => group.OrderBy(row => row.Key, StringComparer.Ordinal).Take(MaxFingerprintParametersPerScope))
                .OrderBy(row => row.Key, StringComparer.Ordinal)
                .ToList();
        }

        private static void AddParameters(List<CapturedParameter> rows, Element element, string scope)
        {
            foreach (Parameter parameter in element.Parameters)
            {
                if (parameter?.Definition is null)
                {
                    continue;
                }

                try
                {
                    var name = parameter.Definition.Name ?? string.Empty;
                    var id = ModelInspectionTools.ParameterIdText(parameter);
                    rows.Add(new CapturedParameter
                    {
                        Key = scope + "|" + name + "|" + id,
                        Scope = scope,
                        Name = name,
                        Id = id,
                        Raw = StableText.Capture(StableRawValue(parameter), 512),
                        Formatted = StableText.Capture(ModelInspectionTools.FormattedParameterValue(parameter), 512)
                    });
                }
                catch
                {
                    // Один нечитаемый параметр не должен отменять снимок всей области.
                }
            }
        }

        private static string StableRawValue(Parameter parameter)
        {
            var raw = ModelInspectionTools.RawParameterValue(parameter);
            if (raw is null || raw.Kind == JsonKind.Null)
            {
                return "null";
            }

            string text;
            switch (raw.Kind)
            {
                case JsonKind.String:
                    text = "s:" + raw.Text;
                    break;
                case JsonKind.Number:
                    text = "n:" + raw.Number.ToString("G17", CultureInfo.InvariantCulture);
                    break;
                case JsonKind.Boolean:
                    text = raw.Flag ? "b:true" : "b:false";
                    break;
                default:
                    text = raw.ToJson();
                    break;
            }

            return text;
        }

        private static string EntryFingerprint(Element element, Element? type, List<CapturedParameter> parameters, string? levelId)
        {
            var builder = new StringBuilder();
            Append(builder, element.Name);
            Append(builder, element.GetType().Name);
            Append(builder, element.Category is null ? string.Empty : ElementIds.BuiltInName(element.Category));
            Append(builder, type is null ? string.Empty : ModelInspectionCore.NumberText(type.Id));
            Append(builder, type?.Name);
            Append(builder, LevelDiff.FingerprintPart(levelId));
            foreach (var parameter in parameters)
            {
                Append(builder, parameter.Key);
                Append(builder, parameter.Raw.Hash);
                Append(builder, parameter.Formatted.Hash);
            }

            return Sha256(builder.ToString());
        }

        private static string AggregateFingerprint(Dictionary<string, SnapshotEntry> entries)
        {
            var builder = new StringBuilder();
            foreach (var key in entries.Keys.OrderBy(value => value, StringComparer.Ordinal))
            {
                Append(builder, key);
                Append(builder, entries[key].Fingerprint);
            }

            return Sha256(builder.ToString());
        }

        private static void Append(StringBuilder builder, string? value)
        {
            value = value ?? string.Empty;
            builder.Append(value.Length.ToString(CultureInfo.InvariantCulture));
            builder.Append(':');
            builder.Append(value);
            builder.Append('\u0001');
        }

        private static string Sha256(string text)
        {
            return StableText.Sha256(text);
        }

        private static void Store(Snapshot snapshot)
        {
            lock (Sync)
            {
                EvictExpired(DateTime.UtcNow);
                while (Snapshots.Count >= MaxSnapshots || TotalEntries() + snapshot.Entries.Count > MaxTotalEntries)
                {
                    var oldest = Snapshots.Values.OrderBy(value => value.CreatedUtc).FirstOrDefault();
                    if (oldest is null)
                    {
                        break;
                    }

                    Snapshots.Remove(oldest.Id);
                }

                if (snapshot.Entries.Count > MaxTotalEntries)
                {
                    throw new InvalidOperationException("Снимок превышает общий memory budget и не сохранён.");
                }

                Snapshots[snapshot.Id] = snapshot;
            }
        }

        private static Snapshot? Get(string id)
        {
            lock (Sync)
            {
                if (!Snapshots.TryGetValue(id, out var snapshot) || snapshot is null)
                {
                    return null;
                }

                if (snapshot.ExpiresUtc <= DateTime.UtcNow)
                {
                    Snapshots.Remove(id);
                    return null;
                }

                return snapshot;
            }
        }

        private static void EvictExpired(DateTime now)
        {
            foreach (var id in Snapshots.Where(pair => pair.Value.ExpiresUtc <= now).Select(pair => pair.Key).ToList())
            {
                Snapshots.Remove(id);
            }
        }

        private static int TotalEntries()
        {
            return Snapshots.Values.Sum(snapshot => snapshot.Entries.Count);
        }

        private static JsonValue SnapshotMetadata(Snapshot snapshot)
        {
            var body = JsonValue.Object();
            body.Set("processId", JsonValue.FromNumber(snapshot.ProcessId));
            body.Set("snapshotId", JsonValue.String(snapshot.Id));
            var document = JsonValue.Object();
            document.Set("title", JsonValue.String(snapshot.DocumentTitle));
            document.Set("path", JsonValue.String(snapshot.DocumentPath));
            document.Set("hash", JsonValue.FromNumber(snapshot.DocumentHash));
            document.Set("key", JsonValue.String(snapshot.DocumentKey));
            body.Set("document", document);
            body.Set("scope", snapshot.Scope.ToJson());
            body.Set("scopeKey", JsonValue.String(Sha256(snapshot.ScopeKey)));
            body.Set("elementCount", JsonValue.FromNumber(snapshot.Entries.Count));
            body.Set("maxElements", JsonValue.FromNumber(snapshot.MaxElements));
            body.Set("aggregateFingerprint", JsonValue.String(snapshot.AggregateFingerprint));
            body.Set("createdAtUtc", JsonValue.String(snapshot.CreatedUtc.ToString("O", CultureInfo.InvariantCulture)));
            body.Set("expiresAtUtc", JsonValue.String(snapshot.ExpiresUtc.ToString("O", CultureInfo.InvariantCulture)));
            body.Set("ttlSeconds", JsonValue.FromNumber(TtlSeconds));
            var memory = JsonValue.Object();
            memory.Set("storage", JsonValue.String("memoryOnly"));
            memory.Set("maxSnapshots", JsonValue.FromNumber(MaxSnapshots));
            memory.Set("maxTotalEntries", JsonValue.FromNumber(MaxTotalEntries));
            memory.Set("maxDetailRowsPerSnapshot", JsonValue.FromNumber(MaxDetailRowsPerSnapshot));
            memory.Set("maxFingerprintParametersPerScope", JsonValue.FromNumber(MaxFingerprintParametersPerScope));
            body.Set("memory", memory);
            body.Set("snapshotDataReturned", JsonValue.FromBoolean(false));
            body.Set("readOnly", JsonValue.FromBoolean(true));
            return body;
        }

        private static JsonValue BuildDiff(
            Snapshot baseline,
            Dictionary<string, SnapshotEntry> compareEntries,
            string compareLabel,
            DateTime compareCreatedUtc,
            int maxChanges)
        {
            var addedKeys = compareEntries.Keys.Where(key => !baseline.Entries.ContainsKey(key)).OrderBy(value => value, StringComparer.Ordinal).ToList();
            var removedKeys = baseline.Entries.Keys.Where(key => !compareEntries.ContainsKey(key)).OrderBy(value => value, StringComparer.Ordinal).ToList();
            var modifiedKeys = baseline.Entries.Keys
                .Where(key => compareEntries.ContainsKey(key) && compareEntries[key].Fingerprint != baseline.Entries[key].Fingerprint)
                .OrderBy(value => value, StringComparer.Ordinal)
                .ToList();
            var added = JsonValue.Array();
            foreach (var key in addedKeys.Take(maxChanges))
            {
                added.Add(EntryJson(compareEntries[key]));
            }

            var removed = JsonValue.Array();
            foreach (var key in removedKeys.Take(maxChanges))
            {
                removed.Add(EntryJson(baseline.Entries[key]));
            }

            var modified = JsonValue.Array();
            foreach (var key in modifiedKeys.Take(maxChanges))
            {
                modified.Add(ModifiedJson(baseline.Entries[key], compareEntries[key]));
            }

            var body = JsonValue.Object();
            body.Set("baseSnapshotId", JsonValue.String(baseline.Id));
            body.Set("compareSnapshotId", JsonValue.String(compareLabel));
            body.Set("baseCreatedAtUtc", JsonValue.String(baseline.CreatedUtc.ToString("O", CultureInfo.InvariantCulture)));
            body.Set("compareCreatedAtUtc", JsonValue.String(compareCreatedUtc.ToString("O", CultureInfo.InvariantCulture)));
            body.Set("scope", baseline.Scope.ToJson());
            body.Set("scopeKey", JsonValue.String(Sha256(baseline.ScopeKey)));
            body.Set("sameDocumentSession", JsonValue.FromBoolean(true));
            body.Set("sameFilter", JsonValue.FromBoolean(true));
            body.Set("addedTotal", JsonValue.FromNumber(addedKeys.Count));
            body.Set("removedTotal", JsonValue.FromNumber(removedKeys.Count));
            body.Set("modifiedTotal", JsonValue.FromNumber(modifiedKeys.Count));
            body.Set("maxChangesPerKind", JsonValue.FromNumber(maxChanges));
            body.Set("addedReturned", JsonValue.FromNumber(added.Items?.Count ?? 0));
            body.Set("removedReturned", JsonValue.FromNumber(removed.Items?.Count ?? 0));
            body.Set("modifiedReturned", JsonValue.FromNumber(modified.Items?.Count ?? 0));
            body.Set("truncated", JsonValue.FromBoolean(addedKeys.Count > maxChanges || removedKeys.Count > maxChanges || modifiedKeys.Count > maxChanges));
            body.Set("added", added);
            body.Set("removed", removed);
            body.Set("modified", modified);
            return body;
        }

        private static JsonValue EntryJson(SnapshotEntry entry)
        {
            var body = JsonValue.Object();
            body.Set("uniqueId", JsonValue.String(entry.UniqueId));
            body.Set("id", JsonValue.String(entry.Id));
            body.Set("name", JsonValue.String(entry.Name));
            body.Set("className", JsonValue.String(entry.ClassName));
            body.Set("category", JsonValue.String(entry.Category));
            body.Set("typeId", JsonValue.String(entry.TypeId));
            body.Set("typeName", JsonValue.String(entry.TypeName));
            body.Set("level", JsonValue.String(entry.Level));
            body.Set("levelId", entry.LevelId is null ? JsonValue.Null() : JsonValue.String(entry.LevelId));
            return body;
        }

        private static JsonValue ModifiedJson(SnapshotEntry before, SnapshotEntry after)
        {
            var body = EntryJson(after);
            var fields = JsonValue.Array();
            AddFieldChange(fields, "name", before.Name, after.Name);
            AddFieldChange(fields, "typeId", before.TypeId, after.TypeId);
            AddFieldChange(fields, "typeName", before.TypeName, after.TypeName);
            AddFieldChange(fields, "category", before.Category, after.Category);
            AddFieldChange(fields, "className", before.ClassName, after.ClassName);
            AddLevelIdFieldChange(fields, before.LevelId, after.LevelId);
            AddFieldChange(fields, "level", before.Level, after.Level);
            body.Set("changedFields", fields);

            var keys = before.ParameterKeys.Union(after.ParameterKeys).OrderBy(value => value, StringComparer.Ordinal).ToList();
            var changes = JsonValue.Array();
            var truncated = false;
            var detailIncomplete = false;
            foreach (var key in keys)
            {
                var existedBefore = before.ParameterKeys.Contains(key);
                var existsAfter = after.ParameterKeys.Contains(key);
                var hadDetail = before.Parameters.TryGetValue(key, out var oldParameter);
                var hasDetail = after.Parameters.TryGetValue(key, out var newParameter);
                if (existedBefore && existsAfter)
                {
                    if (!hadDetail || !hasDetail || oldParameter is null || newParameter is null)
                    {
                        detailIncomplete = true;
                        continue;
                    }

                    if (StableText.Same(oldParameter.Raw, newParameter.Raw) && StableText.Same(oldParameter.Formatted, newParameter.Formatted))
                    {
                        continue;
                    }
                }

                if ((changes.Items?.Count ?? 0) >= MaxParameterChangesPerElement)
                {
                    truncated = true;
                    break;
                }

                var parameter = hasDetail ? newParameter : oldParameter;
                var change = JsonValue.Object();
                change.Set("key", JsonValue.String(key));
                change.Set("scope", JsonValue.String(parameter?.Scope ?? string.Empty));
                change.Set("name", JsonValue.String(parameter?.Name ?? string.Empty));
                change.Set("parameterId", JsonValue.String(parameter?.Id ?? string.Empty));
                change.Set("before", ParameterValueJson(existedBefore && hadDetail ? oldParameter : null));
                change.Set("after", ParameterValueJson(existsAfter && hasDetail ? newParameter : null));
                changes.Add(change);
            }

            body.Set("parameterChanges", changes);
            body.Set("parameterDetailAvailable", JsonValue.FromBoolean(!detailIncomplete));
            body.Set("parameterChangesTruncated", JsonValue.FromBoolean(truncated));
            return body;
        }

        private static JsonValue ParameterValueJson(CapturedParameter? parameter)
        {
            if (parameter is null)
            {
                return JsonValue.Null();
            }

            var body = JsonValue.Object();
            body.Set("raw", JsonValue.String(ModelInspectionCore.Truncate(parameter.Raw.Text, MaxTextLength) ?? string.Empty));
            body.Set("rawTruncated", JsonValue.FromBoolean(StableText.IsOutputTruncated(parameter.Raw, MaxTextLength)));
            body.Set("formatted", parameter.Formatted.Text is null
                ? JsonValue.Null()
                : JsonValue.String(ModelInspectionCore.Truncate(parameter.Formatted.Text, MaxTextLength) ?? string.Empty));
            body.Set("formattedTruncated", JsonValue.FromBoolean(StableText.IsOutputTruncated(parameter.Formatted, MaxTextLength)));
            return body;
        }

        private static void AddLevelIdFieldChange(JsonValue fields, string? before, string? after)
        {
            var change = LevelDiff.Compare(before, after);
            if (!change.Changed)
            {
                return;
            }

            var field = JsonValue.Object();
            field.Set("field", JsonValue.String("levelId"));
            field.Set("before", change.Before is null ? JsonValue.Null() : JsonValue.String(change.Before));
            field.Set("after", change.After is null ? JsonValue.Null() : JsonValue.String(change.After));
            fields.Add(field);
        }

        private static void AddFieldChange(JsonValue fields, string name, string before, string after)
        {
            if (string.Equals(before ?? string.Empty, after ?? string.Empty, StringComparison.Ordinal))
            {
                return;
            }

            var field = JsonValue.Object();
            field.Set("field", JsonValue.String(name));
            field.Set("before", JsonValue.String(before ?? string.Empty));
            field.Set("after", JsonValue.String(after ?? string.Empty));
            fields.Add(field);
        }

        private static int Clamp(int value, int minimum, int maximum)
        {
            return Math.Max(minimum, Math.Min(value, maximum));
        }

        private sealed class Snapshot
        {
            public string Id { get; set; } = string.Empty;
            public DateTime CreatedUtc { get; set; }
            public DateTime ExpiresUtc { get; set; }
            public int ProcessId { get; set; }
            public string DocumentKey { get; set; } = string.Empty;
            public string DocumentTitle { get; set; } = string.Empty;
            public string DocumentPath { get; set; } = string.Empty;
            public int DocumentHash { get; set; }
            public ModelScope Scope { get; set; } = new ModelScope();
            public string ScopeKey { get; set; } = string.Empty;
            public Dictionary<string, SnapshotEntry> Entries { get; set; } = new Dictionary<string, SnapshotEntry>(StringComparer.Ordinal);
            public int MaxElements { get; set; }
            public string AggregateFingerprint { get; set; } = string.Empty;
        }

        private sealed class SnapshotEntry
        {
            public string Id { get; set; } = string.Empty;
            public string UniqueId { get; set; } = string.Empty;
            public string Name { get; set; } = string.Empty;
            public string ClassName { get; set; } = string.Empty;
            public string Category { get; set; } = string.Empty;
            public string TypeId { get; set; } = string.Empty;
            public string TypeName { get; set; } = string.Empty;
            public string Level { get; set; } = string.Empty;
            public string? LevelId { get; set; }
            public string Fingerprint { get; set; } = string.Empty;
            public Dictionary<string, CapturedParameter> Parameters { get; set; } = new Dictionary<string, CapturedParameter>(StringComparer.Ordinal);
            public HashSet<string> ParameterKeys { get; set; } = new HashSet<string>(StringComparer.Ordinal);
        }

        private sealed class CapturedParameter
        {
            public string Key { get; set; } = string.Empty;
            public string Scope { get; set; } = string.Empty;
            public string Name { get; set; } = string.Empty;
            public string Id { get; set; } = string.Empty;
            public StableTextValue Raw { get; set; }
            public StableTextValue Formatted { get; set; }
        }
    }
}
