// [ai-assisted]
using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using ModelContextProtocol.Server;

namespace Neuro.RevitMcp.Server;

/// <summary>
/// Live-диагностика конкретного процесса Revit без Revit API и без рабочего канала add-in.
/// Все инструменты fail closed по явному положительному PID и не меняют default/pin маршрутизации.
/// </summary>
[McpServerToolType]
public sealed class DiagnosticsTools
{
    /// <summary>
    /// Пассивно ищет вероятные модальные диалоги в точном PID Revit.
    /// </summary>
    [McpServerTool(ReadOnly = true, Name = "get_blocking_dialogs")]
    [Description("Read-only Win32 inspection of visible dialogs for a specific Revit instance by required PID, without the Revit API or channel; works even when the UI is busy. Returns bounded titles, class, handles, and up to 8 buttons; clicks nothing. likely means strong blocking evidence, possible only a candidate. Does not change default/pin.")]
    public string GetBlockingDialogs(
        [Description("Required positive PID of the exact Revit process. Substitution of another PID is forbidden.")] int processId,
        [Description("true — include possible candidates; false — only likely.")] bool includePossible = true,
        [Description("Maximum logical dialogs after duplicate merging, 1–20.")] int maxDialogs = 10)
    {
        if (!DiagnosticsShared.TryOpenLiveRevit(processId, out var process, out var error))
        {
            return DiagnosticsShared.ErrorJson(error ?? "PID не подтверждён как Revit.", new { processId });
        }

        using var target = process!;
        var maximum = DiagnosticsShared.Clamp(maxDialogs, 1, 20);
        IReadOnlyList<RevitWindowProbe.DialogInfo> allDialogs;
        try
        {
            allDialogs = RevitWindowProbe.InspectBlockingDialogs(processId);
        }
        catch (Exception exception)
        {
            return DiagnosticsShared.ErrorJson(
                "Осмотр окон PID " + processId + " завершился отказом (" + exception.GetType().Name + "); это не ответ «диалогов нет».",
                new { processId });
        }

        var filteredDialogs = allDialogs
            .Where(dialog => includePossible || dialog.Confidence == "likely")
            .ToArray();
        var dialogs = filteredDialogs
            .Take(maximum)
            .Select(dialog => new
            {
                confidence = dialog.Confidence,
                title = dialog.Title,
                className = dialog.ClassName,
                handles = dialog.Handles.Select(HandleHex).ToArray(),
                handleValues = dialog.Handles,
                ownerHandles = dialog.OwnerHandles.Select(HandleHex).ToArray(),
                buttons = dialog.Buttons,
                reasons = dialog.Reasons,
                duplicateCount = dialog.Handles.Count,
                mainWindowDisabled = dialog.MainWindowDisabled
            })
            .ToArray();

        return DiagnosticsShared.ToJson(new
        {
            ok = true,
            processId,
            checkedAtUtc = DiagnosticsShared.UtcText(DateTimeOffset.UtcNow),
            processResponding = TryReadBoolean(target, item => item.Responding),
            dialogCount = dialogs.Length,
            likelyCount = allDialogs.Count(dialog => dialog.Confidence == "likely"),
            possibleCount = allDialogs.Count(dialog => dialog.Confidence != "likely"),
            omittedCount = Math.Max(0, filteredDialogs.Length - dialogs.Length),
            dialogs,
            limits = new
            {
                maxDialogs = maximum,
                maxButtonsPerDialog = 8,
                maxTextLength = 160
            },
            note = "Только пассивное наблюдение Win32. Кнопки не нажимаются; possible не является доказательством модальности."
        });
    }

