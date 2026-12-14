// [ai-assisted]
namespace Neuro.RevitMcp.Server;

/// <summary>
/// Ограниченный потокобезопасный журнал запусков Revit. Идентичность процесса — PID + время старта,
/// поэтому повторно использованный PID не наследует чужие ожидания и события.
/// </summary>
internal static class StartupTracker
{
    private const int MaxTracks = 64;
    private const int MaxEvents = 100;
    private const int MaxClicks = 100;
    private const int MaxDialogs = 32;
    private static readonly object Gate = new();
    private static readonly Dictionary<StartupProcessKey, Track> Tracks = new();
    private static readonly Dictionary<int, StartupProcessKey> LatestByProcess = new();

    public static void RegisterLaunch(
        int processId,
        DateTime processStartUtc,
        int year,
        string? expectedDocumentPath,
        bool viewer,
        bool autoCloseRequested,
        int startupTimeoutSeconds)
    {
        if (processId <= 0)
        {
            return;
        }

        var key = Key(processId, processStartUtc);
        lock (Gate)
        {
            var track = GetOrCreateLocked(key);
            track.Source = "launch_revit";
            track.Year = year;
            track.ExpectedDocumentPath = NormalizePath(expectedDocumentPath);
            track.LaunchWithoutModel = string.IsNullOrWhiteSpace(expectedDocumentPath);
            track.Viewer = viewer;
            track.AutoCloseRequested = autoCloseRequested;
            track.StartupTimeoutSeconds = startupTimeoutSeconds;
            track.CloserTimeoutSeconds = autoCloseRequested ? startupTimeoutSeconds : null;
            track.StartupTimeoutObservedUtc = null;
            track.LaunchedUtc = DateTime.UtcNow;
            track.StageTimes["process"] = key.StartTimeUtc;
            AddEventLocked(track, "process", "Запущен Revit " + year + ", PID " + processId + ".");
            RememberLocked(key);
        }
    }

    public static void RegisterCloser(int processId, DateTime processStartUtc, int startupTimeoutSeconds)
    {
        if (processId <= 0)
        {
            return;
        }

        var key = Key(processId, processStartUtc);
        lock (Gate)
        {
            var track = GetOrCreateLocked(key);
            if (track.Source is null)
            {
                track.Source = "finish_revit_startup";
            }

            track.AutoCloseRequested = true;
            track.CloserTimeoutSeconds = startupTimeoutSeconds;
            track.CloserStartedUtc = DateTime.UtcNow;
            track.CloserFinishedUtc = null;
            track.CloserTimedOut = null;
            track.CloserProcessExited = null;
            track.CloserChannelFileSeen = null;
            AddEventLocked(track, "dialogs", "Автозакрытие стартовых диалогов запущено на " + startupTimeoutSeconds + " с.");
            RememberLocked(key);
        }
    }

    public static void DialogSeen(int processId, DateTime processStartUtc, string kind, string? title)
    {
        if (processId <= 0 || string.IsNullOrWhiteSpace(kind))
        {
            return;
        }

        var key = Key(processId, processStartUtc);
        lock (Gate)
        {
            var track = GetOrCreateLocked(key);
            if (!track.Dialogs.TryGetValue(kind, out var dialog))
            {
                if (track.Dialogs.Count >= MaxDialogs)
                {
                    return;
                }

                dialog = new DialogState
                {
                    Kind = kind,
                    Title = string.IsNullOrWhiteSpace(title) ? "(без заголовка)" : Limit(title.Trim(), 160),
                    FirstSeenUtc = DateTime.UtcNow
                };
                track.Dialogs[kind] = dialog;
                AddEventLocked(track, "dialogs", "Обнаружен стартовый диалог " + kind + ": " + dialog.Title + ".");
            }

            dialog.LastSeenUtc = DateTime.UtcNow;
            dialog.Sightings++;
            RememberLocked(key);
        }
    }

    public static void ClickSent(int processId, DateTime processStartUtc, string kind, string buttonText)
    {
        if (processId <= 0 || string.IsNullOrWhiteSpace(kind))
        {
            return;
        }

        var key = Key(processId, processStartUtc);
        lock (Gate)
        {
            var track = GetOrCreateLocked(key);
            if (track.Clicks.Count < MaxClicks)
            {
                var limitedButtonText = Limit(buttonText.Trim(), 80);
                track.Clicks.Add(new StartupClickObservation(kind, limitedButtonText, DateTime.UtcNow));
                AddEventLocked(track, "dialogs", "Отправлен click кнопке '" + limitedButtonText + "' диалога " + kind + "; это не подтверждение закрытия.");
            }

            RememberLocked(key);
        }
    }

