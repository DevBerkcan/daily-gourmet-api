namespace DailyGourmet.Api.Services;

/// <summary>In-memory runtime signals for the super-admin monitoring page (API errors, email
/// delivery, background-job runs). Deliberately not persisted: these only ever went to ILogger
/// before, and a DB table per error would turn an error storm into a write storm. Counters reset
/// when the app (IIS app pool) restarts — the page shows <see cref="StartedAtUtc"/> so that's
/// visible rather than silently misleading. Registered as a singleton; all members thread-safe.</summary>
public class MonitoringRecorder
{
    private const int MaxRecent = 50;

    private readonly object _lock = new();
    private readonly LinkedList<RecordedError> _errors = new();
    private readonly LinkedList<RecordedEmailFailure> _emailFailures = new();

    private long _serverErrors;
    private long _clientErrors;
    private long _emailsSent;
    private long _emailsFailed;
    private long _emailsSkipped;

    public DateTime StartedAtUtc { get; } = DateTime.UtcNow;

    // ---- Background job (OrderReminderService) ----
    public bool? ReminderJobEnabled { get; private set; }
    public DateTime? ReminderLastRunUtc { get; private set; }
    public bool? ReminderLastRunSucceeded { get; private set; }
    public int ReminderLastRunSent { get; private set; }
    public string? ReminderLastError { get; private set; }
    public long ReminderTotalSent { get; private set; }

    public void RecordRequestError(int statusCode, string method, string path, string exceptionType, string message)
    {
        lock (_lock)
        {
            if (statusCode >= 500) _serverErrors++; else _clientErrors++;
            // 4xx are usually user input (validation, 404) — only count them, keep the list for 5xx
            // and auth failures so it stays signal, not noise.
            if (statusCode >= 500 || statusCode == 401 || statusCode == 403)
                Push(_errors, new RecordedError(DateTime.UtcNow, statusCode, method, path, exceptionType, Truncate(message, 300)));
        }
    }

    public void RecordEmailSent() => Interlocked.Increment(ref _emailsSent);
    public void RecordEmailSkipped() => Interlocked.Increment(ref _emailsSkipped);

    public void RecordEmailFailed(string toEmail, string subject, string error)
    {
        lock (_lock)
        {
            _emailsFailed++;
            Push(_emailFailures, new RecordedEmailFailure(DateTime.UtcNow, MaskEmail(toEmail), Truncate(subject, 150), Truncate(error, 300)));
        }
    }

    public void RecordReminderJobDisabled()
    {
        lock (_lock) ReminderJobEnabled = false;
    }

    public void RecordReminderRun(bool succeeded, int sent, string? error)
    {
        lock (_lock)
        {
            ReminderJobEnabled = true;
            ReminderLastRunUtc = DateTime.UtcNow;
            ReminderLastRunSucceeded = succeeded;
            ReminderLastRunSent = sent;
            ReminderTotalSent += sent;
            if (!succeeded) ReminderLastError = Truncate(error ?? "Unbekannter Fehler", 300);
        }
    }

    public MonitoringSnapshot Snapshot()
    {
        lock (_lock)
        {
            return new MonitoringSnapshot(
                StartedAtUtc, _serverErrors, _clientErrors,
                Interlocked.Read(ref _emailsSent), _emailsFailed, Interlocked.Read(ref _emailsSkipped),
                _errors.ToList(), _emailFailures.ToList());
        }
    }

    private static void Push<T>(LinkedList<T> list, T item)
    {
        list.AddFirst(item);
        while (list.Count > MaxRecent) list.RemoveLast();
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max] + "…";

    /// <summary>The monitoring page is super-admin only, but there's still no reason to show full
    /// recipient addresses in an error list — enough to recognise the mailbox.</summary>
    private static string MaskEmail(string email)
    {
        var at = email.IndexOf('@');
        if (at <= 1) return "***" + (at >= 0 ? email[at..] : string.Empty);
        return email[0] + new string('*', Math.Min(at - 1, 5)) + email[at..];
    }
}

public record RecordedError(DateTime AtUtc, int StatusCode, string Method, string Path, string ExceptionType, string Message);
public record RecordedEmailFailure(DateTime AtUtc, string To, string Subject, string Error);
public record MonitoringSnapshot(
    DateTime StartedAtUtc, long ServerErrors, long ClientErrors,
    long EmailsSent, long EmailsFailed, long EmailsSkipped,
    List<RecordedError> RecentErrors, List<RecordedEmailFailure> RecentEmailFailures);
