// [ai-assisted]
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace Neuro.RevitMcp.Server;

/// <summary>
/// Осторожно связывает реальный journal Revit с конкретным PID и читает только ограниченный хвост.
/// Путь всегда выводится из фиксированного каталога Autodesk Revit; пользовательский путь не принимается.
/// </summary>
internal static class DiagnosticsJournal
{
    internal const int DefaultTailBytes = 256 * 1024;
    internal const int MinTailBytes = 16 * 1024;
    internal const int MaxTailBytes = 1024 * 1024;
    private const int PrefixBytesForPid = 32 * 1024;
    private const int MaxCandidates = 64;

    private static readonly Regex JournalFileNameRegex = new(
        @"^journal\.\d+\.txt$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex ExplicitPidRegex = new(
        @"(?:\bpid\b|\bprocess[-\s]*id\b)\s*[:=#]?\s*(\d{2,7})\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // Двуязычная классификация строк журнала вынесена в независимый JournalLanguage;
    // здесь только делегирующие точки входа для get_journal_errors.
    internal static string? ClassifyLine(string line)
    {
        return JournalLanguage.ClassifyLine(line);
    }

    internal static bool IsDialogLine(string line)
    {
        return JournalLanguage.IsDialogLine(line);
    }

    internal static bool IsDialogResultLine(string line)
    {
        return JournalLanguage.IsDialogResultLine(line);
    }

    internal static JournalSelection Select(int processId, int revitYear, DateTimeOffset? processStartUtc)
    {
        var warnings = new List<string>();
        var localApplicationData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var revitRoot = Path.Combine(localApplicationData, "Autodesk", "Revit");
        if (!Directory.Exists(revitRoot))
        {
            return NotSelected("directoryMissing", revitYear, warnings, "Каталог Autodesk Revit в LocalAppData не найден.");
        }

        var journalDirectories = FindJournalDirectories(revitRoot, revitYear, warnings);
        if (journalDirectories.Count == 0)
        {
            return NotSelected("directoryMissing", revitYear, warnings, "Каталог Journals для Revit " + revitYear + " не найден.");
        }

        if (journalDirectories.Count > 1)
        {
            warnings.Add("Для Revit " + revitYear + " найдено несколько каталогов Journals; привязка дополнительно проверяется по PID и времени.");
        }

        var candidates = new List<JournalCandidate>();
        foreach (var directory in journalDirectories.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string[] files;
            try
            {
                files = Directory.GetFiles(directory, "journal*.txt");
            }
            catch (Exception exception)
            {
                warnings.Add("Не удалось перечислить журналы в " + directory + ": " + exception.GetType().Name + ".");
                continue;
            }

            foreach (var file in files)
            {
                if (!JournalFileNameRegex.IsMatch(Path.GetFileName(file) ?? string.Empty))
                {
                    continue;
                }

                try
                {
                    var info = new FileInfo(file);
                    candidates.Add(new JournalCandidate
                    {
                        Path = info.FullName,
                        FileName = info.Name,
                        DirectoryName = directory,
                        LengthBytes = info.Length,
                        CreatedUtc = new DateTimeOffset(info.CreationTimeUtc, TimeSpan.Zero),
                        LastWriteUtc = new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero)
                    });
                }
                catch (Exception exception)
                {
                    warnings.Add("Не удалось прочитать метаданные " + file + ": " + exception.GetType().Name + ".");
                }
            }
        }

        if (candidates.Count == 0)
        {
            return NotSelected("notFound", revitYear, warnings, "В каталоге Journals нет основных файлов journal.<номер>.txt.");
        }

        var orderedCandidates = processStartUtc.HasValue
            ? candidates
                .OrderBy(candidate => Math.Abs((candidate.CreatedUtc - processStartUtc.Value).TotalSeconds))
                .Take(MaxCandidates)
                .ToList()
            : candidates
                .OrderByDescending(candidate => candidate.LastWriteUtc)
                .Take(MaxCandidates)
                .ToList();
        var scored = new List<ScoredCandidate>();
        foreach (var candidate in orderedCandidates)
        {
            var pidEvidence = ReadExplicitProcessId(candidate.Path, processId, warnings);
            candidate.ExplicitPidFound = pidEvidence.Found;
            candidate.ExplicitPidMatches = pidEvidence.Matches;
            candidate.CreationDeltaSeconds = processStartUtc.HasValue
                ? Math.Abs((candidate.CreatedUtc - processStartUtc.Value).TotalSeconds)
                : double.PositiveInfinity;

            var score = 0.0;
            if (candidate.ExplicitPidMatches)
            {
                score += 100;
            }
            else if (candidate.ExplicitPidFound)
            {
                score -= 80;
            }

            if (processStartUtc.HasValue)
            {
                var delta = candidate.CreationDeltaSeconds;
                if (delta <= 180)
                {
                    score += 50 - delta / 6;
                }
                else if (delta <= 600)
                {
                    score += Math.Max(0, 20 - (delta - 180) / 20);
                }

                if (candidate.LastWriteUtc >= processStartUtc.Value.AddMinutes(-2))
                {
                    score += 10;
                }
            }
            else if ((DateTimeOffset.UtcNow - candidate.LastWriteUtc).TotalMinutes <= 10)
            {
                score += 5;
            }

            scored.Add(new ScoredCandidate(candidate, score));
        }

        var best = scored.OrderByDescending(item => item.Score).First();
        var second = scored.OrderByDescending(item => item.Score).Skip(1).FirstOrDefault();
        if (best.Score < 25)
        {
            return NotSelected(
                "noReliableBinding",
                revitYear,
                warnings,
                "Ни один journal.<номер>.txt не связан с PID " + processId + " по явному PID или времени старта.",
                orderedCandidates.Count);
        }

        var ambiguous = second is not null && second.Score >= 25 && best.Score - second.Score < 8;
        var parallelWarnings = CheckParallelSessions(processId, revitYear, processStartUtc, best.Candidate, candidate => candidate.CreationDeltaSeconds);
        warnings.AddRange(parallelWarnings.Warnings);
        ambiguous |= parallelWarnings.Ambiguous && !best.Candidate.ExplicitPidMatches;

        var confidence = "low";
        if (best.Candidate.ExplicitPidMatches && !ambiguous)
        {
            confidence = "high";
        }
        else if (!ambiguous && processStartUtc.HasValue && best.Candidate.CreationDeltaSeconds <= 60)
        {
            confidence = "medium";
        }

        if (best.Candidate.ExplicitPidFound && !best.Candidate.ExplicitPidMatches)
        {
            warnings.Add("В префиксе выбранного журнала найден process id, отличный от PID " + processId + "; привязка снижена до сомнительной.");
            confidence = "low";
        }

        if (best.Candidate.ExplicitPidMatches &&
            processStartUtc.HasValue &&
            best.Candidate.CreationDeltaSeconds > 600)
        {
            warnings.Add("Явный PID совпал, но создание журнала отличается от старта процесса больше чем на 10 минут; возможен reuse PID, поэтому confidence снижена.");
            confidence = "low";
        }

        if (!processStartUtc.HasValue)
        {
            warnings.Add("Время старта процесса недоступно, поэтому журнал выбран только по слабым признакам.");
            confidence = best.Candidate.ExplicitPidMatches && !ambiguous ? confidence : "low";
        }

        if (ambiguous)
        {
            warnings.Add("Есть близкий альтернативный journal.NNNN.txt или параллельный сеанс того же года; выбор нельзя считать доказанным.");
        }

        return new JournalSelection
        {
            Status = "selected",
            Selected = true,
            Path = best.Candidate.Path,
            FileName = best.Candidate.FileName,
            DirectoryName = best.Candidate.DirectoryName,
            Year = revitYear,
            LengthBytes = best.Candidate.LengthBytes,
            CreatedUtc = best.Candidate.CreatedUtc,
            LastWriteUtc = best.Candidate.LastWriteUtc,
            CreationDeltaSeconds = double.IsFinite(best.Candidate.CreationDeltaSeconds)
                ? Math.Round(best.Candidate.CreationDeltaSeconds, 1)
                : null,
            CandidateCount = orderedCandidates.Count,
            BindingConfidence = confidence,
            ExplicitProcessIdFound = best.Candidate.ExplicitPidFound,
            ExplicitProcessIdMatches = best.Candidate.ExplicitPidMatches,
            Ambiguous = ambiguous,
            Message = confidence == "high"
                ? "Журнал подтверждён явным PID в содержимом."
                : "Журнал выбран эвристически; проверяй confidence и warnings.",
            Warnings = warnings.Distinct().ToArray()
        };
    }

