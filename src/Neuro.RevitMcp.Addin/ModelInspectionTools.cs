// [ai-assisted]
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Neuro.RevitMcp.Wire;

namespace Neuro.RevitMcp
{
    /// <summary>
    /// Нативные read-only команды инспекции модели. Они не открывают транзакции и не используют send_code.
    /// </summary>
    internal static class ModelInspectionTools
    {
        private const int MaxRelationships = 200;

        public static JsonValue InspectElement(UIApplication application, JsonValue arguments)
        {
            var uiDocument = ModelInspectionCore.RequireUiDocument(application);
            var document = uiDocument.Document;
            var idText = arguments.GetString("elementId") ?? arguments.GetString("id");
            long number;
            if (string.IsNullOrWhiteSpace(idText) ||
                !long.TryParse(idText, NumberStyles.Integer, CultureInfo.InvariantCulture, out number) || number <= 0)
            {
                throw new InvalidOperationException("elementId обязателен и должен быть положительным числовым id элемента Revit.");
            }

            var element = document.GetElement(ElementIds.FromNumber(number));
            if (element is null)
            {
                throw new InvalidOperationException("Элемент " + number.ToString(CultureInfo.InvariantCulture) + " не найден в активном документе.");
            }

            var parameterLimit = Clamp(arguments.GetInt32("parameterLimit") ?? 200, 1, ModelInspectionCore.ParameterLimitMaximum);
            var parameterOffset = Math.Max(0, arguments.GetInt32("parameterOffset") ?? 0);
            var includeTypeParameters = arguments.GetBoolean("includeTypeParameters") ?? true;
            var elementIsType = element is ElementType;
            var type = ModelInspectionCore.SafeType(document, element) ?? (elementIsType ? element : null);

            var body = JsonValue.Object();
            body.Set("processId", JsonValue.FromNumber(System.Diagnostics.Process.GetCurrentProcess().Id));
            body.Set("document", ModelInspectionCore.DocumentIdentity(document));
            body.Set("element", DetailedElement(document, element, type));
            body.Set("instanceParameters", elementIsType
                ? EmptyParameterPage(parameterOffset, parameterLimit)
                : ParameterPage(element, "instance", parameterOffset, parameterLimit));
            if (includeTypeParameters && type is not null)
            {
                body.Set("typeParameters", ParameterPage(type, "type", parameterOffset, parameterLimit));
            }
            else
            {
                body.Set("typeParameters", EmptyParameterPage(parameterOffset, parameterLimit));
            }

            body.Set("readOnly", JsonValue.FromBoolean(true));
            return body;
        }

        public static JsonValue QueryElements(UIApplication application, JsonValue arguments)
        {
            var uiDocument = ModelInspectionCore.RequireUiDocument(application);
            var document = uiDocument.Document;
            var scope = ModelInspectionCore.ReadScope(arguments);
            var limit = Clamp(arguments.GetInt32("limit") ?? 100, 1, ModelInspectionCore.QueryLimitMaximum);
            var offset = Math.Max(0, arguments.GetInt32("offset") ?? 0);
            var matching = ModelInspectionCore.CollectMatching(application, document, scope);
            var elements = JsonValue.Array();
            foreach (var element in matching.Skip(offset).Take(limit))
            {
                elements.Add(ModelInspectionCore.CompactElement(document, element));
            }

            var body = JsonValue.Object();
            body.Set("processId", JsonValue.FromNumber(System.Diagnostics.Process.GetCurrentProcess().Id));
            body.Set("document", ModelInspectionCore.DocumentIdentity(document));
            body.Set("filter", scope.ToJson());
            body.Set("total", JsonValue.FromNumber(matching.Count));
            body.Set("returned", JsonValue.FromNumber(elements.Items?.Count ?? 0));
            body.Set("offset", JsonValue.FromNumber(offset));
            body.Set("limit", JsonValue.FromNumber(limit));
            body.Set("truncated", JsonValue.FromBoolean(offset + (elements.Items?.Count ?? 0) < matching.Count));
            body.Set("order", JsonValue.String("numericId.asc,uniqueId.asc"));
            body.Set("elements", elements);
            body.Set("readOnly", JsonValue.FromBoolean(true));
            return body;
        }

