// [ai-assisted]
namespace Neuro.RevitMcp.Server;

/// <summary>
/// Считает команды, которые сервер выполняет прямо сейчас.
/// Нужен SelfUpdateWatchdog, чтобы не выгружать процесс посреди работы.
/// </summary>
public static class ServerActivity
{
    private static int s_inFlight;

    /// <summary>
    /// Сколько команд выполняется в текущий момент.
    /// </summary>
    public static int InFlight => Volatile.Read(ref s_inFlight);

    /// <summary>
    /// Отмечает начало команды; конец — когда вызовут Dispose у возвращённой области.
    /// </summary>
    public static IDisposable Track()
    {
        Interlocked.Increment(ref s_inFlight);
        return new TrackScope();
    }

    private sealed class TrackScope : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                Interlocked.Decrement(ref s_inFlight);
            }
        }
    }
}