    internal static JournalTail ReadTail(string path, int tailBytes)
    {
        var requestedTailBytes = DiagnosticsShared.Clamp(tailBytes, MinTailBytes, MaxTailBytes);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var length = stream.Length;
        var start = Math.Max(0, length - requestedTailBytes);
        var newlineCount = 0;
        var previousByte = -1;
        var scanComplete = true;

        // Содержимое перед хвостом не сохраняется: потоково считаются только LF,
        // иначе реальные номера строк внутри большого журнала вычислить невозможно.
        if (start > 0)
        {
            stream.Position = 0;
            var scanBuffer = new byte[64 * 1024];
            var remaining = start;
            while (remaining > 0)
            {
                var request = (int)Math.Min(scanBuffer.Length, remaining);
                var read = stream.Read(scanBuffer, 0, request);
                if (read <= 0)
                {
                    scanComplete = false;
                    break;
                }

                for (var index = 0; index < read; index++)
                {
                    if (scanBuffer[index] == (byte)'\n')
                    {
                        newlineCount++;
                    }
                }

                previousByte = scanBuffer[read - 1];
                remaining -= read;
            }
        }

        stream.Position = start;
        var tailLength = (int)Math.Max(0, Math.Min(length - start, requestedTailBytes));
        var tail = new byte[tailLength];
        var bytesRead = ReadBytes(stream, tail, tailLength);
        if (bytesRead != tailLength)
        {
            Array.Resize(ref tail, bytesRead);
        }

        var text = DecodeJournalBytes(tail, out var encodingName);
        var lineAtStart = newlineCount + 1;
        var firstLineNumber = lineAtStart;
        var startsAtLineBoundary = start == 0 || previousByte == (byte)'\n';
        if (start > 0 && !startsAtLineBoundary)
        {
            var newlineIndex = text.IndexOf('\n');
            if (newlineIndex >= 0)
            {
                text = text[(newlineIndex + 1)..];
            }
            else
            {
                text = string.Empty;
            }

            firstLineNumber = lineAtStart + 1;
        }

        if (text.StartsWith('\uFEFF'))
        {
            text = text[1..];
        }

        return new JournalTail
        {
            Text = text,
            EncodingName = encodingName,
            FileLengthBytes = length,
            TailStartOffset = start,
            FirstLineNumber = firstLineNumber,
            LineNumbersExact = scanComplete,
            Truncated = start > 0,
            RequestedTailBytes = requestedTailBytes
        };
    }

