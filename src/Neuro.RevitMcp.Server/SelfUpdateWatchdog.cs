// [ai-assisted]
using System.Security.Cryptography;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Neuro.RevitMcp.Server;

/// <summary>
/// Следит за файлом сервера на диске и выгружает процесс, когда деплой заменил exe.
/// Хост MCP сам запускает сервер заново при следующем обращении — уже из нового файла,
/// поэтому старые процессы не остаются в памяти со старым кодом.
/// </summary>
public sealed class SelfUpdateWatchdog : BackgroundService
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan DrainPollInterval = TimeSpan.FromMilliseconds(500);

    private readonly ILogger<SelfUpdateWatchdog> _logger;

    public SelfUpdateWatchdog(ILogger<SelfUpdateWatchdog> logger)
    {
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var path = Environment.ProcessPath;
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            return;
        }

        var initialHash = TryHash(path);
        if (initialHash is null)
        {
            return;
        }

        using var timer = new PeriodicTimer(CheckInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                var currentHash = TryHash(path);
                if (currentHash is null || currentHash.SequenceEqual(initialHash))
                {
                    // Файл не изменился или занят перезаписью — проверим на следующем круге
                    continue;
                }

                _logger.LogInformation(
                    "Файл сервера заменён деплоем; процесс выгружается и будет перезапущен хостом из нового файла.");
                while (ServerActivity.InFlight > 0 && !stoppingToken.IsCancellationRequested)
                {
                    // Дожидаемся конца уже идущих команд, чтобы не обрывать работу посередине
                    await Task.Delay(DrainPollInterval, stoppingToken);
                }

                Environment.Exit(0);
            }
        }
        catch (OperationCanceledException)
        {
            // Остановка хоста — штатное завершение
        }
    }

    private static byte[]? TryHash(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var sha = SHA256.Create();
            return sha.ComputeHash(stream);
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }
}