    /// <summary>
    /// Собирает снимок процесса, канала, диалогов и журнала без обращения к Revit API.
    /// </summary>
    [McpServerTool(ReadOnly = true, Name = "get_revit_health")]
    [Description("Read-only health of a specific Revit instance by required PID without the Revit API. Reports liveness, year, start time, UI responsiveness, CPU/memory, channel file, probable dialogs, and freshness of the real journal. Presence of the channel is NOT readiness. Returns reasons and recommendations; clicks nothing and does not change default/pin.")]
    public async Task<string> GetRevitHealth(
        [Description("Required positive PID of the exact Revit process. Substitution of another PID is forbidden.")] int processId,
        CancellationToken cancellationToken = default)
    {
        if (!DiagnosticsShared.TryOpenLiveRevit(processId, out var process, out var error))
        {
            return DiagnosticsShared.ErrorJson(error ?? "PID не подтверждён как Revit.", new { processId });
        }

        using var target = process!;
        var executablePath = DiagnosticsShared.TryReadProcessPath(target);
        var executableYear = DiagnosticsShared.InferYearFromPath(executablePath);
        var startUtc = DiagnosticsShared.TryReadProcessStartUtc(target);
        var cpuBefore = TryReadCpu(target);
        var stopwatch = Stopwatch.StartNew();
        await Task.Delay(250, cancellationToken).ConfigureAwait(false);
        stopwatch.Stop();

        try
        {
            target.Refresh();
        }
        catch
        {
            // Остальные поля ниже станут null, диагностика не должна падать целиком.
        }

        var cpuAfter = TryReadCpu(target);
        double? cpuPercent = null;
        if (cpuBefore.HasValue && cpuAfter.HasValue && stopwatch.Elapsed.TotalSeconds > 0)
        {
            cpuPercent = Math.Round(
                Math.Max(0, (cpuAfter.Value - cpuBefore.Value).TotalSeconds) / stopwatch.Elapsed.TotalSeconds / Environment.ProcessorCount * 100,
                1);
        }

        var aliveAfterRefresh = TryReadBoolean(target, item => !item.HasExited);
        var responding = TryReadBoolean(target, item => item.Responding);
        var workingSetBytes = TryReadInt64(target, item => item.WorkingSet64);
        var privateBytes = TryReadInt64(target, item => item.PrivateMemorySize64);
        var threadCount = TryReadInt32(target, item => item.Threads.Count);
        var mainWindowHandle = TryReadInt64(target, item => item.MainWindowHandle.ToInt64());
        var mainWindowTitle = CleanProcessValue(target, item => item.MainWindowTitle, 160);
        var channel = ReadChannelProbe(processId);
        var channelMatchesStart = ChannelFileMatchesProcessStart(channel, startUtc);
        var channelPayload = ChannelPayload(channel);
        channelPayload["matchesProcessStart"] = channelMatchesStart;
        var catalogYear = channel.Year;
        var identityCatalogYear = channelMatchesStart ? catalogYear : null;
        var revitYear = executableYear ?? identityCatalogYear;
        var yearEvidence = executableYear is not null
            ? "executablePath"
            : identityCatalogYear is not null
                ? "channelCatalogSameStartup"
                : "unknown";

        IReadOnlyList<RevitWindowProbe.DialogInfo> dialogs;
        string? dialogProbeError = null;
        try
        {
            dialogs = RevitWindowProbe.InspectBlockingDialogs(processId);
        }
        catch (Exception exception)
        {
            dialogs = Array.Empty<RevitWindowProbe.DialogInfo>();
            dialogProbeError = exception.GetType().Name;
        }

        var likelyDialogs = dialogs.Count(dialog => dialog.Confidence == "likely");
        DiagnosticsJournal.JournalSelection? journalSelection = null;
        Dictionary<string, object?>? journal = null;
        if (revitYear.HasValue && revitYear.Value is >= 2020 and <= 2027)
        {
            journalSelection = DiagnosticsJournal.Select(processId, revitYear.Value, startUtc);
            journal = JournalPayload(journalSelection);
        }
        else
        {
            journal = new Dictionary<string, object?>
            {
                ["status"] = "notChecked",
                ["selected"] = false,
                ["freshness"] = "unknown",
                ["message"] = "Год Revit не определён или вне поддерживаемого диапазона 2020–2027."
            };
        }

        var reasons = new List<string>();
        var recommendations = new List<string>();
        var notes = new List<string>();
        if (aliveAfterRefresh == false)
        {
            reasons.Add("Процесс завершился во время короткой проверки health.");
            recommendations.Add("Запусти нужный Revit заново и передавай новый PID явно; старый PID не переиспользовать.");
        }

        if (responding == false)
        {
            reasons.Add("UI-поток Revit не отвечает: это может быть модальный диалог, длительный расчёт или зависание.");
            recommendations.Add("Сначала проверь get_blocking_dialogs и get_journal_errors для того же PID; не повторяй мутации вслепую.");
        }

        if (responding is null)
        {
            reasons.Add("Windows не позволила надёжно определить responding процесса.");
        }

        if (dialogProbeError is not null)
        {
            reasons.Add("Осмотр окон завершился отказом (" + dialogProbeError + "); блокирующие диалоги не исключены.");
            recommendations.Add("Проверь этот Revit вручную: отказ осмотра не означает ни наличие, ни отсутствие диалогов.");
        }
        else if (likelyDialogs > 0)
        {
            reasons.Add("Обнаружены вероятные блокирующие диалоги: " + likelyDialogs + ".");
            recommendations.Add("Закрой диалог в этом Revit вручную; для известных стартовых диалогов можно использовать finish_revit_startup с тем же PID.");
        }
        else if (dialogs.Count > 0)
        {
            reasons.Add("Есть окна-кандидаты possible; их модальность не доказана.");
        }

        if (channel.State == "absent")
        {
            reasons.Add("Файл канала add-in для этого PID не найден: add-in мог не загрузиться или ещё не зарегистрироваться.");
            recommendations.Add("Проверь стартовые диалоги доверия add-in и перезапусти Revit после разрешения загрузки.");
        }
        else if (channel.State is "malformed" or "pidMismatch")
        {
            reasons.Add("Файл канала для PID повреждён или не принадлежит этому процессу.");
        }
        else if (channel.State == "registered")
        {
            notes.Add("Файл канала есть, но это только регистрация endpoint, а не доказательство готовности TCP, add-in или Revit API.");
        }

        if (executableYear is not null && catalogYear is not null && executableYear != catalogYear)
        {
            reasons.Add("Год из пути Revit " + executableYear + " не совпадает с годом файла канала " + catalogYear + ".");
        }

        if (executableYear is null && catalogYear is not null && !channelMatchesStart)
        {
            reasons.Add("Год из endpoint-файла не использован как доказательство: файл не привязан ко времени этого запуска.");
        }

        if (revitYear is null)
        {
            reasons.Add("Не удалось определить год Revit ни по пути exe, ни по файлу канала.");
        }
        else if (journalSelection is not null)
        {
            if (!journalSelection.Selected)
            {
                reasons.Add("Реальный журнал Revit не связан с этим PID надёжно: " + journalSelection.Message);
            }
            else if (journalSelection.BindingConfidence != "high")
            {
                reasons.Add("Привязка журнала к PID имеет confidence=" + journalSelection.BindingConfidence + ".");
            }

            if (journalSelection.Ambiguous)
            {
                recommendations.Add("При параллельных сеансах одного года сверяй PID и время старта; не переноси выводы журнала на другой процесс.");
            }
        }

        if (cpuPercent.HasValue && cpuPercent.Value >= 80 && responding == false)
        {
            notes.Add("Высокий CPU вместе с неотвечающим UI больше похож на активный расчёт, чем на мёртвое зависание.");
        }

        if (privateBytes.HasValue && privateBytes.Value > 8L * 1024 * 1024 * 1024)
        {
            notes.Add("Private memory больше 8 ГиБ; возможен рост памяти большой модели или утечка.");
        }

        string status;
        if (aliveAfterRefresh == false)
        {
            status = "exited";
        }
        else if (likelyDialogs > 0)
        {
            status = "blocked";
        }
        else if (responding == false)
        {
            status = "busy-or-unresponsive";
        }
        else if (channel.State != "registered" || revitYear is null || journalSelection is { Selected: false } || dialogProbeError is not null)
        {
            status = "degraded";
        }
        else
        {
            status = "running";
        }

        if (recommendations.Count == 0)
        {
            recommendations.Add("Перед мутациями всё равно используй inspect_revit_context: health не является подтверждением контекста документа.");
        }

        return DiagnosticsShared.ToJson(new
        {
            ok = true,
            processId,
            checkedAtUtc = DiagnosticsShared.UtcText(DateTimeOffset.UtcNow),
            status,
            process = new
            {
                name = "Revit",
                alive = aliveAfterRefresh,
                responding,
                startTimeUtc = startUtc.HasValue ? DiagnosticsShared.UtcText(startUtc.Value) : null,
                uptimeSeconds = startUtc.HasValue ? Math.Round((DateTimeOffset.UtcNow - startUtc.Value).TotalSeconds, 1) : (double?)null,
                cpuPercent,
                totalProcessorSeconds = cpuAfter.HasValue ? Math.Round(cpuAfter.Value.TotalSeconds, 2) : (double?)null,
                workingSetMb = Megabytes(workingSetBytes),
                privateMemoryMb = Megabytes(privateBytes),
                threadCount,
                mainWindowHandle = mainWindowHandle.HasValue && mainWindowHandle.Value > 0 ? HandleHex(mainWindowHandle.Value) : null,
                mainWindowTitle
            },
            identity = new
            {
                revitYear,
                yearEvidence,
                executableYear,
                catalogYear,
                executablePath
            },
            channel = channelPayload,
            dialogs = new
            {
                count = dialogs.Count,
                likelyCount = likelyDialogs,
                possibleCount = dialogs.Count - likelyDialogs,
                probeError = dialogProbeError,
                items = dialogs.Take(5).Select(dialog => new
                {
                    confidence = dialog.Confidence,
                    title = dialog.Title,
                    className = dialog.ClassName,
                    handles = dialog.Handles.Select(HandleHex).ToArray(),
                    buttons = dialog.Buttons
                }).ToArray()
            },
            journal,
            reasons = reasons.Distinct().ToArray(),
            recommendations = recommendations.Distinct().ToArray(),
            notes = notes.Distinct().ToArray(),
            limitations = new[]
            {
                "Проверка не вызывает Revit API и не открывает TCP-соединение канала.",
                "Наличие endpoint-файла не считается готовностью канала или документа.",
                "CPU — короткая мгновенная оценка примерно за 250 мс, а не историческая статистика."
            }
        });
    }