    private static List<string> FindJournalDirectories(string revitRoot, int revitYear, List<string> warnings)
    {
        var result = new List<string>();
        var conventional = Path.Combine(revitRoot, "Autodesk Revit " + revitYear, "Journals");
        if (Directory.Exists(conventional))
        {
            result.Add(conventional);
        }

        try
        {
            foreach (var productDirectory in Directory.EnumerateDirectories(revitRoot))
            {
                var name = Path.GetFileName(productDirectory) ?? string.Empty;
                if (!name.Contains("revit", StringComparison.OrdinalIgnoreCase) ||
                    !name.Contains(revitYear.ToString(), StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var journals = Path.Combine(productDirectory, "Journals");
                if (Directory.Exists(journals) && !result.Contains(journals, StringComparer.OrdinalIgnoreCase))
                {
                    result.Add(journals);
                }
            }
        }
        catch (Exception exception)
        {
            warnings.Add("Не удалось перечислить каталоги Autodesk Revit: " + exception.GetType().Name + ".");
        }

        return result;
    }

    private static (bool Found, bool Matches) ReadExplicitProcessId(string path, int processId, List<string> warnings)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var length = (int)Math.Min(stream.Length, PrefixBytesForPid);
            var bytes = new byte[length];
            var read = ReadBytes(stream, bytes, length);
            if (read != length)
            {
                Array.Resize(ref bytes, read);
            }

            var text = DecodeJournalBytes(bytes, out _);
            var values = ExplicitPidRegex.Matches(text)
                .Select(match => int.TryParse(match.Groups[1].Value, out var value) ? value : 0)
                .Where(value => value > 0)
                .Distinct()
                .Take(4)
                .ToArray();
            return (values.Length > 0, values.Contains(processId));
        }
        catch (Exception exception)
        {
            warnings.Add("Не удалось проверить явный PID в префиксе журнала: " + exception.GetType().Name + ".");
            return (false, false);
        }
    }