        public static JsonValue LoadedAddins(UIApplication application, JsonValue arguments)
        {
            var filter = ModelInspectionCore.Clean(arguments.GetString("filter"));
            var limit = Clamp(arguments.GetInt32("limit") ?? 200, 1, 500);
            var offset = Math.Max(0, arguments.GetInt32("offset") ?? 0);
            var assemblies = AppDomain.CurrentDomain.GetAssemblies()
                .OrderBy(assembly => assembly.GetName().Name ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var rows = new List<AddinRow>();
            var descriptorCount = 0;
            foreach (var descriptor in LoadedApplicationDescriptors(application))
            {
                descriptorCount++;
                rows.Add(DescriptorRow(descriptor, assemblies));
            }

            foreach (var assembly in assemblies)
            {
                var path = AssemblyLocation(assembly);
                if (!LooksLikeAddinAssembly(path) ||
                    rows.Any(row => string.Equals(NormalizePath(row.AssemblyPath), NormalizePath(path), StringComparison.OrdinalIgnoreCase) ||
                                    string.Equals(row.AssemblyName, assembly.GetName().Name, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                rows.Add(new AddinRow
                {
                    Name = assembly.GetName().Name ?? string.Empty,
                    ClassName = string.Empty,
                    AssemblyName = assembly.GetName().Name ?? string.Empty,
                    AssemblyPath = path,
                    AssemblyVersion = assembly.GetName().Version?.ToString() ?? string.Empty,
                    Identifier = string.Empty,
                    AddInId = string.Empty,
                    ClientId = string.Empty,
                    VendorId = string.Empty,
                    LoadedInCurrentDomain = true,
                    Confidence = "medium",
                    Source = "loadedAssemblyScan",
                    IsMcp = IsMcpAssembly(assembly)
                });
            }

            var ownAssembly = typeof(ModelInspectionTools).Assembly;
            if (!rows.Any(row => row.IsMcp))
            {
                rows.Add(new AddinRow
                {
                    Name = "Neuro Revit MCP",
                    ClassName = typeof(RevitMcpApplication).FullName ?? string.Empty,
                    AssemblyName = ownAssembly.GetName().Name ?? string.Empty,
                    AssemblyPath = AssemblyLocation(ownAssembly),
                    AssemblyVersion = ownAssembly.GetName().Version?.ToString() ?? string.Empty,
                    Identifier = "7B1E4C2A-9F63-4D58-A1E0-6C5B8D3F12A4",
                    AddInId = "7B1E4C2A-9F63-4D58-A1E0-6C5B8D3F12A4",
                    ClientId = "7B1E4C2A-9F63-4D58-A1E0-6C5B8D3F12A4",
                    VendorId = "NEURO",
                    LoadedInCurrentDomain = true,
                    Confidence = "high",
                    Source = "loadedAssemblyFallback",
                    IsMcp = true
                });
            }

            rows = rows
                .Where(row => filter is null || row.Contains(filter))
                .OrderBy(row => row.Name ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                .ThenBy(row => row.AssemblyPath ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var array = JsonValue.Array();
            foreach (var row in rows.Skip(offset).Take(limit))
            {
                array.Add(row.ToJson());
            }

            var revitApi = JsonValue.Array();
            foreach (var assembly in assemblies.Where(IsRevitApiAssembly))
            {
                revitApi.Add(AssemblyJson(assembly));
            }

            var body = JsonValue.Object();
            body.Set("processId", JsonValue.FromNumber(System.Diagnostics.Process.GetCurrentProcess().Id));
            body.Set("loadedApplicationsCount", JsonValue.FromNumber(descriptorCount));
            body.Set("total", JsonValue.FromNumber(rows.Count));
            body.Set("returned", JsonValue.FromNumber(array.Items?.Count ?? 0));
            body.Set("offset", JsonValue.FromNumber(offset));
            body.Set("limit", JsonValue.FromNumber(limit));
            body.Set("truncated", JsonValue.FromBoolean(offset + (array.Items?.Count ?? 0) < rows.Count));
            body.Set("filter", filter is null ? JsonValue.Null() : JsonValue.String(filter));
            body.Set("addins", array);
            body.Set("revitApiAssemblies", revitApi);
            var boundaries = JsonValue.Array();
            boundaries.Add(JsonValue.String("Список основан на LoadedApplications и фактически загруженных сборках из каталогов Autodesk/Revit/Addins; command-only add-ins без загруженной сборки невидимы."));
            boundaries.Add(JsonValue.String("source=loadedAssemblyScan подтверждает факт загрузки сборки из add-in каталога, но сборка может быть зависимостью плагина, а не entry-point add-in."));
            boundaries.Add(JsonValue.String("loadedInCurrentDomain=false означает, что Revit знает add-in, но сборку не удалось сопоставить в текущем домене; это не доказательство выгрузки."));
            boundaries.Add(JsonValue.String("Версия — AssemblyVersion загруженной сборки; файл на диске по пути мог отличаться после обновления."));
            boundaries.Add(JsonValue.String("revitApiAssemblies показывает фактически загруженные RevitAPI/RevitAPIUI, а не установленные пакеты."));
            body.Set("confidenceBoundaries", boundaries);
            body.Set("readOnly", JsonValue.FromBoolean(true));
            return body;
        }

        private static JsonValue DetailedElement(Document document, Element element, Element? type)
        {
            var body = ModelInspectionCore.CompactElement(document, element);
            body.Set("boundingBox", BoundingBox(element));
            body.Set("relationships", Relationships(document, element, type));
            return body;
        }

        private static JsonValue EmptyParameterPage(int offset, int limit)
        {
            var empty = JsonValue.Object();
            empty.Set("total", JsonValue.FromNumber(0));
            empty.Set("offset", JsonValue.FromNumber(offset));
            empty.Set("limit", JsonValue.FromNumber(limit));
            empty.Set("truncated", JsonValue.FromBoolean(false));
            empty.Set("items", JsonValue.Array());
            return empty;
        }

        private static JsonValue ParameterPage(Element element, string scope, int offset, int limit)
        {
            var rows = ReadParameters(element, scope);
            var array = JsonValue.Array();
            foreach (var row in rows.Skip(offset).Take(limit))
            {
                array.Add(row);
            }

            var body = JsonValue.Object();
            body.Set("total", JsonValue.FromNumber(rows.Count));
            body.Set("offset", JsonValue.FromNumber(offset));
            body.Set("limit", JsonValue.FromNumber(limit));
            body.Set("truncated", JsonValue.FromBoolean(offset + (array.Items?.Count ?? 0) < rows.Count));
            body.Set("items", array);
            return body;
        }

        private static List<JsonValue> ReadParameters(Element element, string scope)
        {
            var rows = new List<Tuple<string, JsonValue>>();
            foreach (Parameter parameter in element.Parameters)
            {
                if (parameter?.Definition is null)
                {
                    continue;
                }

                JsonValue row;
                try
                {
                    row = ParameterJson(parameter, scope);
                }
                catch (Exception exception)
                {
                    row = JsonValue.Object();
                    row.Set("name", JsonValue.String(parameter.Definition?.Name ?? string.Empty));
                    row.Set("scope", JsonValue.String(scope));
                    row.Set("error", JsonValue.String(exception.Message));
                }

                var key = row.GetString("name") ?? string.Empty;
                rows.Add(Tuple.Create(key + "\u0001" + (row.GetString("id") ?? string.Empty), row));
            }

            return rows
                .OrderBy(row => row.Item1, StringComparer.Ordinal)
                .Select(row => row.Item2)
                .ToList();
        }

        private static JsonValue ParameterJson(Parameter parameter, string scope)
        {
            var definition = parameter.Definition;
            var body = JsonValue.Object();
            body.Set("name", JsonValue.String(definition?.Name ?? string.Empty));
            body.Set("scope", JsonValue.String(scope));
            body.Set("id", JsonValue.String(ParameterIdText(parameter)));
            var builtIn = ModelInspectionCore.IdentifierText(ModelInspectionCore.ReflectionGet(definition, "BuiltInParameter"));
            body.Set("builtInParameter", builtIn is null ? JsonValue.Null() : JsonValue.String(builtIn));
            if (parameter.IsShared)
            {
                try
                {
                    body.Set("guid", JsonValue.String(parameter.GUID.ToString()));
                }
                catch
                {
                    body.Set("guid", JsonValue.Null());
                }
            }
            else
            {
                body.Set("guid", JsonValue.Null());
            }

            body.Set("storageType", JsonValue.String(parameter.StorageType.ToString()));
            body.Set("dataType", NullableText(ParameterDataType(parameter, definition)));
            body.Set("unit", NullableText(ParameterUnit(parameter, definition)));
            body.Set("isReadOnly", JsonValue.FromBoolean(parameter.IsReadOnly));
            body.Set("hasValue", JsonValue.FromBoolean(parameter.HasValue));
            body.Set("rawValue", RawParameterValue(parameter));
            body.Set("formattedValue", NullableText(FormattedParameterValue(parameter)));
            return body;
        }

        internal static string ParameterIdText(Parameter parameter)
        {
            var value = ModelInspectionCore.ReflectionGet(parameter, "Id");
            if (value is ElementId)
            {
                return ElementIds.ToNumber((ElementId)value).ToString(CultureInfo.InvariantCulture);
            }

            return value?.ToString() ?? string.Empty;
        }

        internal static string? ParameterDataType(Parameter parameter, Definition? definition)
        {
            var value = ModelInspectionCore.ReflectionInvoke(parameter, "GetTypeId") ??
                        ModelInspectionCore.ReflectionInvoke(definition, "GetTypeId") ??
                        ModelInspectionCore.ReflectionGet(definition, "ParameterType");
            return ModelInspectionCore.IdentifierText(value);
        }

        internal static string? ParameterUnit(Parameter parameter, Definition? definition)
        {
            var value = ModelInspectionCore.ReflectionInvoke(parameter, "GetUnitTypeId") ??
                        ModelInspectionCore.ReflectionGet(parameter, "DisplayUnitType") ??
                        ModelInspectionCore.ReflectionGet(definition, "UnitType");
            return ModelInspectionCore.IdentifierText(value);
        }

        internal static JsonValue RawParameterValue(Parameter parameter)
        {
            if (!parameter.HasValue)
            {
                return JsonValue.Null();
            }

            switch (parameter.StorageType)
            {
                case StorageType.Double:
                    return JsonValue.FromNumber(parameter.AsDouble());
                case StorageType.Integer:
                    return JsonValue.FromNumber(parameter.AsInteger());
                case StorageType.String:
                    return parameter.AsString() is null ? JsonValue.Null() : JsonValue.String(parameter.AsString());
                case StorageType.ElementId:
                    return JsonValue.String(ElementIds.ToNumber(parameter.AsElementId()).ToString(CultureInfo.InvariantCulture));
                default:
                    return JsonValue.Null();
            }
        }

        internal static string? FormattedParameterValue(Parameter parameter)
        {
            string? value = null;
            try
            {
                value = parameter.AsValueString();
            }
            catch
            {
                // Ниже пробуем типизированное значение.
            }

            if (!string.IsNullOrEmpty(value))
            {
                return value;
            }

            try
            {
                switch (parameter.StorageType)
                {
                    case StorageType.String:
                        return parameter.AsString();
                    case StorageType.Integer:
                        return parameter.AsInteger().ToString(CultureInfo.InvariantCulture);
                    case StorageType.Double:
                        return parameter.AsDouble().ToString("G17", CultureInfo.InvariantCulture);
                    case StorageType.ElementId:
                        return ElementIds.ToNumber(parameter.AsElementId()).ToString(CultureInfo.InvariantCulture);
                }
            }
            catch
            {
                return null;
            }

            return null;
        }

        private static JsonValue NullableText(string? value)
        {
            return value is null ? JsonValue.Null() : JsonValue.String(value);
        }

        private static JsonValue BoundingBox(Element element)
        {
            try
            {
                var box = element.get_BoundingBox(null);
                if (box is null)
                {
                    return JsonValue.Null();
                }

                var body = JsonValue.Object();
                body.Set("min", Lengths.Point(box.Min));
                body.Set("max", Lengths.Point(box.Max));
                body.Set("units", JsonValue.String("millimeters"));
                return body;
            }
            catch
            {
                return JsonValue.Null();
            }
        }

        private static JsonValue Relationships(Document document, Element element, Element? type)
        {
            var relationships = new List<JsonValue>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            if (type is not null)
            {
                AddRelation(document, relationships, seen, "type", type);
            }

            var instance = element as FamilyInstance;
            if (instance is not null)
            {
                try
                {
                    if (instance.Host is not null)
                    {
                        AddRelation(document, relationships, seen, "host", instance.Host);
                    }
                }
                catch
                {
                }

                try
                {
                    if (instance.SuperComponent is not null)
                    {
                        AddRelation(document, relationships, seen, "superComponent", instance.SuperComponent);
                    }
                }
                catch
                {
                }

                try
                {
                    foreach (var id in instance.GetSubComponentIds().Take(MaxRelationships))
                    {
                        AddRelation(document, relationships, seen, "subComponent", document.GetElement(id));
                    }
                }
                catch
                {
                }

                try
                {
                    if (instance.Symbol?.Family is not null)
                    {
                        AddRelation(document, relationships, seen, "family", instance.Symbol.Family);
                    }
                }
                catch
                {
                }
            }

            var levelId = ModelInspectionCore.SafeLevelId(element);
            AddRelation(document, relationships, seen, "level", levelId is null ? null : document.GetElement(levelId));
            AddRelation(document, relationships, seen, "ownerView", ElementById(document, ModelInspectionCore.ReflectionGet(element, "OwnerViewId")));
            AddRelation(document, relationships, seen, "group", ElementById(document, ModelInspectionCore.ReflectionGet(element, "GroupId")));
            AddRelation(document, relationships, seen, "assembly", ElementById(document, ModelInspectionCore.ReflectionGet(element, "AssemblyId")));
            var array = JsonValue.Array();
            foreach (var relationship in relationships.Take(MaxRelationships))
            {
                array.Add(relationship);
            }

            return array;
        }

        private static Element? ElementById(Document document, object? value)
        {
            if (!(value is ElementId))
            {
                return null;
            }

            var id = (ElementId)value;
            return id == ElementId.InvalidElementId ? null : document.GetElement(id);
        }

        private static void AddRelation(Document document, List<JsonValue> rows, HashSet<string> seen, string kind, Element? target)
        {
            if (target is null || rows.Count >= MaxRelationships)
            {
                return;
            }

            var key = kind + ":" + ModelInspectionCore.NumberText(target.Id);
            if (!seen.Add(key))
            {
                return;
            }

            var row = JsonValue.Object();
            row.Set("kind", JsonValue.String(kind));
            row.Set("id", JsonValue.String(ModelInspectionCore.NumberText(target.Id)));
            row.Set("uniqueId", JsonValue.String(target.UniqueId ?? string.Empty));
            row.Set("name", JsonValue.String(target.Name ?? string.Empty));
            row.Set("className", JsonValue.String(target.GetType().Name));
            row.Set("category", ModelInspectionCore.CategoryJson(target));
            rows.Add(row);
        }

        private static IEnumerable<object> LoadedApplicationDescriptors(UIApplication application)
        {
            var value = (ModelInspectionCore.ReflectionGet(application, "LoadedApplications") ??
                         ModelInspectionCore.ReflectionGet(ModelInspectionCore.ReflectionGet(application, "Application"), "LoadedApplications"))
                as System.Collections.IEnumerable;
            if (value is null)
            {
                yield break;
            }

            foreach (var descriptor in value)
            {
                if (descriptor is not null)
                {
                    yield return descriptor;
                }
            }
        }

        private static AddinRow DescriptorRow(object descriptor, List<Assembly> assemblies)
        {
            var className = TextProperty(descriptor, "ClassName") ?? TextProperty(descriptor, "FullClassName");
            var assemblyPath = TextProperty(descriptor, "AssemblyPath") ?? TextProperty(descriptor, "Assembly");
            var assembly = FindAssembly(assemblies, assemblyPath, className);
            var name = TextProperty(descriptor, "Name") ?? Path.GetFileNameWithoutExtension(assemblyPath ?? string.Empty);
            var addInId = ModelInspectionCore.IdentifierText(ModelInspectionCore.ReflectionGet(descriptor, "AddInId")) ??
                          ModelInspectionCore.IdentifierText(ModelInspectionCore.ReflectionInvoke(descriptor, "GetAddInId"));
            var clientId = ModelInspectionCore.IdentifierText(ModelInspectionCore.ReflectionGet(descriptor, "ClientId"));
            var vendorId = ModelInspectionCore.IdentifierText(ModelInspectionCore.ReflectionGet(descriptor, "VendorId"));
            var identifier = addInId ?? clientId ?? string.Empty;
            var row = new AddinRow
            {
                Name = name ?? string.Empty,
                ClassName = className ?? string.Empty,
                AssemblyName = assembly?.GetName().Name ?? Path.GetFileNameWithoutExtension(assemblyPath ?? string.Empty) ?? string.Empty,
                AssemblyPath = assembly is null ? assemblyPath ?? string.Empty : AssemblyLocation(assembly),
                AssemblyVersion = assembly?.GetName().Version?.ToString() ?? string.Empty,
                Identifier = identifier,
                AddInId = addInId ?? string.Empty,
                ClientId = clientId ?? string.Empty,
                VendorId = vendorId ?? string.Empty,
                LoadedInCurrentDomain = assembly is not null,
                Confidence = assembly is null ? "medium" : "high",
                Source = "revitLoadedApplications",
                IsMcp = IsMcpAssembly(assembly) ||
                        (assemblyPath ?? string.Empty).IndexOf("Neuro.RevitMcp", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        (className ?? string.Empty).IndexOf("Neuro.RevitMcp", StringComparison.OrdinalIgnoreCase) >= 0
            };
            return row;
        }

        private static string? TextProperty(object instance, string name)
        {
            return ModelInspectionCore.ReflectionGet(instance, name)?.ToString();
        }

        private static Assembly? FindAssembly(List<Assembly> assemblies, string? path, string? className)
        {
            var normalized = NormalizePath(path);
            if (!string.IsNullOrEmpty(normalized))
            {
                var exact = assemblies.FirstOrDefault(assembly =>
                    string.Equals(NormalizePath(AssemblyLocation(assembly)), normalized, StringComparison.OrdinalIgnoreCase));
                if (exact is not null)
                {
                    return exact;
                }
            }

            if (className is not null && !string.IsNullOrWhiteSpace(className))
            {
                foreach (var assembly in assemblies)
                {
                    try
                    {
                        if (assembly.GetType(className, false, false) is not null)
                        {
                            return assembly;
                        }
                    }
                    catch
                    {
                    }
                }
            }

            var stem = Path.GetFileNameWithoutExtension(path ?? string.Empty);
            return string.IsNullOrEmpty(stem)
                ? null
                : assemblies.FirstOrDefault(assembly => string.Equals(assembly.GetName().Name, stem, StringComparison.OrdinalIgnoreCase));
        }

        private static string AssemblyLocation(Assembly assembly)
        {
            try
            {
                return assembly.Location ?? string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }

        private static string NormalizePath(string? path)
        {
            if (path is null || string.IsNullOrWhiteSpace(path))
            {
                return string.Empty;
            }

            try
            {
                return Path.GetFullPath(path);
            }
            catch
            {
                return path.Trim();
            }
        }

        private static bool LooksLikeAddinAssembly(string? path)
        {
            if (path is null || string.IsNullOrWhiteSpace(path))
            {
                return false;
            }

            var normalized = NormalizePath(path).Replace('\\', '/');
            return normalized.IndexOf("/autodesk/revit/addins/", StringComparison.OrdinalIgnoreCase) >= 0 &&
                   normalized.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsMcpAssembly(Assembly? assembly)
        {
            return assembly is not null &&
                   string.Equals(assembly.GetName().Name, typeof(ModelInspectionTools).Assembly.GetName().Name, StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsRevitApiAssembly(Assembly assembly)
        {
            var name = assembly.GetName().Name ?? string.Empty;
            return name.Equals("RevitAPI", StringComparison.OrdinalIgnoreCase) ||
                   name.Equals("RevitAPIUI", StringComparison.OrdinalIgnoreCase) ||
                   name.StartsWith("RevitAPI", StringComparison.OrdinalIgnoreCase);
        }

        private static JsonValue AssemblyJson(Assembly assembly)
        {
            var body = JsonValue.Object();
            body.Set("assemblyName", JsonValue.String(assembly.GetName().Name ?? string.Empty));
            body.Set("assemblyVersion", JsonValue.String(assembly.GetName().Version?.ToString() ?? string.Empty));
            body.Set("path", JsonValue.String(AssemblyLocation(assembly)));
            body.Set("fullName", JsonValue.String(assembly.FullName ?? string.Empty));
            return body;
        }

        private static int Clamp(int value, int minimum, int maximum)
        {
            return Math.Max(minimum, Math.Min(value, maximum));
        }

        private sealed class AddinRow
        {
            public string Name { get; set; } = string.Empty;
            public string ClassName { get; set; } = string.Empty;
            public string AssemblyName { get; set; } = string.Empty;
            public string AssemblyPath { get; set; } = string.Empty;
            public string AssemblyVersion { get; set; } = string.Empty;
            public string Identifier { get; set; } = string.Empty;
            public string AddInId { get; set; } = string.Empty;
            public string ClientId { get; set; } = string.Empty;
            public string VendorId { get; set; } = string.Empty;
            public bool LoadedInCurrentDomain { get; set; }
            public string Confidence { get; set; } = string.Empty;
            public string Source { get; set; } = string.Empty;
            public bool IsMcp { get; set; }

            public bool Contains(string filter)
            {
                return ContainsText(Name, filter) || ContainsText(ClassName, filter) || ContainsText(AssemblyName, filter) ||
                       ContainsText(AssemblyPath, filter) || ContainsText(Identifier, filter) || ContainsText(AddInId, filter) ||
                       ContainsText(ClientId, filter) || ContainsText(VendorId, filter);
            }

            public JsonValue ToJson()
            {
                var body = JsonValue.Object();
                body.Set("name", JsonValue.String(Name ?? string.Empty));
                body.Set("className", JsonValue.String(ClassName ?? string.Empty));
                body.Set("assemblyName", JsonValue.String(AssemblyName ?? string.Empty));
                body.Set("path", JsonValue.String(AssemblyPath ?? string.Empty));
                body.Set("assemblyVersion", JsonValue.String(AssemblyVersion ?? string.Empty));
                body.Set("identifier", JsonValue.String(Identifier ?? string.Empty));
                var identifiers = JsonValue.Object();
                identifiers.Set("addInId", JsonValue.String(AddInId ?? string.Empty));
                identifiers.Set("clientId", JsonValue.String(ClientId ?? string.Empty));
                identifiers.Set("vendorId", JsonValue.String(VendorId ?? string.Empty));
                identifiers.Set("assemblyName", JsonValue.String(AssemblyName ?? string.Empty));
                body.Set("identifiers", identifiers);
                body.Set("loadedInCurrentDomain", JsonValue.FromBoolean(LoadedInCurrentDomain));
                body.Set("confidence", JsonValue.String(Confidence ?? string.Empty));
                body.Set("source", JsonValue.String(Source ?? string.Empty));
                body.Set("isMcp", JsonValue.FromBoolean(IsMcp));
                return body;
            }

            private static bool ContainsText(string value, string filter)
            {
                return !string.IsNullOrEmpty(value) && value.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0;
            }
        }
    }
}
