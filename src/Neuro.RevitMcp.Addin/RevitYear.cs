// [ai-assisted]
namespace Neuro.RevitMcp
{
    /// <summary>
    /// Год Revit, под который собрана эта копия плагина.
    /// </summary>
    internal static class RevitYear
    {
#if REVIT2020
        public const int Value = 2020;
#elif REVIT2021
        public const int Value = 2021;
#elif REVIT2022
        public const int Value = 2022;
#elif REVIT2023
        public const int Value = 2023;
#elif REVIT2024
        public const int Value = 2024;
#elif REVIT2025
        public const int Value = 2025;
#elif REVIT2026
        public const int Value = 2026;
#elif REVIT2027
        public const int Value = 2027;
#else
#error Конфигурация сборки не содержит год Revit.
#endif
    }
}