    private static (bool Ambiguous, string[] Warnings) CheckParallelSessions(
        int processId,
        int revitYear,
        DateTimeOffset? processStartUtc,
        JournalCandidate candidate,
        Func<JournalCandidate, double> targetDelta)
    {
        var warnings = new List<string>();
        if (!processStartUtc.HasValue || candidate.ExplicitPidMatches)
        {
            return (false, warnings.ToArray());
        }

        var ambiguous = false;
        Process[] processes;
        try
        {
            processes = Process.GetProcessesByName("Revit");
        }
        catch
        {
            return (false, warnings.ToArray());
        }

        foreach (var process in processes)
        {
            using (process)
            {
                if (process.Id == processId)
                {
                    continue;
                }

                var start = DiagnosticsShared.TryReadProcessStartUtc(process);
                if (!start.HasValue || DiagnosticsShared.TryReadProcessYear(process) != revitYear)
                {
                    continue;
                }

                var startsDelta = Math.Abs((start.Value - processStartUtc.Value).TotalSeconds);
                if (startsDelta <= 120)
                {
                    warnings.Add("Параллельный Revit " + revitYear + " PID " + process.Id + " стартовал в пределах 120 секунд; журналы легко перепутать.");
                    ambiguous = true;
                }

                var deltaToOther = Math.Abs((candidate.CreatedUtc - start.Value).TotalSeconds);
                var deltaToTarget = targetDelta(candidate);
                if (deltaToOther + 20 < deltaToTarget)
                {
                    warnings.Add("Выбранный журнал по времени создания ближе к параллельному PID " + process.Id + ", чем к PID " + processId + ".");
                    ambiguous = true;
                }
                else if (Math.Abs(deltaToOther - deltaToTarget) <= 45)
                {
                    warnings.Add("Время создания журнала почти одинаково подходит PID " + processId + " и параллельному PID " + process.Id + ".");
                    ambiguous = true;
                }
            }
        }

        return (ambiguous, warnings.ToArray());
    }

    private static JournalSelection NotSelected(string status, int revitYear, List<string> warnings, string message, int candidateCount = 0)
    {
        return new JournalSelection
        {
            Status = status,
            Selected = false,
            Year = revitYear,
            CandidateCount = candidateCount,
            BindingConfidence = "none",
            Message = message,
            Warnings = warnings.Distinct().ToArray()
        };
    }

    private static int ReadBytes(Stream stream, byte[] buffer, int count)
    {
        var total = 0;
        while (total < count)
        {
            var read = stream.Read(buffer, total, count - total);
            if (read <= 0)
            {
                break;
            }

            total += read;
        }

        return total;
    }

    private static string DecodeJournalBytes(byte[] bytes, out string encodingName)
    {
        if (bytes.Length == 0)
        {
            encodingName = "utf-8";
            return string.Empty;
        }

        var hasUtf8Bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        var utf8 = new UTF8Encoding(false, false).GetString(bytes);
        var replacements = utf8.Count(character => character == '\uFFFD');
        var utf8Cyrillic = utf8.Count(character => character is >= '\u0400' and <= '\u04FF');
        if (hasUtf8Bom || replacements == 0 || replacements <= 2 && utf8Cyrillic > 0)
        {
            encodingName = "utf-8";
            return utf8;
        }

        encodingName = "windows-1251";
        try
        {
            return Encoding.GetEncoding(1251).GetString(bytes);
        }
        catch
        {
            return DecodeWindows1251Manually(bytes);
        }
    }

    private static string DecodeWindows1251Manually(byte[] bytes)
    {
        var result = new StringBuilder(bytes.Length);
        foreach (var value in bytes)
        {
            if (value < 0x80)
            {
                result.Append((char)value);
            }
            else if (value >= 0xC0)
            {
                result.Append((char)(0x0410 + value - 0xC0));
            }
            else if (Windows1251High.TryGetValue(value, out var character))
            {
                result.Append(character);
            }
            else
            {
                result.Append('\uFFFD');
            }
        }

        return result.ToString();
    }

