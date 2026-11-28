using System.Diagnostics;
using System.Globalization;
using DailyGourmet.Api.Data;
using DailyGourmet.Api.Helpers;
using DailyGourmet.Api.Models.DTOs.SuperAdmin;
using DailyGourmet.Api.Models.Entities;
using DailyGourmet.Api.Models.Enums;
using DailyGourmet.Api.Services;
using Microsoft.EntityFrameworkCore;

namespace DailyGourmet.Api.Handlers;

/// <summary>Cross-tenant monitoring for the super admin: today's tours, order status of the
/// current/next week, login activity and runtime health. Read-only; every query ignores tenant
/// filters on purpose (platform view).</summary>
public class MonitoringHandler(DailyGourmetDbContext db, MonitoringRecorder recorder, IHostEnvironment environment)
{
    private static readonly OrderStatus[] SubmittedStatuses = [OrderStatus.SUBMITTED, OrderStatus.CONFIRMED, OrderStatus.LOCKED];

    public async Task<MonitoringDto> GetAsync(DateOnly? date, CancellationToken ct = default)
    {
        // Platform-wide view → platform default zone. Tenants can override theirs, but all current
        // tenants are German and a per-tenant "today" would make one table mix two dates.
        var tz = TenantClock.Resolve(null);
        var nowUtc = DateTime.UtcNow;
        var today = TenantClock.Today(tz);
        var day = date ?? today;

        return new MonitoringDto
        {
            GeneratedAtUtc = nowUtc,
            Date = day,
            Tours = await ToursAsync(day, day == today ? TenantClock.UtcToLocal(nowUtc, tz).TimeOfDay : null, ct),
            Orders = await OrdersAsync(today, nowUtc, tz, ct),
            Users = await UsersAsync(nowUtc, ct),
            System = await SystemAsync(nowUtc, ct),
        };
    }

    // ---------------------------------------------------------------- Touren