    public static void CloserFinished(
        int processId,
        DateTime processStartUtc,
        StartupDialogCloser.StartupDialogCloseResult result)
    {
        if (processId <= 0)
        {
            return;
        }

        var key = Key(processId, processStartUtc);
        lock (Gate)
        {
            if (!Tracks.TryGetValue(key, out var track))
            {
                return;
            }

            track.CloserFinishedUtc = DateTime.UtcNow;
            track.CloserTimedOut = result.TimedOut;
            track.CloserProcessExited = result.ProcessExited;
            track.CloserChannelFileSeen = result.ChannelReady;
            AddEventLocked(track, "dialogs", result.TimedOut
                ? "Автозакрытие стартовых диалогов завершилось по таймауту."
                : result.ProcessExited
                    ? "Автозакрытие остановлено: процесс завершился."
                    : "Автозакрытие стартовых диалогов завершено.");
        }
    }

    public static void TimeoutObserved(int processId, DateTime processStartUtc, int startupTimeoutSeconds)
    {
        var key = Key(processId, processStartUtc);
        lock (Gate)
        {
            if (!Tracks.TryGetValue(key, out var track) || track.StartupTimeoutObservedUtc is not null)
            {
                return;
            }

            track.StartupTimeoutObservedUtc = DateTime.UtcNow;
            AddEventLocked(track, "timeout", "Старт не подтверждён за startupTimeoutSeconds=" + startupTimeoutSeconds + " с.");
        }
    }

    public static void NoteError(int processId, DateTime processStartUtc, string error)
    {
        if (processId <= 0 || string.IsNullOrWhiteSpace(error))
        {
            return;
        }

        var key = Key(processId, processStartUtc);
        var limitedError = Limit(error.Trim(), 500);
        lock (Gate)
        {
            var track = GetOrCreateLocked(key);
            if (track.LastError != limitedError)
            {
                track.LastError = limitedError;
                AddEventLocked(track, "error", limitedError);
            }

            RememberLocked(key);
        }
    }

    public static void StageConfirmed(int processId, DateTime processStartUtc, string stage)
    {
        if (processId <= 0 || string.IsNullOrWhiteSpace(stage))
        {
            return;
        }

        var key = Key(processId, processStartUtc);
        lock (Gate)
        {
            if (!Tracks.TryGetValue(key, out var track) || track.StageTimes.ContainsKey(stage))
            {
                return;
            }

            track.StageTimes[stage] = DateTime.UtcNow;
        }
    }

    public static StartupTrackerSnapshot? Get(int processId, DateTime? processStartUtc, bool processAlive)
    {
        lock (Gate)
        {
            Track? track = null;
            if (processAlive && processStartUtc is not null)
            {
                Tracks.TryGetValue(Key(processId, processStartUtc.Value), out track);
            }
            else if (!processAlive && LatestByProcess.TryGetValue(processId, out var key))
            {
                Tracks.TryGetValue(key, out track);
            }

            return track is null ? null : Copy(track);
        }
    }

    public static bool HasMismatchedTrack(int processId, DateTime? processStartUtc, bool processAlive)
    {
        if (!processAlive || processStartUtc is null)
        {
            return false;
        }

        lock (Gate)
        {
            return LatestByProcess.TryGetValue(processId, out var key) &&
                   !key.Equals(Key(processId, processStartUtc.Value));
        }
    }

    private static StartupTrackerSnapshot Copy(Track track)
    {
        return new StartupTrackerSnapshot
        {
            ProcessId = track.ProcessId,
            ProcessStartUtc = track.ProcessStartUtc,
            Source = track.Source,
            Year = track.Year,
            ExpectedDocumentPath = track.ExpectedDocumentPath,
            LaunchWithoutModel = track.LaunchWithoutModel,
            Viewer = track.Viewer,
            AutoCloseRequested = track.AutoCloseRequested,
            StartupTimeoutSeconds = track.StartupTimeoutSeconds,
            CloserTimeoutSeconds = track.CloserTimeoutSeconds,
            StartupTimeoutObservedUtc = track.StartupTimeoutObservedUtc,
            LaunchedUtc = track.LaunchedUtc,
            CloserStartedUtc = track.CloserStartedUtc,
            CloserFinishedUtc = track.CloserFinishedUtc,
            CloserTimedOut = track.CloserTimedOut,
            CloserProcessExited = track.CloserProcessExited,
            CloserChannelFileSeen = track.CloserChannelFileSeen,
            LastError = track.LastError,
            StageTimes = new Dictionary<string, DateTime>(track.StageTimes, StringComparer.Ordinal),
            Dialogs = track.Dialogs.Values.Select(dialog => new StartupDialogObservation(
                dialog.Kind,
                dialog.Title,
                dialog.FirstSeenUtc,
                dialog.LastSeenUtc,
                dialog.Sightings)).ToList(),
            Clicks = track.Clicks.ToList(),
            Events = track.Events.ToList()
        };
    }

    private static Track GetOrCreateLocked(StartupProcessKey key)
    {
        if (Tracks.TryGetValue(key, out var existing))
        {
            return existing;
        }

        var created = new Track
        {
            ProcessId = key.ProcessId,
            ProcessStartUtc = key.StartTimeUtc,
            CreatedUtc = DateTime.UtcNow
        };
        Tracks[key] = created;
        while (Tracks.Count > MaxTracks)
        {
            var oldest = Tracks.OrderBy(pair => pair.Value.CreatedUtc).First().Key;
            Tracks.Remove(oldest);
            if (LatestByProcess.TryGetValue(oldest.ProcessId, out var latest) && latest.Equals(oldest))
            {
                LatestByProcess.Remove(oldest.ProcessId);
            }
        }

        return created;
    }

