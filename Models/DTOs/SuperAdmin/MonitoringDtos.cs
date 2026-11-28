namespace DailyGourmet.Api.Models.DTOs.SuperAdmin;

/// <summary>Everything the super-admin monitoring page shows, in one round trip — the page polls
/// this every 60 s, so it's one request instead of four.</summary>
public class MonitoringDto
{
    public DateTime GeneratedAtUtc { get; set; }
    public DateOnly Date { get; set; }
    public TourMonitoringDto Tours { get; set; } = new();
    public OrderMonitoringDto Orders { get; set; } = new();
    public UserMonitoringDto Users { get; set; } = new();
    public SystemMonitoringDto System { get; set; } = new();
}

// ---------- Touren ----------

public class TourMonitoringDto
{
    public int RoutesTotal { get; set; }
    public int RoutesPlanned { get; set; }
    public int RoutesLoading { get; set; }
    public int RoutesOnTheWay { get; set; }
    public int RoutesDone { get; set; }
    public int StopsTotal { get; set; }
    public int StopsDelivered { get; set; }
    public int StopsProblem { get; set; }
    /// <summary>Open stops whose delivery window (or, without one, planned arrival) has already
    /// passed — only meaningful for today, always 0 for other dates.</summary>
    public int StopsOverdue { get; set; }
    public int StopsDeliveredLate { get; set; }
    public List<RouteMonitoringDto> Routes { get; set; } = new();
    /// <summary>Facilities with a submitted order for this date that aren't a stop on any route —
    /// the "who's going to be forgotten" list.</summary>
    public List<UnroutedFacilityDto> UnroutedFacilities { get; set; } = new();
}