    private async Task<TourMonitoringDto> ToursAsync(DateOnly day, TimeSpan? nowLocal, CancellationToken ct)
    {
        var routes = await db.Routes.IgnoreQueryFilters().AsNoTracking()
            .Where(r => r.Date == day)
            .Select(r => new
            {
                r.Id, TenantName = r.Tenant.Name, r.Name, r.Status, r.PlannedDepartureTime,
                DriverName = r.Driver != null ? r.Driver.User.Name : null,
                HandoffComplete = r.HandoffWarmConfirmed && r.HandoffKaltConfirmed && r.HandoffDessertConfirmed,
                r.HandoffConfirmedAt,
                Stops = r.Stops.OrderBy(s => s.SequenceNumber).Select(s => new
                {
                    s.SequenceNumber, s.FacilityId, FacilityName = s.Facility.Name, s.Facility.RouteNumber, s.Status,
                    s.PlannedArrivalTime, s.DeliveryWindowStart, s.DeliveryWindowEnd, s.DeliveredAt, s.ProblemNote,
                }).ToList(),
            })
            .ToListAsync(ct);

        var tz = TenantClock.Resolve(null);
        var result = new TourMonitoringDto();
        var routedFacilityIds = new HashSet<Guid>();

        foreach (var r in routes.OrderBy(r => r.TenantName).ThenBy(r => r.PlannedDepartureTime).ThenBy(r => r.Name))
        {
            var stops = r.Stops.Select(s =>
            {
                routedFacilityIds.Add(s.FacilityId);
                // Latest acceptable time: end of the window, else its start, else the planned arrival.
                var latest = s.DeliveryWindowEnd ?? s.DeliveryWindowStart ?? s.PlannedArrivalTime;
                var overdue = s.Status == RouteStopStatus.OFFEN && nowLocal is { } now && now > latest;
                var late = s.DeliveredAt is { } at && (s.DeliveryWindowEnd ?? s.DeliveryWindowStart) is { } limit
                    && TenantClock.UtcToLocal(at, tz).TimeOfDay > limit;
                return new StopMonitoringDto
                {
                    SequenceNumber = s.SequenceNumber, FacilityName = s.FacilityName, RouteNumber = s.RouteNumber,
                    Status = s.Status.ToString(), PlannedArrivalTime = s.PlannedArrivalTime,
                    DeliveryWindowStart = s.DeliveryWindowStart, DeliveryWindowEnd = s.DeliveryWindowEnd,
                    DeliveredAt = s.DeliveredAt, ProblemNote = s.ProblemNote, IsOverdue = overdue, DeliveredLate = late,
                };
            }).ToList();

            var dto = new RouteMonitoringDto
            {
                Id = r.Id, TenantName = r.TenantName, Name = r.Name, DriverName = r.DriverName, Status = r.Status.ToString(),
                PlannedDepartureTime = r.PlannedDepartureTime, HandoffComplete = r.HandoffComplete, HandoffConfirmedAt = r.HandoffConfirmedAt,
                StopsTotal = stops.Count,
                StopsDelivered = stops.Count(s => s.Status == nameof(RouteStopStatus.ZUGESTELLT)),
                StopsProblem = stops.Count(s => s.Status == nameof(RouteStopStatus.PROBLEM)),
                StopsOverdue = stops.Count(s => s.IsOverdue),
                LastDeliveredAt = stops.Max(s => s.DeliveredAt),
                Stops = stops,
            };
            result.Routes.Add(dto);

            switch (r.Status)
            {
                case RouteStatus.GEPLANT: result.RoutesPlanned++; break;
                case RouteStatus.BELADUNG: result.RoutesLoading++; break;
                case RouteStatus.UNTERWEGS: result.RoutesOnTheWay++; break;
                case RouteStatus.ABGESCHLOSSEN: result.RoutesDone++; break;
            }
            result.StopsTotal += dto.StopsTotal;
            result.StopsDelivered += dto.StopsDelivered;
            result.StopsProblem += dto.StopsProblem;
            result.StopsOverdue += dto.StopsOverdue;
            result.StopsDeliveredLate += stops.Count(s => s.DeliveredLate);
        }
        result.RoutesTotal = result.Routes.Count;

        // Facilities that ordered portions for this day but are on no route.
        var ordered = await db.OrderItems.IgnoreQueryFilters().AsNoTracking()
            .Where(i => i.Date == day && i.Portions > 0 && SubmittedStatuses.Contains(i.Order.Status))
            .GroupBy(i => new { i.Order.FacilityId, FacilityName = i.Order.Facility.Name, i.Order.Facility.RouteNumber, TenantName = i.Order.Tenant.Name })
            .Select(g => new { g.Key.FacilityId, g.Key.FacilityName, g.Key.RouteNumber, g.Key.TenantName, Portions = g.Sum(i => i.Portions) })
            .ToListAsync(ct);
        result.UnroutedFacilities = ordered
            .Where(o => !routedFacilityIds.Contains(o.FacilityId))
            .OrderBy(o => o.TenantName).ThenBy(o => o.RouteNumber).ThenBy(o => o.FacilityName)
            .Select(o => new UnroutedFacilityDto { TenantName = o.TenantName, FacilityName = o.FacilityName, RouteNumber = o.RouteNumber, Portions = o.Portions })
            .ToList();

        return result;
    }

    // ---------------------------------------------------------------- Bestellungen