    /// <summary>
    /// Читает диагностические строки хвоста реального journal.NNNN.txt выбранного года и PID.
    /// </summary>
    [McpServerTool(ReadOnly = true, Name = "get_journal_errors")]
    [Description("Read-only selection of errors, warnings, and dialog events from the real Revit journal. Requires explicit PID and year; the journal is searched only in the fixed Journals folder for that year and bound by explicit PID/start time. Uncertain binding and parallel sessions are reported. Reads a bounded UTF-8/Windows-1251 tail, returns real line numbers, and redacts secrets. Uses neither the channel nor the Revit API. Default classification recognizes English and Russian journal vocabulary.")]
    public string GetJournalErrors(
        [Description("Required positive PID of the exact Revit process. Substitution of another PID is forbidden.")] int processId,
        [Description("Expected Revit year 2020–2027; if it does not match the executable, reading is rejected.")] int revitYear,
        [Description("Optional filter substring. Empty — errors, warnings, dialogs, and their results.")] string? filter = null,
        [Description("Maximum latest matches, 1–50.")] int maxMatches = 20,
        [Description("Size of the journal tail to read in bytes, 16384–1048576.")] int tailBytes = DiagnosticsJournal.DefaultTailBytes)
    {
        if (revitYear is < 2020 or > 2027)
        {
            return DiagnosticsShared.ErrorJson("revitYear обязателен и должен быть в диапазоне 2020–2027.", new { revitYear });
        }

        if (!DiagnosticsShared.TryOpenLiveRevit(processId, out var process, out var error))
        {
            return DiagnosticsShared.ErrorJson(error ?? "PID не подтверждён как Revit.", new { processId, revitYear });
        }

        using var target = process!;
        var executablePath = DiagnosticsShared.TryReadProcessPath(target);
        var executableYear = DiagnosticsShared.InferYearFromPath(executablePath);
        var channel = ReadChannelProbe(processId);
        string yearEvidence;
        if (executableYear.HasValue)
        {
            if (executableYear.Value != revitYear)
            {
                return DiagnosticsShared.ErrorJson(
                    "PID " + processId + " принадлежит Revit " + executableYear + ", а не Revit " + revitYear + ". Журнал другого года не читался.",
                    new { processId, requestedYear = revitYear, actualYear = executableYear, executablePath });
            }

            yearEvidence = "executablePath";
        }
        else if (channel.State == "registered" && channel.Year == revitYear)
        {
            yearEvidence = "channelCatalogSameStartup";
        }
        else
        {
            return DiagnosticsShared.ErrorJson(
                "Не удалось fail-closed подтвердить, что PID " + processId + " является Revit " + revitYear + ".",
                new { processId, revitYear, executablePath, channelState = channel.State, channelYear = channel.Year });
        }

        var startUtc = DiagnosticsShared.TryReadProcessStartUtc(target);
        if (!executableYear.HasValue && !ChannelFileMatchesProcessStart(channel, startUtc))
        {
            return DiagnosticsShared.ErrorJson(
                "Не удалось fail-closed подтвердить, что PID " + processId + " является Revit " + revitYear + ": файл канала не относится доказуемо к этому запуску.",
                new { processId, revitYear, executablePath, channelState = channel.State, channelYear = channel.Year });
        }

        var selection = DiagnosticsJournal.Select(processId, revitYear, startUtc);
        if (!selection.Selected || selection.Path is null)
        {
            return DiagnosticsShared.ErrorJson(
                "Реальный журнал Revit не выбран fail-closed: " + selection.Message,
                new { processId, revitYear, journal = JournalPayload(selection) });
        }

        DiagnosticsJournal.JournalTail tail;
        try
        {
            tail = DiagnosticsJournal.ReadTail(selection.Path, tailBytes);
        }
        catch (Exception exception)
        {
            return DiagnosticsShared.ErrorJson(
                "Не удалось прочитать хвост выбранного журнала: " + exception.GetType().Name + ".",
                new { processId, revitYear, journal = JournalPayload(selection) });
        }

        var normalizedFilter = string.IsNullOrWhiteSpace(filter)
            ? null
            : DiagnosticsShared.CleanText(filter, 120);
        var normalizedText = tail.Text.Replace("\r\n", "\n").Replace('\r', '\n');
        var lines = normalizedText.Split('\n');
        var scannedLines = lines.Length;
        if (scannedLines > 0 && lines[^1].Length == 0)
        {
            scannedLines--;
        }

        var maximum = DiagnosticsShared.Clamp(maxMatches, 1, 50);
        var matches = new List<JournalEntryResult>();
        var totalMatches = 0;
        for (var index = 0; index < scannedLines; index++)
        {
            var line = lines[index];
            if (line.Length == 0)
            {
                continue;
            }

            var classificationText = line.Length <= 2000 ? line : line[..2000];
            var category = ClassifyJournalLine(classificationText);
            var matched = normalizedFilter is null
                ? category is not null
                : line.Contains(normalizedFilter, StringComparison.OrdinalIgnoreCase);
            if (!matched)
            {
                continue;
            }

            totalMatches++;
            var redactedRaw = DiagnosticsShared.RedactSecrets(line);
            var secretRedacted = redactedRaw != line;
            var redactedText = DiagnosticsShared.CleanText(redactedRaw, 600);
            matches.Add(new JournalEntryResult
            {
                LineNumber = tail.FirstLineNumber + index,
                Category = category ?? "match",
                IsDialog = DiagnosticsJournal.IsDialogLine(classificationText),
                IsDialogResult = DiagnosticsJournal.IsDialogResultLine(classificationText),
                Text = redactedText,
                SecretRedacted = secretRedacted
            });
        }

        var selectedEntries = matches.Count > maximum
            ? matches.Skip(matches.Count - maximum).ToArray()
            : matches.ToArray();
        var warnings = selection.Warnings.ToList();
        if (!tail.LineNumbersExact)
        {
            warnings.Add("Номера строк могут быть неточными: журнал изменился во время подсчёта хвоста.");
        }

        if (selection.BindingConfidence != "high")
        {
            warnings.Add("Привязка журнала не подтверждена явным PID; интерпретируй строки только вместе с confidence и warnings.");
        }

        return DiagnosticsShared.ToJson(new
        {
            ok = true,
            processId,
            revitYear,
            yearEvidence,
            journal = JournalPayload(selection),
            encoding = tail.EncodingName,
            scan = new
            {
                filter = normalizedFilter,
                defaultFilterUsed = normalizedFilter is null,
                maxMatches = maximum,
                tailBytes = tail.RequestedTailBytes,
                tailStartOffset = tail.TailStartOffset,
                firstLineNumber = tail.FirstLineNumber,
                lineNumbersExact = tail.LineNumbersExact,
                truncatedHead = tail.Truncated,
                scannedLines,
                totalMatches,
                returnedCount = selectedEntries.Length,
                truncatedMatches = totalMatches > maximum
            },
            entries = selectedEntries.Select(entry => new
            {
                lineNumber = entry.LineNumber,
                category = entry.Category,
                isDialog = entry.IsDialog,
                isDialogResult = entry.IsDialogResult,
                text = entry.Text,
                secretRedacted = entry.SecretRedacted
            }).ToArray(),
            warnings = warnings.Distinct().ToArray(),
            note = "dialog — факт диалога, dialogResult — выбор/результат; результат диалога не считается ошибкой сам по себе."
        });
    }

