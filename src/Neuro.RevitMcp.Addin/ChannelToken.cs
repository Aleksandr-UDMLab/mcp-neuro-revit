// [ai-assisted]
using System;

namespace Neuro.RevitMcp
{
    /// <summary>
    /// Случайный токен этой копии Revit: без него любой локальный процесс мог бы
    /// исполнять код в модели. Токен живёт только в файле инстанса в профиле пользователя.
    /// </summary>
    internal static class ChannelToken
    {
        public static readonly string Value = Guid.NewGuid().ToString("N");
    }
}