    private static readonly IReadOnlyDictionary<byte, char> Windows1251High = new Dictionary<byte, char>
    {
        [0x80] = 'Ђ', [0x81] = 'Ѓ', [0x82] = '‚', [0x83] = 'ѓ',
        [0x84] = '„', [0x85] = '…', [0x86] = '†', [0x87] = '‡',
        [0x88] = '€', [0x89] = '‰', [0x8A] = 'Љ', [0x8B] = '‹',
        [0x8C] = 'Њ', [0x8D] = 'Ќ', [0x8E] = 'Ћ', [0x8F] = 'Џ',
        [0x90] = 'ђ', [0x91] = '‘', [0x92] = '’', [0x93] = '“',
        [0x94] = '”', [0x95] = '•', [0x96] = '–', [0x97] = '—',
        [0x99] = '™', [0x9A] = 'љ', [0x9B] = '›', [0x9C] = 'њ',
        [0x9D] = 'ќ', [0x9E] = 'ћ', [0x9F] = 'џ', [0xA0] = '\u00A0',
        [0xA1] = 'Ў', [0xA2] = 'ў', [0xA3] = 'Ј', [0xA4] = '¤',
        [0xA5] = 'Ґ', [0xA6] = '¦', [0xA7] = '§', [0xA8] = 'Ё',
        [0xA9] = '©', [0xAA] = 'Є', [0xAB] = '«', [0xAC] = '¬',
        [0xAD] = '\u00AD', [0xAE] = '®', [0xAF] = 'Ї', [0xB0] = '°',
        [0xB1] = '±', [0xB2] = 'І', [0xB3] = 'і', [0xB4] = 'ґ',
        [0xB5] = 'µ', [0xB6] = '¶', [0xB7] = '·', [0xB8] = 'ё',
        [0xB9] = '№', [0xBA] = 'є', [0xBB] = '»', [0xBC] = 'ј',
        [0xBD] = 'Ѕ', [0xBE] = 'ѕ', [0xBF] = 'ї'
    };

    internal sealed class JournalSelection
    {
        public string Status { get; set; } = "notFound";
        public bool Selected { get; set; }
        public string? Path { get; set; }
        public string? FileName { get; set; }
        public string? DirectoryName { get; set; }
        public int Year { get; set; }
        public long LengthBytes { get; set; }
        public DateTimeOffset? CreatedUtc { get; set; }
        public DateTimeOffset? LastWriteUtc { get; set; }
        public double? CreationDeltaSeconds { get; set; }
        public int CandidateCount { get; set; }
        public string BindingConfidence { get; set; } = "none";
        public bool ExplicitProcessIdFound { get; set; }
        public bool ExplicitProcessIdMatches { get; set; }
        public bool Ambiguous { get; set; }
        public string Message { get; set; } = string.Empty;
        public IReadOnlyList<string> Warnings { get; set; } = Array.Empty<string>();
    }

    internal sealed class JournalTail
    {
        public string Text { get; set; } = string.Empty;
        public string EncodingName { get; set; } = "utf-8";
        public long FileLengthBytes { get; set; }
        public long TailStartOffset { get; set; }
        public int FirstLineNumber { get; set; }
        public bool LineNumbersExact { get; set; }
        public bool Truncated { get; set; }
        public int RequestedTailBytes { get; set; }
    }

    private sealed class JournalCandidate
    {
        public string Path { get; set; } = string.Empty;
        public string FileName { get; set; } = string.Empty;
        public string DirectoryName { get; set; } = string.Empty;
        public long LengthBytes { get; set; }
        public DateTimeOffset CreatedUtc { get; set; }
        public DateTimeOffset LastWriteUtc { get; set; }
        public double CreationDeltaSeconds { get; set; }
        public bool ExplicitPidFound { get; set; }
        public bool ExplicitPidMatches { get; set; }
    }

    private sealed class ScoredCandidate
    {
        public ScoredCandidate(JournalCandidate candidate, double score)
        {
            Candidate = candidate;
            Score = score;
        }

        public JournalCandidate Candidate { get; }
        public double Score { get; }
    }
}
