// [ai-assisted]
namespace Neuro.RevitMcp
{
    /// <summary>
    /// Запрет записи в модель до конца сессии Revit, если проверка включила только чтение.
    /// </summary>
    internal static class AccessMode
    {
        public static bool ReadOnly { get; set; }
    }
}