    // Двуязычная EN/RU классификация вынесена в независимый JournalLanguage
    // (доступ через DiagnosticsJournal): ошибки, предупреждения, сбои, диалоги
    // обеих локалей, unresolved references, подавление сводок вида No errors/0 errors.
    private static string? ClassifyJournalLine(string line)
    {
        return DiagnosticsJournal.ClassifyLine(line);
    }

    private static Dictionary<string, object?> JournalPayload(DiagnosticsJournal.JournalSelection selection)
    {
        var payload = new Dictionary<string, object?>
        {
            ["status"] = selection.Status,
            ["selected"] = selection.Selected,
            ["path"] = selection.Path,
            ["fileName"] = selection.FileName,
            ["directory"] = selection.DirectoryName,
            ["year"] = selection.Year,
            ["lengthBytes"] = selection.LengthBytes,
            ["createdUtc"] = selection.CreatedUtc.HasValue ? DiagnosticsShared.UtcText(selection.CreatedUtc.Value) : null,
            ["lastWriteUtc"] = selection.LastWriteUtc.HasValue ? DiagnosticsShared.UtcText(selection.LastWriteUtc.Value) : null,
            ["creationDeltaSeconds"] = selection.CreationDeltaSeconds,
            ["candidateCount"] = selection.CandidateCount,
            ["binding"] = new Dictionary<string, object?>
            {
                ["confidence"] = selection.BindingConfidence,
                ["explicitProcessIdFound"] = selection.ExplicitProcessIdFound,
                ["explicitProcessIdMatches"] = selection.ExplicitProcessIdMatches,
                ["ambiguous"] = selection.Ambiguous
            },
            ["message"] = selection.Message,
            ["warnings"] = selection.Warnings
        };

        if (selection.LastWriteUtc.HasValue)
        {
            var ageSeconds = Math.Round((DateTimeOffset.UtcNow - selection.LastWriteUtc.Value).TotalSeconds, 1);
            payload["ageSeconds"] = ageSeconds;
            payload["freshness"] = ageSeconds <= 120 ? "fresh" : ageSeconds <= 600 ? "quiet" : "stale";
        }
        else
        {
            payload["freshness"] = "unknown";
        }

        return payload;
    }