    private async Task<OrderMonitoringDto> OrdersAsync(DateOnly today, DateTime nowUtc, TimeZoneInfo tz, CancellationToken ct)
    {
        var todayDt = today.ToDateTime(TimeOnly.MinValue);
        var weeks = new[] { todayDt, todayDt.AddDays(7) }
            .Select(d => (Year: ISOWeek.GetYear(d), Week: ISOWeek.GetWeekOfYear(d)))
            .ToList();

        var facilities = await db.Facilities.IgnoreQueryFilters().AsNoTracking()
            .Include(f => f.Closures).Include(f => f.Tenant)
            .Where(f => f.Status == FacilityStatus.AKTIV && f.Tenant.Status == TenantStatus.AKTIV)
            .ToListAsync(ct);
        var settings = await db.TenantSettings.IgnoreQueryFilters().AsNoTracking().ToDictionaryAsync(s => s.TenantId, ct);

        var result = new OrderMonitoringDto
        {
            ActiveFacilities = facilities.Count,
            FacilitiesClosedToday = facilities.Count(f => OrderDeadline.IsClosed(today, f.Closures)),
        };

        foreach (var (year, week) in weeks)
        {
            var assignments = await db.MealPlanFacilities.IgnoreQueryFilters().AsNoTracking()
                .Where(mf => mf.Year == year && mf.CalendarWeek == week && !mf.MealPlan.IsTemplate
                    && (mf.MealPlan.Status == MealPlanStatus.PUBLISHED || mf.MealPlan.Status == MealPlanStatus.CLOSED))
                .Select(mf => new
                {
                    mf.FacilityId, mf.MealPlanId,
                    Dates = mf.MealPlan.Days.Where(d => d.Items.Any()).Select(d => d.Date).ToList(),
                })
                .ToListAsync(ct);
            var planIds = assignments.Select(a => a.MealPlanId).Distinct().ToList();
            var orders = await db.Orders.IgnoreQueryFilters().AsNoTracking()
                .Where(o => planIds.Contains(o.MealPlanId) && o.Status != OrderStatus.CANCELLED)
                .Select(o => new { o.FacilityId, o.MealPlanId, o.Status, o.DeadlineAtUtc, Portions = o.Items.Sum(i => (int?)i.Portions) ?? 0 })
                .ToListAsync(ct);

            var summary = new OrderWeekSummaryDto { Year = year, CalendarWeek = week, HasPublishedPlan = planIds.Count > 0 };
            var facilityById = facilities.ToDictionary(f => f.Id);
            var assignedIds = new HashSet<Guid>();

            foreach (var a in assignments)
            {
                if (!facilityById.TryGetValue(a.FacilityId, out var facility)) continue; // inactive facility/tenant
                assignedIds.Add(a.FacilityId);
                summary.AssignedFacilities++;

                var activeWeekdays = OrderDeadline.ActiveWeekdays(facility);
                var deliveryDates = a.Dates.Where(d => OrderDeadline.IsDeliveryDay(d, activeWeekdays, facility.Closures)).OrderBy(d => d).ToList();
                if (deliveryDates.Count == 0) { summary.ClosedWholeWeek++; continue; }

                var order = orders.FirstOrDefault(o => o.FacilityId == a.FacilityId && o.MealPlanId == a.MealPlanId);
                if (order != null && SubmittedStatuses.Contains(order.Status))
                {
                    summary.Submitted++;
                    summary.Portions += order.Portions;
                    continue;
                }

                var deadline = order?.DeadlineAtUtc
                    ?? OrderDeadline.Compute(facility, settings.GetValueOrDefault(facility.TenantId), tz, deliveryDates[0]);
                var passed = nowUtc >= deadline;
                if (order != null) summary.Draft++;
                else { summary.Missing++; if (passed) summary.MissingDeadlinePassed++; }

                result.Attention.Add(new FacilityOrderStatusDto
                {
                    TenantName = facility.Tenant.Name, FacilityName = facility.Name, CustomerNumber = facility.CustomerNumber,
                    RouteNumber = facility.RouteNumber, Year = year, CalendarWeek = week,
                    Status = order != null ? order.Status.ToString() : "MISSING",
                    DeadlineAtUtc = deadline, DeadlinePassed = passed,
                });
            }
            summary.NotAssigned = facilities.Count(f => !assignedIds.Contains(f.Id));
            result.Weeks.Add(summary);
        }

        result.Attention = result.Attention
            .OrderBy(a => a.DeadlineAtUtc).ThenBy(a => a.TenantName).ThenBy(a => a.RouteNumber).ThenBy(a => a.FacilityName)
            .ToList();
        return result;
    }

