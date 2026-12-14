// [ai-assisted]
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Neuro.RevitMcp.Wire;

namespace Neuro.RevitMcp
{
    /// <summary>
    /// Общие read-only фильтры и компактные описания элементов для инспекции модели.
    /// </summary>
    internal static class ModelInspectionCore
    {
        public const int QueryLimitMaximum = 500;
        public const int ParameterLimitMaximum = 500;

        public static UIDocument RequireUiDocument(UIApplication application)
        {
            var uiDocument = application?.ActiveUIDocument;
            if (uiDocument?.Document is null)
            {
                throw new InvalidOperationException("В Revit нет открытого проекта.");
            }

            return uiDocument;
        }

        public static JsonValue DocumentIdentity(Document document)
        {
            var body = JsonValue.Object();
            body.Set("title", JsonValue.String(document.Title ?? string.Empty));
            body.Set("path", JsonValue.String(document.PathName ?? string.Empty));
            body.Set("hash", JsonValue.FromNumber(document.GetHashCode()));
            return body;
        }

        public static string DocumentKey(Document document)
        {
            return System.Diagnostics.Process.GetCurrentProcess().Id + ":" + document.GetHashCode().ToString(CultureInfo.InvariantCulture);
        }

        public static ModelScope ReadScope(JsonValue arguments)
        {
            return new ModelScope
            {
                Category = Clean(arguments.GetString("category") ?? arguments.GetString("builtInCategory")),
                ClassName = Clean(arguments.GetString("className") ?? arguments.GetString("class")),
                Name = Clean(arguments.GetString("name") ?? arguments.GetString("nameContains")),
                Level = Clean(arguments.GetString("level") ?? arguments.GetString("levelName") ?? arguments.GetString("levelId")),
                TypeName = Clean(arguments.GetString("type") ?? arguments.GetString("typeName")),
                TypeId = Clean(arguments.GetString("typeId")),
                View = Clean(arguments.GetString("view") ?? arguments.GetString("viewId") ?? arguments.GetString("viewName")),
                Selection = arguments.GetBoolean("selection") == true,
                IncludeTypes = arguments.GetBoolean("includeTypes") == true
            };
        }

        public static List<Element> CollectMatching(UIApplication application, Document document, ModelScope scope, int maximumToCollect = 0)
        {
            IEnumerable<Element> source;
            if (scope.Selection)
            {
                source = application.ActiveUIDocument?.Selection.GetElementIds()
                    .Select(id => document.GetElement(id))
                    .Where(element => element is not null) ?? Enumerable.Empty<Element>();
            }
            else if (!string.IsNullOrWhiteSpace(scope.View))
            {
                var view = ResolveView(document, scope.View ?? string.Empty);
                if (view is null)
                {
                    throw new InvalidOperationException("Вид '" + scope.View + "' не найден.");
                }

                scope.ResolvedViewId = ElementIds.ToNumber(view.Id).ToString(CultureInfo.InvariantCulture);
                source = WithNativeClassFilter(new FilteredElementCollector(document, view.Id), scope.IncludeTypes).Cast<Element>();
            }
            else
            {
                source = WithNativeClassFilter(new FilteredElementCollector(document), scope.IncludeTypes).Cast<Element>();
            }

            var rows = new List<Element>();
            foreach (var element in source)
            {
                if (element is null || (!scope.IncludeTypes && element is ElementType) || !Matches(document, element, scope))
                {
                    continue;
                }

                rows.Add(element);
                if (maximumToCollect > 0 && rows.Count >= maximumToCollect)
                {
                    break;
                }
            }

            rows.Sort(CompareElements);
            return rows;
        }

        public static List<Element> ElementsByUniqueIds(Document document, IEnumerable<string> uniqueIds)
        {
            var rows = new List<Element>();
            foreach (var uniqueId in uniqueIds)
            {
                var element = document.GetElement(uniqueId);
                if (element is not null)
                {
                    rows.Add(element);
                }
            }

            rows.Sort(CompareElements);
            return rows;
        }

        public static int CompareElements(Element left, Element right)
        {
            var byId = ElementIds.ToNumber(left.Id).CompareTo(ElementIds.ToNumber(right.Id));
            if (byId != 0)
            {
                return byId;
            }

            return string.Compare(left.UniqueId ?? string.Empty, right.UniqueId ?? string.Empty, StringComparison.Ordinal);
        }