    private static bool ChannelFileMatchesProcessStart(ChannelProbe channel, DateTimeOffset? processStartUtc)
    {
        if (channel.State != "registered" || !processStartUtc.HasValue || !channel.LastWriteUtc.HasValue)
        {
            return false;
        }

        var deltaSeconds = (channel.LastWriteUtc.Value - processStartUtc.Value).TotalSeconds;
        return deltaSeconds is >= -120 and <= 600;
    }

    private static ChannelProbe ReadChannelProbe(int processId)
    {
        var path = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Neuro",
            "RevitMcp",
            "instances",
            processId + ".json");
        if (!File.Exists(path))
        {
            return new ChannelProbe { State = "absent" };
        }

        try
        {
            var lastWriteUtc = new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero);
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var document = JsonDocument.Parse(stream);
            var root = document.RootElement;
            var fileProcessId = root.TryGetProperty("processId", out var pidElement) && pidElement.ValueKind == JsonValueKind.Number
                ? pidElement.GetInt32()
                : 0;
            var year = root.TryGetProperty("year", out var yearElement) && yearElement.ValueKind == JsonValueKind.Number
                ? yearElement.GetInt32()
                : (int?)null;
            var port = root.TryGetProperty("port", out var portElement) && portElement.ValueKind == JsonValueKind.Number
                ? portElement.GetInt32()
                : (int?)null;
            return new ChannelProbe
            {
                State = fileProcessId == processId ? "registered" : "pidMismatch",
                Year = year,
                Port = port,
                LastWriteUtc = lastWriteUtc,
                FileAgeSeconds = Math.Round((DateTimeOffset.UtcNow - lastWriteUtc).TotalSeconds, 1)
            };
        }
        catch (Exception exception)
        {
            return new ChannelProbe
            {
                State = "malformed",
                Error = exception.GetType().Name
            };
        }
    }

    private static Dictionary<string, object?> ChannelPayload(ChannelProbe channel)
    {
        return new Dictionary<string, object?>
        {
            ["state"] = channel.State,
            ["year"] = channel.Year,
            ["port"] = channel.Port,
            ["lastWriteUtc"] = channel.LastWriteUtc.HasValue ? DiagnosticsShared.UtcText(channel.LastWriteUtc.Value) : null,
            ["fileAgeSeconds"] = channel.FileAgeSeconds,
            ["readiness"] = channel.State == "registered" ? "unknown" : "not-established",
            ["error"] = channel.Error,
            ["note"] = "Токен не возвращается; регистрация endpoint не означает готовность канала."
        };
    }

    private static bool? TryReadBoolean(Process process, Func<Process, bool> read)
    {
        try
        {
            return read(process);
        }
        catch
        {
            return null;
        }
    }

    private static int? TryReadInt32(Process process, Func<Process, int> read)
    {
        try
        {
            return read(process);
        }
        catch
        {
            return null;
        }
    }

    private static long? TryReadInt64(Process process, Func<Process, long> read)
    {
        try
        {
            return read(process);
        }
        catch
        {
            return null;
        }
    }

    private static TimeSpan? TryReadCpu(Process process)
    {
        try
        {
            return process.TotalProcessorTime;
        }
        catch
        {
            return null;
        }
    }

    private static string? CleanProcessValue(Process process, Func<Process, string?> read, int maxLength)
    {
        try
        {
            var value = read(process);
            return value is null ? null : DiagnosticsShared.CleanText(value, maxLength);
        }
        catch
        {
            return null;
        }
    }

    private static double? Megabytes(long? bytes)
    {
        return bytes.HasValue ? Math.Round(bytes.Value / 1024.0 / 1024.0, 1) : null;
    }

    private static string HandleHex(long handle)
    {
        return "0x" + handle.ToString("X");
    }

    private sealed class ChannelProbe
    {
        public string State { get; set; } = "absent";
        public int? Year { get; set; }
        public int? Port { get; set; }
        public DateTimeOffset? LastWriteUtc { get; set; }
        public double? FileAgeSeconds { get; set; }
        public string? Error { get; set; }
    }

    private sealed class JournalEntryResult
    {
        public int LineNumber { get; set; }
        public string Category { get; set; } = "match";
        public bool IsDialog { get; set; }
        public bool IsDialogResult { get; set; }
        public string Text { get; set; } = string.Empty;
        public bool SecretRedacted { get; set; }
    }

}