    // ---------------------------------------------------------------- Benutzer

    private async Task<UserMonitoringDto> UsersAsync(DateTime nowUtc, CancellationToken ct)
    {
        var users = await db.Users.IgnoreQueryFilters().AsNoTracking()
            .Select(u => new UserRow
            {
                Name = u.Name, Username = u.Username, Role = u.Role, Status = u.Status, LastLoginAt = u.LastLoginAt,
                InvitationExpiresAt = u.InvitationExpiresAt, LockedUntil = u.LockedUntil, FailedLoginCount = u.FailedLoginCount,
                FacilityId = u.FacilityId, TenantName = u.Tenant != null ? u.Tenant.Name : null, FacilityName = u.Facility != null ? u.Facility.Name : null,
            })
            .ToListAsync(ct);

        UserActivityDto ToDto(UserRow u) => new()
        {
            Name = u.Name, Username = u.Username, Role = u.Role.ToString(), TenantName = u.TenantName, FacilityName = u.FacilityName,
            LastLoginAt = u.LastLoginAt, InvitationExpiresAt = u.InvitationExpiresAt,
            InviteExpired = u.InvitationExpiresAt != null && u.InvitationExpiresAt < nowUtc,
        };

        var active = users.Where(u => u.Status == UserStatus.AKTIV).ToList();
        var invited = users.Where(u => u.Status == UserStatus.EINGELADEN).ToList();
        var last7 = users.Where(u => u.LastLoginAt >= nowUtc.AddDays(-7)).ToList();

        var facilities = await db.Facilities.IgnoreQueryFilters().AsNoTracking()
            .Where(f => f.Status == FacilityStatus.AKTIV)
            .Select(f => new { f.Id, f.Name, f.RouteNumber, TenantName = f.Tenant.Name })
            .ToListAsync(ct);
        var withActiveUser = active.Where(u => u.FacilityId != null).Select(u => u.FacilityId!.Value).ToHashSet();
        var withInvite = invited.Where(u => u.FacilityId != null).Select(u => u.FacilityId!.Value).ToHashSet();
        var withoutUser = facilities.Where(f => !withActiveUser.Contains(f.Id))
            .OrderBy(f => f.TenantName).ThenBy(f => f.RouteNumber).ThenBy(f => f.Name)
            .Select(f => new FacilityWithoutUserDto { TenantName = f.TenantName, FacilityName = f.Name, RouteNumber = f.RouteNumber, HasPendingInvite = withInvite.Contains(f.Id) })
            .ToList();

        return new UserMonitoringDto
        {
            TotalUsers = users.Count,
            ActiveUsers = active.Count,
            LoginsLast24h = users.Count(u => u.LastLoginAt >= nowUtc.AddHours(-24)),
            ActiveLast7Days = last7.Count,
            InactiveOver30Days = active.Count(u => u.LastLoginAt != null && u.LastLoginAt < nowUtc.AddDays(-30)),
            NeverLoggedIn = active.Count(u => u.LastLoginAt == null),
            PendingInvites = invited.Count,
            ExpiredInvites = invited.Count(u => u.InvitationExpiresAt != null && u.InvitationExpiresAt < nowUtc),
            LockedNow = users.Count(u => u.LockedUntil > nowUtc),
            UsersWithFailedAttempts = users.Count(u => u.FailedLoginCount > 0),
            ActiveLast7DaysByRole = last7.GroupBy(u => u.Role.ToString()).ToDictionary(g => g.Key, g => g.Count()),
            RecentLogins = users.Where(u => u.LastLoginAt != null).OrderByDescending(u => u.LastLoginAt).Take(25).Select(ToDto).ToList(),
            PendingInviteList = invited.OrderBy(u => u.InvitationExpiresAt).Take(50).Select(ToDto).ToList(),
            FacilitiesWithoutActiveUser = withoutUser.Count,
            FacilitiesWithoutActiveUserList = withoutUser,
        };
    }