public class RouteMonitoringDto
{
    public Guid Id { get; set; }
    public string TenantName { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? DriverName { get; set; }
    public string Status { get; set; } = string.Empty;
    public TimeSpan PlannedDepartureTime { get; set; }
    public bool HandoffComplete { get; set; }
    public DateTime? HandoffConfirmedAt { get; set; }
    public int StopsTotal { get; set; }
    public int StopsDelivered { get; set; }
    public int StopsProblem { get; set; }
    public int StopsOverdue { get; set; }
    public DateTime? LastDeliveredAt { get; set; }
    public List<StopMonitoringDto> Stops { get; set; } = new();
}

public class StopMonitoringDto
{
    public int SequenceNumber { get; set; }
    public string FacilityName { get; set; } = string.Empty;
    public string? RouteNumber { get; set; }
    public string Status { get; set; } = string.Empty;
    public TimeSpan PlannedArrivalTime { get; set; }
    public TimeSpan? DeliveryWindowStart { get; set; }
    public TimeSpan? DeliveryWindowEnd { get; set; }
    public DateTime? DeliveredAt { get; set; }
    public string? ProblemNote { get; set; }
    public bool IsOverdue { get; set; }
    public bool DeliveredLate { get; set; }
}

public class UnroutedFacilityDto
{
    public string TenantName { get; set; } = string.Empty;
    public string FacilityName { get; set; } = string.Empty;
    public string? RouteNumber { get; set; }
    public int Portions { get; set; }
}

// ---------- Bestellungen ----------

public class OrderMonitoringDto
{
    public List<OrderWeekSummaryDto> Weeks { get; set; } = new();
    /// <summary>Only the rows that need attention (missing / draft / deadline passed) — the full
    /// matrix of every facility × week would bury them.</summary>
    public List<FacilityOrderStatusDto> Attention { get; set; } = new();
    public int ActiveFacilities { get; set; }
    public int FacilitiesClosedToday { get; set; }
}

public class OrderWeekSummaryDto
{
    public int Year { get; set; }
    public int CalendarWeek { get; set; }
    public bool HasPublishedPlan { get; set; }
    public int AssignedFacilities { get; set; }
    public int Submitted { get; set; }
    public int Draft { get; set; }
    public int Missing { get; set; }
    public int MissingDeadlinePassed { get; set; }
    public int ClosedWholeWeek { get; set; }
    /// <summary>Active facilities not assigned to any published plan for this week.</summary>
    public int NotAssigned { get; set; }
    public int Portions { get; set; }
}

public class FacilityOrderStatusDto
{
    public string TenantName { get; set; } = string.Empty;
    public string FacilityName { get; set; } = string.Empty;
    public string CustomerNumber { get; set; } = string.Empty;
    public string? RouteNumber { get; set; }
    public int Year { get; set; }
    public int CalendarWeek { get; set; }
    /// <summary>MISSING, DRAFT (or the OrderStatus name).</summary>
    public string Status { get; set; } = string.Empty;
    public DateTime? DeadlineAtUtc { get; set; }
    public bool DeadlinePassed { get; set; }
}

// ---------- Benutzer ----------

public class UserMonitoringDto
{
    public int TotalUsers { get; set; }
    public int ActiveUsers { get; set; }
    public int LoginsLast24h { get; set; }
    public int ActiveLast7Days { get; set; }
    public int InactiveOver30Days { get; set; }
    public int NeverLoggedIn { get; set; }
    public int PendingInvites { get; set; }
    public int ExpiredInvites { get; set; }
    public int LockedNow { get; set; }
    public int UsersWithFailedAttempts { get; set; }
    public Dictionary<string, int> ActiveLast7DaysByRole { get; set; } = new();
    public List<UserActivityDto> RecentLogins { get; set; } = new();
    public List<UserActivityDto> PendingInviteList { get; set; } = new();
    public int FacilitiesWithoutActiveUser { get; set; }
    public List<FacilityWithoutUserDto> FacilitiesWithoutActiveUserList { get; set; } = new();
}

public class UserActivityDto
{
    public string Name { get; set; } = string.Empty;
    public string Username { get; set; } = string.Empty;
    public string Role { get; set; } = string.Empty;
    public string? TenantName { get; set; }
    public string? FacilityName { get; set; }
    public DateTime? LastLoginAt { get; set; }
    public DateTime? InvitationExpiresAt { get; set; }
    public bool InviteExpired { get; set; }
}

public class FacilityWithoutUserDto
{
    public string TenantName { get; set; } = string.Empty;
    public string FacilityName { get; set; } = string.Empty;
    public string? RouteNumber { get; set; }
    public bool HasPendingInvite { get; set; }
}

// ---------- System ----------

public class SystemMonitoringDto
{
    public bool DatabaseConnected { get; set; }
    public long? DatabaseLatencyMs { get; set; }
    public decimal? DatabaseSizeMb { get; set; }
    public string Version { get; set; } = string.Empty;
    public string Environment { get; set; } = string.Empty;
    public DateTime StartedAtUtc { get; set; }
    public long ServerErrorsSinceStart { get; set; }
    public long ClientErrorsSinceStart { get; set; }
    public List<RecentErrorDto> RecentErrors { get; set; } = new();
    public long EmailsSentSinceStart { get; set; }
    public long EmailsFailedSinceStart { get; set; }
    public long EmailsSkippedSinceStart { get; set; }
    public List<RecentEmailFailureDto> RecentEmailFailures { get; set; } = new();
    public ReminderJobStatusDto ReminderJob { get; set; } = new();
    public int AuditEventsLast24h { get; set; }
    public int OpenSupportTickets { get; set; }
}

public class RecentErrorDto
{
    public DateTime AtUtc { get; set; }
    public int StatusCode { get; set; }
    public string Method { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public string ExceptionType { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
}

public class RecentEmailFailureDto
{
    public DateTime AtUtc { get; set; }
    public string To { get; set; } = string.Empty;
    public string Subject { get; set; } = string.Empty;
    public string Error { get; set; } = string.Empty;
}

public class ReminderJobStatusDto
{
    /// <summary>Null = no run reported yet since start (the job waits 1 min after startup).</summary>
    public bool? Enabled { get; set; }
    public DateTime? LastRunUtc { get; set; }
    public bool? LastRunSucceeded { get; set; }
    public int LastRunSent { get; set; }
    public string? LastError { get; set; }
    public long TotalSentSinceStart { get; set; }
    /// <summary>From the persisted OrderReminders log — survives restarts, unlike the fields above.</summary>
    public int RemindersLoggedLast7Days { get; set; }
}
