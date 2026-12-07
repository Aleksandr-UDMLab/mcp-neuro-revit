// [ai-assisted]
using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;
using Neuro.RevitMcp.Wire;

namespace Neuro.RevitMcp
{
    /// <summary>
    /// Краткое описание элемента для проверки: идентификатор, категория, коробка в миллиметрах.
    /// </summary>
    internal static class ElementSummary
    {
        private const int ParameterLimit = 25;

        public static JsonValue Describe(Document document, Element element)
        {
            var body = JsonValue.Object();
            body.Set("id", JsonValue.String(ElementIds.ToNumber(element.Id).ToString()));
            body.Set("name", JsonValue.String(element.Name ?? string.Empty));
            body.Set("category", JsonValue.String(element.Category is null ? string.Empty : ElementIds.BuiltInName(element.Category)));
            body.Set("familyName", JsonValue.String(FamilyName(element)));
            body.Set("level", LevelName(document, element));
            body.Set("boundingBox", Box(element));
            body.Set("parameters", Parameters(element));
            return body;
        }

        public static JsonValue DescribeMany(Document document, IEnumerable<Element> elements, int limit)
        {
            var array = JsonValue.Array();
            var count = 0;
            foreach (var element in elements)
            {
                if (element is null)
                {
                    continue;
                }

                if (count >= limit)
                {
                    break;
                }

                array.Add(Describe(document, element));
                count++;
            }

            return array;
        }

        private static string FamilyName(Element element)
        {
            var familyInstance = element as FamilyInstance;
            if (familyInstance?.Symbol is null)
            {
                return string.Empty;
            }

            return familyInstance.Symbol.FamilyName ?? string.Empty;
        }

        private static JsonValue LevelName(Document document, Element element)
        {
            if (element.LevelId is null || element.LevelId == ElementId.InvalidElementId)
            {
                return JsonValue.Null();
            }

            var level = document.GetElement(element.LevelId) as Level;
            if (level is null)
            {
                return JsonValue.Null();
            }

            return JsonValue.String(level.Name ?? string.Empty);
        }

        private static JsonValue Box(Element element)
        {
            var box = element.get_BoundingBox(null);
            if (box is null)
            {
                return JsonValue.Null();
            }

            var body = JsonValue.Object();
            body.Set("min", Lengths.Point(box.Min));
            body.Set("max", Lengths.Point(box.Max));
            return body;
        }

        private static JsonValue Parameters(Element element)
        {
            var array = JsonValue.Array();
            var count = 0;
            foreach (Parameter parameter in element.Parameters)
            {
                if (count >= ParameterLimit)
                {
                    break;
                }

                if (parameter?.Definition is null)
                {
                    continue;
                }

                var display = parameter.AsValueString();
                if (string.IsNullOrEmpty(display) && parameter.StorageType == StorageType.String)
                {
                    display = parameter.AsString();
                }

                var item = JsonValue.Object();
                item.Set("name", JsonValue.String(parameter.Definition.Name ?? string.Empty));
                item.Set("value", display is null ? JsonValue.Null() : JsonValue.String(display));
                array.Add(item);
                count++;
            }

            return array;
        }
    }
}