    private sealed class UserRow
    {
        public string Name { get; init; } = string.Empty;
        public string Username { get; init; } = string.Empty;
        public Role Role { get; init; }
        public UserStatus Status { get; init; }
        public DateTime? LastLoginAt { get; init; }
        public DateTime? InvitationExpiresAt { get; init; }
        public DateTime? LockedUntil { get; init; }
        public int FailedLoginCount { get; init; }
        public Guid? FacilityId { get; init; }
        public string? TenantName { get; init; }
        public string? FacilityName { get; init; }
    }

    // ---------------------------------------------------------------- System

    private async Task<SystemMonitoringDto> SystemAsync(DateTime nowUtc, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var connected = await db.Database.CanConnectAsync(ct);
        sw.Stop();

        decimal? sizeMb = null;
        if (connected)
        {
            // Shared hosting may deny sys.database_files — size is a nice-to-have, not a failure.
            try
            {
                sizeMb = await db.Database
                    .SqlQueryRaw<decimal>("SELECT CAST(SUM(CAST(size AS bigint)) * 8 / 1024.0 AS decimal(18,1)) AS [Value] FROM sys.database_files")
                    .FirstOrDefaultAsync(ct);
            }
            catch { sizeMb = null; }
        }

        var snap = recorder.Snapshot();
        return new SystemMonitoringDto
        {
            DatabaseConnected = connected,
            DatabaseLatencyMs = connected ? sw.ElapsedMilliseconds : null,
            DatabaseSizeMb = sizeMb,
            Version = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "unknown",
            Environment = environment.EnvironmentName,
            StartedAtUtc = snap.StartedAtUtc,
            ServerErrorsSinceStart = snap.ServerErrors,
            ClientErrorsSinceStart = snap.ClientErrors,
            RecentErrors = snap.RecentErrors.Take(25).Select(e => new RecentErrorDto
            {
                AtUtc = e.AtUtc, StatusCode = e.StatusCode, Method = e.Method, Path = e.Path, ExceptionType = e.ExceptionType, Message = e.Message,
            }).ToList(),
            EmailsSentSinceStart = snap.EmailsSent,
            EmailsFailedSinceStart = snap.EmailsFailed,
            EmailsSkippedSinceStart = snap.EmailsSkipped,
            RecentEmailFailures = snap.RecentEmailFailures.Take(10).Select(e => new RecentEmailFailureDto
            {
                AtUtc = e.AtUtc, To = e.To, Subject = e.Subject, Error = e.Error,
            }).ToList(),
            ReminderJob = new ReminderJobStatusDto
            {
                Enabled = recorder.ReminderJobEnabled,
                LastRunUtc = recorder.ReminderLastRunUtc,
                LastRunSucceeded = recorder.ReminderLastRunSucceeded,
                LastRunSent = recorder.ReminderLastRunSent,
                LastError = recorder.ReminderLastError,
                TotalSentSinceStart = recorder.ReminderTotalSent,
                RemindersLoggedLast7Days = connected ? await db.OrderReminders.CountAsync(r => r.SentAtUtc >= nowUtc.AddDays(-7), ct) : 0,
            },
            AuditEventsLast24h = connected ? await db.AuditLogs.IgnoreQueryFilters().CountAsync(a => a.CreatedAtUtc >= nowUtc.AddHours(-24), ct) : 0,
            OpenSupportTickets = connected ? await db.SupportTickets.IgnoreQueryFilters().CountAsync(t => t.Status != SupportStatus.GELOEST, ct) : 0,
        };
    }
}
