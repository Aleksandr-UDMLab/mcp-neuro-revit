// [ai-assisted]
using System;
using Autodesk.Revit.DB;

namespace Neuro.RevitMcp
{
    /// <summary>
    /// Номер идентификатора элемента в виде, одинаковом для Revit 2020–2027.
    /// </summary>
    internal static class ElementIds
    {
        public static long ToNumber(ElementId elementId)
        {
#if REVIT2024_OR_GREATER
            return elementId.Value;
#else
            return elementId.IntegerValue;
#endif
        }

        public static ElementId FromNumber(long value)
        {
#if REVIT2024_OR_GREATER
            return new ElementId(value);
#else
            return new ElementId(checked((int)value));
#endif
        }

        public static string BuiltInName(Category category)
        {
            if (category is null)
            {
                return string.Empty;
            }

            var number = ToNumber(category.Id);
            if (number > int.MaxValue || number < int.MinValue)
            {
                return category.Name;
            }

            var builtIn = (BuiltInCategory)(int)number;
            if (!Enum.IsDefined(typeof(BuiltInCategory), builtIn))
            {
                return category.Name;
            }

            return builtIn.ToString();
        }
    }
}
