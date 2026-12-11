// [ai-assisted]
using System.Security.Cryptography;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Neuro.RevitMcp.Server;

/// <summary>
/// Следит за файлами сервера на диске и выгружает процесс, когда деплой их заменил.
/// Хост MCP сам запускает сервер заново при следующем обращении — уже из новых файлов,
/// поэтому старые процессы не остаются в памяти со старым кодом.
/// Смотреть только за exe нельзя: для self-contained сборки exe — это апхост-заглушка,
/// которая между сборками не меняется; весь код живёт в Neuro.RevitMcp.Server.dll.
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

        // Код сервера в Neuro.RevitMcp.Server.dll рядом с exe; exe-апхост между сборками байт-в-байт тот же
        var dllPath = Path.ChangeExtension(path, ".dll");
        var watchedPaths = File.Exists(dllPath) ? new[] { path, dllPath } : new[] { path };

        var initialHash = TryHash(watchedPaths);
        if (initialHash is null)
        {
            _logger.LogWarning("SelfUpdateWatchdog не смог прочитать {Path} на старте и отключился.", path);
            return;
        }

        _logger.LogInformation("SelfUpdateWatchdog следит за {Path}.", string.Join(", ", watchedPaths));

        using var timer = new PeriodicTimer(CheckInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                var currentHash = TryHash(watchedPaths);
                if (currentHash is null)
                {
                    // Файл занят перезаписью — проверим на следующем круге
                    continue;
                }

                if (currentHash.SequenceEqual(initialHash))
                {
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

    private static byte[]? TryHash(string[] paths)
    {
        try
        {
            using var sha = SHA256.Create();
            foreach (var path in paths)
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var buffer = new byte[81920];
                int read;
                while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    sha.TransformBlock(buffer, 0, read, null, 0);
                }
            }

            sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            return sha.Hash;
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