        public static bool Matches(Document document, Element element, ModelScope scope)
        {
            if (!MatchesCategory(element, scope.Category))
            {
                return false;
            }

            if (!string.IsNullOrWhiteSpace(scope.ClassName) &&
                !string.Equals(element.GetType().Name, scope.ClassName, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(element.GetType().FullName, scope.ClassName, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (!string.IsNullOrWhiteSpace(scope.Name) &&
                (element.Name ?? string.Empty).IndexOf(scope.Name ?? string.Empty, StringComparison.OrdinalIgnoreCase) < 0)
            {
                return false;
            }

            if (!string.IsNullOrWhiteSpace(scope.Level) && !MatchesLevel(document, element, scope.Level ?? string.Empty))
            {
                return false;
            }

            if ((!string.IsNullOrWhiteSpace(scope.TypeName) || !string.IsNullOrWhiteSpace(scope.TypeId)) &&
                !MatchesType(document, element, scope))
            {
                return false;
            }

            return true;
        }

        public static JsonValue CompactElement(Document document, Element element)
        {
            var type = SafeType(document, element) ?? (element is ElementType ? element : null);
            var body = JsonValue.Object();
            body.Set("id", JsonValue.String(NumberText(element.Id)));
            body.Set("uniqueId", JsonValue.String(element.UniqueId ?? string.Empty));
            body.Set("name", JsonValue.String(element.Name ?? string.Empty));
            body.Set("className", JsonValue.String(element.GetType().Name));
            body.Set("category", CategoryJson(element));
            body.Set("familyName", JsonValue.String(FamilyName(element, type)));
            body.Set("level", LevelJson(document, element));
            if (type is not null)
            {
                var typeBody = JsonValue.Object();
                typeBody.Set("id", JsonValue.String(NumberText(type.Id)));
                typeBody.Set("name", JsonValue.String(type.Name ?? string.Empty));
                typeBody.Set("familyName", JsonValue.String(FamilyName(type, type)));
                body.Set("type", typeBody);
            }
            else
            {
                body.Set("type", JsonValue.Null());
            }

            return body;
        }

        public static JsonValue CategoryJson(Element element)
        {
            if (element.Category is null)
            {
                return JsonValue.Null();
            }

            var body = JsonValue.Object();
            body.Set("id", JsonValue.String(NumberText(element.Category.Id)));
            body.Set("name", JsonValue.String(element.Category.Name ?? string.Empty));
            body.Set("builtInCategory", JsonValue.String(ElementIds.BuiltInName(element.Category)));
            return body;
        }

        public static JsonValue LevelJson(Document document, Element element)
        {
            var levelId = SafeLevelId(element);
            if (levelId is null || levelId == ElementId.InvalidElementId)
            {
                return JsonValue.Null();
            }

            var level = document.GetElement(levelId) as Level;
            if (level is null)
            {
                return JsonValue.Null();
            }

            var body = JsonValue.Object();
            body.Set("id", JsonValue.String(NumberText(level.Id)));
            body.Set("name", JsonValue.String(level.Name ?? string.Empty));
            return body;
        }

        public static Element? SafeType(Document document, Element element)
        {
            try
            {
                var typeId = element.GetTypeId();
                return typeId is null || typeId == ElementId.InvalidElementId ? null : document.GetElement(typeId);
            }
            catch
            {
                return null;
            }
        }

        public static string FamilyName(Element element, Element? type)
        {
            try
            {
                var instance = element as FamilyInstance;
                if (instance?.Symbol?.Family?.Name is not null)
                {
                    return instance.Symbol.Family.Name;
                }

                var symbol = type as FamilySymbol;
                if (symbol?.Family?.Name is not null)
                {
                    return symbol.Family.Name;
                }

                var familyName = type?.get_Parameter(BuiltInParameter.ALL_MODEL_FAMILY_NAME)?.AsValueString();
                if (familyName is not null && familyName.Length != 0)
                {
                    return familyName;
                }
            }
            catch
            {
                // Имя семейства — необязательное поле компактного ответа.
            }

            return string.Empty;
        }

        public static ElementId? SafeLevelId(Element element)
        {
            try
            {
                return element.LevelId;
            }
            catch
            {
                return null;
            }
        }

        public static string NumberText(ElementId id)
        {
            return ElementIds.ToNumber(id).ToString(CultureInfo.InvariantCulture);
        }

        public static string? Clean(string? value)
        {
            return value is null || string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }

        public static string StableLower(string? value)
        {
            return (value ?? string.Empty).Trim().ToLowerInvariant();
        }

        public static string? Truncate(string? value, int maximum)
        {
            if (value is null || value.Length <= maximum)
            {
                return value;
            }

            return value.Substring(0, maximum);
        }

        public static object? ReflectionGet(object? instance, string name)
        {
            if (instance is null)
            {
                return null;
            }

            try
            {
                var property = instance.GetType().GetProperty(name);
                return property is null ? null : property.GetValue(instance, null);
            }
            catch
            {
                return null;
            }
        }

        public static object? ReflectionInvoke(object? instance, string name)
        {
            if (instance is null)
            {
                return null;
            }

            try
            {
                var method = instance.GetType().GetMethods().FirstOrDefault(candidate =>
                    candidate.Name == name && candidate.GetParameters().Length == 0);
                return method is null ? null : method.Invoke(instance, null);
            }
            catch
            {
                return null;
            }
        }

        public static string? IdentifierText(object? value)
        {
            if (value is null)
            {
                return null;
            }

            try
            {
                var typeId = ReflectionGet(value, "TypeId");
                if (typeId is not null)
                {
                    return typeId.ToString();
                }

                return value.ToString();
            }
            catch
            {
                return null;
            }
        }

        private static FilteredElementCollector WithNativeClassFilter(FilteredElementCollector collector, bool includeTypes)
        {
            if (!includeTypes)
            {
                return collector.WhereElementIsNotElementType();
            }

            return collector.WherePasses(new LogicalOrFilter(
                new ElementIsElementTypeFilter(false),
                new ElementIsElementTypeFilter(true)));
        }

        private static bool MatchesCategory(Element element, string? filter)
        {
            if (filter is null || string.IsNullOrWhiteSpace(filter))
            {
                return true;
            }

            if (element.Category is null)
            {
                return false;
            }

            long numeric;
            if (long.TryParse(filter, NumberStyles.Integer, CultureInfo.InvariantCulture, out numeric))
            {
                return ElementIds.ToNumber(element.Category.Id) == numeric;
            }

            var builtInName = ElementIds.BuiltInName(element.Category);
            if (string.Equals(builtInName, filter, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(element.Category.Name, filter, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            var normalized = filter.StartsWith("OST_", StringComparison.OrdinalIgnoreCase) ? filter : "OST_" + filter;
            return string.Equals(builtInName, normalized, StringComparison.OrdinalIgnoreCase);
        }

        private static bool MatchesLevel(Document document, Element element, string filter)
        {
            var levelId = SafeLevelId(element);
            if (levelId is null || levelId == ElementId.InvalidElementId)
            {
                return false;
            }

            long numeric;
            if (long.TryParse(filter, NumberStyles.Integer, CultureInfo.InvariantCulture, out numeric))
            {
                return ElementIds.ToNumber(levelId) == numeric;
            }

            var level = document.GetElement(levelId) as Level;
            return level is not null && string.Equals(level.Name, filter, StringComparison.OrdinalIgnoreCase);
        }

        private static bool MatchesType(Document document, Element element, ModelScope scope)
        {
            var type = element is ElementType && scope.IncludeTypes ? element : SafeType(document, element);
            if (type is null)
            {
                return false;
            }

            if (!string.IsNullOrWhiteSpace(scope.TypeId))
            {
                long numeric;
                return long.TryParse(scope.TypeId ?? string.Empty, NumberStyles.Integer, CultureInfo.InvariantCulture, out numeric) &&
                       ElementIds.ToNumber(type.Id) == numeric;
            }

            return string.Equals(type.Name, scope.TypeName, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(FamilyName(element, type), scope.TypeName, StringComparison.OrdinalIgnoreCase);
        }

        private static View? ResolveView(Document document, string text)
        {
            long numeric;
            if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out numeric))
            {
                return document.GetElement(ElementIds.FromNumber(numeric)) as View;
            }

            return new FilteredElementCollector(document)
                .OfClass(typeof(View))
                .Cast<View>()
                .FirstOrDefault(view => string.Equals(view.Name, text, StringComparison.OrdinalIgnoreCase));
        }
    }

    internal sealed class ModelScope
    {
        public string? Category { get; set; }
        public string? ClassName { get; set; }
        public string? Name { get; set; }
        public string? Level { get; set; }
        public string? TypeName { get; set; }
        public string? TypeId { get; set; }
        public string? View { get; set; }
        public string? ResolvedViewId { get; set; }
        public bool Selection { get; set; }
        public bool IncludeTypes { get; set; }
        public List<string> SelectionUniqueIds { get; set; } = new List<string>();

        public string Key()
        {
            var parts = new List<string>
            {
                "category=" + ModelInspectionCore.StableLower(Category),
                "class=" + ModelInspectionCore.StableLower(ClassName),
                "name=" + ModelInspectionCore.StableLower(Name),
                "level=" + ModelInspectionCore.StableLower(Level),
                "typeName=" + ModelInspectionCore.StableLower(TypeName),
                "typeId=" + ModelInspectionCore.StableLower(TypeId),
                "view=" + ModelInspectionCore.StableLower(ResolvedViewId ?? View),
                "selection=" + (Selection ? "1" : "0"),
                "includeTypes=" + (IncludeTypes ? "1" : "0")
            };
            if (Selection)
            {
                var ids = SelectionUniqueIds.OrderBy(value => value, StringComparer.Ordinal).ToList();
                parts.Add("selectionIds=" + string.Join(",", ids));
            }

            return string.Join("|", parts);
        }

        public JsonValue ToJson()
        {
            var body = JsonValue.Object();
            SetString(body, "category", Category);
            SetString(body, "className", ClassName);
            SetString(body, "name", Name);
            SetString(body, "level", Level);
            SetString(body, "typeName", TypeName);
            SetString(body, "typeId", TypeId);
            SetString(body, "view", ResolvedViewId ?? View);
            body.Set("selection", JsonValue.FromBoolean(Selection));
            body.Set("includeTypes", JsonValue.FromBoolean(IncludeTypes));
            return body;
        }

        private static void SetString(JsonValue body, string name, string? value)
        {
            body.Set(name, value is null ? JsonValue.Null() : JsonValue.String(value));
        }
    }
}