    private static void RememberLocked(StartupProcessKey key)
    {
        if (!LatestByProcess.TryGetValue(key.ProcessId, out var current) ||
            current.StartTimeUtcTicks <= key.StartTimeUtcTicks)
        {
            LatestByProcess[key.ProcessId] = key;
        }
    }

    private static void AddEventLocked(Track track, string stage, string message)
    {
        if (track.Events.Count >= MaxEvents)
        {
            track.Events.RemoveAt(0);
        }

        track.Events.Add(new StartupTrackerEvent(DateTime.UtcNow, stage, message));
    }

    private static StartupProcessKey Key(int processId, DateTime processStartUtc)
    {
        var utc = processStartUtc.Kind == DateTimeKind.Utc
            ? processStartUtc
            : processStartUtc.ToUniversalTime();
        return new StartupProcessKey(processId, utc.Ticks);
    }

    private static string Limit(string text, int maxLength)
    {
        return text.Length <= maxLength ? text : text[..maxLength] + "…";
    }

    private static string? NormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            return Path.GetFullPath(path.Trim());
        }
        catch (Exception)
        {
            return path.Trim();
        }
    }

    private readonly record struct StartupProcessKey(int ProcessId, long StartTimeUtcTicks)
    {
        public DateTime StartTimeUtc => new(StartTimeUtcTicks, DateTimeKind.Utc);
    }

    private sealed class Track
    {
        public int ProcessId { get; init; }
        public DateTime ProcessStartUtc { get; init; }
        public DateTime CreatedUtc { get; init; }
        public string? Source { get; set; }
        public int? Year { get; set; }
        public string? ExpectedDocumentPath { get; set; }
        public bool LaunchWithoutModel { get; set; }
        public bool? Viewer { get; set; }
        public bool AutoCloseRequested { get; set; }
        public int? StartupTimeoutSeconds { get; set; }
        public int? CloserTimeoutSeconds { get; set; }
        public DateTime? StartupTimeoutObservedUtc { get; set; }
        public DateTime? LaunchedUtc { get; set; }
        public DateTime? CloserStartedUtc { get; set; }
        public DateTime? CloserFinishedUtc { get; set; }
        public bool? CloserTimedOut { get; set; }
        public bool? CloserProcessExited { get; set; }
        public bool? CloserChannelFileSeen { get; set; }
        public string? LastError { get; set; }
        public Dictionary<string, DateTime> StageTimes { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, DialogState> Dialogs { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<StartupClickObservation> Clicks { get; } = new();
        public List<StartupTrackerEvent> Events { get; } = new();
    }

    private sealed class DialogState
    {
        public string Kind { get; init; } = string.Empty;
        public string Title { get; init; } = string.Empty;
        public DateTime FirstSeenUtc { get; init; }
        public DateTime LastSeenUtc { get; set; }
        public int Sightings { get; set; }
    }
}

internal sealed class StartupTrackerSnapshot
{
    public int ProcessId { get; init; }
    public DateTime ProcessStartUtc { get; init; }
    public string? Source { get; init; }
    public int? Year { get; init; }
    public string? ExpectedDocumentPath { get; init; }
    public bool LaunchWithoutModel { get; init; }
    public bool? Viewer { get; init; }
    public bool AutoCloseRequested { get; init; }
    public int? StartupTimeoutSeconds { get; init; }
    public int? CloserTimeoutSeconds { get; init; }
    public DateTime? StartupTimeoutObservedUtc { get; init; }
    public DateTime? LaunchedUtc { get; init; }
    public DateTime? CloserStartedUtc { get; init; }
    public DateTime? CloserFinishedUtc { get; init; }
    public bool? CloserTimedOut { get; init; }
    public bool? CloserProcessExited { get; init; }
    public bool? CloserChannelFileSeen { get; init; }
    public string? LastError { get; init; }
    public IReadOnlyDictionary<string, DateTime> StageTimes { get; init; } = new Dictionary<string, DateTime>();
    public IReadOnlyList<StartupDialogObservation> Dialogs { get; init; } = Array.Empty<StartupDialogObservation>();
    public IReadOnlyList<StartupClickObservation> Clicks { get; init; } = Array.Empty<StartupClickObservation>();
    public IReadOnlyList<StartupTrackerEvent> Events { get; init; } = Array.Empty<StartupTrackerEvent>();
}

internal sealed record StartupDialogObservation(
    string Kind,
    string Title,
    DateTime FirstSeenUtc,
    DateTime LastSeenUtc,
    int Sightings);

internal sealed record StartupClickObservation(string Kind, string ButtonText, DateTime SentUtc);

internal sealed record StartupTrackerEvent(DateTime Utc, string Stage, string Message);
