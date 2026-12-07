// [ai-assisted]
using Autodesk.Revit.DB;
using Neuro.RevitMcp.Wire;

namespace Neuro.RevitMcp
{
    /// <summary>
    /// Перевод длин между внутренними футами Revit и миллиметрами на границе MCP.
    /// </summary>
    internal static class Lengths
    {
        public static double ToInternal(double millimeters)
        {
#if REVIT2021_OR_GREATER
            return UnitUtils.ConvertToInternalUnits(millimeters, UnitTypeId.Millimeters);
#else
            return UnitUtils.ConvertToInternalUnits(millimeters, DisplayUnitType.DUT_MILLIMETERS);
#endif
        }

        public static double ToMillimeters(double internalFeet)
        {
#if REVIT2021_OR_GREATER
            return UnitUtils.ConvertFromInternalUnits(internalFeet, UnitTypeId.Millimeters);
#else
            return UnitUtils.ConvertFromInternalUnits(internalFeet, DisplayUnitType.DUT_MILLIMETERS);
#endif
        }

        public static JsonValue Point(XYZ point)
        {
            var value = JsonValue.Object();
            value.Set("x", JsonValue.FromNumber(ToMillimeters(point.X)));
            value.Set("y", JsonValue.FromNumber(ToMillimeters(point.Y)));
            value.Set("z", JsonValue.FromNumber(ToMillimeters(point.Z)));
            return value;
        }

        public static XYZ ToPoint(JsonValue value)
        {
            var x = value.GetDouble("x") ?? value.GetDouble("X");
            var y = value.GetDouble("y") ?? value.GetDouble("Y");
            var z = value.GetDouble("z") ?? value.GetDouble("Z");
            if (x is null || y is null || z is null)
            {
                throw new InvalidOperationException("У точки нет координат x, y, z в миллиметрах.");
            }

            return new XYZ(ToInternal(x.Value), ToInternal(y.Value), ToInternal(z.Value));
        }
    }
}
